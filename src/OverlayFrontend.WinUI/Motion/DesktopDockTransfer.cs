using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using Windows.Foundation;

namespace WidgetRail.OverlayFrontend.WinUI.Motion;

// Clip-free, noninteractive paint of the actual rail. A visual surface references
// the icon below the hidden tray ancestor. No bitmap readback or second artwork load.
internal sealed class DesktopDockTransfer : IDisposable
{
    private readonly Canvas canvas;
    private readonly Visual surface, tray;
    private readonly WidgetCompositionMotion motion;
    private readonly List<WidgetMotionPlayback> parts = [];
    private readonly List<(Grid Host, CompositionVisualSurface Source, CompositionSurfaceBrush Brush, SpriteVisual Paint)> copies = [];
    private readonly float trayOpacity, surfaceOpacity;
    private bool disposed;
    internal int Count => copies.Count;

    internal DesktopDockTransfer(Canvas layer, UIElement surface, UIElement tray)
    {
        canvas = layer;
        // A zero XAML opacity prunes the subtree from the render walk,
        // leaving descendant composition surfaces empty. Hide only the
        // ancestor in the compositor while XAML keeps the sources mounted.
        this.tray = ElementCompositionPreview.GetElementVisual(tray);
        this.surface = ElementCompositionPreview.GetElementVisual(surface);
        trayOpacity = this.tray.Opacity;
        surfaceOpacity = this.surface.Opacity;
        motion = new(ElementCompositionPreview.GetElementVisual(layer).Compositor, layer.DispatcherQueue);
    }

    private readonly List<CompositionObject> resources = [];
    private Action? animateBackground;
    private Action? blendDestination;
    internal bool HasDestination => blendDestination != null;

    // Compact tiles already animate to their exact targets. Dissolving the
    // whole island duplicates moving glyphs and masks them if a package icon
    // has not finished painting. Only blend the slots with a different layout.
    internal void BlendDestination(DesktopDockStrip strip, Rect bounds, TimeSpan duration)
    {
        var source = ElementCompositionPreview.GetElementVisual(strip.Panel);
        var compositor = surface.Compositor;
        if (source.Compositor != compositor) return;
        var scale = bounds.Height / strip.Height;
        foreach (var slot in strip.Layout.Slots)
        {
            if (slot.Width <= 64) continue;
            var left = slot.X - strip.Offset;
            var right = Math.Min(left + slot.Width, strip.Layout.Viewport);
            left = Math.Max(0, left);
            if (right <= left) continue;
            var x = 12 + left;
            var y = 6 + slot.Y;
            var host = new Grid { Width = (right - left) * scale, Height = slot.Height * scale };
            Canvas.SetLeft(host, bounds.Left + x * scale);
            Canvas.SetTop(host, bounds.Top + y * scale);
            canvas.Children.Add(host);
            var image = compositor.CreateVisualSurface();
            var brush = compositor.CreateSurfaceBrush(image);
            var sprite = compositor.CreateSpriteVisual();
            copies.Add((host, image, brush, sprite));
            image.SourceVisual = source;
            image.SourceOffset = new((float)x, (float)y);
            image.SourceSize = new((float)(right - left), (float)slot.Height);
            brush.Stretch = CompositionStretch.Fill;
            sprite.Size = new((float)host.Width, (float)host.Height);
            sprite.Brush = brush;
            sprite.Opacity = 0;
            ElementCompositionPreview.SetElementChildVisual(host, sprite);
            blendDestination += () =>
            {
                using var fade = compositor.CreateScalarKeyFrameAnimation();
                fade.Duration = duration;
                fade.InsertKeyFrame(0, 0);
                fade.InsertKeyFrame(.55f, 0);
                fade.InsertKeyFrame(.96f, 1);
                fade.InsertKeyFrame(1, 1);
                sprite.StartAnimation(nameof(sprite.Opacity), fade);
            };
        }
    }

    internal void Background(Rect desktop, Rect overlay, ShellChromePalette palette, bool opening, TimeSpan duration)
    {
        // Animate the geometry, never the corner radius or stroke thickness.
        var host = new Grid { Width = canvas.ActualWidth, Height = canvas.ActualHeight };
        canvas.Children.Add(host);
        var compositor = surface.Compositor;
        var visual = compositor.CreateShapeVisual();
        var rectangle = compositor.CreateRoundedRectangleGeometry();
        var shape = compositor.CreateSpriteShape(rectangle);
        var fill = compositor.CreateColorBrush(palette.Surface with { A = 255 });
        var stroke = compositor.CreateColorBrush(palette.Text with { A = 52 });
        shape.FillBrush = fill;
        shape.StrokeBrush = stroke;
        shape.StrokeThickness = 1;
        rectangle.CornerRadius = new(22);
        visual.Shapes.Add(shape);
        visual.Size = new((float)host.Width, (float)host.Height);
        ElementCompositionPreview.SetElementChildVisual(host, visual);
        resources.AddRange((CompositionObject[])[visual, shape, rectangle, fill, stroke]);
        var from = opening ? desktop : overlay;
        var to = opening ? overlay : desktop;
        static Vector2 Size(Rect r) => new((float)r.Width - 1, (float)r.Height - 1);
        static Vector2 Origin(Rect r) => new((float)r.X + .5f, (float)r.Y + .5f);
        rectangle.Offset = Origin(from);
        rectangle.Size = Size(from);
        animateBackground = () =>
        {
            using var easing = compositor.CreateCubicBezierEasingFunction(new(1f / 3, 1), new(2f / 3, 1));
            void Animate(string name, Vector2 initial, Vector2 final)
            {
                using var change = compositor.CreateVector2KeyFrameAnimation();
                change.Duration = duration;
                change.InsertKeyFrame(0, initial);
                change.InsertKeyFrame(1, final, easing);
                rectangle.StartAnimation(name, change);
            }
            Animate(nameof(rectangle.Offset), Origin(from), Origin(to));
            Animate(nameof(rectangle.Size), Size(from), Size(to));
        };
    }

    internal void Copy(FrameworkElement tile, Rect? desktop, Rect overlay, bool opening, TimeSpan duration)
    {
        var host = new Grid();
        var source = ElementCompositionPreview.GetElementVisual(tile);
        var compositor = source.Compositor;
        var image = compositor.CreateVisualSurface();
        image.SourceVisual = source;
        image.SourceSize = new((float)tile.ActualWidth, (float)tile.ActualHeight);
        var brush = compositor.CreateSurfaceBrush(image);
        var sprite = compositor.CreateSpriteVisual();
        sprite.Size = new((float)overlay.Width, (float)overlay.Height);
        sprite.Brush = brush;
        copies.Add((host, image, brush, sprite));
        ElementCompositionPreview.SetElementChildVisual(host, sprite);
        Add(host, desktop, overlay, opening, duration);
    }

    private void Add(FrameworkElement host, Rect? desktop, Rect overlay, bool opening, TimeSpan duration)
    {
        host.Width = overlay.Width;
        host.Height = overlay.Height;
        Canvas.SetLeft(host, overlay.X);
        Canvas.SetTop(host, overlay.Y);
        canvas.Children.Add(host);
        var target = WidgetCompositionTarget.ForClippedDialog(host, new((float)overlay.Width, (float)overlay.Height));
        var pose = WidgetMotionPose.Identity with { Opacity = 0 };
        if (desktop is { } slot)
        {
            var dx = slot.X - overlay.X + (slot.Width - overlay.Width) / 2;
            var dy = slot.Y - overlay.Y + (slot.Height - overlay.Height) / 2;
            var sx = (float)(slot.Width / overlay.Width);
            var sy = (float)(slot.Height / overlay.Height);
            var uniform = Math.Clamp(Math.Min(sx, sy), .75f, 1.1f);
            pose = WidgetMotionPose.Identity with { Translation = new((float)dx, (float)dy, 0),
                Scale = new(uniform, uniform, 1) };
        }
        var rest = WidgetMotionPose.Identity;
        var recipe = opening ? new WidgetMotionRecipe(pose, rest, duration, WidgetMotionEasing.EaseOut)
            : new WidgetMotionRecipe(rest, pose, duration, WidgetMotionEasing.EaseOut);
        // Let the shell expand under host-only controls before revealing them.
        if (desktop == null)
            recipe = recipe with { Duration = duration * .34, Delay = opening ? duration * .66 : TimeSpan.Zero };
        parts.Add(new(target, recipe));
    }

    internal Task<WidgetMotionOutcome> Play()
    {
        if (parts.Count > WidgetCompositionMotion.MaximumTargets || copies.Count == 0)
            return Task.FromResult(WidgetMotionOutcome.Canceled);
        canvas.UpdateLayout();
        tray.Opacity = surface.Opacity = 0;
        animateBackground?.Invoke();
        blendDestination?.Invoke();
        return motion.PlayAsync(parts);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        motion.Dispose();
        foreach (var part in parts) part.Target.Dispose();
        foreach (var copy in copies)
        {
            ElementCompositionPreview.SetElementChildVisual(copy.Host, null);
            copy.Paint.Brush = null;
            copy.Source.SourceVisual = null;
            copy.Paint.Dispose();
            copy.Brush.Dispose();
            copy.Source.Dispose();
        }
        canvas.Children.Clear();
        foreach (var resource in resources) resource.Dispose();
        tray.Opacity = trayOpacity;
        surface.Opacity = surfaceOpacity;
    }
}
