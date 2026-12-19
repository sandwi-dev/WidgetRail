using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using WidgetRail.PlatformBroker;

namespace WidgetRail.WindowsAudioProvider;

/// <summary>
/// Event-driven Core Audio provider. A single dedicated MTA thread owns every native object;
/// callback threads only enqueue a coalesced invalidation.
/// </summary>
public sealed class WindowsAudioPlatformBackend : IAudioPlatformBrokerBackend, IAsyncDisposable
{
    private const int MaximumSessions = 128;
    private const int MaximumDevices = 128;
    private const int MaximumNativeKeyLength = 2048;
    private const int MaximumDisplayNameLength = 160;
    private readonly IWindowsAudioNativeAdapterFactory _factory;
    private readonly BlockingCollection<AudioCommand> _commands = new(128);
    private readonly Channel<AudioSessionsChangedEvent> _events = Channel.CreateBounded<AudioSessionsChangedEvent>(
        new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false,
        });
    private readonly Channel<AudioOutputChangedEvent> _outputEvents = Channel.CreateBounded<AudioOutputChangedEvent>(
        new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false,
        });
    private readonly Channel<AudioSpatialChangedEvent> _spatialEvents = Channel.CreateBounded<AudioSpatialChangedEvent>(
        new BoundedChannelOptions(1) { SingleReader = true, SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest, AllowSynchronousContinuations = false });
    private AudioSpatialSummary? _spatial;
    private readonly Channel<AudioDevicesChangedEvent> _deviceEvents = Channel.CreateBounded<AudioDevicesChangedEvent>(
        new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false,
        });
    private readonly Channel<AudioInputChangedEvent> _inputEvents = Channel.CreateBounded<AudioInputChangedEvent>(
        new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropOldest,
            AllowSynchronousContinuations = false,
        });
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _threadExited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _stateGate = new();
    private readonly object _startGate = new();
    private readonly Dictionary<string, string> _opaqueIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _deviceOpaqueIds = new(StringComparer.Ordinal);
    private IReadOnlyList<AudioSessionSummary> _sessions = [];
    private IReadOnlyDictionary<string, string> _nativeKeysByOpaqueId =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private AudioOutputSummary? _output;
    private IReadOnlyList<AudioDeviceSummary> _devices = [];
    private IReadOnlyDictionary<string, NativeAudioDeviceSnapshot> _deviceKeysByOpaqueId =
        new Dictionary<string, NativeAudioDeviceSnapshot>(StringComparer.Ordinal);
    private long _outputDeviceGeneration;
    private long _inputDeviceGeneration;
    private AudioInputSummary? _input;
    private Thread? _ownerThread;
    private Task _eventPump = Task.CompletedTask;
    private int _started;
    private int _refreshQueued;
    private int _disposeStarted;
    private volatile bool _degraded;
    private volatile bool _ownerUnavailable;
    private volatile bool _snapshotUnavailable;
    private volatile bool _outputUnavailable = true;
    private volatile bool _devicesUnavailable = true;
    private volatile bool _inputUnavailable = true;

    public WindowsAudioPlatformBackend(IWindowsAudioNativeAdapterFactory? factory = null)
    {
        _factory = factory ?? new CoreAudioNativeAdapterFactory();
    }

    public event EventHandler<BrokerPlatformEvent>? EventPublished;

    /// <summary>True when Core Audio cannot currently provide a trustworthy snapshot.</summary>
    public bool IsDegraded => _degraded;

    /// <summary>Diagnostic flag; construction and event subscription do not activate Core Audio.</summary>
    public bool IsStarted => Volatile.Read(ref _started) != 0;

    public async Task<IReadOnlyList<AudioSessionSummary>> GetAudioSessionsAsync(
        CancellationToken cancellationToken)
    {
        var explicitRetry = IsStarted;
        EnsureStarted();
        await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        if (explicitRetry && _snapshotUnavailable && !_ownerUnavailable)
            await EnqueueRetryRefreshAsync(cancellationToken).ConfigureAwait(false);
        if (_snapshotUnavailable)
            throw new BrokerException(
                "platform_unavailable", "Windows audio is temporarily unavailable.");
        lock (_stateGate) return _sessions.ToArray();
    }

    public async Task<AudioOutputSummary> GetAudioOutputAsync(CancellationToken cancellationToken)
    {
        var explicitRetry = IsStarted;
        EnsureStarted();
        await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        if (explicitRetry && _outputUnavailable && !_ownerUnavailable)
            await EnqueueRetryRefreshAsync(cancellationToken).ConfigureAwait(false);
        if (_outputUnavailable)
            throw new BrokerException(
                "platform_unavailable", "Windows audio output is temporarily unavailable.");
        lock (_stateGate) return _output!;
    }

    public async Task<IReadOnlyList<AudioDeviceSummary>> GetAudioDevicesAsync(
        CancellationToken cancellationToken)
    {
        var explicitRetry = IsStarted;
        EnsureStarted();
        await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        if (explicitRetry && _devicesUnavailable && !_ownerUnavailable)
            await EnqueueRetryRefreshAsync(cancellationToken).ConfigureAwait(false);
        if (_devicesUnavailable)
            throw new BrokerException(
                "platform_unavailable", "Windows audio devices are temporarily unavailable.");
        lock (_stateGate) return _devices.ToArray();
    }

    public async Task<AudioInputSummary> GetAudioInputAsync(CancellationToken cancellationToken)
    {
        var explicitRetry = IsStarted;
        EnsureStarted();
        await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        if (explicitRetry && _inputUnavailable && !_ownerUnavailable)
            await EnqueueRetryRefreshAsync(cancellationToken).ConfigureAwait(false);
        if (_inputUnavailable)
            throw new BrokerException(
                "platform_unavailable", "Windows audio input is temporarily unavailable.");
        lock (_stateGate) return _input!;
    }

    private async Task EnqueueRetryRefreshAsync(CancellationToken cancellationToken)
    {
        var command = new RetryRefreshCommand(cancellationToken);
        try
        {
            if (!_commands.TryAdd(command)) return;
        }
        catch (InvalidOperationException)
        {
            ThrowIfDisposed();
            return;
        }
        await command.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAudioSessionVolumeAsync(
        string sessionId,
        double volume,
        CancellationToken cancellationToken)
    {
        if (!double.IsFinite(volume) || volume is < 0 or > 1)
            throw new BrokerException("invalid_payload", "Audio volume must be between zero and one.");
        await EnqueueControlAsync(
            new ControlCommand(sessionId, AudioControlTarget.Session, volume, null, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SetAudioSessionMutedAsync(
        string sessionId,
        bool isMuted,
        CancellationToken cancellationToken) =>
        await EnqueueControlAsync(
            new ControlCommand(sessionId, AudioControlTarget.Session, null, isMuted, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

    public async Task SetAudioOutputVolumeAsync(
        double volume,
        CancellationToken cancellationToken)
    {
        if (!double.IsFinite(volume) || volume is < 0 or > 1)
            throw new BrokerException("invalid_payload", "Audio output volume must be between zero and one.");
        await EnqueueControlAsync(
            new ControlCommand(null, AudioControlTarget.Output, volume, null, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SetAudioOutputMutedAsync(
        bool isMuted,
        CancellationToken cancellationToken) =>
        await EnqueueControlAsync(
            new ControlCommand(null, AudioControlTarget.Output, null, isMuted, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

    public async Task SetAudioInputVolumeAsync(
        double volume, CancellationToken cancellationToken)
    {
        if (!double.IsFinite(volume) || volume is < 0 or > 1)
            throw new BrokerException("invalid_payload", "Audio input volume must be between zero and one.");
        await EnqueueControlAsync(
            new ControlCommand(null, AudioControlTarget.Input, volume, null, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SetAudioInputMutedAsync(
        bool isMuted, CancellationToken cancellationToken) =>
        await EnqueueControlAsync(
            new ControlCommand(null, AudioControlTarget.Input, null, isMuted, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

    public async Task<AudioSpatialSummary> GetAudioSpatialAsync(CancellationToken cancellationToken)
    {
        EnsureStarted();
        await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        if (_spatial is null && !_ownerUnavailable)
            await EnqueueRetryRefreshAsync(cancellationToken).ConfigureAwait(false);
        lock (_stateGate) return _spatial ?? throw new BrokerException("spatial_unavailable", "Spatial sound is temporarily unavailable.");
    }
    public Task SetAudioSpatialFormatAsync(string deviceId, string formatId, CancellationToken cancellationToken) =>
        EnqueueControlAsync(new ControlCommand(deviceId, AudioControlTarget.Spatial, null, null, cancellationToken)
            { FormatId = formatId }, cancellationToken);

    public Task SetDefaultAudioOutputDeviceAsync(string deviceId, CancellationToken cancellationToken) =>
        EnqueueControlAsync(new ControlCommand(deviceId, AudioControlTarget.OutputDevice, null, null, cancellationToken), cancellationToken);

    public Task SetDefaultAudioInputDeviceAsync(string deviceId, CancellationToken cancellationToken) =>
        EnqueueControlAsync(new ControlCommand(deviceId, AudioControlTarget.InputDevice, null, null, cancellationToken), cancellationToken);

    private async Task EnqueueControlAsync(ControlCommand command, CancellationToken cancellationToken)
    {
        EnsureStarted();
        await _ready.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        if (_ownerUnavailable)
            throw new BrokerException("platform_unavailable", "Windows audio is temporarily unavailable.");
        lock (_stateGate)
            command.DeviceGeneration = command.Target == AudioControlTarget.Output
                ? _outputDeviceGeneration : _inputDeviceGeneration;
        try
        {
            if (!_commands.TryAdd(command))
                throw new BrokerException("provider_busy", "The audio provider is busy.");
        }
        catch (InvalidOperationException exception)
        {
            throw new ObjectDisposedException(nameof(WindowsAudioPlatformBackend), exception);
        }
        await command.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void OwnerThreadMain()
    {
        IWindowsAudioNativeAdapter? adapter = null;
        var apartmentInitialized = false;
        try
        {
            apartmentInitialized = CoreAudioInterop.InitializeMta();
            adapter = _factory.Create();
            adapter.StateChanged += OnNativeStateChanged;
            Refresh(adapter, publish: false);
            _ready.TrySetResult();

            foreach (var command in _commands.GetConsumingEnumerable())
            {
                switch (command)
                {
                    case RefreshCommand:
                        Interlocked.Exchange(ref _refreshQueued, 0);
                        Refresh(adapter, publish: true);
                        break;
                    case RetryRefreshCommand retry:
                        if (retry.CancellationToken.IsCancellationRequested)
                            retry.Completion.TrySetCanceled(retry.CancellationToken);
                        else
                        {
                            Refresh(adapter, publish: true);
                            retry.Completion.TrySetResult();
                        }
                        break;
                    case ControlCommand control:
                        ExecuteControl(adapter, control);
                        break;
                }
            }
        }
        catch (Exception)
        {
            _ownerUnavailable = true;
            SetDegradedState(publish: _ready.Task.IsCompleted);
            _ready.TrySetResult();
        }
        finally
        {
            try { _commands.CompleteAdding(); }
            catch (ObjectDisposedException) { }
            if (adapter is not null)
            {
                adapter.StateChanged -= OnNativeStateChanged;
                try { adapter.Dispose(); }
                catch { }
            }
            if (apartmentInitialized) CoreAudioInterop.Uninitialize();
            while (_commands.TryTake(out var pending))
                switch (pending)
                {
                    case ControlCommand control:
                        control.Completion.TrySetException(new ObjectDisposedException(nameof(WindowsAudioPlatformBackend)));
                        break;
                    case RetryRefreshCommand retry:
                        retry.Completion.TrySetResult();
                        break;
                }
            _events.Writer.TryComplete();
            _outputEvents.Writer.TryComplete();
            _deviceEvents.Writer.TryComplete();
            _spatialEvents.Writer.TryComplete();
            _inputEvents.Writer.TryComplete();
            _ready.TrySetResult();
            _threadExited.TrySetResult();
        }
    }

    private void EnsureStarted()
    {
        if (Volatile.Read(ref _started) != 0) return;
        lock (_startGate)
        {
            ThrowIfDisposed();
            if (_started != 0) return;
            _eventPump = Task.WhenAll(
                DispatchEventsAsync(), DispatchOutputEventsAsync(),
                DispatchDeviceEventsAsync(), DispatchInputEventsAsync(), DispatchSpatialEventsAsync());
            _ownerThread = new Thread(OwnerThreadMain)
            {
                IsBackground = true,
                Name = "WidgetRail.CoreAudio.MTA",
            };
            Volatile.Write(ref _started, 1);
            _ownerThread.Start();
        }
    }

    private void OnNativeStateChanged(object? sender, EventArgs args)
    {
        if (Volatile.Read(ref _disposeStarted) != 0) return;
        if (Interlocked.CompareExchange(ref _refreshQueued, 1, 0) != 0) return;
        try
        {
            if (!_commands.TryAdd(RefreshCommand.Instance))
                Interlocked.Exchange(ref _refreshQueued, 0);
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
        }
    }

    private void ExecuteSpatialControl(IWindowsAudioNativeAdapter adapter, ControlCommand command)
    {
        try
        {
            command.CancellationToken.ThrowIfCancellationRequested();
            Refresh(adapter, publish: true);
            NativeAudioDeviceSnapshot device;
            lock (_stateGate)
            {
                if (_spatial is null || _spatial.DeviceId != command.SessionId || command.SessionId is null ||
                    !_deviceKeysByOpaqueId.TryGetValue(command.SessionId, out device!) ||
                    device.Direction != NativeAudioDeviceDirection.Output || !device.IsDefault)
                    throw new BrokerException("resource_not_found", "The output device changed. Please try again.");
                if (command.FormatId == "other" || !_spatial.Formats.Any(format => format.FormatId == command.FormatId))
                    throw new BrokerException("spatial_not_supported", "This spatial format is unavailable.");
            }
            command.CancellationToken.ThrowIfCancellationRequested();
            var result = adapter.SetSpatialFormat(device.NativeDeviceKey, command.FormatId!);
            Refresh(adapter, publish: true);
            if (result != "ok") throw new BrokerException(result, "Windows could not apply this spatial sound format.");
            lock (_stateGate)
                if (_spatial?.DeviceId != command.SessionId || _spatial.SelectedFormatId != command.FormatId)
                    throw new BrokerException("spatial_unconfirmed", "Spatial sound selection could not be confirmed.");
            command.Completion.TrySetResult();
        }
        catch (OperationCanceledException) when (command.CancellationToken.IsCancellationRequested)
        { command.Completion.TrySetCanceled(command.CancellationToken); }
        catch (BrokerException error) { command.Completion.TrySetException(error); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A faulty optional provider must not poison master/session state.
            command.Completion.TrySetException(new BrokerException("spatial_unavailable", "Spatial sound is temporarily unavailable."));
        }
    }

    private void ExecuteControl(IWindowsAudioNativeAdapter adapter, ControlCommand command)
    {
        if (command.Target == AudioControlTarget.Spatial)
        {
            ExecuteSpatialControl(adapter, command);
            return;
        }
        if (command.CancellationToken.IsCancellationRequested)
        {
            command.Completion.TrySetCanceled(command.CancellationToken);
            return;
        }

        try
        {
            if (command.Target is AudioControlTarget.OutputDevice or AudioControlTarget.InputDevice)
            {
                Refresh(adapter, publish: true);
                NativeAudioDeviceSnapshot device;
                lock (_stateGate)
                {
                    if (_devicesUnavailable || command.SessionId is null ||
                        !_deviceKeysByOpaqueId.TryGetValue(command.SessionId, out device!))
                        throw new BrokerException("resource_not_found", "This audio device is no longer connected.");
                }
                var direction = command.Target == AudioControlTarget.OutputDevice
                    ? NativeAudioDeviceDirection.Output : NativeAudioDeviceDirection.Input;
                if (device.Direction != direction)
                    throw new BrokerException("invalid_payload", "The audio device has the wrong direction.");
                command.CancellationToken.ThrowIfCancellationRequested();
                var switched = adapter.TrySetDefaultDevice(device.NativeDeviceKey, direction);
                Refresh(adapter, publish: true);
                bool confirmed;
                lock (_stateGate) confirmed = !_devicesUnavailable && _devices.Any(value =>
                    value.DeviceId == command.SessionId && value.IsDefault);
                if (!switched || !confirmed)
                    throw new BrokerException("platform_unavailable", "Windows could not switch to this audio device.");
                command.Completion.TrySetResult();
                return;
            }
            lock (_stateGate)
                if ((command.Target == AudioControlTarget.Output && command.DeviceGeneration != _outputDeviceGeneration) ||
                    (command.Target == AudioControlTarget.Input && command.DeviceGeneration != _inputDeviceGeneration))
                    throw new BrokerException("resource_not_found", "The default audio device changed before this control was applied.");
            if (command.Target == AudioControlTarget.Output)
            {
                var outputChanged = command.Volume is { } outputVolume
                    ? adapter.TrySetDefaultOutputVolume(outputVolume)
                    : adapter.TrySetDefaultOutputMuted(command.IsMuted!.Value);
                if (!outputChanged)
                {
                    Refresh(adapter, publish: true);
                    throw new BrokerException(
                        "platform_unavailable", "Windows audio output is temporarily unavailable.");
                }
                Refresh(adapter, publish: true);
                command.Completion.TrySetResult();
                return;
            }

            if (command.Target == AudioControlTarget.Input)
            {
                var inputChanged = command.Volume is { } inputVolume
                    ? adapter.TrySetDefaultInputVolume(inputVolume)
                    : adapter.TrySetDefaultInputMuted(command.IsMuted!.Value);
                if (!inputChanged)
                {
                    Refresh(adapter, publish: true);
                    throw new BrokerException(
                        "platform_unavailable", "Windows audio input is temporarily unavailable.");
                }
                Refresh(adapter, publish: true);
                command.Completion.TrySetResult();
                return;
            }

            string nativeKey;
            lock (_stateGate)
            {
                if (!_nativeKeysByOpaqueId.TryGetValue(command.SessionId!, out nativeKey!))
                    throw new BrokerException("resource_not_found", "The audio session is no longer available.");
            }

            var changed = command.Volume is { } volume
                ? adapter.TrySetSessionVolume(nativeKey, volume)
                : adapter.TrySetSessionMuted(nativeKey, command.IsMuted!.Value);
            if (!changed)
            {
                if (adapter.IsDegraded)
                {
                    SetDegradedState(publish: true);
                    throw new BrokerException(
                        "platform_unavailable", "Windows audio is temporarily unavailable.");
                }
                throw new BrokerException("resource_not_found", "The audio session is no longer available.");
            }
            Refresh(adapter, publish: true);
            command.Completion.TrySetResult();
        }
        catch (OperationCanceledException) when (command.CancellationToken.IsCancellationRequested)
        {
            command.Completion.TrySetCanceled(command.CancellationToken);
        }
        catch (BrokerException exception)
        {
            command.Completion.TrySetException(exception);
        }
        catch (Exception exception)
        {
            SetDegradedState(publish: true);
            command.Completion.TrySetException(new BrokerException(
                "platform_unavailable", "Windows audio is temporarily unavailable.", exception));
        }
    }

    private void Refresh(IWindowsAudioNativeAdapter adapter, bool publish)
    {
        try
        {
            var outputSnapshot = adapter.GetDefaultOutput();
            var output = outputSnapshot is not null && double.IsFinite(outputSnapshot.Volume)
                ? new AudioOutputSummary(Math.Clamp(outputSnapshot.Volume, 0, 1), outputSnapshot.IsMuted)
                : null;
            NativeAudioInputSnapshot? inputSnapshot = null;
            var inputReadFailed = false;
            try { inputSnapshot = adapter.GetDefaultInput(); }
            catch { inputReadFailed = true; }
            var input = inputSnapshot is not null && double.IsFinite(inputSnapshot.Volume)
                ? new AudioInputSummary(Math.Clamp(inputSnapshot.Volume, 0, 1), inputSnapshot.IsMuted)
                : null;
            IReadOnlyList<NativeAudioDeviceSnapshot> nativeDevices = [];
            var deviceReadFailed = false;
            try { nativeDevices = adapter.EnumerateDevices() ?? []; }
            catch { deviceReadFailed = true; }
            var deviceKeys = new Dictionary<string, NativeAudioDeviceSnapshot>(StringComparer.Ordinal);
            var seenNativeDevices = new HashSet<string>(StringComparer.Ordinal);
            var devices = new List<AudioDeviceSummary>(Math.Min(nativeDevices.Count, MaximumDevices));
            foreach (var device in nativeDevices)
            {
                if (devices.Count >= MaximumDevices || string.IsNullOrEmpty(device.NativeDeviceKey) ||
                    device.NativeDeviceKey.Length > MaximumNativeKeyLength ||
                    !seenNativeDevices.Add(device.NativeDeviceKey))
                    continue;
                if (!_deviceOpaqueIds.TryGetValue(device.NativeDeviceKey, out var deviceId))
                {
                    deviceId = $"device_{Guid.NewGuid():N}";
                    _deviceOpaqueIds.Add(device.NativeDeviceKey, deviceId);
                }
                deviceKeys.Add(deviceId, device);
                devices.Add(new AudioDeviceSummary(
                    deviceId,
                    SanitizeDeviceName(device.DisplayName, device.Direction),
                    device.Direction == NativeAudioDeviceDirection.Output
                        ? AudioDeviceDirection.Output
                        : AudioDeviceDirection.Input,
                    device.IsDefault));
            }
            foreach (var missing in _deviceOpaqueIds.Keys
                         .Where(key => !seenNativeDevices.Contains(key)).ToArray())
                _deviceOpaqueIds.Remove(missing);
            devices.Sort(static (left, right) =>
            {
                var direction = left.Direction.CompareTo(right.Direction);
                if (direction != 0) return direction;
                var current = right.IsDefault.CompareTo(left.IsDefault);
                return current != 0 ? current : string.Compare(
                    left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            var snapshots = adapter.EnumerateSessions() ?? [];
            var seenNativeKeys = new HashSet<string>(StringComparer.Ordinal);
            var summaries = new List<AudioSessionSummary>(Math.Min(snapshots.Count, MaximumSessions));
            var reverse = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var snapshot in snapshots)
            {
                if (summaries.Count >= MaximumSessions) break;
                if (!IsValidSnapshot(snapshot) || !seenNativeKeys.Add(snapshot.NativeSessionKey)) continue;
                if (!_opaqueIds.TryGetValue(snapshot.NativeSessionKey, out var opaqueId))
                {
                    opaqueId = $"audio_{Guid.NewGuid():N}";
                    _opaqueIds.Add(snapshot.NativeSessionKey, opaqueId);
                }
                reverse.Add(opaqueId, snapshot.NativeSessionKey);
                summaries.Add(new AudioSessionSummary(
                    opaqueId,
                    SanitizeDisplayName(snapshot.DisplayName),
                    Math.Clamp(snapshot.Volume, 0, 1),
                    snapshot.IsMuted,
                    snapshot.IsActive) { IsSharedWebView = snapshot.IsSharedWebView });
            }
            foreach (var missing in _opaqueIds.Keys.Where(key => !seenNativeKeys.Contains(key)).ToArray())
                _opaqueIds.Remove(missing);

            summaries.Sort(static (left, right) =>
            {
                var active = right.IsActive.CompareTo(left.IsActive);
                return active != 0 ? active : string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
            });
            var unavailable = adapter.IsDegraded;
            var outputUnavailable = adapter.IsOutputDegraded || output is null;
            var devicesUnavailable = deviceReadFailed || adapter.IsDeviceListDegraded;
            var inputUnavailable = inputReadFailed || adapter.IsInputDegraded || input is null;
            var sessionsChanged = false;
            var outputChanged = false;
            AudioSpatialSummary? spatial = null;
            try
            {
                var native = adapter.GetSpatialAudio();
                var outputDevice = devices.FirstOrDefault(device => device.Direction == AudioDeviceDirection.Output && device.IsDefault);
                if (native is not null && outputDevice is not null && !devicesUnavailable &&
                    deviceKeys.TryGetValue(outputDevice.DeviceId, out var endpoint) && endpoint.NativeDeviceKey == native.NativeDeviceKey)
                    spatial = new AudioSpatialSummary(outputDevice.DeviceId, native.IsSupported,
                        native.SelectedFormatId, native.ActiveFormatId, native.Formats.ToArray());
            }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            var spatialChanged = false;
            var devicesChanged = false;
            var inputChanged = false;
            lock (_stateGate)
            {
                sessionsChanged = !SessionsEqual(_sessions, summaries) ||
                    _snapshotUnavailable != unavailable;
                outputChanged = _output != output ||
                    _outputUnavailable != outputUnavailable;
                devicesChanged = !DevicesEqual(_devices, devices) ||
                    _devicesUnavailable != devicesUnavailable;
                inputChanged = _input != input || _inputUnavailable != inputUnavailable;
                spatialChanged = !SpatialEqual(_spatial, spatial);
                _spatial = spatial;
                _sessions = summaries.ToArray();
                _nativeKeysByOpaqueId = reverse;
                _output = output;
                if (_devices.FirstOrDefault(device => device.Direction == AudioDeviceDirection.Output && device.IsDefault)?.DeviceId !=
                    devices.FirstOrDefault(device => device.Direction == AudioDeviceDirection.Output && device.IsDefault)?.DeviceId)
                    _outputDeviceGeneration++;
                if (_devices.FirstOrDefault(device => device.Direction == AudioDeviceDirection.Input && device.IsDefault)?.DeviceId !=
                    devices.FirstOrDefault(device => device.Direction == AudioDeviceDirection.Input && device.IsDefault)?.DeviceId)
                    _inputDeviceGeneration++;
                _deviceKeysByOpaqueId = devicesUnavailable
                    ? new Dictionary<string, NativeAudioDeviceSnapshot>(StringComparer.Ordinal) : deviceKeys;
                _devices = devices.ToArray();
                _input = input;
            }
            _degraded = unavailable || outputUnavailable || devicesUnavailable || inputUnavailable;
            _snapshotUnavailable = unavailable;
            _outputUnavailable = outputUnavailable;
            _devicesUnavailable = devicesUnavailable;
            _inputUnavailable = inputUnavailable;
            if (publish && spatialChanged) _spatialEvents.Writer.TryWrite(new(spatial, spatial is not null));
            if (publish && sessionsChanged)
                _events.Writer.TryWrite(new AudioSessionsChangedEvent(
                    unavailable ? [] : summaries.ToArray(), !unavailable));
            if (publish && outputChanged)
                _outputEvents.Writer.TryWrite(new AudioOutputChangedEvent(
                    outputUnavailable ? null : output, !outputUnavailable));
            if (publish && devicesChanged)
                _deviceEvents.Writer.TryWrite(new AudioDevicesChangedEvent(
                    devicesUnavailable ? [] : devices.ToArray(), !devicesUnavailable));
            if (publish && inputChanged)
                _inputEvents.Writer.TryWrite(new AudioInputChangedEvent(
                    inputUnavailable ? null : input, !inputUnavailable));
        }
        catch
        {
            SetDegradedState(publish);
        }
    }

    private void SetDegradedState(bool publish)
    {
        bool sessionsChanged;
        bool outputChanged;
        bool devicesChanged;
        bool inputChanged;
        lock (_stateGate)
        {
            sessionsChanged = _sessions.Count != 0 || !_snapshotUnavailable;
            outputChanged = _output is not null || !_outputUnavailable;
            devicesChanged = _devices.Count != 0 || !_devicesUnavailable;
            inputChanged = _input is not null || !_inputUnavailable;
            _sessions = [];
            _nativeKeysByOpaqueId = new Dictionary<string, string>(StringComparer.Ordinal);
            _output = null;
            _spatial = null;
            _spatialEvents.Writer.TryWrite(new(null, false));
            _devices = [];
            _deviceKeysByOpaqueId = new Dictionary<string, NativeAudioDeviceSnapshot>(StringComparer.Ordinal);
            _outputDeviceGeneration++;
            _inputDeviceGeneration++;
            _input = null;
        }
        _degraded = true;
        _snapshotUnavailable = true;
        _outputUnavailable = true;
        _devicesUnavailable = true;
        _inputUnavailable = true;
        if (publish && sessionsChanged)
            _events.Writer.TryWrite(new AudioSessionsChangedEvent([], false));
        if (publish && outputChanged)
            _outputEvents.Writer.TryWrite(new AudioOutputChangedEvent(null, false));
        if (publish && devicesChanged)
            _deviceEvents.Writer.TryWrite(new AudioDevicesChangedEvent([], false));
        if (publish && inputChanged)
            _inputEvents.Writer.TryWrite(new AudioInputChangedEvent(null, false));
    }

    private async Task DispatchEventsAsync()
    {
        await foreach (var change in _events.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            var platformEvent = new BrokerPlatformEvent(
                PlatformCapabilities.AudioSessionsReadV1,
                PlatformCapabilities.AudioSessionsChanged,
                change);
            var handlers = EventPublished;
            if (handlers is null) continue;
            foreach (EventHandler<BrokerPlatformEvent> handler in handlers.GetInvocationList())
            {
                try { handler(this, platformEvent); }
                catch { }
            }
        }
    }

    private async Task DispatchOutputEventsAsync()
    {
        await foreach (var change in _outputEvents.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            var platformEvent = new BrokerPlatformEvent(
                PlatformCapabilities.AudioOutputReadV1,
                PlatformCapabilities.AudioOutputChanged,
                change);
            var handlers = EventPublished;
            if (handlers is null) continue;
            foreach (EventHandler<BrokerPlatformEvent> handler in handlers.GetInvocationList())
            {
                try { handler(this, platformEvent); }
                catch { }
            }
        }
    }

    private static bool SpatialEqual(AudioSpatialSummary? a, AudioSpatialSummary? b) =>
        ReferenceEquals(a, b) || a is not null && b is not null && a.DeviceId == b.DeviceId &&
        a.IsSupported == b.IsSupported && a.SelectedFormatId == b.SelectedFormatId && a.ActiveFormatId == b.ActiveFormatId &&
        a.Formats.SequenceEqual(b.Formats);

    private async Task DispatchSpatialEventsAsync()
    {
        await foreach (var change in _spatialEvents.Reader.ReadAllAsync().ConfigureAwait(false))
            PublishEvent(PlatformCapabilities.AudioSpatialReadV1, PlatformCapabilities.AudioSpatialChanged, change);
    }

    private async Task DispatchDeviceEventsAsync()
    {
        await foreach (var change in _deviceEvents.Reader.ReadAllAsync().ConfigureAwait(false))
            PublishEvent(PlatformCapabilities.AudioDevicesReadV1,
                PlatformCapabilities.AudioDevicesChanged, change);
    }

    private async Task DispatchInputEventsAsync()
    {
        await foreach (var change in _inputEvents.Reader.ReadAllAsync().ConfigureAwait(false))
            PublishEvent(PlatformCapabilities.AudioInputReadV1,
                PlatformCapabilities.AudioInputChanged, change);
    }

    private void PublishEvent(string capabilityId, string eventType, object payload)
    {
        var platformEvent = new BrokerPlatformEvent(capabilityId, eventType, payload);
        var handlers = EventPublished;
        if (handlers is null) return;
        foreach (EventHandler<BrokerPlatformEvent> handler in handlers.GetInvocationList())
        {
            try { handler(this, platformEvent); }
            catch { }
        }
    }

    private static bool IsValidSnapshot(NativeAudioSessionSnapshot snapshot) =>
        !string.IsNullOrEmpty(snapshot.NativeSessionKey) &&
        snapshot.NativeSessionKey.Length <= MaximumNativeKeyLength &&
        double.IsFinite(snapshot.Volume);

    private static string SanitizeDisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Application audio";
        if (LooksLikePath(value)) return "Application audio";
        var builder = new StringBuilder(Math.Min(value.Length, MaximumDisplayNameLength));
        var pendingSpace = false;
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsControl(rune)) continue;
            if (Rune.IsWhiteSpace(rune))
            {
                pendingSpace = builder.Length != 0;
                continue;
            }
            var runeLength = rune.Utf16SequenceLength;
            var requiredLength = builder.Length + runeLength + (pendingSpace ? 1 : 0);
            if (requiredLength > MaximumDisplayNameLength) break;
            if (pendingSpace) builder.Append(' ');
            builder.Append(rune.ToString());
            pendingSpace = false;
        }
        var sanitized = builder.ToString();
        if (sanitized.Length == 0) return "Application audio";
        return sanitized;
    }

    private static string SanitizeDeviceName(string? value, NativeAudioDeviceDirection direction)
    {
        var sanitized = SanitizeDisplayName(value);
        return sanitized == "Application audio"
            ? direction == NativeAudioDeviceDirection.Output ? "Audio output" : "Microphone"
            : sanitized;
    }

    private static bool LooksLikePath(string value) =>
        value.StartsWith("\\\\", StringComparison.Ordinal) ||
        value[0] == '/' ||
        value.Contains(":\\", StringComparison.Ordinal) ||
        value.Contains(":/", StringComparison.Ordinal);

    private static bool SessionsEqual(
        IReadOnlyList<AudioSessionSummary> left,
        IReadOnlyList<AudioSessionSummary> right) => left.Count == right.Count &&
        left.Zip(right).All(pair => pair.First == pair.Second);

    private static bool DevicesEqual(
        IReadOnlyList<AudioDeviceSummary> left,
        IReadOnlyList<AudioDeviceSummary> right) => left.Count == right.Count &&
        left.Zip(right).All(pair => pair.First == pair.Second);

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposeStarted) != 0)
            throw new ObjectDisposedException(nameof(WindowsAudioPlatformBackend));
    }

    public async ValueTask DisposeAsync()
    {
        Task threadExited;
        Task eventPump;
        lock (_startGate)
        {
            if (Interlocked.Exchange(ref _disposeStarted, 1) != 0) return;
            _commands.CompleteAdding();
            if (_started == 0)
            {
                _events.Writer.TryComplete();
                _outputEvents.Writer.TryComplete();
                _deviceEvents.Writer.TryComplete();
                _spatialEvents.Writer.TryComplete();
                _inputEvents.Writer.TryComplete();
                _ready.TrySetResult();
                _threadExited.TrySetResult();
            }
            threadExited = _threadExited.Task;
            eventPump = _eventPump;
        }
        await threadExited.ConfigureAwait(false);
        await eventPump.ConfigureAwait(false);
        _commands.Dispose();
    }

    private abstract record AudioCommand;
    private sealed record RefreshCommand : AudioCommand
    {
        public static RefreshCommand Instance { get; } = new();
    }

    private sealed record RetryRefreshCommand(CancellationToken CancellationToken) : AudioCommand
    {
        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record ControlCommand(
        string? SessionId,
        AudioControlTarget Target,
        double? Volume,
        bool? IsMuted,
        CancellationToken CancellationToken) : AudioCommand
    {
        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public long DeviceGeneration { get; set; }
        public string? FormatId { get; init; }
    }

    private enum AudioControlTarget
    {
        Session,
        Output,
        Input,
        Spatial,
        OutputDevice,
        InputDevice,
    }
}
