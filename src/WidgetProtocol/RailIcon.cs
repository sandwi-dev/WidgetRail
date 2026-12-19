using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

/// <summary>One decorative fragment, bounded independently of a widget page.</summary>
public sealed record RailIcon([property: JsonConverter(typeof(RailNodeJsonConverter))] ViewNode Root, string AccessibleName)
{
    /// <summary>Monotonic time for progress values expressed in seconds. No polling of the provider.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ProgressTimestamp { get; init; }
    // Both variants belong to one report and share one image declaration.
    // When a compact image exists, the dock supplies it beside the wide content.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(RailNodeJsonConverter))]
    public ViewNode? WideRoot { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int WideWidth { get; init; }
    // Optional passive desktop body. Heights exclude the host action row and padding.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(RailNodeJsonConverter))]
    public ViewNode? TallRoot { get; init; }
    // Reuse the compact image and its authority. The tall tree remains passive
    // and cannot introduce a second image demand.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TallArtworkBackground { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int PreferredHeight { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MinimumHeight { get; init; }
    /// <summary>Optional concise visual detail. The host supplies the app name and owns when to show it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolTip { get; init; }
    public const int MaximumDescriptionLength = 512;
    public const int MaximumNodes = 10;
    // Only one variant is displayed at a time. Keep the original per-view
    // limit and bound both declarations inside the existing 32 KiB budget.
    public const int MaximumCombinedNodes = 14;
    public const int MaximumDepth = 4;
    public const int MaximumBytes = 32 * 1024;

    // Use the ordinary passive focus-fragment rules for content and resources.
    // No second presentation vocabulary on the wire.
    public ViewSnapshot ToSnapshot() => new()
    {
        Sequence = 1, WidgetInstanceId = "rail.host", ActiveInputScopeId = "rail.host",
        Root = new() { Kind = ViewNodeKind.FocusPresentationSurface, Id = "rail.host",
            DefaultFocusPresentation = WideRoot == null ? Root :
                new() { Kind = ViewNodeKind.Stack, Id = "rail.variants", Children = TallRoot == null ? [Root, WideRoot] : [Root, WideRoot, TallRoot] }, Children = [new() { Kind = ViewNodeKind.Spacer, Id = "rail.slot" }] }
    };

    public ViewNode? ImageNode()
    {
        static ViewNode? Find(ViewNode node)
        {
            if (node.Kind == ViewNodeKind.Image) return node;
            foreach (var child in node.Children)
                if (Find(child) is { } image) return image;
            return null;
        }
        return Find(Root);
    }

    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(AccessibleName) || AccessibleName.Length > MaximumDescriptionLength ||
            AccessibleName.Any(char.IsControl) || ToolTip != null && (string.IsNullOrWhiteSpace(ToolTip) ||
                ToolTip.Length > MaximumDescriptionLength || ToolTip.Any(char.IsControl))) return false;
        if (ProgressTimestamp is < 0 || ProgressTimestamp > Environment.TickCount64) return false;
        if (WideRoot == null ? WideWidth != 0 : WideWidth is < 128 or > 200) return false;
        if (TallRoot == null ? MinimumHeight != 0 || PreferredHeight != 0 :
            WideRoot == null || MinimumHeight < 44 || PreferredHeight < MinimumHeight || PreferredHeight > 132) return false;
        int nodes = 0, combined = 0, images = 0, points = 0;
        var drawings = new DrawingBudget();
        bool wide = false;
        bool Visit(ViewNode? node, int depth)
        {
            if (node is null || ++nodes > MaximumNodes || ++combined > MaximumCombinedNodes || depth > MaximumDepth || node.Children is null ||
                node.Kind is not (ViewNodeKind.Grid or ViewNodeKind.Stack or ViewNodeKind.Row or ViewNodeKind.Text or
                    ViewNodeKind.Progress or ViewNodeKind.LineGraph or ViewNodeKind.Drawing or ViewNodeKind.Icon or ViewNodeKind.ControllerGlyph or
                    ViewNodeKind.Spacer or ViewNodeKind.Image) ||
                node.ActionId is not null || node.Intent is not null || node.AnnounceChanges || node.ArtworkHandle is not null && node.Kind != ViewNodeKind.Image ||
                node.ImageIsPublicMedia && node.Kind != ViewNodeKind.Image || node.FocusPresentation is not null || node.DefaultFocusPresentation is not null ||
                node.Text?.Length > (wide ? 96 : 24) || node.StyleClasses is not { Count: <= 8 } ||
                node.ContextActions is not { Count: 0 } || node.Shortcuts is not { Count: 0 } ||
                node.AccessibilityLabel is { Length: > 96 } || node.InputScopeId is not null ||
                node.PackageIcon?.Catalog is not null || node.Graph is { Points: null }) return false;
            if (node.PlaybackBinding != null || node.MediaChrome != null) return false;
            if (node.Drawing is { } drawing && !drawings.Admit(drawing, rail: true)) return false;
            if (node.Graph != null && (points += node.Graph.Points.Count) > 48) return false;
            // The ordinary snapshot validator owns HTTPS, inline PNG, handle
            // and package-icon constraints. One image can create one demand.
            if (node.Kind == ViewNodeKind.Image && (wide || ++images > 1)) return false;
            foreach (var child in node.Children)
                if (!Visit(child, depth + 1)) return false;
            return true;
        }
        if (!Visit(Root, 1)) return false;
        nodes = 0;
        wide = true;
        if (WideRoot != null && !Visit(WideRoot, 1)) return false;
        if (TallArtworkBackground && (TallRoot == null || images != 1)) return false;
        // Keep the compact + wide budget intact. A third, mutually exclusive
        // view has its own per-view limits and shares the same wire byte cap.
        nodes = combined = points = 0;
        return (TallRoot == null || Visit(TallRoot, 1)) && ViewSnapshotValidator.Validate(ToSnapshot()).Count == 0;
    }
}

// Preserve the ordinary view wire encoding (including omission of null properties)
// inside the stricter broker envelope. Never relax the broker's global object limit.
internal sealed class RailNodeJsonConverter : JsonConverter<ViewNode>
{
    public override ViewNode? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize(ref reader, SnapshotJson.Context.ViewNode);
    public override void Write(Utf8JsonWriter writer, ViewNode value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, SnapshotJson.Context.ViewNode);
}
