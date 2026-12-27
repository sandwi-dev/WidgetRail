using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    // Short-lived lookup context. Durable records store artwork digests, never delivery URLs.
    private readonly Dictionary<string, (string RecordingId, AddonTrack Cover)> editions = [];
    private readonly Dictionary<string, long> missingCovers = [];
    private string? coverDemand;
    // The visible player and its one prepared successor can each carry one
    // verified cover (or miss). Promoting a pending song transfers this same
    // object, even if the catalogue response has not arrived yet.
    private sealed class CoverHandoff(int generation)
    {
        internal readonly int Generation = generation;
        internal (string Provider, string Recording, AddonTrack? Cover, long Until)? Result;
    }
    private CoverHandoff? playbackCover;

    private void RememberCover(CoverHandoff handoff, Recording song, MusicAddon provider, AddonTrack[] results)
    {
        using (EnterState())
        {
            if (handoff != playbackCover && handoff != upcoming?.Artwork ||
                handoff.Generation != artwork.Generation || song.Tags.Artist == "" || song.Tags.Album == "" ||
                CoverProviders().FirstOrDefault()?.Key != provider.Key || StoredCover(song) != null || Embedded(song)) return;
            var best = RecordingConfidence.Best(song,results);
            handoff.Result = (provider.Key, RecordingDetails.Revision(song),
                best?.Artwork == null ? null : best with { Direct = null }, Environment.TickCount64 + PreparedLifetimeMs);
        }
    }

    private void RefreshCovers(Page page)
    {
        // Passive covers consult one source. A missing album must not fan out across every installation.
        if (!IsActive || settingsOpen || !initialized || library.Job is { Paused:false } ||
            IndexOnlySearch) return;
        if (CoverProviders().FirstOrDefault() is not { } service) return;
        int epoch = artwork.Generation;
        IEnumerable<Recording> demand = library.Current is { } current && Visible(current) ? [current] : [];
        if (page == Page.Home)
        {
            demand = demand.Concat(lists[Page.Home].Items.Take(4).Select(r => library.Songs[r.Representative!]));
            if (FeaturedList() is { } list)
                demand = demand.Concat(list.Entries.Take(3).Select(id => library.Songs[id]).Where(Visible));
        }
        var wanted = demand.Where(s => s.Tags.Album.Length > 0 && s.Tags.Artist.Length > 0 &&
            (s.Tags.DurationMs > 0 || s.Tags.Isrc != null || s.Link != null))
            .DistinctBy(Edition).ToArray();
        var signature = string.Join(".", wanted.Select(RecordingDetails.Revision));
        if (signature == coverDemand) return;
        coverDemand = signature;
        Operations.Cancel("cover.lookup");
        var pending = wanted.Where(s => StoredCover(s) == null && !SavedLocally(s) && !(s.Details?.NextCoverCheck() > NowSeconds) &&
            !Embedded(s) &&
            (Art(s)==null || library.Preferences.ArtworkMiB > 0) && (!missingCovers.TryGetValue(Edition(s), out long retryAt) ||
            Environment.TickCount64 >= retryAt)).ToArray();
        if (pending.Length == 0) return;
        Operations.RunLatest("cover.lookup", async context =>
        {
            await Task.Delay(250, context.CancellationToken).ConfigureAwait(false);
            await Parallel.ForEachAsync(pending, new ParallelOptions
            {
                MaxDegreeOfParallelism = 2,
                CancellationToken = context.CancellationToken
            }, async (song, token) =>
            {
                AddonTrack? result;
                TrackLink? verified = null;
                bool searched = false;
                // A download can finish during the debounce, while waiting for
                // another lookup, or between search and the image request.
                bool NeedsNetwork() => context.IsCurrent && IsActive && signature == coverDemand &&
                    epoch == artwork.Generation && library.Songs.TryGetValue(song.Id, out var live) &&
                    !SavedLocally(live) && StoredCover(live) == null;
                using (EnterState())
                {
                    if (!NeedsNetwork()) return;
                    if (playbackCover is { Result: { } lookup } handoff && handoff.Generation == epoch &&
                        lookup.Until > Environment.TickCount64 && lookup.Provider == service.Key &&
                        lookup.Recording == RecordingDetails.Revision(song))
                    {
                        result = lookup.Cover;
                        playbackCover = null;
                        searched = true;
                    }
                    else result = library.Current?.Id == song.Id ? loaded?.File.Stream : null;
                    if (result?.Artwork == null) result = LinkedCover(song);
                    if (result?.Artwork == null || result.Provider.Key != service.Key) result = null;
                    // The current stream may intentionally use a different edition.
                    // Its artwork can still be displayed for that playback session.
                    if (result != null && RecordingConfidence.Score(song,result) < RecordingConfidence.Threshold)
                    {
                        if (song.Link is { Manual:true }) return;
                        result = null;
                    }
                }
                if (result == null && !searched)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var rows = await Eclipse.BrowseAsync(service, song.Tags.Artist + " " + song.Tags.Title, token).ConfigureAwait(false);
                        if (RecordingConfidence.Best(song,rows) is { } match)
                        {
                            // The recording can be verified even when it has no cover.
                            // Reuse only the existing non-secret, per-song identity.
                            // A release sibling cannot vouch for another track.
                            if (song.Link == null && song.Preferred == null && match.Provider.Plays && match.Direct == null &&
                                (song.Tags.Isrc == null || song.Tags.Isrc == match.Tags.Isrc) &&
                                TrackLink.From(match,false) is { Item:not null } link)
                                verified = link;
                            if (match.Artwork != null) result = match with { Direct = null };
                        }
                    }
                    catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { }
                }
                string? persisted = null;
                if (result?.Artwork is { } url && library.Preferences.ArtworkMiB > 0)
                {
                    // A catalogue hit is not proof that the cover is available.
                    // Use the same bounded retry as a failed lookup. Publishing a
                    // broken handle would make the presenter request it again.
                    using (EnterState())
                    {
                        if (!NeedsNetwork()) return;
                    }
                    var encoded = await Eclipse.ReadCoverAsync(url,token).ConfigureAwait(false);
                    if (encoded == null) result = null;
                    else if (encoded.MayStore) persisted = await artwork.PutAsync(result.Provider.Key,encoded.Image,epoch,token).ConfigureAwait(false);
                }
                using (EnterState())
                {
                    if (!context.IsCurrent || signature != coverDemand || !IsActive || epoch != artwork.Generation ||
                        !library.Songs.TryGetValue(song.Id, out var current)) return;
                    // Playback can publish its automatically selected delivery ID
                    // before the cover arrives. Keep that ID. A user correction
                    // or any other change still invalidates this lookup.
                    if (current != song)
                    {
                        if (current.Link is { Manual:true } || song.Link is { Manual:true } ||
                            current with { Link = song.Link } != song) return;
                        song = current;
                    }
                    if (result == null)
                    {
                        if (missingCovers.Count >= 64) missingCovers.Remove(missingCovers.Keys.First());
                        missingCovers[Edition(song)] = Environment.TickCount64 + 60000;
                        var details = song.Details ?? new("unknown",RecordingDetails.Revision(song),0);
                        library.Songs[song.Id] = song with { Details = details with
                        {
                            CoverRetryAt = NowSeconds + 300,
                            Match = details.Match ?? (song.Link == null ? verified : null)
                        } };
                        Save();
                        return;
                    }
                    if (persisted != null)
                    {
                        releaseImages[Edition(song)] = persisted;
                        var details = song.Details ?? new(result.Provider.Key,RecordingDetails.Revision(song),0);
                        var link = TrackLink.From(result,false);
                        library.Songs[song.Id] = song with { Details = details with { Image = persisted, CoverRetryAt = 0,
                            Match = result.Provider.Plays && link.Item != null && result.Direct == null ? link : details.Match } };
                        Save();
                    }
                    if (editions.Count >= 64) editions.Remove(editions.Keys.First());
                    editions[Edition(song)] = (song.Id, result);
                    if (direct.Count >= 128) direct.Remove(direct.Keys.First());
                    direct[result.Key] = result;
                }
            }).ConfigureAwait(false);
            using (EnterState()) if (context.IsCurrent && signature == coverDemand) Refresh();
        }, WidgetOperationLifetime.Active);
    }

    protected override ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        using (EnterState())
        {
            notice.Clear();
            settingsNotice.Clear();
            coverDemand = null;
            foreach (var page in pages.Values)
            {
                page.Revisit = true;
                if (page.Offset == 0) page.Requested = false;
            }
        }
        return ValueTask.CompletedTask;
    }
}
