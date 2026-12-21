using Microsoft.UI.Dispatching;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.RemoteMediaTransport;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using PresentationSession = WidgetRail.WidgetPresentationSession.WidgetPresentationSession;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

// The shell owns decoders. A presenter borrows a player while loaded and
// never owns the source. Snapshot sequence and XamlRoot are not track IDs.
internal sealed partial class NativePlaybackOwner : IAsyncDisposable
{
    private readonly PresentationSession session;
    private readonly DispatcherQueue dispatcher;
    private readonly Action<object, string, bool> report;
    private readonly Func<string, Shell.MediaAudioPreference?> preference;
    private string[] activeIds = [];
    private readonly Dictionary<string, Track> tracks = [];
    private readonly HashSet<Task> closing = [];
    // A song can fail before it supplies a player. Retain no decoder, media
    // definition or URL. Only a new admitted gesture in this same queue can
    // continue it. A snapshot change on its own never starts playback.
    private sealed record QueueOrigin(WidgetPresentationAuthority Authority, string Element, long Revision);
    private readonly Dictionary<string, QueueOrigin> interrupted = new(StringComparer.Ordinal);
    private bool disposed;
    private string? foreground;
#if ENABLE_WIDGET_VALIDATION
    internal Track? ValidationTrack(string id) => tracks.GetValueOrDefault(id);
#endif

    internal NativePlaybackOwner(PresentationSession session, DispatcherQueue dispatcher, Action<object, string, bool> report,
        Func<string, Shell.MediaAudioPreference?> preference, string profile)
    {
        peakCache = new(profile);
        this.session = session;
        this.dispatcher = dispatcher;
        this.report = report;
        this.preference = preference;
        session.PresentationChanged += Changed;
        session.CatalogChanged += CatalogChanged;
    }

    private void Changed(object? sender, WidgetPresentationChangedEventArgs args)
    {
        // Notifications can arrive off the UI thread. Unrelated widget refreshes
        // should not schedule work or walk the player's declaration.
        if (Array.IndexOf(Volatile.Read(ref activeIds), args.State.WidgetId) >= 0) Recheck();
    }
    private void CatalogChanged(object? sender, WidgetRevisionChangedEventArgs args) => Recheck();
    private int queued;
    private void Recheck()
    {
        if (Interlocked.Exchange(ref queued, 1) != 0) return;
        dispatcher.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref queued, 0);
            foreach (var track in tracks.Values.ToArray())
                if (!Current(track)) Retire(track.Id);
        });
    }

    internal Task? StatePublication(WidgetPresentationAuthority authority) =>
        tracks.TryGetValue(authority.WidgetId, out var track) && SameRun(track.Authority, authority)
            ? track.StatePublication : null;

    internal void SetForeground(string? widget)
    {
        if (foreground == widget) return;
        foreground = widget;
        foreach (var track in tracks.Values.ToArray()) track.Place();
    }

    private static ViewNode? Find(ViewNode node)
    {
        if (node.MediaPlayer?.Presentation == MediaPlayerPresentation.Persistent) return node;
        foreach (var child in node.Children)
            if (Find(child) is { } item) return item;
        return null;
    }

    private static bool SameRun(WidgetPresentationAuthority a, WidgetPresentationAuthority b) =>
        a.WidgetId == b.WidgetId && a.WidgetInstanceId == b.WidgetInstanceId &&
        a.RuntimeGeneration == b.RuntimeGeneration && a.SessionGeneration == b.SessionGeneration &&
        a.PresentationGeneration == b.PresentationGeneration &&
        a.WorkerRun != null && a.WorkerRun == b.WorkerRun;

    private bool Current(Track track) => !disposed && tracks.GetValueOrDefault(track.Id) == track &&
        session.GetState(track.Id) is { Failure: null, LastGood: { } frame } &&
        SameRun(track.Authority, frame.Authority) && Find(frame.Snapshot.Root)?.MediaPlayer == track.Definition;

    internal void Bind(MediaPlayerView view, WidgetPresentationAuthority authority, MediaPlayerDefinition definition, bool pinned)
    {
        var id = authority.WidgetId;
        if (disposed || session.GetState(id) is not { Failure: null, LastGood: { } frame } ||
            !SameRun(authority, frame.Authority) || Find(frame.Snapshot.Root) is not { } main ||
            main.MediaPlayer != definition || !view.CurrentPlaybackView) return;
        interrupted.Remove(id);
        var existing = tracks.GetValueOrDefault(id);
        if (existing != null && !Current(existing)) { Retire(id); existing = null; }
        if (existing == null)
        {
            closing.RemoveWhere(t => t.IsCompleted);
            if (closing.Count >= 4 || !MediaPlayerView.ReservePlayer())
            {
                view.SessionUnavailable("Close another player before opening this one.");
                return;
            }
            existing = new(this, frame.Authority, definition);
            tracks.Add(id, existing);
            Volatile.Write(ref activeIds, tracks.Keys.ToArray());
            existing.Add(view, pinned);
            existing.Start(frame, main.Id);
        }
        else existing.Add(view, pinned);
    }

    // Offer a transport only for an existing system-published audio queue.
    // Bind the press to this exact player and direction, even across a skip.
    internal (bool Playing, Func<bool> Apply)? QueueTransport(string widget)
    {
        if (!tracks.TryGetValue(widget, out var track) || !track.AcceptsCommand ||
            track.Definition.SystemTitle == null || track.Resolved?.AllowsAudibleQueue != true ||
            !track.AudioOnly || track.Player is not { } player) return null;
        var state = player.PlaybackSession.PlaybackState;
        if (state is not (MediaPlaybackState.Playing or MediaPlaybackState.Paused)) return null;
        bool playing = state == MediaPlaybackState.Playing;
        return (playing, () =>
        {
            try
            {
                if (!track.AcceptsCommand || player != track.Player || player.PlaybackSession.PlaybackState != state)
                    return false;
                if (playing) player.Pause();
                else player.Play();
                return true;
            }
            catch (Exception e) when (e is ObjectDisposedException or System.Runtime.InteropServices.COMException)
            { return false; }
        });
    }

    internal void Retire(string widget)
    {
        if (!tracks.Remove(widget, out var track)) return;
        Volatile.Write(ref activeIds, tracks.Keys.ToArray());
        var task = track.CloseAsync();
        if (!task.IsCompletedSuccessfully)
        {
            closing.Add(task);
            _ = ObserveRetirementAsync(task);
        }
    }

    // A confirmed background command can replace a queue item without an
    // Ended event or a visible presenter. Capture only an existing authorized
    // audio queue, before the worker can publish its intermediate loading view.
    internal Func<Task>? PrepareQueueCommand(WidgetPresentationFrame frame)
    {
        if (disposed) return null;
        var id = frame.Authority.WidgetId;
        var previous = tracks.GetValueOrDefault(id);
        QueueOrigin origin;
        if (previous != null)
        {
            if (!SameRun(previous.Authority, frame.Authority) || !previous.AudioOnly ||
                previous.Resolved?.AllowsAudibleQueue != true || !Current(previous) ||
                Find(frame.Snapshot.Root) is not { } node || node.MediaPlayer != previous.Definition) return null;
            origin = new(previous.Authority, node.Id, previous.Definition.Revision);
        }
        else
        {
            if (!interrupted.TryGetValue(id, out var saved) || !SameRun(saved.Authority, frame.Authority) ||
                Find(frame.Snapshot.Root) != null || !frame.Snapshot.QuickActions.Any(a => a.TrayOffer != null))
                return null;
            origin = saved;
        }

        return async () =>
        {
            if (disposed || session.GetState(id) is not { Failure: null, LastGood: { } current } ||
                !SameRun(origin.Authority, current.Authority)) return;
            // The bridge may have already published the new item. Otherwise
            // reconcile the completed command once, including a loading frame.
            if (Find(current.Snapshot.Root)?.MediaPlayer?.Revision is not { } revision ||
                revision == origin.Revision)
            {
                try
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await session.RefreshAfterPlaybackAsync(current, deadline.Token);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // A newer frame or retirement may have won this race.
                    if (!disposed) Diagnostics.FrontendFailureLog.Current.Write("native-player", null, "queue-command-refresh-retired");
                }
            }
            ContinueAudio(previous, origin);
        };
    }

    // A completed audio item can advance even when the last visible viewport
    // has gone away. Only follow the response from that same running queue.
    private enum Continuation { Play, Paused, PausedWithControls }

    private void ContinueAudio(Track? previous, QueueOrigin origin, Continuation continuation = Continuation.Play)
    {
        var id = origin.Authority.WidgetId;
        if (disposed || session.GetState(id) is not { Failure: null, LastGood: { } next } ||
            !SameRun(origin.Authority, next.Authority)) return;
        if (tracks.TryGetValue(id, out var current) && current != previous) return;
        if (previous == null && interrupted.GetValueOrDefault(id) != origin) return;
        var node = Find(next.Snapshot.Root);
        if (node == null)
        {
            if (next.Snapshot.QuickActions.Any(a => a.TrayOffer != null))
                interrupted[id] = origin;
            else interrupted.Remove(id);
            return;
        }
        // Only a failed, already paused queue can restore a paused decoder
        // without a viewport. An ordinary command or Ended still requires autoplay.
        if (node.MediaPlayer is not { Options.ReportPlayback: true } media ||
            media.Options.AutoPlay != (continuation == Continuation.Play) ||
            node.Id != origin.Element || media.Revision == origin.Revision) return;
        interrupted.Remove(id);
        if (current != null) Retire(id);
        closing.RemoveWhere(t => t.IsCompleted);
        if (closing.Count >= 4 || !MediaPlayerView.ReservePlayer()) return;
        var track = new Track(this, next.Authority, media)
        {
            Continuing = true,
            RestorePausedControls = continuation == Continuation.PausedWithControls &&
                previous?.Definition.SystemTitle == media.SystemTitle
        };
        tracks.Add(id, track);
        Volatile.Write(ref activeIds, tracks.Keys.ToArray());
        track.Start(next, origin.Element);
    }

    private async Task ObserveRetirementAsync(Task task)
    {
        try { await task; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Diagnostics.FrontendFailureLog.Current.Write("native-player", null, "retirement-failed");
        }
        finally { closing.Remove(task); }
    }

    public async ValueTask DisposeAsync()
    {
        disposed = true;
        interrupted.Clear();
        session.PresentationChanged -= Changed;
        session.CatalogChanged -= CatalogChanged;
        foreach (var key in tracks.Keys.ToArray()) Retire(key);
        await Task.WhenAll(closing);
        closing.Clear();
    }

    internal sealed partial class Track(NativePlaybackOwner owner, WidgetPresentationAuthority authority, MediaPlayerDefinition definition)
    {
        internal string Id => Authority.WidgetId;
        internal WidgetPresentationAuthority Authority { get; } = authority;
        internal MediaPlayerDefinition Definition { get; } = definition;
        private readonly CancellationTokenSource lifetime = new();
        private readonly Dictionary<MediaPlayerView, bool> views = [];
        private MediaPlayerView? mounted;
        private MediaSource? source;
        private IAsyncDisposable? transport;
#if ENABLE_WIDGET_VALIDATION
        internal long TransferredForValidation => (transport as NativePublicMediaSource)?.TransferredForValidation ?? 0;
#endif
        private Task opening = Task.CompletedTask;
        private bool closed, audible;
        private bool pendingStart;
        internal bool Starting => pendingStart || !Ready && Definition.Options.AutoPlay;
        internal double OpeningVolume => Player?.Volume ?? owner.preference(Id)?.Volume ?? Definition.Options.Volume;
        internal bool OpeningMuted => Player?.IsMuted ?? owner.preference(Id)?.Muted ?? Definition.Options.Muted;
        private int stateQueued;
        internal MediaPlayer? Player { get; private set; }
        internal HostMediaPlayerSource? Resolved { get; private set; }
        internal bool Ready { get; private set; }
        internal bool Continuing { get; init; }
        internal bool RestorePausedControls { get; init; }
        private Continuation failureContinuation;
        private string elementId = "";
        private NativePlaybackState? lastState;
        private bool notifying;
        private Task? publication;
        internal Task? StatePublication => !closed && lastState is (NativePlaybackState.Playing or NativePlaybackState.Paused)
            ? publication : null;
        private NativePlaybackEvent? pending;
        private NativeAudioDetails? audioDetails;
        internal bool AcceptsCommand => !closed && owner.Current(this);
        internal bool AudioOnly => Ready && Player?.PlaybackSession is { NaturalVideoWidth: 0, NaturalVideoHeight: 0 };
#if ENABLE_WIDGET_VALIDATION
        internal static readonly string ValidationSuffix = Environment.GetCommandLineArgs().Contains("--native-player-system")
            ? " " + Guid.NewGuid().ToString("N") : "";
        internal MediaPlayerView? Mounted => mounted;
        internal int ViewCount => views.Count;
        // Simulate MediaOpened winning the race against the first Loaded event.
        private bool delayFirstPlacement = Environment.GetCommandLineArgs().Contains("--native-open-before-mount");
        internal bool? HadViewportAtOpen { get; private set; }
        internal void SimulateDecoderFailure() => Fail();
#endif

        internal void Add(MediaPlayerView view, bool pinned)
        {
            views[view] = pinned;
            view.Track = this;
            Place();
        }
        internal void Remove(MediaPlayerView view)
        {
            views.Remove(view);
            if (mounted == view) { mounted = null; view.Mount(null); }
            view.Track = null;
            Place();
        }
        internal void Place()
        {
            if (closed) return;
            // One video plane. An interactive pin wins over a visible main view.
            // Passive pins take over once the overlay leaves the widget.
            var selected = views.Keys.FirstOrDefault(v => views[v] && v.AcceptsPlaybackInput && v.IsLoaded && v.CurrentPlaybackView)
                ?? views.Keys.FirstOrDefault(v => !views[v] && owner.foreground == Id && v.IsLoaded && v.CurrentPlaybackView)
                ?? views.Keys.FirstOrDefault(v => views[v] && v.IsLoaded && v.CurrentPlaybackView);
#if ENABLE_WIDGET_VALIDATION
            if (delayFirstPlacement) selected = null;
#endif
            if (mounted != selected)
            {
                mounted?.Mount(null);
                mounted = selected;
            }
            foreach (var view in views.Keys.ToArray()) view.PresentTrack(this, mounted == view);
            // A fast decoder can open before Loaded, especially when Next replaces
            // a viewport after a pin handoff. Consume the initial play request on
            // the first eligible placement. Subsequent mounts must preserve Pause.
            if (pendingStart && Player is { } player && owner.Current(this) &&
                (mounted != null || Continuing && AudioOnly && Resolved?.AllowsAudibleQueue == true))
            {
                pendingStart = false;
                player.Play();
            }
        }

        private WidgetRail.PlatformBroker.CapturePinnedFile? selectedFile;
        internal void Start(WidgetPresentationFrame frame, string element)
        {
            elementId = element;
            peakPackage = frame.Descriptor.PackageId ?? "";
            peakPublisher = frame.Descriptor.PublisherId ?? "";
            opening = OpenAsync(frame, element);
        }
        private async Task OpenAsync(WidgetPresentationFrame frame, string element)
        {
            var token = lifetime.Token;
            try
            {
                // Resolve against the main declaration, so closing the initiating
                // pin cannot cancel a still-authorized request for this track.
                var resolved = await owner.session.ResolveMediaPlayerSourceAsync(frame, element, token: token);
                if (closed || !owner.Current(this)) return;
                if (resolved.Media != Definition || resolved.IsImage || resolved.RequiresRevalidation ||
                    resolved.ExpiresAtUnixMilliseconds != null) throw new InvalidDataException();
                Resolved = resolved;
                var uri = new Uri(resolved.Uri);
                if (Definition.Source.IsPublicMedia || Definition.Source.Kind == MediaPlayerSourceKind.StreamReference)
                {
                    if (Definition.Source.IsPublicMedia && uri != new Uri(Definition.Source.Location!)) throw new InvalidDataException();
                    if (Definition.Source.IsAdaptiveDash)
                    {
                        var dash = await NativeDashMediaSource.OpenAsync(uri, token);
                        transport = dash;
                        source = dash.Source;
                    }
                    else
                    {
                        var media = await NativePublicMediaSource.OpenAsync(uri, token);
                        transport = media;
                        source = media.Source;
                    }
                }
                else if (uri.IsFile)
                {
                    if (Definition.Source.Kind == MediaPlayerSourceKind.PickedFile)
                    {
                        // Recheck identity after crossing processes. Retain the file and
                        // directory chain until the decoder is closed, independent of the
                        // unused picker grant's expiry. Never reopen a replacement by name.
                        selectedFile = await Task.Run(() => WidgetRail.PlatformBroker.CapturePinnedFile.Open(uri.LocalPath), token);
                        if (closed || !owner.Current(this)) return;
                        var version = WidgetRail.PlatformBroker.CapturePinnedFile.VersionBytes(selectedFile.Identity);
                        if (Convert.ToHexString(version) != resolved.PickedFileVersion) throw new InvalidDataException();
                    }
                    source = MediaSource.CreateFromUri(uri);
                }
                else throw new InvalidDataException();
                if (closed || !owner.Current(this)) return;
                var options = Definition.Options;
                var saved = owner.preference(Id);
                Player = new MediaPlayer { AutoPlay = false, IsLoopingEnabled = options.Loop,
                    IsMuted = (options.AutoPlay && !resolved.AllowsAudibleQueue) || (saved?.Muted ?? options.Muted), Volume = saved?.Volume ?? options.Volume };
                // No synthetic or duplicate system session for a second viewport.
                Player.CommandManager.IsEnabled = false;
                Player.SystemMediaTransportControls.IsEnabled = false;
                if (options.EnableAudioSignals) signals = NativeAudioSignals.Attach(Player);
                Player.MediaOpened += Opened;
                Player.MediaFailed += Failed;
                if (options.ReportPlayback) Player.MediaEnded += Ended;
                Player.PlaybackSession.PlaybackStateChanged += StateChanged;
                Player.PlaybackSession.SeekCompleted += Seeked;
                Player.PlaybackSession.PlaybackRateChanged += StateChanged;
                Player.PlaybackSession.NaturalDurationChanged += StateChanged;
                Player.VolumeChanged += StateChanged;
                Player.IsMutedChanged += StateChanged;
                // The playback item exposes the local file's embedded tracks to the
                // native controls. Keep the checked stream and DASH paths unchanged.
                Player.Source = uri.IsFile ? new MediaPlaybackItem(source) : source;
            }
            catch (OperationCanceledException) when (closed) { }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!closed) Fail(e switch
                {
                    PublicMediaException media => NativePublicMediaSource.ExplainFailure(media.Failure) ?? media.Message,
                    FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException =>
                        "File missing or inaccessible. Choose the file again.",
                    InvalidDataException when Resolved != null => "Unsupported or changed media. Choose another source.",
                    _ when Definition.Source.Kind == MediaPlayerSourceKind.PickedFile =>
                        "Could not open the selected file. Choose it again.",
                    _ => null
                });
            }
        }

        private void Opened(MediaPlayer sender, object args) => owner.dispatcher.TryEnqueue(() =>
        {
            if (closed || Ready || Player != sender || !owner.Current(this)) return;
            pendingStart = Definition.Options.AutoPlay;
            Ready = true;
            if (AudioOnly && Definition.Options.ReportAudioDetails)
            {
                // The selected local track is already open. Missing technical
                // metadata must never make a playable file fail.
                try
                {
                    if (transport is NativePublicMediaSource media) audioDetails = media.Audio;
                    else if (sender.Source is MediaPlaybackItem item && item.AudioTracks.SelectedIndex is >= 0 and var index &&
                        index < item.AudioTracks.Count)
                        audioDetails = NativePublicMediaSource.DescribeAudio(item.AudioTracks[index].GetEncodingProperties(), 0);
                }
                catch (Exception e) when (e is not OutOfMemoryException) { audioDetails = null; }
            }
            PublishAudio();
            sender.PlaybackSession.PlaybackRate = Definition.Options.PlaybackRate;
            if (Definition.Options.StartPositionMilliseconds is > 0 and var start && sender.PlaybackSession.CanSeek &&
                start < sender.PlaybackSession.NaturalDuration.TotalMilliseconds)
                sender.PlaybackSession.Position = TimeSpan.FromMilliseconds(start);
            Place();
#if ENABLE_WIDGET_VALIDATION
            HadViewportAtOpen = mounted != null;
            if (delayFirstPlacement)
                owner.dispatcher.TryEnqueue(() => { delayFirstPlacement = false; Place(); });
#endif
        });
        private void Ended(MediaPlayer sender, object args) => owner.dispatcher.TryEnqueue(() =>
        {
            if (!closed && !Definition.Options.Loop && Player == sender && owner.Current(this))
                Observe(NativePlaybackState.Ended);
        });
        private void Seeked(object sender, object args)
        {
            StateChanged(sender, args);
            if (Definition.Options.ReportPlayback) owner.dispatcher.TryEnqueue(() =>
            {
                if (closed || lastState is not (NativePlaybackState.Playing or NativePlaybackState.Paused)) return;
                Observe(lastState.Value, seek: true);
            });
        }
        private void Failed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        {
            // Windows' extended error text can include local paths or temporary URLs.
            var message = args.Error switch
            {
                MediaPlayerError.NetworkError => NativePublicMediaSource.ConnectionError,
                MediaPlayerError.DecodingError => "Windows could not decode this media. Try a different file or format.",
                MediaPlayerError.SourceNotSupported => "Windows cannot play this source. Check the format or choose another file.",
                _ => null
            };
            owner.dispatcher.TryEnqueue(() =>
            {
                if (!closed && Player == sender) Fail((transport as NativePublicMediaSource)?.RangeError ?? message);
            });
        }
        private void Fail(string? message = null)
        {
            foreach (var view in views.Keys.ToArray()) view.SessionUnavailable(message ?? "This media could not be played. Choose another file or retry.");
            if (Definition.Options.ReportPlayback && owner.Current(this)) Observe(NativePlaybackState.Failed);
            else owner.Retire(Id);
        }

        // State edges only. Keep one in-flight call and the latest state while
        // the worker is busy. A terminal event takes precedence over late pause.
        private void Observe(NativePlaybackState state, bool seek = false)
        {
            if (!Definition.Options.ReportPlayback || closed || !owner.Current(this) ||
                lastState == NativePlaybackState.Failed || !seek && lastState == state ||
                lastState == NativePlaybackState.Ended && state == NativePlaybackState.Paused) return;
            var playback = Player?.PlaybackSession;
            long position = 0, duration = 0;
            try
            {
                position = Math.Max(0, (long)(playback?.Position.TotalMilliseconds ?? 0));
                duration = Math.Max(0, (long)(playback?.NaturalDuration.TotalMilliseconds ?? 0));
            }
            catch (System.Runtime.InteropServices.COMException) { }
            // Record this before the failed decoder is retired and disconnects
            // its Windows session. Never publish a new, unplayed queue on startup.
            if (state == NativePlaybackState.Failed && (lastState == NativePlaybackState.Paused ||
                lastState == null && Continuing && !Definition.Options.AutoPlay))
                failureContinuation = system != null || RestorePausedControls
                    ? Continuation.PausedWithControls : Continuation.Paused;
            lastState = state;
            pending = new(elementId, Definition.Revision, state, position, duration) { Audio = audioDetails };
            if (!notifying) publication = PublishObservationsAsync();
        }

        private async Task PublishObservationsAsync()
        {
            notifying = true;
            try
            {
                while (!closed && pending is { } observation && owner.Current(this) &&
                       owner.session.GetState(Id)?.LastGood is { } frame)
                {
                    pending = null;
                    var terminal = observation.State is NativePlaybackState.Failed or NativePlaybackState.Ended;
                    var follow = terminal && Resolved?.AllowsAudibleQueue == true && (AudioOnly || !Ready);
                    try
                    {
                        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                        await owner.session.ObserveNativePlaybackAsync(frame, observation, deadline.Token);
                        if (owner.disposed || owner.session.GetState(Id)?.LastGood is not { } current ||
                            !SameRun(Authority, current.Authority)) continue;
                        // During a queue advance the widget may have published a
                        // loading state before the new file finished resolving.
                        // Reconcile the acknowledged result against the newest
                        // same-run authority even if the old viewport retired.
                        if (terminal)
                            await owner.session.RefreshAfterPlaybackAsync(current, deadline.Token);
                        else if (current.Authority == frame.Authority)
                            await owner.session.RefreshAsync(current.Authority, deadline.Token);
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        if (!closed) Diagnostics.FrontendFailureLog.Current.Write("native-player", null, "playback-observation-retired");
                    }
                    finally
                    {
                        // A concurrent invalidation can win the checkpoint race.
                        // Follow only the latest admitted declaration.
                        if (follow) owner.ContinueAudio(this, new(Authority, elementId, Definition.Revision),
                            observation.State == NativePlaybackState.Failed ? failureContinuation : Continuation.Play);
                        if (observation.State == NativePlaybackState.Failed && owner.tracks.GetValueOrDefault(Id) == this)
                            owner.Retire(Id);
                    }
                }
            }
            finally { notifying = false; }
        }

        private void StateChanged(object sender, object args)
        {
            if (Interlocked.Exchange(ref stateQueued, 1) == 0)
                owner.dispatcher.TryEnqueue(PublishAudio);
        }

        private void PublishAudio()
        {
            Interlocked.Exchange(ref stateQueued, 0);
            if (closed || Player == null) return;
            // Native controls and playback-gated drawings belong to each live
            // viewport. Deliver the state edge even when placement suspended
            // its position timer. A hidden surface has no rendering work.
            foreach (var view in views.Keys.ToArray())
                if (view.IsLoaded && view.CurrentPlaybackView) view.NativeControlsChanged?.Invoke(view);
            UpdateSignalDemand();
            TryAnalyze();
            if (Ready && Definition.Options.ReportPlayback)
            {
                if (Player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) Observe(NativePlaybackState.Playing);
                else if (Player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused &&
                    (lastState != null || !Definition.Options.AutoPlay)) Observe(NativePlaybackState.Paused);
            }
            if (Definition.SystemTitle is { } title && owner.Current(this))
                UpdateSystemControls(Player, title);
            var next = !Player.IsMuted && Player.Volume > 0 &&
                Player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
            if (next != audible) { audible = next; owner.report(this, Id, next); }
        }

        private SystemMediaTransportControls? system;
        private bool systemUnavailable;

        // The player already owns an SMTC instance. Only publish that instance
        // after playback begins. Binding a second viewport never creates one.
        private void UpdateSystemControls(MediaPlayer player, string title)
        {
            if (systemUnavailable || !Ready) return;
            try
            {
                var state = player.PlaybackSession.PlaybackState;
                if (system == null)
                {
                    bool restore = RestorePausedControls && state == MediaPlaybackState.Paused &&
                        AudioOnly && Resolved?.AllowsAudibleQueue == true;
                    if (!restore && (state != MediaPlaybackState.Playing || Definition.Options.AutoPlay && player.IsMuted)) return;
                    var controls = system = player.SystemMediaTransportControls;
                    controls.IsPlayEnabled = controls.IsPauseEnabled = true;
#if ENABLE_WIDGET_VALIDATION
                    title += ValidationSuffix;
#endif
                    var updater = controls.DisplayUpdater;
                    updater.Type = AudioOnly ? MediaPlaybackType.Music : MediaPlaybackType.Video;
                    if (AudioOnly) updater.MusicProperties.Title = title;
                    else updater.VideoProperties.Title = title;
                    updater.Update();
                    controls.ButtonPressed += SystemButton;
                    if (player.PlaybackSession.CanSeek)
                        controls.PlaybackPositionChangeRequested += SystemSeek;
                    controls.IsEnabled = true;
                }
                system.PlaybackStatus = state switch
                {
                    MediaPlaybackState.Playing => MediaPlaybackStatus.Playing,
                    MediaPlaybackState.Paused => MediaPlaybackStatus.Paused,
                    MediaPlaybackState.Buffering or MediaPlaybackState.Opening => MediaPlaybackStatus.Changing,
                    _ => MediaPlaybackStatus.Stopped
                };
                var session = player.PlaybackSession;
                if (session.NaturalDuration is { } duration && duration > TimeSpan.Zero && duration != TimeSpan.MaxValue)
                {
                    system.PlaybackRate = session.PlaybackRate;
                    system.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
                    {
                        StartTime = TimeSpan.Zero, MinSeekTime = TimeSpan.Zero, EndTime = duration,
                        MaxSeekTime = duration, Position = TimeSpan.FromTicks(Math.Clamp(session.Position.Ticks, 0, duration.Ticks))
                    });
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                systemUnavailable = true;
                DisconnectSystemControls();
                Diagnostics.FrontendFailureLog.Current.Write("native-player", null, "system-controls-unavailable");
            }
        }

        private void SystemButton(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
        {
            var button = args.Button;
            owner.dispatcher.TryEnqueue(() =>
            {
                if (closed || system != sender || !owner.Current(this) || Player is not { } player) return;
                try
                {
                    // Directional requests are idempotent, including delayed repeats.
                    if (button == SystemMediaTransportControlsButton.Pause) player.Pause();
                    else if (button == SystemMediaTransportControlsButton.Play) player.Play();
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                { Diagnostics.FrontendFailureLog.Current.Write("native-player", null, "system-command-unavailable"); }
            });
        }

        private void SystemSeek(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
        {
            var requested = args.RequestedPlaybackPosition;
            owner.dispatcher.TryEnqueue(() =>
            {
                if (closed || sender != system || !owner.Current(this) || Player == null) return;
                try
                {
                    var session = Player.PlaybackSession;
                    if (session.CanSeek && session.NaturalDuration > TimeSpan.Zero && session.NaturalDuration != TimeSpan.MaxValue)
                        session.Position = TimeSpan.FromTicks(Math.Clamp(requested.Ticks, 0, session.NaturalDuration.Ticks));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                { Diagnostics.FrontendFailureLog.Current.Write("native-player", null, "system-seek-unavailable"); }
            });
        }

        private void DisconnectSystemControls()
        {
            if (system is not { } controls) return;
            system = null;
            try
            {
                controls.ButtonPressed -= SystemButton;
                controls.PlaybackPositionChangeRequested -= SystemSeek;
                controls.IsEnabled = false;
                controls.PlaybackStatus = MediaPlaybackStatus.Closed;
                controls.DisplayUpdater.ClearAll();
                controls.DisplayUpdater.Update();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            { Diagnostics.FrontendFailureLog.Current.Write("native-player", null, "system-controls-closed"); }
        }

        internal async Task CloseAsync()
        {
            closed = true;
            CloseSignals();
            ReleaseAnalysis();
            DisconnectSystemControls();
            lifetime.Cancel();
            foreach (var view in views.Keys.ToArray()) view.RetireTrack(this);
            views.Clear();
            mounted = null;
            if (audible) owner.report(this, Id, false);
            var player = Player;
            Player = null;
            try
            {
                if (player == null) return;
                player.MediaOpened -= Opened;
                player.MediaFailed -= Failed;
                if (Definition.Options.ReportPlayback) player.MediaEnded -= Ended;
                player.PlaybackSession.PlaybackStateChanged -= StateChanged;
                player.PlaybackSession.SeekCompleted -= Seeked;
                player.PlaybackSession.PlaybackRateChanged -= StateChanged;
                player.PlaybackSession.NaturalDurationChanged -= StateChanged;
                player.VolumeChanged -= StateChanged;
                player.IsMutedChanged -= StateChanged;
                player.Source = null;
            }
            finally
            {
                MediaPlayerView.ReturnPlayer();
                try { player?.Dispose(); }
                finally
                {
                    try
                    {
                        await opening;
                        if (transport != null) await transport.DisposeAsync();
                        else source?.Dispose();
                    }
                    finally { selectedFile?.Dispose(); lifetime.Dispose(); }
                }
            }
        }
    }
}
