using System.Text.Json.Nodes;
using System.Diagnostics;
using WidgetRail.WidgetProtocol;
using WidgetRail.Samples.Shared;
using System.Text.Json;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public enum MusicFailure
{
    PlayerDisconnected, PlayerMessageInvalid, PlayerOverflow, HelperDisconnected,
    StreamUnavailable, StreamResolutionFailed, PlayerLoadFailed,
    MediaNetwork, MediaDecode, MediaUnsupported, MediaPlaybackDenied
}

public sealed partial class MusicService : IMusicService
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _initialization = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly string _directory;
    private readonly Action<MusicFailure>? _reportFailure;
    private readonly PlaybackVolumePreference _volumePreference;
    private double _preferredVolume;
    private long _volumeRevision;
    private IMusicProcess? _backend;
    private IMusicProcess? _player;
    private bool _analysisAvailable;
    private readonly Func<string, IEnumerable<string>, IMusicProcess> _startProcess;
    private bool _streamRetried;
    private bool _recoveryStopped;
    private int _consecutiveSkips;
    private long _recoveringGeneration = -1;
    private readonly Func<CancellationToken, Task<IMusicProcess>> _openPlayer;
    private MusicState _state = MusicState.Empty;
    private MusicItem[] _originalQueue = [];
    private CancellationTokenSource? _selection;
    private long _generation;
    private long _playerGeneration;
    private long _queueRevision;
    private long? _queueResumeGeneration;
    public MusicState State { get { lock (_gate) return _state; } }
    public event Action? Changed;

    public MusicService(string directory, double initialVolume = .5, string? volumePreferencePath = null,
        WidgetRail.WidgetSdk.WidgetWebSessionService? webSessions = null, Action<MusicFailure>? reportFailure = null)
        : this(directory, initialVolume, (executable, arguments) => new JsonProcess(executable, arguments),
            token => webSessions is null ? Task.FromException<IMusicProcess>(new IOException("Hosted playback is unavailable.")) : WebSessionPlayer.OpenAsync(webSessions, token), volumePreferencePath, reportFailure) { }

    internal MusicService(string directory, double initialVolume, Func<string, IEnumerable<string>, IMusicProcess> startProcess, Func<CancellationToken, Task<IMusicProcess>> openPlayer, string? volumePreferencePath = null, Action<MusicFailure>? reportFailure = null)
    {
        _reportFailure = reportFailure;
        if (!double.IsFinite(initialVolume) || initialVolume is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(initialVolume));
        _directory = Path.GetFullPath(directory);
        _startProcess = startProcess;
        _openPlayer = openPlayer;
        _volumePreference = new(volumePreferencePath);
        _preferredVolume = _volumePreference.Read(initialVolume);
        _state = MusicState.Empty with { Player = new(Volume: _preferredVolume) };
    }

    public async Task InitializeAsync(CancellationToken token)
    {
        await _initialization.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_backend is not null) return;
            // Installed packages are sealed. Late provider imports must never write
            // bytecode beside the bundled modules (-I ignores Python env settings).
            var backend = _startProcess(Path.Combine(_directory, "python", "python.exe"),
                ["-I", "-B", "-u", Path.Combine(_directory, "service", "service.py")]);
            try
            {
                var result = await backend.CallAsync("status", new JsonObject { ["restorePlayback"] = true }, token).ConfigureAwait(false);
                backend.Event += OnBackendEvent;
                _backend = backend;
                lock (_gate)
                {
                    _providerAccountGeneration = result.TryGetProperty("accountGeneration", out var account) ? account.GetInt64() : 0;
                    _state = _state with { Connected = result.GetProperty("connected").GetBoolean() };
                    _checkpointEnabled = result.TryGetProperty("playback", out var saved);
                    if (_checkpointEnabled) RestorePlaybackLocked(saved);
                }
                PlaybackChanged();
            }
            catch { await backend.DisposeAsync().ConfigureAwait(false); throw; }
        }
        finally { _initialization.Release(); }
    }

    public async Task<string> SignInAsync(CancellationToken token)
    {
        await InitializeAsync(token).ConfigureAwait(false);
        ResetSongLikes();
        System.Text.Json.JsonElement result;
        try { result = await _backend!.CallAsync("signin", null, token).ConfigureAwait(false); }
        catch { lock (_gate) _ratingAccountChanging = false; throw; }
        long generation;
        lock (_gate)
        {
            ++_ratingEpoch;
            _ratingAccountChanging = false;
            _providerAccountGeneration = result.TryGetProperty("accountGeneration", out var account) ? account.GetInt64() : 0;
            _selection?.Cancel();
            generation = ++_generation;
            ClearPlaybackLocked(connected: true);
        }
        if (_player is not null)
        {
            try { await _player.CallAsync("stop", new JsonObject { ["generation"] = generation }, token).ConfigureAwait(false); }
            catch (IOException) { /* A retired player cannot invalidate the new account. */ }
        }
        PlaybackChanged();
        return "Connected to YouTube Music";
    }

    public async Task DisconnectAsync(CancellationToken token)
    {
        ResetSongLikes();
        long epoch, generation;
        lock (_gate) { epoch = _ratingEpoch; _selection?.Cancel(); generation = ++_generation; }
        JsonElement result;
        try
        {
            // Retire delayed loads in the player as well as in the service.
            if (_player is not null) await _player.CallAsync("stop", new JsonObject { ["generation"] = generation }, token).ConfigureAwait(false);
            await InitializeAsync(token).ConfigureAwait(false);
            result = await _backend!.CallAsync("disconnect", null, token).ConfigureAwait(false);
        }
        catch
        {
            lock (_gate) if (_ratingEpoch == epoch) _ratingAccountChanging = false;
            throw;
        }
        lock (_gate)
        {
            _providerAccountGeneration = result.TryGetProperty("accountGeneration", out var account) ? account.GetInt64() : 0;
            _ratingAccountChanging = false;
            ClearPlaybackLocked(connected: false);
        }
        PlaybackChanged();
    }

    private void ClearPlaybackLocked(bool connected)
    {
        _state = MusicState.Empty with { Connected = connected, Player = new(Volume: _preferredVolume), RatingGeneration = _ratingEpoch };
        _originalQueue = [];
        _lastCheckpoint = null;
        _restoredSession = null;
        _queueResumeGeneration = null;
        _recoveryStopped = false;
        ++_queueRevision;
    }

    public async Task CancelSignInAsync(CancellationToken token)
    {
        if (_backend is not null)
            await _backend.CallAsync("cancel_signin", null, token).ConfigureAwait(false);
    }

    public async Task<MusicPage> BrowseAsync(string kind, string value, CancellationToken token)
    {
        await InitializeAsync(token).ConfigureAwait(false);
        long epoch;
        lock (_gate) epoch = _ratingEpoch;
        var result = await _backend!.CallAsync("browse", new JsonObject { ["kind"] = kind, ["value"] = value }, token).ConfigureAwait(false);
        var page = result.Deserialize(MusicWireJson.Default.MusicPage) ?? throw new IOException("The music page is unavailable.");
        var changed = false;
        lock (_gate)
            if (epoch == _ratingEpoch && _state.Connected && !_ratingAccountChanging)
            {
                var ratings = new Dictionary<string, bool?>(_state.SongLikes, StringComparer.Ordinal);
                foreach (var item in page.Items.Where(item => item.Kind == "song" && item.Liked is not null))
                    if (!ratings.ContainsKey(item.Id))
                    {
                        if (ratings.Count >= 1024) ratings.Remove(ratings.Keys.First());
                        ratings.Add(item.Id, item.Liked);
                        changed = true;
                    }
                if (changed) _state = _state with { SongLikes = ratings };
            }
        if (changed) PlaybackChanged();
        return page;
    }

    public Task SelectQueueItemAsync(IReadOnlyList<MusicItem> expectedQueue, int index, CancellationToken token) =>
        SelectAsync(token, row: (expectedQueue, index));

    public async Task RadioAsync(MusicItem song, CancellationToken token)
    {
        await InitializeAsync(token).ConfigureAwait(false);
        long account;
        lock (_gate) account = _ratingEpoch;
        var radio = await BrowseAsync("radio", song.Id, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (radio.Items.Count == 0) throw new IOException("No radio tracks were returned for this song.");
        await PlayAsync(radio.Items, 0, token, account).ConfigureAwait(false);
    }

    public Task PlayAsync(IReadOnlyList<MusicItem> tracks, int index, CancellationToken token) => PlayAsync(tracks, index, token, null);

    private async Task PlayAsync(IReadOnlyList<MusicItem> tracks, int index, CancellationToken token, long? expectedAccount)
    {
        if (tracks.Count is < 1 or > 500 || index < 0 || index >= tracks.Count || tracks.Any(t => t.Kind != "song"))
            throw new ArgumentException("Select a song from a valid queue.");
        lock (_gate)
        {
            RequireQueueAccount(expectedAccount, token);
            // A queue entry is an occurrence, even when callers repeat the same object.
            _originalQueue = tracks.Select(track => track with { }).ToArray();
            var queue = _state.Shuffle ? MusicQueue.Shuffled(_originalQueue, index, Random.Shared) : _originalQueue;
            _state = _state with { Queue = queue, Index = index };
            ++_queueRevision;
        }
        await SelectAsync(token).ConfigureAwait(false);
    }

    public async Task RemoveQueueItemAsync(IReadOnlyList<MusicItem> expectedQueue, int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool removedCurrent, resume;
        string? replacement = null;
        CancellationToken selectionToken = default;
        long generation;
        lock (_gate)
        {
            if (_ratingAccountChanging || _closing || !ReferenceEquals(_state.Queue, expectedQueue) || index < 0 || index >= expectedQueue.Count) return;
            var removedNext = _state.Current is not null && index == Destination("next");
            var removal = MusicQueue.Remove(_state, _originalQueue, index);
            removedCurrent = removal.CurrentRemoved;
            resume = removedCurrent && (_state.Player.Playing || _state.Player.Buffering) && removal.State.Current is not null;
            _originalQueue = removal.OriginalQueue;
            _state = removal.State;
            ++_queueRevision;
            if (removedCurrent)
            {
                if (_state.Current is null) _restoredSession = null;
                _selection?.Cancel();
                ++_generation;
                _playerGeneration = _generation;
                _consecutiveSkips = 0;
                _recoveryStopped = true;
                _state = _state with { Player = new(_state.Current?.Id ?? "", Buffering: resume, Volume: _preferredVolume), PlaybackNotice = null };
            }
            else if (removedNext && _selection is { IsCancellationRequested: false } selection && _backend is not null)
            {
                var next = Destination("next");
                if (next >= 0 && next != _state.Index && _state.Queue[next].Id != expectedQueue[index].Id)
                {
                    replacement = _state.Queue[next].Id;
                    selectionToken = selection.Token;
                }
            }
            generation = _generation;
            if (removedCurrent) _queueResumeGeneration = resume ? generation : null;
        }
        PlaybackChanged();
        if (!removedCurrent)
        {
            if (replacement is not null) _ = PrefetchAsync(replacement, selectionToken);
            return;
        }
        // A late stop cannot silence a newer selection. The player advances its
        // generation even when empty, rejecting delayed loads from the removed song.
        if (_player is not null) await _player.CallAsync("stop", new JsonObject { ["generation"] = generation }, _lifetime.Token).ConfigureAwait(false);
        if (resume) await SelectAsync(_lifetime.Token, generation).ConfigureAwait(false);
    }

    public async Task<PlayNextResult> PlayNextAsync(MusicItem item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await InitializeAsync(token).ConfigureAwait(false);
        long account;
        lock (_gate) account = _ratingEpoch;
        IReadOnlyList<MusicItem> tracks;
        if (item.Kind is "playlist" or "album")
        {
            var page = await BrowseAsync(item.Kind, item.Id, token).ConfigureAwait(false);
            tracks = page.Items.Where(track => track.Kind == "song").ToArray();
            if (tracks.Count == 0) throw new IOException($"This {item.Kind} has no playable songs.");
        }
        else if (item.Kind == "song") tracks = [item];
        else throw new ArgumentException("Select a song, playlist or album.", nameof(item));

        bool startPlayback;
        MusicQueueAddition addition;
        string nextId;
        lock (_gate)
        {
            RequireQueueAccount(account, token);
            startPlayback = _state.Current is null;
            addition = MusicQueue.AddNext(_state, _originalQueue, tracks);
            _originalQueue = addition.OriginalQueue;
            _state = addition.State;
            ++_queueRevision;
            nextId = _state.Queue[startPlayback ? 0 : _state.Index + 1].Id;
        }
        if (startPlayback) await SelectAsync(token).ConfigureAwait(false);
        else
        {
            PlaybackChanged();
            if (_backend is not null) await PrefetchAsync(nextId, token).ConfigureAwait(false);
        }
        return addition.Result;
    }

    // Account transitions and queue publication share the same lock. Checking at
    // the mutation boundary also covers a disconnect after browse has completed.
    private void RequireQueueAccount(long? expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((expected.HasValue && expected != _ratingEpoch) || _ratingAccountChanging || _closing || _lifetime.IsCancellationRequested)
            throw new OperationCanceledException("The music account changed while loading songs.", token);
    }

    private async Task EnsurePlayerAsync(CancellationToken token)
    {
        await _initialization.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_player is null)
            {
                var player = await _openPlayer(token).ConfigureAwait(false);
                player.Event += OnPlayerEvent;
                try
                {
                    // Explicit handshake avoids losing a ready event before the subscriber is attached.
                    var ready = await player.CallAsync("ready", null, token).ConfigureAwait(false);
                    // Installed packages have a content-bound browser origin. Register
                    // the actual page once before loading even a prefetched stream.
                    _analysisAvailable = false;
                    if (ready.ValueKind == JsonValueKind.Object && ready.TryGetProperty("origin", out var origin) &&
                        origin.ValueKind == JsonValueKind.String && origin.GetString() is { Length: > 0 and <= 128 } value)
                    {
                        try
                        {
                            var reply = await _backend!.CallAsync("player_origin", new JsonObject { ["origin"] = value }, token).ConfigureAwait(false);
                            _analysisAvailable = reply.ValueKind == JsonValueKind.Object &&
                                reply.TryGetProperty("accepted", out var accepted) && accepted.ValueKind == JsonValueKind.True;
                        }
                        catch (IOException) { /* Playback remains available without analysis. */ }
                    }
                    _player = player;
                }
                catch
                {
                    player.Event -= OnPlayerEvent;
                    await player.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
        }
        finally { _initialization.Release(); }
    }

    private int Destination(string command) => command == "previous" ? Math.Max(0, _state.Index - 1) :
        MusicQueue.Next(_state.Queue.Count, _state.Index, _state.Repeat, ended: command == "ended");

    private async Task<bool> SelectAsync(CancellationToken token, long? expectedGeneration = null, bool refresh = false,
        string? step = null, TrayActionOffer? expectedOffer = null, bool resume = false,
        (IReadOnlyList<MusicItem> Queue, int Index)? row = null)
    {
        MusicItem current;
        double position;
        long generation;
        CancellationTokenSource selection;
        CancellationToken selectionToken;
        lock (_gate)
        {
            if (_ratingAccountChanging || _closing || (expectedGeneration is { } expected && expected != _generation)) return false;
            token.ThrowIfCancellationRequested();
            // Validate the displayed tray target and advance the queue in the same critical section.
            if (expectedOffer is not null && OfferLocked(step ?? "play-pause") != expectedOffer) return false;
            // A disconnect may be waiting for the player to stop with the old
            // queue still visible. Validate and capture the occurrence under
            // the same lock that starts the new player generation.
            if (row is { } selected)
            {
                if (!ReferenceEquals(_state.Queue, selected.Queue) ||
                    (uint)selected.Index >= _state.Queue.Count) return false;
                _state = _state with { Index = selected.Index };
            }
            else if (step is not null)
            {
                var index = Destination(step);
                if ((uint)index >= _state.Queue.Count) return false;
                _state = _state with { Index = index };
            }
            if (_state.Current is not { } item) return false;
            if (expectedGeneration is null)
            {
                _consecutiveSkips = 0;
                _state = _state with { PlaybackNotice = null };
            }
            _streamRetried = refresh;
            _recoveryStopped = false;
            current = item;
            _selection?.Cancel();
            _selection?.Dispose();
            selection = _selection = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            selectionToken = selection.Token;
            generation = ++_generation;
            _queueResumeGeneration = null;
            var keepPosition = (resume || refresh) && _state.Player.TrackId == current.Id;
            position = keepPosition ? _state.Player.Position : 0;
            _restoredSession = null;
            _state = _state with { Player = new(current.Id, Buffering: true, Position: position,
                Duration: keepPosition ? _state.Player.Duration : 0, Volume: _state.Player.Volume) };
        }
        PlaybackChanged();
        var failure = MusicFailure.StreamResolutionFailed;
        try
        {
            await InitializeAsync(selectionToken).ConfigureAwait(false);
            // Starting WebView2 and resolving the stream do not depend on each
            // other. Observe both tasks before admitting this generation's load.
            var playerReady = EnsurePlayerAsync(selectionToken);
            var streamReady = _backend!.CallAsync("resolve", new JsonObject { ["videoId"] = current.Id, ["refresh"] = refresh }, selectionToken);
            try { await Task.WhenAll(playerReady, streamReady).ConfigureAwait(false); }
            catch when (playerReady.IsFaulted)
            {
                failure = MusicFailure.PlayerLoadFailed;
                throw;
            }
            var stream = await streamReady.ConfigureAwait(false);
            selectionToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (generation != _generation) return false;
                _playerGeneration = generation;
            }
            // Generation travels to the player; stale audio events cannot replace the selected song.
            failure = MusicFailure.PlayerLoadFailed;
            await _player!.CallAsync("load", new JsonObject
            {
                ["url"] = stream.GetProperty("url").GetString(),
                ["generation"] = generation,
                ["trackId"] = current.Id,
                ["analyze"] = _analysisAvailable,
                ["title"] = current.Title,
                ["artist"] = current.Subtitle,
                ["artwork"] = current.Artwork,
                ["volume"] = State.Player.Volume,
                ["position"] = position
            }, selectionToken).ConfigureAwait(false);
            var next = State;
            if (next.Index + 1 < next.Queue.Count)
                _ = PrefetchAsync(next.Queue[next.Index + 1].Id, selectionToken);
        }
        catch (OperationCanceledException) when (selection.IsCancellationRequested) { return false; }
        catch (MusicStreamUnavailableException)
        {
            await RecoverPlaybackAsync(generation, "unsupported", resolutionFailed: true).ConfigureAwait(false);
            return false;
        }
        catch
        {
            if (!selection.IsCancellationRequested) _reportFailure?.Invoke(failure);
            lock (_gate)
                if (_generation == generation)
                {
                    _recoveryStopped = true;
                    _state = _state with { Player = _state.Player with { Buffering = false, Playing = false,
                        Error = "Playback could not start. Retry the song or reconnect in Setup." }, PlaybackNotice = null };
                }
            PlaybackChanged();
            throw;
        }
        return true;
    }

    private async Task PrefetchAsync(string id, CancellationToken token)
    {
        try { await _backend!.CallAsync("prefetch", new JsonObject { ["videoId"] = id }, token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException) { }
    }

    private void OnBackendEvent(JsonElement value)
    {
        if (!_lifetime.IsCancellationRequested && value.TryGetProperty("event", out var type) &&
            type.ValueKind == JsonValueKind.String && type.GetString() == "failed")
            _reportFailure?.Invoke(MusicFailure.HelperDisconnected);
    }

    private void OnPlayerEvent(JsonElement value)
    {
        var kind = value.GetProperty("event").GetString();
        if (kind == "failed")
        {
            if (_lifetime.IsCancellationRequested) return;
            _reportFailure?.Invoke(value.TryGetProperty("reason", out var reason) ? reason.GetString() switch
            {
                "overflow" => MusicFailure.PlayerOverflow,
                "invalid" => MusicFailure.PlayerMessageInvalid,
                _ => MusicFailure.PlayerDisconnected,
            } : MusicFailure.PlayerDisconnected);
            lock (_gate) _state = _state with { Player = _state.Player with { Playing = false, Buffering = false,
                Error = "The audio player stopped. Restart the widget in Settings → Widgets." } };
            PlaybackChanged();
            return;
        }
        if (!value.TryGetProperty("generation", out var generation)) return;
        if (kind == "command")
        {
            lock (_gate)
            {
                // Playback state is generation-bound. User transport controls
                // belong to the still-current player even after a canceled load.
                if (generation.GetInt64() != _playerGeneration) return;
            }
            _ = HandlePlayerCommandAsync(value.GetProperty("command").GetString() ?? "");
            return;
        }
        lock (_gate)
        {
            if (generation.GetInt64() != _generation) return;
            if (kind == "state")
            {
                var observed = value.GetProperty("state").Deserialize(MusicWireJson.Default.PlayerState) ?? _state.Player;
                // A newly created audio element reports zero before metadata arrives.
                // Keep the bookmark through that transient state and a URL retry.
                if (_state.Player is { Position: > 0, Duration: > 0 } prior && observed.TrackId == prior.TrackId &&
                    observed.Duration == 0 && observed.Position == 0 && !observed.Playing)
                    observed = observed with { Position = prior.Position, Duration = prior.Duration };
                _state = _state with { Player = observed with { Volume = _preferredVolume } };
                if (_state.Player.Playing && !_state.Player.Buffering && _state.Player.Duration > 0)
                {
                    _consecutiveSkips = 0;
                    if (_state.PlaybackNotice == "Refreshing the audio stream…") _state = _state with { PlaybackNotice = null };
                }
            }
        }
        PlaybackChanged();
        if (kind == "playback-failed") _ = RecoverPlaybackAsync(generation.GetInt64(), value.GetProperty("reason").GetString());
        else if (kind == "ended") _ = HandlePlayerCommandAsync("ended");
    }

    private async Task RecoverPlaybackAsync(long generation, string? reason, bool resolutionFailed = false)
    {
        bool refresh;
        lock (_gate)
        {
            if (generation != _generation || _recoveringGeneration == generation || _lifetime.IsCancellationRequested) return;
            _recoveringGeneration = generation;
            if (reason is not ("network" or "decode" or "unsupported"))
            {
                _recoveryStopped = true;
                _state = _state with { PlaybackNotice = "Playback needs your attention. Select Play to retry.",
                    Player = _state.Player with { Playing = false, Buffering = false, Error = null } };
                refresh = false;
            }
            else if (!_streamRetried)
            {
                refresh = true;
                _state = _state with { PlaybackNotice = "Refreshing the audio stream…" };
            }
            else
            {
                refresh = false;
                // Never wrap or repeat a failed song, even with Repeat One/All.
                // Stop after three consecutive failures to avoid draining a queue
                // during a provider outage. Explicit selection starts a new attempt.
                var next = _state.Index + 1;
                _recoveryStopped = ++_consecutiveSkips >= 3 || next >= _state.Queue.Count;
                _state = _state with
                {
                    Index = _recoveryStopped ? _state.Index : next,
                    PlaybackNotice = _recoveryStopped ? "Playback stopped: songs are unavailable. Select another song or Play to retry." :
                        $"Skipped “{_state.Current?.Title}”: audio unavailable.",
                    Player = _state.Player with { Playing = false, Buffering = false, Error = null },
                };
            }
            if (_recoveryStopped) ++_generation; // Reject remaining failed-element events.
        }
        _reportFailure?.Invoke(resolutionFailed ? MusicFailure.StreamUnavailable : reason switch
        {
            "network" => MusicFailure.MediaNetwork,
            "decode" => MusicFailure.MediaDecode,
            "unsupported" => MusicFailure.MediaUnsupported,
            _ => MusicFailure.MediaPlaybackDenied,
        });
        PlaybackChanged();
        try { await SelectAsync(_lifetime.Token, generation, refresh).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            // SelectAsync has already published a bounded status; no unobserved task.
        }
    }

    private async Task HandlePlayerCommandAsync(string command)
    {
        try { await CommandAsync(command, null, _lifetime.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException) { }
    }

    public async Task CommandAsync(string command, double? value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Account withdrawal cancels the active stream but can leave its
        // controls visible while the web player acknowledges Stop.
        lock (_gate) if (_ratingAccountChanging || _closing) return;
        if (command == "volume")
        {
            if (value is not { } requested || !double.IsFinite(requested)) return;
            value = Math.Clamp(requested, 0, 1);
            lock (_gate)
            {
                ++_volumeRevision;
                _preferredVolume = value.Value;
                _state = _state with { Player = _state.Player with { Volume = _preferredVolume } };
                _volumePreference.Set(_preferredVolume);
            }
            PlaybackChanged();
        }
        var canceledPendingPlayback = false;
        bool retry, resume, seekRestored;
        lock (_gate)
        {
            if ((_state.Player.Buffering || _queueResumeGeneration == _generation) && command is "pause" or "toggle")
            {
                _selection?.Cancel();
                ++_generation;
                _queueResumeGeneration = null;
                _recoveryStopped = true;
                _state = _state with { Player = _state.Player with { Playing = false, Buffering = false }, PlaybackNotice = null };
                command = "pause";
                canceledPendingPlayback = true;
            }
            resume = _restoredSession is not null;
            seekRestored = resume && command == "seek";
            if (seekRestored && value is { } seconds && double.IsFinite(seconds))
                _state = _state with { Player = _state.Player with { Position = Math.Clamp(seconds, 0, _state.Player.Duration) } };
            retry = (resume || _recoveryStopped) && command is "play" or "toggle";
        }
        if (canceledPendingPlayback || seekRestored) PlaybackChanged();
        if (retry) { await SelectAsync(token, resume: resume).ConfigureAwait(false); return; }
        if (command is "next" or "previous" or "ended")
        {
            await SelectAsync(token, step: command).ConfigureAwait(false);
        }
        else if (command is "shuffle" or "repeat")
        {
            lock (_gate)
            {
                if (command == "repeat") _state = _state with { Repeat = _state.Repeat switch { "off" => "all", "all" => "one", _ => "off" } };
                else
                {
                    var enabled = !_state.Shuffle;
                    var queue = enabled ? MusicQueue.Shuffled(_state.Queue, _state.Index, Random.Shared) : _originalQueue;
                    var current = _state.Current;
                    ++_queueRevision;
                    _state = _state with { Shuffle = enabled, Queue = queue,
                        Index = enabled ? _state.Index : Array.FindIndex(queue, item => ReferenceEquals(item, current)) };
                }
            }
            PlaybackChanged();
        }
        else if (_player is not null && command is "toggle" or "play" or "pause" or "seek" or "volume")
        {
            if (value is { } number && !double.IsFinite(number)) return;
            await _player.CallAsync(command, new JsonObject { ["value"] = value }, token).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? writer;
        lock (_gate)
        {
            ScheduleCheckpointLocked(flush: true);
            _closing = true;
            writer = _checkpointWriter;
        }
        _lifetime.Cancel();
        await _volumePreference.DisposeAsync().ConfigureAwait(false);
        if (writer is not null) await writer.ConfigureAwait(false);
        lock (_gate) _selection?.Cancel();
        if (_player is not null)
        {
            _player.Event -= OnPlayerEvent;
            await _player.DisposeAsync().ConfigureAwait(false);
        }
        if (_backend is not null)
        {
            _backend.Event -= OnBackendEvent;
            await _backend.DisposeAsync().ConfigureAwait(false);
        }
        _selection?.Dispose();
        _lifetime.Dispose();
    }

}
