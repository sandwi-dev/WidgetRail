using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.MusicLibrary;

internal sealed record LibraryData(int Version, Recording[] Songs, string[] Favorites, Playlist[] Playlists,
    string[] History, Occurrence[] Queue, string[] Order, string? CurrentId, long PositionMs, bool Shuffled, RepeatMode Repeat,
    Dictionary<string, long>? Positions = null, bool Streaming = false,
    LibraryPreferences? Preferences = null, MetadataJob? Job = null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Recording[]? QueueTracks { get; init; }

    internal static LibraryData Snapshot(Library library) => new(1, library.Saved.ToArray(),
        library.Favorites.ToArray(), library.Playlists.ToArray(), library.History.ToArray(),
        library.Queue.ToArray(), library.Order.ToArray(), library.CurrentId, library.PositionMs, library.Shuffled, library.Repeat,
        new(library.Positions), library.Streaming, library.Preferences, library.Job)
        { QueueTracks = library.QueueTracks };

    // The live library replaces nested records and their arrays on edit. Snapshot
    // copies the mutable top-level collections, so compare their values in order.
    // Record equality still covers scalar fields and any additions to the schema.
    internal bool SameContents(LibraryData saved)
    {
        if (this with
            {
                Songs = saved.Songs, QueueTracks = saved.QueueTracks, Playlists = saved.Playlists, Favorites = saved.Favorites,
                History = saved.History, Queue = saved.Queue, Order = saved.Order, Positions = saved.Positions
            } != saved || Songs.Length != saved.Songs.Length || Playlists.Length != saved.Playlists.Length ||
            !(QueueTracks ?? []).SequenceEqual(saved.QueueTracks ?? []) ||
            !Favorites.SequenceEqual(saved.Favorites) || !History.SequenceEqual(saved.History) ||
            !Queue.SequenceEqual(saved.Queue) || !Order.SequenceEqual(saved.Order) ||
            (Positions == null) != (saved.Positions == null) ||
            Positions != null && !Positions.SequenceEqual(saved.Positions!))
            return false;
        // Restore revalidates files and filters playlist references. Equal values
        // may therefore have different arrays even on the first save after opening.
        for (var i = 0; i < Songs.Length; i++)
        {
            var row = Songs[i];
            var prior = saved.Songs[i];
            if (row != prior && (row with { Files = prior.Files } != prior ||
                !row.Files.SequenceEqual(prior.Files))) return false;
        }
        for (var i = 0; i < Playlists.Length; i++)
        {
            var list = Playlists[i];
            var prior = saved.Playlists[i];
            if (list != prior && (list with { Entries = prior.Entries } != prior ||
                !list.Entries.SequenceEqual(prior.Entries))) return false;
        }
        return true;
    }

    internal Library Restore(string? account)
    {
        static bool Label(string? value) => value != null && value.Length <= 160 && !value.Any(char.IsControl);
        static bool Valid(Tags? tags) => tags is { Title.Length: > 0, DurationMs: >= 0 and <= 604800000 } &&
            Label(tags.Title) && Label(tags.Album) && Label(tags.Artist) && Label(tags.AlbumArtist) &&
            Label(tags.Year) && Label(tags.Format) && Library.Isrc(tags.Isrc) == tags.Isrc;
        if (Version != 1 || Songs.Length > Library.Capacity || Favorites.Length > Library.Capacity || Positions?.Count > Library.Capacity + Library.QueueLimit || QueueTracks?.Length>Queue.Length ||
            History.Length > 100 || Queue.Length > Library.QueueLimit || Order.Length > Library.QueueLimit ||
            Playlists.Length > 100 || Playlists.Any(list => list == null || !Label(list.Name) || list.Link is { Valid: false } ||
                list.PartialSource is { } source && (list.Link != null || !Guid.TryParseExact(source,"N",out _)) ||
                list.Name.Length == 0 || list.Entries.Length > Library.PlaylistLimit || list.Entries.Any(id => id == null)) ||
            Playlists.Sum(list => list.Entries.Length) > Library.MaxPlaylistPositions ||
            Favorites.Any(id => id == null) || History.Any(id => id == null) || Queue.Any(entry => entry == null))
            throw new InvalidDataException();
        var library = new Library { Account = account, Streaming = Streaming };
        int files = 0;
        int index=0;
        foreach (var song in Songs.Concat(QueueTracks ?? []))
        {
            if (song == null || !Guid.TryParseExact(song.Id, "N", out _) || !Valid(song.Tags) ||
                song.Link is { } link && (!Guid.TryParseExact(link.Installation,"N",out _) || !Guid.TryParseExact(link.Key,"N",out _) ||
                    link.Item is { } item && (item.Length is 0 or > 128 || link.Key != Library.Id(link.Installation,"track",item))) ||
                song.Files.Length > 16 || song.Files.Length == 0 && song.Tags.Tagged || (files += song.Files.Length) > Library.Capacity ||
                song.Files.Any(file => file == null || file.Id.Length != 32 || !file.Id.All(char.IsAsciiHexDigit) ||
                    !Valid(file.Tags) || !LocalMusic.Supported(file.Name) || file.Revision.Length is 0 or > 256 ||
                    file.Archive is { } archive && (!archive.Valid || archive.Identity != file.Id || archive.Revision != file.Revision ||
                        file.Path != null || file.Cloud != null || file.Folder != null || Path.GetFileName(archive.Path) != file.Name) ||
                    file.Cloud != null && (file.Path != null || file.Folder != null || file.Cloud.Revision != file.Revision ||
                        file.Cloud.Name != file.Name || file.Cloud.Size <= 0 || file.Cloud.Id.Length is 0 or > 256 ||
                        file.Cloud.AccountId.Length is 0 or > 256))) throw new InvalidDataException();
            var restored = song.Files.Select(file => file with
            {
                // A cached row can request a fresh link only for its original account. The provider
                // verifies file ID, revision and length again before handing playback to the host.
                Available = file.Cloud is { } cloud ? !file.Withdrawn && cloud.AccountId == account &&
                    file.Id == Library.Id("cloud", cloud.AccountId, cloud.Id, cloud.Revision) :
                    // An indexed path is a candidate, never an open-file grant. Do
                    // not stat every drive, directory and song on startup. Playback
                    // and artwork check the live path and revision on actual use.
                    file.Archive != null || !file.Withdrawn && file.Path != null && MediaPlayerSource.IsLocalPath(file.Path) &&
                        Path.IsPathFullyQualified(file.Path) && LocalMusic.Supported(file.Path)
            }).ToArray();
            var validated = song with { Files = restored, Details = song.Details is { Valid: true } ? song.Details : null };
            if (index++ < Songs.Length) library.Add(validated);
            else library.StageRecording(validated);
        }
        library.Favorites.UnionWith(Favorites.Where(library.SavedSong));
        if (Positions != null)
            foreach (var (id, position) in Positions)
                if (library.Songs.ContainsKey(id) && position is > 0 and <= 604800000)
                    library.Positions[id] = position;
        library.History.AddRange(History.Where(library.Songs.ContainsKey).Distinct().Take(100));
        library.Playlists.AddRange(Playlists.Where(list => Guid.TryParseExact(list.Id, "N", out _))
            .DistinctBy(list => list.Id).Select(list => list with { Entries = list.Entries.Where(library.SavedSong).ToArray() }));
        library.Queue.AddRange(Queue.Where(entry => library.Songs.ContainsKey(entry.RecordingId) &&
            Guid.TryParseExact(entry.Id, "N", out _)).DistinctBy(entry => entry.Id)
            .Select(entry => entry.PlaylistRow == null || Guid.TryParseExact(entry.PlaylistRow, "N", out _)
                ? entry : entry with { PlaylistRow = null }));
        library.PruneQueueTracks();
        var ids = library.Queue.Select(entry => entry.Id).ToHashSet();
        library.Order.AddRange(Order.Where(ids.Contains).Concat(library.Queue.Select(item => item.Id)).Distinct());
        library.Shuffled = Shuffled;
        library.Repeat = Enum.IsDefined(Repeat) ? Repeat : RepeatMode.Off;
        if (CurrentId != null && ids.Contains(CurrentId))
        {
            library.CurrentId = CurrentId;
            library.PositionMs = Math.Clamp(PositionMs, 0, 604800000);
        }
        if (Preferences is { Valid: true }) library.Preferences = Preferences;
        if (Job is { Valid: true }) library.Job = Job;
        return library;
    }
}

[JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(LibraryData))]
internal sealed partial class LibraryJson : JsonSerializerContext;

internal sealed class LibraryStore(string directory)
{
    private const int MaxBytes = 48 * 1024 * 1024;
    private readonly string path = Path.Combine(directory, "library.json");
    private readonly SemaphoreSlim writer = new(1, 1);
    private sealed record Baseline(LibraryData Data, long Length, DateTime LastWriteUtc);
    private Baseline? committed;

    internal async Task<Library> ReadAsync(string? account, CancellationToken token)
    {
        // File.Exists also returns false for access failures. Only a genuinely
        // absent file is a new library with a fresh storage policy.
        FileStream opened;
        try
        {
            opened = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new() { Account = account };
        }
        await using var input = opened;
        if (input.Length > MaxBytes) throw new InvalidDataException();
        var data = await JsonSerializer.DeserializeAsync(input, LibraryJson.Default.LibraryData, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var library = data?.Restore(account) ?? throw new InvalidDataException();
        // Reuse the live records instead of retaining a second deserialized
        // graph. Repairs made during restore must still reach the next save.
        var restored = LibraryData.Snapshot(library);
        if (restored.SameContents(data))
            Interlocked.CompareExchange(ref committed,
                new Baseline(restored, input.Length, File.GetLastWriteTimeUtc(input.SafeFileHandle)), null);
        return library;
    }

    internal async Task SaveAsync(LibraryData data, CancellationToken token)
    {
        await writer.WaitAsync(token).ConfigureAwait(false);
        string? temp = null;
        try
        {
            if (committed is { } saved && data.SameContents(saved.Data) &&
                new FileInfo(path) is { Exists: true } current && current.Length == saved.Length &&
                current.LastWriteTimeUtc == saved.LastWriteUtc)
                return;
            temp = Path.Combine(directory, $"library.{Guid.NewGuid():N}.tmp");
            Directory.CreateDirectory(directory);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await JsonSerializer.SerializeAsync(output, data, LibraryJson.Default.LibraryData, token).ConfigureAwait(false);
                if (output.Length > MaxBytes) throw new InvalidDataException();
            }
            token.ThrowIfCancellationRequested();
            var staged = new FileInfo(temp);
            var next = new Baseline(data, staged.Length, staged.LastWriteTimeUtc);
            File.Move(temp, path, overwrite: true);
            committed = next;
            temp = null;
        }
        finally
        {
            writer.Release();
            try { if (temp != null) File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
