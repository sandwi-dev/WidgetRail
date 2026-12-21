using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

/// <summary>Foreground follows the WRSS color. Other paints follow the host palette.</summary>
public enum DrawingPaint { Foreground, Text, Muted, Focus, Surface }
public enum DrawingStretch { Uniform, Fill, UniformToFill, None }
/// <summary>Clip a passive drawing against a native horizontal slider in the same input scope.</summary>
public sealed record DrawingSliderTrack(string SliderId, bool Remaining = false);
public enum DrawingShape { Ellipse, Rectangle, Path }
public enum DrawingVerb { Move, Line, Cubic, Close }

/// <summary>X and Y are endpoints. Only a cubic uses the two control points.</summary>
public sealed record DrawingCommand([property: JsonRequired] DrawingVerb Verb, double X = 0, double Y = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double X1 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Y1 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double X2 = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Y2 = 0);

/// <summary>Local shape translated by X and Y. Ellipse and rectangle bounds start at the local origin.</summary>
public sealed record DrawingLayer(string Id, [property: JsonRequired] DrawingShape Shape, DrawingPaint? Fill = null, DrawingPaint? Stroke = null,
    double StrokeWidth = 1, double Opacity = 1, double X = 0, double Y = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Width = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Height = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Radius = 0,
    IReadOnlyList<DrawingCommand>? Commands = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AudioDrawingBinding? Audio { get; init; }
}

public enum AudioSignal { Energy, Peak, Bass, Mid, Treble, Band, History }
public enum AudioProperty { Scale, ScaleX, ScaleY, Opacity, OffsetX, OffsetY, Rotation, StrokeWidth }

/// <summary>Map a normalized input onto one property. Index selects a frequency band or recent energy sample.
/// Translation is in drawing units, rotation in degrees. Other properties retain their authored values.</summary>
public sealed record AudioDrawingBinding([property: JsonRequired] AudioSignal Signal,
    [property: JsonRequired] AudioProperty Property, double From, double To, int Index = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Threshold { get; init; }

    internal bool Valid(DrawingLayer layer) =>
        Threshold is >= 0 and <= 1 && Enum.IsDefined(Signal) && (Signal switch
        {
            AudioSignal.Band => Index is >= 0 and < 16,
            AudioSignal.History => Index is >= 0 and < 32,
            _ => Index == 0
        }) && InRange(From, layer) && InRange(To, layer);

    private bool InRange(double value, DrawingLayer layer) => Property switch
    {
        AudioProperty.Scale or AudioProperty.ScaleX or AudioProperty.ScaleY => value is >= 0 and <= 4,
        AudioProperty.Opacity => value is >= 0 and <= 1,
        AudioProperty.OffsetX or AudioProperty.OffsetY => value is >= -4096 and <= 4096,
        AudioProperty.Rotation => value is >= -360 and <= 360,
        AudioProperty.StrokeWidth => layer.Stroke != null && value is >= 0 and <= 64,
        _ => false
    };
}

/// <summary>Flat, back-to-front layers. Clipped to the fitted viewport.</summary>
public sealed record DrawingDefinition(double Width, double Height, IReadOnlyList<DrawingLayer> Layers,
    GridCellAlignment Horizontal = GridCellAlignment.Center, GridCellAlignment Vertical = GridCellAlignment.Center)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DrawingStretch Stretch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FixedStroke { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DrawingSliderTrack? SliderTrack { get; init; }

    /// <summary>Only for a passive live icon. The host resolves the issuing worker and current revision.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long RailPlaybackRevision { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int AudioSmoothingMilliseconds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? AudioFallbackOpacity { get; init; }

    [JsonIgnore]
    public bool UsesAudio => Layers?.Any(layer => layer?.Audio != null) == true;

    public const int MaximumLayers = 64;
    public const int MaximumCommands = 2048;
    public const int MaximumSnapshotLayers = 512;
    public const int MaximumSnapshotCommands = 16384;
    public const int MaximumRailLayers = 16;
    public const int MaximumRailCommands = 512;
    public const int MaximumCombinedRailLayers = 32;
    public const int MaximumCombinedRailCommands = 1024;

    public bool IsWellFormed() => Validate(false, out _, out _);

    public string? ValidationError(bool rail = false)
    {
        int layers = rail ? MaximumRailLayers : MaximumLayers;
        int commands = rail ? MaximumRailCommands : MaximumCommands;
        if (Layers != null && Layers.Count > layers) return $"Drawing has {Layers.Count} layers. Maximum is {layers}.";
        long used = 0;
        if (Layers != null)
            foreach (var layer in Layers) used += layer?.Commands?.Count ?? 0;
        if (used > commands) return $"Drawing has {used} commands. Maximum is {commands}.";
        return Validate(rail, out _, out _) ? null : "Invalid drawing geometry, layer identity, fit or paint.";
    }

    internal bool Validate(bool rail, out int commands, out int segments)
    {
        commands = segments = 0;
        if (SliderTrack is { } track && (rail || string.IsNullOrEmpty(track.SliderId) ||
            !ProtocolValidationIdentifierContext.IsSafeIdentifier(track.SliderId))) return false;
        if (Width is not (>= 1 and <= 4096) || Height is not (>= 1 and <= 4096) ||
            !Enum.IsDefined(Stretch) || !Align(Horizontal) || !Align(Vertical) || Layers is null || Layers.Count < 1 ||
            Layers.Count > (rail ? MaximumRailLayers : MaximumLayers)) return false;
        if (RailPlaybackRevision is < 0 or > 9_007_199_254_740_991 || AudioSmoothingMilliseconds is < 0 or > 1000 ||
            (rail && UsesAudio && RailPlaybackRevision == 0) ||
            AudioFallbackOpacity is not (null or (>= 0 and <= 1)) ||
            ((AudioFallbackOpacity != null || AudioSmoothingMilliseconds != 0 || RailPlaybackRevision != 0) && !UsesAudio) ||
            (UsesAudio && SliderTrack != null)) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in Layers)
        {
            if (layer is null || layer.Audio is { } audio && !audio.Valid(layer) || layer.Id is not { Length: <= 48 } ||
                !ProtocolValidationIdentifierContext.IsSafeIdentifier(layer.Id) || !ids.Add(layer.Id) ||
                layer.Fill is null && layer.Stroke is null ||
                layer.Fill is { } fill && !Enum.IsDefined(fill) || layer.Stroke is { } stroke && !Enum.IsDefined(stroke) ||
                layer.StrokeWidth is not (> 0 and <= 64) || layer.StrokeWidth > Math.Min(Width, Height) ||
                layer.Opacity is not (>= 0 and <= 1) || !Inside(layer.X, layer.Y)) return false;
            switch (layer.Shape)
            {
                case DrawingShape.Ellipse:
                case DrawingShape.Rectangle:
                    if (layer.Commands is not null || !(layer.Width > 0 && layer.Height > 0) ||
                        layer.Width > Width * 2 || layer.Height > Height * 2 ||
                        !(layer.Radius >= 0 && layer.Radius <= Math.Min(layer.Width, layer.Height) / 2) ||
                        layer.Shape == DrawingShape.Ellipse && layer.Radius != 0) return false;
                    break;
                case DrawingShape.Path:
                    if (layer.Width != 0 || layer.Height != 0 || layer.Radius != 0 ||
                        layer.Commands is not { Count: > 0 } path ||
                        path.Count > (rail ? MaximumRailCommands : MaximumCommands) - commands) return false;
                    commands += path.Count;
                    var previous = DrawingVerb.Close;
                    var open = false;
                    var drawn = false;
                    foreach (var c in path)
                    {
                        if (c is null || !Inside(c.X, c.Y) || (c.Verb == DrawingVerb.Cubic
                            ? !Inside(c.X1, c.Y1) || !Inside(c.X2, c.Y2)
                            : c.X1 != 0 || c.Y1 != 0 || c.X2 != 0 || c.Y2 != 0)) return false;
                        // WinUI allocates a figure for each move and a segment
                        // for each uninterrupted line or cubic run.
                        if (c.Verb == DrawingVerb.Move || c.Verb != DrawingVerb.Close && c.Verb != previous) segments++;
                        previous = c.Verb;
                        switch (c.Verb)
                        {
                            case DrawingVerb.Move when !open || drawn:
                                open = true;
                                drawn = false;
                                break;
                            case DrawingVerb.Line or DrawingVerb.Cubic when open:
                                drawn = true;
                                break;
                            case DrawingVerb.Close when open && drawn && c.X == 0 && c.Y == 0:
                                open = false;
                                break;
                            default: return false;
                        }
                    }
                    if (!drawn) return false;
                    break;
                default: return false;
            }
        }
        return true;

        bool Inside(double x, double y) => Math.Abs(x) <= 2 * Width && Math.Abs(y) <= 2 * Height;
        static bool Align(GridCellAlignment value) => value is GridCellAlignment.Start or GridCellAlignment.Center or GridCellAlignment.End;
    }
}

// Includes passive fragments and pin projections, even if currently invisible.
internal struct DrawingBudget
{
    private int layers;
    private int commands;

    internal static bool ValidOwner(ViewNode node) =>
        node.Kind != ViewNodeKind.Drawing ? node.Drawing is null :
        node.Drawing is not null && node.Text is null && node.ActionId is null && node.Intent is null &&
        node.Focus is null && node.InputScopeId is null && !node.AnnounceChanges &&
        node.AccessibilityLabel is null && node.AccessibilityValue is null &&
        node.ContextActions is { Count: 0 } && node.Shortcuts is { Count: 0 } && node.Children is { Count: 0 };

    private int segments;
    internal string? Failure { get; private set; }

    internal bool Admit(DrawingDefinition value, bool rail = false)
    {
        if (!value.Validate(rail, out var count, out var runs))
        {
            Failure = value.ValidationError(rail);
            return false;
        }
        var layerLimit = rail ? DrawingDefinition.MaximumCombinedRailLayers : DrawingDefinition.MaximumSnapshotLayers;
        var commandLimit = rail ? DrawingDefinition.MaximumCombinedRailCommands : DrawingDefinition.MaximumSnapshotCommands;
        layers += value.Layers.Count;
        commands += count;
        segments += runs;
        if (layers > layerLimit) Failure = $"Drawings use {layers} layers. Maximum is {layerLimit}.";
        else if (commands > commandLimit) Failure = $"Drawings use {commands} commands. Maximum is {commandLimit}.";
        else if (segments > 4096) Failure = $"Drawings use {segments} figures and path runs. Maximum is 4096.";
        return Failure == null;
    }
}
