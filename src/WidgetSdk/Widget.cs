using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

public sealed record WidgetView(
    WidgetElement Root,
    string? InitialFocusId = null,
    IReadOnlyList<WidgetQuickAction>? QuickActions = null,
    string? ActiveInputScopeId = null,
    WidgetSurfaceHints? Surface = null)
{
    /// <summary>
    /// Optional bounded size profiles or declarative projections for the
    /// host-owned pinned surface.
    /// This additive property deliberately preserves the positional constructor
    /// and Deconstruct contracts.
    /// </summary>
    public IReadOnlyList<PinnedPresentationLayout>? PinnedLayouts { get; init; }

    /// <summary>
    /// Optional host-owned embedded-media session. This additive property
    /// preserves the established positional constructor and Deconstruct API.
    /// </summary>
    public EmbeddedMediaSession? EmbeddedMediaSession { get; init; }

    public IReadOnlyDictionary<string, string>? UnavailableTrayActions { get; init; }

    /// <summary>Explain missing offers. Executable commands take precedence, including eligible fallbacks.</summary>
    public WidgetView WithUnavailableTrayActions(string reason, params string[] actionIds)
    {
        ArgumentNullException.ThrowIfNull(actionIds);
        if (!TrayActionContract.ValidReason(reason)) throw new ArgumentException("Invalid tray action explanation.", nameof(reason));
        Dictionary<string, string>? reasons = null;
        foreach (var id in actionIds)
        {
            if (!TrayActionContract.ValidId(id)) throw new ArgumentException("Invalid tray action ID.", nameof(actionIds));
            if (QuickActions?.Any(action => action.TrayOffer?.Id == id) == true) continue;
            reasons ??= UnavailableTrayActions is null ? new(StringComparer.Ordinal) : new(UnavailableTrayActions, StringComparer.Ordinal);
            reasons[id] = reason;
        }
        return reasons is null ? this : this with { UnavailableTrayActions = reasons };
    }

    /// <summary>
    /// Optional one-shot host request to enter an authored remembered-child
    /// focus group. Create an intent with Widget.CreateFocusRequest once per event
    /// and retain the request across renders.
    /// </summary>
    public FocusGroupEntryRequest? FocusGroupEntryRequest { get; init; }
    /// <summary>Reveal a child without focus. Allocate once per event with Widget.CreateFocusRequest.</summary>
    public ScrollRevealRequest? ScrollRevealRequest { get; init; }

    /// <summary>
    /// Creates one bounded pinned layout. Omitting <paramref name="root"/>
    /// preserves the protocol-v20 size-profile behavior.
    /// </summary>
    public static PinnedPresentationLayout PinnedLayout(
        string id,
        string name,
        WidgetSurfaceHints surface,
        WidgetElement? root = null,
        string? initialFocusId = null,
        string? activeInputScopeId = null,
        PinnedInteractionMode interaction = PinnedInteractionMode.Interactive)
    {
        if (!Enum.IsDefined(interaction)) throw new ArgumentOutOfRangeException(nameof(interaction));
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(surface);
        return new PinnedPresentationLayout
        {
            Id = id,
            Name = name,
            Surface = surface,
            Interaction = interaction,
            Root = root?.ToProtocolNode(),
            ActiveInputScopeId = root is null
                ? null
                : activeInputScopeId ?? RootScopeId(root),
            InitialFocusId = root is null ? null : initialFocusId,
        };
    }

    /// <summary>
    /// Displays one modal over this view. The background retains its layout and
    /// scroll state but cannot receive input. Handle DismissActionId by returning
    /// the original view. The host restores remembered focus in that view's scope.
    /// Modal content scrolls inside a host-clamped, themed panel. Nested widget
    /// modals and embedded media are not supported; pinned surfaces omit the modal.
    /// </summary>
    public WidgetView WithModal(WidgetModal modal)
    {
        ArgumentNullException.ThrowIfNull(modal);
        StableIdentifier.Validate(modal.Id, nameof(modal));
        StableIdentifier.Validate(modal.InitialFocusId, nameof(modal));
        StableIdentifier.Validate(modal.DismissActionId, nameof(modal));
        ArgumentException.ThrowIfNullOrWhiteSpace(modal.Title);
        ArgumentNullException.ThrowIfNull(modal.Content);
        if (modal.AnchoredPresentation is { } anchor) AnchoredPresentationContract.Validate(anchor);
        if (Root is ModalLayerElement || EmbeddedMediaSession is not null)
            throw new InvalidOperationException("A modal requires an ordinary widget view without embedded media.");
        var scope = StableIdentifier.Child(modal.Id, "scope");
        var contents = new List<WidgetElement>();
        if (modal.ShowHeader)
            contents.Add(UI.Row(StableIdentifier.Child(modal.Id, "header"),
                UI.Text(modal.Title, StableIdentifier.Child(modal.Id, "title")).Classes("wrail-modal__title"),
                modal.HeaderActions ?? UI.Button("Close", modal.DismissActionId, StableIdentifier.Child(modal.Id, "close")))
                .Classes("wrail-modal__header"));
        contents.Add(modal.ScrollContent
                ? (UI.VerticalScroll(StableIdentifier.Child(modal.Id, "scroll"), modal.Content) with
                    { ShowScrollbar = modal.ShowScrollbar }).Classes("wrail-modal__scroll")
                : modal.Content);
        var dialog = UI.Stack(modal.Id, contents.ToArray())
            .InputScope(scope)
            .Shortcut(ControllerButton.B, modal.DismissActionId, "Close")
            .Classes("wrail-modal");
        if (modal.OverlayPresentation is not null) dialog = dialog.AddClasses("wrail-modal-overlay");
        if (modal.StyleClass is { } styleClass) dialog = dialog.AddClasses(styleClass);
        return this with
        {
            Root = new ModalLayerElement(StableIdentifier.Child(modal.Id, "layer"), Root,
                RootScopeId(Root), dialog, new(modal.DismissActionId, modal.DismissOnBackdrop), modal.AnchoredPresentation,
                modal.ShowHeader ? null : modal.Title, modal.OverlayPresentation, modal.FadeOnly),
            ActiveInputScopeId = scope,
            InitialFocusId = modal.InitialFocusId,
            QuickActions = [],
            FocusGroupEntryRequest = null,
            ScrollRevealRequest = null,
        };
    }

    public ViewSnapshot CreateSnapshot(string widgetInstanceId, long sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(widgetInstanceId);
        if (sequence < 0) throw new ArgumentOutOfRangeException(nameof(sequence));

        var snapshot = new ViewSnapshot
        {
            ProtocolVersion = ProtocolConstants.BaselineVersion,
            Sequence = sequence,
            WidgetInstanceId = widgetInstanceId,
            ActiveInputScopeId = ActiveInputScopeId ?? RootScopeId(Root),
            InitialFocusId = InitialFocusId,
            FocusGroupEntryRequest = FocusGroupEntryRequest,
            ScrollRevealRequest = ScrollRevealRequest,
            QuickActions = QuickActions?.ToArray() ?? [],
            UnavailableTrayActions = UnavailableTrayActions is { Count: > 0 } reasons ? new Dictionary<string, string>(reasons, StringComparer.Ordinal) : null,
            Surface = Surface,
            PinnedLayouts = PinnedLayouts?.ToArray() ?? [],
            EmbeddedMediaSession = EmbeddedMediaSession,
            Root = Root.ToProtocolNode(),
        };
        var requirements = ProtocolVersionRequirements.Calculate(snapshot);
        // Advertise support for the host's optional nearby-item action metadata.
        // This is an SDK capability, not a new requirement imposed on older
        // cursor snapshots, which remain valid and receive legacy action fields.
        static bool HasCursor(ViewNode node) => node.CollectionStartIndex is not null ||
            node.Children.Any(HasCursor);
        var supportsCursorRetention = HasCursor(snapshot.Root) ||
            snapshot.PinnedLayouts.Any(layout => layout.Root is { } root && HasCursor(root));
        snapshot = snapshot with { ProtocolVersion = supportsCursorRetention
            ? Math.Max(requirements.RequiredVersion, ProtocolConstants.CursorRetentionVersion)
            : requirements.RequiredVersion };
        // Deferred item declarations are not in the parent snapshot. Advertise
        // this SDK's supported protocol so lazily rendered templates can use
        // current controls without eagerly rendering the entire collection.
        static bool HasIndexed(ViewNode node) => node.IndexedCollection is not null || node.FocusPreviewSource is not null ||
            node.Children.Any(HasIndexed) || node.FocusPresentation is { } focus && HasIndexed(focus) ||
            node.DefaultFocusPresentation is { } fallback && HasIndexed(fallback);
        if (HasIndexed(snapshot.Root) || snapshot.PinnedLayouts.Any(layout => layout.Root is { } root && HasIndexed(root)))
            snapshot = snapshot with { ProtocolVersion = ProtocolConstants.CurrentVersion };
        static bool HasInlineAction(ViewNode node) => node.Kind is ViewNodeKind.Button or ViewNodeKind.ActionSurface or ViewNodeKind.Select or ViewNodeKind.Slider || node.Children.Any(HasInlineAction);
        static bool HasInlineFragment(ViewNode node) => node.FocusPresentation is { } fragment && HasInlineAction(fragment) || node.Children.Any(HasInlineFragment);
        static bool HasInteractiveInlinePreview(ViewNode node) =>
            node.Kind == ViewNodeKind.FocusPresentationSurface && node.FocusPreview?.EnterButton is not null && node.Children.Any(HasInlineFragment) ||
            node.Children.Any(HasInteractiveInlinePreview);
        if (HasInteractiveInlinePreview(snapshot.Root))
            snapshot = snapshot with { ProtocolVersion = Math.Max(snapshot.ProtocolVersion, ProtocolConstants.InlinePreviewActionVersion) };
        var errors = ViewSnapshotValidator.Validate(snapshot, requirements);
        if (errors.Count != 0) throw new ProtocolValidationException(errors);
        return snapshot;
    }

    private static string RootScopeId(WidgetElement root) => root switch
    {
        ResponsiveBranchElement branch => RootScopeId(branch.Child),
        ContainerElement container => container.InputScopeId ?? container.Id,
        _ => root.ToProtocolNode().InputScopeId ?? root.Id,
    };
}

public sealed record WidgetActionEvent(
    string ActionId,
    string SourceElementId,
    ControllerButton? ControllerButton = null,
    ControllerEventPhase Phase = ControllerEventPhase.Pressed,
    long Sequence = 0,
    long MonotonicTimestampMicroseconds = 0,
    double? RequestedValue = null,
    string? InputScopeId = null)
{
    /// <summary>Bounded host-committed text. Raw/intermediate input is never exposed.</summary>
    public string? CommittedText { get; init; }

    /// <summary>
    /// The focusable element that owned controller focus when this action was
    /// dispatched. This remains distinct from <see cref="SourceElementId"/>,
    /// which identifies the node that declared the action or shortcut.
    /// </summary>
    public string? FocusedElementId { get; init; }
    /// <summary>Worker-validated lazy occurrence that held focus. Ordinary action payloads cannot supply this metadata.</summary>
    [JsonIgnore]
    public IndexedCollectionFocusTarget? FocusedCollectionItem { get; init; }
    [JsonIgnore]
    internal IndexedSelectionInput? CollectionSelection { get; init; }
    /// <summary>Host-observed visible collection keys protected by a pagination demand.</summary>
    public IReadOnlyList<string>? VisibleCollectionKeys { get; init; }
    /// <summary>Host-observed nearby collection keys retained when capacity permits. Visible keys take priority.</summary>
    public IReadOnlyList<string>? RetainedCollectionKeys { get; init; }
}

public enum ControllerInputContext
{
    DashboardQuickAction,
    OpenWidget,
    PinnedLayoutSelection,
    PinnedSurface,
    TrayQuickAction,
}

/// <summary>
/// Identifies the trusted host ingress that produced semantic controller input.
/// Accessibility automation may invoke ordinary actions but is never proof of
/// a physical dashboard gesture for capability admission.
/// </summary>
public enum ControllerInputOrigin
{
    PhysicalController = 0,
    AccessibilityAutomation = 1,
}

/// <summary>
/// Raw semantic controller input routed to a widget. The host retains the
/// Guide button and dashboard navigation buttons rather than sending them.
/// </summary>
public sealed record ControllerInputEvent(
    ControllerButton Button,
    ControllerEventPhase Phase,
    ControllerInputContext Context,
    string? FocusedElementId = null,
    long Sequence = 0,
    long MonotonicTimestampMicroseconds = 0,
    string? ActiveInputScopeId = null,
    long SnapshotSequence = 0,
    double? RequestedValue = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    ControllerInputOrigin Origin = ControllerInputOrigin.PhysicalController)
{
    /// <summary>
    /// The package-authored layout selected by the current host generation.
    /// Null with IsPinnedLayoutSelected false revokes prior selection demand.
    /// </summary>
    public string? PinnedLayoutId { get; init; }
    public bool? IsPinnedLayoutSelected { get; init; }
    public string? PinnedSelectionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsDockPanel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrayActionOffer? TrayOffer { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrayFallbackFor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool TrackTrayWork { get; init; }
}

public sealed record WidgetInvalidatedEventArgs(long Revision);

/// <summary>The runtime-managed lifecycle of a widget instance.</summary>
public enum WidgetLifecycleState
{
    /// <summary>
    /// The runtime has constructed the widget but has not completed
    /// <see cref="Widget.OnCreatedAsync"/>. This state is runtime-owned.
    /// </summary>
    Created,

    /// <summary>
    /// The worker is resident, but the widget is not presented. Process-lifetime
    /// work may continue; visible work must be stopped.
    /// </summary>
    Background,

    /// <summary>
    /// The widget is presented but does not own controller interaction.
    /// </summary>
    Visible,

    /// <summary>
    /// The widget is presented and is the active controller interaction target.
    /// </summary>
    Interactive,

    /// <summary>
    /// Terminal bounded cleanup. All widget-owned lifetime tokens are already
    /// canceled when this state is entered. This state is runtime-owned.
    /// </summary>
    Destroying,
}

public abstract partial class Widget
{
    private static readonly CancellationToken InactiveCancellationToken = new(canceled: true);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly CancellationTokenSource _widgetLifetime = new();
    private long _revision;
    private int _isActive;
    private int _lifecycleState = (int)WidgetLifecycleState.Created;
    private int _created;
    private CancellationTokenSource? _activeLifetime;
    private CancellationTokenSource? _stateLifetime = new();
    private ViewSnapshot? _latestSnapshot;
    private WidgetHostServices _hostServices = WidgetHostServices.Unavailable;
    private int _hostServicesAttached;
    private readonly object _pinnedLayoutGate = new();
    private readonly Dictionary<string, PinnedLayoutHandle> _pinnedLayoutHandles =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _pinnedLayoutFirstSequences = new(StringComparer.Ordinal);
    private readonly Dictionary<string,(string Id,CancellationTokenSource Lifetime)> _independentSelections = new(StringComparer.Ordinal);
    private long _pinnedSelectionSequence;
    private string? _selectedPinnedLayoutId;
    private bool _selectedPinnedLayoutIsDock;
    private CancellationTokenSource? _pinnedLayoutSelectionLifetime;

    public event EventHandler<WidgetInvalidatedEventArgs>? Invalidated;

    public long Revision => Interlocked.Read(ref _revision);
    public bool IsActive => Volatile.Read(ref _isActive) != 0;

    /// <summary>
    /// Runtime-injected platform services. The capability client is unavailable
    /// in previews/tests unless the harness supplies a fake explicitly.
    /// </summary>
    protected WidgetHostServices HostServices => Volatile.Read(ref _hostServices);

    /// <summary>
    /// The current runtime lifecycle state. The runtime owns all transitions;
    /// widget implementations must observe this property rather than mutate state.
    /// </summary>
    protected WidgetLifecycleState LifecycleState =>
        (WidgetLifecycleState)Volatile.Read(ref _lifecycleState);

    /// <summary>
    /// Owned by the runtime and valid from Created until Destroying. Use it for
    /// lightweight process-lifetime work that may continue in Background.
    /// </summary>
    protected CancellationToken WidgetLifetimeToken => _widgetLifetime.Token;

    /// <summary>
    /// Owned by the runtime and canceled before every state exit. A new token is
    /// supplied for each stable state, including Visible to Interactive changes.
    /// </summary>
    protected CancellationToken StateLifetimeToken =>
        Volatile.Read(ref _stateLifetime)?.Token ?? InactiveCancellationToken;

    /// <summary>
    /// Owned by the runtime and canceled when the widget returns to Background.
    /// One token spans Visible and Interactive transitions. It is already
    /// canceled before first visibility and while in Background.
    /// </summary>
    protected CancellationToken ActiveCancellationToken =>
        Volatile.Read(ref _activeLifetime)?.Token ?? InactiveCancellationToken;

    public abstract WidgetView Render();

    /// <summary>Runs one explicitly declared tray command. Recheck its target against current
    /// provider state before making any change. Background invocation does not activate the widget.</summary>
    /// <remarks>
    /// Return promptly or yield at an incomplete await. Blocking the initial reply can
    /// exceed the host's two-second input deadline and terminate the worker. For tracked
    /// actions, await the actual operation so the tray can show progress and its final
    /// result. Use bounded provider calls and honor cancellation.
    /// </remarks>
    protected virtual ValueTask<TrayActionResult> OnTrayActionAsync(TrayActionOffer offer, CancellationToken token) =>
        ValueTask.FromResult(default(TrayActionResult));

    /// <summary>Refresh the state needed to offer one wake-enabled action after an explicit press.</summary>
    protected internal virtual ValueTask PrepareTrayActionAsync(string actionId, CancellationToken token) => ValueTask.CompletedTask;

    private readonly HashSet<string> _trackedTrayActions = new(StringComparer.Ordinal);
    private bool _residentTrayActionRunning;
    /// <summary>Handle a command for the published local player. Recheck the live target
    /// before applying the command. Never redirect it to a remote or replacement device.</summary>
    protected virtual ValueTask<bool> OnPlayerCommandAsync(WidgetPlayerRequest request, CancellationToken token) =>
        ValueTask.FromResult(false);

    internal ValueTask<bool> DispatchPlayerCommandAsync(WidgetPlayerRequest request, CancellationToken token) =>
        !token.IsCancellationRequested && !WidgetLifetimeToken.IsCancellationRequested &&
        HostServices.Activity.Allows(request) ? OnPlayerCommandAsync(request, token) : ValueTask.FromResult(false);

    internal async ValueTask<TrayActionResult> DispatchTrayActionAsync(ControllerInputEvent input, CancellationToken token)
    {
        if (input.Context != ControllerInputContext.TrayQuickAction || input.Phase != ControllerEventPhase.Pressed || input.TrayOffer is not { } offer ||
            !TrayActionContract.ValidOffer(offer)) return default;
        lock (_trackedTrayActions)
        {
            if (_residentTrayActionRunning) return default;
            if (input.TrackTrayWork)
            {
                if (_trackedTrayActions.Count >= TrayActionContract.MaximumDefinitions || !_trackedTrayActions.Add(offer.Id)) return default;
            }
            else
            {
                if (_trackedTrayActions.Count != 0) return default;
                _residentTrayActionRunning = true;
            }
        }
        try
        {
            var snapshot = Volatile.Read(ref _latestSnapshot);
            if (snapshot is null || snapshot.Sequence != input.SnapshotSequence ||
                !snapshot.QuickActions.Any(action => action.Button == input.Button && action.TrayOffer == offer) ||
                !TrayActionContract.AllowsFallback(snapshot.QuickActions, offer, input.TrayFallbackFor)) return default;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, input.TrackTrayWork ? WidgetLifetimeToken : StateLifetimeToken);
            linked.Token.ThrowIfCancellationRequested();
            return await OnTrayActionAsync(offer, linked.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_trackedTrayActions)
            {
                if (input.TrackTrayWork) _trackedTrayActions.Remove(offer.Id);
                else _residentTrayActionRunning = false;
            }
        }
    }

    /// <summary>
    /// Creates and uniquely registers one optional widget-instance handle for a
    /// stable authored pinned layout.
    /// The existing low-level pinned-layout callback remains supported.
    /// </summary>
    public PinnedLayoutHandle CreatePinnedLayoutHandle(
        string id,
        string name,
        WidgetSurfaceHints surface,
        string? initialFocusId = null,
        string? activeInputScopeId = null,
        PinnedInteractionMode interaction = PinnedInteractionMode.Interactive)
    {
        if (!Enum.IsDefined(interaction)) throw new ArgumentOutOfRangeException(nameof(interaction));
        StableIdentifier.Validate(id, nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(surface);
        if (initialFocusId is not null)
            StableIdentifier.Validate(initialFocusId, nameof(initialFocusId));
        if (activeInputScopeId is not null)
            StableIdentifier.Validate(activeInputScopeId, nameof(activeInputScopeId));
        lock (_pinnedLayoutGate)
        {
            if (_pinnedLayoutHandles.ContainsKey(id))
                throw new InvalidOperationException(
                    $"Pinned layout handle '{id}' is already registered by this widget.");
            var handle = new PinnedLayoutHandle(
                id, name, surface, initialFocusId, activeInputScopeId, interaction);
            _pinnedLayoutHandles.Add(id, handle);
            return handle;
        }
    }

    internal void AttachHostServices(WidgetHostServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (Volatile.Read(ref _created) != 0 ||
            Interlocked.CompareExchange(ref _hostServicesAttached, 1, 0) != 0)
            throw new InvalidOperationException(
                "Widget host services must be attached exactly once before creation.");
        Volatile.Write(ref _hostServices, services);
    }

    /// <summary>
    /// Called exactly once while the widget is in Created. Start process-lifetime
    /// work using <paramref name="widgetLifetime"/> and return promptly.
    /// </summary>
    protected virtual ValueTask OnCreatedAsync(CancellationToken widgetLifetime) =>
        ValueTask.CompletedTask;

    /// <summary>
    /// Called after a stable-state transition. <paramref name="stateLifetime"/>
    /// belongs to <paramref name="current"/> and is canceled when that state is
    /// exited. Start state-scoped work and return promptly.
    /// </summary>
    protected virtual ValueTask OnLifecycleStateChangedAsync(
        WidgetLifecycleState previous,
        WidgetLifecycleState current,
        CancellationToken stateLifetime) => ValueTask.CompletedTask;

    /// <summary>
    /// Called during bounded runtime shutdown after all widget-owned lifetime
    /// tokens have already been canceled. Honor <paramref name="shutdownToken"/>
    /// and return promptly; the worker does not wait indefinitely for cleanup.
    /// </summary>
    protected virtual ValueTask OnDestroyingAsync(CancellationToken shutdownToken) =>
        ValueTask.CompletedTask;

    /// <summary>
    /// Called once per active lifetime. The token remains valid for the entire
    /// lifetime and is canceled before <see cref="OnDeactivatedAsync"/> runs.
    /// Implementations must start background work and return promptly.
    /// </summary>
    protected virtual ValueTask OnActivatedAsync(CancellationToken activeLifetime) =>
        ValueTask.CompletedTask;

    /// <summary>Called once after the active-lifetime token has been canceled.</summary>
    protected virtual ValueTask OnDeactivatedAsync(CancellationToken transitionToken) =>
        ValueTask.CompletedTask;

    /// <summary>Starts the runtime-owned Created to Background initialization.</summary>
    internal async ValueTask InitializeAsync(CancellationToken transitionToken)
    {
        await _lifecycleGate.WaitAsync(transitionToken).ConfigureAwait(false);
        try
        {
            await EnsureInitializedCoreAsync(transitionToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>Runtime lifecycle entrypoint. Widget code should use the protected hooks.</summary>
    internal async ValueTask SetLifecycleStateAsync(
        WidgetLifecycleState state,
        CancellationToken transitionToken)
    {
        ValidateHostState(state);
        await _lifecycleGate.WaitAsync(transitionToken).ConfigureAwait(false);
        try
        {
            await EnsureInitializedCoreAsync(transitionToken).ConfigureAwait(false);
            if (LifecycleState == state) return;
            await TransitionCoreAsync(state, transitionToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>Compatibility entrypoint for SDKs using the former active/inactive model.</summary>
    internal ValueTask SetActiveAsync(bool active, CancellationToken transitionToken) =>
        SetLifecycleStateAsync(active ? WidgetLifecycleState.Interactive : WidgetLifecycleState.Background,
            transitionToken);

    /// <summary>Enters the terminal runtime-owned Destroying state at most once.</summary>
    internal async ValueTask DestroyAsync(CancellationToken shutdownToken)
    {
        await _lifecycleGate.WaitAsync(shutdownToken).ConfigureAwait(false);
        try
        {
            if (LifecycleState == WidgetLifecycleState.Destroying) return;
            ClearIndexedLeases();

            var stateLifetime = Interlocked.Exchange(ref _stateLifetime, null);
            var activeLifetime = Interlocked.Exchange(ref _activeLifetime, null);
            stateLifetime?.Cancel();
            activeLifetime?.Cancel();
            _widgetLifetime.Cancel();
            EndPinnedLayoutSelection();
            Volatile.Write(ref _isActive, 0);
            Volatile.Write(ref _lifecycleState, (int)WidgetLifecycleState.Destroying);

            var endingLifetimes = new List<CancellationToken>(3);
            if (stateLifetime is not null) endingLifetimes.Add(stateLifetime.Token);
            if (activeLifetime is not null) endingLifetimes.Add(activeLifetime.Token);
            endingLifetimes.Add(_widgetLifetime.Token);
            await _operations.DrainLifetimesAsync(endingLifetimes, shutdownToken)
                .ConfigureAwait(false);
            await DrainTimedMutationsAsync(endingLifetimes, shutdownToken)
                .ConfigureAwait(false);
            DisposeTimedMutations();
            if (activeLifetime is not null)
                await DrainActionQueueAsync(activeLifetime.Token, shutdownToken)
                    .ConfigureAwait(false);

            try
            {
                if (activeLifetime is not null)
                    await OnDeactivatedAsync(shutdownToken).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await OnDestroyingAsync(shutdownToken).ConfigureAwait(false);
                }
                finally
                {
                    Volatile.Write(ref _commands, null);
                    Volatile.Write(ref _latestSnapshot, null);
                    stateLifetime?.Dispose();
                    activeLifetime?.Dispose();
                }
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async ValueTask EnsureInitializedCoreAsync(CancellationToken transitionToken)
    {
        if (LifecycleState == WidgetLifecycleState.Destroying)
            throw new InvalidOperationException("A destroying widget cannot transition.");
        if (Interlocked.Exchange(ref _created, 1) != 0) return;

        await OnCreatedAsync(_widgetLifetime.Token).ConfigureAwait(false);
        await TransitionCoreAsync(WidgetLifecycleState.Background, transitionToken).ConfigureAwait(false);
    }

    private async ValueTask TransitionCoreAsync(
        WidgetLifecycleState current,
        CancellationToken transitionToken)
    {
        var previous = LifecycleState;
        if (previous == current) return;
        if (previous == WidgetLifecycleState.Destroying)
            throw new InvalidOperationException("A destroying widget cannot transition.");

        var wasVisible = IsVisible(previous);
        var isVisible = IsVisible(current);
        var previousStateLifetime = Interlocked.Exchange(ref _stateLifetime, null);
        previousStateLifetime?.Cancel();
        var currentStateLifetime = new CancellationTokenSource();
        Volatile.Write(ref _stateLifetime, currentStateLifetime);

        CancellationTokenSource? endedActiveLifetime = null;
        if (!wasVisible && isVisible)
        {
            var activeLifetime = new CancellationTokenSource();
            Volatile.Write(ref _activeLifetime, activeLifetime);
            Volatile.Write(ref _isActive, 1);
        }
        else if (wasVisible && !isVisible)
        {
            endedActiveLifetime = Interlocked.Exchange(ref _activeLifetime, null);
            Volatile.Write(ref _isActive, 0);
            endedActiveLifetime?.Cancel();
        }

        Volatile.Write(ref _lifecycleState, (int)current);
        try
        {
            var endingLifetimes = new List<CancellationToken>(2);
            if (previousStateLifetime is not null)
                endingLifetimes.Add(previousStateLifetime.Token);
            if (endedActiveLifetime is not null)
                endingLifetimes.Add(endedActiveLifetime.Token);
            await _operations.DrainLifetimesAsync(endingLifetimes, transitionToken)
                .ConfigureAwait(false);
            await DrainTimedMutationsAsync(endingLifetimes, transitionToken)
                .ConfigureAwait(false);
            if (endedActiveLifetime is not null)
                await DrainActionQueueAsync(endedActiveLifetime.Token, transitionToken)
                    .ConfigureAwait(false);
            await OnLifecycleStateChangedAsync(previous, current, currentStateLifetime.Token)
                .ConfigureAwait(false);
            if (!wasVisible && isVisible)
                await OnActivatedAsync(ActiveCancellationToken).ConfigureAwait(false);
            else if (wasVisible && !isVisible)
            {
                try
                {
                    await OnDeactivatedAsync(transitionToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException exception) when (
                    endedActiveLifetime is not null &&
                    endedActiveLifetime.IsCancellationRequested &&
                    !transitionToken.IsCancellationRequested &&
                    exception.CancellationToken == endedActiveLifetime.Token)
                {
                    // The host deliberately ended this exact active lifetime before
                    // invoking the deactivation hook. Awaiting work owned by that
                    // lifetime may therefore complete as cancelled. That is normal
                    // lifecycle completion, not cancellation of the host transition.
                }
            }
        }
        finally
        {
            previousStateLifetime?.Dispose();
            endedActiveLifetime?.Dispose();
        }
    }

    private static bool IsVisible(WidgetLifecycleState state) =>
        state is WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive;

    private static void ValidateHostState(WidgetLifecycleState state)
    {
        if (state is not (WidgetLifecycleState.Background or
            WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive))
            throw new ArgumentOutOfRangeException(nameof(state), state,
                "Hosts may request only Background, Visible, or Interactive.");
    }

    private ViewSnapshot AdvertiseArtworkSources(ViewSnapshot snapshot)
    {
        // The virtual delegate identifies an explicit source override without unbounded
        // reflection. Legacy byte-only widgets retain their existing minimum protocol.
        Func<WidgetArtworkHandle, CancellationToken, ValueTask<WidgetArtworkSource?>> resolver = OnResolveArtworkSourceAsync;
        return resolver.Method.DeclaringType != typeof(Widget)
            ? snapshot with { ProtocolVersion = Math.Max(snapshot.ProtocolVersion, ProtocolConstants.FileArtworkVersion) }
            : snapshot;
    }


    /// <summary>Renders and remembers the exact snapshot used for subsequent input resolution.</summary>
    public ViewSnapshot RenderSnapshot(string widgetInstanceId, long sequence)
    {
        var snapshot = AdvertiseArtworkSources(Render().CreateSnapshot(widgetInstanceId, sequence));
        RememberSnapshot(snapshot);
        RetireIndexedLeases();
        return snapshot;
    }

    internal WidgetPresentationPublication RenderPublication(
        string widgetInstanceId,
        string presentationGeneration,
        long sequence,
        long expectedBaseSequence,
        PresentationUpdateCapabilities capabilities,
        WidgetPresentationTransactionKind transactionKind,
        long recoveryOriginSequence = 0)
    {
        var previous = Volatile.Read(ref _latestSnapshot);
        var snapshot = AdvertiseArtworkSources(Render().CreateSnapshot(widgetInstanceId, sequence));
        var publication = WidgetPresentationDiff.Create(
            previous,
            snapshot,
            presentationGeneration,
            expectedBaseSequence,
            capabilities,
            transactionKind,
            recoveryOriginSequence);
        RememberSnapshot(publication.Snapshot);
        RetireIndexedLeases();
        return publication;
    }

    private void RememberSnapshot(ViewSnapshot snapshot)
    {
        List<CancellationTokenSource>? retiredPins=null;
        lock (_pinnedLayoutGate)
        {
            var previous = _latestSnapshot;
            if (previous is null || previous.WidgetInstanceId != snapshot.WidgetInstanceId ||
                snapshot.Sequence < previous.Sequence)
            {
                _pinnedLayoutFirstSequences.Clear();
                _pinnedSelectionSequence = snapshot.Sequence;
            }
            // Keep only the current, bounded layout catalog. Content and scope
            // changes preserve demand; removal and reintroduction start a new lifetime.
            foreach (var id in _pinnedLayoutFirstSequences.Keys.ToArray())
                if (!snapshot.PinnedLayouts.Any(layout => layout.Id == id))
                    _pinnedLayoutFirstSequences.Remove(id);
            foreach (var layout in snapshot.PinnedLayouts)
                _pinnedLayoutFirstSequences.TryAdd(layout.Id, snapshot.Sequence);
            foreach(var pair in _independentSelections.ToArray())
                if(previous is not null && (previous.WidgetInstanceId!=snapshot.WidgetInstanceId || snapshot.Sequence<previous.Sequence) ||
                    !snapshot.PinnedLayouts.Any(layout=>layout.Id==pair.Key && layout.IndependentSelection))
                {
                    _independentSelections.Remove(pair.Key);
                    _pinnedLayoutHandles.GetValueOrDefault(pair.Key)?.SetSelection(false,default);
                    (retiredPins??=[]).Add(pair.Value.Lifetime);
                }
            PublishCommands(snapshot, previous is null || previous.WidgetInstanceId != snapshot.WidgetInstanceId ||
                snapshot.Sequence < previous.Sequence);
            Volatile.Write(ref _latestSnapshot, snapshot);
        }
        RetireInlinePreviewActions(snapshot);
        if(retiredPins is not null)foreach(var pin in retiredPins)CancelAndDispose(pin);
    }

    public virtual ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (WidgetActionInvocationContext.Current is { } invocation)
            invocation.DiagnosticOutcome = "unhandled";
        return ValueTask.CompletedTask;
    }

    /// <summary>Read-only, concurrent whole-entry suggestions. Observe cancellation; do not commit text or mutate a build here.</summary>
    public virtual ValueTask<TextSuggestionResult> OnSuggestTextAsync(TextSuggestionQuery query, CancellationToken cancellationToken) =>
        ValueTask.FromResult(TextSuggestionResult.Empty);

    /// <summary>
    /// Resolves one exact artwork handle declared by the current snapshot.
    /// The runtime validates format, size, and current-handle authority before
    /// publishing the encoded bytes to the host.
    /// </summary>
    public virtual ValueTask<WidgetEncodedArtwork?> OnResolveArtworkAsync(
        WidgetArtworkHandle handle,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<WidgetEncodedArtwork?>(null);
    }

    internal async ValueTask<WidgetEncodedArtwork?> ResolveArtworkAsync(
        string artworkHandle,
        CancellationToken cancellationToken) =>
        await ResolveArtworkSourceAsync(artworkHandle, false, cancellationToken).ConfigureAwait(false) as WidgetEncodedArtwork;

    /// <summary>Resolves bytes or a file source. Override alongside the byte resolver to support hosts with either capability.</summary>
    public virtual async ValueTask<WidgetArtworkSource?> OnResolveArtworkSourceAsync(
        WidgetArtworkHandle handle, CancellationToken cancellationToken = default) =>
        await OnResolveArtworkAsync(handle, cancellationToken).ConfigureAwait(false);

    internal async ValueTask<WidgetArtworkSource?> ResolveArtworkSourceAsync(
        string artworkHandle, bool allowFileSource, CancellationToken cancellationToken)
    {
        StableIdentifier.Validate(artworkHandle, nameof(artworkHandle));
        var snapshot = Volatile.Read(ref _latestSnapshot);
        var rail = HostServices.Activity.ArtworkDeclaration(artworkHandle);
        if (rail is null && (snapshot is null || !DeclaresArtwork(snapshot, artworkHandle))) return null;
        var result = allowFileSource
            ? await OnResolveArtworkSourceAsync(new(artworkHandle), cancellationToken).ConfigureAwait(false)
            : await OnResolveArtworkAsync(new(artworkHandle), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (rail is not null && ReferenceEquals(rail, HostServices.Activity.ArtworkDeclaration(artworkHandle)))
            return result;
        if (snapshot is null || !ReferenceEquals(snapshot, Volatile.Read(ref _latestSnapshot)) ||
            !DeclaresArtwork(snapshot, artworkHandle)) return null;
        return result;
    }

    private static bool DeclaresArtwork(ViewSnapshot snapshot, string artworkHandle)
    {
        if (Contains(snapshot.Root)) return true;
        return snapshot.PinnedLayouts.Any(layout => layout.Root is not null && Contains(layout.Root));

        bool Contains(ViewNode node)
        {
            if (string.Equals(node.ArtworkHandle, artworkHandle, StringComparison.Ordinal) ||
                string.Equals(node.FocusBackgroundArtworkHandle, artworkHandle, StringComparison.Ordinal))
                return true;
            if (node.FocusPresentation is not null && Contains(node.FocusPresentation))
                return true;
            if (node.DefaultFocusPresentation is not null && Contains(node.DefaultFocusPresentation))
                return true;
            foreach (var child in node.Children)
                if (Contains(child)) return true;
            return false;
        }
    }

    /// <summary>Receives state changes for an opted-in persistent player. Compare the
    /// main element ID and revision with the current occurrence before changing the queue.</summary>
    public virtual ValueTask OnNativePlaybackAsync(NativePlaybackEvent playback, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    /// <summary>
    /// Receives one validated playback observation from the exact current
    /// host-owned embedded-media session. The runtime republishes the widget
    /// after this callback completes, including for widgets that store the
    /// observation in an ordinary field. SDK state owners updated by this
    /// callback may request their own publication; do not add a manual
    /// <see cref="Invalidate"/> to compensate or batch those owner changes.
    /// </summary>
    public virtual ValueTask OnEmbeddedMediaPlaybackEventAsync(
        EmbeddedMediaPlaybackEvent playbackEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(playbackEvent);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Receives a host-admitted intent after this widget becomes visible. Return
    /// Accepted after accepting its data into widget state, or InteractionRequired
    /// to open that state without redelivering the request. Start lengthy work through
    /// the normal widget operation helpers. This callback grants no new capabilities.
    /// </summary>
    public virtual ValueTask<WidgetIntentResult> OnIntentAsync(WidgetIntentRequest request,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(WidgetIntentResult.Rejected);

    private readonly object _intentGate = new();
    /// <summary>Calculate a payload for a user-invoked outgoing intent. Return null after reporting a preparation failure.
    /// The host revalidates the original action and declared schema; this cannot change its route or contract.</summary>
    public virtual ValueTask<System.Text.Json.JsonElement?> OnPrepareIntentAsync(string key, WidgetIntentRequest request,
        CancellationToken cancellationToken = default) => ValueTask.FromResult<System.Text.Json.JsonElement?>(null);

    internal async ValueTask<WidgetIntentRequest?> ApplyIntentPreparationAsync(long deliveryId, WidgetIntentRequest request,
        CancellationToken cancellationToken)
    {
        if (deliveryId <= 0 || !request.IsWellFormed() || request.PreparationKey is null)
            throw new ArgumentException("Invalid intent preparation.");
        lock (_intentGate)
        {
            if (LifecycleState != WidgetLifecycleState.Interactive || deliveryId <= _lastIntentDelivery) return null;
            _lastIntentDelivery = deliveryId;
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ActiveCancellationToken);
        lifetime.Token.ThrowIfCancellationRequested();
        var payload = await OnPrepareIntentAsync(request.PreparationKey, request with { Payload = request.Payload.Clone() }, lifetime.Token).ConfigureAwait(false);
        lifetime.Token.ThrowIfCancellationRequested();
        return payload is { } value ? request with { Payload = value.Clone(), PreparationKey = null } : null;
    }
    /// <summary>Read-only readiness for an opted-in handler. May run while the widget is in Background.</summary>
    public virtual ValueTask<bool> IsIntentAvailableAsync(WidgetIntentRequest request,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(true);

    /// <summary>Receives a terminal routing result, including while Background. Return true to use the declared fallback
    /// after Unavailable or Rejected. No arbitrary request or recursive fallback can be launched here.</summary>
    public virtual ValueTask<bool> OnIntentCompletedAsync(WidgetIntentFeedback feedback,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(false);

    internal async ValueTask<bool> ApplyIntentControlAsync(WidgetIntentRequest request, WidgetIntentFeedback? feedback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (LifecycleState is WidgetLifecycleState.Created or WidgetLifecycleState.Destroying) return false;
        var result = feedback is null
            ? await IsIntentAvailableAsync(request, cancellationToken).ConfigureAwait(false)
            : await OnIntentCompletedAsync(feedback, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
    private long _lastIntentDelivery;

    internal async ValueTask<WidgetIntentResult> ApplyIntentAsync(long deliveryId, WidgetIntentRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (deliveryId <= 0 || !request.IsWellFormed()) throw new ArgumentException("Invalid intent delivery.");
        lock (_intentGate)
        {
            if ((!IsVisible(LifecycleState) && !(LifecycleState == WidgetLifecycleState.Background &&
                request.Presentation == WidgetIntentPresentation.StayInSource)) || deliveryId <= _lastIntentDelivery) return WidgetIntentResult.Rejected;
            // Consume before invoking author code. Failure, cancellation or an
            // unsupported result cannot replay the same delivery into this worker.
            _lastIntentDelivery = deliveryId;
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken,
            request.Presentation == WidgetIntentPresentation.StayInSource ? WidgetLifetimeToken : ActiveCancellationToken);
        lifetime.Token.ThrowIfCancellationRequested();
        var accepted = await OnIntentAsync(request with { Payload = request.Payload.Clone() }, lifetime.Token).ConfigureAwait(false);
        lifetime.Token.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(accepted)) throw new InvalidOperationException("Invalid intent result.");
        if (accepted != WidgetIntentResult.Rejected) Invalidate();
        return accepted;
    }

    internal async ValueTask ApplyEmbeddedMediaPlaybackEventAsync(
        EmbeddedMediaPlaybackEvent playbackEvent,
        CancellationToken cancellationToken)
    {
        await OnEmbeddedMediaPlaybackEventAsync(playbackEvent, cancellationToken)
            .ConfigureAwait(false);
        // Compatibility publication for field-backed widgets. An SDK state
        // owner used by the callback publishes independently; the runtime
        // coalesces adjacent invalidation requests before rendering.
        Invalidate();
    }

    /// <summary>
    /// Observes demand for one package-authored pinned projection. The host
    /// revokes demand with <paramref name="layoutId"/> null. This notification
    /// grants no provider, capability, focus, or window authority.
    /// </summary>
    public virtual ValueTask OnPinnedLayoutSelectionChangedAsync(
        string? layoutId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }

    internal bool HasControllerInputSnapshot(long sequence) =>
        Volatile.Read(ref _latestSnapshot)?.Sequence == sequence;

    /// <summary>
    /// Resolves raw input against the latest host-rendered snapshot. Override
    /// this for controls that are not represented by declarative shortcuts.
    /// </summary>
    public virtual ValueTask<bool> OnControllerInputAsync(
        ControllerInputEvent input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(input.Origin)) return ValueTask.FromResult(false);
        if (input.IsDockPanel && (input.Context != ControllerInputContext.PinnedLayoutSelection ||
            input.IsPinnedLayoutSelected != true || input.PinnedLayoutId == null ||
            Volatile.Read(ref _latestSnapshot)?.PinnedLayouts.Any(l => l.Id == input.PinnedLayoutId && l.Dock != null) != true))
            return ValueTask.FromResult(false);
        if(input.PinnedSelectionId is not null && input.Context!=ControllerInputContext.PinnedLayoutSelection)return ValueTask.FromResult(false);
        if (input.Context == ControllerInputContext.PinnedLayoutSelection)
        {
            if (input.IsPinnedLayoutSelected is null ||
                (input.IsPinnedLayoutSelected.Value &&
                 string.IsNullOrWhiteSpace(input.PinnedLayoutId)))
                return ValueTask.FromResult(false);
            return ObservePinnedLayoutSelectionAsync(input, cancellationToken);
        }
        var snapshot = Volatile.Read(ref _latestSnapshot);
        if (snapshot is null) return ValueTask.FromResult(false);

        if (input.Context == ControllerInputContext.DashboardQuickAction)
        {
            if (input.SnapshotSequence != snapshot.Sequence)
                return ValueTask.FromResult(false);
            var quickAction = snapshot.QuickActions.FirstOrDefault(action => action.OnDashboard && action.Button == input.Button);
            if (quickAction is null ||
                (input.Phase == ControllerEventPhase.Repeated &&
                 quickAction.RepeatPolicy != ControllerActionRepeatPolicy.WhileHeld) ||
                input.Phase is not (ControllerEventPhase.Pressed or ControllerEventPhase.Repeated))
                return ValueTask.FromResult(false);
            var gestureContext = input.Origin == ControllerInputOrigin.PhysicalController
                ? new WidgetCapabilityGestureContext(input.Sequence, input.SnapshotSequence)
                : null;
            return ValueTask.FromResult(TryQueueControllerAction(new WidgetActionEvent(
                quickAction.ActionId,
                "dashboard-card",
                input.Button,
                input.Phase,
                input.Sequence,
                input.MonotonicTimestampMicroseconds),
                gestureContext));
        }

        if (input.Context is ControllerInputContext.OpenWidget or
            ControllerInputContext.PinnedSurface)
        {
            if (input.Context == ControllerInputContext.PinnedSurface)
                snapshot = PinnedSurfaceContract.WithoutModal(snapshot);
            ViewNode inputRoot;
            string inputScopeId;
            if (input.Context == ControllerInputContext.OpenWidget)
            {
                inputRoot = snapshot.Root;
                inputScopeId = snapshot.ActiveInputScopeId;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(input.PinnedLayoutId))
                    return ValueTask.FromResult(false);
                if (string.Equals(input.PinnedLayoutId,
                        PinnedSurfaceContract.FullWidgetLayoutId, StringComparison.Ordinal))
                {
                    inputRoot = snapshot.Root;
                    inputScopeId = snapshot.ActiveInputScopeId;
                }
                else
                {
                    var selectedLayout = snapshot.PinnedLayouts.SingleOrDefault(layout =>
                        string.Equals(layout.Id, input.PinnedLayoutId, StringComparison.Ordinal));
                    if (selectedLayout?.Root is null || selectedLayout.Interaction == PinnedInteractionMode.Passive ||
                        string.IsNullOrWhiteSpace(selectedLayout.ActiveInputScopeId))
                        return ValueTask.FromResult(false);
                    inputRoot = selectedLayout.Root;
                    inputScopeId = selectedLayout.ActiveInputScopeId;
                }
            }
            if (input.SnapshotSequence != snapshot.Sequence ||
                !string.Equals(input.ActiveInputScopeId, inputScopeId, StringComparison.Ordinal))
                return ValueTask.FromResult(false);
            var scopeRoot = FindInputScope(inputRoot, inputScopeId, isRoot: true);
            if (scopeRoot is null) return ValueTask.FromResult(false);
            var focusedNode = input.FocusedElementId is { } focusedId
                ? FindNodeInScope(scopeRoot, focusedId, isScopeRoot: true)
                : null;
            if (input.FocusedElementId is not null && focusedNode is null) return ValueTask.FromResult(false);
            var focusedActionable = focusedNode is not null &&
                focusedNode.IsDisabled is not true && focusedNode.IsBusy is not true;
            if (focusedNode is { Kind: ViewNodeKind.Slider } slider &&
                input.Button is ControllerButton.DPadLeft or ControllerButton.DPadRight)
            {
                // Horizontal directions belong to a focused slider even at a
                // bound or while unavailable; they never leak into focus
                // navigation. The host supplies a quantized absolute target;
                // the SDK rejects stale snapshots before queueing it.
                if (input.Phase is not (ControllerEventPhase.Pressed or ControllerEventPhase.Repeated))
                    return ValueTask.FromResult(true);
                if (!focusedActionable) return ValueTask.FromResult(true);
                if (input.RequestedValue is not { } requested ||
                    slider.Minimum is not { } minimum || slider.Maximum is not { } maximum ||
                    slider.Step is not { } step ||
                    !SliderMath.IsValidRequestedValue(requested, minimum, maximum, step))
                    return ValueTask.FromResult(true);
                var sliderActionId = slider.ValueChangedActionId;
                if (string.IsNullOrWhiteSpace(sliderActionId)) return ValueTask.FromResult(true);
                return ValueTask.FromResult(TryQueueControllerAction(new WidgetActionEvent(
                    sliderActionId,
                    slider.Id,
                    input.Button,
                    input.Phase,
                    input.Sequence,
                    input.MonotonicTimestampMicroseconds,
                    requested,
                    inputScopeId)
                {
                    FocusedElementId = input.FocusedElementId,
                }));
            }
            if (input.Button == ControllerButton.A &&
                input.Phase == ControllerEventPhase.Pressed &&
                focusedActionable &&
                focusedNode is { Kind: ViewNodeKind.Button or ViewNodeKind.Slider or ViewNodeKind.ActionSurface,
                    ActionId: { Length: > 0 } actionId })
            {
                return ValueTask.FromResult(TryQueueControllerAction(new WidgetActionEvent(
                    actionId,
                    focusedNode.Id,
                    input.Button,
                    input.Phase,
                    input.Sequence,
                    input.MonotonicTimestampMicroseconds,
                    InputScopeId: inputScopeId)
                {
                    FocusedElementId = input.FocusedElementId,
                }));
            }

            // A always belongs to focused activation and never falls back to a
            // component shortcut elsewhere in the surface.
            if (input.Button == ControllerButton.A) return ValueTask.FromResult(false);

            var shortcutResolution = ControllerShortcutResolver.Resolve(
                scopeRoot, input.FocusedElementId, input.Button, input.Phase);
            if (shortcutResolution.Status != ControllerShortcutResolutionStatus.Resolved)
                return ValueTask.FromResult(false);
            return ValueTask.FromResult(TryQueueControllerAction(new WidgetActionEvent(
                shortcutResolution.Shortcut!.ActionId,
                shortcutResolution.Owner!.Id,
                input.Button,
                input.Phase,
                input.Sequence,
                input.MonotonicTimestampMicroseconds,
                InputScopeId: inputScopeId)
            {
                FocusedElementId = input.FocusedElementId,
            }));
        }

        return ValueTask.FromResult(false);
    }


    private async ValueTask<bool> ObservePinnedLayoutSelectionAsync(
        ControllerInputEvent input,
        CancellationToken cancellationToken)
    {
        if(input.PinnedSelectionId is { } instance)
            return await ObserveIndependentSelectionAsync(input,instance,cancellationToken).ConfigureAwait(false);
        var selectedId = input.IsPinnedLayoutSelected == true
            ? input.PinnedLayoutId
            : null;
        bool usesHandles;
        lock (_pinnedLayoutGate) usesHandles = _pinnedLayoutHandles.Count != 0;
        if (!usesHandles)
        {
            await OnPinnedLayoutSelectionChangedAsync(selectedId, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }

        CancellationTokenSource? priorLifetime;
        lock (_pinnedLayoutGate)
        {
            if (!IsCurrentPinnedLayoutNotification(input)) return false;
            _pinnedSelectionSequence = input.SnapshotSequence;
            if (!TryChangePinnedLayoutSelection(selectedId, input.IsDockPanel, out priorLifetime)) return true;
        }
        CancelAndDispose(priorLifetime);
        try
        {
            await OnPinnedLayoutSelectionChangedAsync(selectedId, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            Invalidate();
        }
        return true;
    }

    /// <summary>Called for an instance-aware host selection notification. Layout withdrawal also cancels its handle's selection token.</summary>
    public virtual ValueTask OnPinnedSurfaceChangedAsync(string layoutId,bool selected,CancellationToken cancellationToken=default)
        => ValueTask.CompletedTask;

    private async ValueTask<bool> ObserveIndependentSelectionAsync(ControllerInputEvent input,string instance,CancellationToken token)
    {
        if(!Guid.TryParseExact(instance,"N",out _) || input.PinnedLayoutId is not { } layout)return false;
        var selected=input.IsPinnedLayoutSelected==true;
        CancellationTokenSource? prior=null;
        lock(_pinnedLayoutGate)
        {
            var snapshot=_latestSnapshot;
            if(snapshot is null || input.SnapshotSequence>snapshot.Sequence)return false;
            _independentSelections.TryGetValue(layout,out var current);
            var handle=_pinnedLayoutHandles.GetValueOrDefault(layout);
            if(selected)
            {
                if(!snapshot.PinnedLayouts.Any(p=>p.Id==layout && p.IndependentSelection) ||
                    !_pinnedLayoutFirstSequences.TryGetValue(layout,out var first) || input.SnapshotSequence<first)return false;
                if(current.Id==instance)return true;
                var lifetime=CancellationTokenSource.CreateLinkedTokenSource(_widgetLifetime.Token);
                prior=current.Lifetime;
                _independentSelections[layout]=(instance,lifetime);
                handle?.SetSelection(true,lifetime.Token,instance, input.IsDockPanel);
            }
            else
            {
                if(current.Id!=instance)return false;
                prior=current.Lifetime;
                _independentSelections.Remove(layout);
                handle?.SetSelection(false,default);
            }
        }
        CancelAndDispose(prior);
        try { await OnPinnedSurfaceChangedAsync(layout,selected,token).ConfigureAwait(false); }
        finally { Invalidate(); }
        return true;
    }

    private bool IsCurrentPinnedLayoutNotification(ControllerInputEvent input)
    {
        var snapshot = Volatile.Read(ref _latestSnapshot);
        // This is a lifetime notification, not an action against rendered content.
        // Routine publications may overtake it in transit. Preserve the original
        // sequence and accept only the same uninterrupted layout lifetime, never
        // a future publication or a notification older than an accepted selection.
        if (snapshot is null || input.SnapshotSequence > snapshot.Sequence ||
            input.SnapshotSequence < _pinnedSelectionSequence) return false;
        if (input.IsPinnedLayoutSelected == true)
            return input.PinnedLayoutId is { } id &&
                _pinnedLayoutFirstSequences.TryGetValue(id, out var firstSequence) &&
                input.SnapshotSequence >= firstSequence;
        lock (_pinnedLayoutGate)
        {
            return _selectedPinnedLayoutId is not null &&
                (input.PinnedLayoutId is null || string.Equals(
                    input.PinnedLayoutId, _selectedPinnedLayoutId,
                    StringComparison.Ordinal));
        }
    }

    private bool TryChangePinnedLayoutSelection(
        string? selectedId, bool dock,
        out CancellationTokenSource? priorLifetime)
    {
        lock (_pinnedLayoutGate)
        {
            priorLifetime = null;
            // Pin and dock can share a layout ID but have different controls
            // and command lifetimes, even without an intervening dismissal.
            if (_selectedPinnedLayoutIsDock == dock &&
                string.Equals(_selectedPinnedLayoutId, selectedId, StringComparison.Ordinal))
                return false;

            priorLifetime = _pinnedLayoutSelectionLifetime;
            if (_selectedPinnedLayoutId is { } priorId &&
                _pinnedLayoutHandles.TryGetValue(priorId, out var priorHandle))
                priorHandle.SetSelection(false, default);

            _selectedPinnedLayoutId = selectedId;
            _selectedPinnedLayoutIsDock = dock;
            _pinnedLayoutSelectionLifetime = selectedId is null
                ? null
                : CancellationTokenSource.CreateLinkedTokenSource(_widgetLifetime.Token);
            if (selectedId is not null &&
                _pinnedLayoutHandles.TryGetValue(selectedId, out var selectedHandle))
                selectedHandle.SetSelection(
                    true, _pinnedLayoutSelectionLifetime!.Token, dock: dock);
            return true;
        }
    }

    private void EndPinnedLayoutSelection()
    {
        CancellationTokenSource? lifetime;
        CancellationTokenSource[] independent;
        lock (_pinnedLayoutGate)
        {
            independent=_independentSelections.Values.Select(pin=>pin.Lifetime).ToArray();
            foreach(var layout in _independentSelections.Keys)_pinnedLayoutHandles.GetValueOrDefault(layout)?.SetSelection(false,default);
            _independentSelections.Clear();
            lifetime = _pinnedLayoutSelectionLifetime;
            _pinnedLayoutSelectionLifetime = null;
            if (_selectedPinnedLayoutId is { } selectedId &&
                _pinnedLayoutHandles.TryGetValue(selectedId, out var handle))
                handle.SetSelection(false, default);
            _selectedPinnedLayoutId = null;
            _selectedPinnedLayoutIsDock = false;
        }
        CancelAndDispose(lifetime);
        foreach(var selection in independent)CancelAndDispose(selection);
    }

    private static void CancelAndDispose(CancellationTokenSource? lifetime)
    {
        if (lifetime is null) return;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    protected void Invalidate()
    {
        if (_stateOwner?.IsHeldByCurrentThread == true)
        {
            _stateDirty = true;
            return;
        }
        var revision = Interlocked.Increment(ref _revision);
        Invalidated?.Invoke(this, new WidgetInvalidatedEventArgs(revision));
    }

    private static ViewNode? FindInputScope(ViewNode node, string scopeId, bool isRoot)
    {
        if (isRoot || node.InputScopeId is not null)
        {
            var publicScopeId = node.InputScopeId ?? node.Id;
            if (string.Equals(publicScopeId, scopeId, StringComparison.Ordinal)) return node;
        }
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
        if (node.FocusPresentation is { } preview && FindNodeInScope(preview, id, false) is { } matchPreview) return matchPreview;
        foreach (var child in node.Children)
        {
            var match = FindNodeInScope(child, id, isScopeRoot: false);
            if (match is not null) return match;
        }
        return null;
    }

}
