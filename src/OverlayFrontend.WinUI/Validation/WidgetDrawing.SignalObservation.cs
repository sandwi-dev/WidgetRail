using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;
using WidgetRail.OverlayFrontend.WinUI.Media;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetDrawing
{
    internal static void CheckSignalHandoff()
    {
        foreach (var property in Enum.GetValues<AudioProperty>())
        {
            var layer = new Layer(new("meter", DrawingShape.Rectangle, Stroke:DrawingPaint.Foreground,
                StrokeWidth:2, Opacity:.9, Width:10, Height:10), 1, 1);
            var binding = new AudioDrawingBinding(AudioSignal.Bass, property, .25, .75);
            double Read()
            {
                if (property == AudioProperty.Opacity) return layer.Shape.Opacity;
                if (property == AudioProperty.StrokeWidth) return layer.Shape.StrokeThickness;
                var transform = (CompositeTransform)layer.Shape.RenderTransform;
                return property switch
                {
                    AudioProperty.Scale or AudioProperty.ScaleY => transform.ScaleY,
                    AudioProperty.ScaleX => transform.ScaleX,
                    AudioProperty.OffsetX => transform.TranslateX,
                    AudioProperty.OffsetY => transform.TranslateY,
                    _ => transform.Rotation
                };
            }
            layer.ClearSignal(.6);
            double rest = property switch
            {
                AudioProperty.Scale or AudioProperty.ScaleX or AudioProperty.ScaleY => 1,
                AudioProperty.StrokeWidth => 2, AudioProperty.Opacity => .6, _ => 0
            };
            foreach (double t in new[] { 0d, .5, 1 })
            {
                layer.Animate(binding, 1, 1, 1, 1, 1, t, .6);
                if (Math.Abs(Read() - (rest + (.75-rest)*t)) > .001 ||
                    Math.Abs(layer.Shape.Opacity - (.6 + (property == AudioProperty.Opacity ? .15 : .3) * t)) > .001)
                    throw new InvalidOperationException($"Signal handoff {property} at {t}");
            }
            layer.ClearSignal(0);
            layer.Animate(binding, 0, .5, .5, 1, 1, 1, 0);
            if (Math.Abs(Read() - .25) > .001) throw new InvalidOperationException($"Stale level for {property}");
        }
    }

    internal bool IsBassDrawing => layers.ContainsKey("bass");
    internal bool ObservesForTest(NativePlaybackOwner.Track track) => listening == track && IsBassDrawing;

    internal (long Tick, double Height, double Opacity) BassForTest()
    {
        var path = layers["bass"].Shape;
        return (signalPaint, (path.RenderTransform as CompositeTransform)?.ScaleY ?? 1, path.Opacity);
    }
}
