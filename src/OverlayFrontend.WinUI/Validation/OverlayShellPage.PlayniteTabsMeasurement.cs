using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Collections;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// Opt-in measurement of the real library. Only open a verified details
// action and change tabs. Do not launch games or log titles or artwork.
internal sealed partial class OverlayShellPage
{
    internal void EnablePlayniteTabsMeasurement(string path)
    {
        Loaded += Run;
        async void Run(object sender, RoutedEventArgs args)
        {
            Loaded -= Run;
            var results = new List<object>();
            var inputTrace = new List<string>();
            const string widget = "widgetrail.samples.playnite-library";
            const string prefix = "playnite-library.details.";
            var stage = "startup";
            bool matched = false;
            var timer = new Stopwatch();
            double prior = 0, maxGap = 0, firstRows = 0;
            double start = 0, end = 0, inMotionGap = 0;
            int overlap = 0;
            int rows = 0, frames = 0;
            long stamp = 0;
            void Frame(object? s, object e)
            {
                var now = timer.Elapsed.TotalMilliseconds;
                if (surface?.TransitionPlayback is { IsCompleted: false })
                {
                    if (start == 0) start = now;
                    else inMotionGap = Math.Max(inMotionGap, now - prior);
                    end = now;
                }
                maxGap = Math.Max(maxGap, now - prior);
                prior = now;
                frames++;
            }
            try
            {
                if (startup != null) await startup;
                if (options.InitialWidgetId != widget || owner == null) throw new InvalidOperationException();
                await SelectAsync(widget, true);
                var wanted = Environment.GetEnvironmentVariable("WRAIL_MEASURE_TITLE");
                WidgetIndexedCollectionView? library = null;
                int itemIndex = -1;
                await Wait("real library", () =>
                {
                    if (!MainFocusEnabled || surface?.CurrentBinding == null) return false;
                    foreach (var view in ChoiceDescendants(surface).OfType<WidgetIndexedCollectionView>())
                    {
                        if (!view.IsLoaded || view.ActualWidth <= 0) continue;
                        var list = view.NativeView;
                        for (int i = 0; i < Math.Min(40, list.Items.Count); i++)
                        {
                            if (list.ContainerFromIndex(i) is not Control { IsLoaded: true, IsEnabled: true } container) continue;
                            var row = ChoiceDescendants(container).OfType<WidgetIndexedRowView>().FirstOrDefault()?.Row as WidgetIndexedRow;
                            if (row?.Item.Root is not { ActionId: "playnite-library.details.open" } root) continue;
                            if (wanted != null && root.AccessibilityLabel?.Contains(wanted, StringComparison.OrdinalIgnoreCase) != true) continue;
                            matched = wanted != null;
                            library = view;
                            itemIndex = i;
                            return true;
                        }
                    }
                    return false;
                });
                var game = (Control)library!.NativeView.ContainerFromIndex(itemIndex);
                if (!game.Focus(FocusState.Keyboard) || library.FocusedRow()?.Item.Root.ActionId != "playnite-library.details.open")
                    throw new InvalidOperationException("No safe details action");
                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                await Wait("details", () => Tab() == "description");
                await Task.Delay(1800);
                foreach (var key in new[] { "information", "description", "information", "description",
                    "information", "description", "activity", "description", "activity", "description", "activity", "description" })
                {
                    stage = key;
                    var binding = surface!.CurrentBinding!;
                    var tab = Nodes(binding.View.Root).First(n => n.ActionId == prefix + "tab." + key);
                    stage = "dispatch " + key;
                    prior = maxGap = firstRows = 0;
                    frames = rows = 0;
                    stamp = GC.GetTotalAllocatedBytes();
                    var hits = surface.PageCacheHits;
                    start = end = inMotionGap = overlap = 0;
                    WidgetIndexedRowView.ObservePaint = () =>
                    {
                        if (surface.TransitionPlayback is { IsCompleted: false }) overlap++;
                        if (++rows == 1) firstRows = timer.Elapsed.TotalMilliseconds;
                    };
                    timer.Restart();
                    CompositionTarget.Rendering += Frame;
                    await owner.Session.SendActionAsync(binding.Frame.Authority,
                        new(tab.ActionId!, tab.Id, InputScopeId: binding.View.ActiveInputScopeId), lifetime.Token);
                    await Wait(key, () => Tab() == key);
                    var committed = timer.Elapsed.TotalMilliseconds;
                    await Task.Delay(600);
                    CompositionTarget.Rendering -= Frame;
                    WidgetIndexedRowView.ObservePaint = null;
                    results.Add(new { key, committed, firstRows, rows, maxGap, frames, start, end, overlap, inMotionGap, hit = surface.PageCacheHits > hits,
                        allocated = GC.GetTotalAllocatedBytes() - stamp });
                }
                if (Environment.GetCommandLineArgs().Contains("--measure-tab-input"))
                {
                    async Task Press(ControllerButton b)
                    {
                        await RouteButtonAsync(b, ControllerEventPhase.Pressed);
                        await RouteButtonAsync(b, ControllerEventPhase.Released);
                    }
                    for (int i = 0; i < 4; ++i)
                    {
                        await Press(ControllerButton.RightBumper);
                        await Wait("interrupt home", () => Tab() == "information");
                        await Press(ControllerButton.LeftBumper);
                        await Wait("interrupt information", () => Tab() == "description");
                    }
                    var home = Nodes(surface!.CurrentBinding!.View.Root).Single(n => n.ActionId == prefix + "tab.description");
                    surface.NavigationObserved = inputTrace.Add;
                    inputTrace.Add("homeDown=" + home.Focus?.Down);
                    await Wait("focus home", () => surface.FocusHostTarget(home.Id));
                    void Direction(bool down)
                    {
                        var input = WidgetRail.OverlayPlatformClient.ControllerFrame.Create();
                        input.Connected = 1;
                        input.DpadNavigation = new()
                        {
                            Direction = down ? WidgetRail.OverlayPlatformClient.NavigationDirection.Down : WidgetRail.OverlayPlatformClient.NavigationDirection.Up,
                            Phase = WidgetRail.OverlayPlatformClient.NavigationPhase.Pressed
                        };
                        Receive(input);
                    }
                    var list = surface.MeasurementList(prefix + "timeline") ?? throw new InvalidOperationException("Missing timeline");
                    string? FocusId() => list.FocusedRow()?.Item.Key;
                    inputTrace.Add(surface.TabTargetState(prefix + "timeline"));
                    if (Environment.GetCommandLineArgs().Contains("--mounted"))
                        await Wait("mounted", () => list.IsLoaded && list.ActualWidth > 0);
                    Direction(true);

                    await Wait("focus first activity", () => FocusId() != null);
                    var count = Nodes(surface.CurrentBinding!.View.Root).Single(n => n.Id == prefix + "timeline").IndexedCollection!.Count;
                    var first = FocusId();
                    int steps = Math.Min(10, count - 1);
                    foreach (var down in new[] { true, false })
                    for (int i = 0; i < steps; ++i)
                    {
                        var old = FocusId();
                        Direction(down);
                        await Wait($"activity {down} {i}", () => FocusId() != null && FocusId() != old);
                    }
                    if (FocusId() != first) throw new InvalidOperationException("Changed occurrence on return");
                    surface.NavigationObserved = null;
                    await Press(ControllerButton.B);
                    await Wait("exit modal", () => Tab() == null && surface.CanLeaveRootScope);
                }
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = true, matched, inputTrace, results }));
            }
            catch (Exception ex)
            {
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = false, stage, matched,
                    error = ex.GetType().Name, inputTrace, focus = FocusManager.GetFocusedElement(XamlRoot) is FrameworkElement e
                        ? AutomationProperties.GetAutomationId(e) : null, results }));
            }
            finally { CompositionTarget.Rendering -= Frame; WidgetIndexedRowView.ObservePaint = null; }
            string? Tab() => Nodes(surface!.CurrentBinding!.View.Root).FirstOrDefault(n => n.Id == prefix + "tab.content")?.Transition?.Key;
            async Task Wait(string name, Func<bool> check)
            {
                stage = name;
                var elapsed = Stopwatch.StartNew();
                while (!check())
                {
                    if (elapsed.Elapsed.TotalSeconds > 15) throw new TimeoutException();
                    await Task.Delay(name == "real library" ? 200 : 15, lifetime.Token);
                }
            }
            static IEnumerable<ViewNode> Nodes(ViewNode root)
            { yield return root; foreach (var n in root.Children) foreach (var child in Nodes(n)) yield return child; }
        }
    }
}
