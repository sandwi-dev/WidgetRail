using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private const long LeadMs = 90_000;
    private const long PreparedLifetimeMs = 120_000;
    private sealed class Upcoming(Occurrence next, Recording song, int epoch, CoverHandoff artworkLookup)
    {
        internal readonly Occurrence Next = next;
        internal Recording Song = song;
        internal readonly int Epoch = epoch;
        internal readonly CoverHandoff Artwork = artworkLookup;
        internal Task Work = Task.CompletedTask;
        internal (MusicAddon Provider, MusicFile? File)[]? StartedWith;
        internal Candidate? Ready;
        internal long ReadyAt;
        internal string? SavingKey;
    }

    private Upcoming? upcoming;
    private long durationMs;
    private long suppressAheadRevision = -1;
    private sealed record CopyRequest(string Key, Uri Url, int Epoch);
    private CopyRequest? saveWhenPlaying;
    private string playbackLane = "audio.a";
    private string FutureLane => playbackLane == "audio.a" ? "audio.b" : "audio.a";

    private void CancelUpcoming()
    {
        if (upcoming == null) return;
        upcoming = null;
        Operations.Cancel("upcoming");
        Operations.Cancel(FutureLane);
    }

    private void CancelOfflineCopies()
    {
        saveWhenPlaying = null;
        Operations.Cancel("audio.a");
        Operations.Cancel("audio.b");
    }

    // Only one storage job for the current song and one for the upcoming
    // occurrence. A manual skip promotes the whole lane, including a partial
    // write. No decoder, broker grant or player state is created in advance.
    private void SaveInBackground(string lane, CopyRequest copy, Upcoming? plan = null)
    {
        if (!writable || library.Preferences.OfflineMiB == 0 || copy.Epoch != Audio.Generation ||
            Audio.Contains(copy.Key)) return;
        Operations.RunLatest(lane, async context =>
        {
            try
            {
                if (await Audio.StoreAsync(copy.Key,copy.Url,copy.Epoch,(_,_)=>{},context.CancellationToken)
                        .ConfigureAwait(false) == null) return;
                // Lookahead may finish before the first play or even a restart.
                // Save the same scoped match as normal playback, never the URL.
                using (EnterState())
                {
                    if (!context.IsCurrent || copy.Epoch != Audio.Generation) return;
                    if (plan != null && upcoming == plan && plan.Ready?.Track is { } match &&
                        library.Songs.GetValueOrDefault(plan.Next.RecordingId) is { } current &&
                        SameTarget(plan,plan.Next,current) && current.Preferred == null &&
                        current.Link is not {Manual:true} && current.Link?.Key != match.Key)
                    {
                        plan.Song = current with { Link=TrackLink.From(match,false) };
                        library.Songs[current.Id] = plan.Song;
                        Save();
                    }
                }
                // Prime the verified read handle outside the playback path.
                await Audio.ReadAsync(copy.Key,context.CancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A failed optional cache write must not fail a working stream.
                // StoreAsync removes its temporary file even on cancellation.
            }
        }, WidgetOperationLifetime.Widget, invalidateOnBusy: false);
    }

    private static bool SameTarget(Upcoming pending, Occurrence next, Recording song) =>
        pending.Next.Id == next.Id && pending.Next.RecordingId == next.RecordingId &&
        pending.Song.Link == song.Link && pending.Song.Preferred == song.Preferred &&
        pending.Song.Explicit == song.Explicit && pending.Song.Tags == song.Tags &&
        pending.Song.Files == song.Files;

    private Upcoming? TakeUpcoming(Occurrence next, Recording song, (MusicAddon Provider, MusicFile? File)[] choices)
    {
        if (upcoming is not { StartedWith: { } prepared } pending || !SameTarget(pending,next,song) ||
            pending.Epoch != Audio.Generation || prepared.Length != choices.Length) return null;
        for (int i = 0; i < choices.Length; i++)
            if (prepared[i].Provider.Key != choices[i].Provider.Key ||
                !prepared[i].Provider.Options.SequenceEqual(choices[i].Provider.Options)) return null;
        upcoming = null;
        return pending;
    }

    // The host reports play, pause, seek and terminal edges. Arm one timer
    // from its position rather than polling the player or republishing frames.
    private void ScheduleNext(bool positionChanged = false)
    {
        if (!library.Preferences.PrepareNext || !playing || !confirmed || loaded == null ||
            suppressAheadRevision == revision || durationMs <= 0 ||
            library.Adjacent(1,completed:true) is not { } next || next.Id == library.CurrentId ||
            !library.Songs.TryGetValue(next.RecordingId,out var song))
        {
            CancelUpcoming();
            return;
        }
        var elapsed = Math.Max(0, Environment.TickCount64 - observedAt);
        var delay = Math.Max(0,durationMs-library.PositionMs-elapsed-LeadMs);
        // An adjacent copy of the playing recording can use the current save.
        if (next.RecordingId == library.Current?.Id && library.Preferences.OfflineMiB > 0)
        {
            CancelUpcoming();
            return;
        }
        if (upcoming is { } prior && SameTarget(prior,next,song) && prior.Epoch == Audio.Generation &&
            (!positionChanged || prior.StartedWith != null && delay == 0)) return;
        CancelUpcoming();
        var choices = Choices(song).ToArray();
        if (choices.Length == 0 || choices[0].File?.SourceKey == "local") return;
        var cached = KnownTrack(song,false);
        var keep = writable && library.Preferences.OfflineMiB > 0;
        var plan = upcoming = new(next,song,Audio.Generation,new(artwork.Generation));
        var local = keep && SavedCandidates(choices,song,cached).Any();
        var lane = FutureLane;
        plan.Work = Operations.RunLatest("upcoming", async context =>
        {
            var token = context.CancellationToken;
            // Avoid a new provider query for each rapid skip through short songs.
            if (!local) await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(delay,300)),token).ConfigureAwait(false);
            using (EnterState())
            {
                if (!context.IsCurrent || upcoming != plan || plan.Epoch != Audio.Generation) return;
                // Resolve the network when the timer actually fires. The listener
                // may have switched connections since starting this song.
                if (!local) choices = Choices(song).ToArray();
                plan.StartedWith = choices;
            }
            try
            {
                // Validate a saved file early. Do not start a network lookup
                // early if it disappeared or was corrupt.
                if (local)
                {
                    foreach (var candidate in SavedCandidates(choices,song,cached))
                    {
                        var stored = await Audio.ReadAsync(AudioKey(candidate),token).ConfigureAwait(false);
                        if (stored == null) continue;
                        plan.Ready = candidate with { Saved=stored };
                        return;
                    }
                    return;
                }
                // This is background work with a 90-second head start. The
                // interactive limit still bounds how long a skip can wait.
                await foreach (var item in ReadySources(choices,song,cached,keep,90,_=>{},plan.Artwork,token).ConfigureAwait(false))
                {
                    if (item.File == null) continue;
                    var ready = await LocateAsync(item,keep,false,token).ConfigureAwait(false);
                    using (EnterState())
                    {
                        if (!context.IsCurrent || plan.Epoch != Audio.Generation) return;
                        plan.Ready = ready;
                        plan.ReadyAt = Environment.TickCount64;
                        if (upcoming == plan && ready.Copy is { } copy)
                        {
                            plan.SavingKey = copy.Key;
                            SaveInBackground(lane,copy,plan);
                        }
                    }
                    return;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // No speculative failure should replace the current song's
                // status. An explicit play can recheck a failed source.
            }
        },WidgetOperationLifetime.Widget, invalidateOnBusy: false).Completion;
    }

    private AddonTrack? KnownTrack(Recording track, bool renew)
    {
        // The picture is shared across an edition. Its playback ID belongs
        // only to the recording that was actually looked up.
        var cached = track.Link != null ? direct.GetValueOrDefault(track.Link.Key) :
            editions.TryGetValue(Edition(track), out var artwork) && artwork.RecordingId == track.Id ? artwork.Cover : null;
        if (cached == null && track.Link == null && track.Details is { Match.Item: { } itemId } saved &&
            saved.Version == RecordingDetails.Revision(track) &&
            providers.FirstOrDefault(p => p.Key == saved.Match.Installation && p.Plays) is { } known)
            cached = new(known,itemId,track.Tags with { Tagged = true },null,null,Explicit:track.Explicit);
        if (cached != null && cached.Key != track.Link?.Key &&
            RecordingConfidence.Score(track,cached) < RecordingConfidence.Threshold) return null;
        if (renew && cached?.Direct != null || cached != null && track.Explicit != null &&
            cached.Explicit != null && cached.Explicit != track.Explicit) return null;
        return cached;
    }

    private async Task<Candidate> LocateAsync(Candidate item, bool save, bool renew, CancellationToken token)
    {
        var file = item.File!;
        var provider = item.Provider;
        var epoch = Audio.Generation;
        if (item.Saved != null) return item;
        if (item.Track != null && item.Address is { } uri)
            return item with { Copy = save ? new(AddonAudioKey(provider,file.Id),uri,epoch) : null };
        if (file.Cloud is { } cloud && torBox is TorBoxProvider tor)
        {
            if (cloud.AccountId != tor.AccountId) throw new IOException();
            var key = OfflineAudio.Key(OfflineAudio.Scope(provider,cloud.AccountId),cloud.Id,cloud.Revision);
            if (save && await Audio.ReadAsync(key,token).ConfigureAwait(false) is { } retained)
                return item with { Saved=retained };
            var address = new Uri(await tor.DeliveryAsync(cloud,renew,token).ConfigureAwait(false));
            return item with { Address=address, Copy=save && cloud.Size<=OfflineAudio.MaximumFile ? new(key,address,epoch) : null };
        }
        if (file.Archive is { } archive)
        {
            var key = OfflineAudio.Key(OfflineAudio.Scope(provider,null),file.Id,file.Revision);
            if (save && await Audio.ReadAsync(key,token).ConfigureAwait(false) is { } retained)
                return item with { Saved=retained };
            var source = await Archive.ResolveAsync(archive,token).ConfigureAwait(false);
            if (!source.IsPublicMedia || source.Location == null) throw new InvalidDataException();
            var address = new Uri(source.Location);
            return item with { Address=address, Copy=save ? new(key,address,epoch) : null };
        }
        return item;
    }

    private static string AudioKey(Candidate candidate)
    {
        var file = candidate.File!;
        return file.Addon != null ? AddonAudioKey(candidate.Provider,file.Id) :
            OfflineAudio.Key(OfflineAudio.Scope(candidate.Provider,file.Cloud?.AccountId),
                file.Cloud?.Id ?? file.Id,file.Cloud?.Revision ?? file.Revision);
    }

    private async Task<Candidate?> AdoptAsync(Upcoming plan, int seconds, CancellationToken token)
    {
        await plan.Work.WaitAsync(TimeSpan.FromSeconds(seconds),token).ConfigureAwait(false);
        if (plan.Ready is not { File: { } file } item || plan.Epoch != Audio.Generation) return null;
        if (file.Cloud != null && file.Cloud.AccountId != torBox?.AccountId) return null;
        if (item.Saved != null || item.Copy != null)
        {
            if (await Audio.ReadAsync(AudioKey(item),token).ConfigureAwait(false) is { } stored)
                return item with { Saved=stored,Copy=null };
            if (item.Saved != null) return null;
        }
        if (Environment.TickCount64-plan.ReadyAt>PreparedLifetimeMs ||
            item.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()+2) return null;
        return item;
    }
}
