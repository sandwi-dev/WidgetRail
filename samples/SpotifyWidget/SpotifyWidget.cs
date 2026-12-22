using WidgetRail.WidgetProtocol;
using System.Diagnostics;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.SpotifyWidget;

public enum SpotifyWidgetViewState
{
    Initial,
    Loading,
    Unconfigured,
    Disconnected,
    Authorizing,
    Ready,
    PermissionDenied,
    ServiceUnavailable,
    Error,
}

public enum SpotifyDestination
{
    Player,
    Queue,
    Playlists,
    Devices,
    Search,
}

/// <summary>
/// Controller-first Spotify community widget. All Spotify access crosses the
/// public typed SDK; the widget never receives OAuth tokens or a client secret.
/// </summary>
public sealed partial class SpotifyWidget : Widget
{
    private const string PlaylistsScrollId = "spotify.playlists.scroll";
    private const string DetailScrollId = "spotify.playlist.detail.scroll";
    private const string SearchScrollId = "spotify.search.scroll";
    private long _libraryGeneration;
    private SpotifyDetailQuery _detailQuery = new(null, null);
    private static readonly TimeSpan PlayingPollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PausedPollInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan IdlePollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ErrorPollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan SetupRefreshTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan QueueLoadTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan DevicesCacheLifetime = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan OptimisticReconciliationLifetime = TimeSpan.FromSeconds(12);
    private static readonly IReadOnlyList<SpotifyAuthorizationScope> SpotifyScopes =
        SpotifyApplicationContract.RequiredAuthorizationScopes;

    private readonly object _gate = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly ISpotifyApplicationService _spotify;
    private readonly TimeProvider _timeProvider;
    private readonly ISpotifyRuntimeDiagnostics _runtimeDiagnostics;
    private readonly PinnedLayoutHandle _compactPinnedLayout;
    private readonly PinnedLayoutHandle _upNextPinnedLayout;
    private long _upNextLifetime;
    private readonly WidgetNavigator<SpotifyRoute> _navigation;
    private SpotifyWidgetViewState _viewState = SpotifyWidgetViewState.Initial;
    private SpotifyAuthorizationState _authorizationState =
        SpotifyAuthorizationState.Disconnected;
    private SpotifyPlaybackSummary? _playback;
    private readonly WidgetCursorResource<SpotifyMediaCollectionItem> _queue;
    private readonly WidgetLoadedCollection<SpotifyQueueQuery, SpotifyMediaCollectionItem> _indexedQueue;
    private SpotifyQueueQuery? _queueQuery;
    private readonly WidgetDiscoveredCollection<SpotifyLibraryQuery, SpotifyPlaylistCollectionItem> _playlists;
    private readonly WidgetDiscoveredCollection<SpotifyDetailQuery, SpotifyMediaCollectionItem> _playlistItems;
    private readonly SpotifyMediaOccurrencePolicy _queueOccurrences =
        new(SpotifyApplicationContract.MaximumQueueItems * 2);
    private SpotifyDevicesSummary? _devices;
    private SpotifyLocalPlaybackSummary? _localPlayback;
    private string? _preferredPlaybackDeviceId;
    private DateTimeOffset? _devicesCachedAt;
    private bool _pageLoading;
    private bool _localPlaybackBusy;
    private long _localPlaybackOperationGeneration;
    private long _localPlaybackSummaryRevision;
    private SpotifyLocalPlaybackSummary? _localPlaybackOperationBaseline;
    private string? _localPlaybackFeedback;
    private string? _pageError;
    private SpotifyPlaylistSelection? _playlistSelection;
    private readonly SpotifyPlaylistCache _playlistCache;
    private long _playlistSelectionGeneration;
    private long _presentationCaptureSequence;
    private long _queueLoadOperationSequence;
    private SpotifyPlaybackOperation? _pendingOperation;
    private SpotifyPlaybackSummary? _pendingRollbackPlayback;
    private long _pendingOperationSequence;
    private long _playbackOperationSequence;
    private long _playbackObservationSequence;
    private SpotifyOptimisticPlaybackReconciliation? _optimisticReconciliation;
    private bool _observingLocalTransport;
    private string _status = "Spotify loads when this widget becomes visible";
    private SpotifyRefreshWarning? _refreshWarning;
    private int _consecutiveRefreshFailures;
    private long _setupViewGeneration;
    private bool _setupBusy;
    private long _activeGeneration;
    private (string Action, int Percent)? _requestedVolume;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly SemaphoreSlim _pollWake = new(0, 1);
    private int _immediatePlaybackRead;
    private int _playbackSettlementReads;
    private string? _expectedPlaybackUri;
    private readonly WidgetToastSlot _actionToast;
    private Task? _pollTask;
    private Task? _progressTask;
    private readonly object _authorizationGate = new();
    private Task? _authorizationTask;

    public SpotifyWidget(
        ISpotifyApplicationService spotify,
        TimeProvider? timeProvider = null)
        : this(spotify, timeProvider, SpotifyRuntimeDiagnostics.None)
    {
    }

    internal SpotifyWidget(
        ISpotifyApplicationService spotify,
        TimeProvider? timeProvider,
        ISpotifyRuntimeDiagnostics runtimeDiagnostics,
        int collectionPageSize = SpotifyCollectionPolicy.PageSize,
        int maximumDiscoveredItems = 1024,
        string? playlistCacheRoot = null)
    {
        _spotify = spotify ?? throw new ArgumentNullException(nameof(spotify));
        trackNotifications = CreateNotificationPublisher("spotify.track-notification", "now-playing", "song-changes");
        _savedLibrary = new(spotify);
        _playlistCache = new(playlistCacheRoot);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _runtimeDiagnostics = runtimeDiagnostics ??
            throw new ArgumentNullException(nameof(runtimeDiagnostics));
        _navigation = CreateNavigatorWithOptions(
            "spotify.navigation",
            SpotifyRoute.Devices,
            new WidgetNavigatorOptions<SpotifyRoute>
            {
                SharedRootScopeId = SpotifyPresentation.InputScope,
                RootRoutes =
                [
                    SpotifyRoute.Devices,
                    SpotifyRoute.Search,
                    SpotifyRoute.Queue,
                    SpotifyRoute.Playlists,
                ],
                RouteScopeIds = new Dictionary<SpotifyRoute, string>
                {
                    [SpotifyRoute.PlaylistDetail] = "spotify.playlist.detail",
                    [SpotifyRoute.LikedSongs] = "spotify.liked",
                    [SpotifyRoute.Setup] = "spotify.setup",
                },
            });
        _actionToast = CreateToastSlot(timeProvider: _timeProvider);
        _indexedQueue = CreateLoadedCollection<SpotifyQueueQuery, SpotifyMediaCollectionItem>(
            "spotify.queue.indexed", "queue", new(0, []), [], SpotifyIndexedQueue.Options(HandleIndexedQueueActionAsync));
        _search = CreateDiscoveredCollection<SpotifySearchQuery, SpotifySearchCollectionItem>("spotify.search", new(0, "", SpotifySearchKind.Track),
            SpotifyDiscoveredCollections.Search(_spotify, maximumDiscoveredItems, HandleDiscoveredSearchActionAsync, SpotifyResourceError, (query, names) => { lock (_gate) if (query.Generation == _searchGeneration) RememberLoadedNames(names); }));
        _compactPinnedLayout = CreatePinnedLayoutHandle(
            SpotifyPresentation.CompactPinnedLayoutId,
            SpotifyPresentation.CompactPinnedLayoutName,
            SpotifyPresentation.CompactPinnedSurface,
            activeInputScopeId: SpotifyPresentation.CompactPinnedScope);
        _upNextPinnedLayout = CreatePinnedLayoutHandle(
            SpotifyPresentation.UpNextPinnedLayoutId,
            SpotifyPresentation.UpNextPinnedLayoutName,
            SpotifyPresentation.UpNextPinnedSurface,
            activeInputScopeId: SpotifyPresentation.UpNextPinnedScope);
        _queue = CreateCursorResource<SpotifyMediaCollectionItem>("spotify.queue", new()
        {
            PageSize = SpotifyApplicationContract.MaximumQueueItems,
            MaximumRetainedItems = SpotifyApplicationContract.MaximumQueueItems * 2,
            LoadPage = LoadQueuePageAsync,
            MapError = SpotifyResourceError,
            Viewports =
            [
                new("spotify.queue.scroll", item => item.Key,
                    item => SpotifyCollectionIdentity.FocusId(
                        "spotify.queue.item", "shared", item.Key),
                    "spotify.queue.empty.shared"),
            ],
        });
        _likedSongs = CreateDiscoveredCollection("spotify.liked.tracks", _likedQuery,
            SpotifyDiscoveredCollections.LikedSongs(_spotify, HandleLikedSongAsync, SpotifyResourceError));
        _playlists = CreateDiscoveredCollection<SpotifyLibraryQuery, SpotifyPlaylistCollectionItem>("spotify.playlists", new(0),
            SpotifyDiscoveredCollections.Library(_spotify, collectionPageSize, maximumDiscoveredItems, HandleDiscoveredPlaylistActionAsync, SpotifyResourceError, (query, names) => { lock (_gate) if (query.Generation == _libraryGeneration) RememberLoadedNames(names); }));
        _playlistItems = CreateDiscoveredCollection("spotify.playlist.items", _detailQuery,
            SpotifyDiscoveredCollections.Detail(collectionPageSize, maximumDiscoveredItems, PublishDetailMetadata, HandleDiscoveredDetailActionAsync, SpotifyResourceError, (query, names) => { lock (_gate) if (ReferenceEquals(query, _detailQuery)) RememberLoadedNames(names); }));
    }

    public SpotifyWidgetViewState ViewState { get { lock (_gate) return _viewState; } }
    public string Status { get { lock (_gate) return _status; } }
    public SpotifyPlaybackSummary? Playback { get { lock (_gate) return _playback; } }
    public SpotifyDestination Destination =>
        SpotifyRouteActionPolicy.Destination(_navigation.Value.RootRoute);

    public static string FormatTime(long milliseconds) =>
        SpotifyPresentation.FormatTime(milliseconds);

    public override WidgetView Render()
    {
        try
        {
            var presentation = CapturePresentationState();
            var view = SpotifyPresentation.Render(
                presentation, _compactPinnedLayout, _upNextPinnedLayout);
            if (presentation.Navigation.Route != SpotifyRoute.Setup &&
                presentation.ViewState != SpotifyWidgetViewState.Ready)
                return ExportView(view);
            var root = _navigation.Scope(presentation.Navigation, view.Root);
            var requestedFocus = presentation.CollectionEntry?.GroupId ?? presentation.Navigation.InitialFocusId ??
                view.InitialFocusId;
            return ExportView(view with
            {
                Root = root,
                InitialFocusId = ResolveCurrentFocus(
                    root, presentation.Navigation.InputScopeId,
                    requestedFocus, view.InitialFocusId),
                ActiveInputScopeId = presentation.Navigation.InputScopeId,
                FocusGroupEntryRequest = presentation.CollectionEntry ?? presentation.Navigation.FocusGroupEntryRequest,
            });
        }
        catch (Exception exception)
        {
            _runtimeDiagnostics.Record(
                "render-failed",
                SpotifyRuntimeDiagnostics.Code(exception));
            throw;
        }
    }

    private static string? ResolveCurrentFocus(
        ContainerElement root,
        string inputScopeId,
        string? requestedFocus,
        string? fallbackFocus)
    {
        var targets = WidgetFocusTargetLookup.Capture(root, inputScopeId);
        if (targets.Resolve(requestedFocus).IsEnabled)
            return requestedFocus;
        if (targets.Resolve(fallbackFocus).IsEnabled)
            return fallbackFocus;
        return targets.First().Id;
    }

    protected override async ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        await LoadPlayerPreferencesAsync(activeLifetime).ConfigureAwait(false);
        lock (_gate)
        {
            if (!_observingLocalTransport && _spotify is ISpotifyLocalTransport transport)
                transport.LocalTransportChanged += OnLocalTransportChanged;
            _observingLocalTransport = true;
        }
        var generation = Interlocked.Increment(ref _activeGeneration);
        _pollTask = RunAdaptivePollingAsync(generation, activeLifetime);
        _progressTask = RunPeriodicUpdatesWhileActiveAsync(
            ProgressInterval,
            _ =>
            {
                lock (_gate)
                {
                    if (_viewState != SpotifyWidgetViewState.Ready ||
                        _playback?.IsPlaying != true) return ValueTask.CompletedTask;
                }
                Invalidate();
                return ValueTask.CompletedTask;
            },
            invalidateAfterTick: false);
        EnsureDemandedQueueLoaded();
    }

    protected override async ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        _musicExport?.Close();
        // The existing local player keeps running while hidden. Its event subscription
        // belongs to widget lifetime; only foreground polling and UI ticks stop here.
        Interlocked.Increment(ref _activeGeneration);
        Interlocked.Exchange(ref _immediatePlaybackRead, 0);
        _actionToast.Clear();
        lock (_gate)
        {
            // A completed toggle can still have the old device restrictions.
            // Keep that observation boundary while the dock owns playback.
            if (_optimisticReconciliation?.Operation is not (SpotifyPlaybackOperation.Play or SpotifyPlaybackOperation.Pause))
                ClearOptimisticReconciliationLocked();
            _requestedVolume = null;
            _playbackSettlementReads = 0;
        }
        var tasks = new[] { _pollTask, _progressTask }
            .Where(task => task is not null).Cast<Task>().ToArray();
        _pollTask = null;
        _progressTask = null;
        if (tasks.Length != 0)
            await Task.WhenAll(tasks).WaitAsync(transitionToken).ConfigureAwait(false);
    }

    protected override async ValueTask OnDestroyingAsync(CancellationToken shutdownToken)
    {
        lock (_gate) { _observingLocalTransport = false; ClearOptimisticReconciliationLocked(); }
        if (_spotify is ISpotifyLocalTransport transport) transport.LocalTransportChanged -= OnLocalTransportChanged;
        Task? authorization;
        lock (_authorizationGate) authorization = _authorizationTask;
        var tasks = new[] { authorization }
            .Where(task => task is not null).Cast<Task>().ToArray();
        try
        {
            if (tasks.Length != 0)
                await Task.WhenAll(tasks).WaitAsync(shutdownToken).ConfigureAwait(false);
            await _playlistCache.WhenIdleAsync(shutdownToken).ConfigureAwait(false);
            await _spotify.DisposeAsync().AsTask().WaitAsync(shutdownToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested) { }
    }

    protected override ValueTask OnLifecycleStateChangedAsync(
        WidgetLifecycleState previous,
        WidgetLifecycleState current,
        CancellationToken stateLifetime)
    {
        if (previous is WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive ||
            current is WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive)
            Invalidate();
        return ValueTask.CompletedTask;
    }

    public override ValueTask OnPinnedLayoutSelectionChangedAsync(
        string? _selectedLayoutId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_upNextPinnedLayout.IsSelected) return ValueTask.CompletedTask;

        var selectionToken = _upNextPinnedLayout.SelectionCancellationToken;
        selectionToken.ThrowIfCancellationRequested();
        _ = selectionToken.Register(
            static state => ((SpotifyWidget)state!).ReleaseUpNextPinnedLayoutDemand(),
            this);

        EnsureDemandedQueueLoaded();
        return ValueTask.CompletedTask;
    }

    private void ReleaseUpNextPinnedLayoutDemand()
    {
        bool reset;
        lock (_gate)
        {
            // Even when the main Queue keeps its resource, an admitted pin
            // action must not become current again after reopening.
            ++_upNextLifetime;
            reset = _navigation.Value.RootRoute != SpotifyRoute.Queue;
        }
        if (reset) _queue.Reset(invalidate: false);
    }

    public override async ValueTask OnActionAsync(
        WidgetActionEvent action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        cancellationToken.ThrowIfCancellationRequested();
        if (_musicExport?.Action(action) == true) return;
        if (action.ActionId == "spotify.setup.waveform")
        {
            if (action.Phase == ControllerEventPhase.Pressed && _navigation.Value.Route == SpotifyRoute.Setup)
                await TogglePinnedWaveformAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        if (action.ActionId == "spotify.notifications.configure")
        {
            ConfigureSongNotifications();
            return;
        }
        var intent = SpotifyRouteActionPolicy.Classify(action);
        // Pending setup work blocks competing actions without declaring their
        // buttons unavailable (which would evict native keyboard/controller focus).
        lock (_gate)
            if (_setupBusy && intent.Kind is (SpotifyActionKind.SetupDone or
                    SpotifyActionKind.Disconnect)) return;
        if (action.ActionId.StartsWith("spotify.saved.toggle.", StringComparison.Ordinal))
        {
            string? uri; bool saved;
            lock (_gate) { uri = _playback?.Item?.Uri; saved = uri is not null && _savedLibrary.Get(uri) == true; }
            if (uri is not null && action.ActionId == "spotify.saved.toggle." + SpotifyCollectionIdentity.Media(uri).Value)
                await ChangeSavedSongAsync(uri, !saved, cancellationToken, notifySuccess: false).ConfigureAwait(false);
            return;
        }
        if (await TryHandleQueueAdditionAsync(action, cancellationToken).ConfigureAwait(false)) return;
        if (await TryHandleSearchActionAsync(action, cancellationToken).ConfigureAwait(false)) return;
        if (TryHandleNavigationBack(action)) return;
        if (TryHandlePageAction(action, intent)) return;

        switch (intent.Kind)
        {
            case SpotifyActionKind.SetupOpen:
                lock (_gate)
                {
                    _setupViewGeneration++;
                }
                if (action.FocusedCollectionItem is { } setupItem &&
                    ReturnCollectionSource(_navigation.Value.Route, setupItem.CollectionId) is { } setupSource)
                    _navigation.PushFromCollectionAction(SpotifyRoute.Setup, action, setupSource);
                else
                    _navigation.PushFromAction(SpotifyRoute.Setup, action,
                        action.FocusedElementId ?? action.SourceElementId);
                break;
            case SpotifyActionKind.SetupClose:
                BackFromSetup(action.FocusedElementId ?? action.SourceElementId);
                break;
            case SpotifyActionKind.SetupDone:
                BackFromSetup(action.FocusedElementId ?? action.SourceElementId);
                if (IsActive)
                    await RunCommandOperationAsync(CheckConfigurationAsync, cancellationToken, serialize: false)
                        .ConfigureAwait(false);
                break;
            case SpotifyActionKind.SetupCopyRedirect:
                await RunSetupActionAsync(
                    _spotify.CopyRedirectUriAsync,
                    "Copying redirect URI…",
                    "Redirect URI copied",
                    cancellationToken).ConfigureAwait(false);
                break;
            case SpotifyActionKind.SetupConfigureClient:
                if (action.CommittedText is { } clientId)
                    await ConfigureClientIdAsync(clientId, cancellationToken)
                        .ConfigureAwait(false);
                break;
            case SpotifyActionKind.Connect:
                StartAuthorization();
                break;
            case SpotifyActionKind.Disconnect:
                await RunCommandOperationAsync(DisconnectAsync, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case SpotifyActionKind.Refresh:
                var refreshRouteRevision = _navigation.Value.Revision;
                await RunCommandOperationAsync(RefreshAsync, cancellationToken, serialize: false)
                    .ConfigureAwait(false);
                if (_navigation.Value.Revision == refreshRouteRevision) RefreshVisibleCollection(action.InputScopeId);
                break;
            case SpotifyActionKind.Playback:
                var playbackOperation = intent.PlaybackOperation is null
                    ? SpotifyPlaybackPolicy.ResolveToggle(Playback)
                    : intent.PlaybackOperation!.Value;
                await RunCommandOperationAsync(token => ExecuteAsync(
                    playbackOperation, null, action, token), cancellationToken)
                    .ConfigureAwait(false);
                break;
            case SpotifyActionKind.Volume:
                if (intent.VolumePercent is int percent) ChangeVolume(action, percent);
                break;
            case SpotifyActionKind.Seek:
                await RunCommandOperationAsync(token => ExecuteAsync(
                    SpotifyPlaybackOperation.Seek,
                    intent.RequestedPositionMs, action, token), cancellationToken)
                    .ConfigureAwait(false);
                break;
            case SpotifyActionKind.PreviousSection:
                NavigateSection(-1);
                break;
            case SpotifyActionKind.NextSection:
                NavigateSection(1);
                break;
            case SpotifyActionKind.PlaylistBack:
                BackFromPlaylist(action.SourceElementId);
                break;
            case SpotifyActionKind.Noop:
                break;
            case SpotifyActionKind.LocalStart:
                StartLocalPlaybackOperation(new(
                    SpotifyLocalPlaybackOperation.StartAndTransfer,
                    ContinuePlaying: true));
                break;
            case SpotifyActionKind.LocalStop:
                StartLocalPlaybackOperation(new(SpotifyLocalPlaybackOperation.Stop));
                break;
            case SpotifyActionKind.DeviceSelect:
                await RunCommandOperationAsync(
                    token => SelectDeviceAsync(intent.ItemIndex, token), cancellationToken)
                    .ConfigureAwait(false);
                break;
            case SpotifyActionKind.QueuePlay:
                await RunCommandOperationAsync(
                    token => PlayUpNextItemAsync(action.ActionId, token), cancellationToken)
                    .ConfigureAwait(false);
                break;
            case SpotifyActionKind.PlaylistTrack:
                // Collection actions require their captured indexed lease.
                break;
            case SpotifyActionKind.LikedSongsOpen:
                OpenLikedSongs(action);
                break;
            case SpotifyActionKind.LikedSongsPlay:
                await RunCommandOperationAsync(token => PlayLikedSongsAsync(_likedQuery, null, token), cancellationToken)
                    .ConfigureAwait(false);
                break;
            case SpotifyActionKind.PlaylistPlay:
                await RunCommandOperationAsync(PlayPlaylistAsync, cancellationToken)
                    .ConfigureAwait(false);
                break;
        }
    }

    private void RecordActionDiagnostic(
        WidgetActionEvent action,
        string boundary,
        string code) =>
        _runtimeDiagnostics.Record(boundary, code, Math.Max(0, action.Sequence),
            Math.Max(0, Volatile.Read(ref _activeGeneration)));

    private async Task CheckConfigurationAsync(CancellationToken cancellationToken)
    {
        using var refreshLifetime = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, ActiveCancellationToken);
        refreshLifetime.CancelAfter(SetupRefreshTimeout);
        try
        {
            await RefreshAsync(refreshLifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (refreshLifetime.IsCancellationRequested) { }
        if (refreshLifetime.IsCancellationRequested &&
            !cancellationToken.IsCancellationRequested &&
            !ActiveCancellationToken.IsCancellationRequested)
            SetState(Volatile.Read(ref _activeGeneration),
                SpotifyWidgetViewState.ServiceUnavailable,
                "Spotify configuration refresh timed out", null);
    }

    private async Task ConfigureClientIdAsync(
        string clientId,
        CancellationToken cancellationToken)
    {
        var configured = await RunSetupActionAsync(
            async token =>
            {
                _ = await _spotify.ConfigureClientAsync(clientId, token)
                    .ConfigureAwait(false);
            },
            "Saving public Spotify Client ID…",
            "Spotify Client ID saved",
            cancellationToken).ConfigureAwait(false);
        if (!configured) return;
        if (_navigation.Value.Route == SpotifyRoute.Setup)
            _navigation.Back("spotify.setup.client-id");
        if (IsActive)
            await CheckConfigurationAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> RunSetupActionAsync(
        Func<CancellationToken, ValueTask> action,
        string pendingStatus,
        string successStatus,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_setupBusy) return false;
            _setupBusy = true;
            _status = pendingStatus;
        }
        Invalidate();
        try
        {
            await action(cancellationToken).ConfigureAwait(false);
            lock (_gate) _status = successStatus;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            lock (_gate) _status = "Spotify setup canceled";
            return false;
        }
        catch (SpotifyApplicationException exception)
        {
            lock (_gate)
                _status = SpotifyPlaybackPolicy.SafeMessage(
                    exception, "Spotify setup could not be completed");
            return false;
        }
        catch (Exception)
        {
            lock (_gate) _status = "Spotify setup could not be completed";
            return false;
        }
        finally
        {
            lock (_gate) _setupBusy = false;
            Invalidate();
        }
    }

    private bool TryHandlePageAction(WidgetActionEvent action, SpotifyActionIntent intent)
    {
        switch (intent.Kind)
        {
            case SpotifyActionKind.Navigate when intent.Destination == SpotifyDestination.Search:
                Navigate(SpotifyRoute.Search); return true;
            case SpotifyActionKind.Navigate when intent.Destination == SpotifyDestination.Queue:
                Navigate(SpotifyRoute.Queue); _queue.EnsureLoaded(); return true;
            case SpotifyActionKind.Navigate when intent.Destination == SpotifyDestination.Playlists:
                Navigate(SpotifyRoute.Playlists); return true;
            case SpotifyActionKind.Navigate when intent.Destination == SpotifyDestination.Devices:
                Navigate(SpotifyRoute.Devices);
                StartPageOperation(operation => LoadDestinationIfNeededAsync(SpotifyRoute.Devices, operation)); return true;
            case SpotifyActionKind.PageRetry:
                if (_navigation.Value.RootRoute == SpotifyRoute.Queue) _queue.Retry();
                else if (_navigation.Value.RootRoute == SpotifyRoute.Devices) StartPageOperation(ReloadCurrentPageAsync);
                // Discovered failure retry is an explicit host continuation request.
                return true;
            case SpotifyActionKind.PlaylistOpen:
                // An unleased action string cannot resolve a current item.
                return true;
            default: return false;
        }
    }

    private async Task RunCommandOperationAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken,
        bool serialize = true)
    {
        if (serialize && !await _commandGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            SetCommandStatus("Wait for the current Spotify action to finish");
            return;
        }
        try
        {
            if (serialize) lock (_gate) _playbackSettlementReads = 0;
            await operation(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            SetCommandStatus("Spotify could not complete that action");
        }
        finally { if (serialize) _commandGate.Release(); }
    }

    private void StartPageOperation(
        Func<WidgetOperationContext, Task> operation,
        bool replaceRunning = true)
    {
        const string key = "spotify.page";
        if (!replaceRunning && Operations.IsBusy(key)) return;
        Operations.RunLatest(key,
            context => new ValueTask(operation(context)),
            WidgetOperationLifetime.Active);
    }

    private void CancelPageOperation() => Operations.Cancel("spotify.page");

    private void RefreshVisibleCollection(string? inputScopeId)
    {
        var route = _navigation.Value;
        bool detail;
        bool ready;
        lock (_gate)
        {
            detail = _playlistSelection is not null;
            ready = _viewState == SpotifyWidgetViewState.Ready && _refreshWarning is null;
        }
        if (!ready) return;
        if (string.Equals(inputScopeId, SpotifyPresentation.UpNextPinnedScope,
                StringComparison.Ordinal))
            _queue.Refresh();
        else if (route.RootRoute == SpotifyRoute.Queue)
            _queue.Refresh();
        else if (route.RootRoute == SpotifyRoute.Search && _searchQuery.Length > 0)
            ResetSearch(null, null);
        else if (route.Route == SpotifyRoute.LikedSongs)
        {
            lock (_gate) ResetLikedSongsLocked();
        }
        else if (route.RootRoute == SpotifyRoute.Playlists)
        {
            if (detail)
            {
                lock (_gate)
                    if (_playlistSelection is { } selection)
                    {
                        _playlistCache.Remove(selection.Key.PlaylistId);
                        ReplaceDetailQueryLocked();
                    }
            }
            else lock (_gate) ReplaceLibraryQueryLocked();
        }
    }

    private void InvalidateQueueCollection()
    {
        var route = _navigation.Value;
        if (route.RootRoute == SpotifyRoute.Queue || IsUpNextPinnedLayoutDemanded())
            _queue.Refresh();
        else _queue.Reset(invalidate: false);
    }

    private void EnsureDemandedQueueLoaded()
    {
        lock (_gate)
        {
            if (IsActive && _viewState == SpotifyWidgetViewState.Ready &&
                (_navigation.Value.RootRoute == SpotifyRoute.Queue || IsUpNextPinnedLayoutDemanded()))
                _queue.EnsureLoaded();
        }
    }

    private bool IsUpNextPinnedLayoutDemanded()
    {
        var selectionToken = _upNextPinnedLayout.SelectionCancellationToken;
        return _upNextPinnedLayout.IsSelected && !selectionToken.IsCancellationRequested;
    }

    private async ValueTask<WidgetCursorPage<SpotifyMediaCollectionItem>> LoadQueuePageAsync(
        WidgetCollectionCursor? cursor,
        WidgetCursorDirection? direction,
        int _,
        CancellationToken cancellationToken)
    {
        if (cursor is not null || direction is not null)
            throw new InvalidOperationException("Spotify queue does not expose adjacent cursors.");
        var operation = Interlocked.Increment(ref _queueLoadOperationSequence);
        var savedGeneration = _savedLibrary.Generation;
        var generation = Math.Max(0, Volatile.Read(ref _activeGeneration));
        var started = Stopwatch.GetTimestamp();
        using var queueLifetime =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        queueLifetime.CancelAfter(QueueLoadTimeout);
        try
        {
            var queue = await ReadSettledQueueAsync(queueLifetime.Token)
                .ConfigureAwait(false);
            queueLifetime.Token.ThrowIfCancellationRequested();
            lock (_gate) if (savedGeneration == _savedLibrary.Generation) RememberLoadedNames(queue.Items.Select(item => item.Title));
            Operations.RunLatest("spotify.queue.saved-read", async context =>
            {
                try { await _savedLibrary.ReadAsync(queue.Items.Select(item => item.Uri), savedGeneration, context.CancellationToken); }
                catch (Exception error) when (error is SpotifyApplicationException or OperationCanceledException) { }
                if (context.IsCurrent && savedGeneration == _savedLibrary.Generation) Invalidate();
            }, WidgetOperationLifetime.Active);
            var occurrenceRequest = _queueOccurrences.BeginPage("queue", 0, direction);
            var items = _queueOccurrences.NormalizePage(
                occurrenceRequest, queue.Items, []);
            return new(items, null, null);
        }
        catch (OperationCanceledException exception)
            when (!cancellationToken.IsCancellationRequested &&
                  queueLifetime.IsCancellationRequested)
        {
            _runtimeDiagnostics.Record(
                "queue-refresh", "deadline", operation, generation,
                ElapsedMilliseconds(started));
            throw new SpotifyApplicationException(
                "spotify_timeout", "Spotify queue did not respond in time.", exception);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _runtimeDiagnostics.Record(
                "queue-refresh", QueueFailureDiagnosticCode(exception),
                operation, generation, ElapsedMilliseconds(started));
            throw;
        }
    }

    private async ValueTask<SpotifyQueueSummary> ReadSettledQueueAsync(
        CancellationToken cancellationToken)
    {
        // Local track events can arrive before the cloud queue catches up.
        // Retry only a proven mismatch; normal queue reads still cost one request.
        for (var attempt = 0; ; attempt++)
        {
            var queue = await _spotify.GetQueueAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var local = (_spotify as ISpotifyLocalTransport)?.GetLocalTransport()?.Playback;
            if (local is not { IsAvailable: true, Item.Uri: { } currentUri } ||
                queue.CurrentlyPlaying?.Uri == currentUri)
                return queue;

            if (attempt == 2)
                throw new SpotifyApplicationException("queue_not_settled",
                    "Spotify’s queue has not caught up with this PC. Refresh to try again.");

            await Task.Delay(TimeSpan.FromMilliseconds(attempt == 0 ? 500 : 1500),
                _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private static long ElapsedMilliseconds(long started) =>
        Math.Max(0, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

    private static string QueueFailureDiagnosticCode(Exception exception)
    {
        var code = SpotifyRuntimeDiagnostics.Code(exception);
        return code.Length <= 56 ? "failure-" + code : "failure";
    }

    private void StartAuthorization()
    {
        lock (_authorizationGate)
        {
            if (_authorizationTask is { IsCompleted: false }) return;
            // Browser authorization intentionally belongs to the Created-to-Destroying
            // widget lifetime. The host acknowledges the input immediately, and taking
            // the browser foreground may move the overlay to Background without
            // canceling the already-authorized OAuth request.
            _authorizationTask = ConnectAsync(WidgetLifetimeToken);
        }
    }

    private async Task RunAdaptivePollingAsync(
        long generation,
        CancellationToken cancellationToken)
    {
        var first = true;
        try
        {
            while (!cancellationToken.IsCancellationRequested &&
                   generation == Volatile.Read(ref _activeGeneration))
            {
                if (first)
                {
                    first = false;
                    await RefreshCoreAsync(generation, cancellationToken, loading: false)
                        .ConfigureAwait(false);
                }
                else
                {
                    await RefreshPlaybackAsync(generation, cancellationToken)
                        .ConfigureAwait(false);
                }

                lock (_gate)
                {
                    if (_playbackSettlementReads > 0)
                    {
                        if (_playback is { IsAvailable: true, IsPlaying: true } &&
                            (_expectedPlaybackUri is null || _playback.Item?.Uri == _expectedPlaybackUri))
                            _playbackSettlementReads = 0;
                        else _playbackSettlementReads--;
                    }
                }
                // A command wakes and reschedules this one poller. It does not
                // start another loop or leave the previous idle delay pending.
                while (await _pollWake.WaitAsync(PollInterval(), cancellationToken)
                           .ConfigureAwait(false))
                {
                    if (Interlocked.Exchange(ref _immediatePlaybackRead, 0) != 0) break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    private TimeSpan PollInterval()
    {
        lock (_gate)
        {
            if (_refreshWarning is { } warning) return warning.RetryDelay;
            if (_playbackSettlementReads > 0)
                return TimeSpan.FromSeconds(1 << (3 - _playbackSettlementReads));
            if (_viewState is SpotifyWidgetViewState.Error or
                SpotifyWidgetViewState.ServiceUnavailable or
                SpotifyWidgetViewState.PermissionDenied or
                SpotifyWidgetViewState.Disconnected or
                SpotifyWidgetViewState.Unconfigured)
                return ErrorPollInterval;
            return _playback?.IsPlaying == true ? PlayingPollInterval :
                _playback?.IsAvailable == true ? PausedPollInterval : IdlePollInterval;
        }
    }

    private async Task<bool> RefreshPlaybackAsync(
        long generation,
        CancellationToken cancellationToken,
        bool refreshDemandedQueueOnPlaybackChange = true)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (generation != Volatile.Read(ref _activeGeneration)) return false;
            bool refreshLocalPlayback;
            long localPlaybackRevision;
            lock (_gate)
            {
                if (_authorizationState != SpotifyAuthorizationState.Connected) return false;
                refreshLocalPlayback = _localPlayback is not null && !_localPlaybackBusy;
                localPlaybackRevision = _localPlaybackSummaryRevision;
            }
            try
            {
                var observationSequence = Interlocked.Increment(ref _playbackObservationSequence);
                var playback = await _spotify.GetPlaybackAsync(cancellationToken)
                    .ConfigureAwait(false);
                SpotifyLocalPlaybackSummary? localPlayback = null;
                if (refreshLocalPlayback)
                    localPlayback = await _spotify.GetLocalPlaybackAsync(cancellationToken)
                        .ConfigureAwait(false);
                if (generation != Volatile.Read(ref _activeGeneration)) return false;
                if (localPlayback is not null)
                    lock (_gate)
                    {
                        if (generation == Volatile.Read(ref _activeGeneration) &&
                            !_localPlaybackBusy &&
                            _localPlaybackSummaryRevision == localPlaybackRevision)
                        {
                            _localPlayback = localPlayback;
                            AdvanceLocalPlaybackSummaryRevisionLocked();
                        }
                    }
                SetState(generation, SpotifyWidgetViewState.Ready,
                    playback.IsAvailable ? "Live from Spotify" : "Connected · no active playback",
                    playback, refreshDemandedQueueOnPlaybackChange, observationSequence);
                return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception exception)
            {
                ApplyRefreshFailure(generation, exception);
                return false;
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void AdvanceLocalPlaybackSummaryRevisionLocked()
    {
        _localPlaybackSummaryRevision = checked(_localPlaybackSummaryRevision + 1);
        ObservePlaybackEffects();
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var generation = Volatile.Read(ref _activeGeneration);
        await RefreshCoreAsync(generation, cancellationToken, loading: true).ConfigureAwait(false);
    }

    private async Task RefreshCoreAsync(
        long generation,
        CancellationToken cancellationToken,
        bool loading)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (generation != Volatile.Read(ref _activeGeneration)) return;
            await RefreshCoreSingleAsync(generation, cancellationToken, loading)
                .ConfigureAwait(false);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task RefreshCoreSingleAsync(
        long generation,
        CancellationToken cancellationToken,
        bool loading)
    {
        if (loading)
        {
            lock (_gate) _status = "Refreshing Spotify…";
            Invalidate();
        }
        try
        {
            var configuration = await _spotify.GetConfigurationAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!configuration.IsConfigured)
            {
                ClearPageCaches();
                SetState(generation, SpotifyWidgetViewState.Unconfigured,
                    "Add your Spotify developer Client ID to continue", null);
                return;
            }

            var authorization = await _spotify.GetAuthorizationAsync(cancellationToken)
                .ConfigureAwait(false);
            lock (_gate)
            {
                _authorizationState = authorization.State;
                if (authorization.State == SpotifyAuthorizationState.Connected) AdoptSavedAccountLocked(authorization.CachePartitionId);
            }
            if (authorization.State == SpotifyAuthorizationState.Connected)
                _playlistCache.SetPartition(authorization.CachePartitionId);
            switch (authorization.State)
            {
                case SpotifyAuthorizationState.Unconfigured:
                    SetState(generation, SpotifyWidgetViewState.Unconfigured,
                        "Add your Spotify developer Client ID to continue", null);
                    return;
                case SpotifyAuthorizationState.Disconnected:
                case SpotifyAuthorizationState.ReauthorizationRequired:
                    ClearPageCaches();
                    SetState(generation, SpotifyWidgetViewState.Disconnected,
                        authorization.DisplayMessage ?? (authorization.State ==
                            SpotifyAuthorizationState.ReauthorizationRequired
                                ? "Spotify needs you to reconnect"
                                : "Connect your Spotify account when you are ready"), null);
                    return;
                case SpotifyAuthorizationState.Authorizing:
                    SetState(generation, SpotifyWidgetViewState.Authorizing,
                        "Finish signing in through your browser", null);
                    return;
            }

            var observationSequence = Interlocked.Increment(ref _playbackObservationSequence);
            var playback = await _spotify.GetPlaybackAsync(cancellationToken)
                .ConfigureAwait(false);
            SetState(generation, SpotifyWidgetViewState.Ready,
                playback.IsAvailable ? "Live from Spotify" : "Connected · no active playback",
                playback, observationSequence: observationSequence);
            if (generation == Volatile.Read(ref _activeGeneration) &&
                !cancellationToken.IsCancellationRequested &&
                _navigation.Value.RootRoute == SpotifyRoute.Devices)
                StartPageOperation(operation => LoadDestinationIfNeededAsync(
                    SpotifyRoute.Devices, operation), replaceRunning: false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            ApplyRefreshFailure(generation, exception);
        }
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _viewState = SpotifyWidgetViewState.Authorizing;
            _status = "Opening Spotify sign-in…";
        }
        Invalidate();
        try
        {
            var authorization = await _spotify.ConnectAsync(
                SpotifyScopes, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _authorizationState = authorization.State;
                if (authorization.State == SpotifyAuthorizationState.Connected) AdoptSavedAccountLocked(authorization.CachePartitionId);
            }
            if (authorization.State == SpotifyAuthorizationState.Connected)
                _playlistCache.SetPartition(authorization.CachePartitionId);
            if (authorization.State != SpotifyAuthorizationState.Connected)
            {
                SetState(Volatile.Read(ref _activeGeneration),
                    SpotifyWidgetViewState.Disconnected,
                    authorization.DisplayMessage ?? "Spotify connection was not completed", null);
                return;
            }
            ClearPageCaches();
            if (IsActive)
            {
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                SetState(Volatile.Read(ref _activeGeneration),
                    SpotifyWidgetViewState.Ready,
                    "Connected · reopen the overlay for playback", null);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (SpotifyApplicationException exception)
        {
            SetState(Volatile.Read(ref _activeGeneration),
                exception.Code == "forbidden"
                    ? SpotifyWidgetViewState.PermissionDenied
                    : SpotifyWidgetViewState.Disconnected,
                SpotifyPlaybackPolicy.SafeMessage(
                    exception, "Spotify connection was not completed"), null);
        }
        catch (Exception)
        {
            SetState(Volatile.Read(ref _activeGeneration),
                SpotifyWidgetViewState.Error, "Spotify connection failed", null);
        }
    }

    private async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _spotify.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            ClearPageCaches();
            SetState(Volatile.Read(ref _activeGeneration), SpotifyWidgetViewState.Disconnected,
                "Disconnected from Spotify", null);
        }
        catch (SpotifyApplicationException exception)
        {
            SetCommandStatus(SpotifyPlaybackPolicy.SafeMessage(
                exception, "Spotify could not disconnect"));
        }
    }

    private SpotifyPresentationState CapturePresentationState()
    {
        lock (_gate)
        {
            var navigation = _navigation.Value;
            var presentationPending = _pendingOperation;
            // A status-only response can precede the provider state that makes
            // the opposite toggle available. Keep that control busy/focusable,
            // rather than pairing an optimistic state with stale restrictions.
            // Genuine provider restrictions and command admission stay unchanged.
            var reconciliation = _optimisticReconciliation;
            bool recheckToggle = presentationPending is null &&
                reconciliation?.Operation is SpotifyPlaybackOperation.Play or SpotifyPlaybackOperation.Pause &&
                _playback is { IsAvailable: true } pendingPlayback &&
                (pendingPlayback.IsPlaying ? pendingPlayback.DisallowedActions.Pausing : pendingPlayback.DisallowedActions.Resuming);
            if (recheckToggle && _timeProvider.GetUtcNow() < reconciliation!.ExpiresAt)
                presentationPending = reconciliation.Operation;
            var playlists = new SpotifyDiscoveredPresentation(UI.CollectionGrid(PlaylistsScrollId, _playlists, 280, 82,
                "Spotify playlists", 3).Classes("spotify-page-scroll", "spotify-playlist-grid"));
            SpotifyPlaylistDetailPresentation? detail = null;
            if (_playlistSelection is { } selection && _detailQuery.Selection?.Key == selection.Key)
                detail = new(selection, new(UI.CollectionList(DetailScrollId, _playlistItems, 82,
                    "Spotify playlist tracks").Classes("spotify-page-scroll")));
            var displayedPlayback = _playback;
            if (_requestedVolume is { } requested && displayedPlayback is { DeviceId: { } device, VolumePercent: not null } &&
                requested.Action == SpotifyRouteActionPolicy.VolumeAction(device, _savedAccountPartition))
                displayedPlayback = displayedPlayback with { VolumePercent = requested.Percent };
            var result = SpotifyIndexedQueue.Prepare(new(
                new(++_presentationCaptureSequence, playlists.State.Revision,
                    detail?.Items.State.Revision ?? 0,
                    detail?.Selection.Key.Generation),
                _viewState,
                SpotifyPlaybackPolicy.Project(
                    displayedPlayback, _timeProvider.GetUtcNow().ToUnixTimeMilliseconds()),
                presentationPending,
                _status,
                _refreshWarning,
                _setupViewGeneration,
                _setupBusy,
                navigation,
                _queue.Snapshot,
                playlists,
                detail,
                _devices,
                _localPlayback,
                _localPlaybackBusy,
                _localPlaybackFeedback,
                _pageLoading,
                _pageError,
                new SpotifySearchPresentation(_searchQuery, _searchKind,
                    new(UI.CollectionList(SearchScrollId, _search, 82, "Spotify search results").Classes("spotify-page-scroll")), _suggestionSource), _actionToast.Current),
                _activeGeneration, _indexedQueue, ref _queueQuery, _savedLibrary.Get);
            if (navigation.CollectionReturnFocus is { } returnFocus &&
                ReturnCollectionSource(navigation.Route, returnFocus.Item.CollectionId) is { } returnSource)
                result = result with { CollectionEntry = returnFocus.Resolve(returnFocus.Item.CollectionId, returnSource) };
            if (navigation.Route == SpotifyRoute.LikedSongs)
                result = result with { LikedSongs = new(UI.CollectionList(LikedScrollId, _likedSongs, 82,
                    "Liked Songs").Classes("spotify-page-scroll")) };
            return result with { UpNextTarget = (_upNextLifetime, _indexedQueue.Descriptor.QueryGeneration),
                WaveformInPins = _playerPreferences.WaveformInPins, PlaybackAccount = _savedAccountPartition,
                RecheckTrayToggle = recheckToggle, SavedSong = _playback?.Item is { Uri: not null } current
                ? new(_savedLibrary.Get(current.Uri), _savedBusy.Contains(current.Uri)) : null };
        }
    }

    private bool TryHandleNavigationBack(WidgetActionEvent action)
    {
        var detail = _navigation.Value.Route is SpotifyRoute.PlaylistDetail or SpotifyRoute.LikedSongs;
        if (!_navigation.TryHandleBack(action, action.FocusedElementId)) return false;
        if (detail) FinishPlaylistBack();
        return true;
    }

    private void BackFromPlaylist(string sourceElementId)
    {
        if (_navigation.Value.Route is SpotifyRoute.PlaylistDetail or SpotifyRoute.LikedSongs &&
            _navigation.Back(sourceElementId) == WidgetNavigationResult.Changed) FinishPlaylistBack();
    }

    private void FinishPlaylistBack()
    {
        CancelPageOperation();
        lock (_gate)
        {
            ClearPlaylistSelectionLocked();
            _pageLoading = false; _pageError = null;
        }
        Invalidate();
    }
    private void Navigate(
        SpotifyRoute destination,
        string? sourceFocusId = null,
        string? focusGroupId = null)
    {
        if (destination is not (SpotifyRoute.Search or SpotifyRoute.Queue or SpotifyRoute.Playlists or
                SpotifyRoute.Devices)) return;
        CancelPageOperation();

        lock (_gate)
        {
            ClearPlaylistSelectionLocked();
            _pageError = null;
            _pageLoading = false;
        }
        if (focusGroupId is not null)
            _navigation.NavigateRoot(destination, focusGroupId);
        else if (sourceFocusId is null)
            _navigation.NavigateRoot(destination);
        else
            _navigation.Navigate(destination, sourceFocusId);
    }

    private void NavigateSection(int offset)
    {
        var navigation = _navigation.Value;
        if (!SpotifyRouteActionPolicy.CanSwitchSection(
                navigation.Route, navigation.Depth)) return;
        SpotifyRoute[] sections =
        [
            SpotifyRoute.Devices,
            SpotifyRoute.Search,
            SpotifyRoute.Queue,
            SpotifyRoute.Playlists,
        ];
        var current = Array.IndexOf(sections, navigation.RootRoute);
        if (current < 0) return;
        var destination = sections[
            (current + offset + sections.Length) % sections.Length];
        Navigate(destination,
            focusGroupId: SpotifyRouteActionPolicy.FocusGroupId(destination));
        switch (_navigation.Value.RootRoute)
        {
            case SpotifyRoute.Queue:
                _queue.EnsureLoaded();
                break;
            case SpotifyRoute.Devices:
                StartPageOperation(operation => LoadDestinationIfNeededAsync(
                    SpotifyRoute.Devices, operation));
                break;
        }
    }

    private async Task LoadDestinationIfNeededAsync(
        SpotifyRoute destination,
        WidgetOperationContext operation)
    {
        var shouldLoad = false;
        lock (_gate)
        {
            _pageError = null;
            shouldLoad = destination switch
            {
                SpotifyRoute.Devices => SpotifyRouteActionPolicy.DevicesNeedLoad(
                    _devices, _localPlayback, _devicesCachedAt,
                    _timeProvider.GetUtcNow(), DevicesCacheLifetime),
                _ => false,
            };
            _pageLoading = shouldLoad;
        }
        Invalidate();
        if (shouldLoad) await LoadDestinationAsync(destination, operation)
            .ConfigureAwait(false);
    }

    private Task ReloadCurrentPageAsync(WidgetOperationContext operation)
    {
        var destination = _navigation.Value.RootRoute;
        lock (_gate)
        {
            _pageLoading = true;
            _pageError = null;
        }
        Invalidate();
        return LoadDestinationAsync(destination, operation);
    }

    private async Task LoadDestinationAsync(
        SpotifyRoute destination,
        WidgetOperationContext operation)
    {
        var cancellationToken = operation.CancellationToken;
        try
        {
            switch (destination)
            {
                case SpotifyRoute.Devices:
                    var devicesTask = _spotify.GetDevicesAsync(cancellationToken).AsTask();
                    var localTask = _spotify.GetLocalPlaybackAsync(cancellationToken).AsTask();
                    await Task.WhenAll(devicesTask, localTask).ConfigureAwait(false);
                    if (!operation.IsCurrent) return;
                    lock (_gate)
                    {
                        _devices = devicesTask.Result;
                        _localPlayback = localTask.Result;
                        AdvanceLocalPlaybackSummaryRevisionLocked();
                        if (!_localPlaybackBusy) _localPlaybackFeedback = null;
                        _preferredPlaybackDeviceId = devicesTask.Result.Devices
                            .FirstOrDefault(device => device.IsActive && !device.IsRestricted)
                            ?.DeviceId ?? _preferredPlaybackDeviceId;
                        _devicesCachedAt = _timeProvider.GetUtcNow();
                    }
                    break;
            }
            if (!operation.IsCurrent) return;
            lock (_gate)
            {
                _pageLoading = false;
                _pageError = null;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (SpotifyApplicationException exception)
        {
            if (!operation.IsCurrent) return;
            lock (_gate)
            {
                _pageLoading = false;
                _pageError = PageError(exception);
            }
        }
        catch (Exception)
        {
            if (!operation.IsCurrent) return;
            lock (_gate)
            {
                _pageLoading = false;
                _pageError = "Spotify could not load this page. Try again.";
            }
        }
        if (operation.IsCurrent) Invalidate();
    }


    private void ClearPageCaches()
    {
        lock (_gate) ClearPageCachesLocked();
    }

    private void ClearPageCachesLocked()
    {
        ResetSavedSongsLocked();
        _playlistCache.Clear();
        _searchQuery = string.Empty;
        ++_searchGeneration;
        _search.ReplaceQuery(new(_searchGeneration, _searchQuery, _searchKind));
        ReplaceLibraryQueryLocked();
        ClearPlaylistSelectionLocked();
        _queue.Reset(invalidate: false);
        _queueOccurrences.Reset();
        _devices = null;
        _localPlayback = null;
        AdvanceLocalPlaybackSummaryRevisionLocked();
        _devicesCachedAt = null;
        _preferredPlaybackDeviceId = null;
        _pageLoading = false;
        _localPlaybackBusy = false;
        _localPlaybackOperationGeneration = 0;
        _localPlaybackOperationBaseline = null;
        _localPlaybackFeedback = null;
        _pageError = null;
    }

    private void ClearPlaylistSelectionLocked()
    {
        if (_likedQuery.Open) ResetLikedSongsLocked(open: false);
        _playlistSelection = null;
        ReplaceDetailQueryLocked();
    }


    private async Task SelectDeviceAsync(int index, CancellationToken cancellationToken)
    {
        SpotifyDeviceSummary? device;
        lock (_gate) device = ItemAt(_devices?.Devices, index);
        if (device is null || device.IsRestricted) return;
        try
        {
            if (device.IsLocalHost)
            {
                StartLocalPlaybackOperation(new(
                    SpotifyLocalPlaybackOperation.StartAndTransfer,
                    ContinuePlaying: true));
                return;
            }
            await _spotify.TransferPlaybackAsync(
                device.DeviceId, true, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _preferredPlaybackDeviceId = device.DeviceId;
                _devices = SpotifyPlaybackPolicy.MarkActiveDevice(_devices, device.DeviceId);
                _devicesCachedAt = _timeProvider.GetUtcNow();
                _status = $"Playing on {device.Name}";
            }
            Invalidate();
            await RefreshPlaybackAsync(
                    Volatile.Read(ref _activeGeneration), cancellationToken)
                .ConfigureAwait(false);
            ReconcilePlaybackAfterStart(forceObservation: true);
        }
        catch (SpotifyApplicationException exception)
        {
            SetCommandStatus(SpotifyPlaybackPolicy.SafeMessage(
                exception, "Spotify could not switch devices"));
        }
    }

    private void StartLocalPlaybackOperation(SpotifyLocalPlaybackCommand command)
    {
        const string operationKey = "spotify.local-playback";
        var handle = Operations.RunSingleFlight(
            operationKey,
            async context =>
            {
                await _commandGate.WaitAsync(context.CancellationToken).ConfigureAwait(false);
                try
                {
                    lock (_gate) _playbackSettlementReads = 0;
                    await ControlLocalPlaybackAsync(command, context).ConfigureAwait(false);
                }
                finally { _commandGate.Release(); }
            },
            WidgetOperationLifetime.Active);
        if (!handle.IsAccepted)
            SetCommandStatus("Local Spotify playback is not available right now");
    }

    private async ValueTask ControlLocalPlaybackAsync(
        SpotifyLocalPlaybackCommand command,
        WidgetOperationContext operation)
    {
        var operationGeneration = operation.Generation;
        var commandSucceeded = false;
        lock (_gate)
        {
            if (!operation.IsCurrent) return;
            AdvanceLocalPlaybackSummaryRevisionLocked();
            _localPlaybackOperationGeneration = operationGeneration;
            _localPlaybackOperationBaseline = _localPlayback;
            _localPlaybackBusy = true;
            _localPlaybackFeedback = null;
            _status = command.Operation == SpotifyLocalPlaybackOperation.Stop
                ? "Stopping Spotify playback on this PC…"
                : "Starting Spotify playback on this PC…";
        }
        Invalidate();
        try
        {
            var local = await _spotify.ControlLocalPlaybackAsync(
                command, operation.CancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (!operation.IsCurrent ||
                    _localPlaybackOperationGeneration != operationGeneration) return;
                _localPlayback = local;
                _localPlaybackFeedback = null;
                _pageError = null;
                _status = local.DisplayMessage ?? "Local Spotify playback updated";
                var localDeviceId = _devices?.Devices
                    .FirstOrDefault(device => device.IsLocalHost)?.DeviceId;
                if (command.Operation == SpotifyLocalPlaybackOperation.Stop)
                {
                    if (_preferredPlaybackDeviceId == localDeviceId)
                        _preferredPlaybackDeviceId = null;
                    _devices = SpotifyPlaybackPolicy.MarkActiveDevice(_devices, null);
                }
                else if (localDeviceId is not null)
                {
                    _preferredPlaybackDeviceId = localDeviceId;
                    _devices = SpotifyPlaybackPolicy.MarkActiveDevice(_devices, localDeviceId);
                }
                _devicesCachedAt = _timeProvider.GetUtcNow();
            }
            commandSucceeded = true;
            if (command.Operation == SpotifyLocalPlaybackOperation.StartAndTransfer)
            {
                await RefreshPlaybackAsync(
                        Volatile.Read(ref _activeGeneration),
                        operation.CancellationToken)
                    .ConfigureAwait(false);
                ReconcilePlaybackAfterStart(forceObservation: true);
            }
        }
        catch (SpotifyApplicationException exception)
        {
            lock (_gate)
            {
                if (_localPlaybackOperationGeneration != operationGeneration) return;
                _pageError = null;
                _localPlayback = _localPlaybackOperationBaseline;
                _localPlaybackFeedback = exception.Code switch
                {
                    "platform_unavailable" =>
                        "Return focus to Devices, then try Play here again.",
                    "resource_not_found" =>
                        "Spotify could not activate this playback device.",
                    _ => SpotifyPlaybackPolicy.SafeMessage(
                        exception, "Local Spotify playback could not be updated"),
                };
                _status = _localPlaybackFeedback;
            }
            _runtimeDiagnostics.Record(
                "local-playback-widget", exception.Code, operationGeneration,
                Math.Max(0, Volatile.Read(ref _activeGeneration)));
        }
        catch (OperationCanceledException)
            when (operation.CancellationToken.IsCancellationRequested &&
                  commandSucceeded)
        {
            // The device transfer already succeeded. Lifecycle cancellation of
            // its follow-up observation must not roll back that accepted state.
        }
        catch (OperationCanceledException)
            when (operation.CancellationToken.IsCancellationRequested)
        {
            lock (_gate)
                if (_localPlaybackOperationGeneration == operationGeneration)
                {
                    _localPlayback = _localPlaybackOperationBaseline;
                    _localPlaybackFeedback = null;
                    _status = "Local Spotify playback canceled";
                }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            lock (_gate)
            {
                if (_localPlaybackOperationGeneration != operationGeneration) return;
                _pageError = null;
                _localPlayback = _localPlaybackOperationBaseline;
                _localPlaybackFeedback =
                    "Local Spotify playback could not be updated";
                _status = _localPlaybackFeedback;
            }
            _runtimeDiagnostics.Record(
                "local-playback-widget", SpotifyRuntimeDiagnostics.Code(exception),
                operationGeneration,
                Math.Max(0, Volatile.Read(ref _activeGeneration)));
        }
        finally
        {
            var publish = false;
            lock (_gate)
            {
                if (_localPlaybackOperationGeneration == operationGeneration)
                {
                    _localPlaybackOperationGeneration = 0;
                    _localPlaybackOperationBaseline = null;
                    _localPlaybackBusy = false;
                    publish = true;
                }
            }
            if (publish) Invalidate();
        }
    }

    private async ValueTask HandleIndexedQueueActionAsync(SpotifyQueueQuery query, SpotifyMediaCollectionItem item,
        WidgetActionEvent action, CancellationToken cancellationToken)
    {
        if (action.ActionId is "spotify.library.save" or "spotify.library.remove")
        {
            lock (_gate) if (_activeGeneration != query.Generation || _navigation.Value.Route != SpotifyRoute.Queue ||
                !_queue.Snapshot.Items.SequenceEqual(query.Items)) return;
            await ChangeSavedSongAsync(item.Value.Uri, action.ActionId == "spotify.library.save", cancellationToken); return;
        }
        if (action.ActionId != "spotify.queue.play." + item.Key.Value || !item.Value.IsPlayable) return;
        // Recheck inside command serialization, then execute the captured exact
        // occurrence and suffix. Never reinterpret an index in the current queue.
        await RunCommandOperationAsync(async token =>
        {
            int index;
            lock (_gate)
            {
                if (LifecycleState != WidgetLifecycleState.Interactive || _activeGeneration != query.Generation ||
                    _navigation.Value.Route != SpotifyRoute.Queue || !_queue.Snapshot.Items.SequenceEqual(query.Items)) return;
                index = query.Items.ToList().FindIndex(candidate => candidate.Key == item.Key);
                if (index < 0) return;
            }
            await PlayQueueOccurrenceAsync(query.Items, index, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task PlayUpNextItemAsync(string actionId, CancellationToken cancellationToken)
    {
        IReadOnlyList<SpotifyMediaCollectionItem> items;
        int index = 0;
        lock (_gate)
        {
            if (!IsUpNextPinnedLayoutDemanded() || _viewState != SpotifyWidgetViewState.Ready ||
                _playback is not { IsAvailable: true, Item: not null }) return;
            // A refresh may have completed since the last render. Check current
            // membership as well as the SDK's ordered occurrence generation.
            // A metadata-only refresh keeps this generation and remains valid.
            items = _queue.Snapshot.Items;
            if (_queueQuery is not { } query || query.Generation != _activeGeneration ||
                !query.Items.Select(item => item.Key).SequenceEqual(items.Select(item => item.Key))) return;
            var target = (_upNextLifetime, _indexedQueue.Descriptor.QueryGeneration);
            var limit = Math.Min(items.Count, SpotifyPresentation.PinnedUpNextMaximumItems);
            while (index < limit && actionId != SpotifyPresentation.UpNextAction(target, items[index].Key)) ++index;
            if (index == limit || !items[index].Value.IsPlayable) return;
        }
        await PlayQueueOccurrenceAsync(items, index, cancellationToken).ConfigureAwait(false);
    }

    private async Task PlayQueueOccurrenceAsync(IReadOnlyList<SpotifyMediaCollectionItem> items, int index,
        CancellationToken cancellationToken)
    {
        var key = items[index].Key;
        _queue.SelectAnchor(key, invalidate: false);
        if (index == 0)
        {
            await PlayNextQueuedTrackAsync(items[index].Value.Uri, new(SpotifyPlaybackOperation.Next), cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        // The API cannot seek to a queued occurrence. Preserve the bounded
        // cached suffix, including duplicates, without guessing its context.
        var uris = items.Skip(index).Where(candidate => candidate.Value.IsPlayable)
            .Take(SpotifyApplicationContract.MaximumQueueItems)
            .Select(candidate => candidate.Value.Uri).ToArray();
        await StartPlaybackAsync(new(null, uris, DeviceId: PlaybackDeviceId()),
            "Playing from here · using the loaded queue", cancellationToken).ConfigureAwait(false);
    }

    private async Task PlayNextQueuedTrackAsync(string uri, SpotifyPlaybackCommand command, CancellationToken cancellationToken)
    {
        await _spotify.ControlPlaybackAsync(command, cancellationToken).ConfigureAwait(false);
        var refreshed = await RefreshPlaybackAsync(Volatile.Read(ref _activeGeneration),
            cancellationToken, refreshDemandedQueueOnPlaybackChange: false).ConfigureAwait(false);
        if (refreshed) InvalidateQueueCollection();
        ReconcilePlaybackAfterStart(uri);
    }

    private async Task PlayPlaylistAsync(CancellationToken cancellationToken)
    {
        SpotifyPlaylistSummary? playlist;
        lock (_gate) playlist = _playlistSelection?.Playlist;
        if (playlist is null) return;
        await StartPlaybackAsync(new(playlist.Uri, null,
                DeviceId: PlaybackDeviceId()),
            $"Playing {playlist.Name}", cancellationToken).ConfigureAwait(false);
    }


    private async Task StartPlaybackAsync(
        StartSpotifyPlaybackRequest request,
        string successStatus,
        CancellationToken cancellationToken)
    {
        try
        {
            await _spotify.StartPlaybackAsync(request, cancellationToken)
                .ConfigureAwait(false);
            SetCommandStatus(successStatus);
            var refreshed = await RefreshPlaybackAsync(Volatile.Read(ref _activeGeneration), cancellationToken,
                refreshDemandedQueueOnPlaybackChange: false).ConfigureAwait(false);
            if (refreshed) InvalidateQueueCollection();
            ReconcilePlaybackAfterStart(request.OffsetUri ?? request.ItemUris?.FirstOrDefault());
        }
        catch (SpotifyApplicationException exception)
        {
            SetCommandStatus(exception.Code == "resource_not_found"
                ? "No active Spotify device. Open Devices and choose where to play."
                : SpotifyPlaybackPolicy.SafeMessage(
                    exception, "Spotify could not start playback"));
        }
    }

    private string? PlaybackDeviceId()
    {
        lock (_gate) return _preferredPlaybackDeviceId;
    }

    private static T? ItemAt<T>(IReadOnlyList<T>? items, int index) where T : class =>
        items is not null && index >= 0 && index < items.Count ? items[index] : null;

    private static string PageError(SpotifyApplicationException exception) => exception.Code switch
    {
        "forbidden" =>
            "Spotify did not allow this action for the current account.",
        "authorization_scope_required" =>
            "Reconnect Spotify to grant the scope required for this page.",
        "premium_required" =>
            "Spotify Premium is required for playback and device transfer.",
        _ => SpotifyPlaybackPolicy.SafeMessage(
            exception, "Spotify could not load this page. Try again."),
    };

    private static WidgetResourceError SpotifyResourceError(Exception exception) => new(
        "spotify_page_error",
        exception is SpotifyApplicationException capability
            ? PageError(capability)
            : "Spotify could not load this page. Try again.");

    protected override async ValueTask<TrayActionResult> OnTrayActionAsync(TrayActionOffer offer, CancellationToken token)
    {
        if (offer.Id is not ("play-pause" or "next" or "previous")) return default;
        var started = Stopwatch.GetTimestamp();
        await _commandGate.WaitAsync(token).ConfigureAwait(false);
        try { return await ExecuteTrayCommandAsync(offer, token, started).ConfigureAwait(false); }
        finally { _commandGate.Release(); }
    }

    private async Task<TrayActionResult> ExecuteTrayCommandAsync(TrayActionOffer offer, CancellationToken token, long started)
    {
        // The SDK checked the exact displayed offer. TrayOnly controls where
        // it is shown, not the account/device identity checked on each read.
        if (offer is { Id: "play-pause", TrayOnly: true }) offer = offer with { TrayOnly = false };
        // The background worker does not poll. Read the active device on demand and bind the write to it.
        string? account;
        long generation;
        lock (_gate)
        {
            account = _savedAccountPartition;
            generation = _activeGeneration;
            if (_viewState != SpotifyWidgetViewState.Ready || _pendingOperation is not null) return default;
        }
        SpotifyPlaybackSummary now;
        SpotifyPlaybackSummary? beforeWrite;
        long reading;
        SpotifyPlaybackCommand? command;
        await _refreshGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var sequence = Interlocked.Increment(ref _playbackObservationSequence);
            reading = Stopwatch.GetTimestamp();
            now = await _spotify.GetPlaybackAsync(token).ConfigureAwait(false);
            lock (_gate)
                if (generation != _activeGeneration || account != _savedAccountPartition) return default;
            var operation = offer.Id switch
            {
                "next" => SpotifyPlaybackOperation.Next,
                "previous" => SpotifyPlaybackOperation.Previous,
                _ => SpotifyPlaybackPolicy.ResolveToggle(now),
            };
            command = SpotifyPlaybackPolicy.BuildCommand(now, operation, null);
            if (command is null || SpotifyPlaybackPolicy.TrayOffer(now, offer.Id, account) != offer)
            {
                SetState(generation, SpotifyWidgetViewState.Ready,
                    now.IsAvailable ? "Live from Spotify" : "Connected · no active playback", now, true, sequence);
                return TrayActionResult.Unavailable("Spotify playback changed. Try again with the current device.");
            }
        }
        finally { _refreshGate.Release(); }
        lock (_gate)
        {
            if (generation != _activeGeneration || _viewState != SpotifyWidgetViewState.Ready || _pendingOperation is not null ||
                SpotifyPlaybackPolicy.TrayOffer(_playback, offer.Id, _savedAccountPartition) != offer) return default;
            beforeWrite = _playback;
        }
        var writing = Stopwatch.GetTimestamp();
        try
        {
            await _spotify.ControlPlaybackAsync(command with { DeviceId = now.DeviceId, ExpectedAccount = account }, token).ConfigureAwait(false);
        }
        catch (SpotifyApplicationException error) when (error.Code is "account_changed" or "resource_not_found")
        {
            await RefreshCoreAsync(generation, token, loading: false).ConfigureAwait(false);
            return TrayActionResult.Unavailable("Spotify playback changed. Try again with the current device.");
        }
        var acceptedAt = Stopwatch.GetTimestamp();
        // Connect acknowledges transport writes without a representation. Reading
        // again immediately can return the old state. Use the same observation
        // boundary as the player. The next click still checks the live device.
        if (command.Operation is SpotifyPlaybackOperation.Play or SpotifyPlaybackOperation.Pause)
        {
            bool changedTrack;
            lock (_gate)
            {
                if (generation != _activeGeneration || account != _savedAccountPartition ||
                    _viewState != SpotifyWidgetViewState.Ready || _playback?.DeviceId != now.DeviceId ||
                    _pendingOperation != null) return TrayActionResult.Success;
                // If another observation arrived during the write, preserve
                // its track, volume and other independent device fields.
                var latest = _playback is { IsAvailable: true } update && !ReferenceEquals(update, beforeWrite) ? update : now;
                var accepted = SpotifyPlaybackPolicy.ApplyOptimistic(latest, command, _timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
                changedTrack = PlaybackQueueIdentity(_playback) != PlaybackQueueIdentity(accepted);
                _playback = accepted;
                _optimisticReconciliation = new(++_playbackOperationSequence, command.Operation, accepted,
                    Volatile.Read(ref _playbackObservationSequence), _timeProvider.GetUtcNow() + OptimisticReconciliationLifetime);
                _status = "Updated in Spotify";
                _refreshWarning = null;
                _consecutiveRefreshFailures = 0;
            }
            ObservePlaybackEffects();
            Invalidate();
            if (changedTrack && IsActive) { ObserveSavedSong(); InvalidateQueueCollection(); }
        }
        else await RefreshPlaybackAsync(generation, token).ConfigureAwait(false);
        // Use the existing bounded, metadata-free diagnostics only for slow
        // commands. Keep filesystem work out of the preflight and control path.
        if (ElapsedMilliseconds(started) >= 500)
        {
            RecordStage("admission", started, reading);
            RecordStage("read", reading, writing);
            RecordStage("write", writing, acceptedAt);
            RecordStage("settle", acceptedAt, Stopwatch.GetTimestamp());
        }
        return TrayActionResult.Success;

        void RecordStage(string code, long from, long to) =>
            _runtimeDiagnostics.Record("tray-control", code, elapsedMilliseconds:
                (long)Stopwatch.GetElapsedTime(from, to).TotalMilliseconds);
    }

    private void ChangeVolume(WidgetActionEvent action, int percent)
    {
        lock (_gate)
        {
            if (_playback is not { DeviceId: { } device, VolumePercent: not null } ||
                action.ActionId != SpotifyRouteActionPolicy.VolumeAction(device, _savedAccountPartition)) return;
        }

        // Coalesce thumb drags before admission. Once sent, let each write finish
        // under the shared transport gate so an older request cannot win late.
        Operations.RunLatest("spotify.volume", async context =>
        {
            lock (_gate)
            {
                if (!context.IsCurrent) return;
                _requestedVolume = (action.ActionId, percent);
            }
            Invalidate();
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(140), context.CancellationToken).ConfigureAwait(false);
                await _commandGate.WaitAsync(context.CancellationToken).ConfigureAwait(false);
                try
                {
                    if (context.IsCurrent)
                        await ExecuteAsync(SpotifyPlaybackOperation.SetVolume, percent, action, ActiveCancellationToken).ConfigureAwait(false);
                }
                finally { _commandGate.Release(); }
            }
            finally
            {
                if (context.IsCurrent)
                {
                    lock (_gate) if (context.IsCurrent) _requestedVolume = null;
                    Invalidate();
                }
            }
        }, WidgetOperationLifetime.Active);
    }

    private async Task ExecuteAsync(
        SpotifyPlaybackOperation operation,
        long? requestedValue,
        WidgetActionEvent action,
        CancellationToken cancellationToken)
    {
        SpotifyPlaybackSummary? before;
        SpotifyPlaybackCommand? command;
        long operationSequence;
        lock (_gate)
        {
            before = _playback;
            if (operation == SpotifyPlaybackOperation.SetVolume &&
                (before?.DeviceId is not { } device || action.ActionId != SpotifyRouteActionPolicy.VolumeAction(device, _savedAccountPartition))) return;
            command = SpotifyPlaybackPolicy.BuildCommand(
                before, operation, requestedValue);
            if (command is null || _pendingOperation is not null)
            {
                _status = "That Spotify control is not available";
                Invalidate();
                return;
            }
            if (operation == SpotifyPlaybackOperation.SetVolume && !before!.LocalVolume)
                command = command with { ExpectedAccount = _savedAccountPartition };
            _optimisticReconciliation = null;
            operationSequence = ++_playbackOperationSequence;
            _pendingOperation = operation;
            _pendingRollbackPlayback = before;
            _pendingOperationSequence = operationSequence;
            _playback = SpotifyPlaybackPolicy.ApplyOptimistic(
                before!, command, _timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
            _status = SpotifyPlaybackPolicy.OperationStatus(operation);
        }
        Invalidate();
        try
        {
            await _spotify.ControlPlaybackAsync(command, cancellationToken)
                .ConfigureAwait(false);
            lock (_gate)
            {
                if (_pendingOperation != operation ||
                    _pendingOperationSequence != operationSequence) return;
                _pendingOperation = null;
                _pendingRollbackPlayback = null;
                _pendingOperationSequence = 0;
                if (SpotifyPlaybackPolicy.HasOptimisticPresentation(operation) &&
                    _playback is { IsAvailable: true } projectedPlayback)
                {
                    _optimisticReconciliation = new(
                        operationSequence,
                        operation,
                        projectedPlayback,
                        Volatile.Read(ref _playbackObservationSequence),
                        _timeProvider.GetUtcNow() + OptimisticReconciliationLifetime);
                }
                _status = "Updated in Spotify";
            }
            Invalidate();

            // The Web API acknowledges all transport controls without a
            // playback representation. Retain only accepted optimistic field
            // projections until adaptive polling obtains Spotify's next
            // authoritative observation; the immediate player read can still
            // report the pre-command state and otherwise makes every surface
            // briefly revert the shared field. Next/Previous do not project a
            // track, so their immediate read remains responsible for queue
            // reconciliation.
            if (SpotifyPlaybackPolicy.HasOptimisticPresentation(operation))
                return;

            var refreshQueueAfterPlayback = operation is SpotifyPlaybackOperation.Next or
                SpotifyPlaybackOperation.Previous;
            var playbackRefreshed = await RefreshPlaybackAsync(
                    Volatile.Read(ref _activeGeneration), cancellationToken,
                    refreshDemandedQueueOnPlaybackChange: !refreshQueueAfterPlayback)
                .ConfigureAwait(false);
            if (refreshQueueAfterPlayback && playbackRefreshed)
                InvalidateQueueCollection();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RestoreOptimistic(operationSequence);
        }
        catch (SpotifyApplicationException exception)
        {
            RecordActionDiagnostic(action, "playback-provider", PlaybackFailureCode(exception));
            RestoreOptimistic(operationSequence, SpotifyPlaybackPolicy.SafeMessage(exception,
                exception.Code == "forbidden"
                    ? "Spotify did not allow playback control"
                    : "Spotify rejected that control"));
        }
        catch (Exception exception)
        {
            RecordActionDiagnostic(action, "playback-provider", PlaybackFailureCode(exception));
            RestoreOptimistic(operationSequence);
            throw;
        }
    }

    private void RestoreOptimistic(
        long operationSequence,
        string? status = null)
    {
        lock (_gate)
        {
            if (_pendingOperationSequence != operationSequence) return;
            // Observations can arrive while the command is awaiting its response.
            // Roll back to the latest provider value, not the pre-command snapshot.
            _playback = _pendingRollbackPlayback;
            _pendingRollbackPlayback = null;
            _pendingOperation = null;
            _pendingOperationSequence = 0;
            _optimisticReconciliation = null;
            if (status is not null) _status = status;
        }
        Invalidate();
    }

    private static string PlaybackFailureCode(Exception exception)
    {
        var code = SpotifyRuntimeDiagnostics.Code(exception);
        return code.Length <= 56 ? "failed-" + code : "failed";
    }

    private void SetState(
        long generation,
        SpotifyWidgetViewState state,
        string status,
        SpotifyPlaybackSummary? playback,
        bool refreshDemandedQueueOnPlaybackChange = false,
        long observationSequence = 0)
    {
        if (generation != Volatile.Read(ref _activeGeneration)) return;
        bool playbackIdentityChanged;
        bool becameReady;
        lock (_gate)
        {
            becameReady = _viewState != SpotifyWidgetViewState.Ready && state == SpotifyWidgetViewState.Ready;
            var admittedPlayback = AdmitPlaybackObservationLocked(
                playback, observationSequence);
            playbackIdentityChanged = refreshDemandedQueueOnPlaybackChange &&
                PlaybackQueueIdentity(_playback) != PlaybackQueueIdentity(admittedPlayback);
            _viewState = state;
            _status = status;
            _playback = admittedPlayback;
            _refreshWarning = null;
            _consecutiveRefreshFailures = 0;
            if (state != SpotifyWidgetViewState.Ready || playback is null)
                ClearOptimisticReconciliationLocked();
        }
        Invalidate();
        ObserveSavedSong();
        ObservePlaybackEffects();
        if (playbackIdentityChanged) InvalidateQueueCollection();
        else if (becameReady) EnsureDemandedQueueLoaded();
    }

    private static (bool Available, string? Uri) PlaybackQueueIdentity(
        SpotifyPlaybackSummary? playback) =>
        playback is { IsAvailable: true }
            ? (true, playback.Item?.Uri)
            : (false, null);

    private SpotifyPlaybackSummary? AdmitPlaybackObservationLocked(
        SpotifyPlaybackSummary? observed,
        long observationSequence)
    {
        if (_spotify is ISpotifyLocalTransport transport &&
            transport.GetLocalTransport() is { } local)
            observed = local.Playback;
        if (_pendingOperation is { } pendingOperation)
        {
            _pendingRollbackPlayback = observed;
            return SpotifyPlaybackPolicy.MergeOptimisticPresentation(
                _playback, observed, pendingOperation);
        }

        var reconciliation = _optimisticReconciliation;
        if (reconciliation is null || observed is null) return observed;

        var now = _timeProvider.GetUtcNow();
        if (now >= reconciliation.ExpiresAt ||
            observationSequence > reconciliation.ObservationBoundary ||
            SpotifyPlaybackPolicy.MatchesOptimisticPresentation(observed, reconciliation))
        {
            _optimisticReconciliation = null;
            return observed;
        }

        // This request began before the status-only command response and did
        // not yet reflect the accepted field. Preserve only that owned field;
        // all independent observation data is admitted immediately.
        return SpotifyPlaybackPolicy.MergeOptimisticPresentation(
            reconciliation.ProjectedPlayback, observed, reconciliation.Operation);
    }

    private void ClearOptimisticReconciliationLocked()
    {
        _optimisticReconciliation = null;
    }

    private void OnLocalTransportChanged(object? sender, EventArgs args)
    {
        if (!IsActive)
        {
            lock (_gate) { if (!_observingLocalTransport || _authorizationState != SpotifyAuthorizationState.Connected) return; }
            ObservePlaybackEffects();
            return;
        }
        bool refreshQueue = false;
        bool localAvailable;
        lock (_gate)
        {
            if (!_observingLocalTransport || _authorizationState != SpotifyAuthorizationState.Connected ||
                _spotify is not ISpotifyLocalTransport transport) return;
            var local = transport.GetLocalTransport();
            localAvailable = local is not null;
            if (local is not null)
            {
                refreshQueue = PlaybackQueueIdentity(_playback) != PlaybackQueueIdentity(local.Playback) &&
                    _pendingOperation is not (SpotifyPlaybackOperation.Next or SpotifyPlaybackOperation.Previous);
                _playback = local.Playback;
                if (_pendingOperation is not null) _pendingRollbackPlayback = local.Playback;
                _viewState = SpotifyWidgetViewState.Ready;
                _status = "Live from this PC";
                _refreshWarning = null;
                _consecutiveRefreshFailures = 0;
                ClearOptimisticReconciliationLocked();
            }
        }
        // Losing the local source must not wait out an old paused/idle delay.
        if (!localAvailable) Interlocked.Exchange(ref _immediatePlaybackRead, 1);
        if (_pollWake.CurrentCount == 0)
            try { _pollWake.Release(); } catch (SemaphoreFullException) { }
        Invalidate();
        ObserveSavedSong();
        ObservePlaybackEffects();
        if (refreshQueue && IsActive) InvalidateQueueCollection();
    }

    private void ApplyRefreshFailure(long generation, Exception exception)
    {
        var failure = SpotifyRefreshFailurePolicy.Classify(exception);
        var invalidate = false;
        lock (_gate)
        {
            if (generation != Volatile.Read(ref _activeGeneration)) return;
            if (failure.Disposition == SpotifyRefreshFailureDisposition.Transient &&
                _viewState == SpotifyWidgetViewState.Ready)
            {
                _consecutiveRefreshFailures = Math.Min(
                    SpotifyRefreshFailurePolicy.MaximumTrackedFailures,
                    _consecutiveRefreshFailures + 1);
                _refreshWarning = SpotifyRefreshFailurePolicy.CreateWarning(
                    failure, _consecutiveRefreshFailures);
                _status = _refreshWarning.Status;
                invalidate = true;
            }
            else
            {
                _consecutiveRefreshFailures = 0;
                _refreshWarning = null;
                _viewState = failure.FallbackState;
                _status = failure.Status;
                _playback = null;
                ClearOptimisticReconciliationLocked();
                if (failure.Disposition != SpotifyRefreshFailureDisposition.Transient)
                {
                    ClearPageCachesLocked();
                    if (failure.Disposition ==
                        SpotifyRefreshFailureDisposition.AuthorizationRequired)
                        _authorizationState =
                            SpotifyAuthorizationState.ReauthorizationRequired;
                }
                invalidate = true;
            }
        }
        if (invalidate) { ObservePlaybackEffects(); Invalidate(); }
    }

    private void SetCommandStatus(string status)
    {
        lock (_gate) _status = status;
        Invalidate();
    }


    private readonly WidgetDiscoveredCollection<SpotifySearchQuery, SpotifySearchCollectionItem> _search;
    private string _searchQuery = string.Empty;
    private SpotifySearchKind _searchKind = SpotifySearchKind.Track;
    private long _searchGeneration;


    private ValueTask<bool> TryHandleSearchActionAsync(WidgetActionEvent action,
        CancellationToken cancellationToken)
    {
        if (action.ActionId is not ("spotify.search.query" or "spotify.search.clear") && !action.ActionId.StartsWith("spotify.search.type.", StringComparison.Ordinal) && !action.ActionId.StartsWith("spotify.search.play.", StringComparison.Ordinal)) return ValueTask.FromResult(false);
        if (_navigation.Value.Route != SpotifyRoute.Search) return ValueTask.FromResult(true);
        lock (_gate) if (_viewState != SpotifyWidgetViewState.Ready) return ValueTask.FromResult(true);
        if (action.ActionId == "spotify.search.query" && action.CommittedText is { } text)
        {
            var query = text.Trim();
            if (query.Length > ProtocolConstants.MaximumTextEntryLength || query.Any(char.IsControl)) return ValueTask.FromResult(true);
            ResetSearch(query, null);
        }
        else if (action.ActionId == "spotify.search.clear") ResetSearch(string.Empty, null);
        else if (action.ActionId.StartsWith("spotify.search.type.", StringComparison.Ordinal) &&
            Enum.TryParse<SpotifySearchKind>(action.ActionId["spotify.search.type.".Length..], out var kind) &&
            Enum.IsDefined(kind))
        {
            lock (_gate) if (kind == _searchKind) return ValueTask.FromResult(true);
            ResetSearch(null, kind);
        }
        // Row playback and queue additions use captured indexed callbacks.
        return ValueTask.FromResult(true);
    }

    private void ResetSearch(string? query, SpotifySearchKind? kind)
    {
        lock (_gate)
        {
            if (query is not null)
            {
                _searchQuery = query;
                if (query.Length > 0)
                {
                    _recentSearches.RemoveAll(item => string.Equals(item, query, StringComparison.OrdinalIgnoreCase));
                    _recentSearches.Insert(0, query);
                    if (_recentSearches.Count > 20) _recentSearches.RemoveAt(20);
                    RefreshSuggestionCatalogLocked();
                }
            }
            if (kind is { } value) _searchKind = value;
            ++_searchGeneration;
            _search.ReplaceQuery(new(_searchGeneration, _searchQuery, _searchKind));

        }
        Invalidate();
    }

    private void ReconcilePlaybackAfterStart(string? expectedUri = null, bool forceObservation = false)
    {
        lock (_gate)
        {
            _expectedPlaybackUri = expectedUri;
            _playbackSettlementReads = !forceObservation && _playback is { IsAvailable: true, IsPlaying: true } &&
                (expectedUri is null || _playback.Item?.Uri == expectedUri) ? 0 : 3;
        }
        if (_pollWake.CurrentCount == 0)
            try { _pollWake.Release(); } catch (SemaphoreFullException) { }
    }

    private static ValueTask<bool> TryHandleQueueAdditionAsync(WidgetActionEvent action, CancellationToken cancellationToken) =>
        ValueTask.FromResult(action.ActionId.StartsWith("spotify.search.enqueue.", StringComparison.Ordinal) ||
            action.ActionId.StartsWith("spotify.playlist.enqueue.", StringComparison.Ordinal));

    private void ShowActionToast(string title, string message, ToastTone tone)
    {
        _actionToast.Show(UI.Toast(title, message, tone, "spotify.action-toast"));
    }

    private ValueTask HandleDiscoveredPlaylistActionAsync(SpotifyLibraryQuery query, SpotifyPlaylistCollectionItem item,
        WidgetActionEvent action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (action.ActionId == "spotify.playlist.open." + item.Key.Value) OpenDiscoveredPlaylist(query, item, action);
        return ValueTask.CompletedTask;
    }

    private async ValueTask HandleDiscoveredDetailActionAsync(SpotifyDetailQuery query, SpotifyMediaCollectionItem item,
        WidgetActionEvent action, CancellationToken token)
    {
        if (action.ActionId is "spotify.library.save" or "spotify.library.remove")
        {
            lock (_gate) if (!CurrentDetail(query)) return;
            await ChangeSavedSongAsync(item.Value.Uri, action.ActionId == "spotify.library.save", token); return;
        }
        if (!item.Value.IsPlayable) return;
        if (action.ActionId == "spotify.playlist.enqueue." + item.Key.Value)
            await AddCapturedToQueueAsync(item.Value.Uri, () => CurrentDetail(query), token).ConfigureAwait(false);
        else if (action.ActionId == "spotify.playlist.track." + item.Key.Value && query.Selection is { } selected)
            await RunCommandOperationAsync(async cancellation =>
            {
                lock (_gate) if (!CurrentDetail(query)) return;
                await StartPlaybackAsync(new(selected.Playlist.Uri, null, DeviceId: PlaybackDeviceId(), OffsetUri: item.Value.Uri),
                    "Playing " + item.Value.Title, cancellation).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
    }

    private async ValueTask HandleDiscoveredSearchActionAsync(SpotifySearchQuery query, SpotifySearchCollectionItem item,
        WidgetActionEvent action, CancellationToken token)
    {
        if (action.ActionId is "spotify.library.save" or "spotify.library.remove")
        {
            lock (_gate) if (!CurrentSearch(query)) return;
            await ChangeSavedSongAsync(item.Value.Uri, action.ActionId == "spotify.library.save", token); return;
        }
        if (!item.Value.IsPlayable) return;
        if (action.ActionId == "spotify.search.enqueue." + item.Key.Value && item.Value.Kind == SpotifySearchKind.Track)
            await AddCapturedToQueueAsync(item.Value.Uri, () => CurrentSearch(query), token).ConfigureAwait(false);
        else if (action.ActionId == "spotify.search.play." + item.Key.Value ||
            item.Value.Kind == SpotifySearchKind.Track && action.ActionId == "spotify.search.replace." + item.Key.Value)
            await RunCommandOperationAsync(cancellation => PlaySearchResultAsync(query, item.Value,
                replaceQueue: action.ActionId == "spotify.search.replace." + item.Key.Value, cancellation), token).ConfigureAwait(false);
    }

    private void PublishDetailMetadata(SpotifyDetailQuery query, SpotifyPlaylistSummary metadata, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(query, _detailQuery) || _playlistSelection?.Key != query.Selection?.Key)
                throw new OperationCanceledException(token);
            _playlistSelection = query.Selection! with { Playlist = metadata };
        }
    }

    // Called under _gate immediately after command admission, before external effects.
    private bool CurrentDetail(SpotifyDetailQuery query) => IsActive && _viewState == SpotifyWidgetViewState.Ready &&
        _navigation.Value.Route == SpotifyRoute.PlaylistDetail && ReferenceEquals(query, _detailQuery) && _playlistSelection?.Key == query.Selection?.Key;
    private bool CurrentSearch(SpotifySearchQuery query) => IsActive && _viewState == SpotifyWidgetViewState.Ready &&
        _navigation.Value.Route == SpotifyRoute.Search && query.Generation == _searchGeneration;

    private async Task AddCapturedToQueueAsync(string uri, Func<bool> current, CancellationToken cancellationToken) =>
        await RunCommandOperationAsync(async token =>
        {
            lock (_gate) if (!current()) return;
            try
            {
                await _spotify.AddToQueueAsync(uri, PlaybackDeviceId(), token).ConfigureAwait(false);
                InvalidateQueueCollection();
                ShowActionToast("Added to queue", "Your track is in Spotify’s queue.", ToastTone.Success);
            }
            catch (SpotifyApplicationException exception)
            {
                ShowActionToast("Could not add to queue", SpotifyPlaybackPolicy.SafeMessage(
                    exception, "Check Spotify’s queue before trying again."), ToastTone.Warning);
            }
        }, cancellationToken).ConfigureAwait(false);

    private void OpenDiscoveredPlaylist(SpotifyLibraryQuery query, SpotifyPlaylistCollectionItem item, WidgetActionEvent action)
    {
        lock (_gate)
        {
            if (!IsActive || _viewState != SpotifyWidgetViewState.Ready || _navigation.Value.Route != SpotifyRoute.Playlists ||
                query.Generation != _libraryGeneration) return;
            _pageError = null;
            _playlistSelection = new(new(item.Value.PlaylistId, checked(++_playlistSelectionGeneration)), item.Value);
            ReplaceDetailQueryLocked();
        }
        if (_navigation.PushFromCollectionAction(SpotifyRoute.PlaylistDetail, action, _playlists.Descriptor) != WidgetNavigationResult.Changed)
            lock (_gate) ClearPlaylistSelectionLocked();
    }

    private void ReplaceDetailQueryLocked()
    {
        _detailQuery = new(_playlistSelection, _playlistSelection is { } selection
            ? new(_spotify, selection.Key, _playlistCache) : null);
        _playlistItems.ReplaceQuery(_detailQuery);
    }

    private void ReplaceLibraryQueryLocked()
    {
        _playlists.ReplaceQuery(new(checked(++_libraryGeneration)));
    }

    private IndexedCollectionDescriptor? ReturnCollectionSource(SpotifyRoute route, string collectionId) =>
        (route, collectionId) switch
        {
            (SpotifyRoute.LikedSongs, LikedScrollId) => _likedSongs.Descriptor,
            (SpotifyRoute.Playlists, PlaylistsScrollId) => _playlists.Descriptor,
            (SpotifyRoute.PlaylistDetail, DetailScrollId) => _playlistItems.Descriptor,
            (SpotifyRoute.Search, SearchScrollId) => _search.Descriptor,
            (SpotifyRoute.Queue, "spotify.queue.scroll") => _indexedQueue.Descriptor,
            _ => null,
        };

    private void BackFromSetup(string sourceElementId)
    {
        if (_navigation.Back(sourceElementId) != WidgetNavigationResult.Changed) return;
        Invalidate();
    }

}
