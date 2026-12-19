using Microsoft.UI.Dispatching;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using PresentationSession = WidgetRail.WidgetPresentationSession.WidgetPresentationSession;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

// The shell owns decoders. A presenter borrows a player while loaded and
// never owns the source. Snapshot sequence and XamlRoot are not track IDs.
internal sealed class NativePlaybackOwner : IAsyncDisposable
{
    private readonly PresentationSession session;
    private readonly DispatcherQueue dispatcher;
    private readonly Action<object, string, bool> report;
    private readonly Func<string, Shell.MediaAudioPreference?> preference;
    private string[] activeIds = [];
    private readonly Dictionary<string, Track> tracks = [];
    private readonly HashSet<Task> closing = [];
    private bool disposed;
    private string? foreground;

    internal NativePlaybackOwner(PresentationSession session, DispatcherQueue dispatcher, Action<object, string, bool> report,
        Func<string, Shell.MediaAudioPreference?> preference)
    {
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
        session.PresentationChanged -= Changed;
        session.CatalogChanged -= CatalogChanged;
        foreach (var key in tracks.Keys.ToArray()) Retire(key);
        await Task.WhenAll(closing);
        closing.Clear();
    }

    internal sealed class Track(NativePlaybackOwner owner, WidgetPresentationAuthority authority, MediaPlayerDefinition definition)
    {
        internal string Id => Authority.WidgetId;
        internal WidgetPresentationAuthority Authority { get; } = authority;
        internal MediaPlayerDefinition Definition { get; } = definition;
        private readonly CancellationTokenSource lifetime = new();
        private readonly Dictionary<MediaPlayerView, bool> views = [];
        private MediaPlayerView? mounted;
        private MediaSource? source;
        private IAsyncDisposable? transport;
        private Task opening = Task.CompletedTask;
        private bool closed, audible;
        private int stateQueued;
        internal MediaPlayer? Player { get; private set; }
        internal HostMediaPlayerSource? Resolved { get; private set; }
        internal bool Ready { get; private set; }
        internal bool AcceptsCommand => !closed && owner.Current(this);
        internal bool AudioOnly => Ready && Player?.PlaybackSession is { NaturalVideoWidth: 0, NaturalVideoHeight: 0 };
#if ENABLE_WIDGET_VALIDATION
        internal static readonly string ValidationSuffix = Environment.GetCommandLineArgs().Contains("--native-player-system")
            ? " " + Guid.NewGuid().ToString("N") : "";
        internal MediaPlayerView? Mounted => mounted;
        internal int ViewCount => views.Count;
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
            if (mounted != selected)
            {
                mounted?.Mount(null);
                mounted = selected;
            }
            foreach (var view in views.Keys.ToArray()) view.PresentTrack(this, mounted == view);
        }

        internal void Start(WidgetPresentationFrame frame, string element) => opening = OpenAsync(frame, element);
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
                if (Definition.Source.IsPublicMedia)
                {
                    if (uri != new Uri(Definition.Source.Location!)) throw new InvalidDataException();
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
                else if (uri.IsFile) source = MediaSource.CreateFromUri(uri);
                else throw new InvalidDataException();
                if (closed || !owner.Current(this)) return;
                var options = Definition.Options;
                var saved = owner.preference(Id);
                Player = new MediaPlayer { AutoPlay = false, IsLoopingEnabled = options.Loop,
                    IsMuted = options.AutoPlay || (saved?.Muted ?? options.Muted), Volume = saved?.Volume ?? options.Volume };
                // No synthetic or duplicate system session for a second viewport.
                Player.CommandManager.IsEnabled = false;
                Player.SystemMediaTransportControls.IsEnabled = false;
                Player.MediaOpened += Opened;
                Player.MediaFailed += Failed;
                Player.PlaybackSession.PlaybackStateChanged += StateChanged;
                Player.PlaybackSession.SeekCompleted += StateChanged;
                Player.PlaybackSession.PlaybackRateChanged += StateChanged;
                Player.PlaybackSession.NaturalDurationChanged += StateChanged;
                Player.VolumeChanged += StateChanged;
                Player.IsMutedChanged += StateChanged;
                Player.Source = source;
            }
            catch (OperationCanceledException) when (closed) { }
            catch (Exception e) when (e is not OutOfMemoryException) { if (!closed) Fail(); }
        }

        private void Opened(MediaPlayer sender, object args) => owner.dispatcher.TryEnqueue(() =>
        {
            if (closed || !owner.Current(this)) return;
            Ready = true;
            PublishAudio();
            sender.PlaybackSession.PlaybackRate = Definition.Options.PlaybackRate;
            Place();
            if (Definition.Options.AutoPlay && mounted != null) sender.Play();
        });
        private void Failed(MediaPlayer sender, MediaPlayerFailedEventArgs args) =>
            owner.dispatcher.TryEnqueue(() => { if (!closed) Fail(); });
        private void Fail()
        {
            foreach (var view in views.Keys.ToArray()) view.SessionUnavailable("This media could not be played. Choose another file or retry.");
            owner.Retire(Id);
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
                    if (state != MediaPlaybackState.Playing || Definition.Options.AutoPlay && player.IsMuted) return;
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

        private void DisconnectSystemControls()
        {
            if (system is not { } controls) return;
            system = null;
            try
            {
                controls.ButtonPressed -= SystemButton;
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
                player.PlaybackSession.PlaybackStateChanged -= StateChanged;
                player.PlaybackSession.SeekCompleted -= StateChanged;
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
                    finally { lifetime.Dispose(); }
                }
            }
        }
    }
}
