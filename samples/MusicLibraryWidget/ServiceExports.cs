using System.Text;
using System.Text.Json;
using WidgetRail.Samples.Shared;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

// An offline export has no verifiable account identity. Exact reimports are
// idempotent, but a different file must never overwrite a connected playlist.
internal sealed record ServiceExport(string Provider, MusicTransfer Collection)
{
    internal const int MaximumBytes = 16 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static ServiceExport[] Parse(IEnumerable<(string Name, byte[] Data)> files, CancellationToken token)
    {
        var results = new List<ServiceExport>();
        int remaining = MaximumBytes, positions = 0;
        foreach (var (file, bytes) in files)
        {
            token.ThrowIfCancellationRequested();
            if (bytes.Length == 0 || (remaining -= bytes.Length) < 0) throw new InvalidDataException();
            string text = Utf8.GetString(bytes).TrimStart('\ufeff');
            var scope = Library.Id("export", file, text);
            void Add(string provider, string key, string name, TransferTrack[] entries)
            {
                if (entries.Length == 0) return;
                if (results.Count == 500 || (positions += entries.Length) > Library.MaxPlaylistPositions)
                    throw new InvalidDataException();
                var item = new MusicTransfer(scope, key, WidgetPlayerTimeline.Label(name, "Imported songs"), entries);
                item.Validate();
                results.Add(new(provider, item));
            }

            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case ".json":
                    using (var json = JsonDocument.Parse(text, new() { MaxDepth = 32 }))
                    {
                        var root = json.RootElement;
                        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
                        if (root.TryGetProperty("tracks", out var saved))
                            Add("Spotify", "saved", "Saved tracks", Spotify(saved, false, token));
                        else if (root.TryGetProperty("playlists", out var lists) && lists.ValueKind == JsonValueKind.Array)
                        {
                            int n = 0;
                            foreach (var list in lists.EnumerateArray())
                            {
                                token.ThrowIfCancellationRequested();
                                if (list.ValueKind != JsonValueKind.Object || !list.TryGetProperty("items", out var items))
                                    throw new InvalidDataException();
                                Add("Spotify", "list." + n++, Text(list,"name"), Spotify(items, true, token));
                            }
                        }
                        else throw new InvalidDataException();
                    }
                    break;
                case ".csv":
                    Add("YouTube Music","takeout",Path.GetFileNameWithoutExtension(file),Takeout(text, token));
                    break;
                default: throw new InvalidDataException();
            }
        }
        if (results.Count == 0) throw new InvalidDataException();

        // Playlist videos.csv often contains only IDs and timestamps. Join
        // only against library rows explicitly selected in this picker.
        var metadata = results.Where(e => e.Provider == "YouTube Music").SelectMany(e => e.Collection.Tracks)
            .Where(t => !t.Unavailable).GroupBy(t => t.Id).Select(g => g.Distinct().Take(2).ToArray())
            .Where(set => set.Length == 1).ToDictionary(set => set[0].Id, set => set[0]);
        foreach (var item in results.Where(e => e.Provider == "YouTube Music"))
        {
            var rows = item.Collection.Tracks;
            for (int i = 0; i < rows.Length; i++)
                if (rows[i].Unavailable && metadata.TryGetValue(rows[i].Id, out var match)) rows[i] = match;
        }
        return results.ToArray();
    }

    private static string Text(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? WidgetPlayerTimeline.Label(value.GetString()) : "";

    private static TransferTrack[] Spotify(JsonElement rows, bool playlist, CancellationToken token)
    {
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > Library.PlaylistLimit)
            throw new InvalidDataException();
        var tracks = new List<TransferTrack>();
        foreach (var row in rows.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            var track = row;
            if (playlist && (!row.TryGetProperty("track", out track) || track.ValueKind == JsonValueKind.Null))
            {
                if (!row.TryGetProperty("localTrack", out track) || track.ValueKind != JsonValueKind.Object)
                {
                    if (!row.TryGetProperty("track", out _) && !row.TryGetProperty("episode", out _))
                        throw new InvalidDataException();
                    tracks.Add(new("gap." + tracks.Count, "Spotify entry", Unavailable:true));
                    continue;
                }
            }
            if (track.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            var name = Text(track, playlist ? "trackName" : "track");
            var artist = Text(track, playlist ? "artistName" : "artist");
            var album = Text(track, playlist ? "albumName" : "album");
            var uri = Text(track, playlist ? "trackUri" : "uri");
            if (name.Length == 0) throw new InvalidDataException();
            // Never open a URI or local file named by a playlist.
            var id = uri.StartsWith("spotify:track:", StringComparison.Ordinal) && uri.Length > 14 &&
                uri[14..].All(char.IsAsciiLetterOrDigit) ? uri[14..] : Library.Id(name,artist,album);
            tracks.Add(new(id,name,artist,album));
        }
        return tracks.ToArray();
    }

    private static TransferTrack[] Takeout(string text, CancellationToken token)
    {
        var tracks = new List<TransferTrack>();
        string[]? header = null;
        foreach (var line in Records(text))
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;
            var row = PlaylistImport.Fields(line);
            if (header == null)
            {
                header = row.Select(s => s.ToLowerInvariant()).ToArray();
                if (!header.Contains("video id") || header.Distinct().Count() != header.Length)
                    throw new InvalidDataException();
                continue;
            }
            if (row.Length != header.Length || tracks.Count == Library.PlaylistLimit) throw new InvalidDataException();
            string Field(params string[] names)
            {
                var index = Array.FindIndex(header, names.Contains);
                return index < 0 ? "" : WidgetPlayerTimeline.Label(row[index]);
            }
            var id = Field("video id");
            var title = Field("song title","track title","title","video title");
            if (id.Length is 0 or > 64 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
                throw new InvalidDataException();
            var artist = Field("artist name 1","artist name","artist","artists");
            tracks.Add(new(id,title.Length > 0 ? title : "YouTube video · " + id,artist,Field("album title","album"),
                Unavailable:title.Length == 0));
        }
        return tracks.ToArray();
    }

    private static IEnumerable<string> Records(string text)
    {
        bool inQuote = false;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') inQuote = !inQuote;
            if (inQuote || text[i] is not ('\r' or '\n')) continue;
            yield return text[start..i];
            start = i + 1;
        }
        if (inQuote) throw new InvalidDataException();
        if (start < text.Length) yield return text[start..];
    }
}
