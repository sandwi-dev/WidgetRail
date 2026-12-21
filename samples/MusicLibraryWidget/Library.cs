global using WidgetRail.Samples.Shared;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed record MusicFile(string Id, string Revision, string Name, Tags Tags, string? Path = null,
    string? Folder = null, TorBoxFile? Cloud = null)
{
    [JsonIgnore] internal WidgetFileReference? Picked { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ArchiveFile? Archive { get; init; }
    [JsonIgnore] internal bool Available { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Withdrawn { get; init; }
    [JsonIgnore] internal AddonTrack? Stream { get; init; }
    [JsonIgnore] internal MusicAddon? OfflineProvider { get; init; }
    internal MusicAddon? Addon => Stream?.Provider ?? OfflineProvider;
    internal string SourceKey => Addon?.Key ?? (Archive != null ? "archive" : Cloud != null ? "torbox" : "local");
    internal string Origin => Addon?.Name ?? (Archive != null ? "Internet Archive" : Cloud != null ? "TorBox" : "Local");
    internal bool Eligible(string? account) => Available &&
        (Cloud != null ? Cloud.AccountId == account : Path != null || Picked != null || Archive != null);

    internal static MusicFile Remote(TorBoxFile item)
    {
        var tags = new Tags(WidgetPlayerTimeline.Label(item.Title,
            WidgetPlayerTimeline.Label(System.IO.Path.GetFileNameWithoutExtension(item.Name), "Untitled")),
            WidgetPlayerTimeline.Label(item.Artist), WidgetPlayerTimeline.Label(item.Album),
            Isrc: Library.Isrc(item.Isrc), DurationMs: Math.Clamp(item.DurationMs ?? 0, 0, 604800000),
            Tagged: !string.IsNullOrWhiteSpace(item.Title));
        return new(Library.Id("cloud", item.AccountId, item.Id, item.Revision), item.Revision, item.Name, tags, Cloud: item);
    }
}

internal sealed record Recording(string Id, Tags Tags, MusicFile[] Files, string? Preferred = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrackLink? Link { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Explicit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingDetails? Details { get; init; }
    internal string Release => Library.Id(Tags.Album, Tags.AlbumArtist.Length == 0 ? Tags.Artist : Tags.AlbumArtist, Tags.Year);
    internal MusicFile? Select(string? account)
    {
        if (Preferred != null) return Files.FirstOrDefault(file => file.Id == Preferred && file.Eligible(account));
        MusicFile? cloud = null, archive = null;
        foreach(var file in Files)
        {
            if (!file.Eligible(account)) continue;
            if (file.Cloud!=null) cloud ??= file;
            else if (file.Archive!=null) archive ??= file;
            else return file;
        }
        return cloud ?? archive;
    }
}

internal sealed record Occurrence(string Id, string RecordingId)
{
    // A queue edit can move a playing entry independently of its source list.
    // Older queues and playback outside a playlist have no originating row.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlaylistRow { get; init; }

    internal static Occurrence Create(string song) => new(Guid.NewGuid().ToString("N"), song);
}

internal sealed record Playlist(string Id, string Name, string[] Entries, PlaylistLink? Link = null)
{
    // An incomplete response is a detached snapshot. This opaque key permits
    // comparison with a retry, never a refresh or access to the service.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartialSource { get; init; }
}
// The account label is a display-only fingerprint. Import never grants lasting
// access. Refresh always asks the signed-in widget for a new foreground choice.
internal sealed record PlaylistLink(string Service, string AccountLabel, long Updated)
{
    internal bool Valid => (Service is "Spotify" or "YouTube Music") &&
        AccountLabel is { Length: 8 } && AccountLabel.All(char.IsAsciiHexDigit) &&
        Updated is > 0 and <= 253402300799;
}
internal enum RepeatMode { Off, All, One }

internal sealed class Library
{
    internal const int Capacity = 20000;
    internal const int QueueLimit = Capacity;
    internal const int PlaylistLimit = Capacity;
    internal const int MaxPlaylistPositions = 100000;
    internal Dictionary<string, Recording> Songs { get; } = new(StringComparer.Ordinal);
    // Remote queue rows have playable recording identities, but only an
    // explicit Save, favorite, import or playlist edit adds them to Library.
    private readonly HashSet<string> queueOnly = new(StringComparer.Ordinal);
    internal int SavedCount => Songs.Count - queueOnly.Count;
    internal IEnumerable<Recording> Saved => queueOnly.Count == 0 ? Songs.Values :
        Songs.Values.Where(s=>!queueOnly.Contains(s.Id));
    internal Recording[]? QueueTracks => queueOnly.Count==0 ? null : queueOnly.Select(id=>Songs[id]).ToArray();
    internal bool SavedSong(string id) => Songs.ContainsKey(id) && !queueOnly.Contains(id);

    internal void StageRecording(Recording song)
    {
        if (song.Files.Length!=0 || song.Tags.Tagged) throw new InvalidDataException();
        Add(song);
        queueOnly.Add(song.Id);
    }

    internal bool Keep(IEnumerable<string> ids)
    {
        if (queueOnly.Count==0) return true;
        var promote=ids.Where(queueOnly.Contains).Distinct().ToArray();
        if (SavedCount+promote.Length>Capacity) return false;
        queueOnly.ExceptWith(promote);
        return true;
    }

    internal void PruneQueueTracks()
    {
        if (queueOnly.Count==0) return;
        var retained=Queue.Select(q=>q.RecordingId).ToHashSet();
        foreach (var id in queueOnly.Where(id=>!retained.Contains(id)).ToArray())
        {
            queueOnly.Remove(id);
            Songs.Remove(id);
            Positions.Remove(id);
            History.Remove(id);
        }
    }
    private readonly Dictionary<string, string> owners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> matches = new(StringComparer.Ordinal);
    internal HashSet<string> Favorites { get; } = new(StringComparer.Ordinal);
    internal List<Playlist> Playlists { get; } = [];
    internal List<string> History { get; } = [];
    internal Dictionary<string, long> Positions { get; } = new(StringComparer.Ordinal);
    internal List<Occurrence> Queue { get; } = [];
    internal List<string> Order { get; } = [];
    internal string? CurrentId { get; set; }
    internal long PositionMs { get; set; }
    internal RepeatMode Repeat { get; set; }
    internal bool Shuffled { get; set; }
    internal string? Account { get; set; }
    internal bool Streaming { get; set; }
    internal LibraryPreferences Preferences { get; set; } = new();
    internal MetadataJob? Job { get; set; }
    internal bool CanPlay(MusicFile file) => file.Eligible(Account) && (Streaming || file.Archive == null);
    internal string? Owner(string fileId) => owners.GetValueOrDefault(fileId);
    internal MusicFile? File(string id) => owners.TryGetValue(id, out var owner) ?
        Songs[owner].Files.FirstOrDefault(file => file.Id == id) : null;
    internal MusicFile? Selected(Recording? song) => song?.Preferred is { } id ?
        File(id) is { } selected && CanPlay(selected) ? selected : null :
        song?.Select(Account) is { } automatic && CanPlay(automatic) ? automatic : null;
    // Rendering each song can ask for the current cover. Validate the cached
    // position against occurrence identity even after a reorder or replacement.
    private int currentIndex = -1;
    internal int Index
    {
        get
        {
            if (CurrentId == null) return -1;
            if ((uint)currentIndex >= Queue.Count || Queue[currentIndex].Id != CurrentId)
                currentIndex = Queue.FindIndex(entry => entry.Id == CurrentId);
            return currentIndex;
        }
    }
    internal Recording? Current => Index is >= 0 and var index ? Songs.GetValueOrDefault(Queue[index].RecordingId) : null;

    internal static string Id(params string[] values) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', values))).AsSpan(0, 16));
    internal static string Normal(string text)
    {
        var value = string.Join(' ', text.Normalize().ToUpperInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        // Some exports substitute a prime for an apostrophe in contractions.
        // Preserve literal measurements, quotes, display text and provider IDs.
        char[]? corrected = null;
        for (int i = 1; i + 1 < value.Length; ++i)
            if (value[i] is '′' or '’' or '‘' or 'ʼ' or '＇' && char.IsLetter(value[i-1]) && char.IsLetter(value[i+1]))
                (corrected ??= value.ToCharArray())[i] = '\'';
        return corrected == null ? value : new string(corrected);
    }
    // Some catalogues print a standalone degree sign (or its ordinal
    // lookalike) where another spells out "degree". Preserve all qualifiers,
    // numeric ordinals, title/artist identity and the stored release key.
    internal static string AlbumName(string value)
    {
        var name = Normal(value);
        return name.EndsWith(" °", StringComparison.Ordinal) || name.EndsWith(" º", StringComparison.Ordinal)
            ? name[..^1] + "DEGREE" : name;
    }
    internal static string? Isrc(string? code) => AudioTags.Isrc(code);

    // Filename-only metadata is never sufficient. Keep version qualifiers and edition conflicts.
    internal static bool SameRecording(Tags a, Tags b)
        => a.Tagged && CompareRecording(a, b) is RecordingMatch.Identifier or RecordingMatch.Metadata;

    internal enum RecordingMatch { Sparse, Artist, Title, Album, Year, Duration, ConflictingId, Identifier, Metadata }

    // The wanted recording can be an unresolved playlist entry. Its supplied
    // metadata is useful for review, but it cannot auto-link a later rescan.
    internal static RecordingMatch CompareRecording(Tags a, Tags b)
    {
        if (a.Isrc != null && b.Isrc != null && a.Isrc != b.Isrc) return RecordingMatch.ConflictingId;
        if (a.DurationMs > 0 && b.DurationMs > 0 && Math.Abs(a.DurationMs - b.DurationMs) > 1500) return RecordingMatch.Duration;
        if (!b.Tagged || a.Artist.Length == 0 || b.Artist.Length == 0) return RecordingMatch.Sparse;
        if (Normal(a.Artist) != Normal(b.Artist)) return RecordingMatch.Artist;
        if (Normal(a.Title) != Normal(b.Title)) return RecordingMatch.Title;
        if (a.Album.Length > 0 && b.Album.Length > 0 && AlbumName(a.Album) != AlbumName(b.Album)) return RecordingMatch.Album;
        if (a.Year.Length > 0 && b.Year.Length > 0 && a.Year != b.Year) return RecordingMatch.Year;
        if (a.Isrc != null && b.Isrc != null) return RecordingMatch.Identifier;
        return a.DurationMs > 0 && b.DurationMs > 0 && a.Album.Length > 0 && b.Album.Length > 0
            ? RecordingMatch.Metadata : RecordingMatch.Sparse;
    }

    internal void Add(Recording recording)
    {
        Songs.Add(recording.Id, recording);
        foreach (var file in recording.Files) owners.Add(file.Id, recording.Id);
        if (recording.Tags.Tagged)
        {
            string title = Normal(recording.Tags.Title);
            if (!matches.TryGetValue(title, out var entries)) matches[title] = entries = [];
            entries.Add(recording.Id);
        }
    }

    internal int Import(IEnumerable<MusicFile> files, Func<MusicFile, bool>? rescanned = null)
    {
        int count = 0;
        if (rescanned != null)
            foreach (var song in Songs.Values.ToArray())
                if (song.Files.Any(rescanned))
                    Songs[song.Id] = song with
                    {
                        Files = song.Files.Select(f => rescanned(f) ?
                            f with { Available = false, Withdrawn = true } : f).ToArray()
                    };

        foreach (var file in files)
        {
            if (owners.TryGetValue(file.Id, out var id))
            {
                var existing = Songs[id];
                Songs[id] = existing with
                {
                    Files = existing.Files.Select(f => f.Id == file.Id ? file : f).ToArray()
                };
                continue;
            }
            if (owners.Count >= Capacity || SavedCount >= Capacity) continue;
            // Keep the scan linear for a directory containing many unrelated files with one label.
            var title = Normal(file.Tags.Title);
            var options = file.Tags.Tagged && matches.TryGetValue(title, out var ids) && ids.Count <= 128
                ? ids.Select(key => Songs[key]).Where(song => song.Files.Length < 16 &&
                    song.Files.All(other => SameRecording(other.Tags, file.Tags)) &&
                    song.Files.All(other => other.Cloud == null || file.Cloud == null ||
                        other.Cloud.AccountId == file.Cloud.AccountId)).Take(2).ToArray() : [];
            if (options is [var match])
            {
                Songs[match.Id] = match with { Files = [.. match.Files, file] };
                owners.Add(file.Id, match.Id);
            }
            else Add(new(Guid.NewGuid().ToString("N"), file.Tags, [file]));
            count++;
        }
        return count;
    }

    internal void SelectSource(string songId, string? fileId)
    {
        var song = Songs[songId];
        if (fileId == null || File(fileId)?.Eligible(Account) == true)
            Songs[songId] = song with { Preferred = fileId, Link = null };
    }

    internal void Split(string songId, string fileId)
    {
        var song = Songs[songId];
        if (SavedCount >= Capacity || song.Files.Length < 2 || song.Files.FirstOrDefault(file => file.Id == fileId) is not { } file) return;
        Songs[songId] = song with
        {
            Files = song.Files.Where(f => f != file).ToArray(),
            Preferred = song.Preferred == fileId ? null : song.Preferred
        };
        owners.Remove(file.Id);
        Add(new(Guid.NewGuid().ToString("N"), file.Tags, [file]));
    }

    internal void ReplaceQueue(IEnumerable<Occurrence> songs, int start)
    {
        var next = songs.Where(entry => Songs.ContainsKey(entry.RecordingId)).Take(QueueLimit).ToArray();
        if ((uint)start >= next.Length) return;
        Queue.Clear();
        Queue.AddRange(next);
        Order.Clear();
        Order.AddRange(next.Select(entry => entry.Id));
        Shuffled = false;
        CurrentId = next[start].Id;
        PruneQueueTracks();
        PositionMs = 0;
    }

    internal void Shuffle()
    {
        if (!Shuffled)
        {
            var next = Queue.ToArray();
            var start = Index + 1;
            Random.Shared.Shuffle(next.AsSpan(start));
            Queue.Clear();
            Queue.AddRange(next);
        }
        else
        {
            var positions = Order.Select((id, index) => (id, index)).ToDictionary(e => e.id, e => e.index);
            Queue.Sort((a, b) => positions[a.Id].CompareTo(positions[b.Id]));
        }
        Shuffled = !Shuffled;
    }

    // From Now playing, move exactly the chosen occurrence. A library row
    // creates a new occurrence, so deliberately repeated songs stay distinct.
    internal Occurrence? QueueSong(string recordingId, bool next, string? occurrenceId = null)
    {
        if (!Songs.ContainsKey(recordingId)) return null;
        Occurrence entry;
        if (occurrenceId != null)
        {
            if (!next || CurrentId == occurrenceId) return null;
            int from = Queue.FindIndex(q => q.Id == occurrenceId && q.RecordingId == recordingId);
            if (from < 0) return null;
            entry = Queue[from];
            Queue.RemoveAt(from);
            Order.Remove(entry.Id);
        }
        else
        {
            if (Queue.Count >= QueueLimit) return null;
            entry = Occurrence.Create(recordingId);
        }

        // Recompute after removal since a previous song can precede the cursor.
        int index = Index;
        Queue.Insert(next ? index + 1 : Queue.Count, entry);
        Order.Insert(next ? index < 0 ? 0 : Order.IndexOf(CurrentId!) + 1 : Order.Count, entry.Id);
        if (next && index < 0)
        {
            CurrentId = entry.Id;
            PositionMs = 0;
        }
        return entry;
    }

    internal bool EditQueue(string id, int? offset)
    {
        int from = Queue.FindIndex(e => e.Id == id);
        if (from < 0) return false;
        if (offset == null)
        {
            if (CurrentId == id) return false;
            Order.Remove(id);
            Queue.RemoveAt(from);
            PruneQueueTracks();
        }
        else
        {
            int to = from + offset.Value;
            if ((uint)to >= Queue.Count) return false;
            (Queue[to], Queue[from]) = (Queue[from], Queue[to]);
            if (!Shuffled)
            {
                Order.Clear();
                Order.AddRange(Queue.Select(e => e.Id));
            }
        }
        return true;
    }

    internal Occurrence? Adjacent(int direction, bool completed = false)
    {
        int index = Index;
        if (index < 0) return null;
        if (completed && Repeat == RepeatMode.One) return Queue[index];
        return Neighbor(index,direction);
    }

    internal Occurrence? Neighbor(int index, int direction)
    {
        if (index < 0 || index >= Queue.Count) return null;
        index += direction;
        if (Repeat == RepeatMode.All) index = (index + Queue.Count) % Queue.Count;
        return (uint)index < Queue.Count ? Queue[index] : null;
    }

    internal void Remember(string song)
    {
        History.Remove(song);
        History.Insert(0, song);
        if (History.Count > 100) History.RemoveAt(History.Count - 1);
    }

    internal void RememberPosition(long value)
    {
        PositionMs = Math.Clamp(value, 0, 604800000);
        if (Current is not { } song) return;
        if (PositionMs > 0) Positions[song.Id] = PositionMs;
        else Positions.Remove(song.Id);
    }
}
