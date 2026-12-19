using System.Text.Json.Nodes;
using WidgetRail.WidgetProtocol;
using System.Text.Json.Serialization;
using System.Diagnostics;
using WidgetRail.Samples.SpotifyWidget;
using WidgetRail.SpotifyPlayback;
using SpotifyLocalPlaybackState =
    WidgetRail.Samples.SpotifyWidget.SpotifyLocalPlaybackState;

namespace WidgetRail.WindowsSpotifyProvider;

internal sealed record SpotifyLocalPlaybackStartResult(
    string SpotifyDeviceId,
    SpotifyLocalPlaybackSummary Summary);

/// <summary>
/// Owns the isolated Web Playback SDK process. OAuth material and the SDK's
/// real Spotify Connect device identifier never leave this trusted assembly.
/// </summary>
internal sealed class SpotifyLocalPlaybackManager : IAsyncDisposable
{
    internal const string PublicDeviceId = "wrail-local-playback";
    internal const string DeviceName = "WidgetRail";

    private static readonly IReadOnlyCollection<string> RequiredScopes =
    [
        WindowsSpotifyPlatformBackend.StreamingScope,
        WindowsSpotifyPlatformBackend.UserReadEmailScope,
        WindowsSpotifyPlatformBackend.UserReadPrivateScope,
    ];
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(35);

    private readonly Func<bool> _hostAvailable;
    private readonly Func<ISpotifyPlaybackHostClient> _clientFactory;
    private readonly Func<SpotifyIntegrationIdentity, IReadOnlyCollection<string>,
        CancellationToken, Task<TrustedHostSpotifyAccessToken>> _tokenProvider;
    private readonly ISpotifyRuntimeDiagnostics _runtimeDiagnostics;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateGate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private ISpotifyPlaybackHostClient? _client;
    private SpotifyIntegrationIdentity? _owner;
    private SpotifyLocalPlaybackState _state;
    private string? _spotifyDeviceId;
    private bool _routingEligible;
    private SpotifyLocalTransportObservation? _transportObservation;
    private long _observationRevision;
    internal event EventHandler? TransportChanged;
    private long _routingDecisionGeneration;
    private readonly WidgetRail.Samples.Shared.PlaybackVolumePreference _volumePreference;
    private int _volumePercent;
    private bool _mutedByMixer;
    private string? _message;
    private TaskCompletionSource<string>? _ready;
    private long _startTimestamp;
    private int _disposed;

    internal SpotifyLocalPlaybackManager(
        Func<bool> hostAvailable,
        Func<SpotifyIntegrationIdentity, IReadOnlyCollection<string>, CancellationToken,
            Task<TrustedHostSpotifyAccessToken>> tokenProvider,
        Func<ISpotifyPlaybackHostClient> clientFactory,
        ISpotifyRuntimeDiagnostics? runtimeDiagnostics = null,
        TimeProvider? timeProvider = null,
        string? volumePreferencePath = null)
    {
        _volumePreference = new(volumePreferencePath);
        _volumePercent = (int)Math.Round(_volumePreference.Read(.8) * 100);
        _hostAvailable = hostAvailable ?? throw new ArgumentNullException(nameof(hostAvailable));
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _runtimeDiagnostics = runtimeDiagnostics ?? SpotifyRuntimeDiagnostics.None;
        _time = timeProvider ?? TimeProvider.System;
        _state = IsHostAvailable ? SpotifyLocalPlaybackState.Disabled :
            SpotifyLocalPlaybackState.Unavailable;
    }

    internal bool IsHostAvailable => _hostAvailable();

    internal SpotifyLocalTransportObservation? GetTransport(SpotifyIntegrationIdentity identity)
    {
        lock (_stateGate)
            return _owner == identity && _routingEligible && _client?.IsRunning == true &&
                _state is SpotifyLocalPlaybackState.Active or SpotifyLocalPlaybackState.AutoplayBlocked
                ? _transportObservation : null;
    }

    internal async Task<SpotifyPlaybackSummary?> ReadPlaybackAsync(
        SpotifyIntegrationIdentity identity, CancellationToken cancellationToken)
    {
        ISpotifyPlaybackHostClient? client;
        long routing;
        long revision;
        lock (_stateGate)
        {
            client = _owner == identity && _routingEligible &&
                _state is SpotifyLocalPlaybackState.Active or SpotifyLocalPlaybackState.AutoplayBlocked
                ? _client : null;
            routing = _routingDecisionGeneration;
            revision = _observationRevision;
        }
        if (client?.IsRunning != true) return null;

        WidgetRail.SpotifyPlayback.SpotifyLocalPlaybackState? state = null;
        try
        {
            // Reuse the widget's adaptive refresh loop, but query the SDK rather
            // than Spotify's Web API. Events remain the immediate update path.
            var response = await client.SendAsync("get_current_state", new JsonObject(), cancellationToken)
                .ConfigureAwait(false);
            if (response.Type == "current_state")
                state = SpotifyPlaybackProtocolCodec.DecodePayload(response.Payload, PlaybackPayloadJson.Default.SpotifyLocalPlaybackState);
        }
        catch (Exception exception) when (exception is SpotifyPlaybackHostClientException or SpotifyPlaybackProtocolException)
        {
            // A failed local observation falls back to the existing cloud read.
        }
        cancellationToken.ThrowIfCancellationRequested();
        lock (_stateGate)
        {
            if (!ReferenceEquals(client, _client) || _owner != identity ||
                routing != _routingDecisionGeneration || !_routingEligible) return null;
            // A push event delivered during this query is newer than its reply.
            if (revision != _observationRevision) return _transportObservation?.Playback;
            ++_observationRevision;
            _transportObservation = state is { IsAvailable: true }
                ? MapObservation(state) : null;
            if (state is { IsAvailable: false })
            {
                _routingEligible = false;
                _state = SpotifyLocalPlaybackState.Ready;
                _message = "Ready to play through this PC.";
            }
            return _transportObservation?.Playback;
        }
    }

    internal (long Routing, long Observation) ObservationStamp()
    {
        lock (_stateGate) return (_routingDecisionGeneration, _observationRevision);
    }

    internal void ObservePlaybackDevice(SpotifyIntegrationIdentity identity,
        (long Routing, long Observation) stamp, string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return;
        lock (_stateGate)
        {
            if (_owner != identity || _client?.IsRunning != true || _spotifyDeviceId is null ||
                _state is not (SpotifyLocalPlaybackState.Ready or SpotifyLocalPlaybackState.Active or SpotifyLocalPlaybackState.AutoplayBlocked) ||
                stamp != (_routingDecisionGeneration, _observationRevision)) return;
            // A cloud read can discover a transfer made in another Spotify app.
            // It cannot override a newer local event or an explicit device choice.
            _routingEligible = deviceId == _spotifyDeviceId;
            _transportObservation = null;
            ++_observationRevision;
            if (!_routingEligible)
            {
                _state = SpotifyLocalPlaybackState.Ready;
                _message = "Ready to play through this PC.";
            }
            else if (_state != SpotifyLocalPlaybackState.AutoplayBlocked)
            {
                _state = SpotifyLocalPlaybackState.Active;
                _message = "Playing through this PC.";
            }
        }
    }

    private SpotifyLocalTransportObservation MapObservation(
        WidgetRail.SpotifyPlayback.SpotifyLocalPlaybackState state)
    {
        var track = state.CurrentTrack;
        var blocked = state.Disallows;
        // Match the Web API projection's artist bound so joined labels remain
        // within the overlay protocol's per-string limit.
        var artists = track is null ? string.Empty : string.Join(", ", track.Artists.Take(8));
        return new(new SpotifyPlaybackSummary(
            state.IsAvailable && track is not null, !state.Paused,
            Math.Clamp(state.PositionMilliseconds, 0, state.DurationMilliseconds),
            state.DurationMilliseconds, _time.GetUtcNow().ToUnixTimeMilliseconds(),
            state.RepeatMode switch { 1 => SpotifyRepeatState.Context, 2 => SpotifyRepeatState.Track, _ => SpotifyRepeatState.Off },
            state.Shuffle,
            track is null ? null : new SpotifyPlaybackItemSummary(
                track.Type == "episode" ? SpotifyPlaybackItemType.Episode : SpotifyPlaybackItemType.Track,
                track.Name, artists.Length == 0 ? "Spotify" : artists, track.AlbumName, track.ArtworkUrl, track.Uri),
            new(blocked.Pausing, blocked.Resuming, blocked.Seeking, blocked.SkippingNext,
                blocked.SkippingPrevious, blocked.TogglingRepeatContext, blocked.TogglingRepeatTrack,
                blocked.TogglingShuffle), "Spotify") { DeviceId = _spotifyDeviceId, VolumePercent = _volumePercent, LocalVolume = true })
        {
            PlayerKey = _transportObservation is { } prior && prior.Playback.DeviceId == _spotifyDeviceId &&
                prior.Playback.Item?.Uri == track?.Uri && track?.Uri != null
                    ? prior.PlayerKey : Guid.NewGuid().ToString("N"),
            Muted = _mutedByMixer
        };
    }

    internal SpotifyLocalPlaybackSummary GetSummary(SpotifyIntegrationIdentity identity)
    {
        lock (_stateGate)
        {
            if (_owner is { } owner && owner != identity)
                return new(SpotifyLocalPlaybackState.Disabled, DeviceName, null,
                    "Local playback is currently owned by another authorized widget.");
            return SummaryLocked();
        }
    }

    internal SpotifyDeviceSummary? GetPublicDevice(SpotifyIntegrationIdentity identity)
    {
        lock (_stateGate)
        {
            var state = _owner is { } owner && owner != identity
                ? SpotifyLocalPlaybackState.Disabled
                : _state;
            if (state == SpotifyLocalPlaybackState.Unavailable) return null;
            return new(PublicDeviceId, DeviceName, "Computer",
                _owner == identity && _routingEligible,
                false, true,
                state == SpotifyLocalPlaybackState.Disabled ? null : _volumePercent,
                true);
        }
    }

    internal long BeginRoutingDecision(SpotifyIntegrationIdentity identity)
    {
        lock (_stateGate)
        {
            var generation = checked(++_routingDecisionGeneration);
            _routingEligible = false;
            _transportObservation = null;
            ++_observationRevision;
            if (_owner == identity && _state is SpotifyLocalPlaybackState.Active or
                    SpotifyLocalPlaybackState.AutoplayBlocked)
            {
                _state = SpotifyLocalPlaybackState.Ready;
                _message = "Ready to play through this PC.";
            }
            return generation;
        }
    }

    internal void CompleteRoutingDecision(
        SpotifyIntegrationIdentity identity,
        long generation,
        bool local)
    {
        lock (_stateGate)
        {
            if (generation != _routingDecisionGeneration || _owner != identity) return;
            ++_observationRevision;
            _routingEligible = local;
            if (local)
            {
                _state = SpotifyLocalPlaybackState.Active;
                _message = "Playing through this PC.";
            }
        }
    }

    internal async Task<SpotifyLocalPlaybackStartResult> StartAsync(
        SpotifyIntegrationIdentity identity,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        var started = Stopwatch.GetTimestamp();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsHostAvailable)
            {
                SetState(identity, SpotifyLocalPlaybackState.Unavailable,
                    "The local Spotify playback component is not installed.");
                throw new SpotifyProviderException(
                    "platform_unavailable", "Spotify local playback is unavailable.");
            }

            lock (_stateGate)
            {
                if (_client?.IsRunning == true && _owner == identity &&
                    _state is SpotifyLocalPlaybackState.Ready or
                        SpotifyLocalPlaybackState.Active &&
                    _spotifyDeviceId is { } existingDevice)
                    return new(existingDevice, SummaryLocked());
            }

            await StopClientLockedAsync().ConfigureAwait(false);
            TrustedHostSpotifyAccessToken initialToken;
            try
            {
                initialToken = await _tokenProvider(identity, RequiredScopes, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SpotifyProviderException exception)
                when (exception.Code is "insufficient_scope" or "not_connected" or
                    "authorization_expired" or "authorization_scope_required")
            {
                SetState(identity, SpotifyLocalPlaybackState.ReauthorizationRequired,
                    "Reconnect Spotify to allow playback on this PC.");
                throw;
            }

            var client = _clientFactory();
            client.EventReceived += OnClientEvent;
            lock (_stateGate)
            {
                _mutedByMixer = false;
                _client = client;
                _owner = identity;
                _spotifyDeviceId = null;
                _routingEligible = false;
                _state = SpotifyLocalPlaybackState.Starting;
                _message = "Starting Spotify playback on this PC.";
                _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _startTimestamp = started;
            }

            try
            {
                Record("local-playback-start", "opening-web-session", started);
                await client.StartAsync(cancellationToken).ConfigureAwait(false);
                Record("local-playback-start", "sdk-loaded", started);
                var connect = client.ConnectAsync(new(
                    DeviceName,
                    _volumePercent / 100d,
                    new(true, initialToken.GrantedScopes)), cancellationToken);
                using var readyLifetime = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, _lifetime.Token);
                readyLifetime.CancelAfter(ReadyTimeout);
                var readyTask = _ready!.Task.WaitAsync(readyLifetime.Token);
                var first = await Task.WhenAny(connect, readyTask).ConfigureAwait(false);
                var commandAcknowledged = false;
                if (ReferenceEquals(first, connect))
                {
                    await connect.ConfigureAwait(false);
                    commandAcknowledged = true;
                }
                var deviceId = await readyTask.ConfigureAwait(false);
                Record("local-playback-start", "device-ready", started);
                if (!commandAcknowledged)
                {
                    await connect.ConfigureAwait(false);
                }
                await client.SendAsync("activate_element", new JsonObject(), readyLifetime.Token)
                    .ConfigureAwait(false);
                Record("local-playback-start", "element-activated", started);
                SetState(identity, SpotifyLocalPlaybackState.Ready,
                    "Ready to play through this PC.", deviceId);
                return new(deviceId, GetSummary(identity));
            }
            catch (OperationCanceledException exception)
                when (!cancellationToken.IsCancellationRequested)
            {
                Record("local-playback-start", "ready-timeout", started);
                SetState(identity, SpotifyLocalPlaybackState.Error,
                    "Spotify playback did not become ready in time.");
                await StopClientLockedAsync().ConfigureAwait(false);
                throw new SpotifyProviderException(
                    "local_playback_timeout",
                    "Spotify local playback did not become ready in time.", exception);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Record("local-playback-start", "caller-canceled", started);
                // The overlay can transition out of its interactive lifecycle while the
                // SDK is starting. Never retain a half-started client or a terminal-looking
                // Starting state after the caller cancels the broker operation.
                await StopClientLockedAsync().ConfigureAwait(false);
                SetState(null, IsHostAvailable ? SpotifyLocalPlaybackState.Disabled :
                    SpotifyLocalPlaybackState.Unavailable, null);
                throw;
            }
            catch (SpotifyPlaybackHostClientException exception)
            {
                Record("local-playback-start", exception.Code, started);
                var state = GetSummary(identity).State;
                if (state is SpotifyLocalPlaybackState.Starting or
                    SpotifyLocalPlaybackState.Ready)
                    SetState(identity, SpotifyLocalPlaybackState.Error,
                        "Spotify local playback could not be started.");
                await StopClientLockedAsync().ConfigureAwait(false);
                var code = state switch
                {
                    SpotifyLocalPlaybackState.PremiumRequired => "premium_required",
                    SpotifyLocalPlaybackState.ReauthorizationRequired =>
                        "reauthorization_required",
                    _ => exception.Code,
                };
                throw new SpotifyProviderException(
                    code, GetSummary(identity).DisplayMessage ??
                        "Spotify local playback could not be started.", exception);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Record("local-playback-start", "unexpected-failure", started);
                SetState(identity, SpotifyLocalPlaybackState.Error,
                    "Spotify local playback could not be started.");
                await StopClientLockedAsync().ConfigureAwait(false);
                throw new SpotifyProviderException(
                    "local_playback_failed",
                    "Spotify local playback could not be started.", exception);
            }
        }
        finally { _gate.Release(); }
    }

    internal async Task StopAsync(
        SpotifyIntegrationIdentity identity, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_owner is { } owner && owner != identity) return;
            await StopClientLockedAsync().ConfigureAwait(false);
            SetState(null, IsHostAvailable ? SpotifyLocalPlaybackState.Disabled :
                SpotifyLocalPlaybackState.Unavailable, null);
        }
        finally { _gate.Release(); }
    }

    internal async Task SetVolumeAsync(
        SpotifyIntegrationIdentity identity, int volumePercent,
        CancellationToken cancellationToken, string? expectedDevice = null)
    {
        ThrowIfDisposed();
        if (volumePercent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(volumePercent));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var client = RequireOwnedClient(identity);
            lock (_stateGate)
                if (expectedDevice is not null && (!_routingEligible || _spotifyDeviceId != expectedDevice))
                    throw new SpotifyProviderException("resource_not_found", "The local Spotify device changed.");
            await client.SendAsync("set_volume", new JsonObject { ["volume"] = volumePercent / 100d },
                cancellationToken).ConfigureAwait(false);
            lock (_stateGate)
            {
                // Only an acknowledged write to this local player changes the startup level.
                if (!ReferenceEquals(client, _client) || _owner != identity) return;
                _mutedByMixer = false;
                _volumePercent = volumePercent;
                _volumePreference.Set(volumePercent / 100d);
                if (_transportObservation is { } observation)
                    _transportObservation = observation with { Playback = observation.Playback with { VolumePercent = volumePercent }, Muted = false };
            }
        }
        catch (SpotifyPlaybackHostClientException exception)
        {
            throw new SpotifyProviderException(
                exception.Code, "Spotify local playback volume could not be changed.", exception);
        }
        finally { _gate.Release(); }
    }

    internal string? GetSpotifyDeviceId(SpotifyIntegrationIdentity identity)
    {
        lock (_stateGate)
            return _owner == identity ? _spotifyDeviceId : null;
    }

    // Use only the current local SDK connection. The general Spotify backend
    // may fall back to a remote Connect device and is unsuitable for mixer input.
    internal async ValueTask<bool> ControlLocalPlayerAsync(SpotifyIntegrationIdentity identity,
        WidgetRail.WidgetProtocol.WidgetPlayerRequest request, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        var notify = false;
        try
        {
            ISpotifyPlaybackHostClient client;
            string operation;
            int gain;
            lock (_stateGate)
            {
                if (GetTransport(identity) is not { } current || current.PlayerKey != request.Key ||
                    current.Playback is not { IsAvailable: true, LocalVolume: true } player || _client is null)
                    return false;
                client = _client;
                var blocked = player.DisallowedActions;
                if (request.Value != null && request.Operation is not
                    (WidgetPlayerOperation.SetVolume or WidgetPlayerOperation.SetMuted)) return false;
                operation = request.Operation switch
                {
                    WidgetPlayerOperation.Play when !player.IsPlaying && !blocked.Resuming => "resume",
                    WidgetPlayerOperation.Pause when player.IsPlaying && !blocked.Pausing => "pause",
                    WidgetPlayerOperation.Previous when !blocked.SkippingPrevious => "previous_track",
                    WidgetPlayerOperation.Next when !blocked.SkippingNext => "next_track",
                    WidgetPlayerOperation.SetVolume when request.Value is >= 0 and <= 1 => "set_volume",
                    WidgetPlayerOperation.SetMuted when request.Value is 0 or 1 => "set_volume",
                    _ => ""
                };
                if (operation.Length == 0) return false;
                gain = request.Operation == WidgetPlayerOperation.SetVolume
                    ? (int)Math.Round(request.Value!.Value * 100) : _volumePercent;
            }
            var mute = request.Operation == WidgetPlayerOperation.SetMuted && request.Value == 1;
            var args = new JsonObject();
            if (operation == "set_volume") args["volume"] = mute ? 0d : gain / 100d;
            await client.SendAsync(operation, args, token).ConfigureAwait(false);
            if (operation == "set_volume")
            {
                lock (_stateGate)
                {
                    if (!ReferenceEquals(client, _client) || GetTransport(identity) is not { } current ||
                        current.PlayerKey != request.Key) return false;
                    _mutedByMixer = mute;
                    if (request.Operation == WidgetPlayerOperation.SetVolume)
                    {
                        _volumePercent = gain;
                        _volumePreference.Set(gain / 100d);
                    }
                    _transportObservation = current with { Muted = mute,
                        Playback = current.Playback with { VolumePercent = _volumePercent } };
                    notify = true;
                }
            }
            return true;
        }
        catch (SpotifyPlaybackHostClientException) { return false; }
        finally
        {
            _gate.Release();
            if (notify) TransportChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal async Task<bool> TryControlAsync(
        SpotifyIntegrationIdentity identity,
        SpotifyProviderPlaybackCommand command,
        CancellationToken cancellationToken)
    {
        ISpotifyPlaybackHostClient? client;
        lock (_stateGate)
            client = _owner == identity && _routingEligible && (command.DeviceId is null || command.DeviceId == _spotifyDeviceId) &&
                _state is SpotifyLocalPlaybackState.Active or
                    SpotifyLocalPlaybackState.AutoplayBlocked ? _client : null;
        if (client?.IsRunning != true) return false;

        if (command.Operation == SpotifyProviderPlaybackOperation.SetVolume && command.VolumePercent is int percent)
        {
            await SetVolumeAsync(identity, percent, cancellationToken, command.DeviceId).ConfigureAwait(false);
            return true;
        }

        string? operation = command.Operation switch
        {
            SpotifyProviderPlaybackOperation.Play => "resume",
            SpotifyProviderPlaybackOperation.Pause => "pause",
            SpotifyProviderPlaybackOperation.Next => "next_track",
            SpotifyProviderPlaybackOperation.Previous => "previous_track",
            SpotifyProviderPlaybackOperation.Seek => "seek",
            _ => null,
        };
        if (operation is null) return false;
        var payload = operation == "seek"
            ? new JsonObject { ["positionMilliseconds"] = command.PositionMilliseconds }
            : new JsonObject();
        try
        {
            await client.SendAsync(operation, payload, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SpotifyPlaybackHostClientException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await StopClientLockedAsync().ConfigureAwait(false); }
        finally
        {
            _gate.Release();
            _gate.Dispose();
            _lifetime.Dispose();
            await _volumePreference.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnClientEvent(object? sender, SpotifyPlaybackEventEnvelope value)
    {
        long started;
        lock (_stateGate)
        {
            if (!ReferenceEquals(sender, _client)) return;
            started = _startTimestamp;
        }
        switch (value.Type)
        {
            case "token_requested":
                _ = AnswerTokenRequestAsync(
                    sender as ISpotifyPlaybackHostClient, value, started);
                break;
            case "ready":
                var ready = SpotifyPlaybackProtocolCodec.DecodePayload(value.Payload, PlaybackPayloadJson.Default.PageDevice);
                lock (_stateGate)
                {
                    if (!ReferenceEquals(sender, _client) ||
                        started != _startTimestamp) return;
                    _spotifyDeviceId = ready.DeviceId;
                    _routingEligible = false;
                    _state = SpotifyLocalPlaybackState.Ready;
                    _message = "Ready to play through this PC.";
                    _ready?.TrySetResult(ready.DeviceId);
                }
                break;
            case "not_ready":
            case "disconnected":
                lock (_stateGate)
                {
                    if (!ReferenceEquals(sender, _client) ||
                        started != _startTimestamp) return;
                    _spotifyDeviceId = null;
                    _routingEligible = false;
                    _transportObservation = null;
                    ++_observationRevision;
                    _state = SpotifyLocalPlaybackState.NotReady;
                    _message = "Spotify temporarily disconnected this PC.";
                }
                TransportChanged?.Invoke(this, EventArgs.Empty);
                break;
            case "player_state_changed":
                var playback = SpotifyPlaybackProtocolCodec
                    .DecodePayload(value.Payload, PlaybackPayloadJson.Default.SpotifyLocalPlaybackState);
                lock (_stateGate)
                {
                    if (!ReferenceEquals(sender, _client) ||
                        started != _startTimestamp) return;
                    ++_observationRevision;
                    _transportObservation = playback.IsAvailable ? MapObservation(playback) : null;
                    if (!playback.IsAvailable)
                    {
                        _routingEligible = false;
                        if (_state is SpotifyLocalPlaybackState.Active or
                                SpotifyLocalPlaybackState.AutoplayBlocked)
                        {
                            _state = SpotifyLocalPlaybackState.Ready;
                            _message = "Ready to play through this PC.";
                        }
                    }
                    else if (_routingEligible)
                    {
                        if (!playback.Paused)
                        {
                            _state = SpotifyLocalPlaybackState.Active;
                            _message = "Spotify reported playback on this PC.";
                        }
                        else if (_state != SpotifyLocalPlaybackState.AutoplayBlocked)
                        {
                            _state = SpotifyLocalPlaybackState.Active;
                            _message = "Paused on this PC.";
                        }
                    }
                }
                TransportChanged?.Invoke(this, EventArgs.Empty);
                break;
            case "autoplay_failed":
                if (started != 0)
                    Record("local-playback-sdk", "autoplay-failed", started);
                lock (_stateGate)
                {
                    if (!ReferenceEquals(sender, _client) ||
                        started != _startTimestamp) return;
                    if (_routingEligible)
                    {
                        _state = SpotifyLocalPlaybackState.AutoplayBlocked;
                        _message = "Spotify audio was blocked by browser autoplay policy. " +
                            "Stop local playback or try Play again.";
                    }
                }
                break;
            case "sdk_error":
                var error = SpotifyPlaybackProtocolCodec.DecodePayload(value.Payload, PlaybackPayloadJson.Default.PageError);
                if (started != 0) Record("local-playback-sdk", error.Code, started);
                var state = error.Code switch
                {
                    "account_error" => SpotifyLocalPlaybackState.PremiumRequired,
                    "authentication_error" => SpotifyLocalPlaybackState.ReauthorizationRequired,
                    _ => SpotifyLocalPlaybackState.Error,
                };
                var message = state switch
                {
                    SpotifyLocalPlaybackState.PremiumRequired =>
                        "Spotify Premium is required for playback on this PC.",
                    SpotifyLocalPlaybackState.ReauthorizationRequired =>
                        "Reconnect Spotify to resume playback on this PC.",
                    _ => "Spotify local playback reported an error.",
                };
                lock (_stateGate)
                {
                    if (!ReferenceEquals(sender, _client) ||
                        started != _startTimestamp) return;
                    _ready?.TrySetException(
                        new SpotifyPlaybackHostClientException(error.Code, message));
                    _state = state;
                    _message = message;
                    _transportObservation = null;
                    _routingEligible = false;
                    ++_observationRevision;
                }
                TransportChanged?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private async Task AnswerTokenRequestAsync(
        ISpotifyPlaybackHostClient? source,
        SpotifyPlaybackEventEnvelope value,
        long started)
    {
        SpotifyIntegrationIdentity? owner = null;
        try
        {
            var request = SpotifyPlaybackProtocolCodec.DecodePayload(value.Payload, PlaybackPayloadJson.Default.PageTokenRequest);
            lock (_stateGate) owner = ReferenceEquals(source, _client) ? _owner : null;
            if (source is null || owner is null) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var token = await _tokenProvider(owner.Value, RequiredScopes, timeout.Token)
                .ConfigureAwait(false);
            lock (_stateGate)
                if (!ReferenceEquals(source, _client) || owner != _owner ||
                    started == 0 || started != _startTimestamp) return;
            await source.ProvideTokenAsync(request.TokenRequestId, token, timeout.Token)
                .ConfigureAwait(false);
            lock (_stateGate)
                if (!ReferenceEquals(source, _client) || owner != _owner ||
                    started != _startTimestamp) return;
        }
        catch (Exception exception) when (exception is SpotifyProviderException or
            SpotifyPlaybackHostClientException or SpotifyPlaybackProtocolException or
            OperationCanceledException)
        {
            if (source is not { } exactSource || owner is not { } exactOwner) return;
            lock (_stateGate)
            {
                if (!ReferenceEquals(exactSource, _client) || exactOwner != _owner ||
                    started == 0 || started != _startTimestamp) return;
                _state = SpotifyLocalPlaybackState.ReauthorizationRequired;
                _message = "Spotify could not renew local playback authorization.";
                _ready?.TrySetException(new SpotifyPlaybackHostClientException(
                    "reauthorization_required", _message));
            }
            Record("local-playback-token", exception switch
            {
                SpotifyProviderException provider => provider.Code,
                SpotifyPlaybackHostClientException host => host.Code,
                _ => SpotifyRuntimeDiagnostics.Code(exception),
            }, started);
            _ = Task.Run(() => StopFailedClientAsync(exactSource, exactOwner));
        }
    }

    private async Task StopFailedClientAsync(
        ISpotifyPlaybackHostClient source,
        SpotifyIntegrationIdentity owner)
    {
        try
        {
            await _gate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            try
            {
                lock (_stateGate)
                    if (!ReferenceEquals(source, _client) || _owner != owner) return;
                await StopClientLockedAsync().ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposed) != 0) { }
    }

    private ISpotifyPlaybackHostClient RequireOwnedClient(SpotifyIntegrationIdentity identity)
    {
        lock (_stateGate)
        {
            if (_owner != identity || _client?.IsRunning != true)
                throw new SpotifyProviderException(
                    "local_playback_not_started",
                    "Start Spotify playback on this PC before changing it.");
            return _client;
        }
    }

    private async Task StopClientLockedAsync()
    {
        ISpotifyPlaybackHostClient? client;
        lock (_stateGate)
        {
            client = _client;
            _client = null;
            _spotifyDeviceId = null;
            _routingEligible = false;
            _ready?.TrySetCanceled();
            _transportObservation = null;
            ++_observationRevision;
            _ready = null;
            _startTimestamp = 0;
        }
        if (client is null) return;
        client.EventReceived -= OnClientEvent;
        await client.DisposeAsync().ConfigureAwait(false);
        TransportChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetState(
        SpotifyIntegrationIdentity? owner,
        SpotifyLocalPlaybackState state,
        string? message,
        string? spotifyDeviceId = null)
    {
        lock (_stateGate)
        {
            _owner = owner;
            _state = state;
            _message = message;
            if (spotifyDeviceId is not null) _spotifyDeviceId = spotifyDeviceId;
        }
    }

    private SpotifyLocalPlaybackSummary SummaryLocked() =>
        new(_state, DeviceName,
            _state is SpotifyLocalPlaybackState.Disabled or
                SpotifyLocalPlaybackState.Unavailable ? null : _volumePercent,
            _message);

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private void Record(string boundary, string code, long started) =>
        _runtimeDiagnostics.Record(
            boundary, code, elapsedMilliseconds: Math.Max(
                0, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));

    internal sealed record PageDevice(string DeviceId);
    internal sealed record PageError(string Code, string Message);
    internal sealed record PageTokenRequest(string TokenRequestId);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(WidgetRail.SpotifyPlayback.SpotifyLocalPlaybackState))]
[JsonSerializable(typeof(SpotifyLocalPlaybackManager.PageDevice))]
[JsonSerializable(typeof(SpotifyLocalPlaybackManager.PageError))]
[JsonSerializable(typeof(SpotifyLocalPlaybackManager.PageTokenRequest))]
internal sealed partial class PlaybackPayloadJson : JsonSerializerContext;
