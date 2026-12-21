using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>A passive clipped native drawing. Place labels and actions on the owning control.</summary>
public sealed record DrawingElement : WidgetElement
{
    internal DrawingElement(DrawingDefinition drawing, string id) : base(RequireId(id))
    {
        ArgumentNullException.ThrowIfNull(drawing);
        if (!drawing.IsWellFormed()) throw new ArgumentException(drawing.ValidationError(), nameof(drawing));
        Drawing = drawing with
        {
            Layers = Array.AsReadOnly(drawing.Layers.Select(layer => layer.Commands is null
                ? layer : layer with { Commands = Array.AsReadOnly(layer.Commands.ToArray()) }).ToArray())
        };
    }

    public DrawingDefinition Drawing { get; private init; }

    /// <summary>Use this drawing as the filled or remaining part of a horizontal slider.
    /// Layer it underneath the slider at the same width. The host follows the native
    /// value while dragging and restores standard controls in high contrast.</summary>
    public DrawingElement AsSliderTrack(string sliderId, bool remaining = false) =>
        this with { Drawing = Drawing with { SliderTrack = new(RequireId(sliderId), remaining) } };

    private NativeMediaBinding? MotionBinding { get; init; }

    /// <summary>Run this drawing's WRSS animation only during playback of a persistent player
    /// on the same surface. The host owns visibility, pause and reduced motion. Requires protocol 159.</summary>
    public DrawingElement WhilePlaying(MediaPlayerElement player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (player.Media.Presentation != MediaPlayerPresentation.Persistent)
            throw new ArgumentException("Drawing motion requires a persistent media player.", nameof(player));
        return this with { MotionBinding = new(player.Id, NativeMediaRole.DrawingMotion) };
    }

    /// <summary>Replace this slider band with the local recording's amplitude when available.
    /// Author the fallback drawing, color and motion. The host gates fallback motion on playback,
    /// keeps measured peaks stationary and owns decoding. Requires protocol 163.</summary>
    public DrawingElement WithAudioEnvelope(MediaPlayerElement player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (player.Media.Presentation != MediaPlayerPresentation.Persistent || Drawing.SliderTrack == null)
            throw new ArgumentException("Use AsSliderTrack with the persistent player's timeline before WithAudioEnvelope.");
        return this with { MotionBinding = new(player.Id, NativeMediaRole.AudioEnvelope) };
    }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id, Kind = ViewNodeKind.Drawing, Drawing = Drawing, StyleClasses = StyleClasses, PlaybackBinding = MotionBinding,
    };
}

public static partial class UI
{
    /// <summary>Draw a scalable decoration. Requires hostApi.minimumProtocolVersion 156.</summary>
    public static DrawingElement Drawing(DrawingDefinition drawing, string id) => new(drawing, id);
}
