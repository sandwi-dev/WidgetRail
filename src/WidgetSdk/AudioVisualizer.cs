using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

public enum AudioVisualizerKind { Spectrum, Waveform, Pulse, Radial, Meter }

/// <summary>Bar count is 2–32 (2–16 on the rail). Spacing is the fraction of each cell left clear.
/// A waveform shows recent RMS history, not the seek envelope. Foreground follows WRSS color.
/// FallbackOpacity applies to the stationary shape when data or motion is unavailable.</summary>
public sealed record AudioVisualizerOptions(AudioVisualizerKind Kind = AudioVisualizerKind.Spectrum,
    int Count = 16, double Spacing = .25, double Width = 160, double Height = 40,
    DrawingPaint Paint = DrawingPaint.Foreground, int SmoothingMilliseconds = 100, double FallbackOpacity = .18);

public static partial class UI
{
    /// <summary>Built-in audio animation for an opted-in persistent player on this surface. Requires protocol 164.</summary>
    public static DrawingElement AudioVisualizer(MediaPlayerElement player, string id, AudioVisualizerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!player.Media.Options.EnableAudioSignals)
            throw new ArgumentException("Enable audio signals on the player first.", nameof(player));
        return Drawing(Visualizer(options ?? new(), 0), id).WhilePlaying(player);
    }

    /// <summary>Decorate a live icon for a single playback revision of the issuing worker. Requires protocol 164.</summary>
    public static DrawingElement RailAudioVisualizer(long playbackRevision, string id, AudioVisualizerOptions? options = null)
    {
        if (playbackRevision <= 0) throw new ArgumentOutOfRangeException(nameof(playbackRevision));
        return Drawing(Visualizer(options ?? new(), playbackRevision), id);
    }

    private static DrawingDefinition Visualizer(AudioVisualizerOptions options, long revision)
    {
        var (kind,count,gap,width,height,paint,smoothing,rest) = options;
        if (!Enum.IsDefined(kind) || count is < 2 or > 32 || revision > 0 && count > DrawingDefinition.MaximumRailLayers ||
            gap is not (>= 0 and <= .9) || width is not (>= 2 and <= 4096) || height is not (>= 2 and <= 4096) ||
            smoothing is < 0 or > 1000 || rest is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(options));
        var layers = new List<DrawingLayer>();
        var diameter = Math.Min(width,height);
        if (kind == AudioVisualizerKind.Pulse)
            layers.Add(new("pulse", DrawingShape.Ellipse, paint, X:(width-diameter)/2, Y:(height-diameter)/2,
                Width:diameter, Height:diameter) { Audio = new(AudioSignal.Energy,AudioProperty.Scale,.4,1) });
        else for (int i=0; i<count; i++)
        {
            var band = i * 15 / (count-1);
            if (kind == AudioVisualizerKind.Radial)
            {
                double angle = Math.Tau * i / count, radius = diameter * .39;
                double size = Math.Min(diameter * .2, Math.Tau * radius / count * (1-gap));
                layers.Add(new("dot"+i,DrawingShape.Ellipse,paint,
                    X:(width-size)/2 + radius*Math.Sin(angle),Y:(height-size)/2 - radius*Math.Cos(angle),
                    Width:size,Height:size) { Audio = new(AudioSignal.Band,AudioProperty.Scale,.16,1,band) });
                continue;
            }
            var cell = width/count;
            var bar = cell*(1-gap);
            var binding = kind switch
            {
                AudioVisualizerKind.Waveform => new AudioDrawingBinding(AudioSignal.History,AudioProperty.ScaleY,.04,1,count-i-1),
                AudioVisualizerKind.Meter => new AudioDrawingBinding(AudioSignal.Peak,AudioProperty.Opacity,.08,1) { Threshold=(i+1d)/count },
                _ => new AudioDrawingBinding(AudioSignal.Band,AudioProperty.ScaleY,.04,1,band)
            };
            layers.Add(new("bar"+i, DrawingShape.Rectangle, paint,
                X:i*cell+(cell-bar)/2,Width:bar,Height:height,Radius:Math.Min(bar,height)*.5) { Audio=binding });
        }
        return new(width,height,layers) { Stretch = kind is AudioVisualizerKind.Radial or AudioVisualizerKind.Pulse
            ? DrawingStretch.Uniform : DrawingStretch.Fill, AudioSmoothingMilliseconds=smoothing, AudioFallbackOpacity=rest, RailPlaybackRevision=revision };
    }
}
