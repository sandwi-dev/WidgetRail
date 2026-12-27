using WidgetRail.RemoteMediaTransport;
using WidgetRail.Samples.Shared;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    private const string Viewport = "music.main";
    private sealed record Session(long Revision, MusicFile File, MediaPlayerSource Source, bool AutoPlay,
        long StartMs, bool Renewed, LyricSheet Lyrics, long Bytes)
    {
        internal NativeAudioDetails? AudioDetails { get; set; }
        internal PickedAudioCover? Cover { get; } = File.Picked is { } picked && File.Tags.HasArt ? new(picked) : null;
        internal SourceSlot[] Alternatives { get; init; } = [];
        internal bool CanRenew => !Renewed && File.SourceKey != "local";
    }
    private Session? loaded;
    private MusicFile? pendingFile;
    private readonly WidgetTimedMutation openingFeedback;
    private string? preparing;
    private string? playingOfflineKey;
    private static string AddonAudioKey(MusicAddon provider,string trackKey) =>
        OfflineAudio.Key(OfflineAudio.Scope(provider,null),trackKey,
            string.Join("|",provider.Options.Select(o=>Library.Id(o.Key,o.Value,o.Cellular??""))));
    private long revision;
    private long observedAt;
    private bool playing, confirmed, reviewMatches, queueStarted;
    private bool InterruptedQueue => queueStarted && loaded == null && retry;
    private sealed record PlaybackIssue(string Summary, string Advice = "Retry or choose another source.")
    {
        // Only the scoped item key is needed to mark this attempt in Choose source.
        internal string? FailedItem { get; init; }
        internal string Description => $"{Summary} {Advice}";
    }
    private static PlaybackIssue SourceTimeout(IEnumerable<MusicAddon> sources, int seconds)
    {
        var names = string.Join(" and ", sources.Select(p => ShortName(p.Name)).Distinct());
        return new($"{names} timed out after {seconds} seconds.", seconds < LibraryPreferences.SourceLimits[^1]
            ? "Retry, choose another source or increase the time limit in Settings." : "Retry or choose another source.");
    }
    private PlaybackIssue? playbackProblem;
    private readonly WidgetTimedMutation retryFeedback;
    private string? retryHold;
    private long retryWakeAt;

    // A provider-wide wait is a reason to block this song only when every
    // eligible path is unavailable. A track-specific 503 is not such a wait.
    private void UpdateRetryAvailability()
    {
        retryHold = null;
        if (loaded != null || pendingFile != null || reviewMatches || library.Current is not { } song ||
            !Visible(song)) return;
        var choices = Choices(song);
        var cached = KnownTrack(song, renew: false);
        if (cached?.Direct != null && choices.Any(c => c.Provider.Key == cached.Provider.Key &&
            cached.ForPlayback(c.Provider).Direct != null) ||
            library.Preferences.OfflineMiB > 0 && SavedCandidates(choices, song, cached).Any()) return;
        TimeSpan shortest = TimeSpan.MaxValue;
        string? name = null;
        foreach (var (provider, file) in choices)
        {
            if (file != null || provider.Native) return;
            var wait = Eclipse.Cooldowns.Remaining(new Uri(provider.BaseUrl).IdnHost);
            if (wait <= TimeSpan.Zero) return;
            if (wait >= shortest) continue;
            shortest = wait;
            name = ShortName(provider.Name);
        }
        if (name == null) return;
        var when = DateTimeOffset.Now + shortest;
        retryHold = playbackProblem == null ? $"{name} is busy. Try again at {when:T}." : $"Try again at {when:T}.";
        // Keep a single wake-up, even when navigating around the library.
        var wake = when.ToUnixTimeMilliseconds();
        if (retryFeedback.IsScheduled && retryWakeAt <= wake + 10) return;
        retryWakeAt = wake;
        retryFeedback.ScheduleLatest(shortest, () =>
        {
            using (EnterState())
            {
                UpdateRetryAvailability();
                Invalidate();
            }
        });
    }
    private bool retry => playbackProblem != null;

    private long EstimatedPosition()
    {
        long elapsed = playing ? Math.Max(0, Environment.TickCount64 - observedAt) : 0;
        var duration = durationMs > 0 ? durationMs : loaded?.File.Tags.DurationMs ?? 0;
        return Math.Clamp(library.PositionMs + elapsed, 0, duration > 0 ? duration : 604800000);
    }

    private void ReleasePlayback(bool promote = false)
    {
        if (!promote)
        {
            CancelUpcoming();
            Operations.Cancel("upcoming");
            Operations.Cancel(FutureLane);
        }
        Operations.Cancel(playbackLane);
        if (promote) playbackLane = FutureLane;
        saveWhenPlaying = null;
        durationMs = 0;
        preparing = playingOfflineKey = null;
        playbackCover = null;
        pendingWalk = null;
        ++revision;
        jump = null;
        jumpRequest = null;
        openingFeedback.Cancel();
        retryFeedback.Cancel();
        retryHold = null;
        Operations.Cancel("resolve");
        loaded = null;
        pendingFile = null;
        playing = confirmed = reviewMatches = false;
        playbackProblem = null;
    }

    private void Stop()
    {
        if (confirmed) library.RememberPosition(EstimatedPosition());
        queueStarted = false;
        ReleasePlayback();
        PublishIcon();
        Save();
        Refresh(RefreshReason.Playback);
    }

    private void PlayList(IEnumerable<Occurrence> songs, int start, long position = 0)
    {
        var entries = songs.Take(Library.QueueLimit).ToArray();
        if ((uint)start >= entries.Length) return;
        if (pendingFile != null && openingTrack == library.Current && opening is { IsCompleted: false } && library.Index == start &&
            library.Queue.Count == entries.Length && library.Queue.Zip(entries).All(pair =>
                pair.First.RecordingId == pair.Second.RecordingId && pair.First.PlaylistRow == pair.Second.PlaylistRow)) return;
        if (confirmed) library.RememberPosition(EstimatedPosition());
        confirmed = false;
        // Selecting a different album also replaces a track in the running
        // session. Keep its selected surfaces until an actual Stop or end.
        library.ReplaceQueue(entries, start);
        Play(library.Queue[library.Index], position: position);
    }

    // Browsing asks this question once per song. Stop at the first eligible
    // source without allocating an iterator. Only playback needs the full list.
    private (MusicAddon? Provider, MusicFile? File) FindSources(Recording track,
        List<(MusicAddon Provider, MusicFile? File)>? all = null)
    {
        if (track.Preferred != null)
        {
            if (library.Selected(track) is not { } selected) return default;
            foreach (var provider in providers)
            {
                if (!provider.Enabled || provider.Key != selected.SourceKey) continue;
                all?.Add((provider, selected));
                return (provider, selected);
            }
            return default;
        }
        foreach (var provider in providers)
        {
            if (!provider.Enabled || track.Link is { Manual: true } chosen && chosen.Installation != provider.Key)
                continue;
            if (provider.Plays && (track.Link?.Installation == provider.Key || provider.Supports("search") ||
                provider.Supports("isrc") && track.Tags.Isrc != null || provider.Supports("resolve")))
            {
                if (all == null) return (provider, null);
                all.Add((provider, null));
            }
            if (!provider.Native) continue;
            foreach (var file in track.Files)
            {
                if (file.SourceKey != provider.Key || !library.CanPlay(file)) continue;
                if (all == null) return (provider, file);
                all.Add((provider, file));
            }
        }
        return all is { Count: > 0 } ? all[0] : default;
    }

    private List<(MusicAddon Provider, MusicFile? File)> Choices(Recording track)
    {
        List<(MusicAddon Provider, MusicFile? File)> choices = [];
        FindSources(track, choices);
        for (var i = 0; i < choices.Count; ++i)
        {
            var option = choices[i];
            if (option.File == null) choices[i] = (Eclipse.ActiveSource(option.Provider), null);
        }
        return choices;
    }

    private bool CanAttempt(Recording? song) => song != null && FindSources(song).Provider != null;

    // Show only what selection policy can tell us before playback. A search
    // provider may still fail or lose the race to a different recording source.
    private (MusicFile? File, string Label) SourcePreview(Recording song)
    {
        var (provider, file) = FindSources(song);
        if (provider == null)
            return (null, song.Files.Length != 0 || song.Preferred != null || song.Link is { Manual: true }
                ? "Unavailable" : "Needs a source");
        return (file, file?.Origin ?? (song.Link is { Manual: true } ? ShortName(provider.Name) : ""));
    }
    private string? openingId;
    private Recording? openingTrack;
    private Task? opening;

    private Task Play(Occurrence target, bool autoPlay = true, long position = 0, Session? recovery = null, bool fileFallback = false, QueueWalk? walk = null)
    {
        if (!library.Queue.Contains(target) || !library.Songs.TryGetValue(target.RecordingId, out var track)) return Task.CompletedTask;
        var renew = recovery?.File;
        if (walk == pendingWalk && openingId == target.Id && openingTrack == track && opening is { IsCompleted: false } && pendingFile != null && renew == null)
            return opening;
        if (confirmed) library.RememberPosition(EstimatedPosition());
        var choices = Choices(track).ToArray();
        var ahead = renew == null ? TakeUpcoming(target, track, choices) : null;
        // Reset decoder ownership without publishing a transient End of queue.
        // A direct replacement can hand off artwork as one live-icon update.
        // The first decoder report can arrive after a user has already
        // skipped. Keep the published queue surfaces through that handoff.
        if (loaded != null && recovery == null) queueStarted = true;
        ReleasePlayback(ahead != null);
        pendingWalk = walk;
        library.CurrentId = target.Id;
        library.PositionMs = position;
        message = null;
        if (recovery != null)
        {
            var failed = SourceSlot.Of(recovery.File);
            choices = choices.Where(c =>
            {
                var slot = SourceSlot.Of(c);
                return slot == failed ? recovery.CanRenew : recovery.Alternatives.Contains(slot);
            }).ToArray();
        }
        if (choices.Length == 0)
        {
            playbackProblem = new("No source available.", "Choose a source for this song.");
            if (walk != null) return Task.CompletedTask;
            PublishIcon();
            Refresh(RefreshReason.Playback);
            Save();
            return Task.CompletedTask;
        }
        var cached = KnownTrack(track,renew != null);
        var selectedRevision = revision;
        bool keepAudio = writable && library.Preferences.OfflineMiB>0 && (renew==null || fileFallback);
        int epoch = Audio.Generation;
        // No provider work or intermediate "loading" publication for a
        // validated local copy. Choices has already scoped the source to
        // the user's selection and currently enabled installations.
        if (keepAudio && SavedCandidates(choices,track,cached).FirstOrDefault() is { File: { } local } saved &&
            (local.Cloud == null || local.Cloud.AccountId == torBox?.AccountId) &&
            Audio.VerifiedSource(AudioKey(saved)) is { } ready)
        {
            playingOfflineKey = AudioKey(saved);
            loaded = new(selectedRevision,local,ready,autoPlay,position,renew!=null,LyricSheet.Empty,Audio.VerifiedLength(playingOfflineKey))
            {
                Alternatives = Alternatives(choices,saved with { Saved=ready })
            };
            Refresh(RefreshReason.Playback);
            Save();
            return Task.CompletedTask;
        }
        var handoff = playbackCover = ahead?.Artwork ?? new(artwork.Generation);
        int sourceSeconds = library.Preferences.SourceSeconds;
        pendingFile = choices[0].File ?? new(track.Id, "pending", "", track.Tags);
        openingId = target.Id;
        openingTrack = track;
        Save();
        // Resolving starts immediately. Do not briefly replace the transport
        // with a provider-loading screen for a quick local or cached handoff.
        // An unrelated user action can still publish the current pending state.
        void PublishOpening()
        {
            using (EnterState())
            {
                if (selectedRevision != revision || pendingFile == null) return;
                if (queueStarted) PublishIcon();
                Refresh(RefreshReason.Playback);
            }
        }
        if (!queueStarted || !openingFeedback.ScheduleLatest(TimeSpan.FromMilliseconds(150), PublishOpening).IsAccepted)
            PublishOpening();
        return opening = Operations.RunLatest("resolve", async context =>
        {
            using var total = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            total.CancelAfter(TimeSpan.FromSeconds(75 + sourceSeconds));
            PlaybackIssue? sourceProblem = null;
            PlaybackIssue? deliveryProblem = null;
            bool parallel = choices.Count(c => c.File == null) > 1;
            void Preparing(string name)
            {
                using (EnterState())
                {
                    if (!context.IsCurrent || selectedRevision != revision || preparing != null) return;
                    preparing = parallel ? "connected sources" : name;
                    if (!openingFeedback.IsScheduled) Invalidate();
                }
            }
            Candidate? prepared = null;
            if (ahead != null)
            {
                try { prepared = await AdoptAsync(ahead,sourceSeconds,total.Token).ConfigureAwait(false); }
                catch (TimeoutException)
                {
                    using (EnterState())
                    {
                        if (!context.IsCurrent || revision!=selectedRevision) return;
                        Operations.Cancel("upcoming");
                        pendingFile=null;
                        playbackProblem=choices.Length==1 ? SourceTimeout([choices[0].Provider],sourceSeconds) :
                            new($"Next song preparation timed out after {sourceSeconds} seconds.");
                        if (walk == null)
                        {
                            PublishIcon();
                            Refresh(RefreshReason.Playback);
                        }
                    }
                    return;
                }
            }
            var remaining = choices;
            async IAsyncEnumerable<Candidate> Candidates()
            {
                if (prepared != null)
                {
                    yield return prepared;
                    var failed = SourceSlot.Of(prepared.File!);
                    remaining = choices.Where(c => SourceSlot.Of(c) != failed).ToArray();
                }
                await foreach (var choice in ReadySources(remaining,track,cached,keepAudio,sourceSeconds,Preparing,handoff,total.Token).ConfigureAwait(false))
                    yield return choice;
            }
            await foreach (var candidate in Candidates().ConfigureAwait(false))
            {
                if (total.IsCancellationRequested) break;
                if (candidate.Problem != null)
                {
                    sourceProblem = candidate.Problem;
                    continue;
                }
                var provider = candidate.Provider;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(keepAudio ? 70 : provider.Native ? 15 : 45));
                var token = timeout.Token;
                var file = candidate.File!;
                try
                {
                    MediaPlayerSource source;
                    long length = 0;
                    string? offlineKey = null;
                    var resolved = ReferenceEquals(candidate,prepared) ? candidate :
                        await LocateAsync(candidate, keepAudio && epoch==Audio.Generation,renew!=null,token).ConfigureAwait(false);
                    // A server may supply a downloadable file but reject the player's
                    // validated range requests. Only fall back after an actual cold
                    // decoder failure and only for a user-enabled, eligible cache.
                    if (fileFallback && resolved.Copy is { } retryCopy && provider.Key == renew?.SourceKey &&
                        epoch == Audio.Generation && await Audio.StoreAsync(retryCopy.Key,retryCopy.Url,epoch,(_,_)=>{},token)
                            .ConfigureAwait(false) is { } recovered)
                        resolved = resolved with { Saved=recovered, Copy=null };
                    if (resolved.Saved is { } retained)
                    {
                        source = retained;
                        offlineKey = AudioKey(resolved);
                        length = Audio.VerifiedLength(offlineKey);
                    }
                    else if (candidate.Track != null && resolved.Address is { } uri)
                    {
                        source = await (PrepareStream ?? HostServices.Files.PrepareStreamAsync)(uri.AbsoluteUri,token);
                        if (source.Kind != MediaPlayerSourceKind.StreamReference || !source.IsWellFormed())
                            throw new InvalidDataException();
                    }
                    else if (file.Cloud is { } remote)
                    {
                        if (torBox == null || torBox.AccountId != remote.AccountId) throw new IOException();
                        source = torBox is TorBoxProvider tor && resolved.Address is { } delivery
                            ? await tor.PrepareAsync(remote,delivery.AbsoluteUri,token).ConfigureAwait(false)
                            : await torBox.ResolveAsync(remote,renew!=null,token).WaitAsync(token).ConfigureAwait(false);
                        if (source.Kind != MediaPlayerSourceKind.StreamReference || !source.IsWellFormed())
                            throw new InvalidDataException();
                    }
                    else if (file.Archive != null && resolved.Address is { } address)
                        source=MediaPlayerSource.PublicFile(address.AbsoluteUri);
                    else if (file.Picked is { } picked)
                    {
                        var current = await HostServices.Files.GetAsync(picked.Id, token).ConfigureAwait(false);
                        if (current.Name != picked.Name || current.ByteLength != picked.ByteLength ||
                            current.ContentIdentity != picked.ContentIdentity) throw new IOException();
                        source = MediaPlayerSource.PickedFile(current);
                    }
                    else
                    {
                        if (!LocalMusic.Unchanged(file, out length)) throw new IOException();
                        source = MediaPlayerSource.LocalFile(file.Path!);
                    }

                    var lyrics = file.Addon == null
                        ? LyricSheet.Parse(await LocalMusic.LyricsAsync(file, token).ConfigureAwait(false), file.Tags)
                        : LyricSheet.Empty;
                    token.ThrowIfCancellationRequested();
                    using (EnterState())
                    {
                        if (!context.IsCurrent || selectedRevision != revision || library.CurrentId != target.Id) return;
                        if (file.Cloud != null && !CheckAccount()) return;
                        if (library.Current is not { } current || current.Link != track.Link || current.Preferred != track.Preferred ||
                            !Choices(current).Any(c => c.Provider.Key == provider.Key && (file.Addon != null ||
                                c.File?.Id == file.Id && c.File.Revision == file.Revision))) return;
                        if (file.Stream is { } matched && current.Link is not { Manual: true })
                            library.Songs[current.Id] = current with { Link = TrackLink.From(matched, false) };
                        openingFeedback.Cancel();
                        pendingFile = null;
                        jumpRequest = null;
                        message = null;
                        saveWhenPlaying = epoch == Audio.Generation && resolved.Copy?.Key != ahead?.SavingKey
                            ? resolved.Copy : null;
                        playingOfflineKey=offlineKey;
                        loaded = new(selectedRevision, file, source, autoPlay, position,
                            recovery is { CanRenew:true } or { Renewed:true }, lyrics, length)
                        {
                            Alternatives = Alternatives(remaining,candidate)
                        };
                        Refresh(RefreshReason.Playback);
                        Save();
                        return;
                    }
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    using (EnterState())
                    {
                        if (!context.IsCurrent || selectedRevision != revision) return;
                        var name = ShortName(provider.Name);
                        if (token.IsCancellationRequested || error is PublicMediaException { Failure: PublicMediaFailure.Timeout })
                            deliveryProblem = new($"{name} timed out preparing this song.") { FailedItem = candidate.Track?.Key };
                        else if (candidate.Track != null)
                            deliveryProblem = new($"{name} matched this song but couldn’t provide playable audio.") { FailedItem = candidate.Track.Key };
                        else if (file.Cloud != null || file.Archive != null)
                            deliveryProblem = new($"Couldn’t open audio from {name}.");
                        preparing = null;
                        if (file?.Cloud != null && !CheckAccount()) return;
                        if (!token.IsCancellationRequested && file?.SourceKey == "local" && library.Current is { } song)
                            library.Songs[song.Id] = song with
                            {
                                Files = song.Files.Select(f => f.Id == file.Id ? f with { Available = false } : f).ToArray()
                            };
                    }
                }
            }
            using (EnterState())
            {
                if (!context.IsCurrent || selectedRevision != revision) return;
                pendingFile = null;
                // A completed search with no safe match is not a transport failure.
                // Replaying a cached miss would simply flash the same button.
                reviewMatches = sourceProblem == null && deliveryProblem == null && choices.All(c => c.File == null);
                playbackProblem = deliveryProblem ?? sourceProblem ?? (choices.Length == 1 && choices[0].Provider.Key == "local"
                    ? new("The selected file changed or is unavailable.", "Choose a source.")
                    : new PlaybackIssue("No reliable recording match.", "Choose a source to review other versions."));
                if (walk == null)
                {
                    PublishIcon();
                    Refresh(RefreshReason.Playback);
                }
            }
        }, WidgetOperationLifetime.Widget, invalidateOnBusy: false).Completion;
    }

    public override ValueTask OnNativePlaybackAsync(NativePlaybackEvent playback, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task? resolving = null;
        using (EnterState())
        {
            if (loaded is not { } active || playback.ElementId != Viewport || playback.Revision != active.Revision ||
                !playback.IsWellFormed() || library.CurrentId == null || library.Index < 0 ||
                active.File.Cloud != null && !CheckAccount()) return ValueTask.CompletedTask;
            var current = library.Queue[library.Index];
            switch (playback.State)
            {
                case NativePlaybackState.Ended:
                    confirmed = false;
                    library.RememberPosition(0);
                    if (library.Adjacent(1, completed: true) is { } next) resolving = AdvanceAsync(next,new(1),native:true);
                    else
                    {
                        queueStarted = false;
                        ReleasePlayback();
                        PublishIcon();
                        Confirm("End of queue", active.File.Tags.Title, ToastTone.Info);
                    }
                    break;
                case NativePlaybackState.Failed:
                    // The active decoder already has published surfaces, even if
                    // it failed before reporting its first Playing or Paused event.
                    queueStarted = true;
                    if (playingOfflineKey!=null) Audio.Invalidate(playingOfflineKey);
                    var resume = playback.PositionMilliseconds > 0 ? playback.PositionMilliseconds : EstimatedPosition();
                    var walk = pendingWalk;
                    if (active.CanRenew || active.Alternatives.Length > 0)
                        resolving = walk != null ? AdvanceAsync(current,walk,native:true,renew:active,resume:resume)
                            : Play(current, confirmed ? playing : active.AutoPlay, resume, active,
                            fileFallback: !confirmed && saveWhenPlaying != null);
                    else
                    {
                        library.RememberPosition(resume);
                        ReleasePlayback();
                        var summary = active.File.SourceKey == "local" ? "Couldn’t play this local file." :
                            $"Playback from {ShortName(active.File.Origin)} stopped.";
                        playbackProblem = new(summary, "Retry this file or choose another source.")
                            { FailedItem = active.File.Stream?.Key };
                        if (walk != null) resolving = AdvanceAsync(current,walk,native:true,failed:true);
                        else PublishIcon();
                    }
                    break;
                default:
                    pendingWalk = null;
                    var changed = !confirmed || playing != (playback.State == NativePlaybackState.Playing);
                    active.AudioDetails = playback.Audio ?? active.AudioDetails;
                    queueStarted = confirmed = true;
                    playing = playback.State == NativePlaybackState.Playing;
                    observedAt = Environment.TickCount64;
                    library.RememberPosition(Math.Min(playback.PositionMilliseconds,
                        playback.DurationMilliseconds > 0 ? playback.DurationMilliseconds : 604800000));
                    durationMs = playback.DurationMilliseconds > 0 ? playback.DurationMilliseconds : active.File.Tags.DurationMs;
                    // The decoder may be the first source of duration (for example MP3).
                    if (!active.Lyrics.Fits(durationMs))
                    {
                        ReplaceLyrics(active, LyricSheet.Empty);
                        if (!changed) Refresh(RefreshReason.Transport);
                    }
                    if (playing && saveWhenPlaying is { } copy)
                    {
                        saveWhenPlaying = null;
                        SaveInBackground(playbackLane,copy);
                    }
                    ScheduleNext(positionChanged:true);
                    if (!changed) { Save(); return ValueTask.CompletedTask; }
                    if (playing) library.Remember(current.RecordingId);
                    PublishIcon();
                    break;
            }
            if (resolving == null) Refresh(playback.State is NativePlaybackState.Playing or NativePlaybackState.Paused
                ? RefreshReason.Transport : RefreshReason.Playback);
            Save();
        }
        return resolving == null ? ValueTask.CompletedTask : new(resolving.WaitAsync(cancellationToken));
    }

    private void PublishIcon()
    {
        if (!HostServices.Capabilities.IsAvailable) return;
        var unavailable = InterruptedQueue;
        var loading = queueStarted && pendingFile != null;
        var track = confirmed || unavailable || loading ? library.Current?.Tags : null;
        var active = playing;
        long audioRevision = library.Preferences.VisualizeAudio ? loaded?.Revision ?? 0 : 0;
        var handle = library.Current is { } current ? Art(current) : null;
        Operations.RunLatest("icon", async context =>
        {
            var rail = HostServices.Rail.WithActivity("music", new WidgetActivity(LocalAudio: active));
            if (track == null)
            {
                await rail.ClearIconAsync(context.CancellationToken).ConfigureAwait(false);
                return;
            }
            var caption = unavailable ? "Unavailable" : loading ? "Loading…" : active ? track.Credit : "Paused";
            WidgetElement icon = handle != null ? UI.Artwork(new(handle), "rail.cover", "Album cover") :
                UI.Icon(Mark, "rail.symbol", active ? "Playing" : caption);
            if (active && !loading && !unavailable && audioRevision > 0)
                icon = UI.Grid("rail.mini", [GridTrack.Star(),GridTrack.Pixel(12)], [GridTrack.Star()],
                    icon.InGrid(rowSpan:2),
                    UI.Drawing(PlaybackScrubber.LiveCurves(audioRevision),"rail.mini.wave").Classes("rail-signal","rail-mini-wave").InGrid(1));
            // One overlong line invalidates every variant, including the compact waveform.
            var name = PlaybackRailIcon.Line(track.Title, "Unknown track", 246);
            var detail = PlaybackRailIcon.Line(caption, "", 246);
            var label = detail.Length == 0 ? name : name + " · " + detail;
            var titleLine = PlaybackRailIcon.Line(name, "Unknown track");
            var creditLine = PlaybackRailIcon.Line(track.Credit, "");
            WidgetElement Lines(string prefix, bool tall)
            {
                var rows = new List<GridTrackDefinition> { GridTrack.Pixel(20) };
                var lines = new List<WidgetElement> { UI.Text(titleLine, prefix+".name").Classes("rail-title") };
                if (tall && creditLine.Length != 0)
                {
                    rows.Add(GridTrack.Pixel(17));
                    lines.Add(UI.Text(creditLine, prefix+".credit").Classes("rail-credit").InGrid(1));
                }
                var last = rows.Count;
                rows.Add(GridTrack.Star());
                if (active && !loading && !unavailable && audioRevision > 0)
                    lines.Add(UI.Drawing(PlaybackScrubber.LiveCurves(audioRevision),prefix+".signal").Classes("rail-signal").InGrid(last));
                else lines.Add(UI.Text(PlaybackRailIcon.Line(detail, ""), prefix+".status").Classes("rail-credit").InGrid(last));
                return UI.Grid(prefix+".lines", rows.ToArray(), [GridTrack.Star()], lines.ToArray()).Classes("rail-lines");
            }
            await rail.SetIconAsync(icon, label, context.CancellationToken,
                layout: new(Lines("rail", false), 172) { Tall = Lines("dock", true), MinimumHeight = 58, PreferredHeight = 66 }).ConfigureAwait(false);
        }, WidgetOperationLifetime.Widget, invalidateOnBusy: false);
    }

    private TrayActionOffer? Offer(int direction, Occurrence? destination)
    {
        // Losing one source does not end an already started queue. Never
        // synthesize a session from a saved selection on startup or after Stop.
        if (loaded == null && !InterruptedQueue) return null;
        var next = library.Adjacent(direction);
        if (next == null || destination == null || library.CurrentId == null) return null;
        return new(direction > 0 ? "next" : "previous", $"{revision}.{next.Id}.{destination.Id}");
    }

    protected override async ValueTask<TrayActionResult> OnTrayActionAsync(TrayActionOffer offer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task<bool> resolving;
        using (EnterState())
        {
            var direction = offer.Id == "next" ? 1 : -1;
            if (!CheckAccount() || offer != Offer(direction,Destination(direction)) || library.Adjacent(direction) is not { } next)
                return TrayActionResult.Unavailable("The queue changed. Choose the current track again.");
            resolving = AdvanceAsync(next,new(direction));
        }
        return await resolving.WaitAsync(token).ConfigureAwait(false) ? TrayActionResult.Success :
            TrayActionResult.Unavailable("Open Music Library to check this song.");
    }
}
