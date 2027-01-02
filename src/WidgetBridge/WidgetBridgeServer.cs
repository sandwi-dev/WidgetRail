using System.IO.Pipes;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;

namespace WidgetRail.WidgetBridge;

public sealed partial class WidgetBridgeServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly int _maximumMessageBytes;
    private readonly PlatformAppearanceService? _appearance;
    private readonly ConsentStore? _consentStore;
    private readonly IPlatformBrokerBackend? _platformBackend;
    private readonly AppLibraryArtworkRegistry? _appLibraryArtwork;
    private readonly WidgetSummaryExchange _widgetSummaries = new();
    private readonly BridgeCatalogMonitor? _catalogMonitor;
    private readonly BridgeClientRegistry _registry;
    private readonly BridgeDiagnosticsProjection _diagnostics;
    private readonly BridgeControllerControl _controllers;
    private readonly BridgeControllerMapping? _mapping;
    private readonly string? _settingsRoot;
    private int _pendingApplicationControl;
    private bool _supportsWindowPreviews;
    private bool _supportsExclusiveControllerControl = true;
    private bool _supportsHeldDpadScroll = true;
    private bool _supportsStartupRegistration = true;
    private readonly BridgeAuthorityRecoveryProjection _authorityRecovery;
    private readonly BridgeWidgetLocalDataService _localData;
    private readonly BridgeWidgetPackageUninstallService _packageUninstall;
    private readonly BridgeLocalWidgetPackageImportService? _localPackageImport;
    private readonly BridgeAppUpdates _appUpdates;
    private readonly BridgeWidgetMarketplace? _marketplace;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _notificationWriteGate = new(1, 1);
    private readonly BridgeFrameWriteBoundary _frameWriter;
    private readonly BridgeRevisionNotificationLane _revisionNotifications;
    private readonly Action<string, BrokerCapabilityDiagnostic>? _capabilityDiagnosticSink;
    private readonly Action<BridgeWidgetRequestDiagnostic>? _requestDiagnosticSink;
    private readonly string? _workerDiagnosticRoot;
    private long _hostEffectSequence;
    private long _invalidationSequence;
    private readonly BridgeTaskActivationTickets _taskActivations = new();
    private BridgeFrameChannel? _channel;
    private CancellationToken _sessionCancellation;
    private CancellationTokenSource? _activeSessionCancellation;
    private bool _disposed;

    public WidgetBridgeServer(
        string pipeName,
        BridgeCatalog catalog,
        int maximumMessageBytes = BridgeProtocol.DefaultMaximumMessageBytes,
        PlatformAppearanceService? appearance = null,
        ConsentStore? consentStore = null,
        IPlatformBrokerBackend? platformBackend = null,
        BridgeCatalogMonitor? catalogMonitor = null,
        WorkerResidencyBudgetOptions? residencyBudget = null)
        : this(
            pipeName,
            catalog,
            maximumMessageBytes,
            appearance,
            consentStore,
            platformBackend,
            catalogMonitor,
            residencyBudget,
            capabilityDiagnosticSink: null,
            lifetimeDiagnosticSink: null,
            requestDiagnosticSink: null,
            workerDiagnosticRoot: null)
    {
    }

    internal WidgetBridgeServer(
        string pipeName,
        BridgeCatalog catalog,
        int maximumMessageBytes,
        PlatformAppearanceService? appearance,
        ConsentStore? consentStore,
        IPlatformBrokerBackend? platformBackend,
        BridgeCatalogMonitor? catalogMonitor,
        WorkerResidencyBudgetOptions? residencyBudget,
        Action<string, BrokerCapabilityDiagnostic>? capabilityDiagnosticSink,
        Action<BridgeClientLifetimeDiagnostic>? lifetimeDiagnosticSink = null,
        Action<BridgeWidgetRequestDiagnostic>? requestDiagnosticSink = null,
        string? workerDiagnosticRoot = null,
        PlatformSettingsStore? settingsStore = null,
        BridgeAppUpdates? appUpdates = null,
        BridgeMarketplaceSources? marketplaceSources = null)
    {
        _pipeName = ValidatePipeName(pipeName);
        _maximumMessageBytes = maximumMessageBytes is >= 256 and <=
            BridgeProtocol.AbsoluteMaximumMessageBytes
                ? maximumMessageBytes
                : throw new ArgumentOutOfRangeException(nameof(maximumMessageBytes));
        _appearance = appearance;
        _controllers = new BridgeControllerControl(settingsStore);
        if (settingsStore is not null) _mapping = new(new ControllerProfileStore(settingsStore.Paths), _controllers);
        _settingsRoot = settingsStore?.Paths.RootDirectory;
        runtimeStopStore = settingsStore is null ? null : new WidgetStopStateStore(settingsStore.Paths);
        _appUpdates = appUpdates ?? BridgeAppUpdates.Create(_settingsRoot,
            () => Interlocked.Exchange(ref _pendingApplicationControl, 1));
        _consentStore = consentStore;
        _platformBackend = platformBackend;
        _appLibraryArtwork = platformBackend is null ? null : new AppLibraryArtworkRegistry();
        _catalogMonitor = catalogMonitor;
        _capabilityDiagnosticSink = capabilityDiagnosticSink;
        _requestDiagnosticSink = requestDiagnosticSink;
        _workerDiagnosticRoot = workerDiagnosticRoot;
        _registry = new BridgeClientRegistry(
            _catalogMonitor?.Current ?? catalog ?? throw new ArgumentNullException(nameof(catalog)),
            residencyBudget ?? new WorkerResidencyBudgetOptions(),
            CreateWidgetClient,
            PublishClientInvalidation,
            PublishClientActionFailure,
            PublishClientFailure,
            lifetimeDiagnostic: diagnostic =>
            {
                // Observational only: status cleanup never blocks worker retirement.
                if (diagnostic.Process.StartOrdinal > 0 && diagnostic.Process.Kind is (WidgetProcessLifetimeEventKind.ProcessExited or WidgetProcessLifetimeEventKind.CooperativeUnloadCompleted))
                    _ = SendEventAsync(BridgeMessageTypes.WidgetActivityRetired,
                        new BridgeWidgetActivityRetired(diagnostic.WidgetId, new(diagnostic.RegistryGeneration, diagnostic.Process.StartOrdinal)));
                lifetimeDiagnosticSink?.Invoke(diagnostic);
            }) { Summaries = _widgetSummaries };
        _authorityRecovery = new BridgeAuthorityRecoveryProjection(
            AppContainerAuthorityRecoveryService.Default);
        _localData = new BridgeWidgetLocalDataService(
            _registry, _platformBackend, _catalogMonitor, _platformBackend, _settingsRoot, _consentStore);
        var packageCatalog = _catalogMonitor is null
            ? null
            : _platformBackend is null
                ? new WidgetRail.WidgetCatalog.WidgetCatalog(
                    _catalogMonitor.InstalledCatalogRoot)
                : new WidgetRail.WidgetCatalog.WidgetCatalog(
                    _catalogMonitor.InstalledCatalogRoot,
                    new BridgeWidgetUninstallAuthorityParticipant(_platformBackend), _settingsRoot);
        _packageUninstall = new BridgeWidgetPackageUninstallService(
            packageCatalog,
            _catalogMonitor);
        _marketplace = packageCatalog is null || _catalogMonitor is null ? null :
            new BridgeWidgetMarketplace(packageCatalog, async token => { await _catalogMonitor.ReloadNowAsync(token).ConfigureAwait(false); },
                definitions: marketplaceSources?.Definitions, http: marketplaceSources?.Http, clock: marketplaceSources?.Clock,
                stateRoot: Path.Combine(_settingsRoot ?? Path.GetDirectoryName(packageCatalog.Root)!, "widget-state"), registry: _registry, consent: _consentStore);
        _localPackageImport = _catalogMonitor is null
            ? null
            : new BridgeLocalWidgetPackageImportService(
                _registry,
                packageCatalog!,
                _catalogMonitor,
                result => SendEventAsync(
                    BridgeMessageTypes.LocalWidgetPackageInstallCompleted,
                    result),
                stateRoot: Path.Combine(_settingsRoot ?? Path.GetDirectoryName(packageCatalog!.Root)!, "widget-state"), consent: _consentStore);
        _diagnostics = new BridgeDiagnosticsProjection(
            new WidgetBridgeDiagnosticsSource(
                _registry,
                _catalogMonitor,
                _appearance,
                _consentStore,
                _platformBackend is not null),
            () => _authorityRecovery);
        _frameWriter = new BridgeFrameWriteBoundary(
            new ServerFrameWriteAdapter(this));
        _revisionNotifications = new BridgeRevisionNotificationLane();
    }

    /// <summary>
    /// Counts admitted worker residency slots, including terminal sessions
    /// whose bounded cleanup has not yet released its residency lease.
    /// </summary>
    public int RunningWorkerCount => _registry.RunningWorkerCount;
    internal ValueTask<ApplicationControlResult> RequestApplicationControlAsync(bool restart, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new ApplicationControlResult(
            Interlocked.CompareExchange(ref _pendingApplicationControl, restart ? 2 : 1, 0) == 0));
    }
    internal int TakeRequestedApplicationControl() => Interlocked.Exchange(ref _pendingApplicationControl, 0);
    public WorkerResidencyBudgetSnapshot ResidencyBudget => _registry.ResidencyBudget;
    internal int ArtworkRegistrationCount => _appLibraryArtwork?.RegistrationCount ?? 0;
    internal ValueTask<PlatformWidgetLocalDataInspection> InspectWidgetLocalDataAsync(
        string widgetId,
        CancellationToken cancellationToken = default) =>
        _localData.InspectAsync(widgetId, cancellationToken);
    internal ValueTask<PlatformWidgetLocalDataClearResult> ClearWidgetLocalDataAsync(
        string widgetId,
        string confirmationToken,
        CancellationToken cancellationToken = default) =>
        _localData.ClearAsync(widgetId, confirmationToken, cancellationToken);
    internal ValueTask<PlatformWidgetPackageUninstallInspection>
        InspectWidgetPackageUninstallAsync(
            string widgetId,
            CancellationToken cancellationToken = default) =>
        _packageUninstall.InspectAsync(widgetId, cancellationToken);
    internal ValueTask<PlatformWidgetPackageUninstallResult> UninstallWidgetPackageAsync(
        string widgetId,
        string publisherId,
        string activeVersion,
        string confirmationToken,
        CancellationToken cancellationToken = default) =>
        _packageUninstall.UninstallAsync(
            widgetId, publisherId, activeVersion, confirmationToken, cancellationToken);

    internal Action? PipeReady { get; init; }

    public async Task RunAsync(TimeSpan acceptTimeout, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (acceptTimeout <= TimeSpan.Zero || acceptTimeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(acceptTimeout));
        await using var pipe = new NamedPipeServerStream(
            _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 4096);
        PipeReady?.Invoke();
        using var acceptCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        acceptCancellation.CancelAfter(acceptTimeout);
        await pipe.WaitForConnectionAsync(acceptCancellation.Token).ConfigureAwait(false);
        _channel = new BridgeFrameChannel(pipe, _maximumMessageBytes);
        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        _sessionCancellation = sessionCancellation.Token;
        Volatile.Write(ref _activeSessionCancellation, sessionCancellation);
        await using var requestDispatcher = new BridgeRequestDispatcher(
            sessionCancellation.Token,
            _ => sessionCancellation.Cancel());

        var hello = await _channel.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (hello.Type != BridgeMessageTypes.Hello || hello.RequestId == 0)
            throw new BridgeProtocolException("The first bridge message must be a correlated hello request.");
        var helloPayload = BridgeJson.FromElement<BridgeHello>(hello.Payload);
        if (string.IsNullOrWhiteSpace(helloPayload.ClientName) || helloPayload.ClientName.Length > 128)
            throw new BridgeProtocolException("Bridge client name is invalid.");
        _supportsWindowPreviews = helloPayload.WindowPreviews;
        _supportsExclusiveControllerControl = helloPayload.ExclusiveControllerControl;
        _supportsHeldDpadScroll = helloPayload.HeldDpadScroll;
        _supportsStartupRegistration = helloPayload.StartupRegistration;
        await SendAsync(new BridgeEnvelope
        {
            Type = BridgeMessageTypes.HelloAccepted,
            RequestId = hello.RequestId,
            Payload = BridgeJson.ToElement(new { }),
        }, cancellationToken).ConfigureAwait(false);

        // The app-library provider scans lazily on its first actual query and
        // serializes concurrent scans. Do not enumerate every app/game before
        // serving unrelated requests such as Settings and the widget catalog.

        if (_appearance is not null) _appearance.Changed += OnAppearanceChanged;
        var appUpdateEvents = PumpAppUpdateEventsAsync(sessionCancellation.Token);
        var uninstallMaintenance = Task.Run(() => _packageUninstall.MaintainAsync(sessionCancellation.Token));
        try
        {
            // HelloAccepted must be the first server frame. Progressive catalogue
            // loading can publish while the pipe is connected but Hello is pending.
            // Subscribe only after acceptance, then catch up from an atomic snapshot;
            // revision admission rejects an older snapshot if a callback wins the race.
            if (_catalogMonitor is not null)
            {
                _catalogMonitor.Changed += OnCatalogChanged;
                var catalog = _catalogMonitor.StateSnapshot();
                ApplyCatalog(catalog.Catalog, catalog.Revision, publishEvent: false);
            }
            while (!sessionCancellation.IsCancellationRequested)
            {
                var request = await _channel.ReadAsync(sessionCancellation.Token)
                    .ConfigureAwait(false);
                requestDispatcher.DemandRequestIdAvailable(request.RequestId);
                var requestKey = BridgeRequestClassifier.Classify(request);
                if (requestKey.Kind == BridgeRequestKind.Stop)
                {
                    await ReplyAsync(
                            BridgeMessageTypes.Acknowledged,
                            request.RequestId,
                            new { },
                            sessionCancellation.Token)
                        .ConfigureAwait(false);
                    break;
                }

                BridgeProtectedWifiRequest? protectedWifiRequest = null;
                BridgeProtectedWifiSecret? protectedWifiSecret = null;
                if (requestKey.Kind == BridgeRequestKind.ConnectProtectedWifi)
                {
                    protectedWifiRequest = BridgeJson.FromElement<BridgeProtectedWifiRequest>(
                        request.Payload);
                    protectedWifiSecret = await _channel.ReadProtectedWifiSecretAsync(
                        protectedWifiRequest.SecretLength,
                        sessionCancellation.Token).ConfigureAwait(false);
                }
                BridgeRequestDispatch dispatch;
                try
                {
                    var capturedProtectedWifiRequest = protectedWifiRequest;
                    var capturedProtectedWifiSecret = protectedWifiSecret;
                    dispatch = requestDispatcher.TryDispatch(
                        request.RequestId,
                        requestKey,
                        token => capturedProtectedWifiRequest is not null &&
                                 capturedProtectedWifiSecret is not null
                            ? DispatchProtectedWifiRequestAsync(
                                request, requestKey, capturedProtectedWifiRequest,
                                capturedProtectedWifiSecret, token)
                            : DispatchRequestAsync(request, requestKey, token));
                    if (dispatch.Status == BridgeRequestDispatchStatus.Accepted)
                        protectedWifiSecret = null;
                }
                finally
                {
                    protectedWifiSecret?.Dispose();
                }
                if (dispatch.Status == BridgeRequestDispatchStatus.CapacityExceeded)
                {
                    await ReplyAsync(
                            BridgeMessageTypes.Error,
                            request.RequestId,
                            new BridgeError(
                                "bridge_busy",
                                $"The bridge already has " +
                                $"{BridgeRequestDispatcher.MaximumConcurrentRequests} requests in progress."),
                            sessionCancellation.Token)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (
            requestDispatcher.FatalException is not null)
        {
        }
        finally
        {
            sessionCancellation.Cancel();
            try { await appUpdateEvents.ConfigureAwait(false); } catch (OperationCanceledException) { }
            try { await uninstallMaintenance.ConfigureAwait(false); } catch (OperationCanceledException) { }
            await requestDispatcher.CancelAndDrainAsync().ConfigureAwait(false);
            await _revisionNotifications.CloseAndDrainAsync().ConfigureAwait(false);
            if (_catalogMonitor is not null) _catalogMonitor.Changed -= OnCatalogChanged;
            if (_appearance is not null) _appearance.Changed -= OnAppearanceChanged;
            _channel = null;
            try
            {
                if (_localPackageImport is not null)
                    await _localPackageImport.DisposeAsync().ConfigureAwait(false);
                if (_marketplace is not null) await _marketplace.DisposeAsync().ConfigureAwait(false);
                await _appUpdates.DisposeAsync().ConfigureAwait(false);
                await _registry.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _activeSessionCancellation, null);
            }
        }

        if (requestDispatcher.FatalException is { } fatal)
            ExceptionDispatchInfo.Capture(fatal).Throw();
    }

    public async ValueTask DisposeAsync()
    {
        await mediaPlaybackLeases.DisposeAsync().ConfigureAwait(false);
        if (_disposed) return;
        _disposed = true;
        _taskActivations.Clear();
        if (_localPackageImport is not null)
            await _localPackageImport.DisposeAsync().ConfigureAwait(false);
        if (_marketplace is not null) await _marketplace.DisposeAsync().ConfigureAwait(false);
        await _appUpdates.DisposeAsync().ConfigureAwait(false);
        await _registry.DisposeAsync().ConfigureAwait(false);
        _notificationWriteGate.Dispose();
        _writeGate.Dispose();
    }

    private async ValueTask<PlatformDiagnosticsSnapshot> CreateDiagnosticsAsync(CancellationToken cancellationToken) =>
        (await _diagnostics.CreateAsync(cancellationToken).ConfigureAwait(false)) with
        { Controllers = _controllers.Status };

    private async Task HandleRequestAsync(BridgeEnvelope request, CancellationToken cancellationToken)
    {
        switch (request.Type)
        {
        case BridgeMessageTypes.ActivateHostTaskWindow:
            var hostActivation = ActivateHostTaskWindow(BridgeJson.FromElement<BridgeHostTaskActivationRequest>(request.Payload), cancellationToken);
            await ReplyAsync(BridgeMessageTypes.ActivateHostTaskWindow, request.RequestId, hostActivation, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.CompleteTaskActivation:
            var activationRequest = BridgeJson.FromElement<BridgeTaskActivationRequest>(request.Payload);
            var activationResponse = CompleteTaskActivation(activationRequest, cancellationToken);
            await ReplyAsync(BridgeMessageTypes.CompleteTaskActivation, request.RequestId,
                activationResponse, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.TakeWebSessions:
        case BridgeMessageTypes.CheckWebSessionView:
        case BridgeMessageTypes.CompleteWebSession:
        case BridgeMessageTypes.WebSessionMessages:
            await HandleWebSessionsAsync(request, cancellationToken).ConfigureAwait(false);
            break;
        case BridgeMessageTypes.ResolveProviderDocument:
            await HandleProviderDocumentAsync(request, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.ResolveMediaPlayer:
        case BridgeMessageTypes.ReleaseMediaPlayer:
            await HandleMediaPlayerAsync(request, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.GetReplayStatus:
        case BridgeMessageTypes.TakeReplayWork:
        case BridgeMessageTypes.CheckReplayCommand:
        case BridgeMessageTypes.CompleteReplayCommand:
        case BridgeMessageTypes.SaveReplay:
        case BridgeMessageTypes.StopReplay:
        case BridgeMessageTypes.ReplayPowerState:
            await HandleReplayAsync(request, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.TakeCapture:
        case BridgeMessageTypes.CaptureCapabilities:
        case BridgeMessageTypes.CheckCapture:
        case BridgeMessageTypes.RecordingCapture:
        case BridgeMessageTypes.CompleteCapture:
        case BridgeMessageTypes.CheckCaptureEdit:
        case BridgeMessageTypes.CompleteCaptureEdit:
        case BridgeMessageTypes.CancelCaptureEdit:
        case BridgeMessageTypes.CompleteCaptureSource:
        case BridgeMessageTypes.CompleteReplayApproval:
        case BridgeMessageTypes.CheckCaptureSource:
        case BridgeMessageTypes.CompleteCaptureCopy:
        case BridgeMessageTypes.CheckCaptureCopy:
        case BridgeMessageTypes.CompleteCaptureFolder:
        case BridgeMessageTypes.DecideCaptureDestination:
        case BridgeMessageTypes.CheckCaptureFolder:
        case BridgeMessageTypes.ResolveCaptureAttachment:
            await HandleCaptureAsync(request, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.TakeFilePicker:
        case BridgeMessageTypes.CheckFilePicker:
        case BridgeMessageTypes.CompleteFilePicker:
            await HandleFilePickerAsync(request, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.TakePermission:
        case BridgeMessageTypes.CheckPermission:
        case BridgeMessageTypes.CompletePermission:
            await HandlePermissionAsync(request, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.WindowPreviewPermissions:
            var previewRequest = BridgeJson.FromElement<WidgetIdRequest>(request.Payload);
            var (previewCatalog, _) = _registry.CatalogSnapshot();
            var allowedWindowIds = previewCatalog.Widgets.Any(widget => widget.Id == previewRequest.WidgetId)
                ? await WindowPreviewResolver.AllowedWindowIdsAsync(_consentStore,
                    previewCatalog.GetConfigured(previewRequest.WidgetId), cancellationToken).ConfigureAwait(false)
                : [];
            await ReplyAsync(BridgeMessageTypes.WindowPreviewPermissions, request.RequestId,
                new { allowedWindowIds }, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.ApplicationControl:
            if (request.Payload.ValueKind != JsonValueKind.Object || request.Payload.EnumerateObject().Any())
                throw new BridgeProtocolException("Invalid application control request.");
            await ReplyAsync(BridgeMessageTypes.ApplicationControl, request.RequestId,
                new { Action = TakeRequestedApplicationControl() }, cancellationToken).ConfigureAwait(false);
            return;
        case BridgeMessageTypes.ControllerMapping:
            var mappingTarget = BridgeJson.FromElement<BridgeMappingTarget>(request.Payload);
            await ReplyAsync(BridgeMessageTypes.ControllerMapping, request.RequestId,
                _mapping?.Observe(mappingTarget) ?? new BridgeMappingSelection(null, null, Guid.Empty),
                cancellationToken).ConfigureAwait(false);
            break;
        case BridgeMessageTypes.ControllerControl:
            _controllers.Report(BridgeJson.FromElement<ControllerControlStatus>(request.Payload));
            var controllerPreference = await _controllers.ReadPreferenceAsync(cancellationToken).ConfigureAwait(false);
            // Keyboard registrations are owned by the frontend. Keep the controller-pump reply
            // compatible when new registration preferences are added to the settings document.
            await ReplyAsync(BridgeMessageTypes.ControllerControl, request.RequestId,
                BridgeControllerControl.ForInputPump(controllerPreference),
                cancellationToken).ConfigureAwait(false);
            break;
        case BridgeMessageTypes.ListWidgets:
            var (listCatalog, listRevision) = _registry.CatalogSnapshot();
            await ReplyAsync(BridgeMessageTypes.Widgets, request.RequestId,
                    request.Payload.TryGetProperty("includeIntentHandlers", out var include) && include.ValueKind == JsonValueKind.True
                        ? (object)new { revision = listRevision, isComplete = listCatalog.IsComplete, widgets = listCatalog.Widgets, intentHandlers = listCatalog.RegisteredIntentHandlers }
                        : new { revision = listRevision, isComplete = listCatalog.IsComplete, widgets = listCatalog.Widgets }, cancellationToken)
                .ConfigureAwait(false);
            break;
        case BridgeMessageTypes.GetPlatformAppearance:
            if (_appearance is null)
                throw new BridgeProtocolException("Platform appearance service is unavailable.");
            if (request.Payload.TryGetProperty("display", out var displayContext))
                _appearance.SetDisplay(BridgeJson.FromElement<BridgeDisplayContextRequest>(displayContext));
            await ReplyAsync(
                BridgeMessageTypes.PlatformAppearance,
                request.RequestId,
                _appearance.CreatePayload(),
                cancellationToken).ConfigureAwait(false);
            break;
        case BridgeMessageTypes.PreviewCatalogueTheme:
        {
            var preview = BridgeJson.FromElement<BridgeCatalogueThemePreviewRequest>(request.Payload);
            var (catalog, revision) = _registry.CatalogSnapshot();
            var configured = catalog.GetConfigured(preview.WidgetId);
            if (_marketplace is null || !IsTrustedMarketplace(configured) ||
                !string.Equals(preview.RuntimeGeneration, configured.WorkerFingerprint[..32], StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(preview.PresentationGeneration, configured.CatalogFingerprint[..32], StringComparison.OrdinalIgnoreCase) ||
                preview.Key is not { Length: 64 } || !preview.Key.All(char.IsAsciiHexDigit))
                throw new BridgeProtocolException("Theme preview authority is unavailable.");
            Dictionary<string, BridgeNodeRenderStyles> styles;
            try { styles = await _marketplace.PreviewThemeAsync(preview.Key, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
            {
                throw new BridgeProtocolException("The catalogue preview could not be verified.");
            }
            var (latest, latestRevision) = _registry.CatalogSnapshot();
            if (latestRevision != revision || !ReferenceEquals(latest, catalog))
                throw new BridgeProtocolException("The catalogue changed during preview.");
            await ReplyAsync(BridgeMessageTypes.CatalogueThemeStyles, request.RequestId, styles, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.ReadIndexedRange:
        {
            var rangeRequest = BridgeJson.FromElement<BridgeIndexedRangeRequest>(request.Payload);
            using var range = await _registry.ReadIndexedRangeAsync(rangeRequest, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.IndexedRange, request.RequestId, range.Value, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.AcquireIndexedRange:
        {
            var rangeRequest = BridgeJson.FromElement<BridgeIndexedRangeRequest>(request.Payload);
            using var publication = await _registry.AcquireIndexedRangeAsync(rangeRequest, cancellationToken,
                ResolveIndexedStyles).ConfigureAwait(false);
            var lease = publication.Value;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await ReplyAsync(BridgeMessageTypes.IndexedLease, request.RequestId, lease, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch
            {
                await _registry.ReleaseIndexedLeaseAsync(new(lease.WidgetId, lease.InstanceId,
                    lease.RuntimeGeneration, lease.PresentationGeneration, lease.Lease.LeaseId)).ConfigureAwait(false);
                throw;
            }
            break;
        }
        case BridgeMessageTypes.RefreshPresentationStyles:
        {
            var styleRequest = BridgeJson.FromElement<BridgePresentationStylesRequest>(request.Payload);
            using var styles = _registry.RefreshPresentationStyles(styleRequest, ResolveSnapshotStyles, cancellationToken);
            await ReplyAsync(BridgeMessageTypes.PresentationStyles, request.RequestId, styles.Value, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.RefreshIndexedStyles:
        {
            var styleRequest = BridgeJson.FromElement<BridgeIndexedLeaseRequest>(request.Payload);
            using var styles = _registry.RefreshIndexedStyles(styleRequest, ResolveIndexedStyles, cancellationToken);
            await ReplyAsync(BridgeMessageTypes.IndexedStyles, request.RequestId, styles.Value, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.ReleaseIndexedLease:
        {
            var leaseRequest = BridgeJson.FromElement<BridgeIndexedLeaseRequest>(request.Payload);
            var released = await _registry.ReleaseIndexedLeaseAsync(leaseRequest).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new { released }, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.IndexedInput:
        {
            var inputRequest = BridgeJson.FromElement<BridgeIndexedInputRequest>(request.Payload);
            var admission = await _registry.AdmitIndexedInputAsync(inputRequest, cancellationToken).ConfigureAwait(false);
            // Null is deliberately retained: an unhandled input is not enqueued.
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId,
                new Dictionary<string, string?> { ["admission"] = admission is { } value ? JsonSerializer.SerializeToElement(value, BridgeJson.Options).GetString() : null },
                cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.ResolveIndexedArtwork:
        {
            var artworkRequest = BridgeJson.FromElement<BridgeIndexedArtworkRequest>(request.Payload);
            var artwork = await _registry.ResolveIndexedArtworkAsync(artworkRequest, cancellationToken,
                ResolveIndexedBrokerArtworkAsync).ConfigureAwait(false);
            await _frameWriter.WriteReplyAsync(BridgeMessageTypes.IndexedArtwork, request.RequestId,
                new BridgeIndexedArtworkResponse(artworkRequest.WidgetId, artworkRequest.InstanceId,
                    artworkRequest.RuntimeGeneration, artworkRequest.PresentationGeneration,
                    artworkRequest.Item, artworkRequest.ArtworkHandle, artworkRequest.DemandId,
                    artwork is WidgetEncodedArtwork encoded ? WidgetEncodedArtworkContract.ContentTypeValue(encoded.ContentType) : string.Empty,
                    (artwork as WidgetEncodedArtwork)?.Bytes ?? ReadOnlyMemory<byte>.Empty, (artwork as WidgetFileArtwork)?.File), cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.CancelIndexedArtwork:
        {
            var artworkRequest = BridgeJson.FromElement<BridgeIndexedArtworkRequest>(request.Payload);
            var cancelled = await _registry.CancelIndexedArtworkAsync(artworkRequest).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new { cancelled }, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.CancelIndexedRange:
        {
            var rangeRequest = BridgeJson.FromElement<BridgeIndexedRangeRequest>(request.Payload);
            var cancelled = await _registry.CancelIndexedRangeAsync(rangeRequest).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new { cancelled }, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.GetSnapshot:
        {
            var snapshotRequest = BridgeJson.FromElement<BridgePresentationRequest>(request.Payload);
            var capabilities = snapshotRequest.Capabilities ??
                PresentationUpdateCapabilities.None;
            using var snapshotPublication = await _registry.GetPresentationAsync(
                snapshotRequest.WidgetId,
                snapshotRequest.TransactionKind,
                capabilities,
                snapshotRequest.BaseSequence,
                snapshotRequest.RecoveryOriginSequence,
                    _sessionCancellation,
                    cancellationToken, snapshotRequest.TrayPreparation, snapshotRequest.IntentTicket)
                .ConfigureAwait(false);
            await ReplyPresentationAsync(
                request.RequestId,
                snapshotRequest.WidgetId,
                snapshotPublication.Value,
                cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.CancelTextSuggestions:
        {
            await _registry.CancelTextSuggestionsAsync(BridgeJson.FromElement<BridgeTextSuggestionsRequest>(request.Payload)).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new { }, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.SuggestText:
        {
            using var suggestions = await _registry.SuggestTextAsync(BridgeJson.FromElement<BridgeTextSuggestionsRequest>(request.Payload), cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.TextSuggestions, request.RequestId, suggestions.Value, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.ResolvePinnedArtwork:
        case BridgeMessageTypes.ResolveArtwork:
        {
            var pinnedArtwork = request.Type == BridgeMessageTypes.ResolvePinnedArtwork
                ? BridgeJson.FromElement<BridgePinnedArtworkRequest>(request.Payload) : null;
            if (pinnedArtwork is not null) BridgePinnedRequestValidation.Validate(pinnedArtwork);
            var artworkRequest = pinnedArtwork is null ? BridgeJson.FromElement<BridgeArtworkRequest>(request.Payload)
                : new(pinnedArtwork.WidgetId, pinnedArtwork.ArtworkHandle, pinnedArtwork.RuntimeGeneration,
                    pinnedArtwork.PresentationGeneration, pinnedArtwork.DemandId, pinnedArtwork.AllowFileSource);
            if (!BridgeRequestKey.IsBoundedIdentifier(artworkRequest.ArtworkHandle))
                throw new BridgeProtocolException("Artwork handle is invalid.");
            if (artworkRequest.DemandId is { } demandId &&
                (demandId.Length > 64 || !BridgeRequestKey.IsBoundedIdentifier(demandId)))
                throw new BridgeProtocolException("Artwork demand identifier is invalid.");
            if ((artworkRequest.RuntimeGeneration is null) !=
                    (artworkRequest.PresentationGeneration is null) ||
                (artworkRequest.RuntimeGeneration is not null &&
                 (!BridgeRequestKey.IsBoundedIdentifier(artworkRequest.RuntimeGeneration) ||
                  !BridgeRequestKey.IsBoundedIdentifier(
                      artworkRequest.PresentationGeneration))))
                throw new BridgeProtocolException(
                    "Artwork generation authority is invalid.");
            var contentType = string.Empty;
            var legacyContentBase64 = string.Empty;
            ConfiguredWidget configured;
            string workerFingerprint;
            WidgetArtworkSource? workerArtwork;
            var acknowledged = false;
            try
            {
                using (var resolution = await _registry.ResolveArtworkAsync(
                    artworkRequest.WidgetId,
                    artworkRequest.ArtworkHandle,
                    artworkRequest.RuntimeGeneration,
                    artworkRequest.PresentationGeneration,
                    _sessionCancellation,
                    cancellationToken,
                    async token =>
                    {
                        await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new { }, token).ConfigureAwait(false);
                        acknowledged = true;
                    }, pinnedArtwork, artworkRequest.AllowFileSource, artworkRequest.RailSequence).ConfigureAwait(false))
                {
                    configured = resolution.Value.Configured;
                    workerFingerprint = resolution.Value.WorkerFingerprint;
                    workerArtwork = resolution.Value.Artwork;
                }
                if (workerArtwork is WidgetEncodedArtwork artwork)
                {
                    contentType = WidgetEncodedArtworkContract.ContentTypeValue(
                        artwork.ContentType);
                }
                else if (_appLibraryArtwork is not null &&
                    AppLibraryArtworkRegistry.IsHandle(artworkRequest.ArtworkHandle))
                {
                    var identity = new BrokerWidgetIdentity(
                        configured.PackageId, configured.PublisherId, configured.InstanceId);
                    legacyContentBase64 = await _appLibraryArtwork.ResolveAsync(
                        identity, artworkRequest.ArtworkHandle, cancellationToken)
                        .ConfigureAwait(false);
                    if (legacyContentBase64 is not null)
                    {
                        contentType = WidgetEncodedArtworkContract.PngContentType;
                    }
                    if (!_appLibraryArtwork.IsCurrent(identity, artworkRequest.ArtworkHandle))
                        legacyContentBase64 = contentType = string.Empty;
                    legacyContentBase64 ??= string.Empty;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (acknowledged && error is not OutOfMemoryException)
            {
                // Admission consumed the request ID. Complete only the original
                // artwork demand, without publishing any rejected file or bytes.
                if (error is BridgeWidgetRequestException workerError)
                    ReportWidgetRequestFailure(_requestDiagnosticSink, workerError, request.RequestId);
                await SendEventAsync(BridgeMessageTypes.Artwork,
                    new BridgeLegacyArtworkEvent(artworkRequest.WidgetId, artworkRequest.ArtworkHandle,
                        artworkRequest.RuntimeGeneration!, artworkRequest.PresentationGeneration!,
                        string.Empty, string.Empty, artworkRequest.DemandId), _sessionCancellation).ConfigureAwait(false);
                break;
            }

            using var artworkCompletion = _registry.TryAdmitArtwork(
                artworkRequest.WidgetId, workerFingerprint,
                artworkRequest.RuntimeGeneration,
                artworkRequest.PresentationGeneration);
            if (artworkCompletion is null) break;
            if (workerArtwork is { } encodedArtwork)
            {
                await SendEventAsync(
                    BridgeMessageTypes.Artwork,
                    new BridgeEncodedArtworkEvent(
                        artworkRequest.WidgetId,
                        artworkRequest.ArtworkHandle,
                        artworkRequest.RuntimeGeneration!,
                        artworkRequest.PresentationGeneration!,
                        contentType,
                        (encodedArtwork as WidgetEncodedArtwork)?.Bytes ?? ReadOnlyMemory<byte>.Empty, artworkRequest.DemandId,
                        (encodedArtwork as WidgetFileArtwork)?.File),
                    _sessionCancellation).ConfigureAwait(false);
            }
            else
            {
                await SendEventAsync(
                    BridgeMessageTypes.Artwork,
                    new BridgeLegacyArtworkEvent(
                        artworkRequest.WidgetId,
                        artworkRequest.ArtworkHandle,
                        artworkRequest.RuntimeGeneration!,
                        artworkRequest.PresentationGeneration!,
                        contentType,
                        legacyContentBase64, artworkRequest.DemandId),
                    _sessionCancellation).ConfigureAwait(false);
            }
            break;
        }
        case BridgeMessageTypes.ResolvePackageIcon:
        {
            var iconRequest = BridgeJson.FromElement<BridgePackageIconRequest>(request.Payload);
            if (iconRequest.Catalog is not null)
            {
                await ResolveCatalogIconAsync(iconRequest, request.RequestId, cancellationToken).ConfigureAwait(false);
                break;
            }
            if (!BridgeRequestKey.IsBoundedIdentifier(iconRequest.WidgetId) ||
                !BridgeRequestKey.IsBoundedIdentifier(iconRequest.RuntimeGeneration) ||
                !BridgeRequestKey.IsBoundedIdentifier(iconRequest.PresentationGeneration) ||
                !WidgetManifestValidator.IsPackageIconAssetId(iconRequest.AssetId) ||
                iconRequest.PackageContentDigest.Length != 64 ||
                iconRequest.SourceSha256.Length != 64 ||
                iconRequest.NormalizedSha256.Length != 64)
                throw new BridgeProtocolException("Package icon request authority is invalid.");
            var (iconCatalog, iconRevision) = _registry.CatalogSnapshot();
            var configured = iconCatalog.GetConfigured(iconRequest.WidgetId);
            if (!string.Equals(
                    configured.PackageContentDigest,
                    iconRequest.PackageContentDigest,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    configured.WorkerFingerprint[..32],
                    iconRequest.RuntimeGeneration,
                    StringComparison.OrdinalIgnoreCase))
                throw new BridgeStalePackageIconAuthorityException(
                    "Package icon content authority is stale.");
            var icon = iconCatalog.ResolvePackageIcon(
                iconRequest.WidgetId,
                iconRequest.PresentationGeneration,
                iconRequest.AssetId,
                iconRequest.NormalizedSha256);
            var (currentCatalog, currentRevision) = _registry.CatalogSnapshot();
            if (currentRevision != iconRevision ||
                !ReferenceEquals(currentCatalog, iconCatalog) ||
                !string.Equals(icon.Metadata.SourceSha256,
                    iconRequest.SourceSha256, StringComparison.Ordinal))
                throw new BridgeStalePackageIconAuthorityException(
                    "Package icon catalog authority changed during resolution.");
            await ReplyAsync(
                BridgeMessageTypes.PackageIcon,
                request.RequestId,
                new
                {
                    widgetId = iconRequest.WidgetId,
                    runtimeGeneration = iconRequest.RuntimeGeneration,
                    presentationGeneration = iconRequest.PresentationGeneration,
                    packageContentDigest = iconRequest.PackageContentDigest,
                    assetId = icon.Metadata.AssetId,
                    sourceSha256 = icon.Metadata.SourceSha256,
                    normalizedSha256 = icon.Metadata.NormalizedSha256,
                    normalizedSvgBase64 = Convert.ToBase64String(icon.NormalizedSvg),
                },
                cancellationToken).ConfigureAwait(false);
            break;
        }

        case BridgeMessageTypes.ResolveEmbeddedMedia:
        {
            var mediaRequest = BridgeJson.FromElement<BridgeEmbeddedMediaRequest>(request.Payload);
            using var mediaAdmission = _registry.AdmitEmbeddedMedia(mediaRequest);
            var bundle = EmbeddedMediaAssetResolver.Resolve(mediaRequest, mediaAdmission.Value);
            await ReplyAsync(
                BridgeMessageTypes.EmbeddedMediaSession,
                request.RequestId,
                bundle,
                cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.NativePlayback:
            await _registry.PublishNativePlaybackAsync(BridgeJson.FromElement<BridgeNativePlayback>(request.Payload), cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new BridgeEmptyPayload(), cancellationToken).ConfigureAwait(false);
            break;
        case BridgeMessageTypes.EmbeddedMediaPlaybackEvent:
        {
            var playbackRequest = BridgeJson.FromElement<BridgeEmbeddedMediaPlaybackEventRequest>(
                request.Payload);
            await _registry.PublishEmbeddedMediaPlaybackEventAsync(
                playbackRequest, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(
                BridgeMessageTypes.Acknowledged, request.RequestId, new { }, cancellationToken)
                .ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.StopWidget:
        case BridgeMessageTypes.StartWidget:
        {
            var change = BridgeJson.FromElement<WidgetIdRequest>(request.Payload);
            await SetWidgetStoppedAsync(change.WidgetId, request.Type == BridgeMessageTypes.StopWidget, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new { widgetId = change.WidgetId }, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.RestartWidget:
        {
            var restartRequest = BridgeJson.FromElement<WidgetIdRequest>(request.Payload);
            using var restartPublication = await _registry.RestartAsync(
                restartRequest.WidgetId, cancellationToken).ConfigureAwait(false);
            var restoredState = restartPublication.Value;
            await ReplyAsync(
                BridgeMessageTypes.Acknowledged,
                request.RequestId,
                new { widgetId = restartRequest.WidgetId, state = restoredState },
                cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.SetWidgetLifecycle:
        {
            var lifecycleRequest = BridgeJson.FromElement<BridgeWidgetLifecycleRequest>(request.Payload);
            ValidateHostState(lifecycleRequest.State);
            if (lifecycleRequest.Presentation is { } establishment)
            {
                var capabilities = establishment.Capabilities ??
                    throw new BridgeProtocolException(
                        "Presentation establishment capabilities are required.");
                using var presentationPublication = await _registry
                    .EstablishPresentationAsync(
                        lifecycleRequest.WidgetId,
                        lifecycleRequest.State,
                        establishment.TransactionKind,
                        capabilities,
                        establishment.BaseSequence,
                        establishment.RecoveryOriginSequence,
                        _sessionCancellation,
                        cancellationToken)
                    .ConfigureAwait(false);
                await ReplyPresentationAsync(
                    request.RequestId,
                    lifecycleRequest.WidgetId,
                    presentationPublication.Value,
                    cancellationToken).ConfigureAwait(false);
                break;
            }
            using var lifecyclePublication = await _registry.SetLifecycleAsync(
                    lifecycleRequest.WidgetId,
                    lifecycleRequest.State,
                    _sessionCancellation,
                    cancellationToken)
                .ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new { }, cancellationToken)
                .ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.BrowserRetention:
        {
            var retained = await _registry.SetBrowserRetentionAsync(BridgeJson.FromElement<BridgeBrowserRetention>(request.Payload),
                _sessionCancellation, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.BrowserRetention, request.RequestId, new BridgeBrowserRetentionResult(retained), cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.PinnedAction:
        {
            var pinnedRequest = BridgeJson.FromElement<BridgePinnedActionRequest>(request.Payload);
            using var pinnedPublication = await _registry.AdmitPinnedActionAsync(pinnedRequest,
                _sessionCancellation, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId,
                new PinnedActionResult(pinnedPublication.Value), cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.Action:
        {
            var actionRequest = BridgeJson.FromElement<BridgeActionRequest>(request.Payload);
            using var actionPublication = await _registry.AdmitActionAsync(
                    actionRequest.WidgetId,
                    actionRequest.Action,
                    _sessionCancellation,
                    cancellationToken,
                    actionRequest.WorkerRun, actionRequest.InlinePreview)
                .ConfigureAwait(false);
            var actionAdmission = actionPublication.Value;
            await ReplyActionAdmissionAsync(
                    request.RequestId, actionAdmission, cancellationToken)
                .ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.PrepareIntent:
        {
            var prepare = BridgeJson.FromElement<BridgeIntentPrepareRequest>(request.Payload);
            var result = await _registry.PrepareIntentAsync(prepare, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.IntentPrepared, request.RequestId, result, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.PrepareWebNotificationIntent:
        {
            var result = await _registry.PrepareWebNotificationIntentAsync(BridgeJson.FromElement<BridgeWebNotificationIntentPrepare>(request.Payload), cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.IntentPrepared, request.RequestId, result, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.PrepareNotificationIntent:
        {
            var result = await _registry.PrepareNotificationIntentAsync(BridgeJson.FromElement<BridgeNotificationIntentPrepare>(request.Payload), cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.IntentPrepared, request.RequestId, result, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.ReleaseNotificationIntent:
        {
            _registry.ReleaseNotificationIntent(BridgeJson.FromElement<BridgeNotificationIntentPrepare>(request.Payload));
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new BridgeEmptyPayload(), cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.PrepareWidgetSettingsIntent:
        {
            var result = await _registry.PrepareWidgetSettingsIntentAsync(BridgeJson.FromElement<BridgeWidgetManagementRequest>(request.Payload), cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.IntentPrepared, request.RequestId, result, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.PrepareAppUpdateIntent:
        {
            var result = await _registry.PrepareAppUpdateIntentAsync(cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.IntentPrepared, request.RequestId, result, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.PrepareAppearanceIntent:
        {
            var result = await _registry.PrepareAppearanceIntentAsync(cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.IntentPrepared, request.RequestId, result, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.StartAppUpdateCheck:
        {
            var status = await _appUpdates.CheckAtStartupAsync(cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.AppUpdateChanged, request.RequestId, status, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.CommitIntent:
        {
            var commit = BridgeJson.FromElement<BridgeIntentCommitRequest>(request.Payload);
            var result = await _registry.CommitIntentAsync(commit, cancellationToken).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.IntentCompleted, request.RequestId, result, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.CancelIntent:
        {
            await _registry.CancelIntentAsync(BridgeJson.FromElement<BridgeIntentCancelRequest>(request.Payload)).ConfigureAwait(false);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId, new { }, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.ControllerInput:
        {
            var controllerRequest = BridgeJson.FromElement<BridgeControllerInputRequest>(request.Payload);
            ValidateControllerInput(controllerRequest.Input);
            if (controllerRequest.ExpectedActionId is not null &&
                (controllerRequest.Input.Context is not
                     (ControllerInputContext.OpenWidget or
                      ControllerInputContext.PinnedSurface) ||
                 !BridgeRequestKey.IsBoundedIdentifier(
                     controllerRequest.ExpectedActionId)))
                throw new BridgeProtocolException(
                    "Expected controller action authority is invalid.");
            if (controllerRequest.ExpectedActionId is not null &&
                controllerRequest.ExpectedSelectOptionActionId is not null)
                throw new BridgeProtocolException(
                    "Controller input cannot combine exact action authority kinds.");
            if (controllerRequest.ExpectedSelectOptionActionId is not null &&
                (!(controllerRequest.Input.Context is
                       (ControllerInputContext.OpenWidget or
                        ControllerInputContext.PinnedSurface) &&
                   controllerRequest.Input.Button == ControllerButton.A &&
                   controllerRequest.Input.Phase == ControllerEventPhase.Pressed &&
                   controllerRequest.Input.RequestedValue is null) ||
                 !BridgeRequestKey.IsBoundedIdentifier(
                     controllerRequest.ExpectedSelectOptionActionId)))
                throw new BridgeProtocolException(
                    "Expected Select option action authority is invalid.");
            if (controllerRequest.ObserveTrayCompletion && (controllerRequest.Input.Context != ControllerInputContext.TrayQuickAction || controllerRequest.WorkerRun is null))
                throw new BridgeProtocolException("Only tray actions expose completion.");
            if (controllerRequest.InteractiveShortcut && (!controllerRequest.ObserveTrayCompletion ||
                controllerRequest.Input.Origin != ControllerInputOrigin.AccessibilityAutomation))
                throw new BridgeProtocolException("Interactive shortcuts require a host tray invocation.");
            Task<TrayActionResult>? trayCompletion = null;
            bool refreshTray = false;
            using var controllerPublication = await _registry.SendControllerInputAsync(
                    controllerRequest.WidgetId,
                    controllerRequest.Input,
                    controllerRequest.RuntimeGeneration,
                    _sessionCancellation,
                    cancellationToken,
                    controllerRequest.ExpectedActionId,
                    controllerRequest.ExpectedSelectOptionActionId,
                    controllerRequest.WorkerRun,
                    controllerRequest.ObserveTrayCompletion ? work => trayCompletion = work : null, controllerRequest.InteractiveShortcut,
                    controllerRequest.Input.Context == ControllerInputContext.TrayQuickAction ? () => refreshTray = true : null)
                .ConfigureAwait(false);
            var handled = controllerPublication.Value;
            if (refreshTray)
                await ReplyAsync(BridgeMessageTypes.ControllerInputResult, request.RequestId,
                    new { handled, refreshTray }, cancellationToken).ConfigureAwait(false);
            else
                await ReplyAsync(BridgeMessageTypes.ControllerInputResult, request.RequestId,
                    new { handled }, cancellationToken).ConfigureAwait(false);
            if (controllerRequest.ObserveTrayCompletion && controllerRequest.WorkerRun is { } trayRun)
                _ = PublishTrayCompletionAsync(trayCompletion ?? Task.FromResult(new TrayActionResult(handled)),
                    controllerRequest.WidgetId, controllerRequest.Input.Sequence, trayRun, _sessionCancellation);
            break;
        }
        case BridgeMessageTypes.ConnectProtectedWifi:
            throw new BridgeProtocolException(
                "Protected Wi-Fi requests require the dedicated secret-frame owner.");
        case BridgeMessageTypes.InstallLocalWidgetPackage:
        {
            if (_localPackageImport is null)
                throw new BridgeProtocolException(
                    "Local widget package installation is unavailable.");
            var installRequest = BridgeJson.FromElement<BridgeLocalWidgetPackageInstallRequest>(
                request.Payload);
            _localPackageImport.Start(installRequest, _sessionCancellation);
            await ReplyAsync(
                BridgeMessageTypes.Acknowledged,
                request.RequestId,
                new { operationId = installRequest.OperationId },
                cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.ApproveLocalWidgetPackageInstall:
        {
            if (_localPackageImport is null) throw new BridgeProtocolException("Local widget installation is unavailable.");
            var approval = BridgeJson.FromElement<BridgeLocalWidgetPackageInstallApprovalRequest>(request.Payload);
            var approved = _localPackageImport.Approve(approval.OperationId, approval.Approved);
            await ReplyAsync(BridgeMessageTypes.Acknowledged, request.RequestId,
                new { operationId = approval.OperationId, approved }, cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.CancelLocalWidgetPackageInstall:
        {
            if (_localPackageImport is null)
                throw new BridgeProtocolException(
                    "Local widget package installation is unavailable.");
            var cancelRequest = BridgeJson.FromElement<BridgeLocalWidgetPackageInstallCancelRequest>(
                request.Payload);
            var cancelled = _localPackageImport.Cancel(cancelRequest.OperationId);
            await ReplyAsync(
                BridgeMessageTypes.Acknowledged,
                request.RequestId,
                new { operationId = cancelRequest.OperationId, cancelled },
                cancellationToken).ConfigureAwait(false);
            break;
        }
        case BridgeMessageTypes.QuickAction:
        {
            var quickRequest = BridgeJson.FromElement<BridgeQuickActionRequest>(request.Payload);
            using var quickPublication = await _registry.AdmitQuickActionAsync(
                    quickRequest.WidgetId,
                    quickRequest.QuickActionId,
                    quickRequest.Sequence,
                    quickRequest.MonotonicTimestampMicroseconds,
                    _sessionCancellation,
                    cancellationToken)
                .ConfigureAwait(false);
            var quickAdmission = quickPublication.Value;
            await ReplyActionAdmissionAsync(request.RequestId, quickAdmission, cancellationToken)
                .ConfigureAwait(false);
            break;
        }
        default:
            throw new BridgeProtocolException($"Unknown bridge request type '{request.Type}'.");
        }
    }

    private async Task DispatchRequestAsync(
        BridgeEnvelope request,
        BridgeRequestKey requestKey,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!requestKey.IsKnown)
                throw new BridgeProtocolException(requestKey.Kind == BridgeRequestKind.Unknown
                    ? $"Unknown bridge request type '{request.Type}'."
                    : $"Bridge request '{request.Type}' has an invalid payload.");
            await HandleRequestAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (BridgeWidgetRequestException exception)
        {
            ReportWidgetRequestFailure(
                _requestDiagnosticSink, exception, request.RequestId);
            await ReplyRequestFailureAsync(request.RequestId, exception, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            requestKey.WidgetId is null && exception is not OutOfMemoryException)
        {
            await ReplyRequestFailureAsync(request.RequestId, exception, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is BridgeProtocolException or
            BridgeStaleControllerInputAuthorityException or
            BridgeStalePinnedInputAuthorityException or
            BridgeStaleIndexedInputAuthorityException or BridgeRetiredIndexedLeaseException or BridgeStaleMediaAuthorityException or
            BridgeStaleArtworkAuthorityException or
            BridgeStalePackageIconAuthorityException or BridgeWidgetStoppedException or
            BridgeStalePresentationBaseException or JsonException)
        {
            await ReplyRequestFailureAsync(request.RequestId, exception, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    internal static void ReportWidgetRequestFailure(
        Action<BridgeWidgetRequestDiagnostic>? diagnosticSink,
        BridgeWidgetRequestException exception,
        long bridgeRequestId = 0)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (diagnosticSink is null ||
            exception.RequestType is null ||
            exception.WorkerErrorCode is null)
            return;

        try
        {
            diagnosticSink(BridgeWidgetRequestDiagnostic.From(
                exception, bridgeRequestId));
        }
        catch (Exception diagnosticException) when (diagnosticException is not OutOfMemoryException)
        {
            // Developer diagnostics are observational and cannot own the Bridge reply.
        }
    }

    private async Task<WidgetEncodedArtwork?> ResolveIndexedBrokerArtworkAsync(ConfiguredWidget configured,
        string handle, CancellationToken cancellationToken)
    {
        if (_appLibraryArtwork is null) return null;
        var identity = new BrokerWidgetIdentity(configured.PackageId, configured.PublisherId, configured.InstanceId);
        var encoded = await _appLibraryArtwork.ResolveAsync(identity, handle, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return encoded is not null && _appLibraryArtwork.IsCurrent(identity, handle)
            ? new WidgetEncodedArtwork(WidgetArtworkContentType.Png, Convert.FromBase64String(encoded)) : null;
    }

    private async Task ReplyRequestFailureAsync(
        long requestId,
        Exception exception,
        CancellationToken cancellationToken)
    {
        try
        {
            await ReplyAsync(
                    BridgeMessageTypes.Error,
                    requestId,
                    CreateRequestFailure(exception),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    internal static BridgeError CreateRequestFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return new BridgeError(
            exception switch
            {
                BridgeStalePresentationBaseException => "stale_presentation_base",
                BridgeStaleControllerInputAuthorityException => "stale_controller_input_authority",
                BridgeStalePinnedInputAuthorityException => "stale_pinned_input_authority",
                BridgeStaleIndexedInputAuthorityException => "stale_indexed_input_authority",
                BridgeRetiredIndexedLeaseException => "indexed_retired",
                BridgeStaleMediaAuthorityException media => media.Code,
                BridgeStaleArtworkAuthorityException => "stale_artwork_authority",
                BridgeStalePackageIconAuthorityException => "stale_package_icon_authority",
                BridgeWidgetStoppedException => "widget_stopped",
                _ => "request_failed",
            },
            SafeMessage(exception));
    }

    private async Task DispatchProtectedWifiRequestAsync(
        BridgeEnvelope envelope,
        BridgeRequestKey requestKey,
        BridgeProtectedWifiRequest request,
        BridgeProtectedWifiSecret secret,
        CancellationToken cancellationToken)
    {
        using (secret)
        try
        {
            if (!requestKey.IsKnown)
                throw new BridgeProtocolException("Protected Wi-Fi request is invalid.");
            if (_platformBackend is not IProtectedWifiHostBackend protectedWifi)
                throw new BridgeProtocolException("Protected Wi-Fi service is unavailable.");
            if (secret.Characters.Length != request.SecretLength)
                throw new BridgeProtocolException("Protected Wi-Fi request is invalid.");
            using var publication = _registry.AdmitProtectedWifi(
                request.WidgetId, request.RuntimeGeneration);
            await ProtectedWifiPermissionPolicy.DemandAsync(
                publication.Value, _consentStore, cancellationToken).ConfigureAwait(false);
            var networks = await _platformBackend.GetAvailableWifiNetworksAsync(cancellationToken).ConfigureAwait(false);
            if (!NetworkControlsHostPolicy.TryResolveNetworkId(request.SourceElementId, networks, out var networkId))
                throw new BridgeProtocolException("That Wi-Fi scan entry has expired. Scan again before entering a password.");
            var result = await protectedWifi.ConnectProtectedWifiAsync(
                networkId, secret.Characters, cancellationToken).ConfigureAwait(false);
            secret.Dispose();
            await ReplyAsync(
                BridgeMessageTypes.Acknowledged,
                envelope.RequestId,
                new { status = result.Status, code = result.Code },
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            try
            {
                await ReplyAsync(
                        BridgeMessageTypes.Error,
                        envelope.RequestId,
                        new BridgeError("request_failed", SafeMessage(exception)),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
        }
    }

    private async Task ReplyActionAdmissionAsync(
        long requestId,
        WidgetOperationAdmission admission,
        CancellationToken cancellationToken)
    {
        var (type, payload) = admission switch
        {
            WidgetOperationAdmission.RejectedInactive => (
                BridgeMessageTypes.Error,
                BridgeJson.ToElement(new BridgeError(
                    "action_inactive", "The widget is not active."))),
            WidgetOperationAdmission.RejectedCapacity => (
                BridgeMessageTypes.Error,
                BridgeJson.ToElement(new BridgeError(
                    "action_saturated", "The widget action queue is full."))),
            WidgetOperationAdmission.Enqueued or WidgetOperationAdmission.Replaced => (
                BridgeMessageTypes.Acknowledged,
                BridgeJson.ToElement(new { admission })),
            _ => throw new BridgeProtocolException(
                $"Worker returned invalid action admission '{admission}'."),
        };
        await SendAsync(new BridgeEnvelope
        {
            Type = type,
            RequestId = requestId,
            Payload = payload,
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static bool IsTrustedSettings(ConfiguredWidget configured) =>
        !configured.RequiresAppContainer &&
        configured.DeclaredCapabilities.Count == 0 &&
        string.Equals(configured.Id, "settings", StringComparison.Ordinal) &&
        string.Equals(configured.PackageId, "widgetrail.firstparty.settings", StringComparison.Ordinal) &&
        string.Equals(configured.PublisherId, "widgetrail.firstparty", StringComparison.Ordinal);

    internal static bool IsTrustedControllerMapper(ConfiguredWidget configured) =>
        configured.Id == "controller-mapper" && configured.PackageId == "widgetrail.firstparty.controller-mapper" &&
        configured.RequiresAppContainer && (configured.UsesGenericWorkerHost || configured.UsesNativeWorker) &&
        configured.ExecutionTrust == WidgetExecutionTrust.Sandboxed && configured.VerifiedPackageFiles.Count > 0 &&
        configured.PackageContentDigest.Length == 64 &&
        (configured.GrantsBundledPermissionDefaults && configured.PublisherId == "widgetrail.firstparty" ||
         configured.MatchesControllerMapperRelease && configured.PublisherId ==
            (WidgetPackagePolicy.ReleaseFingerprint is { } signer ? $"signed.{signer}" : $"unsigned.{configured.PackageContentDigest}"));

    internal static bool IsTrustedMarketplace(ConfiguredWidget configured) =>
        configured.GrantsBundledPermissionDefaults && configured.RequiresAppContainer && (configured.UsesGenericWorkerHost || configured.UsesNativeWorker) &&
        configured.ExecutionTrust == WidgetExecutionTrust.Sandboxed && configured.VerifiedPackageFiles.Count > 0 &&
        configured.PackageContentDigest.Length == 64 && configured.PackageId == "widgetrail.firstparty.marketplace" &&
        configured.PublisherId == "widgetrail.firstparty";

    private IBridgeWidgetClient CreateWidgetClient(
        ConfiguredWidget configured,
        Func<IDisposable> processLeaseFactory)
    {
        if(configured.UserWebApp is not null)return new HostWebAppClient(configured);
        var idleLease = WidgetResidencyPolicies.Resolve(configured.ResidencyPolicy).Mode == WidgetResidencyMode.UnloadAfterIdle
            ? new WorkerIdleLease() : null;
        var client = new WidgetProcessClient(new WidgetProcessOptions
        {
            ExecutablePath = configured.WorkerExecutable,
            NativePackageWorker = configured.UsesNativeWorker,
            Arguments = configured.WorkerArguments,
            WidgetInstanceId = configured.InstanceId,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            RequestTimeout = TimeSpan.FromSeconds(2),
            MaximumMessageBytes = _maximumMessageBytes,
            MaximumRestartAttempts = 2,
            StartupExitDiagnostics = configured.UsesGenericWorkerHost
                ? WidgetWorkerStartupDiagnostics.LoaderExitCodes
                : new Dictionary<int, string>(),
            WorkerDiagnosticRoot = _workerDiagnosticRoot,
            ProcessLeaseFactory = processLeaseFactory,
            ContentLeaseFactory = configured.ContentLeaseFactory,
            IsolationPolicy = configured.ExecutionTrust ==
                WidgetExecutionTrust.FullTrustCurrentUser
                    ? WidgetWorkerIsolationPolicy.FullTrustCommunity
                    : configured.RequiresAppContainer
                        ? WidgetWorkerIsolationPolicy.RequireAppContainer
                        : WidgetWorkerIsolationPolicy.HostTrustedJobOnly,
            IsolationKey = configured.IsolationKey,
            ReadOnlyPaths = configured.ReadOnlyPaths,
            CompanionSessionFactory = IsTrustedSettings(configured)
                ? context => new DiagnosticsWidgetProcessCompanion(
                    CreateDiagnosticsAsync,
                    _authorityRecovery.RetryAsync,
                    _localData.InspectAsync,
                    _localData.ClearAsync,
                    _packageUninstall.InspectAsync,
                    _packageUninstall.UninstallAsync,
                    context, _supportsExclusiveControllerControl ? _controllers.SetAsync : null, RequestApplicationControlAsync,
                    _ => ValueTask.FromResult(TakePackageNotification(configured.PublicDescriptor().RuntimeGeneration)),
                    _localData.InspectBuiltInAsync, _localData.ClearBuiltInAsync,
                    () => _appearance?.Display ?? OverlayDisplayContext.Unavailable,
                    settingsRoot: _settingsRoot,
                    exclusiveControllerControl: _supportsExclusiveControllerControl,
                    heldDpadScroll: _supportsHeldDpadScroll,
                    startupRegistration: _supportsStartupRegistration,
                    marketplace: _marketplace is null ? null : HandleSettingsMarketplaceAsync,
                    appUpdates: _appUpdates.HandleAsync)
                : _consentStore is null || _platformBackend is null
                    ? null
                    : CreateCompanionFactory(configured, idleLease),
        });
        return new WidgetProcessBridgeClient(client, idleLease);
    }

    private PlatformWidgetPackageNotification TakePackageNotification(string generation)
    {
        var local = _localPackageImport?.TakeNotification(generation) ?? PlatformWidgetPackageNotification.Empty;
        return local.Message.Length != 0 ? local : _marketplace?.TakeNotification() ?? PlatformWidgetPackageNotification.Empty;
    }

    private Task PublishClientInvalidation(
        BridgeClientInvalidation invalidation,
        CancellationToken cancellationToken) =>
        SendEventAsync(
            BridgeMessageTypes.Invalidation,
            // Worker revisions restart at one after idle unload or replacement.
            // The bridge connection outlives those runs; its refresh signals must
            // remain monotonic or consumers suppress new updates as duplicates.
            // The registry still owns current-run admission and coalescing.
            new BridgeInvalidation(invalidation.WidgetId, Interlocked.Increment(ref _invalidationSequence)),
            cancellationToken);

    private Task PublishClientActionFailure(
        BridgeClientActionFailure item,
        CancellationToken cancellationToken) =>
        SendEventAsync(
            BridgeMessageTypes.Failure,
            new
            {
                widgetId = item.WidgetId,
                runtimeGeneration = item.RuntimeGeneration,
                reason = "controllerActionFailed",
                item.Failure.ActionId,
                item.Failure.SourceElementId,
                item.Failure.Message,
                canRestart = false,
            },
            cancellationToken);

    private Task PublishClientFailure(
        BridgeClientRuntimeFailure item,
        CancellationToken cancellationToken) =>
        SendEventAsync(
            BridgeMessageTypes.Failure,
            new
            {
                widgetId = item.WidgetId,
                reason = item.Failure.Reason,
                item.Failure.ExitCode,
                item.Failure.DiagnosticCode,
                item.Failure.RestartsUsed,
                item.Failure.CanRestart,
            },
            cancellationToken);

    private BridgeResolvedStyleSnapshot ResolveIndexedStyles(ConfiguredWidget configured, IndexedCollectionRange range)
    {
        if (_appearance is null) return new(0, BridgeRenderStyleResolver.ResolveRange(range, configured.CompiledTheme));
        var snapshot = _appearance.ResolveWidgetThemeSnapshot(configured.Id, configured.StylePackage);
        return new(snapshot.Revision, BridgeRenderStyleResolver.ResolveRange(range, snapshot.Theme, snapshot.Motion));
    }

    private BridgeResolvedStyleSnapshot ResolveSnapshotStyles(ConfiguredWidget configured, ViewSnapshot snapshot)
    {
        if (_appearance is null) return new(0, BridgeRenderStyleResolver.Resolve(snapshot, configured.CompiledTheme));
        var theme = _appearance.ResolveWidgetThemeSnapshot(configured.Id, configured.StylePackage);
        return new(theme.Revision, BridgeRenderStyleResolver.Resolve(snapshot, theme.Theme, theme.Motion));
    }

    private async Task ReplySnapshotAsync(
        long requestId,
        string widgetId,
        BridgeClientSnapshot snapshotResult,
        WidgetPresentationTransactionKind transactionKind,
        long baseSequence,
        long recoveryOriginSequence,
        CancellationToken cancellationToken)
    {
        var snapshot = snapshotResult.Snapshot;
        var configuredForStyle = snapshotResult.Configured;
        var styles = ResolveSnapshotStyles(configuredForStyle, snapshot);
        var renderStyles = styles.RenderStyles;
        var windowPreviews = _supportsWindowPreviews
            ? await WindowPreviewResolver.ResolveAsync(_consentStore, configuredForStyle, snapshot, cancellationToken).ConfigureAwait(false)
            : null;
        var snapshotBytes = SnapshotJson.Serialize(snapshot);
        using var document = JsonDocument.Parse(snapshotBytes);
        // ToElement serializes synchronously and owns its result. The source
        // document stays alive through that call, so no inner clone is needed.
        await SendAsync(new BridgeEnvelope
        {
            Type = BridgeMessageTypes.Snapshot,
            RequestId = requestId,
            Payload = BridgeJson.ToElement(new
            {
                widgetId,
                transactionKind,
                baseSequence,
                recoveryOriginSequence,
                workerRun = snapshotResult.WorkerRun,
                snapshot = document.RootElement,
                renderStyles,
                appearanceRevision = styles.Revision,
                windowPreviews = windowPreviews is { Count: > 0 } ? windowPreviews : null,
            }),
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task ReplyPresentationAsync(
        long requestId,
        string widgetId,
        BridgeClientPresentation presentation,
        CancellationToken cancellationToken)
    {
        if (presentation.Update is null)
        {
            await ReplySnapshotAsync(
                requestId,
                widgetId,
                new BridgeClientSnapshot(presentation.Configured, presentation.Snapshot) { WorkerRun = presentation.WorkerRun },
                presentation.TransactionKind,
                presentation.RequestBaseSequence,
                presentation.RecoveryOriginSequence,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var styles = ResolveSnapshotStyles(presentation.Configured, presentation.Snapshot);
        var renderStyles = styles.RenderStyles;
        var windowPreviews = _supportsWindowPreviews
            ? await WindowPreviewResolver.ResolveAsync(_consentStore, presentation.Configured, presentation.Snapshot, cancellationToken).ConfigureAwait(false)
            : null;
        var updateBytes = PresentationUpdateJson.Serialize(presentation.Update);
        using var document = JsonDocument.Parse(updateBytes);
        await SendAsync(new BridgeEnvelope
        {
            Type = BridgeMessageTypes.PresentationUpdate,
            RequestId = requestId,
            Payload = BridgeJson.ToElement(new
            {
                widgetId,
                transactionKind = presentation.TransactionKind,
                baseSequence = presentation.RequestBaseSequence,
                recoveryOriginSequence = presentation.RecoveryOriginSequence,
                update = document.RootElement,
                renderStyles,
                appearanceRevision = styles.Revision,
                windowPreviews = windowPreviews is { Count: > 0 } ? windowPreviews : null,
            }),
        }, cancellationToken).ConfigureAwait(false);
    }

    private Func<WidgetProcessCompanionContext, IWidgetProcessCompanionSession>
        CreateCompanionFactory(ConfiguredWidget configured, WorkerIdleLease? idleLease)
    {
        if (_consentStore is null || _platformBackend is null)
            throw new BridgeProtocolException(
                $"Widget '{configured.Id}' requires host services, but the broker is unavailable.");
        return context => new BrokerWidgetProcessCompanion(
            configured.PackageId,
            configured.PublisherId,
            configured.InstanceId,
            configured.DeclaredCapabilities,
            _consentStore,
            _platformBackend,
            context,
            artworkRegistry: _appLibraryArtwork!,
            summaries: _widgetSummaries, publishesSummary: configured.Intents?.Handles.Any(h => h.Id == WidgetIntentContracts.OpenSummaryProvider) == true,
            hostEffectSink: effect => PublishHostEffect(
                configured.Id, configured.WorkerFingerprint, effect),
            diagnosticSink: diagnostic =>
                _capabilityDiagnosticSink?.Invoke(configured.Id, diagnostic),
            notifications: (command, token) => PublishWidgetNotificationAsync(configured, command, token),
            activity: (value, token) => PublishWidgetActivityAsync(configured, value, token),
            backgroundWork: idleLease?.OpenRun(), playerName: configured.Name,
            webSessionWidgetId: configured.Id,
            controllerMapping: IsTrustedControllerMapper(configured) && _mapping is not null ? ExecuteControllerMappingAsync : null,
            marketplace: IsTrustedMarketplace(configured) && _marketplace is not null ? HandleMarketplaceWidgetAsync : null);
    }

    private async ValueTask<ControllerMappingSnapshot> ExecuteControllerMappingAsync(ControllerMappingCommand command, CancellationToken token)
    {
        var snapshot = await _mapping!.ExecuteAsync(command, token).ConfigureAwait(false);
        // The write has committed. Signal a reread without transferring controller
        // bindings or making delivery a prerequisite for reporting save success.
        if (command.Action != "read")
            _ = SendEventAsync(BridgeMessageTypes.ControllerMappingChanged, new { });
        return snapshot;
    }

    private ValueTask<MarketplaceSnapshot> HandleSettingsMarketplaceAsync(MarketplaceCommand command, CancellationToken token)
    {
        if (command.Action is "themes" or "theme-status" or "theme-install" or "theme-install-apply" or "theme-apply")
            throw new PlatformDiagnosticsException("invalid_marketplace_command");
        return _marketplace!.HandleAsync(command, token);
    }

    private async ValueTask<MarketplaceSnapshot> HandleMarketplaceWidgetAsync(MarketplaceCommand command,CancellationToken token)
    {
        try { return _marketplace is null ? MarketplaceSnapshot.Unavailable : await _marketplace.HandleAsync(command,token).ConfigureAwait(false); }
        catch (PlatformDiagnosticsException error) { throw new BrokerException(error.Code,"Catalogue could not complete the request."); }
    }

    private void PublishHostEffect(
        string widgetId,
        string expectedWorkerFingerprint,
        BrokerHostEffect effect)
    {
        if (effect.Kind is not (BrokerHostEffectKind.CloseOverlayAfterAppLaunch or BrokerHostEffectKind.ActivateTaskWindow or BrokerHostEffectKind.OpenPinnedLayout or BrokerHostEffectKind.ClosePinnedLayout or BrokerHostEffectKind.ManagePinnedSurface)) return;
        _ = PublishHostEffectAsync(widgetId, expectedWorkerFingerprint, effect);
    }

    private async Task PublishHostEffectAsync(
        string widgetId,
        string expectedWorkerFingerprint,
        BrokerHostEffect effect)
    {
        using var publication = _registry.TryAdmitHostEffect(
            widgetId, expectedWorkerFingerprint);
        if (publication is null) return;
        var descriptor = publication.Value.Descriptor;
        var sequence = Interlocked.Increment(ref _hostEffectSequence);
        if (effect.Kind == BrokerHostEffectKind.ActivateTaskWindow && effect.WindowTarget is { } activationTarget)
        {
            var activationIdentity = new WidgetRail.WindowsWindowActivation.TaskWindowTarget(
                ulong.Parse(activationTarget.Handle, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture),
                activationTarget.ProcessId,
                ulong.Parse(activationTarget.ProcessCreated, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture),
                activationTarget.ClassName);
            _taskActivations.Offer(sequence, new(widgetId, expectedWorkerFingerprint, descriptor.InstanceId,
                descriptor.RuntimeGeneration, effect.InitiatedAtMilliseconds, activationIdentity, publication.Value.WorkerRun), Environment.TickCount64);
        }
        await SendEventAsync(
            BridgeMessageTypes.HostEffect,
            new BridgeHostEffect(
                widgetId,
                descriptor.RuntimeGeneration,
                effect.Kind switch { BrokerHostEffectKind.ActivateTaskWindow => "activateTaskWindow", BrokerHostEffectKind.OpenPinnedLayout => "openPinnedLayout",
                    BrokerHostEffectKind.ClosePinnedLayout => "closePinnedLayout",
                    BrokerHostEffectKind.ManagePinnedSurface => "managePinnedSurface", _ => "closeOverlayAfterAppLaunch" },
                sequence, effect.InitiatedAtMilliseconds,
                effect.Kind == BrokerHostEffectKind.ActivateTaskWindow && effect.WindowId is { } id && effect.WindowTarget is { } target
                    ? new Dictionary<string, NativeWindowPreviewTarget> { [id] = target } : null,
                effect.PinnedLayoutId,effect.PinnedSelectionId,effect.LaunchStartedAtMilliseconds)).ConfigureAwait(false);
    }

    private async Task PublishTrayCompletionAsync(Task<TrayActionResult> work, string widgetId, long sequence, BridgeWorkerRun worker, CancellationToken session)
    {
        TrayActionResult result;
        try { result = await work.WaitAsync(session).ConfigureAwait(false); }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { return; }
        await SendEventAsync(BridgeMessageTypes.TrayActionFinished, new BridgeTrayActionFinished(widgetId, sequence, worker, result), session).ConfigureAwait(false);
    }

    private async Task SendEventAsync<T>(string type, T payload)
    {
        await SendEventAsync(type, payload, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task SendEventAsync<T>(
        string type,
        T payload,
        CancellationToken publicationCancellation)
    {
        var notificationGateEntered = false;
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(
            _sessionCancellation, publicationCancellation);
        try
        {
            // Only one asynchronous publication may compete with correlated
            // replies at the shared frame writer. Upstream widget lanes retain
            // their existing per-registration bounds and coalescing.
            await _notificationWriteGate.WaitAsync(admission.Token).ConfigureAwait(false);
            notificationGateEntered = true;
            await _frameWriter.WriteNotificationAsync(
                type, payload, publicationCancellation).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or
                                               OperationCanceledException or
                                               ObjectDisposedException or
                                               InvalidOperationException)
        {
            // The main request loop owns native-host disconnect handling.
        }
        finally
        {
            if (notificationGateEntered) _notificationWriteGate.Release();
        }
    }
    private void OnAppearanceChanged(object? sender, ThemeSnapshot snapshot) =>
        _revisionNotifications.Enqueue(
            BridgeRevisionNotificationKind.Appearance,
            snapshot.Revision,
            cancellationToken => SendEventAsync(
                BridgeMessageTypes.AppearanceChanged,
                new BridgeAppearanceChanged(snapshot.Revision),
                cancellationToken));

    private void OnCatalogChanged(object? sender, BridgeCatalogChanged change) =>
        ApplyCatalog(change.Catalog, change.Revision, publishEvent: true);

    internal void ApplyCatalog(BridgeCatalog catalog, long revision, bool publishEvent = true)
    {
        if (_registry.ApplyCatalog(catalog, revision) && publishEvent)
            _revisionNotifications.Enqueue(
                BridgeRevisionNotificationKind.Catalog,
                revision,
                cancellationToken => SendEventAsync(
                    BridgeMessageTypes.CatalogChanged,
                    new BridgeCatalogChangedEvent(revision),
                    cancellationToken));
    }

    private Task ReplyAsync<T>(string type, long requestId, T payload, CancellationToken cancellationToken) =>
        SendAsync(new BridgeEnvelope
        {
            Type = type,
            RequestId = requestId,
            Payload = BridgeJson.ToElement(payload),
        }, cancellationToken);

    private async Task SendAsync(BridgeEnvelope envelope, CancellationToken cancellationToken)
    {
        await _frameWriter.WriteAsync(envelope, cancellationToken).ConfigureAwait(false);
    }

    private sealed class ServerFrameWriteAdapter(WidgetBridgeServer owner)
        : IBridgeFrameWriteAdapter
    {
        public BridgeFrameChannel? Channel => owner._channel;
        public CancellationToken SessionCancellation => owner._sessionCancellation;
        public Task AcquireWriterAsync(CancellationToken cancellationToken) =>
            owner._writeGate.WaitAsync(cancellationToken);
        public void ReleaseWriter() => owner._writeGate.Release();
        public CancellationTokenSource CreateDeadline(TimeSpan timeout)
        {
            var deadline = CancellationTokenSource.CreateLinkedTokenSource(
                owner._sessionCancellation);
            deadline.CancelAfter(timeout);
            return deadline;
        }
        public void AbortSession() =>
            Volatile.Read(ref owner._activeSessionCancellation)?.Cancel();
    }


    private static string ValidatePipeName(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || value.Contains('\\'))
            throw new ArgumentException("Bridge pipe name is invalid.", nameof(value));
        return value;
    }

    private static int DecodedBase64Length(string value)
    {
        if (value.Length == 0) return 0;
        var padding = value.EndsWith("==", StringComparison.Ordinal) ? 2 :
            value.EndsWith('=') ? 1 : 0;
        return checked(value.Length / 4 * 3 - padding);
    }

    private static void ValidateControllerInput(ControllerInputEvent input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Sequence < 0 || input.MonotonicTimestampMicroseconds < 0)
            throw new BridgeProtocolException("Controller input sequence and timestamp cannot be negative.");
        if (input.FocusedElementId is { Length: > 128 })
            throw new BridgeProtocolException("Focused element ID is too long.");
        if (input.RequestedValue is { } requested && !double.IsFinite(requested))
            throw new BridgeProtocolException("Requested controller value must be finite.");
        if (!Enum.IsDefined(input.Origin))
            throw new BridgeProtocolException("Controller input origin is invalid.");
        if (input.Context == ControllerInputContext.TrayQuickAction &&
            (!TrayActionContract.ValidOffer(input.TrayOffer) || input.Sequence <= 0 || input.SnapshotSequence <= 0 ||
             input.Phase != ControllerEventPhase.Pressed || input.RequestedValue is not null || input.FocusedElementId is not null ||
             input.PinnedLayoutId is not null || input.IsPinnedLayoutSelected is not null))
            throw new BridgeProtocolException("Invalid tray invocation.");
        if (input.Context == ControllerInputContext.DashboardQuickAction &&
            (input.Sequence <= 0 || input.SnapshotSequence <= 0))
            throw new BridgeProtocolException(
                "Dashboard input requires positive input and snapshot sequences.");
        if (input.Context == ControllerInputContext.DashboardQuickAction && input.Button is
            ControllerButton.A or ControllerButton.B or ControllerButton.Y or
            ControllerButton.DPadUp or ControllerButton.DPadDown or
            ControllerButton.DPadLeft or ControllerButton.DPadRight)
            throw new BridgeProtocolException(
                "A, B, Y, and D-pad input are owned by the dashboard and cannot be forwarded.");
        if (input.IsDockPanel && (input.Context != ControllerInputContext.PinnedLayoutSelection || input.IsPinnedLayoutSelected != true))
            throw new BridgeProtocolException("Dock presentation requires a layout selection.");
        if(input.PinnedSelectionId is { } identity && (input.Context!=ControllerInputContext.PinnedLayoutSelection ||
            !Guid.TryParseExact(identity,"N",out _)))
            throw new BridgeProtocolException("Pinned selection identity requires a selection notification.");
        if (input.Context == ControllerInputContext.PinnedLayoutSelection &&
            (input.IsPinnedLayoutSelected is null ||
             (input.IsPinnedLayoutSelected == true &&
              !BridgeRequestKey.IsBoundedIdentifier(input.PinnedLayoutId))))
            throw new BridgeProtocolException(
                "Pinned layout selection input is invalid.");
        if (input.Context == ControllerInputContext.PinnedSurface &&
            (input.SnapshotSequence <= 0 ||
             !BridgeRequestKey.IsBoundedIdentifier(input.ActiveInputScopeId) ||
             !BridgeRequestKey.IsBoundedIdentifier(input.FocusedElementId) ||
             !BridgeRequestKey.IsBoundedIdentifier(input.PinnedLayoutId) ||
             input.IsPinnedLayoutSelected is not null))
            throw new BridgeProtocolException(
                "Pinned-surface input requires exact layout, scope, focus, and snapshot authority.");
    }

    private static void ValidateHostState(WidgetLifecycleState state)
    {
        if (state is not (WidgetLifecycleState.Background or
            WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive))
            throw new BridgeProtocolException(
                "Hosts may request only Background, Visible, or Interactive.");
    }

    private static string SafeMessage(Exception exception)
    {
        var message = exception is WidgetProcessException or
            WidgetProcessAdmissionException or BridgeProtocolException or
            BridgeWidgetRequestException or BridgeStalePresentationBaseException or
            BridgeStaleControllerInputAuthorityException or BridgeStalePinnedInputAuthorityException
            ? exception.Message
            : "Widget request failed.";
        if (message.Length > 512) message = message[..512];
        return message.Replace(Environment.NewLine, " ", StringComparison.Ordinal);
    }

}
