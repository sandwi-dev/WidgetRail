using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

/// <summary>Typed payloads for the standard intent schemas. Routing, schema
/// validation and permissions remain with the normal intent pipeline.</summary>
public static partial class WidgetIntentPayload
{
    public static JsonElement Web(string url) =>
        JsonSerializer.SerializeToElement(new Link(url), PayloadJson.Default.Link);

    public static JsonElement Video(string provider, string videoId, double? startTimeSeconds = null) =>
        JsonSerializer.SerializeToElement(new Playback(provider, videoId, startTimeSeconds), PayloadJson.Default.Playback);

    public static JsonElement VideoSearch(string provider, string query) =>
        JsonSerializer.SerializeToElement(new Search(provider, query), PayloadJson.Default.Search);

    private sealed record Link(string url);
    private sealed record Playback(string provider, string videoId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? startTimeSeconds);
    private sealed record Search(string provider, string query);

    [JsonSerializable(typeof(Link))]
    [JsonSerializable(typeof(Playback))]
    [JsonSerializable(typeof(Search))]
    private sealed partial class PayloadJson : JsonSerializerContext;
}
