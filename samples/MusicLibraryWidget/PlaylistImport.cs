using System.Text;
using WidgetRail.Samples.Shared;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

// User exports are references. Only the chosen export is opened, never its entries.
internal sealed record PlaylistImport(string Name, Recording[] Tracks)
{
    internal string? PlaylistId { get; init; }
    internal PlaylistLink? Link { get; init; }
    internal string[]? States { get; init; }
    internal string? Summary { get; init; }
    internal bool Replacing { get; init; }
    internal string? ExistingCopy { get; init; }
    internal string? PartialSource { get; init; }

    internal bool SameCopy(Playlist saved) => PartialSource != null && saved.Link == null &&
        saved.PartialSource == PartialSource && saved.Name == Name && saved.Entries.Length == Tracks.Length &&
        saved.Entries.SequenceEqual(Tracks.Select(track => track.Id));

    internal static PlaylistImport FromService(string provider, MusicTransfer data, Library library, Func<Recording, bool> visible)
    {
        data.Validate();
        var listId = data.Incomplete ? null : Library.Id("service-list",provider,data.Account,data.Collection);
        var previous = listId == null ? null : library.Playlists.FirstOrDefault(list => list.Id == listId);
        var known = library.Songs.Values.Where(item => item.Tags.Tagged && visible(item) && library.Selected(item) != null)
            .ToLookup(item => Library.Normal(item.Tags.Title));
        var tracks = new Recording[data.Tracks.Length];
        var states = new string[tracks.Length];
        int matched = 0, review = 0, unavailable = 0, choices = 0;
        for (int i = 0; i < tracks.Length; ++i)
        {
            var row = data.Tracks[i];
            var tags = new Tags(row.Title,row.Artist,row.Album,DurationMs:row.DurationMs,
                Isrc:Library.Isrc(row.Isrc),Tagged:true);
            var id = Library.Id("service-track",provider,data.Account,row.Unavailable ? data.Collection : "",row.Id);
            var song = library.Songs.GetValueOrDefault(id);
            if (song != null && !row.Unavailable) song = RecordingDetails.MergeImport(song, tags);
            // The listener's saved add-on choice survives a playlist refresh.
            // A saved choice is not evidence that a stream is available now.
            if (!row.Unavailable && song?.Link is { Manual:true })
            {
                tracks[i] = song;
                states[i] = "Saved choice";
                choices++;
                continue;
            }
            if (song != null && library.Selected(song) is { } selected)
            {
                tracks[i] = song;
                states[i] = selected.Origin;
                matched++;
                continue;
            }
            // A previous unresolved reference remains unresolved even after a
            // rescan. Only the listener can choose its first file.
            var group = row.Unavailable ? [] : known[Library.Normal(tags.Title)].Take(129).ToArray();
            var matches = song == null && group.Length <= 128 ?
                group.Where(s => Library.SameRecording(s.Tags,tags)).Take(2).ToArray() : [];
            if (matches is [var found])
            {
                tracks[i] = found;
                states[i] = library.Selected(found)!.Origin;
                matched++;
                continue;
            }
            tracks[i] = song ?? new(id,tags with { Tagged = false },[]);
            if (row.Unavailable) { states[i] = "Unavailable"; unavailable++; }
            else if (group.Length > 0) { states[i] = "Review source"; review++; }
            else states[i] = "Missing";
        }
        var saved = choices switch { 0 => "", 1 => "1 saved choice  ·  ", _ => $"{choices} saved choices  ·  " };
        var changes = "";
        if (previous != null)
        {
            var counts = previous.Entries.CountBy(static k => k).ToDictionary();
            int retained = 0;
            foreach (var track in tracks)
                if (counts.GetValueOrDefault(track.Id) > 0) { retained++; counts[track.Id]--; }
            changes = retained == tracks.Length && retained == previous.Entries.Length &&
                !previous.Entries.SequenceEqual(tracks.Select(t => t.Id))
                ? "  ·  Order changed"
                : $"  ·  {tracks.Length - retained} added, {previous.Entries.Length - retained} removed";
        }
        var name = data.Incomplete ? WidgetPlayerTimeline.Label($"Partial · {data.Name}") : data.Name;
        var result = new PlaylistImport(name,tracks)
        {
            PlaylistId = listId, States = states, Replacing = previous != null,
            PartialSource = data.Incomplete ? Library.Id("partial", provider, data.Account, data.Collection,
                data.ReportedCount!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null,
            Link = listId == null || provider is not (MusicTransfer.Spotify or MusicTransfer.YouTube) ? null :
                new(provider == MusicTransfer.Spotify ? "Spotify" : "YouTube Music",
                    Library.Id(provider,data.Account)[..8], DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
        };
        var copy = data.Incomplete ? library.Playlists.FirstOrDefault(result.SameCopy) : null;
        var count = data.Incomplete
            ? $"{tracks.Length} of {data.ReportedCount} entries · {(copy == null ? "separate copy" : "already saved")}"
            : $"{tracks.Length} entries";
        return result with
        {
            ExistingCopy = copy?.Id,
            Summary = $"{name}  ·  {count}{changes}\n{matched} matched  ·  {saved}{review} to review  ·  " +
                $"{tracks.Length - matched - choices - review - unavailable} missing  ·  {unavailable} unavailable"
        };
    }

    internal static bool Supports(string path) => Path.GetExtension(path.Trim('"')).ToLowerInvariant() is
        ".m3u" or ".m3u8" or ".csv";

    internal static async Task<PlaylistImport> ReadAsync(string path, Recording[] library, CancellationToken token)
    {
        path = path.Trim('"');
        if (!Supports(path) || !LocalMusic.Allowed(path)) throw new InvalidDataException();
        await using var stream = LocalMusic.Open(path);
        if (stream.Length is 0 or > 524288) throw new InvalidDataException();
        byte[] bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        var lines = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\ufeff')
            .Split(['\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var tracks = new List<Recording>();
        void Add(Recording? match, Tags tags, string key)
        {
            if (tracks.Count == 1000) throw new InvalidDataException();
            tracks.Add(match ?? new(Library.Id("playlist-gap", key), tags with { Tagged = false }, []));
        }

        if (Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            if (lines.Length < 2) throw new InvalidDataException();
            var columns = Fields(lines[0]).Select(text => text.ToLowerInvariant()).ToArray();
            if (!columns.Contains("title") && !columns.Contains("track name")) throw new InvalidDataException();
            var byTitle = library.Where(song => song.Tags.Tagged).ToLookup(song => Library.Normal(song.Tags.Title));
            foreach (var line in lines.Skip(1))
            {
                token.ThrowIfCancellationRequested();
                var row = Fields(line);
                if (row.Length != columns.Length) throw new InvalidDataException();
                string Field(params string[] keys)
                {
                    int index = Array.FindIndex(columns, keys.Contains);
                    string value = index < 0 ? "" : WidgetPlayerTimeline.Label(row[index]);
                    if (value.Contains("://")) throw new InvalidDataException();
                    return value;
                }
                var title = Field("title", "track name");
                if (title.Length == 0) throw new InvalidDataException();
                long.TryParse(Field("durationms", "duration (ms)"), out var duration);
                var tags = new Tags(title, Field("artist", "artist name(s)"), Field("album", "album name"),
                    Isrc: Library.Isrc(Field("isrc")), DurationMs: Math.Clamp(duration, 0, 604800000), Tagged: true);
                var group = byTitle[Library.Normal(title)].Take(129).ToArray();
                var matches = group.Length <= 128 ? group.Where(song => Library.SameRecording(song.Tags, tags)).Take(2).ToArray() : [];
                Add(matches is [var match] ? match : null, tags, Library.Id(tags.Title, tags.Artist, tags.Album,
                    tags.Isrc ?? "", FormattableString.Invariant($"{tags.DurationMs}")));
            }
        }
        else
        {
            var paths = library.SelectMany(song => song.Files.Where(file => file.Path != null)
                .Select(file => (File: file, Song: song))).ToLookup(entry => entry.File.Path!, StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines)
            {
                token.ThrowIfCancellationRequested();
                if (line.StartsWith('#')) continue;
                Recording? match = null;
                string name = "Unavailable entry " + (tracks.Count + 1);
                var key = Library.Id(line);
                if (!line.Contains("://") && !line.StartsWith(@"\\") && !line.StartsWith("//") &&
                    (!Path.IsPathRooted(line) || MediaPlayerSource.IsLocalPath(line)))
                {
                    try
                    {
                        var local = Path.GetFullPath(line, Path.GetDirectoryName(path)!);
                        if (MediaPlayerSource.IsLocalPath(local) && LocalMusic.Supported(local))
                        {
                            name = WidgetPlayerTimeline.Label(Path.GetFileNameWithoutExtension(local), name);
                            var choices = paths[local].Where(entry => entry.File.Available).Take(2).ToArray();
                            if (choices.Length == 1) match = choices[0].Song;
                            key = Library.Id(local.ToUpperInvariant());
                        }
                    }
                    catch (ArgumentException) { }
                }
                Add(match, new(name), key);
            }
        }
        if (tracks.Count == 0) throw new InvalidDataException();
        return new(WidgetPlayerTimeline.Label(Path.GetFileNameWithoutExtension(path), "Imported playlist"), tracks.ToArray());
    }

    // Single-line UTF-8 CSV, including escaped quotes and commas in a quoted field.
    internal static string[] Fields(string line)
    {
        var fields = new List<string>();
        var value = new StringBuilder();
        bool quoted = false, ended = false;
        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted && ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { ++i; value.Append(ch); }
            else if (quoted && ch == '"') { quoted = false; ended = true; }
            else if (!quoted && ch == ',')
            {
                if (fields.Count == 127) throw new InvalidDataException();
                fields.Add(value.ToString().Trim());
                value.Clear();
                ended = false;
            }
            else if (ended) throw new InvalidDataException();
            else if (ch == '"' && value.Length == 0) quoted = true;
            else if (ch == '"') throw new InvalidDataException();
            else value.Append(ch);
        }
        if (quoted) throw new InvalidDataException();
        fields.Add(value.ToString().Trim());
        return fields.ToArray();
    }
}
