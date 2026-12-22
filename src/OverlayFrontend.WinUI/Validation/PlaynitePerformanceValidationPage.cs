using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.OverlayPlatformClient;
using PresentationSession=WidgetRail.WidgetPresentationSession.WidgetPresentationSession;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

// Real bridge, application, indexed leases, native GridView and artwork decoder.
// Only the upstream provider is synthetic. No launches or metadata writes.
internal sealed partial class PlaynitePerformanceValidationPage : Page
{
    private const string WidgetId="widgetrail.samples.playnite-library";
    private readonly WidgetViewPresenter presenter=new();
    private readonly CancellationTokenSource lifetime=new();
    private readonly List<object> samples=[];
    private readonly List<double> frames=[];
    private readonly List<double> ticks=[];
    private readonly List<double> timerWaits=[];
    private readonly List<double> continuationWaits=[];
    private readonly List<string> navigationChecks=[];
    private readonly List<object> navigationOffsets=[];
    private readonly WidgetRail.WindowsWindowActivation.WindowsTaskWindowActivation foreground = new();
    private long guideChecks;
    private double guideMilliseconds;
    private double longestGuideMilliseconds;
    private readonly string pipe;
    private readonly string output;
    private PresentationSession? session;
    private Exception? failure;
    private long publication;
    private long lastFrame;
    private bool scrolling;
    private string phase="startup";
    private readonly Stopwatch elapsed=Stopwatch.StartNew();

    internal PlaynitePerformanceValidationPage(string pipe,string output)
    {
        this.pipe=pipe;this.output=output;
        if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--playnite-cache-length") is { } cacheText)
        {
            var cache = int.Parse(cacheText, System.Globalization.CultureInfo.InvariantCulture);
            if (cache is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(cacheText));
            // Replace the template BEFORE any collection is created. Changing an
            // already-realized panel cannot measure its cold allocation budget.
            Application.Current.Resources["WidgetIndexedGridPanel"] =
                Microsoft.UI.Xaml.Markup.XamlReader.Load(
                    "<ItemsPanelTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
                    $"<ItemsWrapGrid Orientation=\"Horizontal\" GroupHeaderPlacement=\"Top\" CacheLength=\"{cache}\" />" +
                    "</ItemsPanelTemplate>");
        }
        var root=new Grid();root.Children.Add(presenter);Content=root;
        PresentationLayers.Attach(root);
        presenter.Failed=error=>failure??=error;
        // Include the production shell's readiness query. Without this consumer,
        // the fixture misses repeated native grid scans while each row arrives.
        presenter.ControllerGuideChanged += CheckGuideReadiness;
        Loaded+=async(_,_)=>await RunAsync();
    }

    private void CheckGuideReadiness()
    {
        var started=Stopwatch.GetTimestamp();
        _=presenter.IsGuidePresentationReady(requireFocus:false);
        var milliseconds=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        ++guideChecks;guideMilliseconds+=milliseconds;
        longestGuideMilliseconds=Math.Max(longestGuideMilliseconds,milliseconds);
    }

    private async Task RunAsync()
    {
        try
        {
            Directory.CreateDirectory(output);
            var scale=XamlRoot.RasterizationScale;
            App.Window.AppWindow.Resize(new((int)(1360*scale),(int)(940*scale)));
            StartDispatcherProbe();
            if (Environment.GetCommandLineArgs().Contains("--playnite-native-grid-baseline"))
            {
                await RunNativeGridBaselineAsync();
                return;
            }
            var connected=await PresentationSession.ConnectAsync(pipe,cancellationToken:lifetime.Token);
            session=connected;
            presenter.Session=session;
            presenter.DispatchActionAsync=request=>connected.SendActionAsync(request.Displayed.Authority,request.Action,lifetime.Token);
            session.PresentationChanged+=Changed;
            var admission=Stopwatch.StartNew();
            while(true)
            {
                var catalog=await session.ListWidgetsAsync(lifetime.Token);
                if(catalog.Widgets.Any(widget=>widget.Id==WidgetId))break;
                if(catalog.IsComplete||admission.Elapsed.TotalSeconds>30)
                    throw new InvalidDataException("Performance widget was not admitted to the isolated catalog.");
                await Task.Delay(200,lifetime.Token);
            }
            await session.EstablishPresentationAsync(session.GetTarget(WidgetId),WidgetLifecycleState.Interactive,lifetime.Token);
            await Until(()=>session.GetState(WidgetId)?.LastGood?.Snapshot is {} snapshot&&Nodes(snapshot.Root).Any(n=>n.ActionId=="playnite-library.browse.open"));
            var menuChecks = Environment.GetCommandLineArgs().Contains("--playnite-menu-checks");
            if (menuChecks)
            {
                await Until(() => foreground.IsOverlayForeground && Descendants(presenter).OfType<ListView>()
                    .Any(list => list.Items.Count > 10 && list.ContainerFromIndex(0) is Control { IsEnabled:true, IsLoaded:true }));
                await CheckPosterMenusAsync(Descendants(presenter).OfType<ListView>().First(list => list.Items.Count > 10), "Home");
            }
            var wheelNavigation = Environment.GetCommandLineArgs().Contains("--playnite-wheel-navigation");
            if (wheelNavigation)
            {
                await Until(() => foreground.IsOverlayForeground && Descendants(presenter).OfType<ListView>().Any(list =>
                    list.Items.Count > 10 && list.ContainerFromIndex(0) is Control { IsEnabled: true, IsLoaded: true }));
                await CheckWheelNavigationAsync(Descendants(presenter).OfType<ListView>().First(list => list.Items.Count > 10), true);
            }
            var frame=session.GetState(WidgetId)!.LastGood!;
            var browse=Nodes(frame.Snapshot.Root).First(n=>n.ActionId=="playnite-library.browse.open");
            await session.SendActionAsync(frame.Authority,new(browse.ActionId!,browse.Id,InputScopeId:frame.Snapshot.ActiveInputScopeId),lifetime.Token);
            await Until(()=>View() is GridView {Items.Count:>0,ActualHeight:>0}&&Descendants(presenter).OfType<WidgetArtworkView>().Any());
            await Task.Delay(3000,lifetime.Token);
            await Until(()=>foreground.IsOverlayForeground);
            await Until(()=>presenter.IsGuidePresentationReady(requireFocus:false));
            Sample("ready");
            if (menuChecks)
            {
                await CheckPosterMenusAsync(View()!, "Library");
                return;
            }
            if (wheelNavigation)
            {
                await CheckWheelNavigationAsync(View()!, false);
                return;
            }
            if (Shell.FrontendArguments.Value(Environment.GetCommandLineArgs(), "--playnite-wheel-comparison") is { } wheelMode)
            {
                await CompareWheelAsync(wheelMode);
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--playnite-scroll-direction"))
            {
                await CheckScrollDirectionAsync();
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--playnite-navigation-only"))
            {
                CompositionTarget.Rendering += Rendering;
                await CheckNavigationAsync();
                return;
            }
            CompositionTarget.Rendering+=Rendering;
            for(var pass=0;pass<3;pass++)
            {
                phase="scroll-"+pass;
                // Tree/bitmap/resource inspection creates WinRT wrappers and can
                // force native layout. Keep it outside the measured motion loop.
                Sample(phase+"-start");
                frames.Clear();ticks.Clear();timerWaits.Clear();continuationWaits.Clear();lastFrame=0;scrolling=true;
                var scroll=Descendants(View()!).OfType<ScrollViewer>().First();
                var duration=Stopwatch.StartNew();var previous=Stopwatch.GetTimestamp();
                while(duration.Elapsed.TotalSeconds<20)
                {
                    if(failure is not null)throw failure;
                    if(!foreground.IsOverlayForeground)
                        throw new InvalidOperationException("Performance fixture lost native foreground; frame timing comparison is invalid.");
                    var now=Stopwatch.GetTimestamp();
                    ticks.Add(Stopwatch.GetElapsedTime(previous,now).TotalMilliseconds);previous=now;
                    // Continuous fast travel and reversal; never jump to a single endpoint.
                    var fraction=duration.Elapsed.TotalSeconds/20;
                    scroll.ChangeView(null,scroll.ScrollableHeight*(pass%2==0?fraction:1-fraction),null,true);
                    var delayStarted=Stopwatch.GetTimestamp();
                    var timerReady=await MotionTickAsync(lifetime.Token);
                    timerWaits.Add(Stopwatch.GetElapsedTime(delayStarted,timerReady).TotalMilliseconds);
                    continuationWaits.Add(Stopwatch.GetElapsedTime(timerReady).TotalMilliseconds);
                }
                scrolling=false;
                Sample(phase+"-end");
                await File.WriteAllTextAsync(Path.Combine(output,phase+".json"),JsonSerializer.Serialize(new{frames,ticks,timerWaits,continuationWaits}),lifetime.Token);
                await Task.Delay(3000,lifetime.Token);
                await Until(()=>presenter.IsGuidePresentationReady(requireFocus:false));
                Sample(phase+"-settled");
            }
            var checkNavigation=Environment.GetCommandLineArgs().Contains("--playnite-performance-navigation");
            if(checkNavigation)await CheckNavigationAsync();
            if(Environment.GetCommandLineArgs().Contains("--playnite-performance-heap-pause"))
            {
                Sample("heap-diagnostic");
                await Until(()=>File.Exists(Path.Combine(output,"heap-complete")));
                Sample("after-diagnostic-gc");
            }
            phase="background";
            await presenter.SetPresentationActiveAsync(false);
            await session.SetLifecycleAsync(session.GetTarget(WidgetId),WidgetLifecycleState.Background,lifetime.Token);
            await Task.Delay(5000,lifetime.Token);Sample(phase);
            if(checkNavigation)
            {
                await presenter.SetPresentationActiveAsync(true);
                await session.EstablishPresentationAsync(session.GetTarget(WidgetId),WidgetLifecycleState.Interactive,lifetime.Token);
                await Until(()=>View() is GridView {Items.Count:>0});
                await NativeIndexedFocusProbe.RunAsync(View()!,_=>presenter.MoveFocus(FocusNavigationDirection.Right),
                    steps:1,settleMilliseconds:35,cancellationToken:lifetime.Token);
                await Until(()=>FocusedIndex(View()!)==1);
                await Until(()=>presenter.IsGuidePresentationReady(requireFocus:true));
                navigationChecks.Add("Background/reopen reacquires rows and resumes directional focus");
                Sample("reopened");
            }
            phase="disposed";
            session.PresentationChanged-=Changed;
            await presenter.DisposeAsync();
            await session.DisposeAsync();session=null;
            var retiredGuideChecks=guideChecks;
            await Task.Delay(3000,lifetime.Token);
            if(guideChecks!=retiredGuideChecks)throw new InvalidOperationException("Retired presenter published a delayed guide update.");
            navigationChecks.Add("Guide readiness settles after scrolling/reopen and retirement publishes no delayed guide update");
            presenter.ControllerGuideChanged-=CheckGuideReadiness;
            Sample(phase);
        }
        catch(Exception error){failure??=error;}
        finally
        {
            await StopDispatcherProbeAsync();
            scrolling=false;CompositionTarget.Rendering-=Rendering;
            presenter.ControllerGuideChanged-=CheckGuideReadiness;
            if(session is not null)
            {
                session.PresentationChanged-=Changed;
                await presenter.DisposeAsync();await session.DisposeAsync();session=null;
            }
            await File.WriteAllTextAsync(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new{passed=failure is null,error=failure?.ToString(),navigationChecks,navigationOffsets,
                motionSynchronizationContext,externalNormalWaits,dispatcherProbeSkipped,samples}));
        }
    }
    // Timestamp timer completion on its worker before the awaiting UI continuation.
    // This distinguishes delayed timer/thread-pool delivery from native UI queue waits.
    private static Task<long> MotionTickAsync(CancellationToken token) => Task.Delay(16,token).ContinueWith(
        completed => { completed.GetAwaiter().GetResult(); return Stopwatch.GetTimestamp(); },
        CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    private void Changed(object? sender,WidgetPresentationChangedEventArgs args)=>DispatcherQueue.TryEnqueue(()=>
    {
        if(args.State.PublicationRevision<=publication)return;
        publication=args.State.PublicationRevision;
        try
        {
            if(args.State.Failure is {} error)throw new InvalidOperationException(error.Message);
            if(args.State.LastGood is {} frame)presenter.Apply(frame);
        }
        catch(Exception error){failure??=error;}
    });
    private void Rendering(object? sender,object args)
    {
        if(!scrolling)return;
        var now=Stopwatch.GetTimestamp();
        if(lastFrame!=0)frames.Add(Stopwatch.GetElapsedTime(lastFrame,now).TotalMilliseconds);
        lastFrame=now;
    }
    private void Sample(string name)
    {
        using var process=Process.GetCurrentProcess();
        var nodes=Descendants(presenter).ToArray();
        var view=nodes.OfType<GridView>().FirstOrDefault();
        var scroll=view is null?null:Descendants(view).OfType<ScrollViewer>().FirstOrDefault();
        var gc=GC.GetGCMemoryInfo();
        var bitmaps=nodes.OfType<WidgetArtworkView>().Select(n=>n.Source).OfType<BitmapImage>().Distinct().ToArray();
        var visibleTiles=scroll is null?[]:nodes.OfType<GridViewItem>().Where(tile=>
        {
            var bounds=tile.TransformToVisual(scroll).TransformBounds(new(0,0,tile.ActualWidth,tile.ActualHeight));
            var viewport=WidgetScrollViewport.ContentBounds(scroll);
            return bounds.Width>0&&bounds.Height>0&&bounds.Right>viewport.Left&&bounds.Left<viewport.Right&&
                bounds.Bottom>viewport.Top&&bounds.Top<viewport.Bottom;
        }).ToArray();
        samples.Add(new{phase=name,seconds=elapsed.Elapsed.TotalSeconds,workingSet=process.WorkingSet64,privateBytes=process.PrivateMemorySize64,
            isForeground=foreground.IsOverlayForeground,
            guideChecks,guideMilliseconds,longestGuideMilliseconds,
            managedBytes=GC.GetTotalMemory(false),heapSize=gc.HeapSizeBytes,committed=gc.TotalCommittedBytes,fragmented=gc.FragmentedBytes,
            allocated=GC.GetTotalAllocatedBytes(),gen0=GC.CollectionCount(0),gen1=GC.CollectionCount(1),gen2=GC.CollectionCount(2),
            handles=process.HandleCount,count=view?.Items.Count,realized=nodes.Count(n=>n is GridViewItem),
            images=nodes.OfType<WidgetArtworkView>().Count(n=>n.Source is not null),offset=scroll?.VerticalOffset,
            visibleTiles=visibleTiles.Length,visibleTilesWithArtwork=visibleTiles.Count(tile=>Descendants(tile).OfType<WidgetArtworkView>().Any(image=>image.Source is not null)),
            extent=scroll?.ScrollableHeight,decodedResidentBytes=bitmaps.Sum(b=>(long)b.DecodePixelWidth*b.DecodePixelHeight*4),
            collections=nodes.OfType<WidgetIndexedCollectionView>().Select(n=>n.PerformanceStatistics()).ToArray(),
            artwork=NativeArtworkCounters.Snapshot()});
        File.WriteAllText(Path.Combine(output,"progress.json"),JsonSerializer.Serialize(new{phase=name,seconds=elapsed.Elapsed.TotalSeconds,pid=Environment.ProcessId}));
    }
    private ListViewBase? View()=>Descendants(presenter).OfType<ListViewBase>().FirstOrDefault();
    private async Task CheckNavigationAsync()
    {
        Sample("navigation");
        var view=View()!;
        var count=view.Items.Count;
        var columns=(view.ItemsPanelRoot as ItemsWrapGrid)?.MaximumRowsOrColumns??1;
        var steps=Math.Min(40,(count-1)/columns);
        if(steps<1)throw new InvalidOperationException("Navigation checks require at least two rows.");
        frames.Clear();
        lastFrame = 0;
        scrolling = true;
        var down = await NativeIndexedFocusProbe.RunAsync(view,_=>presenter.MoveFocus(FocusNavigationDirection.Down),
            steps:steps,settleMilliseconds:35,cancellationToken:lifetime.Token);
        await Until(()=>FocusedIndex(view)==steps*columns);
        scrolling = false;
        Sample("navigation-deep");
        navigationChecks.Add("Rapid controller movement crosses materialization boundaries without lost steps");
        lastFrame = 0;
        scrolling = true;
        var up = await NativeIndexedFocusProbe.RunAsync(view,_=>presenter.MoveFocus(FocusNavigationDirection.Up),
            startIndex:steps*columns,steps:steps,settleMilliseconds:35,cancellationToken:lifetime.Token,direction:NavigationDirection.Up);
        await Until(()=>FocusedIndex(view)==0);
        scrolling = false;
        Sample("navigation-return");
        await File.WriteAllTextAsync(Path.Combine(output, "directional-samples.json"),
            JsonSerializer.Serialize(new { frames, down, up }), lifetime.Token);
        navigationChecks.Add("Reversing controller movement returns to the original item");
        // After the first reversal WinUI can reclaim a recycled tile for the
        // identical row, without a new binding callback. Check every landing so
        // rapid repeats cannot silently skip a pending focus transfer.
        foreach (var direction in new[] { FocusNavigationDirection.Down, FocusNavigationDirection.Up })
        {
            for (var step = 1; step <= steps; step++)
            {
                var expected = (direction == FocusNavigationDirection.Down ? step : steps - step) * columns;
                if (!presenter.MoveFocus(direction))
                    throw new InvalidOperationException($"Grid rejected {direction} to index {expected}.");
                await Until(() => FocusedIndex(view) == expected);
            }
        }
        navigationChecks.Add("Second traversal lands on each recycled row in both directions");
        foreach(var query in new[]{"Fixture Game","Fixture Game 00001",""})
        {
            var priorView = View()!;
            var priorItems = priorView.ItemsSource;
            var priorScroll = Descendants(priorView).OfType<ScrollViewer>().First();
            if (priorView.Items.Count > 1)
            {
                presenter.ScrollBy(0, 900);
                await Until(() => priorScroll.VerticalOffset > 20);
            }
            var frame=session!.GetState(WidgetId)!.LastGood!;
            await session.SendActionAsync(frame.Authority,new("playnite-library.search.commit","playnite-library.search",
                InputScopeId:frame.Snapshot.ActiveInputScopeId){CommittedText=query},lifetime.Token);
            await Until(()=>View()?.Items.Count==(query=="Fixture Game 00001"?1:count) &&
                !ReferenceEquals(View()!.ItemsSource, priorItems));
            await Task.Delay(800, lifetime.Token);
            var currentScroll = Descendants(View()!).OfType<ScrollViewer>().First();
            var replacedOffset = currentScroll.VerticalOffset;
            var replacedFocus = FocusedIndex(View()!);
            await Until(presenter.SettleScrollFocus);
            await Task.Delay(250, lifetime.Token);
            navigationOffsets.Add(new{ordinal=navigationOffsets.Count,replacedOffset,settledOffset=currentScroll.VerticalOffset,
                replacedFocus,settledFocus=FocusedIndex(View()!),count=View()!.Items.Count});
            if (Math.Abs(currentScroll.VerticalOffset-replacedOffset)>1)
                throw new InvalidOperationException($"Retired query scrolling moved replacement {navigationOffsets.Count}: {replacedOffset:F2} to {currentScroll.VerticalOffset:F2}.");
        }
        navigationChecks.Add("Search replacement and restoration during native motion retire old ranges without delayed scrolling");
    }
    private async Task CheckPosterMenusAsync(ListViewBase list, string section)
    {
        const string toolbar = "Widget.playnite-library.library.menu.Option.";
        var observations = new Queue<string>();
        void Record(string value)
        {
            if (observations.Count == 60) observations.Dequeue();
            observations.Enqueue($"{Environment.TickCount64} {value}");
        }
        var rows = presenter.PlayerRowsForValidation(section == "Home" ?
            "playnite-library.library.grid" : "playnite-library.library.scroll")!;
        presenter.FocusTracePhasesOnly = true;
        presenter.FocusTrace = Record;
        rows.NavigationTrace = Record;
        presenter.NavigationObserved = Record;
        string Focus() => FocusManager.GetFocusedElement(presenter.XamlRoot) is DependencyObject element
            ? Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(element) : "";
        await Until(() => list.ContainerFromIndex(0) is Control { IsEnabled:true, IsLoaded:true, ActualWidth: > 0 });
        ((Control)list.ContainerFromIndex(0)).Focus(FocusState.Keyboard);
        await Until(() => FocusedIndex(list) == 0 && presenter.IsGuidePresentationReady(requireFocus:true));
        var scroll = Descendants(list).OfType<ScrollViewer>().First();
        foreach (var afterScrolling in new[] { false, true })
        {
            if (afterScrolling)
            {
                // Move focus and viewport together as a user does. Calling
                // ScrollIntoView on an unrequested placeholder bypasses the owner.
                var horizontal = list is ListView;
                for (int step = 0; step < (horizontal ? 8 : 4); step++)
                {
                    await Until(() => presenter.CurrentBinding?.IsCurrent == true &&
                        presenter.IsGuidePresentationReady(requireFocus: true));
                    var old = FocusedIndex(list)!.Value;
                    Record($"Moving from {old} with pending navigation={rows.HasPendingNativeNavigation} entry={rows.IsEntryPending} continuity={rows.HasPendingContinuityForValidation}");
                    var handled = presenter.MoveFocus(horizontal ? FocusNavigationDirection.Right : FocusNavigationDirection.Down);
                    Record($"Requested move, pending navigation={rows.HasPendingNativeNavigation} entry={rows.IsEntryPending}");
                    try { await Until(() => FocusedIndex(list) > old); }
                    catch (TimeoutException e)
                    {
                        File.WriteAllLines(Path.Combine(output, "navigation-failure.log"), observations);
                        throw new InvalidOperationException($"{section} navigation stopped after {old}, handled={handled}, " +
                            $"focus={Focus()}, scroll={scroll.HorizontalOffset},{scroll.VerticalOffset}, {presenter.FocusDiagnostics()}", e);
                    }
                }
                await Until(() => (horizontal ? scroll.HorizontalOffset : scroll.VerticalOffset) > 0 &&
                    presenter.IsGuidePresentationReady(requireFocus:true));
            }
            var index = FocusedIndex(list)!.Value;
            var poster = (Control)list.ContainerFromIndex(index);
            await Until(() => WidgetScrollViewport.ContentBounds(scroll).Contains(poster.TransformToVisual(scroll)
                .TransformPoint(new(poster.ActualWidth / 2, poster.ActualHeight / 2))));
            navigationChecks.Add($"{section} focused {index} at {scroll.HorizontalOffset:F0},{scroll.VerticalOffset:F0}");
            var guide = presenter.CaptureControllerGuide();
            if (!guide.Any(h => h.Button == ControllerButton.Menu && h.Label == "More") ||
                !guide.Any(h => h.Button == ControllerButton.X && h.Label == "Options"))
                throw new InvalidOperationException($"{section} {index} ambiguous guide: " +
                    string.Join(", ", guide.Select(h => $"{h.Button}={h.Label}")));
            foreach (var gesture in new[] { "Menu", "X", "Shift+F10", "Right-click" })
            {
                if (!foreground.IsOverlayForeground || presenter.HasTransientControl || FocusedIndex(list) != index)
                    throw new InvalidOperationException($"Lost focus before {section} {index} {gesture}");
                if (gesture == "Shift+F10") NativeContextProbeInput.Keyboard(true);
                else if (gesture == "Right-click") await NativeContextProbeInput.RightClickAsync(poster);
                else
                {
                    var key = gesture == "Menu" ? ControllerButton.Menu : ControllerButton.X;
                    await presenter.HandleControllerButtonAsync(key);
                    await presenter.HandleControllerButtonAsync(key, ControllerEventPhase.Released);
                }
                await Until(() => presenter.HasTransientControl && (Focus().Contains(".Context.", StringComparison.Ordinal) ||
                    Focus().StartsWith(toolbar, StringComparison.Ordinal)));
                var opened = Focus();
                if (opened.StartsWith(toolbar, StringComparison.Ordinal) != (gesture == "Menu"))
                    throw new InvalidOperationException($"{section} {index} {gesture} opened {opened}");
                await presenter.HandleControllerButtonAsync(ControllerButton.B);
                await presenter.HandleControllerButtonAsync(ControllerButton.B, ControllerEventPhase.Released);
                // Back revokes command authority synchronously. The native flyout
                // can still be closing and returning focus on the following frame.
                await Until(() => !presenter.HasTransientControl && FocusedIndex(list) == index &&
                    !VisualTreeHelper.GetOpenPopupsForXamlRoot(presenter.XamlRoot).Any(p => p.IsOpen));
                navigationChecks.Add($"{section} {index}: {gesture} opened {opened}, Back restored poster");
            }
        }

        var more = presenter.PlayerControlForValidation("playnite-library.library.menu") as Button
            ?? throw new InvalidOperationException($"{section} has no active More button");
        foreach (var gesture in new[] { "Click", "Right-click", "Shift+F10" })
        {
            if (!foreground.IsOverlayForeground || presenter.HasTransientControl)
                throw new InvalidOperationException($"Lost foreground before {section} More {gesture}");
            if (gesture == "Click") await NativeContextProbeInput.LeftClickAsync(more, new(more.ActualWidth / 2, more.ActualHeight / 2));
            else if (gesture == "Right-click") await NativeContextProbeInput.RightClickAsync(more);
            else NativeContextProbeInput.Keyboard(true);
            await Until(() => presenter.HasTransientControl && Focus() == toolbar + "settings");
            await presenter.HandleControllerButtonAsync(ControllerButton.B);
            await presenter.HandleControllerButtonAsync(ControllerButton.B, ControllerEventPhase.Released);
            await Until(() => !presenter.HasTransientControl && ReferenceEquals(FocusManager.GetFocusedElement(presenter.XamlRoot), more));
            navigationChecks.Add($"{section}: {gesture} directly opened More, Back restored the button");
        }
        presenter.FocusTrace = null;
        presenter.NavigationObserved = null;
        rows.NavigationTrace = null;
    }

    private static int? FocusedIndex(ListViewBase view)
    {
        for(var current=FocusManager.GetFocusedElement(view.XamlRoot) as DependencyObject;current is not null;
            current=VisualTreeHelper.GetParent(current))
            if(current is Control control&&view.IndexFromContainer(control) is var index&&index>=0)return index;
        return null;
    }
    private async Task Until(Func<bool> condition)
    {
        var timer=Stopwatch.StartNew();
        while(!condition())
        {
            if(failure is not null)throw failure;
            if(timer.Elapsed.TotalSeconds>30)throw new TimeoutException("Performance fixture did not become ready.");
            await Task.Delay(25,lifetime.Token);
        }
    }
    private static IEnumerable<ViewNode> Nodes(ViewNode node)=>new[]{node}.Concat(node.Children.SelectMany(Nodes));
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
}
