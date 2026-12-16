using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

/// <summary>One decorative fragment, bounded independently of a widget page.</summary>
public sealed record RailIcon([property: JsonConverter(typeof(RailNodeJsonConverter))] ViewNode Root, string AccessibleName)
{
    /// <summary>Monotonic time for progress values expressed in seconds. No polling of the provider.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ProgressTimestamp { get; init; }
    public const int MaximumNodes = 10;
    public const int MaximumDepth = 4;
    public const int MaximumBytes = 32 * 1024;

    // Use the ordinary passive focus-fragment rules to reject input, scope and
    // resource declarations. No second presentation vocabulary on the wire.
    public ViewSnapshot ToSnapshot() => new()
    {
        Sequence = 1, WidgetInstanceId = "rail.host", ActiveInputScopeId = "rail.host",
        Root = new() { Kind = ViewNodeKind.FocusPresentationSurface, Id = "rail.host",
            DefaultFocusPresentation = Root, Children = [new() { Kind = ViewNodeKind.Spacer, Id = "rail.slot" }] }
    };

    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(AccessibleName) || AccessibleName.Length > 96 || AccessibleName.Any(char.IsControl))
            return false;
        if (ProgressTimestamp is < 0 || ProgressTimestamp > Environment.TickCount64) return false;
        int nodes = 0, images = 0, points = 0;
        bool Visit(ViewNode? node, int depth)
        {
            if (node is null || ++nodes > MaximumNodes || depth > MaximumDepth || node.Children is null ||
                node.Kind is not (ViewNodeKind.Grid or ViewNodeKind.Stack or ViewNodeKind.Row or ViewNodeKind.Text or
                    ViewNodeKind.Progress or ViewNodeKind.LineGraph or ViewNodeKind.Icon or ViewNodeKind.ControllerGlyph or
                    ViewNodeKind.Spacer or ViewNodeKind.Image) ||
                node.ActionId is not null || node.Intent is not null || node.AnnounceChanges || node.ArtworkHandle is not null ||
                node.ImageIsPublicMedia || node.FocusPresentation is not null || node.DefaultFocusPresentation is not null ||
                node.Text is { Length: > 24 } || node.StyleClasses is not { Count: <= 8 } ||
                node.ContextActions is not { Count: 0 } || node.Shortcuts is not { Count: 0 } ||
                node.AccessibilityLabel is { Length: > 96 } || node.InputScopeId is not null ||
                node.PackageIcon is not null || node.Graph is { Points: null }) return false;
            if (node.Graph != null && (points += node.Graph.Points.Count) > 48) return false;
            // HTTPS identifies pixels already decoded by this same widget. The
            // icon renderer must never make a network request on this basis.
            if (node.Kind == ViewNodeKind.Image && (++images > 1 ||
                node.ImageSource is not { Length: > 0 and <= 2048 } ||
                !Uri.TryCreate(node.ImageSource, UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)) return false;
            foreach (var child in node.Children)
                if (!Visit(child, depth + 1)) return false;
            return true;
        }
        return Visit(Root, 1) && ViewSnapshotValidator.Validate(ToSnapshot()).Count == 0;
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
