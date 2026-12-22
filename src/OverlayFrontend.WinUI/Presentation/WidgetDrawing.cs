using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.WidgetProtocol;
using Shapes = Microsoft.UI.Xaml.Shapes;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

/// <summary>Each surface owns its geometry. Only the clipped interior participates in WRSS motion.</summary>
internal sealed partial class WidgetDrawing : UserControl
{
    // WinUI rejects attaching one PathGeometry to a second Path. Retain
    // geometry only on its original owner and defer offscreen list rows.
    internal bool DeferUntilVisible
    {
        get => visibility.RealizationMargin != 0;
        set
        {
            if (value == DeferUntilVisible) return;
            // EffectiveViewport can exclude the last partially revealed row
            // while keyboard focus scrolls a nested WRSS layout. Warm one row
            // of static geometry only. The motion observer has no margin.
            visibility.RealizationMargin = value ? 64 : 0;
            visibility.Refresh();
        }
    }
    private readonly Canvas viewport = new();
    private readonly Canvas motion = new();
    private readonly Canvas scene = new();
    private readonly ScaleTransform scale = new();
    private readonly RectangleGeometry clip = new();
    private readonly Dictionary<string, Layer> layers = new(StringComparer.Ordinal);
    private DrawingDefinition? drawing;
    private ShellChromePalette? palette;
    private DrawingDefinition? pending;
    private DispatcherTimer? timer;
    private long lastPaint;
    private readonly NativeMotionVisibility visibility;
    private bool active = true;
    private bool visible;
    private double rasterizationScale = 1;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(33.34);

    internal WidgetDrawing()
    {
        IsTabStop = IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        scene.RenderTransform = scale;
        motion.Children.Add(scene);
        viewport.Children.Add(motion);
        Content = viewport;
        viewport.SizeChanged += (_, _) => Fit();
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => Repaint());

        visibility = new(viewport, () => active, shown =>
        {
            visible = shown;
            UpdateSignals();
            if (trackOwner != null && UpdateTrackRegistration()) ClipTrack();
            if (!shown) timer?.Stop();
            else
            {
                if (XamlRoot?.RasterizationScale != rasterizationScale) Fit();
                if (pending != null) Schedule();
            }
        });
        visibility.ObserveAncestorVisibility();
    }

    internal void SetActive(bool value)
    {
        if (active == value) return;
        active = value;
        visibility.Refresh();
    }

    // WinUI can omit the initial EffectiveViewportChanged on the translated
    // Canvas. Observe the fixed viewport, shared with deferred data admission.
    internal FrameworkElement MotionViewport => viewport;
    internal FrameworkElement MotionLayer => motion;

    private WidgetSlider? trackOwner, observedTrack;
    private bool remaining;
    private Windows.Foundation.Rect fitted;

    private Media.NativePlaybackOwner.Track? audioTrack, requestedTrack;
    private DrawingDefinition? fallback, envelope;
    private bool nativeTrackOnly;
    internal bool HasEnvelope => envelope != null || nativeTrackOnly;
#if ENABLE_WIDGET_VALIDATION
    internal bool ShowsEnvelope(DrawingDefinition? value) => visible && value != null &&
        ReferenceEquals(drawing, value) && observedTrack != null;
#endif

    internal void BindEnvelope(Media.NativePlaybackOwner.Track? track, bool reduced = false)
    {
        var next = track?.Envelope;
        var plain = reduced || track?.FlatAudio == true;
        if (audioTrack == track && ReferenceEquals(next, envelope) && plain == nativeTrackOnly) return;
        audioTrack = track;
        nativeTrackOnly = plain;
        envelope = next;
        UpdateTrackRegistration();
        ClipTrack();
        if (fallback != null && palette != null) Apply(fallback, palette);
    }

    internal void BindTrack(WidgetSlider? owner, bool showRemaining)
    {
        if (trackOwner == owner && remaining == showRemaining) return;
        trackOwner = owner;
        remaining = showRemaining;
        UpdateTrackRegistration();
        ClipTrack();
    }

    // A responsive layout may hide the decorative track independently of
    // the slider. Only suppress native paint while a replacement is visible.
    private bool UpdateTrackRegistration()
    {
        var next = visible && !nativeTrackOnly && fitted.Width > 0 && fitted.Height > 0 ? trackOwner : null;
        var demand = next == null ? null : audioTrack;
        if (requestedTrack != demand)
        {
            requestedTrack?.ChangePeakDemand(false);
            requestedTrack = demand;
            requestedTrack?.ChangePeakDemand(true);
        }
        if (observedTrack == next) return false;
        observedTrack?.ForgetTrack(ClipTrack);
        observedTrack = next;
        observedTrack?.ObserveTrack(ClipTrack);
        return true;
    }

    // The clip stays in viewport coordinates while the motion layer translates.
    // Scrubbing changes only this rectangle, never the path or the worker snapshot.
    private void ClipTrack()
    {
        if (trackOwner == null) { clip.Rect = fitted; return; }
        if (observedTrack?.TrackRange() is not { } range) { clip.Rect = default; return; }
        double left = Math.Max(fitted.X, remaining ? range.Position : range.Start);
        double right = Math.Min(fitted.Right, remaining ? range.End : range.Position);
        clip.Rect = new(left, fitted.Y, Math.Max(0, right - left), fitted.Height);
    }

    internal void Retire()
    {
        BindSignals(null, true);
        audioTrack = null;
        fallback = envelope = null;
        BindTrack(null, false);
        timer?.Stop();
        visibility.Dispose();
        pending = drawing = null;
        scene.Children.Clear();
        layers.Clear();
    }

    internal void Apply(DrawingDefinition value, ShellChromePalette theme)
    {
        if (palette != theme)
        {
            palette = theme;
            Repaint();
        }
        fallback = value;
        // Match the author's outline vs filled fallback without a second decode.
        if (envelope != null)
            value = value.FixedStroke && value.Layers.All(layer => layer.Fill is null && layer.Stroke != null)
                ? audioTrack?.Contours ?? envelope : envelope;
        pending = value;
        if (drawing == value) { pending = null; timer?.Stop(); return; }
        Schedule();
    }

    private void Schedule()
    {
        if (!visible && (drawing != null || DeferUntilVisible)) return;
        // Coalesce bursts per retained drawing. Never run a frame loop or start a timer on initial mount.
        if (drawing != null && IsLoaded && Interval - Stopwatch.GetElapsedTime(lastPaint) is { Ticks: > 0 } wait)
        {
            if (timer == null)
            {
                timer = new();
                timer.Tick += (_, _) => Flush();
            }
            if (!timer.IsEnabled) { timer.Interval = wait; timer.Start(); }
            return;
        }
        Flush();
    }

    private void Flush()
    {
        timer?.Stop();
        if (pending is not { } next) return;
        pending = null;
        var previous = drawing;
        drawing = next;
        lastPaint = Stopwatch.GetTimestamp();
        if (previous == null || previous.Width != next.Width || previous.Height != next.Height ||
            previous.Horizontal != next.Horizontal || previous.Vertical != next.Vertical ||
            previous.Stretch != next.Stretch || previous.FixedStroke != next.FixedStroke) Fit();

        for (int i = 0; i < next.Layers.Count; ++i)
        {
            var spec = next.Layers[i];
            if (!layers.TryGetValue(spec.Id, out var layer) || layer.Value.Shape != spec.Shape)
            {
                if (layer != null) scene.Children.Remove(layer.Shape);
                layer = new(spec, geometryX, geometryY);
                layers[spec.Id] = layer;
                scene.Children.Insert(i, layer.Shape);
                Paint(layer);
                continue;
            }
            if (!ReferenceEquals(scene.Children[i], layer.Shape))
            {
                scene.Children.Remove(layer.Shape);
                scene.Children.Insert(i, layer.Shape);
            }
            var prior = layer.Value;
            if (prior == spec) continue;
            layer.Update(spec, geometryX, geometryY);
            if (prior.Fill != spec.Fill || prior.Stroke != spec.Stroke) Paint(layer);
        }
        while (scene.Children.Count > next.Layers.Count)
        {
            var last = scene.Children.Count - 1;
            layers.Remove((string)((Shapes.Shape)scene.Children[last]).Tag);
            scene.Children.RemoveAt(last);
        }
        if (next.UsesAudio || previous?.UsesAudio == true) UpdateSignals(repaint:true);
    }

    private double geometryX = 1, geometryY = 1;

    private void Fit()
    {
        if (drawing == null) return;
        var w = viewport.ActualWidth;
        var h = viewport.ActualHeight;
        // Bound the visible physical extent even at extreme DPI or authored WRSS sizes.
        rasterizationScale = XamlRoot?.RasterizationScale ?? 1;
        var max = 2048 / rasterizationScale;
        var boxWidth = Math.Min(w, max);
        var boxHeight = Math.Min(h, max);
        var sx = boxWidth / drawing.Width;
        var sy = boxHeight / drawing.Height;
        switch (drawing.Stretch)
        {
            case DrawingStretch.Uniform: sx = sy = Math.Min(sx, sy); break;
            case DrawingStretch.UniformToFill: sx = sy = Math.Max(sx, sy); break;
            case DrawingStretch.None: sx = sy = 1; break;
        }
        var width = boxWidth;
        var height = boxHeight;
        var left = Offset(drawing.Horizontal, w - width);
        var top = Offset(drawing.Vertical, h - height);
        var dx = Offset(drawing.Horizontal, width - drawing.Width * sx);
        var dy = Offset(drawing.Vertical, height - drawing.Height * sy);
        // Move the clipped drawing, keeping the motion origin at its fitted box.
        var cw = Math.Min(width, drawing.Width * sx);
        var ch = Math.Min(height, drawing.Height * sy);
        left += Math.Max(0, dx);
        top += Math.Max(0, dy);
        motion.Width = cw;
        motion.Height = ch;
        Canvas.SetLeft(motion, left);
        Canvas.SetTop(motion, top);
        Canvas.SetLeft(scene, Math.Min(0, dx));
        Canvas.SetTop(scene, Math.Min(0, dy));
        fitted = new(left, top, cw, ch);
        if (trackOwner != null) UpdateTrackRegistration();
        ClipTrack();
        if (viewport.Clip == null && cw > 0 && ch > 0) viewport.Clip = clip;
        // Fixed strokes scale coordinates before stroking. Inverse scaling a pen
        // alone cannot compensate for different horizontal and vertical scales.
        scale.ScaleX = drawing.FixedStroke ? 1 : sx;
        scale.ScaleY = drawing.FixedStroke ? 1 : sy;
        var gx = drawing.FixedStroke ? sx : 1;
        var gy = drawing.FixedStroke ? sy : 1;
        if (gx != geometryX || gy != geometryY)
        {
            geometryX = gx;
            geometryY = gy;
            foreach (var layer in layers.Values) layer.Update(layer.Value, gx, gy, resize: true);
        }

        static double Offset(GridCellAlignment align, double space) => align switch
        {
            GridCellAlignment.Start => 0, GridCellAlignment.End => space, _ => space / 2
        };
    }

    private void Repaint()
    {
        foreach (var layer in layers.Values) Paint(layer);
    }

    private void Paint(Layer layer)
    {
        layer.Shape.Fill = BrushFor(layer.Value.Fill);
        layer.Shape.Stroke = BrushFor(layer.Value.Stroke);
    }

    private Brush? BrushFor(DrawingPaint? paint) => paint switch
    {
        DrawingPaint.Text => new SolidColorBrush(palette!.Text),
        DrawingPaint.Muted => new SolidColorBrush(palette!.Muted),
        DrawingPaint.Focus => new SolidColorBrush(palette!.Focus),
        DrawingPaint.Surface => new SolidColorBrush(palette!.Surface),
        DrawingPaint.Foreground => Foreground,
        _ => null,
    };

    private static PathGeometry GeometryFor(IReadOnlyList<DrawingCommand> commands)
    {
        var geometry = new PathGeometry { FillRule = FillRule.EvenOdd };
        PathFigure? figure = null;
        PointCollection? run = null;
        var previous = DrawingVerb.Move;
        foreach (var c in commands)
        {
            if (c.Verb != previous) run = null;
            previous = c.Verb;
            switch (c.Verb)
            {
                case DrawingVerb.Move:
                    figure = new PathFigure { StartPoint = new(c.X, c.Y) };
                    geometry.Figures.Add(figure);
                    break;
                case DrawingVerb.Line:
                    // A contiguous run costs one native segment regardless of sample density.
                    if (run == null)
                    {
                        run = new PointCollection();
                        figure!.Segments.Add(new PolyLineSegment { Points = run });
                    }
                    run.Add(new(c.X, c.Y));
                    break;
                case DrawingVerb.Cubic:
                    if (run == null)
                    {
                        run = new PointCollection();
                        figure!.Segments.Add(new PolyBezierSegment { Points = run });
                    }
                    run.Add(new(c.X1, c.Y1));
                    run.Add(new(c.X2, c.Y2));
                    run.Add(new(c.X, c.Y));
                    break;
                case DrawingVerb.Close:
                    figure!.IsClosed = true;
                    break;
            }
        }
        return geometry;
    }

    private sealed partial class Layer
    {
        internal readonly Shapes.Shape Shape;
        internal DrawingLayer Value { get; private set; } = null!;

        internal Layer(DrawingLayer layer, double sx, double sy)
        {
            Shape = layer.Shape switch
            {
                DrawingShape.Ellipse => new Shapes.Ellipse(),
                DrawingShape.Rectangle => new Shapes.Rectangle(),
                _ => new ShapePath { StrokeLineJoin = PenLineJoin.Round, Stretch = Stretch.None }
            };
            Shape.Tag = layer.Id;
            Update(layer, sx, sy);
        }

        internal void Update(DrawingLayer next, double sx, double sy, bool resize = false)
        {
            var previous = Value;
            if (previous?.Audio != null && previous.Audio != next.Audio) ClearSignal(null);
            Value = next;
            // Rectangle and Ellipse include the stroke inside the XAML box.
            // Expand that box to align their stroke center with path coordinates.
            var stroke = next.Stroke == null ? 0 : next.StrokeWidth;
            var resized = resize || previous == null || previous.StrokeWidth != next.StrokeWidth ||
                (previous.Stroke == null) != (next.Stroke == null);
            if (resized) Shape.StrokeThickness = stroke;
            if (previous?.Opacity != next.Opacity) Shape.Opacity = next.Opacity;
            if (Shape is ShapePath path)
            {
                if (resize || previous == null || !next.Commands!.SequenceEqual(previous.Commands!))
                {
                    var geometry = GeometryFor(next.Commands!);
                    if (sx != 1 || sy != 1) geometry.Transform = new ScaleTransform { ScaleX = sx, ScaleY = sy };
                    path.Data = geometry;
                }
                stroke = 0;
            }
            else
            {
                if (resized || previous?.Width != next.Width) Shape.Width = next.Width * sx + stroke;
                if (resized || previous?.Height != next.Height) Shape.Height = next.Height * sy + stroke;
                if (Shape is Shapes.Rectangle rect && (resized || previous?.Radius != next.Radius))
                    { rect.RadiusX = next.Radius * sx; rect.RadiusY = next.Radius * sy; }
            }
            if (resized || previous?.X != next.X) Canvas.SetLeft(Shape, next.X * sx - stroke / 2);
            if (resized || previous?.Y != next.Y) Canvas.SetTop(Shape, next.Y * sy - stroke / 2);
        }
    }
}
