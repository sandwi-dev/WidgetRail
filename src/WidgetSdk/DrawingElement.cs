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

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id, Kind = ViewNodeKind.Drawing, Drawing = Drawing, StyleClasses = StyleClasses,
    };
}

public static partial class UI
{
    /// <summary>Draw a scalable decoration. Requires hostApi.minimumProtocolVersion 156.</summary>
    public static DrawingElement Drawing(DrawingDefinition drawing, string id) => new(drawing, id);
}
