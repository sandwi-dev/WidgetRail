using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Collections;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // No foreground registration or input injection. Measure committed views
    // independently of compositor presentation and physical controller timing.
    internal static async Task MeasureReturnsAsync(Window window, string installation, List<object> samples, bool settle,
        string? libraryFixture)
    {
        var profile = Path.GetFullPath("return-profile");
        if (Directory.Exists(profile)) throw new IOException("Use a new measurement directory.");
        Directory.CreateDirectory(profile);
        Diagnostics.StartupTiming.Attach(profile);
        var watch = Stopwatch.StartNew();
        using var process = Process.GetCurrentProcess();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var installed = Path.Combine(profile, "widgets");
        if (libraryFixture != null)
        {
            var fixture = Path.GetFullPath(Path.Combine(libraryFixture, "fixture"));
            if (!File.Exists(Path.Combine(fixture, "fixture-owned")) ||
                !File.Exists(Path.Combine(fixture, "performance.json")))
                throw new ArgumentException("Expected the isolated performance library.");
            Environment.SetEnvironmentVariable("WRAIL_PLAYNITE_PROCESS_FIXTURE_ROOT", fixture);
            installed = Path.GetFullPath(Path.Combine(libraryFixture, "catalog"));
        }
        await using var page = new OverlayShellPage(new(Path.GetFullPath(installation), profile,
            installed, "settings"), initiallyVisible: false);
        var publications = 0;
        page.BridgeReady += () => page.owner!.Session.PresentationChanged += Count;
        void Count(object? sender, WidgetPresentationChangedEventArgs args) => Interlocked.Increment(ref publications);
        window.AppWindow.Resize(new(1440, 900));
        window.Content = page;
        await Wait(() => page.IsLoaded, "load");
        if (libraryFixture != null)
        {
            var scale = page.XamlRoot.RasterizationScale;
            window.AppWindow.Resize(new((int)(1360 * scale), (int)(940 * scale)));
            await Wait(() => page.ActualWidth > 1200 && page.ActualHeight > 800, "library size");
        }
        page.ConfigureProductionViewport(new(page.ActualWidth, page.ActualHeight));
        if (!page.NativeStartupIsIdle) throw new InvalidOperationException("Unexpected startup on hidden load.");
        Sample("hidden");
        var start = Stopwatch.GetTimestamp();
        page.SetVisible(true);
        await page.WaitForNativeStartupAsync().WaitAsync(deadline.Token);
        await Ready("settings");
        Sample("settings", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        using var bridge = Process.GetProcessById(page.owner!.ProcessId);
        if (libraryFixture != null)
        {
            await page.MeasureFixtureLibraryAsync(samples, settle ? Hide : null, deadline.Token);
            await Hide();
            Sample("library-dismiss", service: bridge);
            return;
        }
        var original = new Dictionary<string, WidgetViewPresenter>();
        original.Add("settings", page.surface!);
        for (var i = 0; i < 20; ++i)
        {
            var id = i % 3 == 0 ? "power" : i % 3 == 1 ? "marketplace" : "settings";
            start = Stopwatch.GetTimestamp();
            if (!await page.SelectAsync(id, enterWidget: false)) throw new InvalidOperationException("Failed switch to " + id);
            await Ready(id);
            var change = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (original.TryGetValue(id, out var prior) && prior != page.surface)
                throw new InvalidOperationException("Lost retained presenter for " + id);
            original[id] = page.surface!;
            await Hide();
            start = Stopwatch.GetTimestamp();
            page.SetVisible(true);
            await Ready(id);
            var reopen = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (original[id] != page.surface) throw new InvalidOperationException("Recreated presenter on reopen.");
            Sample("return", reopen, change, bridge);
        }
        await Hide();
        var idle = Stopwatch.StartNew();
        Sample("dismiss", service: bridge);
        if (settle)
            foreach (var seconds in new[] { 30, 130, 300 })
            {
                var delay = TimeSpan.FromSeconds(seconds) - idle.Elapsed;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, deadline.Token);
                Sample("idle-" + seconds, service: bridge);
            }

        async Task Hide()
        {
            page.SetVisible(false);
            await Wait(() => page.surface?.IsPresentationActive == false && page.transitions.CurrentCount == 1, "hide");
        }

        Task Ready(string id) => Wait(() => page.activeWidget == id && !page.switching &&
            page.surface?.IsGuidePresentationReady(requireFocus: false) == true &&
            page.retainedSurfaces[id].PresentedLifecycle == page.DesiredLifecycle, id);

        async Task Wait(Func<bool> ready, string phase)
        {
            var limit = watch.Elapsed + TimeSpan.FromSeconds(30);
            while (!ready())
            {
                if (page.RecoveryVisible && page.Retry.Visibility == Visibility.Visible || watch.Elapsed > limit)
                    throw new InvalidOperationException($"Presentation unavailable during {phase}, recovery={page.RecoveryVisible}");
                await Task.Delay(10, deadline.Token);
            }
        }

        void Sample(string phase, double? readyMs = null, double? changeMs = null, Process? service = null)
        {
            if (window.AppWindow.IsVisible) throw new InvalidOperationException("Measurement became visible.");
            var tree = page.retainedSurfaces.Values.SelectMany(s => ChoiceDescendants(s.Presenter)).ToArray();
            samples.Add(new
            {
                phase, elapsed = watch.ElapsedMilliseconds, readyMs, changeMs, page.activeWidget,
                scale = page.XamlRoot.RasterizationScale, surfaces = page.retainedSurfaces.Count,
                text = tree.OfType<TextBlock>().Count(), rows = tree.OfType<WidgetIndexedRowView>().Count(),
                motion = tree.OfType<WidgetMotionHost>().Count(),
                distinctGrids = tree.OfType<WidgetMotionHost>().Count(h => h.SurfaceLayer != h.Layer),
                publications = Volatile.Read(ref publications), allocated = GC.GetTotalAllocatedBytes(false),
                collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) },
                frontend = WorkerMemory.SampleTreeMember(process),
                bridge = service == null ? null : WorkerMemory.SampleTreeMember(service),
            });
        }
    }

    private async Task MeasureFixtureLibraryAsync(List<object> samples, Func<Task>? hideForIdle, CancellationToken token)
    {
        const string widget = "widgetrail.samples.playnite-library";
        const string details = "playnite-library.details.";
        var session = owner!.Session;
        SetForeground(true);
        await Until("catalog", () => catalogItems.Any(d => d.Id == widget));
        if (!await SelectAsync(widget)) throw new InvalidOperationException("Could not start fixture.");
        IEnumerable<ViewNode> Nodes(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(Nodes));
        ViewNode? Find(string action) => surface?.CurrentBinding is { } b
            ? Nodes(b.View.Root).FirstOrDefault(n => n.ActionId == action) : null;
        string? Tab() => surface?.CurrentBinding is { } b
            ? Nodes(b.View.Root).FirstOrDefault(n => n.Id == details + "tab.content")?.Transition?.Key : null;
        async Task Send(string action)
        {
            var node = Find(action) ?? throw new InvalidOperationException("Missing " + action);
            var binding = surface!.CurrentBinding!;
            await session.SendActionAsync(binding.Frame.Authority, new(action, node.Id,
                InputScopeId: binding.View.ActiveInputScopeId), token);
        }
        const string browse = "playnite-library.browse.open";
        await Until("home", () => Find(browse) != null);
        await Send(browse);
        GridView? Grid() => ChoiceDescendants(surface!).OfType<GridView>().FirstOrDefault(v => v.IsLoaded && v.Items.Count > 100);
        // The first realized container can still be a placeholder. Wait for
        // committed row authority and layout before asking WinUI to scroll.
        WidgetIndexedRow? RowAt(int position) => Grid()?.ContainerFromIndex(position) is Control container ?
            ChoiceDescendants(container).OfType<WidgetIndexedRowView>().FirstOrDefault()?.Row as WidgetIndexedRow : null;
        try
        {
            await Until("library viewport", () => Grid() is { ActualHeight: > 0 } current &&
                ChoiceDescendants(current).OfType<ScrollViewer>().Any(scroll => scroll.ScrollableHeight > 0));
        }
        finally
        {
            samples.Add(new { phase = "layout", ActualWidth, ActualHeight, activeWidget, switching,
                root = surface?.CurrentBinding?.View.Root.Id,
                grids = ChoiceDescendants(surface!).OfType<GridView>().Select(g => new { g.Items.Count,
                    g.IsLoaded, g.ActualWidth, g.ActualHeight, scrollable = ChoiceDescendants(g).OfType<ScrollViewer>()
                        .Select(s => s.ScrollableHeight).ToArray() }).ToArray() });
        }
        await Task.Delay(750, token);
        var ready = Grid()!;
        var scroll = ChoiceDescendants(ready).OfType<ScrollViewer>().First();
        samples.Add(new { phase = "viewport", scroll.VerticalOffset, scroll.ScrollableHeight,
            current = RowAt(0)?.Lease.IsCurrent, guide = surface!.IsGuidePresentationReady(requireFocus: false),
            transition = surface.TransitionPlayback?.IsCompleted,
            loaded = ChoiceDescendants(ready).OfType<WidgetIndexedRowView>().Count(v => v.Row != null) });
        await Until("populated library", () => ChoiceDescendants(Grid()!).OfType<WidgetIndexedRowView>()
            .Any(v => v.Row is WidgetIndexedRow { Lease.IsCurrent: true }));
        var library = Grid()!;
        var index = library.Items.Count / 2;
        double Offset() => ChoiceDescendants(Grid()!).OfType<ScrollViewer>().First().VerticalOffset;
        samples.Add(new { phase = "library-ready", index, offset = Offset(), count = library.Items.Count });
        // A raw scroll can be undone by the pending entry focus. Ask the host
        // to focus and reveal the exact item using its published query.
        var view = ChoiceDescendants(surface).OfType<WidgetIndexedCollectionView>().Single(v => v.NativeView == library);
        var binding = surface.CurrentBinding!;
        var declaration = Nodes(binding.View.Root).Single(n => n.IndexedCollection?.Count == library.Items.Count);
        var source = declaration.IndexedCollection!;
        var range = await session.ReadIndexedRangeAsync(binding.Frame.Authority, declaration.Id, source,
            index, 1, cancellationToken: token);
        var key = range.Items.Single().Key;
        if (!view.Enter(new(declaration.Id, source.SourceId, source.QueryGeneration, key, index)))
            throw new InvalidOperationException("The library refused an exact focus target.");
        WidgetIndexedRow? Row() => RowAt(index);
        try { await Until("deep row", () => view.FocusedRow()?.Item.Key == key &&
            Row() is { Lease.IsCurrent: true, Item.Root.ActionId: details + "open" }); }
        finally
        {
            samples.Add(new { phase = "deep", offset = Offset(), current = Row()?.Lease.IsCurrent,
                sameGrid = ReferenceEquals(library, Grid()), bound = library.ContainerFromIndex(index) != null });
        }
        var item = (Control)library.ContainerFromIndex(index);
        await Task.Delay(250, token);
        var frame = surface!.CurrentBinding!.Frame;
        var offset = Offset();
        samples.Add(new { phase = "scrolled", index, offset, count = library.Items.Count });
        if (offset <= 0 || view.FocusedRow()?.Item.Root.ActionId != details + "open" ||
            view.FocusedRow()?.Item.Key != key || !await view.InvokeFocusedInputAsync(ControllerButton.A, ControllerEventPhase.Pressed))
            throw new InvalidOperationException("Expected the game details action on the focused row.");
        await Until("details", () => Tab() == "description");
        await Task.Delay(800, token);
        foreach (var tab in new[] { "information", "description", "activity", "description",
            "information", "description", "activity", "description" })
        {
            var hits = surface.PageCacheHits;
            var start = Stopwatch.GetTimestamp();
            await Send(details + "tab." + tab);
            await Until(tab, () => Tab() == tab);
            var commitMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            await Task.Delay(600, token);
            samples.Add(new { phase = tab, commitMs, hits = surface.PageCacheHits - hits,
                cached = surface.CachedPageCount, artwork = ChoiceDescendants(surface).OfType<WidgetArtworkView>().Count(a => a.Source != null),
                rows = ChoiceDescendants(surface).OfType<WidgetIndexedRowView>().Count() });
        }
        var beforeBack = surface.PageCacheHits;
        await Send(details + "close");
        await Until("library return", () => Grid() != null && Tab() == null);
        await Task.Delay(600, token);
        samples.Add(new { phase = "back", hits = surface.PageCacheHits - beforeBack, offset = Offset(),
            retained = ReferenceEquals(library, Grid()), count = Grid()!.Items.Count, bound = Row() != null,
            sameWorker = surface.CurrentBinding!.Frame.Authority.WorkerRun == frame.Authority.WorkerRun });
        await Until("restored row", () => Row() is { Lease.IsCurrent: true } current && current.Item.Key == key);
        if (Math.Abs(offset - Offset()) > Math.Max(1, item.ActualHeight) ||
            surface.CurrentBinding!.Frame.Authority.WorkerRun != frame.Authority.WorkerRun)
            throw new InvalidOperationException("The library position or worker changed.");
        samples.Add(new { phase = "restored", index, count = library.Items.Count, offset = Offset() });

        if (hideForIdle != null)
        {
            // Stay within the widget's 300-second retention policy. The indexed
            // lease must be live again before the player can use the row.
            await hideForIdle();
            await Task.Delay(TimeSpan.FromSeconds(130), token);
            var resumed = Stopwatch.GetTimestamp();
            SetVisible(true);
            SetForeground(true);
            await Until("library after idle", () => surface?.IsPresentationActive == true &&
                Row() is { Lease.IsCurrent: true } current && current.Item.Key == key);
            var readyMs = Stopwatch.GetElapsedTime(resumed).TotalMilliseconds;
            await Task.Delay(600, token);
            var retained = ReferenceEquals(library, Grid());
            var sameWorker = surface!.CurrentBinding!.Frame.Authority.WorkerRun == frame.Authority.WorkerRun;
            samples.Add(new { phase = "library-resume", readyMs, index, offset = Offset(), retained, sameWorker });
            if (!sameWorker || !retained || Math.Abs(offset - Offset()) > Math.Max(1, item.ActualHeight) ||
                Row() is not { Lease.IsCurrent: true } live || live.Item.Key != key)
                throw new InvalidOperationException("The library lost its worker, view or current row after idle.");
        }

        async Task Until(string phase, Func<bool> condition)
        {
            var started = Stopwatch.GetTimestamp();
            while (!condition())
            {
                if (Stopwatch.GetElapsedTime(started).TotalSeconds > 15)
                    throw new TimeoutException("Waiting for " + phase);
                await Task.Delay(15, token);
            }
        }
    }
}
