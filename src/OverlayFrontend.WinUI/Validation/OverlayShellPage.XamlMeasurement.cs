using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Settings;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Validation
{
    // Only compiled into validation hosts. XAML locks the choice on startup.
    internal static class XamlTrial
    {
        internal static readonly XamlChangeId[] Flags = [XamlChangeId.IconNoGridOptimization,
            XamlChangeId.DeferContextFlyoutInit, XamlChangeId.OptimizeApplyStyles, XamlChangeId.DefaultStyleOptimizations];

        internal static void Configure(string change)
        {
            if (change == "control") return;
            if (!Enum.TryParse<XamlChangeId>(change, out var selected) ||
                !Flags.Contains(selected) || selected.ToString() != change)
                throw new ArgumentException($"Unknown XAML trial: {change}", nameof(change));
            XamlOptionalChanges.EnableChange(selected);
            if (!XamlOptionalChanges.IsChangeEnabled(selected))
                throw new InvalidOperationException($"Unavailable XAML change: {selected}");
        }
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Shell
{
    internal sealed partial class OverlayShellPage
    {
        [LibraryImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static partial uint GetCurrentThreadId();

        internal void MeasureXaml(string path, Action hide, Action show, Func<bool> shown, Func<bool> entered)
        {
            Loaded += Run;
            async void Run(object sender, RoutedEventArgs args)
            {
                Loaded -= Run;
                var phase = "startup";
                using var process = Process.GetCurrentProcess();
                var started = process.StartTime.ToUniversalTime();
                var measurements = new List<object>();
                var opens = new List<double>();
                var switches = new List<double>();
                var moves = new List<double>();
                var frames = new List<double>(1024);
                var flags = XamlTrial.Flags.ToDictionary(f => f.ToString(), f => XamlOptionalChanges.IsChangeEnabled(f));
                var startMs = 0d;
                string? error = null;
                async Task Wait(Func<bool> ready)
                {
                    var until = Environment.TickCount64 + 16000;
                    while (!ready())
                    {
                        if (Environment.TickCount64 > until) throw new TimeoutException(phase + " widget=" + activeWidget +
                            " visible=" + visible + " foreground=" + foreground + " switching=" + switching);
                        await Task.Delay(5, lifetime.Token);
                    }
                }
                async Task NextFrame()
                {
                    var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void Render(object? s, object a) => rendered.TrySetResult();
                    CompositionTarget.Rendering += Render;
                    try { await rendered.Task.WaitAsync(TimeSpan.FromSeconds(4), lifetime.Token); }
                    finally { CompositionTarget.Rendering -= Render; }
                }
                bool Ready(string id) => activeWidget == id && MainFocusEnabled &&
                    surface?.IsGuidePresentationReady(requireFocus: true) == true;
                try
                {
                    const string game = "widgetrail.samples.playnite-library";
                    await Wait(() => Ready(SettingsWidgetId));
                    await NextFrame();
                    startMs = (DateTime.UtcNow - started).TotalMilliseconds;
                    if (startup is not null) await startup;
                    await Wait(() => catalogItems.Any(item => item.Id == game) && entered());
                    await Task.Delay(350, lifetime.Token);
                    using var thread = process.Threads.Cast<ProcessThread>().Single(t => t.Id == GetCurrentThreadId());
                    async Task Measure(string name, Func<Task> body)
                    {
                        phase = name;
                        var cpu = thread.TotalProcessorTime;
                        var bytes = GC.GetAllocatedBytesForCurrentThread();
                        var total = GC.GetTotalAllocatedBytes();
                        var time = Stopwatch.GetTimestamp();
                        await body();
                        var seconds = Stopwatch.GetElapsedTime(time).TotalSeconds;
                        var allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
                        var allAllocated = GC.GetTotalAllocatedBytes() - total;
                        var cpuMs = (thread.TotalProcessorTime - cpu).TotalMilliseconds;
                        if (thread.Id != GetCurrentThreadId()) throw new InvalidOperationException("UI dispatcher changed.");
                        process.Refresh();
                        measurements.Add(new { name, seconds, cpuMs, allocated, allAllocated,
                            workingSet = process.WorkingSet64, privateBytes = process.PrivateMemorySize64 });
                    }

                    await Measure("reopen", async () =>
                    {
                        for (var i = 0; i < 3; i++)
                        {
                            hide();
                            await Wait(() => !shown());
                            await Task.Delay(100, lifetime.Token);
                            var start = Stopwatch.GetTimestamp();
                            show();
                            await Wait(() => shown() && Ready(SettingsWidgetId));
                            await NextFrame();
                            opens.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                            await Wait(entered);
                        }
                    });
                    async Task Switch(string id)
                    {
                        var before = Stopwatch.GetTimestamp();
                        var ready = SelectAsync(id, true);
                        await Wait(() => Ready(id));
                        await NextFrame();
                        switches.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
                        await ready;
                        await Task.Delay(200, lifetime.Token);
                    }
                    phase = "warmup";
                    await Switch(game);
                    await Switch(SettingsWidgetId);
                    switches.Clear();
                    await Measure("switch", async () =>
                    {
                        for (var i = 0; i < 5; i++) await Switch(i % 2 == 0 ? game : SettingsWidgetId);
                    });
                    phase = "library";
                    var frame = surface!.CurrentBinding!.Frame;
                    var tab = Nodes(frame.Snapshot.Root).First(n => n.ActionId == "playnite-library.browse.open");
                    await owner!.Session.SendActionAsync(frame.Authority, new(tab.ActionId!, tab.Id,
                        InputScopeId: frame.Snapshot.ActiveInputScopeId), lifetime.Token);
                    GridView? view = null;
                    await Wait(() => (view = ChoiceDescendants(surface).OfType<GridView>().FirstOrDefault(g => g.Items.Count >= 100))
                        ?.ContainerFromIndex(0) is Control { IsEnabled: true, IsLoaded: true });
                    var grid = view!;
                    var scroll = ChoiceDescendants(grid).OfType<ScrollViewer>().First();
                    await Task.Delay(550, lifetime.Token);
                    var columns = ((ItemsWrapGrid)grid.ItemsPanelRoot).MaximumRowsOrColumns;
                    if (!((Control)grid.ContainerFromIndex(0)).Focus(FocusState.Keyboard))
                        throw new InvalidOperationException("Could not focus first game.");
                    await Task.Delay(150, lifetime.Token);
                    await Measure("navigate", async () =>
                    {
                        for (var i = 1; i <= 16; i++)
                        {
                            var target = columns * (i <= 8 ? i : 16 - i);
                            var before = Stopwatch.GetTimestamp();
                            surface.MoveFocus(i <= 8 ? FocusNavigationDirection.Down : FocusNavigationDirection.Up);
                            await Wait(() => grid.ContainerFromIndex(target) is Control item && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), item));
                            await NextFrame();
                            moves.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
                            await Task.Delay(45, lifetime.Token);
                        }
                    });
                    await Measure("scroll", async () =>
                    {
                        var last = 0L;
                        void Observe(object? s, object a)
                        {
                            var time = Stopwatch.GetTimestamp();
                            if (last != 0) frames.Add(Stopwatch.GetElapsedTime(last, time).TotalMilliseconds);
                            last = time;
                        }
                        double peak = 0;
                        CompositionTarget.Rendering += Observe;
                        try
                        {
                            var timer = Stopwatch.StartNew();
                            while (timer.Elapsed.TotalSeconds < 3)
                            {
                                var fraction = 1 - Math.Abs(timer.Elapsed.TotalSeconds / 1.5 - 1);
                                scroll.ChangeView(null, Math.Min(3600, scroll.ScrollableHeight) * fraction, null, true);
                                await Task.Delay(8, lifetime.Token);
                                peak = Math.Max(peak, scroll.VerticalOffset);
                            }
                        }
                        finally { CompositionTarget.Rendering -= Observe; }
                        if (!foreground || peak < scroll.ViewportHeight || scroll.VerticalOffset > peak / 3 || frames.Count < 20)
                            throw new InvalidOperationException("Scroll trajectory or foreground lost.");
                    });
                    await Measure("settle", () => Task.Delay(500, lifetime.Token));
                }
                catch (Exception ex) { error = ex.ToString(); }
                await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(new { passed = error is null, phase, error, flags, startMs,
                    scale = XamlRoot?.RasterizationScale, opens, switches, moves, frames, measurements }));
                File.Move(path + ".tmp", path, overwrite: true);
            }
            static IEnumerable<ViewNode> Nodes(ViewNode n) => new[] { n }.Concat(n.Children.SelectMany(Nodes));
        }
    }
}
