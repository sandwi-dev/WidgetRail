using System.Globalization;

namespace WidgetRail.WidgetStyling;

public sealed record WrssMotionPose(double Travel, double OffsetX, double OffsetY, double Scale, double Rotation, double Opacity,
    double ShiftX, double ShiftY, double ClipLeading, double ClipTrailing, double ClipBottom)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? ScaleX { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? ScaleY { get; init; }

    internal bool IsValid() => (ScaleX ?? 1) is >= .05 and <= 2 && (ScaleY ?? 1) is >= .05 and <= 2 &&
        Travel is >= 0 and <= 1 && OffsetX is >= -4096 and <= 4096 && OffsetY is >= -4096 and <= 4096 &&
        Scale is >= .5 and <= 2 && Rotation is >= -360 and <= 360 && Opacity is >= 0 and <= 1 &&
        ShiftX is >= -100 and <= 100 && ShiftY is >= -100 and <= 100 && ClipLeading is >= 0 and <= 100 &&
        ClipTrailing is >= 0 and <= 100 && ClipBottom is >= 0 and <= 100 && ClipLeading + ClipTrailing <= 100;
}

public sealed record WrssMotionFrame(double At, WrssMotionPose Incoming, WrssMotionPose? Outgoing);

public sealed record WrssMotionRecipe(string Name, double Duration, string Easing, IReadOnlyList<WrssMotionFrame> Frames)
{
    public double? PageDuration { get; init; }
    public bool FixedDirection { get; init; }
    public const int MaximumFrames = 24;
    public static bool ValidName(string? name) => name is { Length: > 0 and <= 64 } && name[0] is >= 'a' and <= 'z' &&
        name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '.');

    public bool IsValid()
    {
        if (!ValidName(Name) || Duration is not (>= 0 and <= 2000) || PageDuration is { } duration && duration is not (>= 0 and <= 2000) ||
            Easing is not ("linear" or "ease-in" or "ease-out" or "ease-in-out") || Frames is not { Count: >= 2 and <= MaximumFrames } ||
            Frames[0]?.At != 0 || Frames[^1]?.At != 1) return false;
        var paired = Frames[0].Outgoing != null;
        for (var index = 0; index < Frames.Count; index++)
        {
            var frame = Frames[index];
            if (frame == null || frame.At is not (>= 0 and <= 1) || frame.Incoming?.IsValid() != true ||
                paired != (frame.Outgoing != null) || frame.Outgoing?.IsValid() == false) return false;
            if (index > 0 && ((float)frame.At <= (float)Frames[index - 1].At ||
                (float)(1 - frame.At) >= (float)(1 - Frames[index - 1].At))) return false;
        }
        return true;
    }
}

public sealed record WrssMotionDefinition(WrssMotionRecipe Recipe, WrssSourceLocation Location) : WrssStatement(Location);

public static partial class WrssParser
{
    private static WrssMotionDefinition? ParseMotion(string source, string name, ref int cursor, List<WrssDiagnostic> diagnostics)
    {
        var start = cursor;
        var pos = cursor + "@motion".Length;
        SkipWhitespace(source, ref pos);
        var open = source.IndexOf('{', pos);
        var recipeName = open < 0 || open - pos > 65 ? "" : source[pos..open].Trim();
        var frames = new List<WrssMotionFrame>();
        double? duration = null, pageDuration = null;
        bool? fixedDirection = null;
        string? easing = null;
        string? error = null;
        if (!WrssMotionRecipe.ValidName(recipeName)) error = "Expected a bounded motion name followed by a block.";
        pos = open < 0 ? source.Length : open + 1;
        while (error == null)
        {
            SkipWhitespace(source, ref pos);
            if (pos >= source.Length) { error = "A motion block is missing its closing brace."; break; }
            if (source[pos] == '}') { pos++; break; }
            var end = source.IndexOfAny([';', '{', '}'], pos);
            if (end < 0 || end - pos > 160) { error = "Invalid motion header or keyframe."; break; }
            var label = source[pos..end].Trim();
            if (source[end] == ';')
            {
                var property = label.Split(':', 2, StringSplitOptions.TrimEntries);
                if (frames.Count != 0 || property.Length != 2) error = "Motion options precede keyframes.";
                else if (property[0] == "duration" && duration == null && Quantity(property[1], "ms", out var ms)) duration = ms;
                else if (property[0] == "page-duration" && pageDuration == null && Quantity(property[1], "ms", out var pageMs)) pageDuration = pageMs;
                else if (property[0] == "direction" && fixedDirection == null && property[1] is "navigation" or "fixed") fixedDirection = property[1] == "fixed";
                else if (property[0] == "easing" && easing == null) easing = property[1];
                else error = "Unknown, duplicate or invalid motion option.";
                pos = end + 1;
                continue;
            }
            if (source[end] != '{' || !Quantity(label, "%", out var percent) || frames.Count >= WrssMotionRecipe.MaximumFrames)
            { error = "Expected an ordered percentage keyframe within the motion frame limit."; break; }
            var close = source.IndexOf('}', end + 1);
            if (close < 0 || close - end > 1024) { error = "Invalid keyframe block."; break; }
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            var outgoing = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var entry in source[(end + 1)..close].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var property = entry.Split(':', 2, StringSplitOptions.TrimEntries);
                var exit = property[0].StartsWith("exit-", StringComparison.Ordinal);
                var channel = exit ? property[0][5..] : property[0];
                var unit = channel switch
                {
                    "travel" or "scale" or "scale-x" or "scale-y" or "opacity" => "",
                    "offset-x" or "offset-y" => "px",
                    "rotation" => "deg",
                    "shift-x" or "shift-y" or "clip-leading" or "clip-trailing" or "clip-bottom" => "%",
                    _ => null,
                };
                if (property.Length != 2 || unit == null || !Quantity(property[1], unit, out var v) || !(exit ? outgoing : values).TryAdd(channel, v))
                { error = "Invalid or duplicate motion frame property."; break; }
            }
            if (values.Count + outgoing.Count == 0) error = "A keyframe needs a motion property.";
            var p = percent / 100;
            frames.Add(new(p, Pose(values), outgoing.Count == 0 ? null : Pose(outgoing)));
            WrssMotionPose Pose(Dictionary<string, double> track) => new(track.GetValueOrDefault("travel", p),
                track.GetValueOrDefault("offset-x"), track.GetValueOrDefault("offset-y"), track.GetValueOrDefault("scale", 1),
                track.GetValueOrDefault("rotation"), track.GetValueOrDefault("opacity", 1), track.GetValueOrDefault("shift-x"),
                track.GetValueOrDefault("shift-y"), track.GetValueOrDefault("clip-leading"), track.GetValueOrDefault("clip-trailing"),
                track.GetValueOrDefault("clip-bottom"))
                { ScaleX = track.TryGetValue("scale-x", out var sx) ? sx : null,
                  ScaleY = track.TryGetValue("scale-y", out var sy) ? sy : null };
            pos = close + 1;
        }
        var recipe = new WrssMotionRecipe(recipeName, duration ?? -1, easing ?? "ease-out", frames.AsReadOnly()) { FixedDirection = fixedDirection == true, PageDuration = pageDuration };
        if (error == null && !recipe.IsValid()) error = "A motion needs a valid duration, easing and ordered keyframes from 0% to 100% with bounded values.";
        if (error != null)
        {
            diagnostics.Add(Diagnostic(name, source, Math.Min(pos, source.Length), "invalid_motion", error));
            cursor = source.Length;
            return null;
        }
        cursor = pos;
        return new(recipe, Location(name, source, start));

        static bool Quantity(string text, string suffix, out double value)
        {
            value = 0;
            return text.EndsWith(suffix, StringComparison.Ordinal) && double.TryParse(text.AsSpan(0, text.Length - suffix.Length),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
        }
    }
}
