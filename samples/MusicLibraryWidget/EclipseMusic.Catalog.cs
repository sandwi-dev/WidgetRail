using System.Text.Json;
using WidgetRail.RemoteMediaTransport;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed partial class EclipseMusic
{
    private static bool ValidId(string id) => id.Length is > 0 and <= 512 && id is not ("." or "..") && !id.Any(char.IsControl);
    private static string Segment(string id) => ValidId(id) ? Uri.EscapeDataString(id) : throw new InvalidDataException();

    private async Task<JsonDocument> StreamReply(AddonTrack item, Action? waiting, CancellationToken token)
    {
        var url = item.Provider.BaseUrl + "/stream/" + Segment(item.Id) + Options(item.Provider, "?");
        // A previous play may have been cancelled while the provider prepared
        // this item. Honour the remaining interval outside the request slots.
        var pending = Cooldowns.Remaining(Library.Id("stream", PublicUri(url).AbsoluteUri));
        if (pending > TimeSpan.Zero)
        {
            waiting?.Invoke();
            await Task.Delay(pending, token);
        }
        for (int attempt = 0; ; attempt++)
        {
            try { return await Request(url, token, reusable: false, stream: true); }
            catch (PublicMediaException e) when (attempt < 2 && e.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable && e.RetryAfter is { TotalSeconds: <= 30 } delay)
            {
                if (attempt == 0) waiting?.Invoke();
                await Task.Delay(delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay, token);
            }
        }
    }

    private static long Duration(JsonElement item)
    {
        long Milliseconds(string field, int multiplier) =>
            item.TryGetProperty(field, out var prop) && prop.ValueKind == JsonValueKind.Number &&
            prop.TryGetDouble(out var number) && number * multiplier is > 0 and <= 604800000 ? (long)(number * multiplier) : 0;
        var duration = Milliseconds("durationMs", 1);
        return duration > 0 ? duration : Milliseconds("duration", 1000);
    }

    private static bool? ExplicitFlag(JsonElement item) =>
        item.TryGetProperty("explicit", out var flag) && flag.ValueKind is JsonValueKind.False or JsonValueKind.True ? flag.GetBoolean() : null;

    private static AddonTrack? Parse(MusicAddon source, JsonElement item, string kind)
    {
        var id = Text(item, "id", 512);
        var title = Text(item, "title");
        if (title.Length == 0 && kind is "artist" or "playlist") title = Text(item, "name");
        var artist = Text(item, "artist");
        if (!ValidId(id) || title == "" || (kind is "track" or "album" && artist == "") ||
            Text(item, "type") is { Length: > 0 } type && type != kind) return null;
        var tags = new Tags(title, artist, Text(item, "album"), Isrc: Library.Isrc(Text(item, "isrc")),
            DurationMs: Duration(item), Tagged: true);
        string? Link(string key) => Text(item, key, 8192) is { Length: > 0 } link &&
            Uri.TryCreate(link, UriKind.Absolute, out var uri) && PublicMediaPolicy.PublicHttps.Allows(uri) ? link : null;
        return new(source, id, tags, Link("streamURL"), Link("artworkURL"), kind, ExplicitFlag(item));
    }

    private static IEnumerable<AddonTrack> Read(MusicAddon source, MusicAddon active, JsonElement data, string field, string kind)
    {
        if (!data.TryGetProperty(field, out var items) || items.ValueKind != JsonValueKind.Array) yield break;
        foreach (var item in items.EnumerateArray().Take(100))
            if (Parse(source, item, kind) is { } parsed)
                yield return parsed.Direct == null ? parsed : parsed with { DirectOptions = active.Options };
    }

    internal async Task<AddonTrack[]> BrowseAsync(MusicAddon source, string query, CancellationToken token, long newerThan = 0)
    {
        if (!source.Enabled || !source.Supports("search") || string.IsNullOrWhiteSpace(query)) return [];
        var active = ActiveSource(source);
        using var doc = await Request(source.BaseUrl + "/search?q=" + Uri.EscapeDataString(query) + Options(active, "&"), token,
            newerThan: newerThan, accepts: static root => root.ValueKind == JsonValueKind.Object);
        return new[] { "track", "album", "artist", "playlist" }.SelectMany(kind => Read(source, active, doc.RootElement, kind + "s", kind))
            .DistinctBy(i => i.Key).ToArray();
    }

    internal async Task<(AddonTrack[] Items, bool More, int FreshSeconds)> ShelfAsync(
        MusicAddon source, MusicShelf shelf, int skip, CancellationToken token, bool revalidate = false)
    {
        if (!source.Enabled || !source.Shelves.Contains(shelf) || skip % 100 != 0 || skip is < 0 or > 9900)
            throw new InvalidDataException();
        var active = ActiveSource(source);
        int seconds = 0;
        using var doc = await Request(source.BaseUrl + "/catalog/" + Segment(shelf.Id) + "?skip=" + skip + Options(active, "&"), token,
            newerThan: revalidate ? ResponseVersion : 0,
            accepts: static root => root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("items", out var page) && page.ValueKind == JsonValueKind.Array && page.GetArrayLength() <= 100,
            received: response => seconds = response.MayStore
                ? (int)Math.Clamp(response.Http?.FreshFor?.TotalSeconds ?? 21600, 0, 21600) : 0);
        var items = doc.RootElement.GetProperty("items");
        var batch = Read(source,active,doc.RootElement,"items",shelf.Type).Select(item =>
            seconds>0 && item.Artwork != null ? item with { ShelfCover=ShelfCache.CoverKey(active,item.Artwork) } : item);
        return (batch.ToArray(),items.GetArrayLength()==100 && skip<9900,seconds);
    }

    internal async Task<AddonTrack[]> DetailsAsync(AddonTrack item, CancellationToken token, long newerThan = 0)
    {
        if (!item.Provider.Enabled || item.Kind is not ("album" or "artist" or "playlist")) throw new InvalidDataException();
        var active = ActiveSource(item.Provider);
        using var doc = await Request(item.Provider.BaseUrl + "/" + item.Kind + "/" + Segment(item.Id) + Options(active, "?"), token,
            newerThan: newerThan, accepts: static root => root.ValueKind == JsonValueKind.Object);
        var data = doc.RootElement;
        return Read(item.Provider, active, data, item.Kind == "artist" ? "topTracks" : "tracks", "track")
            .Concat(Read(item.Provider, active, data, "albums", "album")).ToArray();
    }

    private static bool MatchesCodeReply(JsonElement result, Recording recording)
    {
        var wanted = recording.Tags;
        bool Agrees(string field, string expected, Func<string,string> normalize)
        {
            if (!result.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null) return true;
            if (value.ValueKind != JsonValueKind.String) return false;
            var text = Text(result, field);
            if (text.Length == 0) return string.IsNullOrWhiteSpace(value.GetString());
            return expected.Length == 0 || normalize(text) == normalize(expected);
        }
        var duration = Duration(result);
        return Agrees("type", "track", static s => s) &&
            Agrees("isrc", wanted.Isrc!, static s => Library.Isrc(s) ?? "") &&
            Agrees("artist", wanted.Artist, Library.Normal) && Agrees("title", wanted.Title, Library.Normal) &&
            Agrees("album", wanted.Album, Library.AlbumName) &&
            (duration == 0 || wanted.DurationMs == 0 || Math.Abs(duration - wanted.DurationMs) <= 1500) &&
            (recording.Explicit == null || ExplicitFlag(result) is not { } flag || flag == recording.Explicit);
    }

    internal async Task<AddonTrack?> MatchAsync(MusicAddon source, Recording recording, CancellationToken token,
        Action<MusicAddon,AddonTrack[]>? searched = null)
    {
        if (!source.Enabled) return null;
        var wanted = recording.Tags;
        var link = recording.Link?.Installation == source.Key ? recording.Link : null;
        if (link?.Item is { } id && ValidId(id) && link.Key == Library.Id(source.Key, "track", id))
            return new(source, id, wanted, null, null, Explicit: recording.Explicit);
        if (link is not { Manual: true } && wanted.Isrc is { } isrc && source.Supports("isrc"))
        {
            try
            {
                using var doc = await Request(source.BaseUrl + "/resolve-isrc?isrc=" + Uri.EscapeDataString(isrc) + Options(source, "&"), token);
                var result = doc.RootElement;
                var itemId = Text(result, "trackId", 512);
                if (itemId == "") itemId = Text(result, "id", 512);
                // The endpoint may return only a trackId. Check every supplied
                // qualifier independently, without treating the reply as a
                // complete search result or copying it into library metadata.
                if (ValidId(itemId) && MatchesCodeReply(result, recording))
                    return new(source, itemId, wanted, null, null, Explicit: recording.Explicit);
            }
            catch (PublicMediaException e) when (e.Failure == PublicMediaFailure.LinkUnavailable) { }
        }
        if (wanted.Artist == "" || wanted.Title == "") return null;
        AddonTrack? resolved = null;
        if (link is not { Manual: true } && source.Supports("resolve"))
        {
            try
            {
                using var doc = await Request(source.BaseUrl + "/resolve?title=" + Uri.EscapeDataString(wanted.Title) +
                    "&artist=" + Uri.EscapeDataString(wanted.Artist) + (wanted.Isrc == null ? "" : "&isrc=" + wanted.Isrc) +
                    (wanted.DurationMs == 0 ? "" : "&durationMs=" + wanted.DurationMs) + Options(source, "&"), token);
                if (doc.RootElement.TryGetProperty("item", out var entry) && Parse(source, entry, "track") is { } match)
                {
                    if (RecordingConfidence.PlaybackScore(recording,match) == 100) return match;
                    resolved = match;
                }
            }
            catch (PublicMediaException e) when (e.Failure == PublicMediaFailure.LinkUnavailable) { }
        }
        var results = await BrowseAsync(source, wanted.Artist + " " + wanted.Title, token);
        searched?.Invoke(source,results);
        var songs = results.Where(t => t.Kind == "track");
        if (link is { Manual:true }) return songs.FirstOrDefault(t => t.Key == link.Key);
        return RecordingConfidence.ForPlayback(recording,resolved == null ? songs : songs.Prepend(resolved));
    }

    // Some catalogues index one edition under multiple delivery IDs. Only fold
    // duplicates if every candidate agrees on recording AND release metadata.
    internal static AddonTrack? UniqueRecording(IReadOnlyList<AddonTrack> candidates)
    {
        if (candidates.Count == 0) return null;
        var first = candidates[0];
        if (candidates.Count == 1) return first;
        if (first.Tags.Isrc == null || first.Tags.Album.Length == 0 || first.Tags.DurationMs <= 0 ||
            !candidates.All(t => t.Provider.Key == first.Provider.Key && t.Explicit == first.Explicit &&
                t.Tags.DurationMs == first.Tags.DurationMs && t.Tags.Isrc == first.Tags.Isrc &&
                Library.AlbumName(t.Tags.Album) == Library.AlbumName(first.Tags.Album) &&
                Library.CompareRecording(first.Tags, t.Tags) == Library.RecordingMatch.Identifier))
            return null;
        return candidates.MinBy(t => t.Id, StringComparer.Ordinal);
    }
}
