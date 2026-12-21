using System.Net;
using System.Text.Json;

namespace WidgetRail.Samples.MusicLibrary;

// Rate-limited recording lookup shared by interactive and bulk requests. Keep this service separate from stream discovery:
// the catalogue's core recording identifiers do not confer playback rights.
internal static class RecordingMetadata
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static long next;
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.GZip,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    { Timeout = TimeSpan.FromSeconds(9), MaxResponseContentBufferSize = 1024 * 1024 };

    internal static async Task<Tags?> LookupAsync(Tags wanted, CancellationToken token, ProviderCooldowns? cooldowns = null)
    {
        if (wanted.Artist.Length == 0 || wanted.Title.Length == 0 || wanted.Isrc == null &&
            (wanted.DurationMs == 0 || wanted.Album.Length == 0)) return null;
        static string Quote(string value) => JsonSerializer.Serialize(value, SourceJson.Default.String);
        var query = wanted.Isrc is { } isrc ? "isrc:" + isrc :
            "recording:" + Quote(wanted.Title) + " AND artist:" + Quote(wanted.Artist) + " AND release:" + Quote(wanted.Album);
        var result = await ReadMusicBrainzAsync(new Uri(
            "https://musicbrainz.org/ws/2/recording/?fmt=json&limit=15&query=" + Uri.EscapeDataString(query)),token,cooldowns).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(result.Bytes, new() { MaxDepth = 32 });
        return Enrich(doc.RootElement, wanted);
    }

    // Both recording enrichment and explicit artist requests share the service limit.
    internal static async Task<(ReadOnlyMemory<byte> Bytes, TimeSpan? Fresh)> ReadMusicBrainzAsync(
        Uri resource, CancellationToken token, ProviderCooldowns? cooldowns)
    {
        if (!resource.AbsoluteUri.StartsWith("https://musicbrainz.org/ws/2/",StringComparison.Ordinal))
            throw new InvalidDataException();
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (cooldowns?.Waiting("musicbrainz.org") == true) throw new IOException();
            var wait = next - Environment.TickCount64;
            if (wait > 1500) throw new IOException();
            if (wait > 0) await Task.Delay((int)wait, token).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, resource);
            request.Headers.UserAgent.ParseAdd("WidgetRail-MusicLibrary/0.1 ( https://github.com/sandwi-dev/WidgetRail )");
            next = Environment.TickCount64 + 1100;
            using var response = await Client.SendAsync(request, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
            {
                var delay = response.Headers.RetryAfter?.Delta ??
                    response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromMinutes(1);
                var ms = (long)Math.Clamp(delay.TotalMilliseconds,60000,86400000);
                next = Environment.TickCount64 + ms;
                cooldowns?.Record("musicbrainz.org",TimeSpan.FromMilliseconds(ms));
            }
            response.EnsureSuccessStatusCode();
            var policy = response.Headers.CacheControl;
            var freshness = policy is { NoStore:true } or { NoCache:true } ? TimeSpan.Zero :
                policy?.MaxAge is { } age ? age - (response.Headers.Age ?? TimeSpan.Zero) :
                response.Content.Headers.Expires - DateTimeOffset.UtcNow;
            return (await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false), freshness);
        }
        finally { Gate.Release(); }
    }

    internal static Tags? Enrich(JsonElement data, Tags wanted)
    {
        static string Read(JsonElement e, string key) => e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String &&
            p.GetString() is { Length: <= 160 } text && !text.Any(char.IsControl) ? text : "";
        var choices = new HashSet<Tags>();
        foreach (var row in data.GetProperty("recordings").EnumerateArray().Take(15))
        {
            if (!row.TryGetProperty("artist-credit", out var credits) || !row.TryGetProperty("releases", out var releases) ||
                !row.TryGetProperty("isrcs", out var codes)) continue;
            var artist = string.Concat(credits.EnumerateArray().Select(c => Read(c, "name") + Read(c, "joinphrase")));
            long length = row.TryGetProperty("length", out var duration) && duration.ValueKind == JsonValueKind.Number &&
                duration.TryGetInt64(out long ms) && ms is > 0 and <= 604800000 ? ms : 0;
            foreach (var code in codes.EnumerateArray().Select(c => Library.Isrc(c.GetString())).OfType<string>())
                foreach (var release in releases.EnumerateArray().Take(20))
                {
                    var album = Read(release, "title");
                    var candidate = new Tags(Read(row, "title"), artist, album, DurationMs: length, Isrc: code, Tagged: true);
                    if (Library.CompareRecording(wanted, candidate) is not (Library.RecordingMatch.Identifier or Library.RecordingMatch.Metadata)) continue;
                    choices.Add(wanted with
                    {
                        Isrc = code,
                        DurationMs = wanted.DurationMs == 0 ? length : wanted.DurationMs,
                        Album = wanted.Album == "" ? album : wanted.Album
                    });
                    if (choices.Count > 1) return null;
                }
        }
        return choices.SingleOrDefault();
    }
}
