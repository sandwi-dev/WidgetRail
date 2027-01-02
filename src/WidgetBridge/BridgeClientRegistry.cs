using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;

namespace WidgetRail.WidgetBridge;

internal sealed record BridgeClientSnapshot(
    ConfiguredWidget Configured,
    ViewSnapshot Snapshot)
{ internal BridgeWorkerRun? WorkerRun { get; init; } }

internal sealed record BridgeClientPresentation(
    ConfiguredWidget Configured,
    WidgetPresentationTransactionKind TransactionKind,
    long RequestBaseSequence,
    long RecoveryOriginSequence,
    ViewSnapshot Snapshot,
    PresentationUpdateBatch? Update)
{ internal BridgeWorkerRun? WorkerRun { get; init; } }

internal sealed record BridgeResolvedArtwork(
    ConfiguredWidget Configured,
    string WorkerFingerprint,
    WidgetArtworkSource? Artwork);

internal sealed record BridgeClientWorkerStatus(
    string Id,
    string Name,
    bool IsRunning,
    int Starts,
    string? FailureCode,
    bool CanRestart)
{
    internal DateTimeOffset? LastFailureAtUtc { get; init; }
    internal int InputOriginCount { get; init; }
}

internal sealed record BridgeClientRegistrySnapshot(
    BridgeCatalog Catalog,
    long CatalogRevision,
    IReadOnlyList<BridgeClientWorkerStatus> Workers,
    WorkerResidencyBudgetSnapshot Residency);

internal sealed record BridgeClientInvalidation(string WidgetId, long Revision);
internal sealed record BridgeClientActionFailure(
    string WidgetId,
    string RuntimeGeneration,
    WidgetActionFailure Failure);
internal sealed record BridgeClientRuntimeFailure(string WidgetId, WidgetFailure Failure);
internal sealed record BridgeWidgetRequestDiagnostic(
    string WidgetId,
    string RequestType,
    string WorkerErrorCode,
    long BridgeRequestId = 0,
    long WorkerRequestId = 0,
    string? ValidationPath = null,
    string? ValidationCode = null,
    string? ValidationField = null,
    string? ValidationState = null,
    string? ValidationIdentifier = null)
{
    private const string ValidationPrefix = "Widget protocol validation failed at ";
    private const int MaximumValidationPathLength = 256;

    internal static BridgeWidgetRequestDiagnostic From(
        BridgeWidgetRequestException exception,
        long bridgeRequestId = 0)
    {
        string? validationPath = null;
        string? validationCode = null;
        string? validationField = null;
        string? validationState = null;
        string? validationIdentifier = null;
        if (string.Equals(exception.WorkerErrorCode,
                WorkerErrorCodes.ProtocolValidationFailed, StringComparison.Ordinal))
            TryParseValidationDiagnostic(
                exception.WorkerDiagnosticMessage, out validationPath, out validationCode,
                out validationField, out validationState, out validationIdentifier);
        return new(
            exception.WidgetId,
            exception.RequestType!,
            exception.WorkerErrorCode!,
            bridgeRequestId,
            exception.WorkerRequestId ?? 0,
            validationPath,
            validationCode,
            validationField,
            validationState,
            validationIdentifier);
    }

    private static bool TryParseValidationDiagnostic(
        string? diagnostic,
        out string? path,
        out string? code,
        out string? field,
        out string? state,
        out string? identifier)
    {
        path = null;
        code = null;
        field = null;
        state = null;
        identifier = null;
        if (diagnostic is null ||
            !diagnostic.StartsWith(ValidationPrefix, StringComparison.Ordinal) ||
            !diagnostic.EndsWith(").", StringComparison.Ordinal))
            return false;

        var separator = diagnostic.LastIndexOf(" (", StringComparison.Ordinal);
        if (separator < ValidationPrefix.Length) return false;
        var candidatePath = diagnostic[ValidationPrefix.Length..separator];
        var components = diagnostic[(separator + 2)..^2].Split("; ",
            StringSplitOptions.None);
        var candidateCode = components[0];
        if (!IsSafeValidationPath(candidatePath) || !IsSafeValidationCode(candidateCode))
            return false;

        path = candidatePath;
        code = candidateCode;
        if (components.Length == 1) return true;
        if (components.Length is < 3 or > 4 ||
            !components[1].StartsWith("field=", StringComparison.Ordinal) ||
            !components[2].StartsWith("state=", StringComparison.Ordinal))
            return true;

        var candidateField = components[1]["field=".Length..];
        var candidateState = components[2]["state=".Length..];
        var candidateIdentifier = components.Length == 4 &&
            components[3].StartsWith("identifier=", StringComparison.Ordinal)
            ? components[3]["identifier=".Length..]
            : null;
        if (!IsSafeValidationField(candidateField) ||
            !IsSafeValidationState(candidateState) ||
            (candidateIdentifier is not null &&
             !ProtocolValidationIdentifierContext.IsSafeIdentifier(candidateIdentifier)) ||
            (candidateIdentifier is null && candidateState is not ("missing" or "unsafe_value")))
            return true;

        field = candidateField;
        state = candidateState;
        identifier = candidateIdentifier;
        return true;
    }

    internal static bool IsSafeValidationField(string field) => field is
        "initial_focus" or "return_focus" or "element_reference" or "action" or
        "context_action";

    internal static bool IsSafeValidationState(string state) => state is
        "missing" or "not_focusable" or "disabled" or "outside_active_scope" or
        "duplicate" or "unknown_action" or "unsafe_value";

    internal static bool IsSafeValidationCode(string code) =>
        code.Length is > 0 and <= 64 && code.All(character =>
            character >= 'a' && character <= 'z' || char.IsAsciiDigit(character) ||
            character == '_');

    internal static bool IsSafeValidationPath(string path)
    {
        if (path.Length is < 1 or > MaximumValidationPathLength || path[0] != '$')
            return false;
        for (var index = 1; index < path.Length;)
        {
            if (path[index] == '.')
            {
                index++;
                var start = index;
                while (index < path.Length &&
                       (char.IsAsciiLetterOrDigit(path[index]) || path[index] == '_'))
                    index++;
                if (index == start) return false;
                continue;
            }
            if (path[index] == '[')
            {
                index++;
                var start = index;
                while (index < path.Length && char.IsAsciiDigit(path[index])) index++;
                if (index == start || index >= path.Length || path[index] != ']') return false;
                index++;
                continue;
            }
            return false;
        }
        return true;
    }
}
internal sealed class BridgeWidgetRequestException : Exception
{
    internal BridgeWidgetRequestException(
        string widgetId,
        string failureCode,
        Exception innerException) : base(
            $"Widget '{widgetId}' runtime request failed ({failureCode}).", innerException)
    {
        WidgetId = widgetId;
        FailureCode = failureCode;
        if (innerException is WidgetProcessException processException)
        {
            RequestType = processException.RequestType;
            WorkerErrorCode = processException.WorkerErrorCode;
            WorkerDiagnosticMessage = processException.WorkerDiagnosticMessage;
            WorkerRequestId = processException.WorkerRequestId;
        }
    }

    internal string WidgetId { get; }
    internal string FailureCode { get; }
    internal string? RequestType { get; }
    internal string? WorkerErrorCode { get; }
    internal string? WorkerDiagnosticMessage { get; }
    internal long? WorkerRequestId { get; }
}
internal sealed record BridgeClientLifetimeDiagnostic(
    string WidgetId,
    long RegistryGeneration,
    WidgetResidencyMode ResidencyMode,
    WidgetProcessLifetimeDiagnostic Process);
internal sealed record BridgeClientNotificationStatus(
    int Pending,
    int DroppedFailures,
    int ActivePublications,
    bool IsRetiring);

internal sealed record BridgeClientReplacement<T>(
    BridgeClientPublication<WidgetLifecycleState> Publication,
    T Result);

internal sealed class BridgeClientPublication<TValue>(
    TValue value,
    Action release) : IDisposable
{
    private Action? _release = release;
    internal TValue Value { get; } = value;
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();

    internal BridgeClientPublication<TNext> Map<TNext>(Func<TValue, TNext> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var release = Interlocked.Exchange(ref _release, null) ??
            throw new ObjectDisposedException(nameof(BridgeClientPublication<TValue>));
        try { return new(map(Value), release); }
        catch
        {
            release();
            throw;
        }
    }
}

internal interface IBridgeWidgetClient : IAsyncDisposable
{
    WorkerIdleLease? IdleLease => null;
    event EventHandler<long>? Invalidated;
    event EventHandler<WidgetActionFailure>? ActionFailed;
    event EventHandler<WidgetFailure>? Failed;
    event EventHandler<WidgetProcessLifetimeDiagnostic>? LifetimeChanged;
    bool IsRunning { get; }
    int Starts { get; }
    Task<ViewSnapshot> GetSnapshotAsync(CancellationToken cancellationToken);
    Task<WidgetRuntimePresentation> PrepareTrayPresentationAsync(string action, string generation, CancellationToken token) =>
        GetPresentationAsync(PresentationUpdateCapabilities.None, generation, 0, WidgetPresentationTransactionKind.OrdinaryCheckpoint, 0, token);
    async Task<WidgetRuntimePresentation> GetPresentationAsync(
        PresentationUpdateCapabilities capabilities,
        string presentationGeneration,
        long baseSequence,
        WidgetPresentationTransactionKind transactionKind,
        long recoveryOriginSequence,
        CancellationToken cancellationToken, int? residentStart = null) =>
        new(
            transactionKind, baseSequence, recoveryOriginSequence,
            await GetSnapshotAsync(cancellationToken).ConfigureAwait(false), null);
    Task<IBridgeIndexedLease> AcquireIndexedRangeAsync(IndexedCollectionRangeRequest request, int expectedStartOrdinal, CancellationToken cancellationToken) =>
        Task.FromException<IBridgeIndexedLease>(new NotSupportedException("Indexed leases are unavailable."));
    // Implementations must use the exact already-running worker, never start/recover,
    // and own bounded cancellation/drain before returning. The registry retains a
    // publication lease until this operation actually ends; no abandoned WaitAsync.
    Task<IndexedCollectionRange> ReadIndexedRangeAsync(IndexedCollectionRangeRequest request, int expectedStartOrdinal, CancellationToken cancellationToken) =>
        Task.FromException<IndexedCollectionRange>(new NotSupportedException("Indexed ranges are unavailable."));
    Task SetLifecycleStateAsync(WidgetLifecycleState state, CancellationToken cancellationToken);
    Task<bool> TryRestoreLifecycleStateAsync(
        WidgetLifecycleState state,
        int expectedStartOrdinal,
        CancellationToken cancellationToken) => Task.FromResult(false);
    Task<WidgetOperationAdmission> AdmitActionAsync(
        WidgetActionEvent action,
        CancellationToken cancellationToken, int? expectedStartOrdinal = null);
    Task<bool> QueryIntentAsync(WidgetIntentRequest intent, WidgetIntentFeedback? feedback, int? expectedStartOrdinal, CancellationToken cancellationToken) => Task.FromResult(false);
    Task<WidgetIntentRequest?> PrepareOutgoingIntentAsync(WidgetIntentRequest intent, int expectedStartOrdinal, CancellationToken cancellationToken) => Task.FromResult<WidgetIntentRequest?>(null);
    Task<WidgetIntentResult> DeliverIntentAsync(WidgetIntentRequest intent, int expectedStartOrdinal, CancellationToken cancellationToken) =>
        Task.FromResult(WidgetIntentResult.Rejected);
    Task<WidgetOperationAdmission> AdmitInlinePreviewActionAsync(InlinePreviewActionInput input, CancellationToken cancellationToken, int? expectedStartOrdinal = null) =>
        Task.FromException<WidgetOperationAdmission>(new NotSupportedException("Inline preview actions are unavailable."));
    Task<WidgetOperationAdmission?> AdmitPinnedActionAsync(PinnedActionInput input, CancellationToken cancellationToken, int? expectedStartOrdinal = null) =>
        Task.FromException<WidgetOperationAdmission?>(new NotSupportedException("Pinned action v1 is unavailable."));
    Task<TextSuggestionResult> SuggestTextAsync(TextSuggestionQuery query, int startOrdinal, CancellationToken token) =>
        Task.FromResult(TextSuggestionResult.NotAvailable);
    Task<WidgetEncodedArtwork?> ResolveArtworkAsync(
        string artworkHandle,
        CancellationToken cancellationToken) =>
        Task.FromResult<WidgetEncodedArtwork?>(null);
    async Task<WidgetArtworkSource?> ResolveArtworkSourceAsync(string artworkHandle, bool allowFileSource, CancellationToken token) =>
        await ResolveArtworkAsync(artworkHandle, token).ConfigureAwait(false);
    Task<WidgetArtworkSource?> ResolveRunningArtworkAsync(string handle, bool allowFile, int start, CancellationToken token) =>
        IsRunning && Starts == start ? ResolveArtworkSourceAsync(handle, allowFile, token) : Task.FromResult<WidgetArtworkSource?>(null);
    Task SendNativePlaybackAsync(NativePlaybackEvent playback, CancellationToken token, int expectedStartOrdinal) =>
        throw new BridgeProtocolException("Native playback requires a current worker.");
    Task SendEmbeddedMediaPlaybackEventAsync(
        EmbeddedMediaPlaybackEvent playbackEvent,
        CancellationToken cancellationToken, int expectedStartOrdinal);
    Task<WidgetProcessClient.InputDispatch> SendControllerInputAsync(
        ControllerInputEvent input,
        WidgetDashboardGestureAuthority? authority,
        CancellationToken cancellationToken, int? expectedStartOrdinal = null);
    Task<bool?> SendRevalidatedControllerInputAsync(
        ControllerInputEvent input, CancellationToken cancellationToken, string? admittedActionId = null, int? expectedStartOrdinal = null) =>
        Task.FromResult<bool?>(null);
    Task TrayWorkDrained => Task.CompletedTask;
    Task UnloadAsync(CancellationToken cancellationToken);
}

internal sealed class WidgetProcessBridgeClient(WidgetProcessClient client, WorkerIdleLease? idleLease = null)
    : IBridgeWidgetClient
{
    public WorkerIdleLease? IdleLease { get; } = idleLease;
    public event EventHandler<long>? Invalidated
    {
        add => client.Invalidated += value;
        remove => client.Invalidated -= value;
    }

    public event EventHandler<WidgetActionFailure>? ActionFailed
    {
        add => client.ActionFailed += value;
        remove => client.ActionFailed -= value;
    }

    public event EventHandler<WidgetFailure>? Failed
    {
        add => client.Failed += value;
        remove => client.Failed -= value;
    }

    public event EventHandler<WidgetProcessLifetimeDiagnostic>? LifetimeChanged
    {
        add => client.LifetimeChanged += value;
        remove => client.LifetimeChanged -= value;
    }

    public Task<bool?> SendRevalidatedControllerInputAsync(
        ControllerInputEvent input, CancellationToken cancellationToken, string? admittedActionId = null, int? expectedStartOrdinal = null) =>
        client.SendRevalidatedControllerInputAsync(input, cancellationToken, admittedActionId, expectedStartOrdinal);

    public bool IsRunning => client.IsRunning;
    public int Starts => client.Starts;
    public Task<ViewSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
        client.GetSnapshotAsync(cancellationToken);
    public Task<WidgetRuntimePresentation> GetPresentationAsync(
        PresentationUpdateCapabilities capabilities,
        string presentationGeneration,
        long baseSequence,
        WidgetPresentationTransactionKind transactionKind,
        long recoveryOriginSequence,
        CancellationToken cancellationToken, int? residentStart = null) =>
        client.GetPresentationAsync(
            capabilities, presentationGeneration, baseSequence,
            transactionKind, recoveryOriginSequence, cancellationToken, residentStart: residentStart);
    public async Task<IBridgeIndexedLease> AcquireIndexedRangeAsync(IndexedCollectionRangeRequest request, int expectedStartOrdinal, CancellationToken cancellationToken) =>
        new WidgetProcessBridgeIndexedLease(await client.AcquireIndexedRangeAsync(request, expectedStartOrdinal, cancellationToken).ConfigureAwait(false));
    public Task<IndexedCollectionRange> ReadIndexedRangeAsync(IndexedCollectionRangeRequest request, int expectedStartOrdinal, CancellationToken cancellationToken) =>
        client.ReadIndexedRangeAsync(request, expectedStartOrdinal, cancellationToken);
    public Task SetLifecycleStateAsync(
        WidgetLifecycleState state,
        CancellationToken cancellationToken) =>
        client.SetLifecycleStateAsync(state, cancellationToken);
    public Task<bool> TryRestoreLifecycleStateAsync(
        WidgetLifecycleState state,
        int expectedStartOrdinal,
        CancellationToken cancellationToken) =>
        client.TryRestoreLifecycleStateAsync(
            state, expectedStartOrdinal, cancellationToken);
    public Task<WidgetOperationAdmission> AdmitActionAsync(
        WidgetActionEvent action,
        CancellationToken cancellationToken, int? expectedStartOrdinal = null) =>
        client.AdmitActionForWorkerAsync(action, cancellationToken, expectedStartOrdinal);
    public Task<bool> QueryIntentAsync(WidgetIntentRequest intent, WidgetIntentFeedback? feedback, int? expectedStartOrdinal, CancellationToken cancellationToken) =>
        client.QueryIntentAsync(intent, feedback, expectedStartOrdinal, cancellationToken);
    public Task<WidgetIntentRequest?> PrepareOutgoingIntentAsync(WidgetIntentRequest intent, int expectedStartOrdinal, CancellationToken cancellationToken) =>
        client.PrepareOutgoingIntentAsync(intent, expectedStartOrdinal, cancellationToken);
    public Task<WidgetIntentResult> DeliverIntentAsync(WidgetIntentRequest intent, int expectedStartOrdinal, CancellationToken cancellationToken) =>
        client.DeliverIntentAsync(intent, expectedStartOrdinal, cancellationToken);
    public Task<WidgetOperationAdmission> AdmitInlinePreviewActionAsync(InlinePreviewActionInput input, CancellationToken cancellationToken, int? expectedStartOrdinal = null) =>
        client.AdmitInlinePreviewActionAsync(input, cancellationToken, expectedStartOrdinal);
    public Task<WidgetOperationAdmission?> AdmitPinnedActionAsync(PinnedActionInput input, CancellationToken cancellationToken, int? expectedStartOrdinal = null) =>
        client.AdmitPinnedActionAsync(input, cancellationToken, expectedStartOrdinal);
    public Task<TextSuggestionResult> SuggestTextAsync(TextSuggestionQuery query, int startOrdinal, CancellationToken token) =>
        client.SuggestTextAsync(query, startOrdinal, token);
    public Task<WidgetEncodedArtwork?> ResolveArtworkAsync(
        string artworkHandle,
        CancellationToken cancellationToken) =>
        client.ResolveArtworkAsync(artworkHandle, cancellationToken);
    public Task<WidgetArtworkSource?> ResolveArtworkSourceAsync(string artworkHandle, bool allowFileSource, CancellationToken token) =>
        client.ResolveArtworkSourceAsync(artworkHandle, allowFileSource, token);
    public Task<WidgetArtworkSource?> ResolveRunningArtworkAsync(string handle, bool allowFile, int start, CancellationToken token) =>
        client.ResolveArtworkSourceAsync(handle, allowFile, token, start);
    public Task SendNativePlaybackAsync(NativePlaybackEvent playback, CancellationToken token, int expectedStartOrdinal) =>
        client.SendNativePlaybackAsync(playback, token, expectedStartOrdinal);
    public Task SendEmbeddedMediaPlaybackEventAsync(
        EmbeddedMediaPlaybackEvent playbackEvent,
        CancellationToken cancellationToken, int expectedStartOrdinal) =>
        client.SendEmbeddedMediaPlaybackEventForWorkerAsync(playbackEvent, cancellationToken, expectedStartOrdinal);
    public Task<WidgetProcessClient.InputDispatch> SendControllerInputAsync(
        ControllerInputEvent input,
        WidgetDashboardGestureAuthority? authority,
        CancellationToken cancellationToken, int? expectedStartOrdinal = null) =>
        client.SendControllerInputForWorkerAsync(input, authority, cancellationToken, expectedStartOrdinal);
    public Task<WidgetRuntimePresentation> PrepareTrayPresentationAsync(string action, string generation, CancellationToken token) =>
        client.GetPresentationAsync(PresentationUpdateCapabilities.None, generation, 0, WidgetPresentationTransactionKind.OrdinaryCheckpoint, 0, token, action);
    public Task TrayWorkDrained => client.TrayWorkDrained;
    public Task UnloadAsync(CancellationToken cancellationToken) =>
        client.UnloadAsync(cancellationToken);
    public ValueTask DisposeAsync() => client.DisposeAsync();
}

internal sealed partial class BridgeClientRegistry : IAsyncDisposable
{
    private static readonly TimeSpan OperationDeadline = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RetireDeadline = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RestartDeadline = TimeSpan.FromSeconds(12);
    private readonly object _gate = new();
    private readonly Dictionary<string, ClientRegistration> _clients =
        new(StringComparer.Ordinal);
    private readonly WorkerResidencyBudget _residentBudget;
    private readonly Func<ConfiguredWidget, Func<IDisposable>, IBridgeWidgetClient> _clientFactory;
    private readonly Func<BridgeClientInvalidation, CancellationToken, Task> _invalidated;
    private readonly Func<BridgeClientActionFailure, CancellationToken, Task> _actionFailed;
    private readonly Func<BridgeClientRuntimeFailure, CancellationToken, Task> _failed;
    private readonly Action<BridgeClientLifetimeDiagnostic>? _lifetimeDiagnostic;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly HashSet<ClientRegistration> _activeRetirements = [];
    private int _terminalFailureCount;
    private Exception? _firstTerminalFailure;
    private int _activeRestarts;
    private TaskCompletionSource? _restartsDrained;
    private BridgeCatalog _catalog;
    private long _catalogRevision;
    private long _nextRegistrationGeneration;
    private bool _disposed;
    private readonly TaskCompletionSource _terminal = new(
        TaskCreationOptions.RunContinuationsAsynchronously);

    internal BridgeClientRegistry(
        BridgeCatalog catalog,
        WorkerResidencyBudgetOptions residencyBudget,
        Func<ConfiguredWidget, Func<IDisposable>, IBridgeWidgetClient> clientFactory,
        Func<BridgeClientInvalidation, CancellationToken, Task> invalidated,
        Func<BridgeClientActionFailure, CancellationToken, Task> actionFailed,
        Func<BridgeClientRuntimeFailure, CancellationToken, Task> failed,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Action<BridgeClientLifetimeDiagnostic>? lifetimeDiagnostic = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _residentBudget = new WorkerResidencyBudget(
            residencyBudget ?? throw new ArgumentNullException(nameof(residencyBudget)));
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _invalidated = invalidated ?? throw new ArgumentNullException(nameof(invalidated));
        _actionFailed = actionFailed ?? throw new ArgumentNullException(nameof(actionFailed));
        _failed = failed ?? throw new ArgumentNullException(nameof(failed));
        _delay = delay ?? Task.Delay;
        _lifetimeDiagnostic = lifetimeDiagnostic;
    }

    // One admitted residency slot remains observable through terminal cleanup.
    // Reaching zero is therefore the exact worker-resource retirement boundary,
    // not merely the earlier point where a session stops accepting operations.
    internal int RunningWorkerCount => _residentBudget.Snapshot.TotalWorkers;

    internal WorkerResidencyBudgetSnapshot ResidencyBudget => _residentBudget.Snapshot;

    internal bool IsGateHeldByCurrentThread => Monitor.IsEntered(_gate);

    internal BridgeClientNotificationStatus NotificationStatus(string widgetId)
    {
        lock (_gate)
        {
            var registration = _clients.TryGetValue(widgetId, out var current)
                ? current
                : throw new BridgeProtocolException($"Unknown widget '{widgetId}'.");
            return new BridgeClientNotificationStatus(
                registration.NotificationLane.PendingCount,
                registration.NotificationLane.DroppedFailures,
                registration.ActivePublications,
                registration.IsRetiring);
        }
    }

    internal Task DrainNotificationsAsync(string widgetId)
    {
        lock (_gate)
        {
            var registration = _clients.TryGetValue(widgetId, out var current)
                ? current
                : throw new BridgeProtocolException($"Unknown widget '{widgetId}'.");
            return registration.NotificationLane.DrainAsync();
        }
    }

    internal (BridgeCatalog Catalog, long Revision) CatalogSnapshot()
    {
        lock (_gate) return (_catalog, _catalogRevision);
    }

    internal BridgeClientRegistrySnapshot DiagnosticsSnapshot()
    {
        lock (_gate)
        {
            var workers = _catalog.Widgets.Select(descriptor =>
            {
                _clients.TryGetValue(descriptor.Id, out var registration);
                var failure = registration?.LastFailure;
                return new BridgeClientWorkerStatus(
                    descriptor.Id,
                    descriptor.Name,
                    registration is { IsRetiring: false } && registration.Client.IsRunning,
                    registration?.Client.Starts ?? 0,
                    failure?.Code,
                    failure?.CanRestart ?? false)
                {
                    LastFailureAtUtc = failure?.AtUtc,
                    InputOriginCount = registration?.InputOriginCount ?? 0,
                };
            }).ToArray();
            return new BridgeClientRegistrySnapshot(
                _catalog, _catalogRevision, workers, _residentBudget.Snapshot);
        }
    }

    internal async Task<BridgeClientPublication<BridgeClientSnapshot>> GetSnapshotAsync(
        string widgetId,
        CancellationToken sessionCancellation,
        CancellationToken cancellationToken)
    {
        var publication = await GetPresentationAsync(
            widgetId,
            WidgetPresentationTransactionKind.OrdinaryCheckpoint,
            PresentationUpdateCapabilities.None,
            baseSequence: 0,
            recoveryOriginSequence: 0,
            sessionCancellation,
            cancellationToken).ConfigureAwait(false);
        return publication.Map(value =>
            new BridgeClientSnapshot(value.Configured, value.Snapshot) { WorkerRun = value.WorkerRun });
    }

    private static void DemandTrayPreparation(ConfiguredWidget widget, BridgeTrayPreparation request)
    {
        var descriptor = widget.PublicDescriptor();
        if (descriptor.IsStopped || descriptor.RuntimeGeneration != request.RuntimeGeneration ||
            descriptor.PresentationGeneration != request.PresentationGeneration ||
            !descriptor.AvailableTrayActions.Any(action => action.Id == request.ActionId && action.WakeOnInvoke))
            throw new BridgeStaleControllerInputAuthorityException("This package does not offer the requested wake action.");
    }

    internal async Task<BridgeClientPublication<BridgeClientPresentation>> GetPresentationAsync(
        string widgetId,
        WidgetPresentationTransactionKind transactionKind,
        PresentationUpdateCapabilities capabilities,
        long baseSequence,
        long recoveryOriginSequence,
        CancellationToken sessionCancellation,
        CancellationToken cancellationToken,
        BridgeTrayPreparation? trayPreparation = null, string? intentTicket = null)
    {
        ValidatePresentationRequest(
            transactionKind, capabilities, baseSequence, recoveryOriginSequence);
        if (intentTicket is not null)
        {
            if (trayPreparation is not null || transactionKind != WidgetPresentationTransactionKind.OrdinaryCheckpoint)
                throw new BridgeProtocolException("Background intent preparation requires its own checkpoint.");
            lock (_gate) DemandBackgroundIntent(intentTicket, _catalog.GetConfigured(widgetId));
        }
        if (trayPreparation is not null)
        {
            if (transactionKind != WidgetPresentationTransactionKind.OrdinaryCheckpoint)
                throw new BridgeProtocolException("Tray preparation requires a checkpoint.");
            lock (_gate) DemandTrayPreparation(_catalog.GetConfigured(widgetId), trayPreparation);
        }
        var registration = await GetOrCreateAsync(widgetId, cancellationToken).ConfigureAwait(false);
        await registration.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var coldTrayWake = false;
        try
        {
            DemandCurrent(registration);
            coldTrayWake = trayPreparation is not null && !registration.Client.IsRunning;
            var preserveIdle = trayPreparation is not null && registration.PreserveOrdinaryIdleDeadline;
            if (intentTicket is not null)
            {
                lock (_gate) DemandBackgroundIntent(intentTicket, registration.Configured);
            }
            if (trayPreparation is not null)
            {
                DemandTrayPreparation(registration.Configured, trayPreparation);
                if (trayPreparation.InteractiveShortcut != (registration.HostLifecycle == WidgetLifecycleState.Interactive))
                    throw new BridgeStaleControllerInputAuthorityException("The shortcut target's input context changed.");
            }
            if ((trayPreparation is not null || intentTicket is not null) && !registration.Client.IsRunning)
                await ExecuteClientOperationAsync(registration, (client, token) =>
                    client.SetLifecycleStateAsync(WidgetLifecycleState.Background, token), cancellationToken).ConfigureAwait(false);
            var residencyMode = WidgetResidencyPolicies.Resolve(
                registration.Configured.ResidencyPolicy).Mode;
            var hiddenAndRestricted = intentTicket is null && trayPreparation is null &&
                registration.HostLifecycle == WidgetLifecycleState.Background &&
                residencyMode is WidgetResidencyMode.SuspendWhenHidden or
                    WidgetResidencyMode.UnloadAfterIdle;
            var incremental = transactionKind ==
                WidgetPresentationTransactionKind.IncrementalUpdate;
            if (incremental && registration.CachedSnapshot?.Sequence != baseSequence)
                throw new BridgeStalePresentationBaseException();
            var retainedWorkerStart = 0;
            WidgetRuntimePresentation presentation;
            // Suspended widgets cannot push invalidations. One acknowledged
            // tray gesture can update its offer from the same resident
            // worker. Never restart it or renew its idle lease for this read.
            int? residentStart = null;
            if (registration.ResidentTrayUpdate is { } pending)
            {
                bool current = hiddenAndRestricted && registration.HasCurrentSnapshotWorker &&
                    registration.Client.Starts == pending.Start && registration.CachedSnapshot?.Sequence == pending.Sequence;
                // Even resident actions may finish after their admission. An
                // intervening cached read cannot spend a pending refresh.
                if (!current || pending.Completion.IsCompleted)
                {
                    registration.ResidentTrayUpdate = null;
                    if (current && pending.Completion.IsCompletedSuccessfully && pending.Completion.Result.Handled)
                        residentStart = pending.Start;
                }
            }
            if (registration.NativePlaybackRefresh is { } observation)
            {
                registration.NativePlaybackRefresh = null;
                if (hiddenAndRestricted && registration.HasCurrentSnapshotWorker &&
                    registration.CachedWorkerRun == observation.Run && registration.CachedSnapshot?.Sequence == observation.Sequence)
                    residentStart = observation.Run.StartOrdinal;
            }
            preserveIdle |= residentStart.HasValue;
            if (hiddenAndRestricted && !residentStart.HasValue)
            {
                var snapshot = registration.CachedSnapshot ??
                    throw new BridgeProtocolException(
                        "A hidden suspended widget has no cached snapshot. Make it Visible before rendering.");
                presentation = new(
                    transactionKind, baseSequence,
                    recoveryOriginSequence, snapshot, null);
            }
            else
            {
                retainedWorkerStart = incremental
                    ? registration.DemandCurrentPresentationBase(baseSequence)
                    : 0;
                if (!preserveIdle) registration.CancelIdleUnload();
                var generation = registration.Configured.PublicDescriptor().PresentationGeneration;
                presentation = await ExecuteClientOperationAsync(
                        registration,
                        (client, token) => trayPreparation is not null ? client.PrepareTrayPresentationAsync(trayPreparation.ActionId, generation, token) : client.GetPresentationAsync(
                            incremental ? capabilities : PresentationUpdateCapabilities.None,
                            generation,
                            incremental ? baseSequence : 0,
                            transactionKind,
                            recoveryOriginSequence,
                            token, residentStart),
                        cancellationToken)
                    .ConfigureAwait(false);
                DemandCurrent(registration);
                if (incremental && registration.Client.Starts != retainedWorkerStart)
                    throw new BridgeStalePresentationBaseException();
                if (presentation.TransactionKind !=
                        transactionKind ||
                    presentation.RequestBaseSequence != baseSequence ||
                    presentation.RecoveryOriginSequence != recoveryOriginSequence)
                    throw new BridgeProtocolException(
                        "Worker returned a presentation for a different transaction kind.");
                DemandPackageIconAuthority(
                    registration.Configured, presentation.Snapshot);
                CommitIndexedAwareSnapshot(registration, presentation.Snapshot);
                if (!coldTrayWake && !preserveIdle) ScheduleIdleUnload(registration, sessionCancellation);
            }
            return AdmitPublication(
                registration,
                new BridgeClientPresentation(
                    registration.Configured,
                    transactionKind,
                    baseSequence,
                    recoveryOriginSequence,
                    presentation.Snapshot,
                    presentation.Update) { WorkerRun = registration.CachedWorkerRun });
        }
        finally
        {
            if (coldTrayWake && registration.Client.IsRunning)
            {
                registration.TrayOnlyStart = registration.Client.Starts;
                ScheduleIdleUnload(registration, sessionCancellation);
            }
            registration.OperationGate.Release();
        }
    }

    private static void ValidatePresentationRequest(
        WidgetPresentationTransactionKind transactionKind,
        PresentationUpdateCapabilities capabilities,
        long baseSequence,
        long recoveryOriginSequence)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        var none = capabilities.MaximumProtocolVersion == 0 &&
            capabilities.MaximumOperationsPerBatch == 0 &&
            capabilities.MaximumBatchBytes == 0;
        var bounded = capabilities.MaximumProtocolVersion ==
                ProtocolConstants.AtomicPresentationUpdateVersion &&
            capabilities.MaximumOperationsPerBatch is > 0 and
                <= ProtocolConstants.MaximumPresentationUpdateOperations &&
            capabilities.MaximumBatchBytes is > 0 and
                <= ProtocolConstants.MaximumPresentationUpdateBytes;
        if (!none && !bounded)
            throw new BridgeProtocolException(
                "Presentation update capabilities are malformed or unsupported.");
        var incremental = transactionKind ==
            WidgetPresentationTransactionKind.IncrementalUpdate;
        var recovery = transactionKind ==
            WidgetPresentationTransactionKind.RecoveryCheckpoint;
        if (!Enum.IsDefined(transactionKind))
            throw new BridgeProtocolException(
                "Presentation transaction kind is unsupported.");
        if (bounded && (!incremental || baseSequence <= 0 ||
                recoveryOriginSequence != 0))
            throw new BridgeProtocolException(
                "Presentation updates require a positive current base sequence.");
        if (none && (incremental || baseSequence != 0 ||
                (recovery ? recoveryOriginSequence <= 0 :
                    recoveryOriginSequence != 0)))
            throw new BridgeProtocolException(
                "Checkpoint requests cannot claim a presentation base sequence.");
    }

    internal static void DemandPackageIconAuthority(
        ConfiguredWidget configured,
        ViewSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(configured);
        ArgumentNullException.ThrowIfNull(snapshot);
        DemandPackageIconAuthority(configured, new[] { snapshot.Root }.Concat((snapshot.PinnedLayouts ?? []).Select(layout => layout.Root)));
    }

    internal static void DemandPackageIconAuthority(ConfiguredWidget configured, IEnumerable<ViewNode?> roots)
    {
        foreach (var root in roots) Visit(root);

        void Visit(ViewNode? node)
        {
            if (node is null) return;
            Demand(node.PackageIcon);
            Demand(node.PlaybackBinding?.AlternateIcon);
            foreach (var option in node.SelectOptions ?? [])
                if (option is not null) Demand(option.PackageIcon);
            Visit(node.FocusPresentation);
            Visit(node.DefaultFocusPresentation);
            foreach (var child in node.Children ?? []) Visit(child);
        }

        void Demand(WidgetPackageIcon? icon)
        {
            if (icon?.Catalog is not null)
            {
                if (!WidgetBridgeServer.IsTrustedSettings(configured) && !WidgetBridgeServer.IsTrustedMarketplace(configured))
                    throw new BridgeProtocolException("Catalog icons require trusted management authority.");
                return;
            }
            if (icon is not null &&
                !configured.DeclaredPackageIconAssetIds.Contains(icon.AssetId))
                throw new BridgeProtocolException(
                    "Snapshot references an undeclared package icon asset.");
        }
    }

    internal async Task<BridgeClientPublication<WidgetLifecycleState>> SetLifecycleAsync(
        string widgetId,
        WidgetLifecycleState state,
        CancellationToken sessionCancellation,
        CancellationToken cancellationToken)
    {
        var registration = await GetOrCreateAsync(widgetId, cancellationToken).ConfigureAwait(false);
        await registration.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var committed = false;
        try
        {
            DemandCurrent(registration);
            BeginActivationInvalidations(registration, state);
            registration.CancelIdleUnload();
            await ExecuteClientOperationAsync(
                    registration,
                    (client, token) => client.SetLifecycleStateAsync(state, token),
                    cancellationToken)
                .ConfigureAwait(false);
            DemandCurrent(registration);
            registration.HostLifecycle = state;
            ScheduleIdleUnload(registration, sessionCancellation);
            var publication = AdmitPublication(registration, state);
            committed = true;
            return publication;
        }
        finally
        {
            CompleteActivationInvalidations(registration, committed);
            registration.OperationGate.Release();
        }
    }

    internal async Task<BridgeClientPublication<BridgeClientPresentation>>
        EstablishPresentationAsync(
        string widgetId,
        WidgetLifecycleState state,
        WidgetPresentationTransactionKind transactionKind,
        PresentationUpdateCapabilities capabilities,
        long baseSequence,
        long recoveryOriginSequence,
            CancellationToken sessionCancellation,
            CancellationToken cancellationToken)
    {
        if (state == WidgetLifecycleState.Background)
            throw new BridgeProtocolException(
                "A background widget cannot establish a visible presentation.");
        ValidatePresentationRequest(
            transactionKind, capabilities, baseSequence, recoveryOriginSequence);
        var registration = await GetOrCreateAsync(widgetId, cancellationToken)
            .ConfigureAwait(false);
        await registration.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var committed = false;
        try
        {
            DemandCurrent(registration);
            BeginActivationInvalidations(registration, state);
            var incremental = transactionKind ==
                WidgetPresentationTransactionKind.IncrementalUpdate;
            var retainedWorkerStart = incremental
                ? registration.DemandCurrentPresentationBase(baseSequence)
                : 0;
            var priorHostLifecycle = registration.HostLifecycle;
            registration.CancelIdleUnload();
            await ExecuteClientOperationAsync(
                    registration,
                    (client, token) => client.SetLifecycleStateAsync(state, token),
                    cancellationToken)
                .ConfigureAwait(false);
            if (incremental && registration.Client.Starts != retainedWorkerStart)
                throw new BridgeStalePresentationBaseException();
            var lifecycleStartOrdinal = registration.Client.Starts;
            try
            {
                DemandCurrent(registration);
                var generation = registration.Configured.PublicDescriptor().PresentationGeneration;
                var presentation = await ExecuteClientOperationAsync(
                        registration,
                        (client, token) => client.GetPresentationAsync(
                            incremental ? capabilities : PresentationUpdateCapabilities.None,
                            generation,
                            incremental ? baseSequence : 0,
                            transactionKind,
                            recoveryOriginSequence,
                            token),
                        cancellationToken)
                    .ConfigureAwait(false);
                DemandCurrent(registration);
                if (incremental && registration.Client.Starts != retainedWorkerStart)
                    throw new BridgeStalePresentationBaseException();
                if (presentation.TransactionKind !=
                        transactionKind ||
                    presentation.RequestBaseSequence != baseSequence ||
                    presentation.RecoveryOriginSequence != recoveryOriginSequence)
                    throw new BridgeProtocolException(
                        "Worker returned a presentation for a different transaction kind.");

                var publication = CommitEstablishmentPublication(
                    registration, state, transactionKind, presentation);
                ScheduleIdleUnload(registration, sessionCancellation);
                committed = true;
                return publication;
            }
            catch
            {
                if (state != priorHostLifecycle)
                    await TryRestoreEstablishmentLifecycleAsync(
                            registration,
                            priorHostLifecycle,
                            lifecycleStartOrdinal,
                            sessionCancellation)
                        .ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            CompleteActivationInvalidations(registration, committed);
            registration.OperationGate.Release();
        }
    }

    private void BeginActivationInvalidations(
        ClientRegistration registration, WidgetLifecycleState target)
    {
        lock (_gate)
        {
            registration.BufferActivationInvalidations =
                registration.HostLifecycle == WidgetLifecycleState.Background &&
                target is WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive;
            registration.ActivationInvalidationRevision = 0;
        }
    }

    private void CompleteActivationInvalidations(ClientRegistration registration, bool committed)
    {
        long revision;
        lock (_gate)
        {
            revision = committed ? registration.ActivationInvalidationRevision : 0;
            registration.BufferActivationInvalidations = false;
            registration.ActivationInvalidationRevision = 0;
        }
        if (revision > 0) EnqueueInvalidation(registration, revision);
    }

    private BridgeClientPublication<BridgeClientPresentation>
        CommitEstablishmentPublication(
            ClientRegistration registration,
            WidgetLifecycleState state,
            WidgetPresentationTransactionKind transactionKind,
            WidgetRuntimePresentation presentation)
    {
        lock (_gate)
        {
            if (!IsCurrentLocked(registration))
                throw new BridgeProtocolException(
                    $"Widget '{registration.Configured.Id}' changed during establishment.");
            DemandPackageIconAuthority(registration.Configured, presentation.Snapshot);
            var publication = AdmitPublicationLocked(
                registration,
                new BridgeClientPresentation(
                    registration.Configured,
                    transactionKind,
                    presentation.RequestBaseSequence,
                    presentation.RecoveryOriginSequence,
                    presentation.Snapshot,
                    presentation.Update) { WorkerRun = new(registration.Generation, registration.Client.Starts) });
            // The bridge-visible lifecycle, retained base, and publication token
            // become observable together only after worker presentation succeeds.
            CommitIndexedAwareSnapshot(registration, presentation.Snapshot);
            registration.HostLifecycle = state;
            return publication;
        }
    }


    private async Task TryRestoreEstablishmentLifecycleAsync(
        ClientRegistration registration,
        WidgetLifecycleState priorHostLifecycle,
        int lifecycleStartOrdinal,
        CancellationToken sessionCancellation)
    {
        try
        {
            if (!IsCurrent(registration) ||
                registration.HostLifecycle != priorHostLifecycle ||
                !registration.Client.IsRunning ||
                registration.Client.Starts != lifecycleStartOrdinal)
                return;
            using var compensationDeadline = new CancellationTokenSource(OperationDeadline);
            _ = await registration.Client.TryRestoreLifecycleStateAsync(
                    priorHostLifecycle,
                    lifecycleStartOrdinal,
                    compensationDeadline.Token)
                .ConfigureAwait(false);
            if (IsCurrent(registration))
                ScheduleIdleUnload(registration, sessionCancellation);
        }
        catch (Exception)
        {
            // Compensation is bounded and must never mask the establishment failure.
        }
    }

    internal async Task<BridgeClientPublication<WidgetOperationAdmission>> AdmitActionAsync(
        string widgetId,
        WidgetActionEvent action,
        CancellationToken sessionCancellation,
        CancellationToken cancellationToken,
        BridgeWorkerRun? expectedWorkerRun = null, InlinePreviewActionInput? inlinePreview = null)
    {
        var registration = await GetOrCreateAsync(widgetId, cancellationToken).ConfigureAwait(false);
        return await AdmitActionAsync(
            registration, action, sessionCancellation, cancellationToken, expectedWorkerRun, inlinePreview).ConfigureAwait(false);
    }

    internal async Task<BridgeClientPublication<WidgetOperationAdmission>> AdmitQuickActionAsync(
        string widgetId,
        string quickActionId,
        long sequence,
        long monotonicTimestampMicroseconds,
        CancellationToken sessionCancellation,
        CancellationToken cancellationToken)
    {
        var registration = await GetOrCreateAsync(widgetId, cancellationToken).ConfigureAwait(false);
        var quickAction = registration.Configured.QuickActions.SingleOrDefault(
            action => string.Equals(action.Id, quickActionId, StringComparison.Ordinal)) ??
            throw new BridgeProtocolException($"Unknown quick action '{quickActionId}'.");
        return await AdmitActionAsync(
            registration,
            new WidgetActionEvent(
                quickAction.ActionId,
                quickAction.SourceElementId,
                quickAction.ControllerButton,
                ControllerEventPhase.Pressed,
                sequence,
                monotonicTimestampMicroseconds),
            sessionCancellation,
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task<BridgeClientPublication<bool>> SendControllerInputAsync(
        string widgetId,
        ControllerInputEvent input,
        string? expectedRuntimeGeneration,
        CancellationToken sessionCancellation,
        CancellationToken cancellationToken,
        string? expectedActionId = null,
        string? expectedSelectOptionActionId = null,
        BridgeWorkerRun? expectedWorkerRun = null,
        Action<Task<TrayActionResult>>? observeTrayCompletion = null, bool interactiveShortcut = false,
        Action? requestTrayRefresh = null)
    {
        ClientRegistration registration;
        if (input.Context == ControllerInputContext.TrayQuickAction)
        {
            lock (_gate)
            {
                if (expectedWorkerRun is null || expectedRuntimeGeneration is null ||
                    !_clients.TryGetValue(widgetId, out var resident) || !IsCurrentLocked(resident) || !resident.HasCurrentSnapshotWorker)
                    throw new BridgeStaleControllerInputAuthorityException("Tray action worker is unavailable.");
                registration = resident;
            }
        }
        else registration = await GetOrCreateAsync(widgetId, cancellationToken).ConfigureAwait(false);
        var pinnedInput = input.Context == ControllerInputContext.PinnedSurface;
        using var heldRegistration = AdmitInputPublication(registration, registration, pinnedInput);
        await registration.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (expectedActionId is not null && expectedSelectOptionActionId is not null)
                throw new BridgeProtocolException(
                    "Controller input cannot combine exact action authority kinds.");
            DemandCurrentInputRegistration(registration, pinnedInput);
            DemandInputWorkerRun(registration, expectedWorkerRun, input.Context == ControllerInputContext.PinnedSurface);
            if (input.Context == ControllerInputContext.PinnedSurface &&
                string.IsNullOrWhiteSpace(expectedRuntimeGeneration))
                throw new BridgeProtocolException(
                    "Host-owned controller notification requires exact runtime generation authority.");
            if (expectedRuntimeGeneration is not null &&
                !string.Equals(
                    registration.Configured.PublicDescriptor().RuntimeGeneration,
                    expectedRuntimeGeneration,
                    StringComparison.Ordinal))
                throw ControllerInputAuthorityException(input,
                    "Controller input runtime authority is stale or unavailable.");
            if ((input.Context == ControllerInputContext.PinnedSurface ||
                    (input.Context == ControllerInputContext.PinnedLayoutSelection && input.IsPinnedLayoutSelected is true)) &&
                input.PinnedLayoutId == PinnedSurfaceContract.FullWidgetLayoutId &&
                (!registration.Configured.PinningSupported || !registration.Configured.FullWidgetPinningSupported))
                throw new BridgeStalePinnedInputAuthorityException(
                    "The widget does not support full-widget pinning.");
            if (input.Context is not (ControllerInputContext.PinnedLayoutSelection or ControllerInputContext.TrayQuickAction))
                DemandInteractionAllowed(registration);
            if (input.Context is ControllerInputContext.OpenWidget or ControllerInputContext.PinnedSurface &&
                !registration.HasCurrentSnapshotWorker)
                throw ControllerInputAuthorityException(input,
                    "Controller input worker authority is no longer available.");
            var selectAction = DemandSelectActionAuthority(
                registration, input, expectedSelectOptionActionId);
            if (selectAction is not null)
            {
                registration.CancelIdleUnload();
                var admission = await ExecuteClientOperationAsync(
                        registration,
                        (client, token) => client.AdmitActionAsync(selectAction, token, expectedWorkerRun?.StartOrdinal),
                        cancellationToken)
                    .ConfigureAwait(false);
                DemandCurrentInputRegistration(registration, pinnedInput);
                ScheduleIdleUnload(registration, sessionCancellation);
                return AdmitInputPublication(
                    registration,
                    admission is not (WidgetOperationAdmission.RejectedInactive or
                        WidgetOperationAdmission.RejectedCapacity), pinnedInput);
            }
            var admitted = DemandControllerInputAuthority(
                registration, input, expectedActionId);
            // A pinned button that binds to nothing here is an ordinary
            // not-handled outcome. Open widgets retain their bounded raw-input
            // override path through an explicit origin/current binding.
            if (admitted is null) return AdmitInputPublication(registration, false, pinnedInput);
            var revalidated = admitted.SnapshotSequence != input.SnapshotSequence &&
                input.Context is ControllerInputContext.OpenWidget or ControllerInputContext.PinnedSurface;
            input = RevalidateDashboardInput(registration, admitted, interactiveShortcut);
            var preserveIdle = input.TrackTrayWork && registration.PreserveOrdinaryIdleDeadline;
            if (!preserveIdle) registration.CancelIdleUnload();
            if (revalidated)
            {
                // Adopt the already-published snapshot under the render gate.
                // This is one admission attempt, not a replay of delivered input.
                var binding = ResolveControllerInputBinding(registration.CachedSnapshot!, input, "current");
                var actionId = binding is { IsRaw: false } ? binding.ActionId : null;
                var result = await ExecuteClientOperationAsync(
                    registration,
                    (client, token) => client.SendRevalidatedControllerInputAsync(input, token, actionId, expectedWorkerRun?.StartOrdinal),
                    cancellationToken).ConfigureAwait(false);
                DemandCurrentInputRegistration(registration, pinnedInput);
                ScheduleIdleUnload(registration, sessionCancellation);
                if (result is null)
                    throw ControllerInputAuthorityException(input,
                        "Controller input could not be revalidated before delivery.");
                return AdmitInputPublication(registration, result.Value, pinnedInput);
            }
            var authority = ResolveDashboardGestureAuthority(registration, input);
            var hostCompletion = authority is not null && observeTrayCompletion is not null ? new HostActionCompletion() : null;
            if (hostCompletion is not null) authority = authority! with { HostCompletion = hostCompletion };
            var dispatch = await ExecuteClientOperationAsync(
                    registration,
                    (client, token) => client.SendControllerInputAsync(
                        input, authority, token, expectedWorkerRun?.StartOrdinal),
                    cancellationToken)
                .ConfigureAwait(false);
            DemandCurrentInputRegistration(registration, pinnedInput);
            if (input.Context == ControllerInputContext.TrayQuickAction)
            {
                var work = dispatch.Completion ?? Task.FromResult(new TrayActionResult(dispatch.Handled));
                var completion = hostCompletion?.WaitAsync(work) ?? work;
                // Only a resident action with suppressed invalidations needs a
                // refresh. Wake-on-invoke jobs use their own preparation path.
                if (dispatch.Handled && !input.TrackTrayWork && !registration.MayPublishInvalidation &&
                    requestTrayRefresh != null && registration.CachedSnapshot is { } previous &&
                    registration.HasCurrentSnapshotWorker)
                {
                    registration.ResidentTrayUpdate = (registration.Client.Starts, previous.Sequence, completion);
                    requestTrayRefresh();
                }
                observeTrayCompletion?.Invoke(completion);
            }
            if (!preserveIdle) ScheduleIdleUnload(registration, sessionCancellation);
            return AdmitInputPublication(registration, dispatch.Handled, pinnedInput);
        }
        finally
        {
            registration.OperationGate.Release();
        }
    }

    internal async Task<BridgeClientPublication<WidgetLifecycleState>> RestartAsync(
        string widgetId,
        CancellationToken cancellationToken)
    {
        AdmitRestart(widgetId);
        try
        {
            var replacement = await ReplaceCoreAsync(
                widgetId,
                static (_, _) => Task.FromResult<object?>(null),
                honorCallerCancellationAfterReservation: true,
                cancellationToken).ConfigureAwait(false);
            return replacement.Publication;
        }
        finally
        {
            ReleaseRestart(widgetId);
        }
    }

    internal async Task<BridgeClientReplacement<T>> ReplaceAsync<T>(
        string widgetId,
        Func<ConfiguredWidget, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        AdmitRestart(widgetId);
        try
        {
            return await ReplaceCoreAsync(
                    widgetId, operation,
                    honorCallerCancellationAfterReservation: false,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            ReleaseRestart(widgetId);
        }
    }

    private async Task<BridgeClientReplacement<T>> ReplaceCoreAsync<T>(
        string widgetId,
        Func<ConfiguredWidget, CancellationToken, Task<T>> operation,
        bool honorCallerCancellationAfterReservation,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClientRegistration oldRegistration;
            Task? priorRetirement = null;
            lock (_gate)
            {
                DemandNotDisposed();
                var configured = _catalog.GetConfigured(widgetId);
                if (!_clients.TryGetValue(widgetId, out oldRegistration!))
                {
                    oldRegistration = CreateRegistration(configured);
                    _clients.Add(widgetId, oldRegistration);
                }
                if (oldRegistration.IsRetiring)
                    priorRetirement = oldRegistration.RetirementCompletion;
            }
            if (priorRetirement is not null)
            {
                await priorRetirement.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            using var gateTimeout = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            gateTimeout.CancelAfter(OperationDeadline);
            try
            {
                await oldRegistration.OperationGate.WaitAsync(gateTimeout.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new BridgeProtocolException(
                    $"Widget '{widgetId}' did not become available for restart.");
            }

            var reserved = false;
            var published = false;
            var startRetirement = false;
            ClientRegistration? freshRegistration = null;
            WidgetLifecycleState previousState;
            T operationResult = default!;
            Exception? operationFailure = null;
            try
            {
                lock (_gate)
                {
                    DemandNotDisposed();
                    _ = _catalog.GetConfigured(widgetId);
                    if (!_clients.TryGetValue(widgetId, out var current) ||
                        !ReferenceEquals(current, oldRegistration) ||
                        oldRegistration.IsRetiring)
                        continue;
                    previousState = oldRegistration.HostLifecycle;
                    startRetirement = ReserveRetirementLocked(
                        oldRegistration, restartReserved: true);
                    reserved = true;
                }
            }
            finally
            {
                oldRegistration.OperationGate.Release();
            }

            if (startRetirement) StartRetirement(oldRegistration);
            try
            {
                using var restartDeadline = honorCallerCancellationAfterReservation
                    ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
                    : new CancellationTokenSource();
                restartDeadline.CancelAfter(RestartDeadline);
                try
                {
                    await oldRegistration.ResourceRetired.WaitAsync(restartDeadline.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested ||
                    !honorCallerCancellationAfterReservation)
                {
                    throw new BridgeProtocolException(
                        $"Widget '{widgetId}' did not retire within the restart deadline.");
                }
                if (oldRegistration.RetirementFailure is { } retirementFailure)
                    throw new AggregateException(
                        $"Widget '{widgetId}' failed retirement.", retirementFailure);

                ConfiguredWidget configured;
                lock (_gate)
                {
                    DemandNotDisposed();
                    configured = _catalog.GetConfigured(widgetId);
                }
                try
                {
                    operationResult = await operation(configured, restartDeadline.Token)
                        .WaitAsync(restartDeadline.Token).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    operationFailure = exception;
                }
                freshRegistration = CreateRegistration(configured);
                if (previousState != WidgetLifecycleState.Background)
                {
                    await freshRegistration.Client.SetLifecycleStateAsync(
                        previousState, restartDeadline.Token).ConfigureAwait(false);
                    freshRegistration.HostLifecycle = previousState;
                }

                BridgeClientPublication<WidgetLifecycleState> result;
                lock (_gate)
                {
                    DemandNotDisposed();
                    var latest = _catalog.GetConfigured(widgetId);
                    if (!_clients.TryGetValue(widgetId, out var current) ||
                        !ReferenceEquals(current, oldRegistration) ||
                        !oldRegistration.RestartReserved ||
                        !string.Equals(
                            latest.WorkerFingerprint,
                            freshRegistration.Configured.WorkerFingerprint,
                            StringComparison.Ordinal))
                        throw new BridgeProtocolException(
                            $"Widget '{widgetId}' changed while its fresh worker was prepared.");
                    _clients[widgetId] = freshRegistration;
                    result = AdmitPublicationLocked(freshRegistration, previousState);
                    oldRegistration.RestartReserved = false;
                    oldRegistration.CompleteRetirementLocked();
                    published = true;
                }
                if (operationFailure is not null)
                {
                    result.Dispose();
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo
                        .Capture(operationFailure).Throw();
                }
                return new BridgeClientReplacement<T>(result, operationResult);
            }
            catch (Exception exception)
            {
                if (published) throw;
                if (freshRegistration is not null)
                {
                    try
                    {
                        await DisposeUnpublishedAsync(freshRegistration).ConfigureAwait(false);
                    }
                    catch (Exception cleanupFailure)
                    {
                        throw new AggregateException(exception, cleanupFailure);
                    }
                }
                throw;
            }
            finally
            {
                if (reserved && !published)
                {
                    lock (_gate) AbandonRestartLocked(oldRegistration);
                }
            }
        }
    }

    internal bool ApplyCatalog(BridgeCatalog catalog, long revision)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (revision < 0) throw new ArgumentOutOfRangeException(nameof(revision));
        List<ClientRegistration>? starts = null;
        lock (_gate)
        {
            DemandNotDisposed();
            if (revision < _catalogRevision ||
                (revision == _catalogRevision && _catalog.IsEquivalentTo(catalog)))
                return false;
            if (revision == _catalogRevision) return false;
            _catalog = catalog;
            _catalogRevision = revision;
            foreach (var pair in _clients.ToArray())
            {
                ConfiguredWidget? configured = null;
                try { configured = catalog.GetConfigured(pair.Key); }
                catch (BridgeProtocolException) { }
                if (configured is not null && string.Equals(
                        configured.WorkerFingerprint,
                        pair.Value.Configured.WorkerFingerprint,
                        StringComparison.Ordinal))
                {
                    pair.Value.Configured = configured;
                    CancelInvalidIndexedReadsLocked(pair.Value);
                    continue;
                }
                if (ReserveRetirementLocked(pair.Value, restartReserved: false))
                    (starts ??= []).Add(pair.Value);
            }
        }
        if (starts is not null)
            foreach (var registration in starts) StartRetirement(registration);
        return true;
    }

    // Completion follows hiding, so Interactive is no longer required. The
    // consumed ticket carries the exact authority admitted while interactive.
    internal BridgeClientPublication<BridgeWidgetDescriptor>? TryAdmitTaskActivation(
        BridgeTaskActivationTickets.Ticket ticket)
    {
        lock (_gate)
        {
            if (_clients.TryGetValue(ticket.WidgetId, out var registration) &&
                !registration.IsRetiring &&
                registration.Configured.WorkerFingerprint == ticket.Fingerprint &&
                registration.Configured.InstanceId == ticket.InstanceId &&
                new BridgeWorkerRun(registration.Generation, registration.Client.Starts) == ticket.WorkerRun &&
                registration.Client.IsRunning &&
                registration.Configured.PublicDescriptor().RuntimeGeneration == ticket.RuntimeGeneration)
                return AdmitPublicationLocked(registration, registration.Configured.PublicDescriptor());
        }
        return null;
    }

    internal BridgeClientPublication<(BridgeWidgetDescriptor Descriptor, BridgeWorkerRun WorkerRun)>? TryAdmitHostEffect(
        string widgetId,
        string expectedWorkerFingerprint)
    {
        lock (_gate)
        {
            if (_clients.TryGetValue(widgetId, out var registration) &&
                !registration.IsRetiring &&
                string.Equals(
                    registration.Configured.WorkerFingerprint,
                    expectedWorkerFingerprint,
                    StringComparison.Ordinal) &&
                registration.HostLifecycle == WidgetLifecycleState.Interactive)
                return AdmitPublicationLocked(
                    registration, (registration.Configured.PublicDescriptor(), new BridgeWorkerRun(registration.Generation, registration.Client.Starts)));
        }
        return null;
    }

    internal BridgeClientPublication<(BridgeWidgetDescriptor Descriptor, BridgeWorkerRun WorkerRun)>? TryAdmitWidgetBackgroundPublication(
        string widgetId,
        string expectedWorkerFingerprint, bool requireInteractive = false,
        long? activitySequence = null, string? artworkHandle = null)
    {
        lock (_gate)
        {
            if (_clients.TryGetValue(widgetId, out var registration) &&
                !registration.IsRetiring && IsCurrentLocked(registration) &&
                string.Equals(
                    registration.Configured.WorkerFingerprint,
                    expectedWorkerFingerprint,
                    StringComparison.Ordinal) &&
                registration.Client.IsRunning && (!requireInteractive || registration.HostLifecycle == WidgetLifecycleState.Interactive) &&
                registration.HostLifecycle is WidgetLifecycleState.Background or WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive)
            {
                var start = registration.Client.Starts;
                if (activitySequence is { } sequence)
                {
                    if (registration.RailArtwork.Sequence >= sequence) return null;
                    registration.RailArtwork = (sequence, start, artworkHandle);
                }
                return AdmitPublicationLocked(
                    registration, (registration.Configured.PublicDescriptor(), new BridgeWorkerRun(registration.Generation, start)));
            }
        }
        return null;
    }

    private ClientRegistration CurrentRailOwner(string widget, string handle, long sequence, out int start)
    {
        lock (_gate)
        {
            if (sequence <= 0 || !_clients.TryGetValue(widget, out var owner) || !IsCurrentLocked(owner) ||
                owner.IsRetiring || !owner.Client.IsRunning || owner.RailArtwork.Sequence != sequence ||
                owner.RailArtwork.Handle != handle || owner.RailArtwork.Start != owner.Client.Starts ||
                owner.HostLifecycle is not (WidgetLifecycleState.Background or WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive))
                throw new BridgeStaleArtworkAuthorityException("Rail artwork retired.");
            start = owner.RailArtwork.Start;
            return owner;
        }
    }

    internal async Task<BridgeClientPublication<BridgeResolvedArtwork>> ResolveArtworkAsync(
        string widgetId,
        string artworkHandle,
        string? expectedRuntimeGeneration,
        string? expectedPresentationGeneration,
        CancellationToken sessionCancellation,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task>? acknowledge = null,
        BridgePinnedArtworkRequest? pinned = null, bool allowFileSource = false, long? railSequence = null)
    {
        if (!BridgeRequestKey.IsBoundedIdentifier(artworkHandle))
            throw new BridgeProtocolException("Artwork handle is invalid.");
        var registration = railSequence is { } sequence
            ? CurrentRailOwner(widgetId, artworkHandle, sequence, out _)
            : await GetOrCreateAsync(widgetId, cancellationToken).ConfigureAwait(false);
        await registration.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DemandCurrent(registration);
            DemandArtworkOrigin(
                registration.Configured,
                expectedRuntimeGeneration,
                expectedPresentationGeneration);
            int start = 0;
            if (railSequence is { } rail)
            {
                if (pinned != null || expectedRuntimeGeneration == null ||
                    CurrentRailOwner(widgetId, artworkHandle, rail, out start) != registration)
                    throw new BridgeStaleArtworkAuthorityException("Rail artwork owner changed.");
            }
            else if (!registration.HasCurrentSnapshotWorker ||
                registration.CachedSnapshot is not { } snapshot ||
                !ContainsArtwork(snapshot, artworkHandle))
                throw new BridgeStaleArtworkAuthorityException(
                    "Artwork authority is stale or unavailable.");
            if (pinned is not null) DemandPinnedArtwork(registration, pinned);
            if (railSequence is null) registration.CancelIdleUnload();
            // Retained pages survive idle unload, but their worker-local handles
            // cannot resolve until the new worker publishes its own snapshot.
            // Acknowledge under the operation gate so unload or presentation
            // replacement cannot slip between admission and resolution.
            if (acknowledge is not null)
                await acknowledge(cancellationToken).ConfigureAwait(false);
            var artwork = await ExecuteClientOperationAsync(
                    registration,
                    (client, token) => railSequence is not null
                        ? client.ResolveRunningArtworkAsync(artworkHandle, allowFileSource, start, token)
                        : client.ResolveArtworkSourceAsync(artworkHandle, allowFileSource, token),
                    cancellationToken)
                .ConfigureAwait(false);
            DemandCurrent(registration);
            DemandArtworkOrigin(
                registration.Configured,
                expectedRuntimeGeneration,
                expectedPresentationGeneration);
            if (railSequence is { } completed)
            {
                if (CurrentRailOwner(widgetId, artworkHandle, completed, out _) != registration)
                    throw new BridgeStaleArtworkAuthorityException("Rail artwork owner changed.");
            }
            else if (registration.CachedSnapshot is not { } current ||
                !ContainsArtwork(current, artworkHandle))
                throw new BridgeProtocolException(
                    "Artwork authority retired during resolution.");
            if (pinned is not null) DemandPinnedArtwork(registration, pinned);
            if (railSequence is null) ScheduleIdleUnload(registration, sessionCancellation);
            return AdmitPublication(
                registration,
                new BridgeResolvedArtwork(
                    registration.Configured,
                    registration.Configured.WorkerFingerprint,
                    AdmitArtworkSource(registration.Configured, artwork)));
        }
        finally
        {
            registration.OperationGate.Release();
        }
    }

    private static bool ContainsArtwork(ViewSnapshot snapshot, string artworkHandle) =>
        Contains(snapshot.Root, artworkHandle) ||
        snapshot.PinnedLayouts.Any(layout =>
            layout.Root is not null && Contains(layout.Root, artworkHandle));

    private static bool MatchesArtworkOrigin(
        ConfiguredWidget configured,
        string? expectedRuntimeGeneration,
        string? expectedPresentationGeneration)
    {
        if (expectedRuntimeGeneration is null && expectedPresentationGeneration is null)
            return true;
        if (expectedRuntimeGeneration is null || expectedPresentationGeneration is null)
            return false;
        var descriptor = configured.PublicDescriptor();
        return string.Equals(
                   descriptor.RuntimeGeneration,
                   expectedRuntimeGeneration,
                   StringComparison.Ordinal) &&
               string.Equals(
                   descriptor.PresentationGeneration,
                   expectedPresentationGeneration,
                   StringComparison.Ordinal);
    }

    private static void DemandArtworkOrigin(
        ConfiguredWidget configured,
        string? expectedRuntimeGeneration,
        string? expectedPresentationGeneration)
    {
        if (!MatchesArtworkOrigin(
                configured,
                expectedRuntimeGeneration,
                expectedPresentationGeneration))
            throw new BridgeStaleArtworkAuthorityException(
                "Artwork authority retired before resolution.");
    }

    private static bool Contains(ViewNode node, string artworkHandle)
    {
        if (string.Equals(node.ArtworkHandle, artworkHandle, StringComparison.Ordinal) ||
            string.Equals(node.FocusBackgroundArtworkHandle, artworkHandle, StringComparison.Ordinal))
            return true;
        if (node.FocusPresentation is not null && Contains(node.FocusPresentation, artworkHandle))
            return true;
        if (node.DefaultFocusPresentation is not null &&
            Contains(node.DefaultFocusPresentation, artworkHandle))
            return true;
        foreach (var child in node.Children)
            if (Contains(child, artworkHandle)) return true;
        return false;
    }

    internal BridgeClientPublication<BridgeClientSnapshot> AdmitEmbeddedMedia(
        BridgeEmbeddedMediaRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            if (_clients.TryGetValue(request.WidgetId, out var registration) &&
                !registration.IsRetiring && registration.CachedSnapshot is { } snapshot)
            {
                var descriptor = registration.Configured.PublicDescriptor();
                var media = snapshot.EmbeddedMediaSession;
                if (media is not null &&
                    snapshot.Sequence == request.Sequence &&
                    string.Equals(snapshot.WidgetInstanceId, request.InstanceId, StringComparison.Ordinal) &&
                    string.Equals(descriptor.RuntimeGeneration, request.RuntimeGeneration, StringComparison.Ordinal) &&
                    string.Equals(descriptor.PresentationGeneration, request.PresentationGeneration, StringComparison.Ordinal) &&
                    string.Equals(media.Id, request.SessionId, StringComparison.Ordinal))
                    return AdmitPublicationLocked(
                        registration,
                        new BridgeClientSnapshot(registration.Configured, snapshot)
                        { WorkerRun = registration.CachedWorkerRun });
            }
        }
        throw new BridgeStaleMediaAuthorityException(
            "Embedded media authority is stale or unavailable.");
    }

    internal async Task PublishEmbeddedMediaPlaybackEventAsync(
        BridgeEmbeddedMediaPlaybackEventRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ClientRegistration registration;
        BridgeClientPublication<ClientRegistration> operationLifetime;
        lock (_gate)
        {
            if (!_clients.TryGetValue(request.WidgetId, out registration!) || !IsCurrentLocked(registration))
                throw new BridgeStaleMediaAuthorityException("Embedded media worker is no longer available.");
            // Keep the registration (including its semaphore) alive across the
            // lookup-to-wait gap. Retirement may revoke authority immediately,
            // but disposal cannot race this wait or its matching Release.
            operationLifetime = AdmitPublicationLocked(registration, registration);
        }
        using var heldRegistration = operationLifetime;
        await registration.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DemandMediaWorker();
            var workerStart = registration.CachedWorkerRun.StartOrdinal;
            var snapshot = registration.CachedSnapshot ?? throw new BridgeStaleMediaAuthorityException(
                "Embedded media event has no current snapshot authority.");
            var descriptor = registration.Configured.PublicDescriptor();
            var media = snapshot.EmbeddedMediaSession;
            var playbackEvent = request.Event;
            if (playbackEvent.Sequence <= 0 || playbackEvent.CommandSequence < 0 ||
                string.IsNullOrWhiteSpace(playbackEvent.MediaKey) ||
                playbackEvent.MediaKey.Length > ProtocolConstants.MaximumEmbeddedMediaKeyLength ||
                !playbackEvent.MediaKey.All(character =>
                    char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.') ||
                !Enum.IsDefined(playbackEvent.State) ||
                !double.IsFinite(playbackEvent.PositionSeconds) ||
                !double.IsFinite(playbackEvent.DurationSeconds) ||
                !double.IsFinite(playbackEvent.Volume) ||
                !double.IsFinite(playbackEvent.PlaybackRate) ||
                playbackEvent.PositionSeconds < 0 || playbackEvent.DurationSeconds < 0 ||
                playbackEvent.PositionSeconds > playbackEvent.DurationSeconds ||
                playbackEvent.DurationSeconds > 86_400 ||
                playbackEvent.Volume is < 0 or > 1 ||
                playbackEvent.PlaybackRate < ProtocolConstants.MinimumEmbeddedMediaPlaybackRate ||
                playbackEvent.PlaybackRate > ProtocolConstants.MaximumEmbeddedMediaPlaybackRate ||
                (playbackEvent.ErrorCode is { } errorCode &&
                    (!BridgeRequestKey.IsBoundedIdentifier(errorCode))))
                throw new BridgeProtocolException(
                    "Embedded media playback event is invalid.");
            if (media is null ||
                !string.Equals(snapshot.WidgetInstanceId, request.InstanceId, StringComparison.Ordinal) ||
                !string.Equals(descriptor.RuntimeGeneration, request.RuntimeGeneration, StringComparison.Ordinal) ||
                !string.Equals(descriptor.PresentationGeneration, request.PresentationGeneration, StringComparison.Ordinal) ||
                !string.Equals(media.Id, request.Event.SessionId, StringComparison.Ordinal))
                throw new BridgeStaleMediaAuthorityException(
                    "Embedded media event authority is stale or unavailable.", command: playbackEvent.CommandSequence > 0);
            if (playbackEvent.CommandSequence > 0 && media.PendingCommand is { } currentCommand &&
                (playbackEvent.CommandSequence > currentCommand.Sequence ||
                 playbackEvent.CommandSequence == currentCommand.Sequence && playbackEvent.MediaKey != currentCommand.MediaKey))
                throw new BridgeProtocolException("Embedded media command completion does not match the issued command.");
            if (request.Sequence > snapshot.Sequence || registration.HasPublishedEmbeddedMediaTerminal(playbackEvent))
                throw new BridgeProtocolException("Embedded media completion has a future origin or repeats a published terminal.");
            if (!registration.AdmitsEmbeddedMediaPlaybackEvent(request.Sequence, playbackEvent, snapshot))
                throw new BridgeStaleMediaAuthorityException(
                    "Embedded media event origin has retired or already completed.", command: playbackEvent.CommandSequence > 0);
            if (playbackEvent.CommandSequence > 0 &&
                (media.PendingCommand is not { } pendingCommand ||
                 pendingCommand.Sequence != playbackEvent.CommandSequence ||
                 !string.Equals(pendingCommand.MediaKey, playbackEvent.MediaKey,
                     StringComparison.Ordinal)))
                throw new BridgeStaleMediaAuthorityException(
                    "Embedded media playback command authority is stale or unavailable.", command: true);
            if (playbackEvent.CommandSequence > 0 &&
                playbackEvent.ErrorCode is null &&
                media.PendingCommand is { } preferenceCommand &&
                ((preferenceCommand.Kind == EmbeddedMediaPlaybackCommandKind.SetPlaybackRate &&
                  preferenceCommand.PlaybackRate != playbackEvent.PlaybackRate) ||
                 (preferenceCommand.Kind == EmbeddedMediaPlaybackCommandKind.SetMuted &&
                  preferenceCommand.Muted != playbackEvent.Muted) ||
                 (preferenceCommand.Kind == EmbeddedMediaPlaybackCommandKind.SetLoop &&
                  preferenceCommand.Loop != playbackEvent.Loop)))
                throw new BridgeProtocolException(
                    "Embedded media playback preference terminal state does not match the pending command.");
            await registration.Client.SendEmbeddedMediaPlaybackEventAsync(
                request.Event, cancellationToken, workerStart).ConfigureAwait(false);
            DemandMediaWorker();
            if (playbackEvent.CommandSequence > 0)
                registration.RecordEmbeddedMediaPlaybackTerminal(playbackEvent);
        }
        catch (WidgetInputWorkerRetiredException)
        { throw new BridgeStaleMediaAuthorityException("Embedded media worker retired before dispatch."); }
        catch (Exception error) when (IsWidgetRuntimeFailure(error) && !cancellationToken.IsCancellationRequested &&
            !registration.HasCurrentSnapshotWorker)
        { throw new BridgeStaleMediaAuthorityException("Embedded media worker retired during dispatch."); }
        finally
        {
            registration.OperationGate.Release();
        }

        void DemandMediaWorker()
        {
            // A media callback observes the displayed worker; it never admits a
            // new worker. The optional receipt also distinguishes colliding
            // snapshot/command IDs after a worker restart in modern hosts.
            if (!IsCurrent(registration) || !registration.HasCurrentSnapshotWorker ||
                request.WorkerRun is { } expected && (expected.RegistryGeneration <= 0 || expected.StartOrdinal <= 0 ||
                    registration.CachedWorkerRun != expected))
                throw new BridgeStaleMediaAuthorityException("Embedded media event belongs to a retired worker run.");
        }
    }

    internal BridgeClientPublication<ConfiguredWidget> AdmitProtectedWifi(
        string widgetId,
        string runtimeGeneration)
    {
        lock (_gate)
        {
            if (_clients.TryGetValue(widgetId, out var registration) &&
                !registration.IsRetiring &&
                registration.HostLifecycle == WidgetLifecycleState.Interactive &&
                string.Equals(
                    registration.Configured.PublicDescriptor().RuntimeGeneration,
                    runtimeGeneration,
                    StringComparison.Ordinal) &&
                registration.Configured.PublicDescriptor().ProtectedWifiPromptSupported)
                return AdmitPublicationLocked(registration, registration.Configured);
        }
        throw new BridgeProtocolException(
            "Protected Wi-Fi authority is stale or unavailable.");
    }

    internal BridgeClientPublication<ConfiguredWidget> AdmitLocalWidgetPackageImport(
        BridgeLocalWidgetPackageOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_gate)
        {
            if (_clients.TryGetValue(origin.WidgetId, out var registration) &&
                !registration.IsRetiring &&
                registration.HostLifecycle == WidgetLifecycleState.Interactive &&
                WidgetBridgeServer.IsTrustedSettings(registration.Configured))
            {
                var descriptor = registration.Configured.PublicDescriptor();
                if (string.Equals(descriptor.Id, origin.WidgetId, StringComparison.Ordinal) &&
                    string.Equals(registration.Configured.PackageId, origin.PackageId, StringComparison.Ordinal) &&
                    string.Equals(registration.Configured.PublisherId, origin.PublisherId, StringComparison.Ordinal) &&
                    string.Equals(descriptor.InstanceId, origin.InstanceId, StringComparison.Ordinal) &&
                    string.Equals(descriptor.RuntimeGeneration, origin.RuntimeGeneration, StringComparison.Ordinal) &&
                    string.Equals(descriptor.PresentationGeneration, origin.PresentationGeneration, StringComparison.Ordinal))
                    return AdmitPublicationLocked(registration, registration.Configured);
            }
        }
        throw new BridgeProtocolException(
            "Local widget package import authority is stale or unavailable.");
    }

    internal BridgeClientPublication<ConfiguredWidget>? TryAdmitArtwork(
        string widgetId,
        string expectedWorkerFingerprint,
        string? expectedRuntimeGeneration = null,
        string? expectedPresentationGeneration = null)
    {
        lock (_gate)
        {
            if (_clients.TryGetValue(widgetId, out var registration) &&
                !registration.IsRetiring &&
                string.Equals(
                    registration.Configured.WorkerFingerprint,
                    expectedWorkerFingerprint,
                    StringComparison.Ordinal) &&
                MatchesArtworkOrigin(
                    registration.Configured,
                    expectedRuntimeGeneration,
                    expectedPresentationGeneration))
                return AdmitPublicationLocked(registration, registration.Configured);
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        ClientRegistration[]? registrations = null;
        List<ClientRegistration>? starts = null;
        Task? restartsDrained = null;
        lock (_gate)
        {
            if (!_disposed)
            {
                _disposed = true;
                _intentTickets.Clear();
                foreach (var intent in _activeIntentDeliveries.Values) _ = intent.Cancellation.CancelAsync();
                registrations = _clients.Values.ToArray();
                foreach (var registration in registrations)
                {
                    registration.RestartReserved = false;
                    if (ReserveRetirementLocked(registration, restartReserved: false))
                        (starts ??= []).Add(registration);
                    if (registration.ResourceRetired.IsCompleted)
                        CompleteRegistrationRetirementLocked(registration);
                }
                restartsDrained = _restartsDrained?.Task ?? Task.CompletedTask;
            }
        }
        if (registrations is null)
        {
            await _terminal.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            if (starts is not null)
                foreach (var registration in starts) StartRetirement(registration);
            await Task.WhenAll(registrations.Select(item => item.RetirementCompletion))
                .ConfigureAwait(false);
            await restartsDrained!.ConfigureAwait(false);
            while (true)
            {
                Task[] active;
                lock (_gate)
                    active = _activeRetirements.Select(item => item.ResourceRetired).ToArray();
                if (active.Length == 0) break;
                await Task.WhenAll(active).ConfigureAwait(false);
            }

            Exception? firstFailure;
            int failureCount;
            lock (_gate)
            {
                firstFailure = _firstTerminalFailure;
                failureCount = _terminalFailureCount;
            }
            if (firstFailure is not null)
                throw new AggregateException(
                    $"{failureCount} bridge client terminal operation(s) failed; only the first failure is retained.",
                    firstFailure);
            _terminal.TrySetResult();
        }
        catch (Exception exception)
        {
            _terminal.TrySetException(exception);
            throw;
        }
    }

    private async Task<ClientRegistration> GetOrCreateAsync(
        string widgetId,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            Task? retirement = null;
            ClientRegistration? start = null;
            lock (_gate)
            {
                DemandNotDisposed();
                if (packageUpdates.TryGetValue(widgetId, out var updating))
                    retirement = updating.Task;
                else
                {
                    var configured = _catalog.GetConfigured(widgetId);
                    if (configured.IsStopped) throw new BridgeWidgetStoppedException();
                    if (_clients.TryGetValue(widgetId, out var existing))
                    {
                        if (!existing.IsRetiring && string.Equals(
                                existing.Configured.WorkerFingerprint,
                                configured.WorkerFingerprint,
                                StringComparison.Ordinal))
                            return existing;
                        if (ReserveRetirementLocked(existing, restartReserved: false))
                            start = existing;
                        retirement = existing.RetirementCompletion;
                    }
                    else
                    {
                        var registration = CreateRegistration(configured);
                        _clients.Add(widgetId, registration);
                        return registration;
                    }
                }
            }

            if (start is not null) StartRetirement(start);
            await retirement.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private bool ReserveRetirementLocked(
        ClientRegistration registration,
        bool restartReserved)
    {
        CancelIndexedReadsLocked(registration);
        registration.BeginRetirementLocked();
        if (restartReserved) registration.RestartReserved = true;
        if (registration.RetirementStarted) return false;
        registration.RetirementStarted = true;
        _activeRetirements.Add(registration);
        return true;
    }

    private void StartRetirement(ClientRegistration registration)
    {
        // The method catches every terminal exception and publishes completion
        // through ResourceRetired/RetirementCompletion. _activeRetirements is
        // the bounded owner used by terminal registry disposal.
        _ = RetireRegistrationAsync(registration);
    }

    private async Task RetireRegistrationAsync(ClientRegistration registration)
    {
        Exception? failure = null;
        try
        {
            RecordLifetime(
                registration,
                new WidgetProcessLifetimeDiagnostic(
                    WidgetProcessLifetimeEventKind.LifecycleRequested,
                    registration.Client.Starts,
                    null,
                    WidgetLifecycleState.Destroying,
                    FailureCode: "registry-retirement"));
            await registration.NotificationLane.CloseAndDrainAsync().ConfigureAwait(false);
            await DisposeRegistrationAsync(registration).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            lock (_gate)
            {
                registration.RetirementFailure = failure;
                if (failure is not null) RecordTerminalFailureLocked(failure);
                _activeRetirements.Remove(registration);
                registration.CompleteResourceRetirementLocked();
                if (!registration.RestartReserved)
                    CompleteRegistrationRetirementLocked(registration);
            }
        }
    }

    private void CompleteRegistrationRetirementLocked(ClientRegistration registration)
    {
        if (_clients.TryGetValue(registration.Configured.Id, out var current) &&
            ReferenceEquals(current, registration))
            _clients.Remove(registration.Configured.Id);
        registration.CompleteRetirementLocked();
    }

    private void AbandonRestartLocked(ClientRegistration registration)
    {
        registration.RestartReserved = false;
        if (registration.ResourceRetired.IsCompleted)
            CompleteRegistrationRetirementLocked(registration);
    }

    private ClientRegistration CreateRegistration(ConfiguredWidget configured)
    {
        if (configured.IsStopped) throw new BridgeWidgetStoppedException();
        var reservationOwner = new object();
        var client = _clientFactory(
            configured,
            () => _residentBudget.Reserve(
                reservationOwner,
                configured.Id,
                configured.MemoryRequestMb,
                WidgetBridgeServer.IsTrustedSettings(configured)));
        var registration = new ClientRegistration(
            configured,
            client,
            Interlocked.Increment(ref _nextRegistrationGeneration),
            RecordTerminalFailure);
        var runtimeGeneration = configured.PublicDescriptor().RuntimeGeneration;
        client.Invalidated += (_, revision) => EnqueueInvalidation(registration, revision);
        client.ActionFailed += (_, failure) =>
            EnqueueNotification(
                registration,
                BridgeClientNotificationKind.Failure,
                cancellationToken => _actionFailed(new BridgeClientActionFailure(
                    configured.Id, runtimeGeneration, failure), cancellationToken));
        client.Failed += (_, failure) =>
        {
            registration.RecordFailure(failure);
            EnqueueNotification(
                registration,
                BridgeClientNotificationKind.Failure,
                cancellationToken => _failed(
                    new BridgeClientRuntimeFailure(configured.Id, failure), cancellationToken));
        };
        client.LifetimeChanged += (_, diagnostic) =>
        {
            if (diagnostic.Kind == WidgetProcessLifetimeEventKind.ProcessExited)
            {
                lock (_gate) registration.ReleaseExitedInputHistory(diagnostic.StartOrdinal);
            }
            RecordLifetime(registration, diagnostic);
        };
        return registration;
    }

    private void RecordLifetime(
        ClientRegistration registration,
        WidgetProcessLifetimeDiagnostic diagnostic)
    {
        try
        {
            _lifetimeDiagnostic?.Invoke(new BridgeClientLifetimeDiagnostic(
                registration.Configured.Id,
                registration.Generation,
                WidgetResidencyPolicies.Resolve(
                    registration.Configured.ResidencyPolicy).Mode,
                diagnostic));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Lifetime diagnostics are observational and cannot own retirement.
        }
    }

    private void EnqueueInvalidation(ClientRegistration registration, long revision) =>
        EnqueueNotification(
            registration,
            BridgeClientNotificationKind.Invalidation,
            cancellationToken => _invalidated(
                new BridgeClientInvalidation(registration.Configured.Id, revision), cancellationToken),
            invalidationRevision: revision);

    private void EnqueueNotification(
        ClientRegistration registration,
        BridgeClientNotificationKind kind,
        Func<CancellationToken, Task> publish,
        long? invalidationRevision = null)
    {
        var startPump = false;
        lock (_gate)
        {
            if (!IsCurrentLocked(registration)) return;
            if (invalidationRevision is { } revision && !registration.MayPublishInvalidation)
            {
                // HostLifecycle remains Background until the first presentation
                // commits. Retain one refresh demand for data arriving after
                // that frame was captured, without publishing premature authority.
                if (registration.BufferActivationInvalidations)
                    registration.ActivationInvalidationRevision = Math.Max(
                        registration.ActivationInvalidationRevision, revision);
                return;
            }
            var admission = registration.NotificationLane.Enqueue(
                kind,
                publish,
                () => ReleasePublication(registration),
                out startPump);
            if (admission == BridgeClientNotificationAdmission.Accepted)
                registration.AdmitPublicationLocked();
        }
        if (startPump) registration.NotificationLane.StartPump();
    }

    private BridgeClientPublication<TValue> AdmitPublication<TValue>(
        ClientRegistration registration,
        TValue value)
    {
        lock (_gate)
        {
            if (!IsCurrentLocked(registration))
                throw new BridgeProtocolException(
                    $"Widget '{registration.Configured.Id}' changed during the operation.");
            return AdmitPublicationLocked(registration, value);
        }
    }

    private BridgeClientPublication<TValue> AdmitPublicationLocked<TValue>(
        ClientRegistration registration,
        TValue value)
    {
        registration.AdmitPublicationLocked();
        return new BridgeClientPublication<TValue>(
            value,
            () => ReleasePublication(registration));
    }

    private void ReleasePublication(ClientRegistration registration)
    {
        lock (_gate) registration.ReleasePublicationLocked();
    }

    private void RecordTerminalFailure(Exception failure)
    {
        lock (_gate) RecordTerminalFailureLocked(failure);
    }

    private void RecordTerminalFailureLocked(Exception failure)
    {
        _firstTerminalFailure ??= failure;
        if (_terminalFailureCount < int.MaxValue) _terminalFailureCount++;
    }

    private void AdmitRestart(string widgetId)
    {
        lock (_gate)
        {
            DemandNotDisposed();
            if (packageUpdates.ContainsKey(widgetId))
                throw new BridgeProtocolException("This widget is updating. Try again shortly.");
            if (_catalog.GetConfigured(widgetId).IsStopped) throw new BridgeWidgetStoppedException();
            var active = widgetRestarts.GetValueOrDefault(widgetId);
            widgetRestarts[widgetId] = (active.Count + 1, active.Done ?? new(TaskCreationOptions.RunContinuationsAsynchronously));
            if (_activeRestarts++ == 0)
                _restartsDrained = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private void ReleaseRestart(string widgetId)
    {
        lock (_gate)
        {
            if (_activeRestarts <= 0)
                throw new InvalidOperationException("Restart admission was released twice.");
            if (--_activeRestarts == 0) _restartsDrained!.TrySetResult();
            var active = widgetRestarts[widgetId];
            if (active.Count == 1) { widgetRestarts.Remove(widgetId); active.Done.TrySetResult(); }
            else widgetRestarts[widgetId] = (active.Count - 1, active.Done);
        }
    }

    private async Task<BridgeClientPublication<WidgetOperationAdmission>> AdmitActionAsync(
        ClientRegistration registration,
        WidgetActionEvent action,
        CancellationToken sessionCancellation,
        CancellationToken cancellationToken,
        BridgeWorkerRun? expectedWorkerRun = null, InlinePreviewActionInput? inlinePreview = null)
    {
        using var heldRegistration = AdmitInputPublication(registration, registration);
        await registration.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DemandCurrentInputRegistration(registration);
            DemandInputWorkerRun(registration, expectedWorkerRun);
            if (registration.HostLifecycle == WidgetLifecycleState.Background)
                return AdmitInputPublication(registration, WidgetOperationAdmission.RejectedInactive);
            registration.CancelIdleUnload();
            if (inlinePreview is not null)
            {
                if (inlinePreview.Action != action || inlinePreview.SnapshotSequence <= 0 ||
                    registration.CachedSnapshot is not { } current || current.ProtocolVersion < ProtocolConstants.InlinePreviewActionVersion ||
                    registration.FindInputOriginSnapshot(inlinePreview.SnapshotSequence) is not { } origin)
                    throw new BridgeStaleControllerInputAuthorityException("Inline preview origin retired.");
                try
                {
                    var binding = InlinePreviewActionContract.Resolve(origin, action);
                    if (binding is null || binding != InlinePreviewActionContract.Resolve(current, action))
                        throw new InvalidOperationException("Inline preview source changed.");
                }
                catch (InvalidOperationException) { throw new BridgeStaleControllerInputAuthorityException("Inline preview binding retired."); }
                inlinePreview = inlinePreview with { SnapshotSequence = current.Sequence };
            }
            var admission = await ExecuteClientOperationAsync(
                    registration,
                    (client, token) => inlinePreview is null ? client.AdmitActionAsync(action, token, expectedWorkerRun?.StartOrdinal) :
                        client.AdmitInlinePreviewActionAsync(inlinePreview, token, expectedWorkerRun?.StartOrdinal),
                    cancellationToken)
                .ConfigureAwait(false);
            DemandCurrentInputRegistration(registration);
            ScheduleIdleUnload(registration, sessionCancellation);
            return AdmitInputPublication(registration, admission);
        }
        finally
        {
            registration.OperationGate.Release();
        }
    }

    private void ScheduleIdleUnload(
        ClientRegistration registration,
        CancellationToken sessionCancellation)
    {
        var policy = WidgetResidencyPolicies.Resolve(registration.Configured.ResidencyPolicy);
        var shortcutOnly = registration.TrayOnlyStart == registration.Client.Starts;
        if (HasBrowserRetention(registration) || registration.HostLifecycle != WidgetLifecycleState.Background ||
            !registration.Client.IsRunning || !shortcutOnly && policy.Mode != WidgetResidencyMode.UnloadAfterIdle)
            return;
        var delay = shortcutOnly ? TimeSpan.FromSeconds(5) : policy.IdleDuration!.Value;
        registration.ScheduleIdleUnload(sessionCancellation,
            (generation, cancellationToken) => RunIdleUnloadAsync(registration, generation, delay, shortcutOnly, cancellationToken));
    }

    private async Task<T> ExecuteClientOperationAsync<T>(
        ClientRegistration registration,
        Func<IBridgeWidgetClient, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation(registration.Client, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (WidgetInputWorkerRetiredException)
        {
            throw new BridgeStaleControllerInputAuthorityException("Input worker retired before dispatch.");
        }
        catch (Exception exception) when (IsWidgetRuntimeFailure(exception))
        {
            // WidgetProcessClient owns retirement of its failed process session
            // and preserves restart-count authority on this registration.
            throw new BridgeWidgetRequestException(
                registration.Configured.Id,
                ClassifyWidgetRuntimeFailure(exception),
                exception);
        }
    }

    private async Task ExecuteClientOperationAsync(
        ClientRegistration registration,
        Func<IBridgeWidgetClient, CancellationToken, Task> operation,
        CancellationToken cancellationToken)
    {
        await ExecuteClientOperationAsync(
                registration,
                async (client, token) =>
                {
                    await operation(client, token).ConfigureAwait(false);
                    return true;
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static bool IsWidgetRuntimeFailure(Exception exception) => exception is
        WidgetProcessException or
        WidgetProcessAdmissionException or
        WidgetProtocolViolationException or
        IOException or
        TimeoutException or
        ObjectDisposedException or
        OperationCanceledException;

    private static string ClassifyWidgetRuntimeFailure(Exception exception) => exception switch
    {
        WidgetProcessAdmissionException => "worker-admission-failed",
        WidgetProtocolViolationException => "worker-protocol-failed",
        TimeoutException => "worker-request-timeout",
        IOException => "worker-transport-failed",
        ObjectDisposedException => "worker-session-ended",
        OperationCanceledException => "worker-request-cancelled",
        WidgetProcessException => "worker-runtime-failed",
        _ => "worker-request-failed",
    };

    private async Task RunIdleUnloadAsync(
        ClientRegistration registration,
        long generation,
        TimeSpan delay,
        bool shortcutOnly,
        CancellationToken cancellationToken)
    {
        try
        {
            if (shortcutOnly) await registration.Client.TrayWorkDrained.WaitAsync(cancellationToken).ConfigureAwait(false);
            var remaining = delay;
            while (true)
            {
                if (remaining > TimeSpan.Zero) await _delay(remaining, cancellationToken).ConfigureAwait(false);
                remaining = TimeSpan.Zero;
                await registration.Client.TrayWorkDrained.WaitAsync(cancellationToken).ConfigureAwait(false);
                await registration.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!registration.IsIdleUnloadCurrent(generation) || HasBrowserRetention(registration) ||
                        !IsCurrent(registration) || registration.HostLifecycle != WidgetLifecycleState.Background ||
                        !registration.Client.IsRunning ||
                        (shortcutOnly ? registration.TrayOnlyStart != registration.Client.Starts :
                            WidgetResidencyPolicies.Resolve(registration.Configured.ResidencyPolicy).Mode != WidgetResidencyMode.UnloadAfterIdle))
                        return;
                    // A subsequent press can acquire another work lease between the wait and the gate.
                    if (!registration.Client.TrayWorkDrained.IsCompleted) continue;
                    if (!shortcutOnly && registration.Client.IdleLease is { } lease)
                    {
                        remaining = lease.BeginUnloadOrDelay(delay);
                        if (remaining > TimeSpan.Zero) continue;
                    }
                    using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    shutdown.CancelAfter(RetireDeadline);
                    await registration.Client.UnloadAsync(shutdown.Token).ConfigureAwait(false);
                    // The operation gate prevents another start here. Previous
                    // frames authorize input only on the same live start, but a
                    // hidden read still needs the most recent cached snapshot.
                    lock (_gate) registration.ReleaseExitedInputHistory(registration.Client.Starts);
                    return;
                }
                finally { registration.OperationGate.Release(); }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            RecordLifetime(registration, new WidgetProcessLifetimeDiagnostic(
                WidgetProcessLifetimeEventKind.LifecycleFailed,
                registration.Client.Starts,
                null,
                WidgetLifecycleState.Background,
                FailureCode: "idle-unload-failed"));
        }
    }

    private static void DemandInteractionAllowed(ClientRegistration registration)
    {
        if (registration.HostLifecycle != WidgetLifecycleState.Background) return;
        var mode = WidgetResidencyPolicies.Resolve(registration.Configured.ResidencyPolicy).Mode;
        if (mode is WidgetResidencyMode.SuspendWhenHidden or WidgetResidencyMode.UnloadAfterIdle)
            throw new BridgeProtocolException(
                "Hidden interaction is disabled by this widget's residency policy.");
    }

    private void DemandCurrent(ClientRegistration registration)
    {
        if (!IsCurrent(registration))
            throw new BridgeProtocolException(
                $"Widget '{registration.Configured.Id}' changed during the operation.");
    }

    private bool IsCurrent(ClientRegistration registration)
    {
        lock (_gate) return IsCurrentLocked(registration);
    }

    private bool IsCurrentLocked(ClientRegistration registration) =>
        !registration.IsRetiring &&
        _clients.TryGetValue(registration.Configured.Id, out var current) &&
        ReferenceEquals(current, registration);

    private async Task DisposeRegistrationAsync(ClientRegistration registration)
    {
        await registration.PublicationsDrained.ConfigureAwait(false);
        await registration.BeginTerminalAndDrainIdleUnloadAsync(OperationDeadline)
            .ConfigureAwait(false);
        var gateEntered = false;
        using var gateDeadline = new CancellationTokenSource(OperationDeadline);
        try
        {
            gateEntered = await registration.OperationGate.WaitAsync(
                OperationDeadline, gateDeadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        Task? disposal = null;
        try
        {
            disposal = registration.Client.DisposeAsync().AsTask();
            using var retireDeadline = new CancellationTokenSource(RetireDeadline);
            await disposal.WaitAsync(retireDeadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            RecordTerminalFailure(new TimeoutException(
                $"Widget '{registration.Configured.Id}' client disposal exceeded its deadline."));
            if (disposal is not null) ObserveLateCompletion(disposal);
        }
        catch (Exception exception) when (exception is IOException or
                                               InvalidOperationException or
                                               ObjectDisposedException)
        {
        }
        finally
        {
            if (gateEntered)
            {
                registration.OperationGate.Release();
                registration.OperationGate.Dispose();
            }
        }
    }

    private async Task DisposeUnpublishedAsync(ClientRegistration registration)
    {
        bool start;
        lock (_gate) start = ReserveRetirementLocked(registration, restartReserved: false);
        if (start) StartRetirement(registration);
        await registration.ResourceRetired.ConfigureAwait(false);
        if (registration.RetirementFailure is { } failure)
            throw new AggregateException("An unpublished bridge client failed disposal.", failure);
    }

    private void ObserveLateCompletion(Task task)
    {
        _ = task.ContinueWith(
            completed =>
            {
                if (completed.Exception is { } failure) RecordTerminalFailure(failure);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void DemandNotDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static ControllerInputEvent RevalidateDashboardInput(ClientRegistration registration, ControllerInputEvent input, bool interactiveShortcut)
    {
        if (input.Context == ControllerInputContext.TrayQuickAction)
        {
            var snapshot = registration.CachedSnapshot;
            var offer = input.TrayOffer;
            var seen = registration.FindInputOriginSnapshot(input.SnapshotSequence);
            var first = seen?.QuickActions.SingleOrDefault(action => action.TrayOffer == offer);
            var latestOffer = snapshot?.QuickActions.SingleOrDefault(action => action.TrayOffer == offer);
            if (!TrayActionContract.ValidOffer(offer) || !registration.HasCurrentSnapshotWorker || snapshot is null ||
                (interactiveShortcut ? registration.HostLifecycle != WidgetLifecycleState.Interactive :
                    registration.HostLifecycle is not (WidgetLifecycleState.Background or WidgetLifecycleState.Visible)) ||
                !registration.Configured.TrayActions.Any(def => def.Id == offer!.Id) ||
                latestOffer is null || first != latestOffer || input.Button != latestOffer.Button ||
                input.TrayFallbackFor is { } primary && (!registration.Configured.TrayActions.Any(def => def.Id == primary && def.FallbackId == offer!.Id) ||
                    !TrayActionContract.AllowsFallback(seen!.QuickActions, offer!, primary) || !TrayActionContract.AllowsFallback(snapshot.QuickActions, offer!, primary)))
                throw new BridgeStaleControllerInputAuthorityException("The tray action target changed.");
            return input with { SnapshotSequence = snapshot.Sequence,
                TrackTrayWork = registration.Configured.TrayActions.Any(def => def.Id == offer!.Id && def.WakeOnInvoke) };
        }
        if (input.Context != ControllerInputContext.DashboardQuickAction) return input;
        var current = registration.CachedSnapshot;
        var origin = registration.FindInputOriginSnapshot(input.SnapshotSequence);
        var original = origin?.QuickActions.SingleOrDefault(action => action.OnDashboard && action.Button == input.Button);
        var latest = current?.QuickActions.SingleOrDefault(action => action.OnDashboard && action.Button == input.Button);
        if (!registration.HasCurrentSnapshotWorker || registration.HostLifecycle != WidgetLifecycleState.Visible ||
            current is null || origin is null || original is null || latest is null ||
            input.ActiveInputScopeId != origin.ActiveInputScopeId || origin.ActiveInputScopeId != current.ActiveInputScopeId ||
            original.ActionId != latest.ActionId || original.Capability != latest.Capability || original.RepeatPolicy != latest.RepeatPolicy)
            throw new BridgeStaleControllerInputAuthorityException("Dashboard action changed after presentation.");
        return input with { SnapshotSequence = current.Sequence };
    }

    private static WidgetDashboardGestureAuthority? ResolveDashboardGestureAuthority(
        ClientRegistration registration,
        ControllerInputEvent input)
    {
        var tray = input.Context == ControllerInputContext.TrayQuickAction;
        if (!tray && input.Context != ControllerInputContext.DashboardQuickAction) return null;
        if (!tray && registration.HostLifecycle != WidgetLifecycleState.Visible)
            throw new BridgeProtocolException(
                "Dashboard quick actions require the widget to remain Visible.");
        var snapshot = registration.CachedSnapshot ?? throw new BridgeProtocolException(
            "Dashboard quick action has no cached rendered snapshot.");
        if (snapshot.Sequence != input.SnapshotSequence)
            throw new BridgeProtocolException(
                "Dashboard quick action targets a stale snapshot sequence.");
        var quickAction = snapshot.QuickActions.SingleOrDefault(
            action => tray ? action.TrayOffer == input.TrayOffer : action.OnDashboard && action.Button == input.Button) ?? throw new BridgeProtocolException(
                "Dashboard button is not exposed by the cached snapshot.");
        if (input.Phase == ControllerEventPhase.Repeated &&
            quickAction.RepeatPolicy != ControllerActionRepeatPolicy.WhileHeld)
            throw new BridgeProtocolException(
                "Dashboard button does not admit held repetition.");
        if (input.Phase != ControllerEventPhase.Pressed ||
            input.Origin != ControllerInputOrigin.PhysicalController && !tray ||
            quickAction.Capability is null)
        {
            registration.AcceptDashboardInputSequence(input.Sequence);
            return null;
        }

        var requested = quickAction.Capability;
        var capture = tray ? quickAction.TrayOffer?.CaptureCommand : null;
        if (capture is not null && (!capture.IsWellFormed() || requested.CapabilityId != PlatformCapabilities.WindowCaptureV1 ||
            requested.OperationId != capture.Operation))
            throw new BridgeProtocolException("Capture operation differs from the offered tray command.");
        if (tray && capture is null && (quickAction.TrayOffer?.MediaCommand is null || requested.CapabilityId != PlatformCapabilities.MediaSessionsControlV1 ||
            requested.OperationId != PlatformCapabilities.MediaSessionControl))
            throw new BridgeProtocolException("No exact tray capability command was declared.");
        if (!PlatformCapabilities.TryGet(requested.CapabilityId, out var capability) ||
            capability.KindForOperation(requested.OperationId) != BrokerCapabilityKind.Control ||
            !capability.Operations.Contains(requested.OperationId))
            throw new BridgeProtocolException(
                "Dashboard quick action names an unsupported control operation.");
        if (!registration.Configured.DeclaredCapabilities.Contains(
                requested.CapabilityId, StringComparer.Ordinal))
            throw new BridgeProtocolException(
                "Dashboard quick action capability is not declared by its package.");
        registration.AcceptDashboardInputSequence(input.Sequence);
        return new WidgetDashboardGestureAuthority(
            requested.CapabilityId,
            requested.OperationId,
            input.Sequence,
            input.SnapshotSequence,
            PlatformCapabilityBroker.MaximumDashboardGestureLifetime) { TrayCommand = tray ? quickAction.TrayOffer!.MediaCommand : null, CaptureCommand = capture };
    }

    /// Returns the admitted input, or null when the current projection binds no
    /// action to this button. Every genuine authority failure still throws.
    private static ControllerInputEvent? DemandControllerInputAuthority(
        ClientRegistration registration,
        ControllerInputEvent input,
        string? expectedActionId)
    {
        if (input.Context is not (ControllerInputContext.OpenWidget or
            ControllerInputContext.PinnedSurface)) return input;
        var snapshot = registration.CachedSnapshot ?? throw new BridgeProtocolException(
            "Controller input has no cached rendered snapshot.");
        var origin = registration.FindInputOriginSnapshot(input.SnapshotSequence) ??
            throw ControllerInputAuthorityException(input,
                "Controller input origin snapshot authority is no longer available.");
        var originBinding = ResolveControllerInputBinding(origin, input, "origin");
        var currentBinding = ResolveControllerInputBinding(snapshot, input, "current");
        // A binding that appears or disappears between admission and now is an
        // authority change even when one side binds nothing.
        if (originBinding != currentBinding)
            throw ControllerInputAuthorityException(input,
                "Controller input action binding changed after admission.");
        // An expected action ID is the host asserting one exact admitted
        // binding, so its absence stays an authority failure.
        if (expectedActionId is not null &&
            (originBinding is null || currentBinding is null ||
             !string.Equals(
                 originBinding.ActionId, expectedActionId, StringComparison.Ordinal) ||
             !string.Equals(
                 currentBinding.ActionId, expectedActionId, StringComparison.Ordinal)))
            throw ControllerInputAuthorityException(input,
                "Controller input does not match its admitted action binding.");
        if (originBinding is null) return null;
        return input with { SnapshotSequence = snapshot.Sequence };
    }

    private static WidgetActionEvent? DemandSelectActionAuthority(
        ClientRegistration registration,
        ControllerInputEvent input,
        string? expectedActionId)
    {
        if (expectedActionId is null || input.Button != ControllerButton.A ||
            input.Phase != ControllerEventPhase.Pressed ||
            input.Context is not (ControllerInputContext.OpenWidget or
                ControllerInputContext.PinnedSurface)) return null;
        var current = registration.CachedSnapshot ?? throw new BridgeProtocolException(
            "Select input has no cached rendered snapshot.");
        var currentBinding = ResolveSelectBinding(current, input, expectedActionId, "current");
        if (input.Context == ControllerInputContext.PinnedSurface)
        {
            var origin = registration.FindInputOriginSnapshot(input.SnapshotSequence) ??
                throw new BridgeStalePinnedInputAuthorityException(
                    "Pinned Select origin authority is no longer available.");
            var originBinding = ResolveSelectBinding(origin, input, expectedActionId, "origin");
            if (originBinding != currentBinding)
                throw new BridgeStalePinnedInputAuthorityException(
                    "Pinned Select option authority changed after admission.");
        }
        else
        {
            var origin = registration.FindInputOriginSnapshot(input.SnapshotSequence) ??
                throw new BridgeProtocolException(
                    "Open Select origin authority is no longer available.");
            var originBinding = ResolveSelectBinding(origin, input, expectedActionId, "origin");
            if (originBinding != currentBinding)
                throw new BridgeProtocolException(
                    "Open Select option authority changed after admission.");
        }
        return new WidgetActionEvent(
            currentBinding.ActionId,
            currentBinding.SourceElementId,
            ControllerButton.A,
            ControllerEventPhase.Pressed,
            input.Sequence,
            input.MonotonicTimestampMicroseconds,
            InputScopeId: input.ActiveInputScopeId);
    }

    private static SelectActionBinding ResolveSelectBinding(
        ViewSnapshot snapshot,
        ControllerInputEvent input,
        string expectedActionId,
        string authority)
    {
        if (input.Context == ControllerInputContext.PinnedSurface)
            snapshot = PinnedSurfaceContract.WithoutModal(snapshot);
        ViewNode root;
        string scope;
        if (input.Context == ControllerInputContext.PinnedSurface &&
            !string.Equals(input.PinnedLayoutId,
                PinnedSurfaceContract.FullWidgetLayoutId, StringComparison.Ordinal))
        {
            var layout = snapshot.PinnedLayouts.SingleOrDefault(candidate =>
                string.Equals(candidate.Id, input.PinnedLayoutId, StringComparison.Ordinal));
            if (layout?.Root is null || string.IsNullOrWhiteSpace(layout.ActiveInputScopeId))
                throw SelectAuthorityException(
                    input, $"Select targets an unavailable {authority} layout.");
            root = layout.Root;
            scope = layout.ActiveInputScopeId;
        }
        else
        {
            root = snapshot.Root;
            scope = snapshot.ActiveInputScopeId;
        }
        if (!string.Equals(input.ActiveInputScopeId, scope, StringComparison.Ordinal))
            throw SelectAuthorityException(input,
                $"Select targets a stale {authority} input scope.");
        var scopeRoot = FindInputScope(root, scope, isRoot: true);
        var node = scopeRoot is null || input.FocusedElementId is null ? null :
            FindNodeInScope(scopeRoot, input.FocusedElementId, isScopeRoot: true);
        if (node is null || node.Kind != ViewNodeKind.Select ||
            node.IsDisabled is true || node.IsBusy is true)
            throw SelectAuthorityException(input,
                $"Select targets an unavailable {authority} opener.");
        var option = node.SelectOptions.SingleOrDefault(candidate =>
            string.Equals(candidate.ActionId, expectedActionId, StringComparison.Ordinal));
        if (option is null || option.IsDisabled || option.IsBusy)
            throw SelectAuthorityException(input,
                $"Select targets an unavailable {authority} option.");
        return new(node.Id, option.Id, option.ActionId, option.Label,
            option.Glyph, option.AccessibilityLabel, option.IsDisabled, option.IsBusy);
    }

    private static Exception SelectAuthorityException(
        ControllerInputEvent input,
        string message) => input.Context == ControllerInputContext.PinnedSurface
            ? new BridgeStalePinnedInputAuthorityException(message)
            : new BridgeProtocolException(message);

    private sealed record SelectActionBinding(
        string SourceElementId,
        string OptionId,
        string ActionId,
        string Label,
        WidgetGlyph? Glyph,
        string? AccessibilityLabel,
        bool IsDisabled,
        bool IsBusy);

    /// Returns the exact action this button reaches in one admitted
    /// projection, or null when the projection binds nothing to it. Stale or
    /// unavailable authority always throws.
    private static ControllerInputBinding? ResolveControllerInputBinding(
        ViewSnapshot snapshot,
        ControllerInputEvent input,
        string authority)
    {
        if (input.Context == ControllerInputContext.PinnedSurface)
            snapshot = PinnedSurfaceContract.WithoutModal(snapshot);
        ViewNode root;
        string inputScopeId;
        if (input.Context == ControllerInputContext.OpenWidget)
        {
            root = snapshot.Root;
            inputScopeId = snapshot.ActiveInputScopeId;
        }
        else if (string.Equals(input.PinnedLayoutId,
                PinnedSurfaceContract.FullWidgetLayoutId, StringComparison.Ordinal))
        {
            root = snapshot.Root;
            inputScopeId = snapshot.ActiveInputScopeId;
        }
        else
        {
            var selectedLayout = snapshot.PinnedLayouts.SingleOrDefault(layout =>
                string.Equals(layout.Id, input.PinnedLayoutId, StringComparison.Ordinal));
            if (selectedLayout?.Root is null ||
                string.IsNullOrWhiteSpace(selectedLayout.ActiveInputScopeId))
                throw ControllerInputAuthorityException(input,
                    $"Controller input targets an unavailable {authority} layout projection.");
            root = selectedLayout.Root;
            inputScopeId = selectedLayout.ActiveInputScopeId;
        }
        if (!string.Equals(input.ActiveInputScopeId, inputScopeId, StringComparison.Ordinal))
            throw ControllerInputAuthorityException(input,
                $"Controller input targets a stale {authority} input scope.");
        var scopeRoot = FindInputScope(root, inputScopeId, isRoot: true);
        if (scopeRoot is null)
            throw ControllerInputAuthorityException(input,
                $"Controller input targets a missing {authority} input scope.");
        var focusedNode = input.FocusedElementId is null ? null :
            FindNodeInScope(scopeRoot, input.FocusedElementId, isScopeRoot: true);
        if (input.FocusedElementId is not null && focusedNode is null)
            throw ControllerInputAuthorityException(input,
                $"Controller input targets a missing {authority} focused element.");

        if (input.Button == ControllerButton.A)
        {
            if (focusedNode is null)
                return ResolveRawOpenWidgetInputBinding(scopeRoot, focusedNode, input);
            if (!ControllerShortcutResolutionContract.OwnerAvailable(focusedNode))
                throw ControllerInputAuthorityException(input,
                    $"Controller input targets an unavailable {authority} focused element.");
            if (input.Phase == ControllerEventPhase.Pressed &&
                focusedNode.Kind is ViewNodeKind.Button or ViewNodeKind.Slider or
                    ViewNodeKind.ActionSurface &&
                !string.IsNullOrWhiteSpace(focusedNode.ActionId))
                return new(focusedNode.ActionId, focusedNode.Id, focusedNode.Kind);
            return ResolveRawOpenWidgetInputBinding(scopeRoot, focusedNode, input);
        }
        if (focusedNode is not null && focusedNode.Kind == ViewNodeKind.Slider &&
            input.Button is ControllerButton.DPadLeft or ControllerButton.DPadRight &&
            !string.IsNullOrWhiteSpace(focusedNode.ValueChangedActionId))
        {
            if (!ControllerShortcutResolutionContract.OwnerAvailable(focusedNode))
                throw ControllerInputAuthorityException(input,
                    $"Controller input targets an unavailable {authority} focused element.");
            return new(
                focusedNode.ValueChangedActionId, focusedNode.Id, focusedNode.Kind,
                focusedNode.Minimum, focusedNode.Maximum, focusedNode.Step);
        }

        var shortcutResolution = ControllerShortcutResolver.Resolve(
            scopeRoot, input.FocusedElementId, input.Button, input.Phase);
        if (shortcutResolution.Status == ControllerShortcutResolutionStatus.FocusNotFound)
            throw ControllerInputAuthorityException(input,
                $"Controller input lost its {authority} focused-element path.");
        if (shortcutResolution.Status == ControllerShortcutResolutionStatus.OwnerUnavailable)
            throw ControllerInputAuthorityException(input,
                $"Controller input targets an unavailable {authority} shortcut owner.");
        return shortcutResolution.Status == ControllerShortcutResolutionStatus.Resolved
            ? new(
                shortcutResolution.Shortcut!.ActionId,
                shortcutResolution.Owner!.Id,
                shortcutResolution.Owner.Kind)
            : ResolveRawOpenWidgetInputBinding(scopeRoot, focusedNode, input);
    }

    /// A widget may override raw controller handling even when its admitted
    /// document declares no shortcut. Preserve that public behavior for an
    /// open widget while binding the delayed delivery to the exact origin and
    /// current focus owner; pinned projections remain declaration-only.
    private static ControllerInputBinding? ResolveRawOpenWidgetInputBinding(
        ViewNode scopeRoot,
        ViewNode? focusedNode,
        ControllerInputEvent input) => input.Context == ControllerInputContext.OpenWidget
            ? new(
                string.Empty,
                focusedNode?.Id ?? scopeRoot.Id,
                focusedNode?.Kind ?? scopeRoot.Kind,
                IsRaw: true,
                IsDisabled: focusedNode?.IsDisabled is true,
                IsBusy: focusedNode?.IsBusy is true)
            : null;

    private static Exception ControllerInputAuthorityException(
        ControllerInputEvent input,
        string message) => input.Context == ControllerInputContext.PinnedSurface
            ? new BridgeStalePinnedInputAuthorityException(message)
            : input.Context == ControllerInputContext.OpenWidget
                ? new BridgeStaleControllerInputAuthorityException(message)
                : new BridgeProtocolException(message);

    private sealed record ControllerInputBinding(
        string ActionId,
        string SourceElementId,
        ViewNodeKind SourceKind,
        double? Minimum = null,
        double? Maximum = null,
        double? Step = null,
        bool IsRaw = false,
        bool IsDisabled = false,
        bool IsBusy = false);

    private static ViewNode? FindInputScope(ViewNode node, string scopeId, bool isRoot)
    {
        if ((isRoot || node.InputScopeId is not null) &&
            string.Equals(node.InputScopeId ?? node.Id, scopeId, StringComparison.Ordinal))
            return node;
        foreach (var child in node.Children)
        {
            var match = FindInputScope(child, scopeId, isRoot: false);
            if (match is not null) return match;
        }
        return null;
    }

    private static ViewNode? FindNodeInScope(ViewNode node, string id, bool isScopeRoot)
    {
        if (!isScopeRoot && node.InputScopeId is not null) return null;
        if (string.Equals(node.Id, id, StringComparison.Ordinal)) return node;
        if (node.FocusPresentation is { } preview && FindNodeInScope(preview, id, false) is { } previewMatch) return previewMatch;
        foreach (var child in node.Children)
        {
            var match = FindNodeInScope(child, id, isScopeRoot: false);
            if (match is not null) return match;
        }
        return null;
    }

    private sealed class ClientRegistration(
        ConfiguredWidget configured,
        IBridgeWidgetClient client,
        long generation,
        Action<Exception> recordFailure)
    {
        private const int MaximumInputOriginSnapshots = 16;
        private ConfiguredWidget _configured = configured;
        internal ConfiguredWidget Configured
        {
            get => Volatile.Read(ref _configured);
            set => Volatile.Write(ref _configured, value);
        }

        internal IBridgeWidgetClient Client { get; } = client;
        internal long Generation { get; } = generation;
        internal BridgeClientNotificationLane NotificationLane { get; } = new(recordFailure);
        internal SemaphoreSlim OperationGate { get; } = new(1, 1);
        internal int? TrayOnlyStart { get; set; }
        internal bool PreserveOrdinaryIdleDeadline
        {
            get { lock (_residencyGate) return TrayOnlyStart != Client.Starts && _idleUnloadCancellation is { IsCancellationRequested: false }; }
        }
        private int _hostLifecycle = (int)WidgetLifecycleState.Background;
        internal WidgetLifecycleState HostLifecycle
        {
            get => (WidgetLifecycleState)Volatile.Read(ref _hostLifecycle);
            set
            {
                if (value != WidgetLifecycleState.Background)
                {
                    TrayOnlyStart = null;
                    ResidentTrayUpdate = null;
                }
                Volatile.Write(ref _hostLifecycle, (int)value);
            }
        }

        internal (int Start, long Sequence, Task<TrayActionResult> Completion)? ResidentTrayUpdate { get; set; }
        internal (BridgeWorkerRun Run, long Sequence)? NativePlaybackRefresh { get; set; }
        internal ViewSnapshot? CachedSnapshot { get; private set; }
        private int _cachedSnapshotWorkerStart;
        internal BridgeWorkerRun CachedWorkerRun => new(Generation, _cachedSnapshotWorkerStart);
        private volatile Queue<ViewSnapshot> _inputOriginSnapshots = new();
        internal int InputOriginCount => _inputOriginSnapshots.Count;

        // Called under the registry lock, as is CommitCachedSnapshot. A process
        // can exit while an admitted reader holds only the operation gate.
        // Detach the queue instead of mutating a reader's enumeration.
        internal void ReleaseExitedInputHistory(int start)
        {
            if (start == _cachedSnapshotWorkerStart && _inputOriginSnapshots.Count > 0 && !Client.IsRunning)
                _inputOriginSnapshots = new();
        }
        private EmbeddedMediaCommandAuthority? _embeddedMediaCommandAuthority;
        private EmbeddedMediaResourceAuthority? _embeddedMediaObservationAuthority;
        private long _embeddedMediaObservationOrigin;
        private long _lastDashboardInputSequence;
        private readonly object _residencyGate = new();
        private CancellationTokenSource? _idleUnloadCancellation;
        private readonly HashSet<Task> _idleUnloadTasks = [];
        private long _idleUnloadGeneration;
        private bool _terminal;
        private WorkerFailureDiagnostic? _lastFailure;
        private int _activePublications;
        private readonly TaskCompletionSource _publicationsDrained = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _retirementCompletion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resourceRetired = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        internal WorkerFailureDiagnostic? LastFailure => Volatile.Read(ref _lastFailure);
        internal bool IsRetiring { get; private set; }
        internal bool RetirementStarted { get; set; }
        internal bool RestartReserved { get; set; }
        internal Exception? RetirementFailure { get; set; }
        internal Task RetirementCompletion => _retirementCompletion.Task;
        internal Task ResourceRetired => _resourceRetired.Task;
        internal Task PublicationsDrained => _publicationsDrained.Task;
        internal int ActivePublications => _activePublications;
        internal bool MayPublishInvalidation =>
            HostLifecycle != WidgetLifecycleState.Background ||
            WidgetResidencyPolicies.Resolve(Configured.ResidencyPolicy).Mode ==
                WidgetResidencyMode.KeepAlive;
        // Owned by the registry gate; bounded to one activation transition.
        internal bool BufferActivationInvalidations { get; set; }
        internal long ActivationInvalidationRevision { get; set; }

        internal int DemandCurrentPresentationBase(long baseSequence)
        {
            var cached = CachedSnapshot;
            var workerStart = _cachedSnapshotWorkerStart;
            if (cached?.Sequence != baseSequence ||
                workerStart <= 0 ||
                !Client.IsRunning ||
                Client.Starts != workerStart)
                throw new BridgeStalePresentationBaseException();
            return workerStart;
        }

        internal void CommitCachedSnapshot(ViewSnapshot snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            var workerStart = Client.Starts;
            if (workerStart <= 0 || !Client.IsRunning)
                throw new BridgeProtocolException(
                    $"Widget '{Configured.Id}' lost its worker before snapshot publication.");
            if (_cachedSnapshotWorkerStart != 0 && _cachedSnapshotWorkerStart != workerStart)
                _inputOriginSnapshots.Clear();
            var sameWorkerStart = _cachedSnapshotWorkerStart == 0 ||
                _cachedSnapshotWorkerStart == workerStart;
            if (sameWorkerStart && CachedSnapshot is { } prior &&
                prior.Sequence != snapshot.Sequence)
            {
                _inputOriginSnapshots.Enqueue(prior);
                while (_inputOriginSnapshots.Count > MaximumInputOriginSnapshots)
                    _inputOriginSnapshots.Dequeue();
            }
            var media = snapshot.EmbeddedMediaSession;
            if (media is null) _embeddedMediaObservationAuthority = null;
            else if (!sameWorkerStart || CachedSnapshot?.WidgetInstanceId != snapshot.WidgetInstanceId ||
                _embeddedMediaObservationAuthority is null || !_embeddedMediaObservationAuthority.Matches(media))
            {
                _embeddedMediaObservationAuthority = EmbeddedMediaResourceAuthority.Capture(media);
                _embeddedMediaObservationOrigin = snapshot.Sequence;
            }
            var pending = media?.PendingCommand;
            if (pending is null || media is null)
            {
                _embeddedMediaCommandAuthority = null;
            }
            else if (!sameWorkerStart || _embeddedMediaCommandAuthority is not { } current ||
                !string.Equals(current.InstanceId, snapshot.WidgetInstanceId,
                    StringComparison.Ordinal) ||
                !string.Equals(current.SessionId, media.Id, StringComparison.Ordinal) ||
                current.CommandSequence != pending.Sequence ||
                !string.Equals(current.MediaKey, pending.MediaKey,
                    StringComparison.Ordinal) ||
                current.Command != pending)
            {
                _embeddedMediaCommandAuthority = new(
                    snapshot.Sequence,
                    snapshot.WidgetInstanceId,
                    media.Id,
                    pending.Sequence,
                    pending.MediaKey,
                    pending with { },
                    EmbeddedMediaResourceAuthority.Capture(media));
            }
            CachedSnapshot = snapshot;
            _cachedSnapshotWorkerStart = workerStart;
        }

        internal (long Sequence, int Start, string? Handle) RailArtwork { get; set; }
        internal bool HasCurrentSnapshotWorker => Client.IsRunning &&
            _cachedSnapshotWorkerStart > 0 && Client.Starts == _cachedSnapshotWorkerStart;

        internal ViewSnapshot? FindInputOriginSnapshot(long sequence)
        {
            if (CachedSnapshot?.Sequence == sequence) return CachedSnapshot;
            return _inputOriginSnapshots.FirstOrDefault(candidate =>
                candidate.Sequence == sequence);
        }

        internal bool HasPublishedEmbeddedMediaTerminal(EmbeddedMediaPlaybackEvent value) =>
            value.CommandSequence > 0 && _embeddedMediaCommandAuthority is { TerminalPublished: true } authority &&
            authority.CommandSequence == value.CommandSequence && authority.MediaKey == value.MediaKey;

        internal bool AdmitsEmbeddedMediaPlaybackEvent(
            long requestSequence,
            EmbeddedMediaPlaybackEvent playbackEvent,
            ViewSnapshot snapshot)
        {
            if (playbackEvent.CommandSequence == 0)
                // Playback observations belong to the durable document. A
                // compatible UI publication racing IPC must not kill playback.
                // Require a genuinely retained origin within this uninterrupted
                // resource epoch; removal/reappearance cannot revive an old one.
                return _embeddedMediaObservationAuthority is { } observation &&
                    requestSequence >= _embeddedMediaObservationOrigin && requestSequence <= snapshot.Sequence &&
                    FindInputOriginSnapshot(requestSequence)?.EmbeddedMediaSession is { } origin && observation.Matches(origin);
            var media = snapshot.EmbeddedMediaSession;
            var pending = media?.PendingCommand;
            // The frontend may have observed a compatible intermediate revision
            // before another UI publication wins the race with its terminal IPC.
            // Only a retained snapshot of this uninterrupted command is eligible.
            return _embeddedMediaCommandAuthority is { } authority &&
                !authority.TerminalPublished &&
                (requestSequence == authority.OriginSnapshotSequence ||
                 requestSequence == snapshot.Sequence ||
                 (requestSequence > authority.OriginSnapshotSequence && requestSequence < snapshot.Sequence &&
                  FindInputOriginSnapshot(requestSequence)?.EmbeddedMediaSession is { } commandOrigin &&
                  commandOrigin.PendingCommand == authority.Command && authority.ResourceAuthority.Matches(commandOrigin))) &&
                string.Equals(authority.InstanceId, snapshot.WidgetInstanceId,
                    StringComparison.Ordinal) &&
                string.Equals(authority.SessionId, media?.Id, StringComparison.Ordinal) &&
                media is not null && authority.ResourceAuthority.Matches(media) &&
                authority.CommandSequence == playbackEvent.CommandSequence &&
                string.Equals(authority.MediaKey, playbackEvent.MediaKey,
                    StringComparison.Ordinal) &&
                authority.Command == pending &&
                pending?.Sequence == playbackEvent.CommandSequence &&
                string.Equals(pending.MediaKey, playbackEvent.MediaKey,
                    StringComparison.Ordinal);
        }

        internal void RecordEmbeddedMediaPlaybackTerminal(
            EmbeddedMediaPlaybackEvent playbackEvent)
        {
            if (_embeddedMediaCommandAuthority is not { } authority ||
                authority.TerminalPublished ||
                authority.CommandSequence != playbackEvent.CommandSequence ||
                !string.Equals(authority.MediaKey, playbackEvent.MediaKey,
                    StringComparison.Ordinal))
                throw new BridgeProtocolException(
                    "Embedded media playback terminal authority changed during publication.");
            authority.TerminalPublished = true;
        }

        private sealed class EmbeddedMediaCommandAuthority(
            long originSnapshotSequence,
            string instanceId,
            string sessionId,
            long commandSequence,
            string mediaKey,
            EmbeddedMediaPlaybackCommand command,
            EmbeddedMediaResourceAuthority resourceAuthority)
        {
            internal long OriginSnapshotSequence { get; } = originSnapshotSequence;
            internal string InstanceId { get; } = instanceId;
            internal string SessionId { get; } = sessionId;
            internal long CommandSequence { get; } = commandSequence;
            internal string MediaKey { get; } = mediaKey;
            internal EmbeddedMediaPlaybackCommand Command { get; } = command;
            internal EmbeddedMediaResourceAuthority ResourceAuthority { get; } =
                resourceAuthority;
            internal bool TerminalPublished { get; set; }
        }

        private sealed class EmbeddedMediaResourceAuthority
        {
            private string Id { get; init; } = string.Empty;
            private string EntryAsset { get; init; } = string.Empty;
            private EmbeddedMediaResource[] Resources { get; init; } = [];
            private string[] AllowedFrameOrigins { get; init; } = [];
            private string[] AllowedFrameDomainFamilies { get; init; } = [];

            internal static EmbeddedMediaResourceAuthority Capture(
                EmbeddedMediaSession media) => new()
            {
                Id = media.Id,
                EntryAsset = media.EntryAsset,
                Resources = media.Resources.Select(resource => resource with { }).ToArray(),
                AllowedFrameOrigins = media.AllowedFrameOrigins.ToArray(),
                AllowedFrameDomainFamilies = media.AllowedFrameDomainFamilies.ToArray(),
            };

            internal bool Matches(EmbeddedMediaSession media) =>
                string.Equals(Id, media.Id, StringComparison.Ordinal) &&
                string.Equals(EntryAsset, media.EntryAsset, StringComparison.Ordinal) &&
                Resources.SequenceEqual(media.Resources) &&
                AllowedFrameOrigins.SequenceEqual(
                    media.AllowedFrameOrigins, StringComparer.Ordinal) &&
                AllowedFrameDomainFamilies.SequenceEqual(
                    media.AllowedFrameDomainFamilies, StringComparer.Ordinal);
        }

        internal void AcceptDashboardInputSequence(long sequence)
        {
            if (sequence <= _lastDashboardInputSequence)
                throw new BridgeProtocolException(
                    "Dashboard controller input sequence was replayed.");
            _lastDashboardInputSequence = sequence;
        }

        internal void RecordFailure(WidgetFailure failure) => Volatile.Write(
            ref _lastFailure,
            new WorkerFailureDiagnostic(
                failure.DiagnosticCode ?? failure.Reason.ToString(),
                failure.CanRestart, DateTimeOffset.UtcNow));

        internal void BeginRetirementLocked()
        {
            if (IsRetiring) return;
            IsRetiring = true;
            if (_activePublications == 0) _publicationsDrained.TrySetResult();
        }

        internal void CompleteRetirementLocked() =>
            _retirementCompletion.TrySetResult();

        internal void CompleteResourceRetirementLocked() =>
            _resourceRetired.TrySetResult();

        internal void AdmitPublicationLocked()
        {
            if (IsRetiring)
                throw new BridgeProtocolException(
                    $"Widget '{Configured.Id}' changed before publication.");
            _activePublications++;
        }

        internal void ReleasePublicationLocked()
        {
            if (_activePublications <= 0)
                throw new InvalidOperationException("Publication admission was released twice.");
            _activePublications--;
            if (IsRetiring && _activePublications == 0)
                _publicationsDrained.TrySetResult();
        }

        internal void ScheduleIdleUnload(
            CancellationToken bridgeCancellation,
            Func<long, CancellationToken, Task> start)
        {
            ArgumentNullException.ThrowIfNull(start);
            lock (_residencyGate)
            {
                if (_terminal) return;
                CancelIdleUnloadLocked();
                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                    bridgeCancellation);
                var generation = ++_idleUnloadGeneration;
                Task task;
                try
                {
                    task = start(generation, cancellation.Token);
                }
                catch
                {
                    cancellation.Dispose();
                    throw;
                }
                _idleUnloadCancellation = cancellation;
                _idleUnloadTasks.Add(task);
                _ = ObserveIdleUnloadAsync(task, cancellation);
            }
        }

        internal bool IsIdleUnloadCurrent(long generation)
        {
            lock (_residencyGate)
                return generation == _idleUnloadGeneration &&
                    _idleUnloadCancellation is { IsCancellationRequested: false };
        }

        internal void CancelIdleUnload()
        {
            lock (_residencyGate) CancelIdleUnloadLocked();
        }

        internal async Task BeginTerminalAndDrainIdleUnloadAsync(TimeSpan deadline)
        {
            Task[] tasks;
            lock (_residencyGate)
            {
                _terminal = true;
                CancelIdleUnloadLocked();
                tasks = _idleUnloadTasks.ToArray();
            }
            if (tasks.Length == 0) return;

            var drain = Task.WhenAll(tasks);
            using var cancellation = new CancellationTokenSource(deadline);
            try
            {
                await drain.WaitAsync(cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                recordFailure(new TimeoutException(
                    $"Widget '{Configured.Id}' idle-unload drain exceeded its deadline."));
                _ = drain.ContinueWith(
                    completed =>
                    {
                        if (completed.Exception is { } failure) recordFailure(failure);
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        private async Task ObserveIdleUnloadAsync(
            Task task,
            CancellationTokenSource cancellation)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                recordFailure(exception);
            }
            finally
            {
                lock (_residencyGate)
                {
                    _idleUnloadTasks.Remove(task);
                    if (ReferenceEquals(_idleUnloadCancellation, cancellation))
                        _idleUnloadCancellation = null;
                }
                cancellation.Dispose();
            }
        }

        private void CancelIdleUnloadLocked()
        {
            _idleUnloadGeneration++;
            if (_idleUnloadCancellation is null) return;
            _idleUnloadCancellation.Cancel();
            _idleUnloadCancellation = null;
        }
    }

    private sealed record WorkerFailureDiagnostic(string Code, bool CanRestart, DateTimeOffset AtUtc);
}
