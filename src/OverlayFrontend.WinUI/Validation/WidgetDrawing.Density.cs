using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class LineGraphValidationPage
{
    private static async Task CheckDensityAsync(StackPanel root, ShellChromePalette palette, List<string> checks)
    {
        using var process = Process.GetCurrentProcess();
        long Memory() { process.Refresh(); return process.PrivateMemorySize64 / 1024; }
        static DrawingDefinition Build(int count, int points, bool curves = false) => new(100, 50,
            Enumerable.Range(0, count).Select(i => new DrawingLayer("p" + i, DrawingShape.Path, Stroke: DrawingPaint.Foreground,
                Commands: Enumerable.Range(0, points).Select(j => new DrawingCommand(
                    j == 0 ? DrawingVerb.Move : curves ? DrawingVerb.Cubic : DrawingVerb.Line,
                    j % 100, (j + i) % 50)).ToArray())).ToArray());

        foreach (var (layers, points, curves) in new[] { (4, 8, false), (16, 32, false), (64, 32, false),
            (1, 2048, false), (1, 2048, true) })
        {
            var scene = Build(layers, points, curves);
            long before = Memory();
            var mount = Stopwatch.StartNew();
            var views = Enumerable.Range(0, 16).Select(i => new WidgetDrawing { Width = 100, Height = 50 }).ToArray();
            foreach (var view in views) view.Apply(scene, palette);
            if (curves && views[0].GeometryOf("p0") is not Microsoft.UI.Xaml.Media.PathGeometry
                { Figures: [{ Segments: [Microsoft.UI.Xaml.Media.PolyBezierSegment { Points.Count: 6141 }] }] })
                throw new InvalidOperationException("Batched cubic path lost control points");
            checks.Add($"16 simultaneous {layers}x{points} curves={curves} initial realization {mount.Elapsed.TotalMilliseconds:F2}ms private delta {Memory()-before}KiB");
            foreach (var view in views) view.Retire();
            await Task.Delay(60);
        }
        var repeated = Build(4, 8);
        foreach (var optimized in new[] { false, true, false, true })
        {
            var panel = new StackPanel();
            var scroller = new ScrollViewer { Content = panel, Width = 200, Height = 180 };
            root.Children.Insert(0, scroller);
            var before = Memory();
            var watch = Stopwatch.StartNew();
            var rows = new List<WidgetDrawing>();
            for (int i = 0; i < 128; i++)
            {
                var row = new WidgetDrawing { Width = 100, Height = 30, DeferUntilVisible = optimized };
                row.Apply(repeated, palette);
                rows.Add(row);
                panel.Children.Add(row);
            }
            scroller.UpdateLayout();
            var mount = watch.Elapsed.TotalMilliseconds;
            await Task.Delay(180);
            var first = rows.Count(r => r.LayerCount != 0);
            if (optimized && (first is < 2 or > 12 || ReferenceEquals(rows[0].GeometryOf("p0"), rows[1].GeometryOf("p0"))))
                throw new InvalidOperationException($"Unexpected realization or shared native ownership ({first})");
            var samples = new List<double>();
            for (int offset = 0; offset < 128; offset += 6)
            {
                watch.Restart();
                scroller.ChangeView(null, offset * 30, null, true);
                scroller.UpdateLayout();
                samples.Add(watch.Elapsed.TotalMilliseconds);
                await Task.Delay(32);
            }
            await Task.Delay(120);
            if (rows.Last().LayerCount != 4) throw new InvalidOperationException("Last drawing did not materialize");
            samples.Sort();
            checks.Add($"128 rows optimized={optimized} initial {first} mount {mount:F2}ms scroll UI p95 {samples[^2]:F2}ms private delta {Memory()-before}KiB");
            foreach (var view in rows) view.Retire();
            root.Children.Remove(scroller);
            await Task.Delay(150);
        }
    }
}
