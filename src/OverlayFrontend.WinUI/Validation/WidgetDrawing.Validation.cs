using System.Diagnostics;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetStyling;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using WidgetRail.OverlayFrontend.WinUI.Presentation;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation
{
    internal sealed partial class WidgetDrawing
    {
        internal object GeometryOf(string id) => layers[id].Shape is Microsoft.UI.Xaml.Shapes.Path path
            ? path.Data : layers[id].Shape;
        internal int LayerCount => layers.Count;
        internal Windows.Foundation.Rect Bounds => clip.Rect;
        internal double DrawingScale => rasterizationScale;
        internal (double X, double Y) ScaleForTest => (scale.ScaleX, scale.ScaleY);
        internal (double X, double Y) OffsetForTest => (Canvas.GetLeft(scene), Canvas.GetTop(scene));
        internal double LastMarker => layers["marker"].Value.X;
        internal Windows.UI.Color MarkerColor => ((SolidColorBrush)layers["marker"].Shape.Stroke).Color;
        internal string ViewportEvidence => visibility.Diagnostics;
        internal bool Scheduled => timer?.IsEnabled == true;
        internal void BenchmarkApply(DrawingDefinition value, ShellChromePalette theme)
        {
            // Exercise every update synchronously, bypassing only burst coalescing.
            lastPaint = 0;
            Apply(value, theme);
        }
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Validation
{
    internal sealed partial class LineGraphValidationPage
    {
        private async Task CheckDrawingMotionAsync(StackPanel stack, DrawingDefinition scene, List<string> checks)
        {
            var full = AppearanceSettings.Default with { Motion = MotionPreference.Full };
            await using var sample = new WidgetViewPresenter(presentationOnly: true) { Width = 200, Height = 120 };
            sample.ApplyInheritedAppearance(full, true);
            stack.Children.Insert(0, sample);
            var pose = new WrssMotionPose(0, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0);
            var styles = new Dictionary<string, BridgeNodeRenderStyles>
            {
                ["surface"] = new()
                {
                    Base = new Dictionary<string, BridgeComputedStyleValue> { ["animation"] = new() { Text = "drawing-test infinite", Kind = WrssValueKind.Keyword } },
                    Focused = new Dictionary<string, BridgeComputedStyleValue>(), Pressed = new Dictionary<string, BridgeComputedStyleValue>(),
                    Animation = new("drawing-test", 800, "linear", (WrssMotionFrame[])[
                        new(0, pose, null), new(.5, pose with { Opacity = .6, OffsetX = 20 }, null), new(1, pose, null)])
                }
            };
            var item = new BridgeWidgetDescriptor { Id = "drawing", Name = "Drawing", InstanceId = "drawing.instance",
                RuntimeGeneration = "runtime", PresentationGeneration = "presentation", Icon = WidgetGlyph.Connection, PackageContentDigest = "" };
            void ApplyScene()
            {
                var snapshot = new ViewSnapshot { WidgetInstanceId = item.InstanceId, Sequence = ++sequence, ActiveInputScopeId = "surface",
                    Root = new() { Id = "surface", Kind = ViewNodeKind.Drawing, Drawing = scene } };
                sample.Apply(new(new(item.Id, item.RuntimeGeneration, item.PresentationGeneration, 1,
                    snapshot.WidgetInstanceId, sequence, snapshot.ActiveInputScopeId), item,
                    SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot)), styles));
            }
            ApplyScene();
            for (int attempt = 0; attempt < 50 && sample.RunningAnimations == 0; ++attempt) await Task.Delay(20);
            var element = Find<WidgetDrawing>(sample) ?? throw new InvalidOperationException("No native drawing");
            if (sample.RunningAnimations != 1) throw new InvalidOperationException(
                $"Visible drawing animation did not start, {sample.ElementStarts} starts, active {sample.IsPresentationActive}, " +
                $"host {sample.XamlRoot?.IsHostVisible}, {element.ActualWidth} x {element.ActualHeight}, " +
                $"clip {element.Bounds}, motion {element.MotionLayer.ActualWidth} x {element.MotionLayer.ActualHeight}, {sample.AnimationDiagnostics}");
            var starts = sample.ElementStarts;
            ApplyScene();
            if (sample.ElementStarts != starts) throw new InvalidOperationException("Unchanged drawing restarted");
            sample.ApplyInheritedAppearance(full with { Motion = MotionPreference.Reduced }, true);
            if (sample.RunningAnimations != 0) throw new InvalidOperationException("Reduced motion left a drawing animation active");
            sample.ApplyInheritedAppearance(full, true);
            if (Environment.GetCommandLineArgs().Contains("--validate-drawing-displays"))
                await CheckDrawingDisplaysAsync(sample, scene, item, styles, checks);
            if (Environment.GetCommandLineArgs().Contains("--validate-drawing-soak"))
            {
                await ObserveAsync(true);
                await sample.SetPresentationActiveAsync(false);
                sample.Visibility = Visibility.Collapsed;
                await ObserveAsync(false);
                sample.Visibility = Visibility.Visible;
                await sample.SetPresentationActiveAsync(true);
                await Task.Delay(200);
            }
            for (int i = 0; i < 50; ++i)
            {
                await sample.SetPresentationActiveAsync(false);
                if (sample.RunningAnimations != 0) throw new InvalidOperationException("Inactive drawing remained animated");
                await sample.SetPresentationActiveAsync(true);
                if (sample.RunningAnimations != 1) throw new InvalidOperationException("Reactivated drawing lost motion");
            }
            stack.Children.Remove(sample);
            await Task.Delay(100);
            if (sample.RunningAnimations != 0) throw new InvalidOperationException("Detached drawing remained animated");
            checks.Add("Presenter motion survives republication and 50 suspensions, stops under reduced motion and unload");

            async Task ObserveAsync(bool shown)
            {
                using var process = Process.GetCurrentProcess();
                var initialCpu = process.TotalProcessorTime;
                var initialMemory = process.PrivateMemorySize64;
                var count = sample.ElementStarts;
                var start = Stopwatch.GetTimestamp();
                for (int second = 0; second < 60; second++)
                {
                    await Task.Delay(1000);
                    if (sample.RunningAnimations != (shown ? 1 : 0) || sample.ElementStarts != count)
                        throw new InvalidOperationException($"Drawing visibility diverged at {second}s while shown={shown}");
                }
                process.Refresh();
                checks.Add(FormattableString.Invariant(
                    $"Shown={shown} elapsed={Stopwatch.GetElapsedTime(start).TotalSeconds:0.0}s restarts=0 CPU={(process.TotalProcessorTime - initialCpu).TotalMilliseconds:0}ms private delta={process.PrivateMemorySize64 - initialMemory}B"));
            }
        }

        private async Task CheckDrawingAsync(List<string> checks)
        {
            var palette = ShellChromePalette.Resolve(null, AppearanceSettings.Default);
            var drawing = new WidgetDrawing { Width = 300, Height = 120 };
            var marker = new DrawingLayer("marker", DrawingShape.Ellipse, Stroke: DrawingPaint.Text,
                StrokeWidth: 4, X: 426, Y: 136, Width: 54, Height: 54);
            var frame = new DrawingLayer("frame", DrawingShape.Rectangle, Stroke: DrawingPaint.Foreground,
                StrokeWidth: 5, X: 4, Y: 4, Width: 592, Height: 352, Radius: 20);
            var scene = new DrawingDefinition(600, 360, (DrawingLayer[])[frame, marker]);
            drawing.Apply(scene, palette);
            var stack = (StackPanel)Content;
            stack.Children.Add(drawing);
            await Task.Delay(120);
            var original = drawing.GeometryOf("marker");
            Check(drawing.Bounds is { X: 50, Y: 0, Width: 200, Height: 120 } &&
                original is Microsoft.UI.Xaml.Shapes.Ellipse && drawing.GeometryOf("frame") is Microsoft.UI.Xaml.Shapes.Rectangle,
                "Uniform fit and centered clipping in the SVG view box");
            Check(!drawing.IsHitTestVisible && !drawing.IsTabStop &&
                outside.FocusState != FocusState.Unfocused, "Passive drawing retained keyboard focus");
            drawing.Apply(scene with { Layers = (DrawingLayer[])[marker with { X = 150, Opacity = .6 }, frame] }, palette);
            drawing.Apply(scene with { Layers = (DrawingLayer[])[marker with { X = 100 }] }, palette);
            drawing.Width = 100;
            await Task.Delay(120);
            Check(drawing.LayerCount == 1 && ReferenceEquals(original, drawing.GeometryOf("marker")) &&
                drawing.Bounds is { Width: 100, Y: 30, Height: 60 }, "Resize, reorder and coalesced removal retain geometry");

            drawing.BenchmarkApply(scene with { Stretch = DrawingStretch.Fill }, palette);
            Check(Math.Abs(drawing.ScaleForTest.X - 1d / 6) < .00001 && Math.Abs(drawing.ScaleForTest.Y - 1d / 3) < .00001 && drawing.Bounds.Width == 100 &&
                drawing.Bounds.Height == 120, $"Independent axis stretch {drawing.ScaleForTest} {drawing.Bounds}");
            drawing.BenchmarkApply(scene with { Stretch = DrawingStretch.UniformToFill }, palette);
            Check(Math.Abs(drawing.ScaleForTest.X - 1d / 3) < .00001 && Math.Abs(drawing.ScaleForTest.Y - 1d / 3) < .00001 && drawing.Bounds.Width == 100 &&
                drawing.OffsetForTest == (-50, 0), "Centered crop");
            drawing.BenchmarkApply(scene with { Stretch = DrawingStretch.None, Horizontal = GridCellAlignment.End }, palette);
            Check(drawing.ScaleForTest == (1, 1) && drawing.OffsetForTest == (-500, -120), "Native size aligned crop");
            drawing.BenchmarkApply(scene with { Stretch = DrawingStretch.Fill, FixedStroke = true }, palette);
            Check(original is Microsoft.UI.Xaml.Shapes.Ellipse { StrokeThickness: 4, Width: 13, Height: 22 } &&
                drawing.ScaleForTest == (1, 1), "Fixed stroke after anisotropic scaling");

            var old = new WidgetLineGraph(true) { Width = 152, Height = 26 };
            drawing.Width = 152;
            drawing.Height = 26;
            stack.Children.Add(old);
            await Task.Delay(100);
            var traces = Enumerable.Range(0, 2).Select(offset => new LineGraphDefinition(
                Enumerable.Range(0, 16).Select(i => new GraphPoint(i, (i * 13 + offset) % 100)).ToArray(),
                0, 15, 0, 100)).ToArray();
            var drawings = traces.Select(trace =>
            {
                var points = trace.Points.Select((sample, i) => new DrawingCommand(i == 0 ? DrawingVerb.Move : DrawingVerb.Line,
                    3 + sample.X * 146 / 15, 23 - sample.Value!.Value * .2)).ToArray();
                var end = points[^1];
                return new DrawingDefinition(152, 26, (DrawingLayer[])[
                    new("area", DrawingShape.Path, DrawingPaint.Foreground, Opacity: .17, Commands: (DrawingCommand[])[
                        ..points, new(DrawingVerb.Line, 149, 25), new(DrawingVerb.Line, 3, 25), new(DrawingVerb.Close)]),
                    new("trace", DrawingShape.Path, Stroke: DrawingPaint.Foreground, StrokeWidth: 1.75, Commands: points),
                    new("latest", DrawingShape.Ellipse, DrawingPaint.Foreground, X: end.X - 2.5, Y: end.Y - 2.5, Width: 5, Height: 5)]);
            }).ToArray();
            for (int run = 0; run < 3; run++)
            {
                Measure("graph", i => old.Apply(traces[i % 2]));
                Measure("drawing", i => drawing.BenchmarkApply(drawings[i % 2], palette));
                Measure("unchanged", i => drawing.BenchmarkApply(drawings[1], palette));
                await Task.Delay(40);
            }
            Check(drawing.GeometryOf("trace") is PathGeometry { Figures.Count: 1 } &&
                drawing.GeometryOf("latest") is Microsoft.UI.Xaml.Shapes.Ellipse, "Native history and latest point");
            drawing.Apply(scene, palette);
            drawing.Retire();
            await Task.Delay(80);
            Check(drawing.LayerCount == 0, "No pending drawing resurrected after retirement");
            stack.Children.Remove(old);
            stack.Children.Remove(drawing);
            WidgetDrawing.CheckSignalHandoff();
            checks.Add("Measured audio blends from fallback and releases old levels");
            await CheckDrawingMotionAsync(stack, scene, checks);
            if (Environment.GetCommandLineArgs().Contains("--drawing-scrubber"))
                await CheckScrubberAsync(stack, palette, checks);
            if (Environment.GetCommandLineArgs().Contains("--drawing-density"))
                await CheckDensityAsync(stack, palette, checks);

            void Check(bool condition, string name)
            {
                if (!condition) throw new InvalidOperationException(name);
                checks.Add(name);
            }
            void Measure(string name, Action<int> update)
            {
                const int count = 200;
                for (int i = 0; i < 10; i++) update(i);
                var samples = new double[count];
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < count; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    update(i);
                    samples[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                }
                var bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / count;
                Array.Sort(samples);
                checks.Add(FormattableString.Invariant(
                    $"{name} 16 points 152x26 DIP UI update only, n={count}, median={samples[100]:0.0}us p95={samples[189]:0.0}us managed={bytes}B"));
            }
        }
    }
}
