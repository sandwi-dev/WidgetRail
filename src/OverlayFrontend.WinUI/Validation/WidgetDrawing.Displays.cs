using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class LineGraphValidationPage
{
    // Rendering callback intervals are a UI-thread signal, not GPU present times.
    private static async Task CheckFrames(int display, List<string> checks)
    {
        var intervals = new List<double>();
        long last = 0;
        void Rendered(object? sender, object args)
        {
            var now = Stopwatch.GetTimestamp();
            if (last != 0) intervals.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
            last = now;
        }
        CompositionTarget.Rendering += Rendered;
        try { await Task.Delay(1800); }
        finally { CompositionTarget.Rendering -= Rendered; }
        if (intervals.Count == 0) throw new InvalidOperationException("No native rendering callbacks");
        intervals.Sort();
        checks.Add(FormattableString.Invariant(
            $"Display {display} peer visible, UI rendering intervals n={intervals.Count}, p50={intervals[intervals.Count / 2]:0.0}ms p95={intervals[(int)(intervals.Count * .95)]:0.0}ms over50ms={intervals.Count(t => t > 50)}"));
    }

    // Opt in with --validate-drawing-displays. The two windows belong to this
    // isolated fixture. Do not reposition a user's overlay or change display settings.
    private async Task CheckDrawingDisplaysAsync(WidgetViewPresenter main, DrawingDefinition scene,
        BridgeWidgetDescriptor item, Dictionary<string, BridgeNodeRenderStyles> styles, List<string> checks)
    {
        var screens = DisplayArea.FindAll();
        var app = App.Window.AppWindow;
        var start = app.Position;
        var size = app.Size;
        var full = AppearanceSettings.Default with { Motion = MotionPreference.Full, Contrast = ContrastPreference.Standard };
        var reduced = full with { Motion = MotionPreference.Reduced };
        var high = reduced with { Contrast = ContrastPreference.High };
        var mainDrawing = Find<WidgetDrawing>(main)!;
        var mainMarker = mainDrawing.GeometryOf("marker");
        var peer = new Window { Title = "Drawing validation" };
        // RenderTargetBitmap crops transparent margins to the ink bounds.
        // Put the drawing on an opaque test mat to measure the full letterbox.
        var mat = new Grid { Width = 280, Height = 120,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black) };
        var holder = new Grid();
        mat.Children.Add(holder);
        var scroll = new ScrollViewer
        {
            Width = 280, Height = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = new StackPanel { Children = { mat, new Border { Height = 180 } } },
        };
        peer.Content = new Grid { Children = { scroll } };
        await using var other = new WidgetViewPresenter(presentationOnly: true) { Width = 280, Height = 120 };
        var paint = new Dictionary<string, BridgeComputedStyleValue>
        {
            ["color"] = new() { Kind = WrssValueKind.Color, Text = "#ee4488" }
        };
        var peerStyles = new Dictionary<string, BridgeNodeRenderStyles>(styles)
        {
            ["body"] = new() { Base = paint, Focused = paint, Pressed = paint }
        };
        void Publish(double x)
        {
            var next = scene with { Layers = (DrawingLayer[])[
                new("clip-test", DrawingShape.Rectangle, DrawingPaint.Text, X: -80, Y: 100, Width: 760, Height: 8),
                scene.Layers[0], scene.Layers[1] with { X = x }] };
            var snapshot = new ViewSnapshot { WidgetInstanceId = item.InstanceId, Sequence = ++sequence,
                ActiveInputScopeId = "surface", Root = new() { Id = "surface", Kind = ViewNodeKind.Drawing, Drawing = next } };
            other.Apply(new(new(item.Id, item.RuntimeGeneration, item.PresentationGeneration, 1, snapshot.WidgetInstanceId,
                sequence, snapshot.ActiveInputScopeId), item, SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot)), peerStyles));
        }
        async Task Until(Func<bool> ready, string message)
        {
            for (int i = 0; i < 80; i++) { if (ready()) return; await Task.Delay(25); }
            throw new InvalidOperationException($"{message} main={main.AnimationDiagnostics} peer={other.AnimationDiagnostics}");
        }
        static void Place(AppWindow window, DisplayArea screen, int width, int height)
        {
            var bounds = screen.WorkArea;
            width = Math.Min(bounds.Width, width);
            height = Math.Min(bounds.Height, height);
            window.MoveAndResize(new(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height));
        }
        try
        {
            var initial = DisplayArea.GetFromWindowId(app.Id, DisplayAreaFallback.Nearest);
            var destination = initial;
            for (var i = 0; i < screens.Count; i++)
                if (screens[i].DisplayId != initial.DisplayId) { destination = screens[i]; break; }
            Place(peer.AppWindow, destination, 750, 400);
            other.ApplyInheritedAppearance(full, true);
            holder.Children.Add(other);
            Publish(150);
            peer.AppWindow.Show(false);
            await Until(() => other.RunningAnimations == 1 && main.RunningAnimations == 1, "Two simultaneous mounts");
            var overlay = Find<WidgetDrawing>(other)!;
            var shape = overlay.GeometryOf("marker");
            if (ReferenceEquals(shape, mainMarker) || overlay.LastMarker == mainDrawing.LastMarker)
                throw new InvalidOperationException("Drawing identity leaked between windows");
            checks.Add($"Concurrent drawings on independent XAML roots, {screens.Count} displays available");
            var otherStarts = other.ElementStarts;
            await main.SetPresentationActiveAsync(false);
            await Until(() => main.RunningAnimations == 0 && other.RunningAnimations == 1, "Independent suspension");
            if (other.ElementStarts != otherStarts) throw new InvalidOperationException("Visible peer restarted");
            await main.SetPresentationActiveAsync(true);
            await Until(() => main.RunningAnimations == 1, "Main drawing resumed");
            var mainStarts = main.ElementStarts;
            scroll.ChangeView(null, 175, null, true);
            await Until(() => scroll.VerticalOffset > 120 && other.RunningAnimations == 0, "Offscreen drawing retained motion");
            Publish(170);
            await Task.Delay(90);
            if (overlay.LastMarker != 150 || overlay.Scheduled)
                throw new InvalidOperationException("Offscreen update was painted");
            scroll.ChangeView(null, 0, null, true);
            await Until(() => other.RunningAnimations == 1 && overlay.LastMarker == 170, "Scroll return lost its update");
            checks.Add("Clipped offscreen drawing deferred motion and geometry until scrolled into view");
            peer.AppWindow.Hide();
            await Until(() => other.RunningAnimations == 0, "Hidden window retained animation");
            Publish(120);
            Publish(180);
            await Task.Delay(90);
            if (overlay.Scheduled || overlay.LastMarker != 170 || main.RunningAnimations != 1 || main.ElementStarts != mainStarts)
                throw new InvalidOperationException("Hidden updates escaped coalescing or interrupted main motion");
            peer.AppWindow.Show(false);
            await Until(() => other.RunningAnimations == 1 && overlay.LastMarker == 180, "Latest drawing on peer return");
            checks.Add("Independent window hide, main suspension, uninterrupted sibling and latest hidden update");
            other.ApplyInheritedAppearance(reduced, true);
            var standardColor = overlay.MarkerColor;
            other.ApplyInheritedAppearance(high, true);
            if (overlay.MarkerColor != ShellChromePalette.WindowColors().Foreground || standardColor == overlay.MarkerColor ||
                other.RunningAnimations != 0 || main.RunningAnimations != 1 || !ReferenceEquals(shape, overlay.GeometryOf("marker")))
                throw new InvalidOperationException("Contrast or reduced motion failed to stay local");
            other.ApplyInheritedAppearance(reduced, true);
            if (overlay.MarkerColor != standardColor) throw new InvalidOperationException("Original palette did not return");
            checks.Add("Contrast repaint preserves the marker and reduced motion is local");
            for (int i = 0; i < screens.Count; ++i)
            {
                var target = screens[i];
                Place(peer.AppWindow, target, 750, 400);
                await Until(() => DisplayArea.GetFromWindowId(peer.AppWindow.Id, DisplayAreaFallback.Nearest).DisplayId == target.DisplayId,
                    "Window did not reach target display");
                await Task.Delay(250);
                var nativeScale = overlay.XamlRoot.RasterizationScale;
                if (overlay.DrawingScale != nativeScale || !ReferenceEquals(shape, overlay.GeometryOf("marker")) ||
                    overlay.Bounds is not { X: 40, Y: 0, Width: 200, Height: 120 })
                    throw new InvalidOperationException($"Display {i} fit failed: {overlay.DrawingScale}, scale {nativeScale}, {overlay.Bounds}");
                await CheckPixels($"Display {i} native", nativeScale, false);
                if (i == 0)
                    foreach (var ratio in new[] { 1d, 1.5, 2d }) await CheckPixels("Explicit raster", ratio, true);
                other.ApplyInheritedAppearance(full, true);
                await Until(() => other.RunningAnimations == 1, "Peer did not resume after reduced motion");
                await CheckFrames(i, checks);
                other.ApplyInheritedAppearance(reduced, true);
            }

            async Task CheckPixels(string label, double scale, bool explicitSize)
            {
                var bitmap = new RenderTargetBitmap();
                if (explicitSize)
                {
                    // RenderAsync takes logical dimensions and still applies the attached XAML root scale.
                    var ratio = scale / mat.XamlRoot.RasterizationScale;
                    await bitmap.RenderAsync(mat, (int)Math.Round(280 * ratio), (int)Math.Round(120 * ratio));
                }
                else await bitmap.RenderAsync(mat);
                if (Math.Abs(bitmap.PixelWidth - 280 * scale) > 1 || Math.Abs(bitmap.PixelHeight - 120 * scale) > 1)
                    throw new InvalidOperationException($"{label} at {scale:P0} rendered {bitmap.PixelWidth}×{bitmap.PixelHeight}");
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                int ink = 0;
                for (int offset = 3; offset < pixels.Length; offset += 4)
                {
                    if (pixels[offset - 1] == 0 && pixels[offset - 2] == 0 && pixels[offset - 3] == 0) continue;
                    var x = offset / 4 % bitmap.PixelWidth;
                    if (x < 40 * scale - 1 || x >= 240 * scale + 1) throw new InvalidOperationException("Drawing escaped clip");
                    ink++;
                }
                if (ink < 100) throw new InvalidOperationException("Empty drawing after move");
                checks.Add($"{label} at {scale:P0}, {bitmap.PixelWidth}×{bitmap.PixelHeight}, clipped pixels={ink}");
            }
            other.ApplyInheritedAppearance(full, true);
            await Until(() => other.RunningAnimations == 1, "Peer did not resume after reduced motion");
            Place(app, destination, 900, 600);
            await Until(() => DisplayArea.GetFromWindowId(app.Id, DisplayAreaFallback.Nearest).DisplayId == destination.DisplayId,
                "Main window did not reach second display");
            await Task.Delay(250);
            if (!ReferenceEquals(mainMarker, mainDrawing.GeometryOf("marker")) || main.RunningAnimations != 1 ||
                other.RunningAnimations != 1 || mainDrawing.DrawingScale != mainDrawing.XamlRoot.RasterizationScale)
                throw new InvalidOperationException("Moving active drawing lost geometry or motion");
            holder.Visibility = Visibility.Collapsed;
            await Until(() => other.RunningAnimations == 0 && main.RunningAnimations == 1, "Collapsed ancestor retained motion");
            holder.Visibility = Visibility.Visible;
            await Until(() => other.RunningAnimations == 1, "Expanded ancestor did not resume");
            checks.Add("Active display crossing retains geometry, collapse and expansion affect only the peer");
            for (int i = 0; i < 50; i++)
            {
                Publish(100 + i);
                Publish(150 + i);
                holder.Children.Clear();
                await Until(() => other.RunningAnimations == 0, "Detached animation survived");
                holder.Children.Add(other);
                await Until(() => other.RunningAnimations == 1 && overlay.LastMarker == 150 + i, "Reattachment lost the latest update");
            }
            if (outside.FocusState == FocusState.Unfocused || main.RunningAnimations != 1)
                throw new InvalidOperationException("Peer reattachment stole keyboard focus or stopped main animation");
            checks.Add("50 peer detach and reattach cycles with pending updates preserved focus and sibling motion");

            // Replace the actual presentation authority without starting workers or brokers.
            for (int i = 0; i < 50; ++i)
            {
                var previous = Find<WidgetDrawing>(other)!;
                Publish(20);
                Publish(60);
                item = item with { RuntimeGeneration = "runtime-" + i, PresentationGeneration = "surface-" + i };
                Publish(200 + i);
                await Until(() => other.RunningAnimations == 1 &&
                    Find<WidgetDrawing>(other)?.LastMarker == 200 + i, "Replaced generation lost its drawing");
                if (previous.LayerCount != 0 || previous.Scheduled || main.RunningAnimations != 1)
                    throw new InvalidOperationException("Retired generation retained geometry or scheduled work");
            }
            checks.Add("50 authority replacements retired pending paints and geometry while the sibling continued");
        }
        finally
        {
            holder.Children.Clear();
            peer.Close();
            app.MoveAndResize(new(start.X, start.Y, size.Width, size.Height));
        }
    }
}
