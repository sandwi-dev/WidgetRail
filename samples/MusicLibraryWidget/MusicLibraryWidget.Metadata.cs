using WidgetRail.WidgetSdk;
using WidgetRail.Samples.Shared;
using WidgetRail.RemoteMediaTransport;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private readonly SavedArtwork artwork;
    private readonly Dictionary<string,string> releaseImages = new();
    private string? metadataReport;
    private static bool Embedded(Recording song) => song.Files.Any(f => f.Available && f.Cloud == null && f.Tags.HasArt);
    private static long NowSeconds => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private static string Edition(Recording song) => song.Tags.Album == "" || song.Link is { Manual:true }
        ? song.Id : song.Release + (song.Explicit is true ? ".explicit" : song.Explicit is false ? ".clean" : "");
    private bool AllowedImage(string key) => SavedArtwork.Valid(key) &&
        providers.Any(p => !p.Native && p.Enabled && key.AsSpan(0,32).Equals(p.Key, StringComparison.OrdinalIgnoreCase));

    private string? StoredCover(Recording song)
    {
        if (song.Details?.Image is { } own && AllowedImage(own) && artwork.Contains(own)) return own;
        return releaseImages.Count > 0 && releaseImages.TryGetValue(Edition(song), out var shared) &&
            AllowedImage(shared) && artwork.Contains(shared) ? shared : null;
    }

    // A missing cache file is not necessarily a new lookup. An earlier fill
    // may already have saved this edition and LRU may have evicted it.
    private bool ShouldFetchCover(Recording song, MetadataMode mode, string? stored)
    {
        if (mode == MetadataMode.Artwork) return true;
        if (stored != null) return false;
        if (artwork.HasBackfillRoom) return true;
        if (song.Details?.Image is { } own && AllowedImage(own)) return false;
        return !releaseImages.TryGetValue(Edition(song), out var shared) || !AllowedImage(shared);
    }

    private static HashSet<string> InstalledSources(MusicAddon[] sources) =>
        sources.Where(p => !p.Native).Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void RestoreMetadata(HashSet<string>? installed)
    {
        releaseImages.Clear();
        foreach (var song in library.Songs.Values)
        {
            if (song.Details is not { } details) continue;
            if (installed != null)
            {
                var own = Guid.TryParseExact(details.Provider, "N", out _) && !installed.Contains(details.Provider);
                var image = details.Image is { } id && !installed.Contains(id[..32]);
                var match = details.Match is { } link && !installed.Contains(link.Installation);
                if (own || image || match)
                {
                    details = details with
                    {
                        Image = image ? null : details.Image,
                        Provider = own ? "unknown" : details.Provider, RetryAt = 0, CoverRetryAt = 0,
                        Match = match ? null : details.Match
                    };
                    library.Songs[song.Id] = song with { Details = details };
                }
            }
            if (details.Image is { } key && AllowedImage(key))
            {
                // Track the edition even after eviction, but prefer any copy still on disk.
                if (artwork.Contains(key)) releaseImages[Edition(song)] = key;
                else releaseImages.TryAdd(Edition(song), key);
            }
        }
    }

    private IEnumerable<string> MetadataOrder(bool includeDisabled = false)
    {
        var items = providers.Where(p => (includeDisabled || p.Enabled) && p.Supports("search")).Select(p => p.Key).Append("musicbrainz").ToArray();
        return (library.Preferences.Priority ?? []).Intersect(items).Concat(items).Distinct();
    }

    private MusicAddon[] CoverProviders() => MetadataOrder().Where(library.Preferences.Enabled)
        .Select(k => providers.FirstOrDefault(p => p.Key == k)).OfType<MusicAddon>().ToArray();

    private void EnrichImported(IEnumerable<string> changed)
    {
        if (!library.Preferences.AfterImport || !writable) return;
        var ids = changed.Distinct().ToArray();
        if (ids.Length == 0) return;
        if (library.Job is { } current)
        {
            // A manual scope must not silently grow when a second list is imported.
            if (current.Mode == MetadataMode.Missing && !current.Paused)
                library.Job = current with { Songs = current.Songs.Concat(ids).Distinct().Take(Library.Capacity).ToArray() };
            else metadataReport = "Check newly imported songs with Fill missing details when this refresh finishes.";
            return;
        }
        BeginMetadata(MetadataMode.Missing,ids);
    }

    private void BeginMetadata(MetadataMode mode, IEnumerable<string> ids)
    {
        if (!initialized || !writable || library.Job != null) return;
        var ordered = ids.Distinct().Select(id => library.Songs.GetValueOrDefault(id)).OfType<Recording>()
            .Where(Visible).OrderBy(Edition).Select(s=>s.Id).ToArray();
        if (ordered.Length == 0) { metadataReport = "No songs to check."; return; }
        library.Job = new(mode, ordered);
        Save();
        RunMetadata();
    }

    private void PauseMetadata(bool cancel = false)
    {
        if (library.Job is not { } job) return;
        Operations.Cancel("enrich");
        library.Job = cancel ? null : job with { Paused = true };
        metadataReport = (cancel ? "Canceled · " : "Paused · ") + job.Report;
        Save();
    }

    private void RunMetadata()
    {
        if (library.Job == null || !writable) return;
        library.Job = library.Job with { Paused = false };
        Operations.Cancel("cover.lookup");
        coverDemand = metadataReport = null;
        var order = MetadataOrder().Where(library.Preferences.Enabled).ToArray();
        var services = CoverProviders().ToDictionary(p=>p.Key);
        var epoch = artwork.Generation;
        var newerThan = library.Job.Mode == MetadataMode.Missing ? 0 : Eclipse.ResponseVersion;
        Operations.RunLatest("enrich", async context =>
        {
            // Batch only the current edition. A large playlist must never retain all provider replies.
            var batch = new AlbumBatch(newerThan);
            var updateAt = Environment.TickCount64;
            var saveAt = updateAt;
            var token = context.CancellationToken;
            while (!token.IsCancellationRequested)
            {
                Recording? song;
                MetadataJob job;
                string? image;
                bool group, refill;
                using (EnterState())
                {
                    if (!context.IsCurrent || library.Job is not { Paused:false } active) return;
                    job = active;
                    song = library.Songs.GetValueOrDefault(job.Songs[job.Done]);
                    if (song != null && !Visible(song)) song = null;
                    image = song == null ? null : StoredCover(song);
                    refill = song != null && ShouldFetchCover(song, job.Mode, image);
                    group = song != null && job.Done + 1 < job.Songs.Length &&
                        library.Songs.TryGetValue(job.Songs[job.Done+1],out var next) && Edition(next) == Edition(song);
                }
                Outcome outcome = new(song);
                if (song != null)
                {
                    try { outcome = await EnrichAsync(song,job.Mode,image,refill,order,services,epoch,batch,group,token).ConfigureAwait(false); }
                    catch (Exception e) when (e is not OutOfMemoryException && !token.IsCancellationRequested)
                    { outcome = new(song, Failed:true); }
                }
                using (EnterState())
                {
                    if (!context.IsCurrent || library.Job is not { Paused:false } live || live.Done != job.Done) return;
                    bool valid = song != null && library.Songs.GetValueOrDefault(song.Id) == song && Visible(song);
                    bool updated = valid && outcome.Song != null && (song!.Tags != outcome.Song.Tags ||
                        outcome.Song.Details?.Image != song.Details?.Image || outcome.Song.Details?.Match != song.Details?.Match);
                    if (valid && outcome.Song is { } row)
                    {
                        library.Songs[row.Id] = row;
                        if (row.Details?.Image is { } art) releaseImages[Edition(row)] = art;
                    }
                    var progress = live with { Done = live.Done + 1,
                        Updated = live.Updated + (updated ? 1 : 0),
                        Waiting = live.Waiting + (valid && !updated && outcome.Waiting ? 1 : 0),
                        Failed = live.Failed + (!valid || !updated && outcome.Failed && !outcome.Waiting ? 1 : 0),
                        Review = live.Review + (valid && !updated && !outcome.Failed && !outcome.Waiting && outcome.Review ? 1 : 0) };
                    var complete = progress.Done == progress.Songs.Length;
                    library.Job = complete ? null : progress;
                    if (complete || Environment.TickCount64 >= saveAt)
                    {
                        saveAt = Environment.TickCount64 + 15000;
                        Save();
                    }
                    if (complete)
                    {
                        metadataReport = "Finished · " + progress.Report;
                        Refresh();
                        return;
                    }
                    if (settingsOpen && Environment.TickCount64 >= updateAt)
                    {
                        updateAt = Environment.TickCount64 + 500;
                        Invalidate();
                    }
                }
                if (job.Done % 64 == 0) await Task.Yield();
            }
        }, WidgetOperationLifetime.Widget);
    }

    private sealed record Outcome(Recording? Song, bool Failed = false, bool Review = false, bool Waiting = false);
    private sealed class AlbumBatch(long newerThan)
    {
        internal readonly long NewerThan = newerThan;
        internal string? Release;
        internal readonly Dictionary<string,AddonTrack[]> Tracks = [];
        // A failed cover is still a completed request for this edition. Keep the
        // old file and retry on the next explicit refresh, not on every track.
        internal readonly Dictionary<string,(string? Key,bool DisplayOnly)> Images = [];
        internal readonly Dictionary<string,long> Backoff = [];
    }
    private async Task<AddonTrack?> FindDetailsAsync(MusicAddon source, Recording song, AlbumBatch batch,
        bool grouped, CancellationToken token)
    {
        var tags = song.Tags;
        if (grouped && tags.Album != "" && source.Supports("catalog") && !batch.Tracks.ContainsKey(source.Key))
        {
            batch.Tracks[source.Key] = [];
            var artist = tags.AlbumArtist.Length == 0 ? tags.Artist : tags.AlbumArtist;
            var results = await Eclipse.BrowseAsync(source, artist + " " + tags.Album, token,batch.NewerThan).ConfigureAwait(false);
            var albums = results.Where(i => i.Kind == "album" && Library.AlbumName(i.Tags.Title) == Library.AlbumName(tags.Album) &&
                Library.Normal(i.Tags.Artist) == Library.Normal(artist)).Take(2).ToArray();
            if (albums is [var album])
            {
                AddonTrack[] rows;
                try { rows = await Eclipse.DetailsAsync(album,token,batch.NewerThan).ConfigureAwait(false); }
                catch (PublicMediaException e) when (e.Failure == PublicMediaFailure.LinkUnavailable)
                { rows = []; }
                batch.Tracks[source.Key] = rows.Select(r => r with { Artwork = r.Artwork ?? album.Artwork,
                    Tags = r.Tags.Album.Length == 0 ? r.Tags with { Album = album.Tags.Title } : r.Tags }).ToArray();
            }
        }
        if (batch.Tracks.TryGetValue(source.Key,out var tracks) &&
            RecordingConfidence.Best(song,tracks) is { } verified) return verified;
        var rowsForSong = await Eclipse.BrowseAsync(source,tags.Artist + " " + tags.Title, token,batch.NewerThan).ConfigureAwait(false);
        return RecordingConfidence.Best(song,rowsForSong);
    }

    private async Task<Outcome> EnrichAsync(Recording song, MetadataMode mode, string? image, bool refill, string[] order,
        Dictionary<string,MusicAddon> services, int epoch, AlbumBatch batch, bool group, CancellationToken token)
    {
        var version = RecordingDetails.Revision(song);
        var prior = song.Details;
        bool checkedBefore = prior?.Version == version && prior.Checked > 0;
        var tags = song.Tags;
        bool needMetadata = mode == MetadataMode.All || mode == MetadataMode.Missing &&
            (!checkedBefore || prior!.RetryAt > 0 && prior.RetryAt <= NowSeconds) &&
            (tags.Isrc == null || tags.Album.Length == 0 || tags.DurationMs == 0);
        bool needArt = library.Preferences.ArtworkMiB > 0 && services.Count > 0 &&
            !Embedded(song) && refill && !(mode == MetadataMode.Missing && prior?.NextCoverCheck() > NowSeconds);
        if ((!needArt && !needMetadata) || tags.Artist == "" || tags.Title == "") return new(song);
        var checkingMetadata = needMetadata;
        var checkingArt = needArt;
        var release = Edition(song);
        if (release != batch.Release)
        {
            batch.Release = release;
            batch.Tracks.Clear();
            batch.Images.Clear();
        }
        bool failed = false, matched = false, waiting = false;
        var provider = prior?.Provider ?? "unknown";
        var stable = prior?.Match;
        foreach (var key in order)
        {
            if (!needMetadata && !needArt) break;
            token.ThrowIfCancellationRequested();
            if (key == "musicbrainz" && !needMetadata) continue;
            if (batch.Backoff.GetValueOrDefault(key)>NowSeconds || key=="musicbrainz" && Eclipse.Cooldowns.Waiting("musicbrainz.org"))
            {
                waiting = true;
                continue;
            }
            try
            {
                if (key == "musicbrainz")
                {
                    var data = await RecordingMetadata.LookupAsync(tags,token,Eclipse.Cooldowns).ConfigureAwait(false);
                    if (data == null) continue;
                    tags = RecordingDetails.Fill(tags,data);
                    provider = key;
                    matched = true;
                    needMetadata = false;
                    continue;
                }
                if (!services.TryGetValue(key,out var service)) continue;
                if (await FindDetailsAsync(service,song,batch,group,token).ConfigureAwait(false) is not { } row) continue;
                matched = true;
                if (needMetadata)
                {
                    tags = RecordingDetails.Fill(tags,row.Tags);
                    provider = key;
                    var link = TrackLink.From(row,false);
                    if (link.Item != null && service.Plays && row.Direct == null) stable = link;
                    needMetadata = tags.Isrc == null || tags.DurationMs == 0 || tags.Album.Length == 0;
                }
                if (!needArt || row.Artwork == null) continue;
                var asset = Library.Id(service.Key,row.Artwork);
                if (!batch.Images.TryGetValue(asset,out var saved))
                {
                    var cover = await Eclipse.ReadCoverAsync(row.Artwork,token,batch.NewerThan,reportThrottle:true).ConfigureAwait(false);
                    var stored = cover is { MayStore:true }
                        ? await artwork.PutAsync(service.Key,cover.Image,epoch,token).ConfigureAwait(false) : null;
                    saved = (stored, cover is { MayStore:false });
                    batch.Images[asset] = saved;
                }
                if (saved.DisplayOnly) continue;
                if (saved.Key == null) { failed = true; continue; }
                image = saved.Key;
                needArt = false;
            }
            catch (Exception e) when (e is not OutOfMemoryException && !token.IsCancellationRequested)
            {
                // Stop a broken catalogue from turning a long album into thousands of retries.
                if (e is PublicMediaException { Failure:PublicMediaFailure.LinkUnavailable }) continue;
                if (EclipseMusic.IsThrottled(e) ||
                    key=="musicbrainz" && Eclipse.Cooldowns.Waiting("musicbrainz.org"))
                    waiting = true;
                else
                {
                    // A refused or malformed individual item is not an origin outage.
                    if (e is not InvalidDataException and not System.Text.Json.JsonException)
                        batch.Backoff[key] = NowSeconds + 60;
                    failed = true;
                }
            }
        }
        var result = song with { Tags = tags };
        bool error = failed && (needArt || needMetadata);
        waiting = waiting && !error && (needArt || needMetadata);
        long retryAt = error || waiting ? NowSeconds + 300 : NowSeconds + 86400;
        var metadataRetry = checkingMetadata ? (needMetadata ? retryAt : 0) : prior?.RetryAt ?? 0;
        var coverRetry = checkingArt ? (needArt ? retryAt : 0) : prior?.NextCoverCheck() ?? 0;
        var details = new RecordingDetails(provider, RecordingDetails.Revision(result),
            checkingMetadata ? NowSeconds : prior?.Checked ?? 0, image ?? prior?.Image, metadataRetry,stable)
        {
            CoverRetryAt = coverRetry == metadataRetry ? null : coverRetry
        };
        return new(result with { Details = details }, error, !matched || needArt || needMetadata, waiting);
    }
}
