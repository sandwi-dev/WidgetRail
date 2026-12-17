using System.Text.Json;
using System.Threading.Channels;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformBroker;

public sealed class BrokerEventSubscription : IAsyncDisposable
{
    private readonly Channel<BrokerEventEnvelope> _events = Channel.CreateBounded<BrokerEventEnvelope>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = false,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
    private readonly object _gate = new();
    private BrokerLifecycleState _lifecycle;
    private BrokerEventEnvelope? _pending;
    private bool _revoked;

    internal BrokerEventSubscription(
        string capabilityId,
        string eventType,
        BrokerLifecycleState lifecycle)
    {
        CapabilityId = capabilityId;
        EventType = eventType;
        _lifecycle = lifecycle;
    }

    public string CapabilityId { get; }
    public string EventType { get; }
    public bool IsRevoked { get { lock (_gate) return _revoked; } }

    public async ValueTask<BrokerEventEnvelope> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_revoked)
                throw new BrokerException("capability_revoked", "Capability subscription was revoked.");
        }
        try
        {
            return await _events.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException exception)
        {
            throw new BrokerException("capability_revoked", "Capability subscription was revoked.", exception);
        }
    }

    internal void Publish(BrokerEventEnvelope envelope)
    {
        lock (_gate)
        {
            if (_revoked) return;
            if (_lifecycle is BrokerLifecycleState.Visible or BrokerLifecycleState.Interactive)
                _events.Writer.TryWrite(envelope);
            else
                _pending = envelope;
        }
    }

    internal void SetLifecycle(BrokerLifecycleState state)
    {
        lock (_gate)
        {
            if (_revoked) return;
            _lifecycle = state;
            if (state is BrokerLifecycleState.Background or BrokerLifecycleState.Destroying)
            {
                while (_events.Reader.TryRead(out var queued)) _pending = queued;
                if (state == BrokerLifecycleState.Destroying) RevokeLocked();
            }
            else if (_pending is not null)
            {
                _events.Writer.TryWrite(_pending);
                _pending = null;
            }
        }
    }

    internal void Revoke()
    {
        lock (_gate) RevokeLocked();
    }

    private void RevokeLocked()
    {
        if (_revoked) return;
        _revoked = true;
        _pending = null;
        while (_events.Reader.TryRead(out _)) { }
        _events.Writer.TryComplete();
    }

    public ValueTask DisposeAsync()
    {
        Revoke();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Identity-bound broker session. Every operation rechecks its host-owned
/// authority set, capability shape, and lifecycle before reaching a backend;
/// manifest capabilities additionally require durable consent.
/// </summary>
public sealed partial class PlatformCapabilityBroker : IAsyncDisposable
{
    public static readonly TimeSpan MaximumDashboardGestureLifetime = TimeSpan.FromSeconds(2);
    public const int MaximumDashboardGestureAuthorities = 16;
    internal const int MaximumAppLibraryPageSize = 64;
    internal const int MaximumResolvedAppLibraryItems = 64;
    private readonly BrokerWidgetIdentity _identity;
    private readonly HashSet<string> _declaredCapabilities;
    private readonly HashSet<string> _hostGrantedCapabilities;
    private readonly ConsentStore _consentStore;
    private readonly IPlatformBrokerBackend _backend;
    private readonly AudioCapabilityDomain _audioDomain;
    private readonly NetworkCapabilityDomain _networkDomain;
    private readonly AppLibraryCapabilityDomain _appLibraryDomain;
    private readonly PowerCapabilityDomain _powerDomain;
    private readonly PerformanceCapabilityDomain _performanceDomain;
    private readonly DisplayProfilesCapabilityDomain _displayProfilesDomain;
    private readonly MediaCapabilityDomain _mediaDomain;
    private readonly PrivateSecretCapabilityDomain _privateSecretDomain;
    private readonly PrivateStateCapabilityDomain _privateStateDomain;
    private readonly WindowCaptureCapabilityDomain _captureDomain;
    private readonly FileCapabilityDomain? _fileDomain;
    private readonly ProviderDocumentCapabilityDomain _documentDomain;
    private readonly PermissionCapabilityDomain _permissionDomain;
    private readonly MarketplaceCapabilityDomain _marketplaceDomain;
    private readonly ControllerMappingCapabilityDomain _mappingDomain;
    private readonly NotificationCapabilityDomain _notificationDomain;
    private readonly ActivityCapabilityDomain _activityDomain;
    private readonly WidgetSummaryExchange? _summaries;
    private readonly WebSessionRegistry.Owner? _summaryWebOwner;
    private readonly WidgetSummaryExchange.Publication? _publication;
    private readonly WidgetSummaryExchange.Reader? _summaryReader;
    private readonly WebSessionCapabilityDomain _webSessionDomain;
    private readonly object _gate = new();
    private readonly List<BrokerEventSubscription> _subscriptions = [];
    private readonly HashSet<RequestLease> _requestLeases = [];
    private readonly HashSet<string> _revokedCapabilities = new(StringComparer.Ordinal);
    private readonly Dictionary<DashboardGestureKey, DashboardGestureAuthority>
        _dashboardGestureAuthorities = [];
    private readonly SemaphoreSlim _loopbackGate = new(2, 2);
    private long _lastDashboardGestureSequence;
    private BrokerLifecycleState _lifecycle = BrokerLifecycleState.Created;
    private long _eventSequence;
    private bool _disposed;

    public PlatformCapabilityBroker(
        BrokerWidgetIdentity authenticatedIdentity,
        IEnumerable<string> declaredCapabilities,
        ConsentStore consentStore,
        IPlatformBrokerBackend backend,
        IEnumerable<string>? hostGrantedCapabilities = null)
        : this(
            authenticatedIdentity, declaredCapabilities, consentStore, backend,
            hostGrantedCapabilities, AppLibrarySavedIdIssuer.Shared)
    {
    }

    internal PlatformCapabilityBroker(
        BrokerWidgetIdentity authenticatedIdentity,
        IEnumerable<string> declaredCapabilities,
        ConsentStore consentStore,
        IPlatformBrokerBackend backend,
        IEnumerable<string>? hostGrantedCapabilities,
        IAppLibrarySavedIdIssuer appLibrarySavedIdIssuer,
        AppLibraryArtworkRegistry.AppLibraryArtworkSession? appLibraryArtwork = null,
        Func<MarketplaceCommand,CancellationToken,ValueTask<MarketplaceSnapshot>>? marketplace = null,
        Func<WidgetNotificationCommand, CancellationToken, ValueTask<WidgetNotificationReceipt>>? notifications = null,
        Func<WidgetActivity, CancellationToken, ValueTask<WidgetActivityReceipt>>? activity = null,
        Func<WebSessionCommand, CancellationToken, ValueTask<WebSessionReply>>? webSessions = null,
        WebSessionRegistry.Owner? webSessionOwner = null,
        WidgetSummaryExchange? summaries = null,
        Func<ControllerMappingCommand, CancellationToken, ValueTask<ControllerMappingSnapshot>>? controllerMapping = null,
        Func<WidgetBackgroundWork, bool>? backgroundWork = null)
    {
        _identity = authenticatedIdentity ?? throw new ArgumentNullException(nameof(authenticatedIdentity));
        _identity.Validate();
        ArgumentNullException.ThrowIfNull(declaredCapabilities);
        _declaredCapabilities = new HashSet<string>(declaredCapabilities, StringComparer.Ordinal);
        _hostGrantedCapabilities = new HashSet<string>(
            hostGrantedCapabilities ?? [], StringComparer.Ordinal);
        if (_declaredCapabilities.Any(capability =>
                !PlatformCapabilities.IsManifestDeclarable(capability)) ||
            _hostGrantedCapabilities.Any(capability =>
                !PlatformCapabilities.IsHostGranted(capability)) ||
            _declaredCapabilities.Count + _hostGrantedCapabilities.Count == 0)
            throw new BrokerException(
                "invalid_declaration", "Broker capability authorities are empty or unsupported.");
        _consentStore = consentStore ?? throw new ArgumentNullException(nameof(consentStore));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        ArgumentNullException.ThrowIfNull(appLibrarySavedIdIssuer);
        _audioDomain = new AudioCapabilityDomain(_backend);
        _networkDomain = new NetworkCapabilityDomain(_backend);
        _appLibraryDomain = new AppLibraryCapabilityDomain(
            _backend, _identity, appLibrarySavedIdIssuer, appLibraryArtwork,
            new AppLibraryContinuityStore(_consentStore.RootDirectory));
        _powerDomain = new PowerCapabilityDomain(_backend);
        _performanceDomain = new PerformanceCapabilityDomain(_backend);
        _displayProfilesDomain = new DisplayProfilesCapabilityDomain(_backend);
        _mediaDomain = new MediaCapabilityDomain(_backend);
        _privateSecretDomain = new PrivateSecretCapabilityDomain(_backend, _identity);
        _privateStateDomain = new PrivateStateCapabilityDomain(_backend, _identity);
        _captureDomain = new(_identity, _backend.CaptureLibrary, webSessionOwner, _backend.CaptureReplay);
        if (_hostGrantedCapabilities.Contains(PlatformCapabilities.FilesReadV1)) _fileDomain = new(_identity,_captureDomain.ResolveForHost);
        _documentDomain = new(_identity);
        _permissionDomain = new(_identity, _declaredCapabilities, _consentStore, RefreshConsentAsync,
            locallyRevoked: id => { lock (_gate) return _revokedCapabilities.Contains(id); });
        _marketplaceDomain = new(marketplace);
        _mappingDomain = new(_identity, controllerMapping);
        _notificationDomain = new(notifications);
        _activityDomain = new(activity, backgroundWork);
        _summaries = summaries;
        _summaryWebOwner = webSessionOwner;
        if (_declaredCapabilities.Contains(PlatformCapabilities.WidgetSummaryPublishV1) || _hostGrantedCapabilities.Contains(PlatformCapabilities.WidgetSummaryServiceV1))
            _publication = summaries?.Register(_identity);
        if (summaries is not null && _declaredCapabilities.Any(id => id == PlatformCapabilities.WidgetSummaryReadV1 || WidgetSummaryScope.Provider(id) is not null))
        {
            _summaryReader = new(_identity);
            summaries.Changed += OnSummaryChanged;
        }
        _webSessionDomain = new(webSessions);
        _backend.EventPublished += OnBackendEvent;
        if (_backend.CaptureLibrary is { } captureLibrary) captureLibrary.Changed += OnCaptureLibraryChanged;
        if (_backend.CaptureReplay is { } replay) replay.Changed += OnReplayChanged;
    }

    public BrokerLifecycleState Lifecycle { get { lock (_gate) return _lifecycle; } }

    public void SetLifecycle(BrokerLifecycleState lifecycle)
    {
        if (!Enum.IsDefined(lifecycle))
            throw new BrokerException("invalid_lifecycle", "Broker lifecycle is invalid.");
        List<RequestLease> canceled = [];
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_lifecycle == BrokerLifecycleState.Destroying)
                throw new BrokerException("invalid_lifecycle", "Destroying broker cannot transition.");
            if (_lifecycle != lifecycle) ClearDashboardGestureAuthoritiesLocked();
            if (_lifecycle != lifecycle) _appLibraryDomain.CancelLaunchHandoff();
            _lifecycle = lifecycle;
            _permissionDomain.SetLifecycle(lifecycle);
            foreach (var subscription in _subscriptions) subscription.SetLifecycle(lifecycle);
            foreach (var lease in _requestLeases)
            {
                if (!IsLifecycleAllowed(lease, lifecycle))
                {
                    lease.MarkCanceledLocked("lifecycle_denied");
                    canceled.Add(lease);
                }
            }
        }
        foreach (var lease in canceled) lease.SignalCancellation();
        if (lifecycle == BrokerLifecycleState.Destroying)
        {
            _summaries?.Clear(_publication, retire: true);
            _summaries?.Forget(_summaryReader);
        }
    }

    /// <summary>
    /// Installs a trusted-host-only, single-use authority for one exact control
    /// operation while the widget remains Visible. Workers cannot reach this
    /// method through broker IPC.
    /// </summary>
    public void GrantDashboardGestureAuthority(
        string capabilityId,
        string operationId,
        long inputSequence,
        long snapshotSequence,
        TimeSpan validFor) => GrantDashboardGestureAuthority(capabilityId, operationId, inputSequence, snapshotSequence, validFor, null);

    public void GrantDashboardGestureAuthority(string capabilityId, string operationId, long inputSequence,
        long snapshotSequence, TimeSpan validFor, WidgetRail.WidgetProtocol.TrayMediaCommand? trayCommand) => GrantDashboardGestureAuthority(
            capabilityId, operationId, inputSequence, snapshotSequence, validFor, trayCommand, null);

    public void GrantDashboardGestureAuthority(string capabilityId, string operationId, long inputSequence,
        long snapshotSequence, TimeSpan validFor, WidgetRail.WidgetProtocol.TrayMediaCommand? trayCommand,
        WidgetRail.WidgetProtocol.TrayCaptureCommand? captureCommand) => GrantDashboardGestureAuthority(
            capabilityId, operationId, inputSequence, snapshotSequence, validFor, trayCommand, captureCommand, null);

    internal void GrantDashboardGestureAuthority(string capabilityId, string operationId, long inputSequence,
        long snapshotSequence, TimeSpan validFor, WidgetRail.WidgetProtocol.TrayMediaCommand? trayCommand,
        WidgetRail.WidgetProtocol.TrayCaptureCommand? captureCommand, HostActionCompletion? hostCompletion)
    {
        if (!PlatformCapabilities.TryGet(capabilityId, out var capability) ||
            capability.KindForOperation(operationId) != BrokerCapabilityKind.Control ||
            !capability.Operations.Contains(operationId) ||
            !(captureCommand is null ? capability.AllowsDashboardGestureForOperation(operationId) :
                captureCommand.IsWellFormed() && trayCommand is null && capability.Id == PlatformCapabilities.WindowCaptureV1 &&
                operationId == captureCommand.Operation))
            throw new BrokerException(
                "unsupported_capability", "Dashboard authority requires a supported control operation.");
        if (!_declaredCapabilities.Contains(capabilityId))
            throw new BrokerException(
                "capability_not_declared", "Dashboard authority capability was not declared.");
        if (inputSequence <= 0 || snapshotSequence <= 0)
            throw new BrokerException("invalid_gesture", "Dashboard gesture sequences must be positive.");
        if (validFor <= TimeSpan.Zero || validFor > MaximumDashboardGestureLifetime)
            throw new BrokerException("invalid_gesture", "Dashboard gesture lifetime is invalid.");

        lock (_gate)
        {
            ThrowIfDisposed();
            if (trayCommand is not null && capabilityId != PlatformCapabilities.MediaSessionsControlV1)
                throw new BrokerException("unsupported_capability", "This operation does not support tray gestures.");
            if (_lifecycle != BrokerLifecycleState.Visible && !((trayCommand is not null || captureCommand is not null) && _lifecycle == BrokerLifecycleState.Background))
                throw new BrokerException(
                    "lifecycle_denied", "Dashboard authority is available only while Visible.");
            if (inputSequence <= _lastDashboardGestureSequence)
                throw new BrokerException("gesture_replayed", "Dashboard gesture sequence was replayed.");
            _lastDashboardGestureSequence = inputSequence;
            RemoveExpiredDashboardGestureAuthoritiesLocked();
            if (_dashboardGestureAuthorities.Count >= MaximumDashboardGestureAuthorities)
                throw new BrokerException(
                    "gesture_limit", "Too many dashboard gesture authorities are pending.");
            var expiresAt = System.Diagnostics.Stopwatch.GetTimestamp() +
                (long)Math.Ceiling(validFor.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
            var key = new DashboardGestureKey(inputSequence, snapshotSequence);
            var authority = new DashboardGestureAuthority(
                capabilityId, operationId, expiresAt) { TrayCommand = trayCommand, CaptureCommand = captureCommand, HostCompletion = hostCompletion };
            authority.ExpiryTimer = new Timer(
                _ => ExpireDashboardGestureAuthority(key), null,
                validFor, Timeout.InfiniteTimeSpan);
            _dashboardGestureAuthorities.Add(key, authority);
        }
    }

    public void RevokeDashboardGestureAuthority(long inputSequence)
    {
        lock (_gate)
        {
            var key = _dashboardGestureAuthorities.Keys.FirstOrDefault(
                candidate => candidate.InputSequence == inputSequence);
            if (key.InputSequence == inputSequence)
                RemoveDashboardGestureAuthorityLocked(key);
        }
    }

    public async Task<BrokerResponseEnvelope> HandleAsync(
        ReadOnlyMemory<byte> requestUtf8,
        CancellationToken cancellationToken = default)
    {
        BrokerRequestEnvelope? request = null;
        try
        {
            request = BrokerJson.ParseRequest(requestUtf8.Span);
            var payload = await ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
            return new(BrokerJson.ProtocolVersion, request.RequestId, true, payload, null);
        }
        catch (BrokerException exception)
        {
            return new(BrokerJson.ProtocolVersion, request?.RequestId ?? 0, false, null, exception.Code);
        }
    }

    public async Task<JsonElement> ExecuteAsync(
        BrokerRequestEnvelope request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ThrowIfDisposed();
        }
        if (request.Widget != _identity)
            throw new BrokerException("identity_mismatch", "Broker request identity does not match its channel.");
        var capability = await AuthorizeAsync(request.CapabilityId, request.Operation,
            cancellationToken).ConfigureAwait(false);
        using var lease = CreateRequestLease(capability, request, cancellationToken);
        try
        {
            lease.ThrowIfBrokerCanceled();
            return await ExecuteAuthorizedAsync(request, lease).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(
                "The broker request was canceled by its caller.", exception, cancellationToken);
        }
        catch (OperationCanceledException exception) when (lease.CancellationCode is { } code)
        {
            throw new BrokerException(code,
                code == "capability_revoked"
                    ? "Capability permission was revoked while the request was running."
                    : "Capability became unavailable in this lifecycle while the request was running.",
                exception);
        }
    }

    private async Task<JsonElement> ExecuteAuthorizedAsync(
        BrokerRequestEnvelope request,
        RequestLease lease)
    {
        // Authorization, lease admission, lifecycle, revocation, and gesture
        // authority have already linearized in this broker. Domain handlers
        // receive only that admitted request and its exact lease token.
        lease.ThrowIfBrokerCanceled();
        var requestToken = lease.Token;
        return BrokerCapabilityDomains.Resolve(request.CapabilityId) switch
        {
            BrokerCapabilityDomain.Pinning => PinningCapabilityDomain.Admit(request.Operation,request.Payload),
            BrokerCapabilityDomain.Files => await (_fileDomain??throw new BrokerException("permission_denied","File references are unavailable.")).ExecuteAsync(request.Operation,request.Payload,requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.WebSessions => await _webSessionDomain.ExecuteAsync(request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Activity => await _activityDomain.ExecuteAsync(request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Summaries when _summaries is not null && _summaryReader is not null && request.Operation == "summary.read" =>
                _summaries.Read(_summaryReader, request.CapabilityId, request.Payload, requestToken),
            BrokerCapabilityDomain.Summaries when _summaries is not null && _publication is not null && request.Operation == "summary.check-reader" =>
                await _summaries.CheckReaderAsync(_publication, request.Payload, _consentStore, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Summaries when _summaries is not null && _publication is not null && request.Operation == "summary.select-pin" =>
                _summaries.SelectPin(_publication, request.Payload),
            BrokerCapabilityDomain.Summaries when request.Operation == "summary.microphone" =>
                await RequestSummaryMicrophoneAsync(request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Summaries when _summaries is not null && _publication is not null && request.Operation == "summary.publish" =>
                _summaries.Publish(_publication, request.Payload, requestToken),
            BrokerCapabilityDomain.Notifications => await _notificationDomain.ExecuteAsync(request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Permissions => await _permissionDomain.ExecuteAsync(request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.ControllerProfiles => await _mappingDomain.ExecuteAsync(request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Marketplace => await _marketplaceDomain.ExecuteAsync(request.Operation,request.Payload,requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Performance => await _performanceDomain.ExecuteAsync(request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.ProviderDocuments => _documentDomain.Execute(request.Operation, request.Payload, requestToken),
            BrokerCapabilityDomain.WindowCapture => await ExecuteCaptureDomainAsync(request, lease).ConfigureAwait(false),
            BrokerCapabilityDomain.Displays =>
                await _displayProfilesDomain.ExecuteAsync(request.Operation, request.Payload, _identity, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Power =>
                await _powerDomain.ExecuteAsync(request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Audio =>
                await _audioDomain.ExecuteAsync(
                    request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Network =>
                await _networkDomain.ExecuteAsync(
                    request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.AppLibrary =>
                await _appLibraryDomain.ExecuteAsync(
                    request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Media =>
                await _mediaDomain.ExecuteAsync(
                    request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.Loopback =>
                await ExecuteLoopbackAsync(request, lease).ConfigureAwait(false),
            BrokerCapabilityDomain.PrivateSecrets =>
                await _privateSecretDomain.ExecuteAsync(
                    request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            BrokerCapabilityDomain.PrivateState =>
                await _privateStateDomain.ExecuteAsync(
                    request.Operation, request.Payload, requestToken).ConfigureAwait(false),
            _ => throw new BrokerException(
                "unsupported_operation", "Broker operation is unsupported."),
        };
    }
    public async Task<BrokerEventSubscription> SubscribeAsync(
        string capabilityId,
        string eventType,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
        }
        var capability = await AuthorizeAsync(capabilityId, operation: null,
            cancellationToken).ConfigureAwait(false);
        if (capability.Kind != BrokerCapabilityKind.Read || !capability.Events.Contains(eventType))
            throw new BrokerException("unsupported_event", "Capability event is unsupported.");
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_revokedCapabilities.Contains(capabilityId))
                throw new BrokerException("capability_revoked", "Capability permission was revoked.");
            DemandLifecycle(capability, BrokerCapabilityKind.Read, _lifecycle);
            var subscription = new BrokerEventSubscription(capabilityId, eventType, _lifecycle);
            _subscriptions.Add(subscription);
            return subscription;
        }
    }

    /// <summary>Reconciles durable consent after a UI or another process changes it.</summary>
    public async Task RefreshConsentAsync(CancellationToken cancellationToken = default)
    {
        ConsentDocument document;
        try
        {
            document = await _consentStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is BrokerException or IOException or
                                          UnauthorizedAccessException or System.Security.SecurityException)
        {
            RevokeSubscriptions();
            return;
        }

        var granted = document.Entries.Where(entry =>
                entry.PackageId == _identity.PackageId &&
                entry.PublisherId == _identity.PublisherId &&
                entry.Decision == ConsentDecision.Grant)
            .Select(entry => entry.CapabilityId)
            .ToHashSet(StringComparer.Ordinal);
        List<RequestLease> canceled = [];
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _revokedCapabilities.Clear();
            foreach (var capabilityId in _declaredCapabilities)
            {
                if (!granted.Contains(capabilityId)) _revokedCapabilities.Add(capabilityId);
            }
            foreach (var subscription in _subscriptions)
            {
                if (_revokedCapabilities.Contains(subscription.CapabilityId)) subscription.Revoke();
            }
            foreach (var lease in _requestLeases)
            {
                if (_revokedCapabilities.Contains(lease.CapabilityId))
                {
                    lease.MarkCanceledLocked("capability_revoked");
                    canceled.Add(lease);
                }
            }
            foreach (var entry in _dashboardGestureAuthorities.ToArray())
            {
                if (_revokedCapabilities.Contains(entry.Value.CapabilityId))
                    RemoveDashboardGestureAuthorityLocked(entry.Key);
            }
        }
        foreach (var lease in canceled) lease.SignalCancellation();
        if (!granted.Contains(PlatformCapabilities.WindowCaptureV1)) _captureDomain.Revoke(PlatformCapabilities.WindowCaptureV1);
        if (!granted.Contains(PlatformCapabilities.CaptureLibraryReadV1)) _captureDomain.Revoke(PlatformCapabilities.CaptureLibraryReadV1);
        if (!granted.Contains(PlatformCapabilities.CaptureLibrarySaveV1)) _captureDomain.Revoke(PlatformCapabilities.CaptureLibrarySaveV1);
        if (!granted.Contains(PlatformCapabilities.ProviderDocumentsV1)) _documentDomain.Revoke();
        if (_declaredCapabilities.Contains(PlatformCapabilities.WidgetSummaryPublishV1) && !granted.Contains(PlatformCapabilities.WidgetSummaryPublishV1)) _summaries?.Clear(_publication);
        _summaries?.Forget(_summaryReader, granted);
    }

    internal void RevokeSubscriptions()
    {
        List<RequestLease> canceled = [];
        lock (_gate)
        {
            foreach (var capabilityId in _declaredCapabilities)
                _revokedCapabilities.Add(capabilityId);
            foreach (var subscription in _subscriptions) subscription.Revoke();
            foreach (var lease in _requestLeases)
            {
                lease.MarkCanceledLocked("capability_revoked");
                canceled.Add(lease);
            }
            ClearDashboardGestureAuthoritiesLocked();
        }
        foreach (var lease in canceled) lease.SignalCancellation();
        _captureDomain.Dispose();
        _fileDomain?.Dispose();
        _documentDomain.Revoke();
        _permissionDomain.CancelPending();
        _summaries?.Clear(_publication);
        _summaries?.Forget(_summaryReader);
    }

    private async Task<BrokerCapabilityDefinition> AuthorizeAsync(
        string capabilityId,
        string? operation,
        CancellationToken cancellationToken)
    {
        if (!PlatformCapabilities.TryGet(capabilityId, out var capability) ||
            (operation is not null && !capability.Operations.Contains(operation)))
            throw new BrokerException("unsupported_capability", "Capability or operation is unsupported.");
        if (!_declaredCapabilities.Contains(capabilityId))
        {
            if (!_hostGrantedCapabilities.Contains(capabilityId) ||
                capability.AccessPolicy != BrokerCapabilityAccessPolicy.HostGranted)
                throw new BrokerException(
                    "capability_not_declared", "Capability was not authorized for this widget channel.");
            return capability;
        }
        if (capability.AccessPolicy != BrokerCapabilityAccessPolicy.ManifestConsent)
            throw new BrokerException(
                "invalid_declaration", "Host-granted services cannot be manifest-declared.");
        var decision = await _consentStore.GetDecisionAsync(
            _identity, capabilityId, cancellationToken).ConfigureAwait(false);
        if (decision != ConsentDecision.Grant)
            throw new BrokerException("permission_denied", "Capability permission was denied.");
        return capability;
    }

    private static void DemandLifecycle(
        BrokerCapabilityDefinition capability,
        BrokerCapabilityKind kind,
        BrokerLifecycleState lifecycle, string? operation = null)
    {
        var allowed = capability.AllowsBackgroundForOperation(operation)
            ? lifecycle is BrokerLifecycleState.Background or
                BrokerLifecycleState.Visible or BrokerLifecycleState.Interactive
            : kind == BrokerCapabilityKind.Control
            ? lifecycle == BrokerLifecycleState.Interactive
            : lifecycle is BrokerLifecycleState.Visible or BrokerLifecycleState.Interactive;
        if (!allowed)
            throw new BrokerException("lifecycle_denied", "Capability is unavailable in this lifecycle.");
    }

    private static bool IsLifecycleAllowed(
        RequestLease lease, BrokerLifecycleState lifecycle) =>
        lease.AllowsLifecycleContinuation && lifecycle is
            BrokerLifecycleState.Background or
            BrokerLifecycleState.Visible or
            BrokerLifecycleState.Interactive
            ? true
            : lease.AllowsBackground
            ? lifecycle is BrokerLifecycleState.Background or
                BrokerLifecycleState.Visible or BrokerLifecycleState.Interactive
            : lease.Kind == BrokerCapabilityKind.Control
            ? lifecycle == BrokerLifecycleState.Interactive ||
                lease.DashboardGestureAuthorized && (lifecycle == BrokerLifecycleState.Visible || lease.TrayGestureAuthorized && lifecycle == BrokerLifecycleState.Background)
            : lifecycle is BrokerLifecycleState.Visible or BrokerLifecycleState.Interactive;

    private RequestLease CreateRequestLease(
        BrokerCapabilityDefinition capability,
        BrokerRequestEnvelope request,
        CancellationToken callerCancellation,
        bool continueAdmittedOperation = false)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_revokedCapabilities.Contains(capability.Id))
                throw new BrokerException("capability_revoked", "Capability permission was revoked.");
            var dashboardGestureAuthorized = false;
            var operationKind = capability.KindForOperation(request.Operation);
            WidgetRail.WidgetProtocol.TrayCaptureCommand? captureCommand = null;
            HostActionCompletion? hostCompletion = null;
            var captureGesture = capability.Id == PlatformCapabilities.WindowCaptureV1 && request.GestureInputSequence.HasValue;
            if (captureGesture || operationKind == BrokerCapabilityKind.Control &&
                capability.AllowsDashboardGestureForOperation(request.Operation) &&
                (_lifecycle == BrokerLifecycleState.Visible || _lifecycle == BrokerLifecycleState.Background &&
                    capability.Id == PlatformCapabilities.MediaSessionsControlV1 && request.GestureInputSequence.HasValue))
            {
                if (request.GestureInputSequence is not { } inputSequence ||
                    request.GestureSnapshotSequence is not { } snapshotSequence)
                    throw new BrokerException(
                        "lifecycle_denied", "Capability is unavailable in this lifecycle.");
                var key = new DashboardGestureKey(inputSequence, snapshotSequence);
                if (!_dashboardGestureAuthorities.TryGetValue(key, out var authority) ||
                    authority.IsExpired ||
                    !string.Equals(authority.CapabilityId, capability.Id, StringComparison.Ordinal) ||
                    !string.Equals(authority.OperationId, request.Operation, StringComparison.Ordinal))
                {
                    if (authority?.IsExpired == true)
                        RemoveDashboardGestureAuthorityLocked(key);
                    throw new BrokerException(
                        "lifecycle_denied", "Capability is unavailable in this lifecycle.");
                }
                captureCommand = authority.CaptureCommand;
                hostCompletion = authority.HostCompletion;
                if (captureGesture && (captureCommand is null || _lifecycle is not (BrokerLifecycleState.Background or BrokerLifecycleState.Visible)))
                    throw new BrokerException("lifecycle_denied", "The capture gesture is no longer current.");
                dashboardGestureAuthorized = true;
                RemoveDashboardGestureAuthorityLocked(key);
                if (authority.TrayCommand is { } expected)
                {
                    var actual = BrokerJson.ParsePayload<ControlMediaSessionRequest>(request.Payload);
                    if (actual.SessionId != expected.SessionId || actual.Command.ToString() != expected.Command)
                        throw new BrokerException("lifecycle_denied", "Media session or command changed after the tray gesture.");
                }
            }
            else
            {
                DemandLifecycle(capability, operationKind, _lifecycle, request.Operation);
            }
            var lease = new RequestLease(
                this, capability.Id, operationKind, capability.AllowsBackgroundForOperation(request.Operation),
                continueAdmittedOperation || capability.AllowsInFlightContinuationForOperation(request.Operation),
                dashboardGestureAuthorized,
                callerCancellation);
            lease.CaptureCommand = captureCommand;
            lease.HostCompletion = hostCompletion;
            lease.TrayGestureAuthorized = dashboardGestureAuthorized && _lifecycle == BrokerLifecycleState.Background;
            _requestLeases.Add(lease);
            return lease;
        }
    }

    private void ReleaseRequestLease(RequestLease lease)
    {
        lock (_gate) _requestLeases.Remove(lease);
    }

    private sealed class RequestLease : IDisposable
    {
        private readonly PlatformCapabilityBroker _owner;
        private readonly CancellationTokenSource _brokerCancellation = new();
        private readonly CancellationTokenSource _linkedCancellation;
        private string? _cancellationCode;
        private int _disposed;

        internal RequestLease(
            PlatformCapabilityBroker owner,
            string capabilityId,
            BrokerCapabilityKind kind,
            bool allowsBackground,
            bool allowsLifecycleContinuation,
            bool dashboardGestureAuthorized,
            CancellationToken callerCancellation)
        {
            _owner = owner;
            CapabilityId = capabilityId;
            Kind = kind;
            AllowsBackground = allowsBackground;
            AllowsLifecycleContinuation = allowsLifecycleContinuation;
            DashboardGestureAuthorized = dashboardGestureAuthorized;
            _linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                callerCancellation, _brokerCancellation.Token);
        }

        internal string CapabilityId { get; }
        internal BrokerCapabilityKind Kind { get; }
        internal bool AllowsBackground { get; }
        internal bool AllowsLifecycleContinuation { get; }
        internal bool DashboardGestureAuthorized { get; }
        internal bool TrayGestureAuthorized { get; set; }
        internal WidgetRail.WidgetProtocol.TrayCaptureCommand? CaptureCommand { get; set; }
        internal HostActionCompletion? HostCompletion { get; set; }
        internal CancellationToken Token => _linkedCancellation.Token;
        internal string? CancellationCode => Volatile.Read(ref _cancellationCode);

        internal void ThrowIfBrokerCanceled()
        {
            Token.ThrowIfCancellationRequested();
            if (CancellationCode is { } code)
                throw new BrokerException(code,
                    code == "capability_revoked"
                        ? "Capability permission was revoked before backend dispatch."
                        : "Capability is unavailable in this lifecycle.");
        }

        internal void MarkCanceledLocked(string code)
        {
            if (Volatile.Read(ref _disposed) != 0 ||
                Interlocked.CompareExchange(ref _cancellationCode, code, null) is not null)
                return;
        }

        internal void SignalCancellation()
        {
            if (CancellationCode is null) return;
            try { _brokerCancellation.Cancel(); }
            catch (ObjectDisposedException)
            {
                // A request may complete between being marked under the broker
                // lock and signaling outside it. Completion wins safely.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _owner.ReleaseRequestLease(this);
            _linkedCancellation.Dispose();
            _brokerCancellation.Dispose();
        }
    }

    private void ExpireDashboardGestureAuthority(DashboardGestureKey key)
    {
        lock (_gate)
        {
            RemoveDashboardGestureAuthorityLocked(key);
        }
    }

    private void RemoveExpiredDashboardGestureAuthoritiesLocked()
    {
        foreach (var entry in _dashboardGestureAuthorities.ToArray())
        {
            if (entry.Value.IsExpired) RemoveDashboardGestureAuthorityLocked(entry.Key);
        }
    }

    private void RemoveDashboardGestureAuthorityLocked(DashboardGestureKey key)
    {
        if (!_dashboardGestureAuthorities.Remove(key, out var authority)) return;
        authority.ExpiryTimer?.Dispose();
        authority.ExpiryTimer = null;
    }

    private void ClearDashboardGestureAuthoritiesLocked()
    {
        foreach (var authority in _dashboardGestureAuthorities.Values)
            authority.ExpiryTimer?.Dispose();
        _dashboardGestureAuthorities.Clear();
    }

    private readonly record struct DashboardGestureKey(
        long InputSequence,
        long SnapshotSequence);

    private sealed class DashboardGestureAuthority(
        string capabilityId,
        string operationId,
        long expiresAtTimestamp)
    {
        internal string CapabilityId { get; } = capabilityId;
        internal string OperationId { get; } = operationId;
        internal WidgetRail.WidgetProtocol.TrayMediaCommand? TrayCommand { get; init; }
        internal WidgetRail.WidgetProtocol.TrayCaptureCommand? CaptureCommand { get; init; }
        internal HostActionCompletion? HostCompletion { get; init; }
        internal long ExpiresAtTimestamp { get; } = expiresAtTimestamp;
        internal Timer? ExpiryTimer { get; set; }
        internal bool IsExpired =>
            System.Diagnostics.Stopwatch.GetTimestamp() >= ExpiresAtTimestamp;
    }

    private async Task<JsonElement> ExecuteLoopbackAsync(
        BrokerRequestEnvelope envelope,
        RequestLease primaryLease)
    {
        var parsed = LoopbackCapabilityPolicy.Parse(
            envelope.CapabilityId, envelope.Operation, envelope.Payload);

        await _loopbackGate.WaitAsync(primaryLease.Token).ConfigureAwait(false);
        try
        {
            if (parsed.Request.BearerSecretSlot is null)
            {
                return BrokerJson.ToElement(LoopbackCapabilityPolicy.ValidateResponse(
                    await _backend.SendLoopbackJsonAsync(
                        _identity, parsed.Port, parsed.IsPost, parsed.Request,
                        primaryLease.Token)
                        .ConfigureAwait(false)));
            }

            var secretCapability = await AuthorizeAsync(
                PlatformCapabilities.PrivateSecretsV1,
                PlatformCapabilities.PrivateSecretMetadata,
                primaryLease.Token).ConfigureAwait(false);
            var secretLeaseRequest = envelope with
            {
                CapabilityId = PlatformCapabilities.PrivateSecretsV1,
                Operation = PlatformCapabilities.PrivateSecretMetadata,
                Payload = envelope.Payload,
                GestureInputSequence = null,
                GestureSnapshotSequence = null,
            };
            using var secretLease = CreateRequestLease(
                secretCapability, secretLeaseRequest, primaryLease.Token);
            try
            {
                return BrokerJson.ToElement(LoopbackCapabilityPolicy.ValidateResponse(
                    await _backend.SendLoopbackJsonAsync(
                        _identity, parsed.Port, parsed.IsPost, parsed.Request,
                        secretLease.Token)
                        .ConfigureAwait(false)));
            }
            catch (OperationCanceledException exception)
                when (secretLease.CancellationCode is { } code)
            {
                throw new BrokerException(code,
                    code == "capability_revoked"
                        ? "Private secret permission was revoked while the request was running."
                        : "Private secret access became unavailable in this lifecycle.",
                    exception);
            }
        }
        finally
        {
            _loopbackGate.Release();
        }
    }

    private void OnCaptureLibraryChanged(CaptureLibraryChanged change) => PublishCaptureReadEvent("capture-library.changed", BrokerJson.ToElement(change));
    private void OnReplayChanged(CaptureReplayStatus change)
    {
        PublishCaptureReadEvent("capture.replay.changed", BrokerJson.ToElement(CaptureReplayProjection.ForReader(change, false)));
        PublishCaptureReadEvent("capture.replay.encoding-changed", BrokerJson.ToElement(change));
    }
    private void PublishCaptureReadEvent(string eventType, JsonElement payload)
        => PublishChangedEvent(PlatformCapabilities.CaptureLibraryReadV1, eventType, payload);

    private async Task<JsonElement> RequestSummaryMicrophoneAsync(JsonElement payload, CancellationToken token)
    {
        var request = BrokerJson.ParsePayload<WidgetSummaryMicrophone>(payload);
        if (request.Session?.IsWellFormed() != true || _summaryWebOwner is null || _publication is null ||
            _summaries?.ConsumeMicrophoneRequest(_publication, request) is not { } ticket)
            throw new BrokerException("permission_denied", "No current voice action requested microphone consent.");
        var reply = await _summaryWebOwner.RequestIntentMicrophoneAsync(request.Session, ticket, token).ConfigureAwait(false);
        return BrokerJson.ToElement(reply.Microphone ?? new(WebSessionMicrophoneState.Unavailable));
    }

    private void OnSummaryChanged(string audience, string provider)
    {
        if (audience != _identity.PackageId) return;
        foreach (var id in _declaredCapabilities)
            if (id == PlatformCapabilities.WidgetSummaryReadV1 || WidgetSummaryScope.Provider(id) == provider)
                PublishChangedEvent(id, "summary.changed", BrokerCapabilityDomains.Acknowledged());
    }

    private void PublishChangedEvent(string capabilityId, string eventType, JsonElement payload)
    {
        var envelope = new BrokerEventEnvelope(BrokerJson.ProtocolVersion, Interlocked.Increment(ref _eventSequence),
            capabilityId, eventType, payload);
        BrokerEventSubscription[] subscribers;
        lock (_gate)
        {
            if (_disposed) return;
            subscribers = _subscriptions.Where(subscription => subscription.CapabilityId == capabilityId &&
                subscription.EventType == eventType).ToArray();
        }
        foreach (var subscriber in subscribers) subscriber.Publish(envelope);
    }

    private void OnBackendEvent(object? sender, BrokerPlatformEvent platformEvent)
    {
        try
        {
            if (platformEvent is null) return;
            if (!PlatformCapabilities.TryGet(platformEvent.CapabilityId, out var capability) ||
                !capability.Events.Contains(platformEvent.EventType)) return;
            var payload = BrokerCapabilityDomains.Resolve(
                platformEvent.CapabilityId) switch
            {
                BrokerCapabilityDomain.Audio =>
                    AudioCapabilityDomain.ProjectEvent(
                        platformEvent.EventType, platformEvent.Payload),
                BrokerCapabilityDomain.Network =>
                    NetworkCapabilityDomain.ProjectEvent(
                        platformEvent.EventType, platformEvent.Payload),
                BrokerCapabilityDomain.Media =>
                    MediaCapabilityDomain.ProjectEvent(
                        platformEvent.EventType, platformEvent.Payload),
                BrokerCapabilityDomain.Displays =>
                    DisplayProfilesCapabilityDomain.ProjectEvent(platformEvent.EventType),
                _ => throw new BrokerException(
                    "invalid_backend_data", "Broker event payload is invalid."),
            };
            var envelope = new BrokerEventEnvelope(BrokerJson.ProtocolVersion,
                Interlocked.Increment(ref _eventSequence), platformEvent.CapabilityId,
                platformEvent.EventType, payload);
            if (JsonSerializer.SerializeToUtf8Bytes(envelope, BrokerJson.StrictOptions).Length >
                BrokerJson.MaximumEventBytes) return;
            BrokerEventSubscription[] subscriptions;
            lock (_gate)
            {
                if (_disposed) return;
                subscriptions = _subscriptions.Where(subscription =>
                    subscription.CapabilityId == platformEvent.CapabilityId &&
                    subscription.EventType == platformEvent.EventType).ToArray();
            }
            foreach (var subscription in subscriptions) subscription.Publish(envelope);
        }
        catch (BrokerException)
        {
            // Backend data is untrusted at this boundary. Invalid events are
            // dropped without disclosing their contents to widgets.
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(PlatformCapabilityBroker));
    }

    public ValueTask DisposeAsync()
    {
        List<RequestLease> canceled;
        lock (_gate)
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            _lifecycle = BrokerLifecycleState.Destroying;
            ClearDashboardGestureAuthoritiesLocked();
            _backend.EventPublished -= OnBackendEvent;
            if (_backend.CaptureLibrary is { } captureLibrary) captureLibrary.Changed -= OnCaptureLibraryChanged;
            if (_backend.CaptureReplay is { } replay) replay.Changed -= OnReplayChanged;
            foreach (var subscription in _subscriptions) subscription.Revoke();
            _subscriptions.Clear();
            canceled = _requestLeases.ToList();
            foreach (var lease in canceled) lease.MarkCanceledLocked("lifecycle_denied");
        }
        foreach (var lease in canceled) lease.SignalCancellation();
        _appLibraryDomain.Dispose();
        _captureDomain.Dispose();
        _fileDomain?.Dispose();
        _documentDomain.Dispose();
        _permissionDomain.Dispose();
        if (_summaries is not null)
        {
            _summaries.Changed -= OnSummaryChanged;
            _summaries.Forget(_summaryReader);
            _summaries.Clear(_publication, retire: true);
        }
        return ValueTask.CompletedTask;
    }
}
