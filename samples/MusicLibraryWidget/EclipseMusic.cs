using System.Text.Json;
using WidgetRail.RemoteMediaTransport;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed record TrackLink(string Installation, string Key, string? Item, bool Manual)
{
    internal static TrackLink From(AddonTrack track, bool manual)
    {
        // Only stable provider tokens are portable. For a URL-shaped ID, look it up
        // again by its match key rather than persisting a possible credential.
        var safe = track.Id.Length <= 128 && track.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
        return new(track.Provider.Key, track.Key, safe ? track.Id : null, manual);
    }
}

internal sealed record AddonTrack(MusicAddon Provider, string Id, Tags Tags, string? Direct, string? Artwork, string Kind = "track", bool? Explicit = null)
{
    // Keep only the non-reversible match key in the library. Provider IDs may
    // themselves be URLs. Resolve the stream afresh at playback time.
    internal string Key => Library.Id(Provider.Key, Kind, Id);
    // A direct URL in a search result is valid for the options used to fetch
    // that page. Its catalogue identity can survive a network switch.
    internal string? ShelfCover { get; init; }
    internal SourceOption[]? DirectOptions { get; init; }
    internal AddonTrack ForPlayback(MusicAddon active) => this with
    {
        Provider = active,
        Direct = Direct != null && !(DirectOptions ?? Provider.Options).SequenceEqual(active.Options) ? null : Direct
    };
    public override string ToString() => Key;
}

internal sealed partial class EclipseMusic
{
    private static readonly PublicMediaClient Client = new(new()
    {
        MaximumRedirects = 0,
        MaximumConcurrentRequests = 4,
        MaximumQueuedRequests = 8,
        ConnectTimeout = TimeSpan.FromSeconds(4),
        OverallTimeout = TimeSpan.FromSeconds(60)
    });
    internal PublicMediaClient Transport { get; init; } = Client;
    internal Func<Uri, CancellationToken, Task<ReadOnlyMemory<byte>>>? Get { get; init; }

    internal static Uri PublicUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !PublicMediaPolicy.PublicHttps.Allows(uri))
            throw new InvalidDataException();
        return uri;
    }

    private async Task<JsonDocument> Request(string url, CancellationToken token, bool reusable = true,
        long newerThan = 0, bool stream = false, Func<JsonElement, bool>? accepts = null, Action<Response>? received = null)
    {
        var uri = PublicUri(url);
        var response = await ReadAsync(uri, reusable, token, newerThan, stream).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(response.Bytes, new() { MaxDepth = 16 });
            if (accepts != null && !accepts(doc.RootElement)) throw new InvalidDataException();
            received?.Invoke(response);
            return doc;
        }
        catch
        {
            doc?.Dispose();
            if (reusable) RejectResponse(uri, response);
            throw;
        }
    }

    private static string Text(JsonElement node, string key, int cap = 160)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(key, out var part) ||
            part.ValueKind != JsonValueKind.String) return "";
        var value = part.GetString()!.Trim();
        return value.Length > cap || value.Any(char.IsControl) ? "" : value;
    }

    internal async Task<MusicAddon> InspectAsync(string link, CancellationToken token)
    {
        var uri = PublicUri(link.Trim());
        if (uri.Fragment.Length != 0 || uri.Query.Length != 0 || link.Length > 2048) throw new InvalidDataException();
        var root = uri.AbsoluteUri.TrimEnd('/');
        if (root.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase)) root = root[..^14];
        using var doc = await Request(root + "/manifest.json", token, reusable: false);
        var data = doc.RootElement;
        var name = Text(data, "name", 60);
        var id = Text(data, "id");
        if (name.Length == 0 || id.Length == 0 || Text(data, "contentType") is not ("" or "music") ||
            !data.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Array ||
            resources.GetArrayLength() > 64) throw new InvalidDataException();
        var capabilities = resources.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String)
            .Select(e => e.GetString()!).Where(e => e is "catalog" or "stream" or "search" or "isrc" or "resolve" or "settings" or "notifications")
            .Distinct().ToArray();
        List<MusicShelf> shelves = [];
        if (capabilities.Contains("catalog") && data.TryGetProperty("catalogs", out var catalogs) && catalogs.ValueKind == JsonValueKind.Array)
            foreach (var item in catalogs.EnumerateArray())
            {
                var shelf = new MusicShelf(Text(item, "id"), Text(item, "name", 64), Text(item, "type"));
                if (shelf.Type is not ("artist" or "album" or "playlist" or "track") || !ValidId(shelf.Id) ||
                    shelf.Name == "" || shelves.Any(s => s.Id == shelf.Id)) continue;
                shelves.Add(shelf);
                if (shelves.Count == 24) break;
            }
        if (!capabilities.Contains("search") && shelves.Count == 0 &&
            !(capabilities.Contains("stream") && capabilities.Any(c => c is "isrc" or "resolve")))
            throw new InvalidDataException();
        List<SourceOption> settings = [];
        if (data.TryGetProperty("settings", out var options) && options.ValueKind == JsonValueKind.Array)
        {
            foreach (var field in options.EnumerateArray())
            {
                var key = Text(field, "key", 40);
                var label = Text(field, "label", 60);
                if (key is "" or "q" or "skip" or "artist" or "title" or "durationMs" or "isrc" || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                    label.Length == 0 || settings.Any(s => s.Key == key)) continue;
                var type = Text(field, "type");
                var toggle = type == "toggle";
                bool perNetwork = field.TryGetProperty("perNetwork", out var split) && split.ValueKind == JsonValueKind.True;
                if (type is "number" or "text")
                {
                    decimal? Number(string key) => field.TryGetProperty(key, out var f) && f.ValueKind == JsonValueKind.Number &&
                        f.TryGetDecimal(out var n) ? n : null;
                    int limit = (int)Math.Clamp(Number("maxLength") ?? 120, 1, 120);
                    var first = type == "text" ? Text(field, "default", limit) :
                        Number("default")?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    settings.Add(new(key, label, first, [], [], type, perNetwork ? first : null,
                        Number("min"), Number("max"), Number("step"), limit));
                    if (settings.Count == 6) break;
                    continue;
                }
                if (!toggle && Text(field, "type") != "select") continue;
                List<string> values = [], labels = [];
                if (toggle) { values.AddRange(["false", "true"]); labels.AddRange(["Off", "On"]); }
                else if (field.TryGetProperty("options", out var choices) && choices.ValueKind == JsonValueKind.Array)
                    foreach (var choice in choices.EnumerateArray().Take(24))
                    {
                        var value = Text(choice, "value", 64);
                        var caption = Text(choice, "label", 64);
                        if (value == "" || caption == "" || values.Contains(value)) continue;
                        values.Add(value); labels.Add(caption);
                    }
                if (values.Count < 2) continue;
                var initial = toggle && field.TryGetProperty("default", out var enabled)
                    ? enabled.ValueKind == JsonValueKind.True ? "true" : "false" : Text(field, "default", 64);
                if (!values.Contains(initial)) initial = values[0];
                settings.Add(new(key, label, initial, [.. values], [.. labels], type, perNetwork ? initial : null));
                if (settings.Count == 6) break;
            }
        }
        return new(Guid.NewGuid().ToString("N"), id, name, root, [.. settings], capabilities, [.. shelves]);
    }

    internal Func<bool>? CellularNetwork { get; init; }
    private readonly object networkGate = new();
    private long networkUntil;
    private bool cellular;

    internal bool IsCellular()
    {
        if (CellularNetwork != null) return CellularNetwork();
        lock (networkGate)
        {
            // Several providers and covers can be considered in one interaction.
            // Never enumerate Windows interfaces per row or per option.
            if (Environment.TickCount64 >= networkUntil)
            {
                cellular = DetectCellular();
                networkUntil = Environment.TickCount64 + 1000;
            }
            return cellular;
        }
    }

    // Freeze the options actually in force for a request. The protected settings
    // registry keeps both profiles. Equal pairs retain their existing disk keys.
    internal MusicAddon ActiveSource(MusicAddon source)
    {
        if (!source.Options.Any(o => o.Cellular != null && o.Cellular != o.Value)) return source;
        bool mobile = IsCellular();
        return source with { Options = source.Options.Select(option =>
        {
            if (option.Cellular == null || option.Cellular == option.Value) return option;
            var selected = mobile ? option.Cellular : option.Value;
            return option with { Value = selected, Cellular = selected };
        }).ToArray() };
    }

    private static bool DetectCellular()
    {
        try
        {
            var active = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                    n.GetIPProperties().GatewayAddresses.Count > 0).ToArray();
            return active.Length > 0 && active.All(n => n.NetworkInterfaceType is
                System.Net.NetworkInformation.NetworkInterfaceType.Wwanpp or System.Net.NetworkInformation.NetworkInterfaceType.Wwanpp2);
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { return false; }
    }

    private string Options(MusicAddon source, string prefix)
    {
        if (source.Options.Length == 0) return "";
        return prefix + string.Join("&", ActiveSource(source).Options.Select(s => s.Key + "=" +
            Uri.EscapeDataString(s.Value)));
    }

    internal async Task<WidgetEncodedArtwork?> ArtworkAsync(string link, CancellationToken token) =>
        (await ReadCoverAsync(link,token).ConfigureAwait(false))?.Image;

    internal sealed record CoverResponse(WidgetEncodedArtwork Image, bool MayStore);

    internal static bool IsThrottled(Exception error) =>
        error is PublicMediaException { RetryAfter: not null } or PublicMediaException { Failure: PublicMediaFailure.Busy };

    internal async Task<CoverResponse?> ReadCoverAsync(string link, CancellationToken token, long newerThan = 0,
        bool reportThrottle = false)
    {
        try
        {
            var response = await ReadAsync(PublicUri(link), true, token, newerThan).ConfigureAwait(false);
            if (SavedArtwork.Decode(response.Bytes) is { } image) return new(image, response.MayStore);
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException) &&
            !(reportThrottle && IsThrottled(e))) { }
        return null;
    }

    internal async Task<MediaPlayerSource> ResolveAsync(AddonTrack track,
        Func<string, CancellationToken, ValueTask<MediaPlayerSource>> prepare, CancellationToken token, Action? waiting = null)
    {
        var uri = await ResolveUriAsync(track,token,waiting).ConfigureAwait(false);
        var result = await prepare(uri.AbsoluteUri, token);
        if (result.Kind != MediaPlayerSourceKind.StreamReference || !result.IsWellFormed()) throw new InvalidDataException();
        return result;
    }

    internal async Task<Uri> ResolveUriAsync(AddonTrack track, CancellationToken token, Action? waiting = null) =>
        (await ResolveLinkAsync(track,token,waiting).ConfigureAwait(false)).Address;

    internal async Task<(Uri Address,long? ExpiresAt)> ResolveLinkAsync(AddonTrack track,CancellationToken token,Action? waiting=null)
    {
        long? expiresAt=null;
        token.ThrowIfCancellationRequested();
        if (!track.Provider.Plays || !ValidId(track.Id) || track.Kind != "track") throw new InvalidDataException();
        var url = track.Direct;
        if (url == null)
        {
            using var doc = await StreamReply(track, waiting, token);
            if (doc.RootElement.TryGetProperty("encrypted", out var encrypted) && encrypted.ValueKind != JsonValueKind.False)
                throw new InvalidDataException();
            var data = doc.RootElement;
            if (Text(data, "manifest") is not ("" or "none")) throw new InvalidDataException();
            if (data.TryGetProperty("expiresAt", out var expiry) && expiry.ValueKind == JsonValueKind.Number &&
                expiry.TryGetInt64(out var unix))
            {
                expiresAt = unix > 100000000000 ? unix / 1000 : unix;
                if (expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) throw new InvalidDataException();
            }
            url = Text(data, "url", 8192);
        }
        var uri = PublicUri(url);
        if (uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
            uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        return (uri,expiresAt);
    }
}
