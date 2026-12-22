using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetDrawing
{
    private NativePlaybackOwner.Track? candidate, listening;
    private bool suppressSignals, contrastSignals;
    private long signalPaint, firstSignal;

    internal void BindSignals(NativePlaybackOwner.Track? track, bool reduced)
    {
        if (candidate == track && suppressSignals == reduced) return;
        candidate = track;
        suppressSignals = reduced;
        UpdateSignals();
    }

    internal void SignalContrast(bool high)
    {
        if (contrastSignals == high) return;
        contrastSignals = high;
        UpdateSignals();
    }

    private void UpdateSignals(bool repaint = false)
    {
        var next = visible && active && !suppressSignals && !contrastSignals && drawing?.UsesAudio == true
            ? candidate : null;
        if (next == listening && !repaint) return;
        if (next != listening)
        {
            listening?.Listen(OnSignal, false);
            listening = next;
            next?.Listen(OnSignal, true);
        }
        OnSignal(null);
    }

    private void OnSignal(NativePlaybackOwner.Track? source)
    {
        if (drawing == null || (source != null && source != listening)) return;
        var now = Environment.TickCount64;
        var elapsed = signalPaint == 0 ? 33 : Math.Clamp(now - signalPaint, 1, 100);
        if (signalPaint == 0) firstSignal = now;
        signalPaint = source == null ? 0 : now;
        var release = drawing.AudioSmoothingMilliseconds;
        // A visible fallback has its authored geometry, not the transform
        // for silent audio. Blend from that geometry on the first fresh
        // samples, without holding any level from a previous subscription.
        var blend = release == 0 || drawing.AudioFallbackOpacity == 0
            ? 1d : Math.Min(1d, (now - firstSignal) / (double)Math.Min(100, release));
        var decay = release == 0 ? 1 : 1 - Math.Exp(-elapsed / (double)release);
        var attack = release == 0 ? 1 : 1 - Math.Exp(-elapsed * 3d / release);
        foreach (var layer in layers.Values)
        {
            if (layer.Value.Audio is not { } binding) continue;
            if (source == null)
            {
                layer.ClearSignal(drawing.AudioFallbackOpacity);
                continue;
            }
            double input = source.SignalValue(binding);
            if (binding.Threshold > 0) input = input >= binding.Threshold ? 1 : 0;
            layer.Animate(binding, input, attack, decay, geometryX, geometryY, blend, drawing.AudioFallbackOpacity);
        }
    }

    private sealed partial class Layer
    {
        private CompositeTransform? transform;
        private double smoothed;
        private double applied = double.NaN;

        internal void ClearSignal(double? fallback)
        {
            smoothed = 0;
            applied = double.NaN;
            Shape.Opacity = fallback ?? Value.Opacity;
            Shape.StrokeThickness = Value.Stroke == null ? 0 : Value.StrokeWidth;
            if (transform == null) return;
            Shape.RenderTransform = null;
            transform = null;
        }

        internal void Animate(AudioDrawingBinding binding, double input, double attack, double decay,
            double sx, double sy, double blend, double? fallbackOpacity)
        {
            smoothed += (input - smoothed) * (input > smoothed ? attack : decay);
            double value = binding.From + (binding.To - binding.From) * smoothed;
            if (blend < 1)
            {
                var start = binding.Property switch
                {
                    AudioProperty.Scale or AudioProperty.ScaleX or AudioProperty.ScaleY => 1,
                    AudioProperty.Opacity => fallbackOpacity ?? Value.Opacity,
                    AudioProperty.StrokeWidth => Value.StrokeWidth,
                    _ => 0
                };
                value = start + (value - start) * blend;
            }
            if (binding.Property != AudioProperty.Opacity && double.IsNaN(applied))
            {
                var start = fallbackOpacity ?? Value.Opacity;
                Shape.Opacity = start + (Value.Opacity - start) * blend;
            }
            if (Math.Abs(applied - value) <= .0005) return;
            // Keep updating opacity during the handoff even for constant audio.
            applied = blend < 1 ? double.NaN : value;
            if (binding.Property == AudioProperty.Opacity) { Shape.Opacity = value; return; }
            if (binding.Property == AudioProperty.StrokeWidth) { Shape.StrokeThickness = value; return; }
            if (transform == null)
            {
                Shape.RenderTransformOrigin = new(.5,.5);
                Shape.RenderTransform = transform = new CompositeTransform();
            }
            switch (binding.Property)
            {
                case AudioProperty.Scale: transform.ScaleX = transform.ScaleY = value; break;
                case AudioProperty.ScaleX: transform.ScaleX = value; break;
                case AudioProperty.ScaleY: transform.ScaleY = value; break;
                case AudioProperty.OffsetX: transform.TranslateX = value * sx; break;
                case AudioProperty.OffsetY: transform.TranslateY = value * sy; break;
                case AudioProperty.Rotation: transform.Rotation = value; break;
            }
        }
    }
}
