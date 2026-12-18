using System.Diagnostics;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using static WidgetRail.OverlayFrontend.WinUI.Shell.DesktopDockEdge;

namespace WidgetRail.OverlayFrontend.WinUI
{
    public sealed partial class MainWindow
    {
        // Compare the accessibility cursor signal with polling on the same short
        // trace. Only count notifications. Never record raw input or coordinates.
        private static async Task ProbeDesktopPointerAsync(nint bench, DesktopDockPreview dock, Point edge,
            Dictionary<string, object> readings)
        {
            var center = new Point(edge.X, dock.Bounds.Y + dock.Bounds.Height / 2);
            if (GetCursorPos(out var previous) == 0 || MouseDown) throw new InvalidOperationException("Pointer unavailable");
            Point? last = null;
            bool At(Point expected) => GetCursorPos(out var point) != 0 &&
                Math.Abs(point.X - expected.X) <= 1 && Math.Abs(point.Y - expected.Y) <= 1;
            void DemandTarget(Point point, nint target)
            {
                if (GetForegroundWindow() != bench || MouseDown || GetAncestor(WindowFromPoint(point), 2) != target ||
                    (last is { } here && !At(here))) throw new InvalidOperationException("Pointer or focus left owned target");
            }
            void Move(Point point, nint target)
            {
                DemandTarget(point, target);
                NativeContextProbeInput.MoveOnDockBench(point);
                last = point;
            }
            try
            {
                Move(center, bench);
                using var process = Process.GetCurrentProcess();
                async Task Idle(string mode)
                {
                    var cpu = process.TotalProcessorTime;
                    int samples = dock.Samples;
                    await Task.Delay(2000);
                    process.Refresh();
                    readings[mode + "Idle"] = new { ms = 2000, samples = dock.Samples - samples,
                        processCpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
                        privateMiB = Math.Round(process.PrivateMemorySize64 / 1048576d, 1) };
                }
                await Idle("disabled");
                foreach (bool byEvent in new[] { false, true })
                {
                    string mode = byEvent ? "event" : "sampled";
                    dock.Start(byEvent);
                    if (dock.Listening != byEvent) throw new InvalidOperationException("Detector failed to switch");
                    int initialSignals = dock.Signals;
                    int stationary = dock.Samples;
                    await Idle(mode);
                    if (byEvent)
                    {
                        if (dock.Samples != stationary || dock.TimerActive)
                            throw new InvalidOperationException("Idle dock kept sampling");
                        int initial = dock.Samples;
                        for (int n = 0; n < 120; n++)
                            Move(center with { X = center.X + n % 40 }, bench);
                        Move(center, bench);
                        await Task.Delay(180);
                        readings["burstDispatches"] = dock.Samples - initial;
                        if (dock.Visible || dock.TimerActive || dock.Samples == initial)
                            throw new InvalidOperationException("Rapid movement did not settle");
                    }
                    int before = dock.Samples;
                    Move(edge, bench);
                    await Task.Delay(60);
                    Move(center, bench);
                    await Task.Delay(32);
                    DemandTarget(center, bench);
                    NativeContextProbeInput.ClickOnDockBench();
                    await Task.Delay(320);
                    if (dock.Visible) throw new InvalidOperationException("Quick approach revealed the dock");
                    var timer = Stopwatch.StartNew();
                    Move(edge, bench);
                    while (!dock.Ready && timer.ElapsedMilliseconds < 1500) await Task.Delay(10);
                    if (!dock.Ready) throw new InvalidOperationException(mode + " cursor did not reveal dock");
                    readings[mode + "DwellAndRevealMs"] = timer.ElapsedMilliseconds;
                    Move(center, dock.Handle);
                    await Task.Delay(120);
                    DemandTarget(center, dock.Handle);
                    readings[mode + "Samples"] = dock.Samples - before;
                    if (byEvent)
                    {
                        // A partially shared edge can move the dwell target.
                        // The fixture's middle widget stays centered.
                        var tile = new Point(dock.Bounds.X + dock.Bounds.Width / 2, center.Y);
                        Move(tile, dock.Handle);
                        await Task.Delay(80);
                        DemandTarget(tile, dock.Handle);
                        readings["cursorNotifications"] = dock.Signals - initialSignals;
                        NativeContextProbeInput.ClickOnDockBench();
                        await Task.Delay(160);
                    }
                    dock.Stop();
                    await Task.Delay(80);
                }
            }
            finally
            {
                dock.Stop();
                if (last is { } here && At(here) && !MouseDown)
                    NativeContextProbeInput.RestoreDockPointer(previous);
            }
        }
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Validation
{
    internal static partial class NativeContextProbeInput
    {
        internal static void MoveOnDockBench(Point point)
        {
            DemandOwnForeground();
            SendPointerMove(new() { X = point.X, Y = point.Y });
        }

        internal static void ClickOnDockBench()
        {
            DemandOwnForeground();
            SendLeftButton(false);
            SendLeftButton(true);
        }

        internal static void RestoreDockPointer(Point point) => SetCursorPos(point.X, point.Y);
    }
}
