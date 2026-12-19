using WidgetRail.WidgetProtocol;
using WidgetRail.Samples.Integrations;
using WidgetRail.WidgetSdk;
using System.Text;

namespace WidgetRail.Samples.PlayniteLibrary;

/// <summary>
/// Controller-first Playnite library with installed Home and all-game Browse. The trusted provider owns
/// discovery and launch authority. Home and Browse use frozen indexed queries with demanded SDK rows and captured game actions.
/// </summary>
public sealed partial class PlayniteLibraryWidget : Widget
{
    public const int PageSize = 16;
    internal const int BrowsePageSize = 30;
    internal const int BrowsePaginationThreshold = 4;
    public const int MaximumRetainedItems = 192;
    // Candidate-only diagnostic opt-in; paging behavior is identical in every build.
    private static bool CursorTestMode => Environment.GetEnvironmentVariable("WRAIL_CURSOR_TEST") == "1";
    internal const int MaximumRetainedLaunchStates = 32;
    internal const int MaximumKnownSourcesForCollections =
        PlayniteLibraryPrivateState.MaximumProvenSources;
    private static readonly WidgetAppLibraryQuery InstalledGames = new(
        InstalledOnly: true,
        Kind: WidgetAppLibraryKind.Game,
        Sort: WidgetAppLibrarySortOrder.DisplayName);
    private static readonly WidgetAppLibraryQuery BrowseGames = InstalledGames with { InstalledOnly = false };
    private readonly object _gate = new();
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly IPlayniteLibraryApplicationService _application;
    private readonly WidgetTimedMutation _actionFeedbackExpiry;
    private readonly WidgetTimedMutation _playniteFeedbackExpiry;
    private readonly WidgetResource<IReadOnlyList<PlayniteLibraryItem>> _hiddenRows;
    private readonly WidgetResource<PlayniteBridgeConnectionResult> _playniteConnection;
    private readonly WidgetNavigator<PlayniteLibraryRoute> _navigation;
    private readonly WidgetModel<PlayniteLibraryRenderState> _model;
    private PlayniteLibraryPrivateState _organization = PlayniteLibraryPrivateState.Empty;
    private PlayniteLibraryAuthorityProjection _livePlayniteAuthority =
        PlayniteLibraryAuthorityProjection.Empty;
    private PlayniteLibraryAuthorityProjection _presentationAuthority =
        PlayniteLibraryAuthorityProjection.Empty;
    private long _homeQueryAuthorityGeneration;
    private long _browseQueryAuthorityGeneration;
    private long _authorityRevision;
    private bool _hasLivePlayniteAuthority;
    private readonly List<PlayniteLibraryCategory>
        _createdCategoriesPendingReconciliation = [];
    private long _stateRevision;
    private readonly Dictionary<string, PlayniteLibraryLaunchState> _launchStates =
        new(StringComparer.Ordinal);
    private readonly LinkedList<string> _launchStateRecency = [];
    private readonly PlayniteLibraryLaunchGenerationOwner _launchGeneration = new();
    private long _browseReloadAttempt;

    internal PlayniteLibraryWidget(
        IPlayniteLibraryApplicationService application,
        IPlayniteBridgeClient? playniteClient = null,
        TimeProvider? timeProvider = null,
        IPlayniteSetupService? setupService = null)
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        storeMedia = CreateQueryResource<StoreQuery, SteamStoreMedia>(DetailsPrefix + "store-media", new()
        {
            Load = (query, token) => _application.GetStoreMediaAsync(query.Lookup, token),
            CacheDuration = TimeSpan.MaxValue,
            MapError = _ => new("store_unavailable", "Store media is unavailable."),
        });
        captureSetup = CreateCaptureSetup();
        relatedCaptures = CreateRelatedCaptures(".data");
        capturePicker = CreateRelatedCaptures(".picker-data");
        sessionRows = CreateSessionRows();
        sessionAnalysis = CreateQueryResource<SessionInput, PlayniteSessionHistory>(Sessions + "analysis", new()
        {
            Load = (input, token) => new(Task.Run(() => new PlayniteSessionHistory(input.Sources.Sessions!, input.All,
                input.Sources.Unlocks, input.Sources.Captures ?? [], input.Zone, token), token)),
            CacheDuration = TimeSpan.MaxValue,
            MapError = _ => new("session_analysis", "Session history could not be prepared.")
        });
        captureGames = CreateCaptureGames();
        gameChoiceRows = CreateGameChoiceRows();
        gameLinkFeedback = CreateNotificationPublisher(GamePicker + ".feedback", "game-link", debounce: TimeSpan.Zero);
        timelineCaptures = CreateQueryResource<DetailsQuery, IReadOnlyList<CaptureLibraryItem>>(TimelineId + ".captures", new()
        {
            Load = ReadTimelineCapturesAsync, CacheDuration = TimeSpan.FromSeconds(10),
            MapError = _ => new("timeline_captures_unavailable", "Recent captures could not be loaded."),
        });
        _playniteClient = playniteClient;
        _setupService = setupService;
        var clock = timeProvider ?? TimeProvider.System;
        _actionFeedbackExpiry = CreateTimedMutation(
            WidgetOperationLifetime.Active, clock);
        _playniteFeedbackExpiry = CreateTimedMutation(
            WidgetOperationLifetime.Active, clock);
        _model = CreateModel(PlayniteLibraryRenderState.Initial(InstalledGames));
        (progressPin, progressData) = CreateProgressServices();
        achievementHub = CreateAchievementHubResource();
        _navigation = CreateNavigator("playnite-library.navigation", PlayniteLibraryRoute.Library,
            maximumDepth: 2, maximumRoutes: 8);
        _indexedHome = CreateIndexedHome();
        homeRecentActivity = CreateResource<PlayniteRecentActivity>(HomeActivityList + ".sessions", new()
        {
            Load = _application.GetRecentActivityAsync, CacheDuration = TimeSpan.FromSeconds(45),
            MapError = _ => new("activity_unavailable", "Recent sessions could not be loaded."),
        });
        homeCaptures = CreateResource<HomeCapturePage>(HomeActivityList + ".captures", new()
        {
            Load = ReadHomeCapturesAsync, CacheDuration = TimeSpan.FromSeconds(30),
            MapError = _ => new("captures_unavailable", "Recent captures could not be loaded."),
        });
        homePosts = CreateHomePosts();
        playingCaptures = CreateQueryResource<string, PlayingCapturePage>("playnite.now-playing.capture", new()
        {
            Load = ReadPlayingCapturesAsync, CacheDuration = TimeSpan.FromSeconds(30),
            MapError = _ => new("capture_unavailable", "Capture unavailable.")
        });
        playingDetails = CreateQueryResource<string, PlayniteGameDetails>("playnite.now-playing.details", new()
        {
            Load = async (id, token) => await _application.GetGameDetailsAsync(id, token).ConfigureAwait(false)
                ?? throw new PlayniteBridgeDataException("game_not_found"),
            CacheDuration = TimeSpan.FromMinutes(10),
            MapError = _ => new("game_unavailable", "Game information is unavailable."),
        });
        playingAwards = CreateQueryResource<PlayingAwardQuery, PlayingAwards>("playnite.now-playing.awards", new()
        {
            Load = async (query, token) => PlayingAwards.From(query.Game, await _application.GetAchievementsAsync(query.Game, token).ConfigureAwait(false), query.Tracked),
            CacheDuration = TimeSpan.FromSeconds(45),
            MapError = _ => new("achievements_unavailable", "Game achievements are unavailable."),
        });
        playingNews = CreateQueryResource<string, SteamAnnouncements>("playnite.now-playing.news", new()
        {
            Load = ReadPlayingNewsAsync, CacheDuration = TimeSpan.FromMinutes(10),
            MapError = _ => new("game_unavailable", "Game information is unavailable."),
        });
        _indexedBrowse = CreateIndexedBrowse();
        _hiddenRows = CreateResource<IReadOnlyList<PlayniteLibraryItem>>(
            "playnite-library.hidden", new()
            {
                Load = LoadHiddenRowsAsync,
                MapError = _ => new WidgetResourceError(
                    "hidden_unavailable", "Hidden games could not be refreshed."),
                CacheDuration = TimeSpan.Zero,
                Lifetime = WidgetOperationLifetime.Active,
                RetainLastGoodValue = true,
            });
        _detailsAchievements = CreateQueryResource<DetailsQuery, PlayniteAchievements>(
            DetailsPrefix + "achievements", new()
            {
                Load = (query, token) => _application.GetAchievementsAsync(query.SavedId, token),
                MapError = _ => new("achievements_unavailable", "Achievements could not be loaded."),
                CacheDuration = TimeSpan.MaxValue,
            });
        _detailsActivity = CreateQueryResource<DetailsQuery, PlayniteActivity>(
            DetailsPrefix + "activity", new()
            {
                Load = (query, token) => _application.GetActivityAsync(query.SavedId, token),
                MapError = _ => new("activity_unavailable", "Activity could not be loaded."),
                CacheDuration = TimeSpan.MaxValue,
            });
        _playniteConnection = CreateResource<PlayniteBridgeConnectionResult>(
            "playnite-library.playnite.connection", new()
            {
                Load = LoadPlayniteConnectionAsync,
                MapError = _ => new WidgetResourceError(
                    "playnite_unavailable", "WidgetRail for Playnite could not be checked."),
                CacheDuration = TimeSpan.Zero,
                Lifetime = WidgetOperationLifetime.Active,
                RetainLastGoodValue = true,
            });
    }

    internal WidgetCursorResourceSnapshot<PlayniteLibraryItem> Collection =>
        CurrentCollectionSnapshot;
    internal WidgetCursorResourceSnapshot<PlayniteLibraryItem> HomeCollection =>
        IndexedHomeStatus;
    internal WidgetCursorResourceSnapshot<PlayniteLibraryItem> BrowseCollection =>
        IndexedBrowseStatus;
    internal int RetainedCursorCount => 0;
    private WidgetCursorResourceSnapshot<PlayniteLibraryItem> CurrentCollectionSnapshot =>
        CollectionSnapshot(_navigation.Value.RootRoute);
    private WidgetCursorResourceSnapshot<PlayniteLibraryItem> CollectionSnapshot(PlayniteLibraryRoute route) =>
        route == PlayniteLibraryRoute.Browse ? IndexedBrowseStatus : IndexedHomeStatus;
    private WidgetOperationHandle RefreshCollection(PlayniteLibraryRoute route)
    {
        if (route == PlayniteLibraryRoute.GameDetails) route = _navigation.Value.RootRoute;
        Operations.Cancel("playnite-library.launch-lifecycle");
        _launchGeneration.Invalidate();
        _model.Update(state => state with { LaunchingSavedId = null });
        return route == PlayniteLibraryRoute.Browse ? RefreshIndexedBrowse() : RefreshIndexedHome();
    }

    private static PlayniteLibraryCollectionState CollectionForRoute(
        PlayniteLibraryRoute route,
        PlayniteLibraryRenderState state) => route == PlayniteLibraryRoute.Browse
            ? state.BrowseCollection
            : state.Collection;

    private static PlayniteLibraryRenderState ApplyCollectionForRoute(
        PlayniteLibraryRoute route,
        PlayniteLibraryRenderState state,
        WidgetAppLibraryQuery query) => route == PlayniteLibraryRoute.Browse
            ? state with { BrowseCollection = state.BrowseCollection with { Query = query } }
            : state with { Collection = state.Collection with { Query = query } };
    internal IReadOnlyList<PlayniteLibraryDisplayItem> WarmItems
    {
        get { lock (_gate) return _organization.Items.ToArray(); }
    }
    internal PlayniteLibraryPrivateState Organization
    {
        get { lock (_gate) return _organization; }
    }
    internal int RetainedLaunchStateCount
    {
        get { lock (_gate) return _launchStates.Count; }
    }
    internal (PlayniteLibraryRenderState Value, long Revision) RenderState =>
        (WithDetailsResources(_model.Value), Revision);
    internal Task WhenLibraryIdleAsync(CancellationToken cancellationToken = default) =>
        Task.WhenAll(
            Operations.WhenIdleAsync(IndexedHomeOperation, cancellationToken),
            Operations.WhenIdleAsync(IndexedBrowseOperation, cancellationToken));
    internal Task WhenWarmStateIdleAsync(CancellationToken cancellationToken = default) =>
        Operations.WhenIdleAsync("playnite-library.warm-state", cancellationToken);
    internal Task WhenHiddenRowsIdleAsync(CancellationToken cancellationToken = default) =>
        _hiddenRows.WhenIdleAsync(cancellationToken);
    internal Task WhenActionFeedbackIdleAsync(
        CancellationToken cancellationToken = default) =>
        _actionFeedbackExpiry.WhenIdleAsync(cancellationToken);
    internal Task WhenPlayniteFeedbackIdleAsync(
        CancellationToken cancellationToken = default) =>
        _playniteFeedbackExpiry.WhenIdleAsync(cancellationToken);

    public override WidgetView Render()
    {
        lock (_gate) return WithProgressPin(RenderCore());
    }

    private WidgetView RenderCore()
    {
        var navigation = _navigation.Value;
        var local = WithDetailsResources(_model.Value);
        PinRenderedArtwork(navigation.Route, local);
        if (local.LaunchSplash is { } splash)
            return LaunchSurface(splash);
        if (local.WindowAccess is { } access && CurrentWindowSource(access))
        {
            var parent = RenderListPage(local.DetailsParent ?? navigation, local, isModalBackground: true);
            return parent.WithModal(WindowAccessDialog(access));
        }
        if (local.LaunchPrompt is { } prompt)
        {
            var parent = RenderListPage(local.DetailsParent ?? navigation, local, isModalBackground: true);
            return parent.WithModal(LaunchDialog(prompt));
        }
        if (local.NewsReader is { } reader && PlayingId(local) == reader.GameId && navigation.Route == PlayniteLibraryRoute.Library)
            return NewsView(RenderListPage(navigation, local, isModalBackground: true), reader);
        if (local.GameChooser is { } chooser)
            return RenderCaptureGames(RenderListPage(local.DetailsParent ?? navigation, local, isModalBackground: true), chooser);
        if (navigation.Route == PlayniteLibraryRoute.Settings)
            return RenderSettings(navigation, local);
        if (navigation.Route == PlayniteLibraryRoute.PlayniteConnection)
        {
            var connection = CapturePlayniteConnection(local);
            var connectionView = PlayniteLibraryConnectionPresentation.Render(connection);
            var connectionRoot = _navigation.Scope(navigation, connectionView.Root);
            return connectionView with
            {
                Root = connectionRoot,
                InitialFocusId = ResolveInitialFocus(
                    connectionRoot, connectionView.InitialFocusId,
                    connectionView.InitialFocusId, navigation.InputScopeId,
                    allowDisabledRequestedTarget: false),
                ActiveInputScopeId = navigation.InputScopeId,
            };
        }

        if (navigation.Route == PlayniteLibraryRoute.GameDetails && local.DetailsParent is { } origin && local.DetailsItem is { } details)
        {
            var parent = RenderListPage(origin, local, isModalBackground: true);
            var pageScope = local.DetailsScopePrefix + "." + local.DetailsOpening.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (local.DetailsExtras.CaptureViewer is not null ||
                local.DetailsExtras is { Tab: PlayniteDetailsTab.Captures, CapturePickerOffset: not null })
                return RenderCapturePage(parent, local, pageScope);
            var organization = PresentationOrganizationLocked();
            var current = CurrentCollectionSnapshot.Items.Concat(local.FixedRows.All)
                .FirstOrDefault(item => item.Key == details.Key);
            var achievementList = local.DetailsExtras.Tab == PlayniteDetailsTab.Achievements ? PrepareAchievements(local) : null;
            var timeline = local.DetailsExtras.Tab == PlayniteDetailsTab.Description ? PrepareGameTimeline(local) : null;
            var captureSnapshot = local.DetailsExtras.Tab == PlayniteDetailsTab.Captures
                ? relatedCaptures.GetSnapshot(RelatedCaptureKey(local).Timeline) : null;
            var captureEntry = CaptureEntry(captureSnapshot?.Value);
            var captureReturn = captureSnapshot?.Value is { NeedsPermission:false, Reference:not null } captures && local.DetailsExtras.CaptureReturnId is { } returnId
                ? (returnId == RelatedCapturePrefix+".link" && captures.Query.Achievement is null ||
                    returnId == RelatedCapturePrefix+".undo" && AvailableUndo(captures, local.DetailsExtras) is not null ||
                    returnId == RelatedCapturePrefix+".linked" && captures.Total > captures.Items.Count ||
                    captures.Items.Any(item=>item.Available && CardId(item)==returnId) ? returnId : captureEntry)
                : null;
            var sessions = local.DetailsExtras.Tab == PlayniteDetailsTab.Activity ? PrepareSessions(local) : null;
            var detailsPage = PlayniteLibraryDetailsPresentation.Create(
                parent, details, local.DetailsCapturedTarget?.IsCurrent ?? current is not null, local.LaunchingSavedId, local.Status,
                EffectiveLaunchStates().TryGetValue(details.Value.SavedId, out var launchState) ? launchState : null,
                local.DetailsLoading, local.DetailsError, local.DetailsExtras, organization.Categories,
                pageScope,
                organization.FavoriteSavedIds.Contains(details.Value.SavedId),
                local.OrganizationBusy || (navigation.RootRoute == PlayniteLibraryRoute.Browse && local.ActiveBrowseReload is not null && BrowseState.Publication is not null),
                local.DetailsExtras.ResolveCompletionStatus(
                    _presentationAuthority.CompletionStatuses.GetValueOrDefault(details.Value.SavedId)) ?? string.Empty,
                local.DetailsGeneration, achievementList, achievementBrowse,
                captureSnapshot is null ? null : tab => RenderRelatedCaptures(local,captureSnapshot,tab),captureEntry,captureReturn,timeline,
                timeline is null || local.DetailsExtras.Activity == null ? null : timelineRows?.Context.History.Week, sessions);
            if (timeline?.Id == TimelineId && timelineRows is { } journal && local.DetailsExtras.TimelineFocus is { } request &&
                local.DetailsExtras.TimelineFocusKey is { } key && !local.DetailsExtras.ChoosingCompletion && !local.DetailsExtras.ConfirmUninstall)
            {
                var index = journal.Items.ToList().FindIndex(entry => entry.Key == key);
                if (index >= 0) detailsPage = detailsPage with { FocusGroupEntryRequest = request.EnterCollection(journal, TimelineId,
                    journal.FocusTarget(TimelineId, new(key), index)) };
            }
            if (achievementList is not null && achievementRows is { } awardRows && achievementBrowse is { } browse &&
                local.DetailsExtras is { ShelfAchievement: { } selectedAward, TabFocus: { } tabFocus, Achievements: { } data,
                    ChoosingCompletion: false, ConfirmUninstall: false } && tabFocus.Id < selectedAward.Focus.Id &&
                browse.ShelfEntryIndex >= 0 && PlayingAwards.AwardKey(details.Value.SavedId, data, selectedAward.RowKey) == selectedAward.CardKey)
            {
                var listId = PlayniteAchievementBrowse.ListId;
                detailsPage = detailsPage with { FocusGroupEntryRequest = selectedAward.Focus.EnterCollection(awardRows, listId,
                    awardRows.FocusTarget(listId, new(selectedAward.RowKey), browse.ShelfEntryIndex)) };
            }
            return ApplyAchievementSearch(detailsPage, local.DetailsExtras);
        }
        return RenderListPage(navigation, local);
    }

    private WidgetView RenderListPage(WidgetNavigationSnapshot<PlayniteLibraryRoute> navigation, PlayniteLibraryRenderState local, bool isModalBackground = false)
    {
        PlayniteLibraryPresentationState state;
        lock (_gate)
        {
            state = CapturePresentationStateLocked(navigation.Route, local);
            state = state with
            {
                ContentEntryRequestId = LifecycleState == WidgetLifecycleState.Interactive &&
                    local.ContentEntryScopeId == navigation.InputScopeId ? local.ContentEntryRequestId : 0,
            };
        }
        CursorDiagnostic("render", "snapshot", navigation.Route);
        var view = navigation.Route == PlayniteLibraryRoute.Achievements ? RenderAchievementHub(local) : PlayniteLibraryPresentation.Render(state, indexedBrowse:
            navigation.Route == PlayniteLibraryRoute.Browse ? _indexedBrowse : null, indexedHome:
            navigation.Route == PlayniteLibraryRoute.Library ? _indexedHome : null, homeActivity:
            navigation.Route == PlayniteLibraryRoute.Library && !local.SetupRequired ? HomeActivityView() : null,
            createPlayingShelf: navigation.Route == PlayniteLibraryRoute.Library && !local.SetupRequired ? homeTab => PlayingShelf(local, homeTab) : null,
            playingEntry: isModalBackground ? null : local.PlayingEntry);
        var root = ScopePresentation(navigation, view.Root);
        var initialFocusId = state.HomeWarmDisplayOnly || state.SetupRequired || view.FocusGroupEntryRequest is not null ||
            navigation.Route == PlayniteLibraryRoute.Categories ||
            navigation.Route == PlayniteLibraryRoute.Browse &&
            local.BrowseInitialFocusId is not null
            ? view.InitialFocusId
            : local.PreferLibraryContentFocus
            ? view.InitialFocusId
            : navigation.InitialFocusId ?? view.InitialFocusId;
        initialFocusId = ResolveInitialFocus(
            root, initialFocusId, view.InitialFocusId, navigation.InputScopeId,
            allowDisabledRequestedTarget: !state.HomeWarmDisplayOnly && !state.SetupRequired &&
                navigation.Route is PlayniteLibraryRoute.Library or PlayniteLibraryRoute.Browse);
        var page = view with
        {
            Root = root,
            InitialFocusId = initialFocusId,
            ActiveInputScopeId = navigation.InputScopeId,
        };
        if (!state.SetupRequired && !state.HomeWarmDisplayOnly && navigation.CollectionReturnFocus is { } returning)
        {
            var restore = navigation.Route switch
            {
                PlayniteLibraryRoute.Browse => returning.Resolve(PlayniteLibraryPresentation.ScrollId, _indexedBrowse.Descriptor),
                PlayniteLibraryRoute.Library => returning.Resolve(HomeActivityList, homePosts.Descriptor)
                    ?? returning.Resolve(PlayniteLibraryPresentation.HomeRailId, _indexedHome.Descriptor),
                _ => null,
            };
            if (restore is not null && page.FocusGroupEntryRequest is null)
                page = page with { FocusGroupEntryRequest = restore };
        }
        if (isModalBackground) return page;
        if (navigation.Route == PlayniteLibraryRoute.Library && local.DiscordPanelGame is { } panelGame &&
            PlayingId(local) == panelGame && local.DiscordSummary is { Mode: not "setup" } summary && !HiddenCards.HasFlag(PlayingCardKind.Discord))
            return page.WithModal(DiscordShelfPanel(Playing + panelGame + ".discord", summary, local.DiscordActionNotice));
        if (local.ManagingPlayingCards) return page.WithModal(PlayingCardManager());
        if (_model.Value.CaptureSettings.Open) return page.WithModal(CaptureSettingsModal());
        if (local.SetupDialogOpen && local.SetupRequired &&
            navigation.Route is PlayniteLibraryRoute.Library or PlayniteLibraryRoute.Browse)
            return page.WithModal(PlayniteLibraryConnectionPresentation.SetupDialog(local.Setup));
        if (local.FilterDraft is { } draft && navigation.Route == PlayniteLibraryRoute.Browse)
            return page.WithModal(PlayniteLibraryPresentation.Filters(state, draft));
        return page;
    }

    private ContainerElement ScopePresentation(WidgetNavigationSnapshot<PlayniteLibraryRoute> navigation, WidgetElement root)
    {
        if (root is ContainerElement { Children.Count: 1 } page && page.Children[0] is BackgroundSurfaceElement background)
        {
            // The cinematic surface belongs to the widget. Navigation scopes
            // belong to the foreground page and still change independently.
            // Scoping the old outer root also replaced the background on every tab.
            var foreground = _navigation.Scope(navigation, page with { Children = [background.Content] });
            return UI.Stack("playnite-library.presentation", background with { Content = foreground }) with
                { InputScopeId = "playnite-library.presentation" };
        }
        return _navigation.Scope(navigation, root);
    }

    private void PinRenderedArtwork(
        PlayniteLibraryRoute route,
        PlayniteLibraryRenderState local)
    {
        // Indexed provider artwork belongs to exact row leases. Only the bounded
        // legacy fixed/hidden rows and the open details page use the global registry.
        IEnumerable<PlayniteLibraryItem> retained = _hiddenRows.Snapshot.Value ?? [];
        if (route is PlayniteLibraryRoute.Library or PlayniteLibraryRoute.Browse or PlayniteLibraryRoute.Hidden)
            retained = local.FixedRows.All.Concat(retained);
        if (local.DetailsItem is { } details) retained = new[] { details }.Concat(retained);
        // Now Playing reuses game details across tabs. Unpinning a registered
        // cover retires its resolver while cached details still advertise it.
        if (PlayingId(local) is { } running && playingDetails.GetSnapshot(running).Value is { } activeGame)
            retained = retained.Prepend(PlayniteLibraryItem.From(activeGame.Item));
        if (local.LaunchSplash is { } splash) retained = retained.Prepend(splash);
        _application.PinArtworkHandles(retained
            .SelectMany(item => item.Presentation.Artwork.Items)
            .Select(artwork => artwork.Handle)
            .Distinct(StringComparer.Ordinal)
            .ToArray());
    }

    private static string? ResolveInitialFocus(
        WidgetElement root,
        string? requestedId,
        string? routeFallbackId,
        string activeScopeId,
        bool allowDisabledRequestedTarget)
    {
        var targets = WidgetFocusTargetLookup.Capture(root, activeScopeId);
        var requested = targets.Resolve(requestedId);
        if (requested.Id is not null &&
            (requested.IsEnabled ||
             (allowDisabledRequestedTarget && requested.State == WidgetFocusTargetState.Disabled)))
            return requested.Id;

        var routeFallback = targets.Resolve(routeFallbackId);
        if (routeFallback.IsEnabled) return routeFallback.Id;

        var enabled = targets.First();
        if (enabled.Id is not null) return enabled.Id;

        return routeFallback.Id ?? targets.First(includeDisabled: true).Id;
    }

    protected override ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        // When the first local event snapshot is ready promptly, present the live
        // game on the first Home frame alongside the warm library data.
        var firstHomeRead = _navigation.Value.Route == PlayniteLibraryRoute.Library && _model.Value.RunningGames is null
            ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        StartPlayniteUpdates(firstHomeRead);
        RefreshSetupAvailability();
        ResumeDetails();
        var activation = _navigation.Value;
        var route = activation.Route;
        if (route == PlayniteLibraryRoute.Settings) return ValueTask.CompletedTask;
        if (route == PlayniteLibraryRoute.GameDetails) return ValueTask.CompletedTask;
        if (route == PlayniteLibraryRoute.Achievements) { _ = achievementHub.Refresh(); return ValueTask.CompletedTask; }
        if (route != PlayniteLibraryRoute.Library && (route == PlayniteLibraryRoute.Hidden
                ? _hiddenRows.Snapshot.Status != WidgetResourceStatus.NotLoaded
                : CollectionSnapshot(route).Status != WidgetPagedResourceStatus.NotLoaded))
        {
            if (route == PlayniteLibraryRoute.Browse) RefreshCatalogIfChanged();
            return ValueTask.CompletedTask;
        }
        var warm = Operations.RunLatest("playnite-library.warm-state",
            async context =>
            {
                await LoadWarmStateAsync(context.CancellationToken).ConfigureAwait(false);
                context.CancellationToken.ThrowIfCancellationRequested();
                // A route entered while warm state was loading owns its own load.
                if (activation.RouteCancellationToken.IsCancellationRequested) return;
                LoadPlaying();
                if (_navigation.Value.Route == PlayniteLibraryRoute.Library)
                    ObserveCursorOperation("activation-refresh", PlayniteLibraryRoute.Library,
                        RefreshIndexedHome());
                else if (_navigation.Value.Route == PlayniteLibraryRoute.Hidden)
                {
                    if (_hiddenRows.Snapshot.Status == WidgetResourceStatus.NotLoaded)
                        _ = _hiddenRows.EnsureLoaded();
                }
                else
                {
                    var activeRoute = _navigation.Value.Route;
                    if (CollectionSnapshot(activeRoute).Status == WidgetPagedResourceStatus.NotLoaded)
                        ObserveCursorOperation("initial-load", activeRoute, activeRoute == PlayniteLibraryRoute.Browse
                            ? EnsureIndexedBrowse() : EnsureIndexedHome());
                }
            },
            WidgetOperationLifetime.Active);
        return firstHomeRead is null ? ValueTask.CompletedTask :
            AwaitInitialHomeAsync(Task.WhenAll(warm.Completion, firstHomeRead.Task), activeLifetime);
    }

    private static async ValueTask AwaitInitialHomeAsync(Task initial, CancellationToken lifetime)
    {
        try { await initial.WaitAsync(TimeSpan.FromMilliseconds(350), lifetime).ConfigureAwait(false); }
        catch (TimeoutException) { } // A slow provider keeps loading through the normal observer.
    }

    protected override ValueTask OnLifecycleStateChangedAsync(
        WidgetLifecycleState previous,
        WidgetLifecycleState current,
        CancellationToken stateLifetime)
    {
        CursorDiagnostic("lifecycle", current.ToString(), _navigation.Value.Route);
        // Opening from the tray changes Visible to Interactive without another
        // OnActivated callback. Recheck the process/profile for that entry too.
        if (previous == WidgetLifecycleState.Visible && current == WidgetLifecycleState.Interactive)
            RefreshSetupAvailability();
        if (current == WidgetLifecycleState.Interactive)
        {
            if (_navigation.Value.Route == PlayniteLibraryRoute.Library)
            {
                _model.Update(state => state with { PlayingEntry = CreateFocusRequest(), HiddenCardFocusOrigin = null });
                if (previous == WidgetLifecycleState.Visible) ResumeHomeCaptureLinks(stateLifetime);
            }
            LoadHomeActivity();
        }
        if (current == WidgetLifecycleState.Interactive && _model.Value.GameChooser is { Captures.Count: > 0, Destination: null } chooser)
            captureGames.EnsureLoaded(chooser.Opening, _navigation.Value.RouteCancellationToken);
        if (current != WidgetLifecycleState.Interactive)
        {
            lock (_gate)
                if (_model.Value.LaunchSplash is not null || _model.Value.LaunchPrompt is not null)
                    DismissLaunchPresentationLocked();
            _model.Update(state => state.PlayingEntry is null && state.ContentEntryScopeId is null && !state.SearchFocusPending && state.WindowAccess is null
                ? state : state with { ContentEntryScopeId = null, SearchFocusPending = false, PlayingEntry = null, WindowAccess = null });
        }
        if (current == WidgetLifecycleState.Interactive ||
            previous == WidgetLifecycleState.Interactive &&
            current == WidgetLifecycleState.Visible)
            Invalidate();
        return ValueTask.CompletedTask;
    }

    protected override ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        ClearDiscordShelf();
        SuspendDetails();
        RetirePlayniteConnection(clearPresentation: false);

        _actionFeedbackExpiry.Cancel();
        lock (_gate)
        {
            _launchGeneration.Invalidate();
        }
        _model.Update(state => state with
        {
            SearchFocusPending = false,
            LaunchingSavedId = null, LaunchSplash = null, LaunchPrompt = null,
            PlayniteBusy = false,
            PlayniteFeedback = null,
            ActionFeedback = null,
            ActiveBrowseReload = null,
        });
        if (CurrentBackgroundSession() is { } session)
        {
            var watch = Operations.RunLatest("playnite-library.background-session",
                context => FollowBackgroundGameAsync(session, context), WidgetOperationLifetime.State);
            if (watch.IsAccepted) return ValueTask.CompletedTask;
        }
        return Widgets.LiveRailTile.UpdateAsync(HostServices);

        (string Instance, string Connection, long Sequence)? CurrentBackgroundSession()
        {
            lock (_gate)
                return LifecycleState == WidgetLifecycleState.Background && !_model.Value.Setup.Busy &&
                    PlayingId(_model.Value) != null && HostServices.Capabilities.IsAvailable ? playingAuthority : null;
        }
    }

    protected override ValueTask OnDestroyingAsync(CancellationToken shutdownToken)
    {
        // The SDK has already retired leases and drained widget-owned operations.
        // Publishing a replacement query here would use a canceled widget lifetime.
        _playniteClient?.Dispose();
        return _application.DisposeAsync();
    }

    public override ValueTask OnActionAsync(
        WidgetActionEvent action,
        CancellationToken cancellationToken = default) =>
        HandleActionAsync(action, null, cancellationToken);

    internal ValueTask HandleCapturedGameActionAsync(PlayniteLibraryGameTarget target,
        WidgetActionEvent action, CancellationToken cancellationToken = default) =>
        HandleActionAsync(action, target, cancellationToken);

    private async ValueTask HandleActionAsync(WidgetActionEvent action,
        PlayniteLibraryGameTarget? capturedTarget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_model.Value.PlayingEntry is not null && (action.ActionId.StartsWith(Playing, StringComparison.Ordinal) ||
            action.ActionId is PlayniteLibraryActions.DetailsOpen or PlayniteLibraryActions.BrowseOpen or PlayniteLibraryActions.AchievementsOpen))
            _model.Update(state => state with { PlayingEntry = null });
        if (await HandleLaunchPresentationAsync(action, cancellationToken).ConfigureAwait(false)) return;
        if (HandleGameWindow(action.ActionId, cancellationToken)) return;
        if (await HandlePlayingCardPreferenceAsync(action, cancellationToken).ConfigureAwait(false)) return;
        if (await HandleTrailerPreferenceAsync(action.ActionId, cancellationToken).ConfigureAwait(false)) return;
        if (await HandlePlayingAsync(action, cancellationToken).ConfigureAwait(false)) return;
        if (action.ActionId == DiscordReadRetry && discordDemand is not null && _model.Value.DiscordStart == DiscordStartState.ReadFailed)
        {
            ClearDiscordShelf();
            ObserveDiscordShelf();
            return;
        }
        if (action.ActionId == DiscordPermissionAction && (_navigation.Value.Route == PlayniteLibraryRoute.Settings ||
            discordDemand is not null && _model.Value.DiscordNeedsConsent))
        {
            Operations.RunSingleFlight(DiscordPermissionAction, async work =>
            {
                var granted = await HostServices.Permissions.RequestAsync([WidgetSummaryScope.ForProvider(DiscordActivityIntegration.Provider)], work.CancellationToken);
                if (work.IsCurrent && granted == WidgetPermissionOutcome.Granted)
                {
                    ClearDiscordShelf();
                    ObserveDiscordShelf();
                }
                if (work.IsCurrent) ShowActionToast("Discord activity", granted == WidgetPermissionOutcome.Granted
                    ? "Playnite can now show Discord friends and voice activity." : "Activity access was not granted.", granted == WidgetPermissionOutcome.Granted);
            });
            return;
        }
        if (_model.Value.GameChooser is { } chooser) { HandleCaptureGameAction(chooser, action); return; }
        if (HandleCaptureSettings(action)) return;
        if (HandleRelatedCaptures(action)) return;
        if (await TryHandleSetupActionAsync(action, cancellationToken).ConfigureAwait(false)) return;
        if (_model.Value.Setup.Busy && action.ActionId is PlayniteSaveActionId or PlayniteDeleteActionId or PlayniteRefreshActionId) return;
        if (action.ActionId is not (PlayniteLibraryActions.HomeOpen or PlayniteLibraryActions.BrowseOpen or PlayniteLibraryActions.AchievementsOpen))
            _model.Update(state => state.ContentEntryScopeId is null
                ? state : state with { ContentEntryScopeId = null });
        if (action.ActionId != PlayniteLibraryActions.SearchFocus)
            _model.Update(state => state.SearchFocusPending ? state with { SearchFocusPending = false } : state);
        if (action.ActionId is PlayniteLibraryActions.HomeOpen or PlayniteLibraryActions.BrowseOpen or PlayniteLibraryActions.AchievementsOpen or
            PlayniteLibraryActions.HiddenOpen or PlayniteLibraryActions.CategoriesOpen or PlayniteOpenActionId)
        {
            if (_navigation.Value.Route == PlayniteLibraryRoute.GameDetails) _navigation.Back();
            CancelDetailsOperations();
            if (action.ActionId != PlayniteLibraryActions.AchievementsOpen) achievementHub.Cancel();
            Operations.Cancel("playnite-library.achievement-hub.open");
            _model.Update(state => state.DetailsItem is null ? state : state with
            { DetailsItem = null, DetailsParent = null, DetailsCapturedTarget = null, DetailsExtras = new(), DetailsLoading = false, DetailsError = null });
        }
        if (action.ActionId is PlayniteLibraryActions.HomeOpen or PlayniteLibraryActions.BrowseOpen or PlayniteLibraryActions.AchievementsOpen or PlayniteLibraryActions.CategoriesOpen or PlayniteLibraryActions.HiddenOpen)
            _model.Update(state => state.FilterDraft is null ? state : state with { FilterDraft = null });
        if (await TryHandleAchievementHubAsync(action, cancellationToken).ConfigureAwait(false)) return;
        if (TryHandleLibraryControls(action)) return;
        if (await TryHandleDetailsActionAsync(action, cancellationToken).ConfigureAwait(false)) return;
        var feedbackBeforeAction = _model.Value.ActionFeedback;
        try
        {
        if (action.ActionId.StartsWith(
                PlayniteLibraryCollectionPolicy.ActionPrefix, StringComparison.Ordinal))
        {
            SelectCollection(action.ActionId);
            return;
        }
        if (action.ActionId.StartsWith(
                PlayniteLibraryActions.SourceOptionPrefix, StringComparison.Ordinal))
        {
            await SelectSourceOptionAsync(action).ConfigureAwait(false);
            return;
        }
        if (action.ActionId.StartsWith(
                PlayniteLibraryActions.SortOptionPrefix, StringComparison.Ordinal))
        {
            await SelectSortOptionAsync(action).ConfigureAwait(false);
            return;
        }
        if (TryResolveCategoryMembershipAction(action.ActionId, out var categoryId))
        {
            var categoryTarget = capturedTarget ?? CaptureActionTarget(action.SourceElementId);
            if (categoryTarget is null) return;
            await ToggleCategoryMembershipAsync(
                    categoryId, categoryTarget, cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        if (string.Equals(action.ActionId, PlayniteLibraryActions.CategoryAll,
                StringComparison.Ordinal))
        {
            SelectBrowseCategory(null, action.SourceElementId);
            return;
        }
        if (PlayniteLibraryActions.TryParseCategoryOpen(
                action.ActionId, out var openCategoryId))
        {
            OpenCategory(openCategoryId, action.SourceElementId);
            return;
        }
        var routeBeforeBack = _navigation.Value.Route;
        if (_navigation.TryHandleBack(action))
        {
            if (_navigation.Value.Route == PlayniteLibraryRoute.Settings)
            {
                if (routeBeforeBack == PlayniteLibraryRoute.PlayniteConnection) RetirePlayniteConnection();
                RefreshSetupAvailability();
                return;
            }
            if (routeBeforeBack == PlayniteLibraryRoute.Settings)
            {
                _model.Update(state => state with { PreferLibraryContentFocus = false });
                LoadPlaying();
                RefreshCatalogIfChanged();
                return;
            }
            if (routeBeforeBack == PlayniteLibraryRoute.Browse &&
                _navigation.Value.Route == PlayniteLibraryRoute.Library)
                RequestContentEntry();
            if (routeBeforeBack == PlayniteLibraryRoute.PlayniteConnection)
                RetirePlayniteConnection();
            if (routeBeforeBack == PlayniteLibraryRoute.Hidden)
            {
                _hiddenRows.Reset();
                _model.Update(state => state with
                {
                    PendingRestoredSavedId = null,
                    PreferLibraryContentFocus = true,
                });
                await ReturnToLibraryAsync(resetPresentation: false).ConfigureAwait(false);
                return;
            }
            await ReturnToLibraryAsync(
                    resetPresentation: routeBeforeBack != PlayniteLibraryRoute.Browse)
                .ConfigureAwait(false);
            return;
        }
        switch (action.ActionId)
        {
            case PlayniteLibraryActions.Refresh:
                ObserveCursorOperation("button-refresh", _navigation.Value.Route, RefreshCollection(_navigation.Value.Route));
                return;
            case PlayniteLibraryActions.Retry:
                var retryRoute = _navigation.Value.Route;
                if (retryRoute == PlayniteLibraryRoute.Library) _ = RefreshIndexedHome();
                else if (retryRoute == PlayniteLibraryRoute.Browse) _ = RefreshIndexedBrowse();
                return;
            case PlayniteLibraryActions.DetailsOpen:
                if (LifecycleState != WidgetLifecycleState.Interactive) return;
                var details = capturedTarget ?? CaptureActionTarget(action.SourceElementId);
                if (details is { IsCurrent: true }) OpenDetails(details.Item,
                    capturedTarget: details, openingAction: action);
                return;
            case PlayniteLibraryActions.DetailsClose:
                if (_navigation.Value.Route != PlayniteLibraryRoute.GameDetails ||
                    _navigation.Back() != WidgetNavigationResult.Changed) return;
                CancelDetailsOperations();
                _model.Update(state => state with
                { DetailsItem = null, DetailsParent = null, DetailsCapturedTarget = null, DetailsExtras = new(), DetailsLoading = false, DetailsError = null });
                if (_navigation.Value.Route == PlayniteLibraryRoute.Achievements) RequestContentEntry();
                else if (_navigation.Value.Route == PlayniteLibraryRoute.Library) LoadHomeActivity();
                RefreshCatalogIfChanged();
                return;
            case PlayniteLibraryActions.SearchFocus:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.Route != PlayniteLibraryRoute.Browse) return;
                RequestContentEntry();
                _model.Update(state => state with { SearchFocusPending = true });
                return;
            case PlayniteLibraryActions.Launch:
                if ((capturedTarget ?? CaptureActionTarget(action.SourceElementId)) is { } launchTarget)
                    await LaunchAsync(launchTarget, cancellationToken).ConfigureAwait(false);
                return;
            case PlayniteLibraryActions.QuickPlay:
                if (LifecycleState != WidgetLifecycleState.Interactive) return;
                if ((capturedTarget ?? CaptureActionTarget(action.SourceElementId)) is not { IsCurrent: true } quickTarget) return;
                if (PlayniteLibraryAvailabilityPresentation.IsUninstalled(quickTarget.Item))
                {
                    OpenDetails(quickTarget.Item, capturedTarget: quickTarget, openingAction: action);
                    await TryHandleDetailsActionAsync(new(DetailsPrefix + "install", PlayniteLibraryDetailsPresentation.PlayId), cancellationToken).ConfigureAwait(false);
                }
                else await LaunchAsync(quickTarget, cancellationToken).ConfigureAwait(false);
                return;
            case PlayniteLibraryActions.Favorite:
                if (LifecycleState != WidgetLifecycleState.Interactive) return;
                if ((capturedTarget ?? CaptureActionTarget(action.SourceElementId)) is { } favoriteTarget)
                    await ToggleFavoriteAsync(favoriteTarget, cancellationToken)
                        .ConfigureAwait(false);
                return;
            case PlayniteLibraryActions.Hide:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.RootRoute is not (PlayniteLibraryRoute.Library or
                        PlayniteLibraryRoute.Browse) ||
                    (capturedTarget ?? CaptureActionTarget(action.SourceElementId)) is not { IsCurrent: true } hideTarget) return;
                if (await SetHiddenAsync(hideTarget.Display, hidden: true, cancellationToken)
                        .ConfigureAwait(false))
                {
                    _model.Update(state => state with { PreferLibraryContentFocus = true });
                }
                return;
            case PlayniteLibraryActions.Restore:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.Route != PlayniteLibraryRoute.Hidden) return;
                await RestoreHiddenAsync(action.SourceElementId, cancellationToken)
                    .ConfigureAwait(false);
                return;
            case SettingsOpen:
                if (LifecycleState == WidgetLifecycleState.Interactive &&
                    _navigation.Value.Route is PlayniteLibraryRoute.Library or PlayniteLibraryRoute.Browse or PlayniteLibraryRoute.Achievements &&
                    _navigation.Push(PlayniteLibraryRoute.Settings, action.FocusedElementId ?? action.SourceElementId) == WidgetNavigationResult.Changed)
                    RefreshSetupAvailability();
                return;
            case CheckIntegrations:
                if (LifecycleState == WidgetLifecycleState.Interactive && _navigation.Value.Route == PlayniteLibraryRoute.Settings)
                    RefreshSetupAvailability();
                return;
            case PlayniteOpenActionId:
                if (LifecycleState != WidgetLifecycleState.Interactive) return;
                _model.Update(state => state with { SetupDialogOpen = false });
                if (_navigation.Push(PlayniteLibraryRoute.PlayniteConnection,
                        action.SourceElementId) == WidgetNavigationResult.Changed)
                {
                    _model.Update(state => state with { PlayniteFeedback = null });
                    RefreshSetup();
                    var probe = _playniteConnection.Refresh();
                    await probe.Completion.WaitAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                return;
            case PlayniteBackActionId:
                if (_navigation.Value.Route != PlayniteLibraryRoute.PlayniteConnection) return;
                RetirePlayniteConnection();
                if (_navigation.Back(action.SourceElementId) == WidgetNavigationResult.Changed)
                {
                    if (_navigation.Value.Route == PlayniteLibraryRoute.Settings) RefreshSetupAvailability();
                    else await ReturnToLibraryAsync().ConfigureAwait(false);
                }
                return;
            case PlayniteRefreshActionId:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.Route != PlayniteLibraryRoute.PlayniteConnection) return;
                await RefreshPlayniteConnectionAsync(cancellationToken).ConfigureAwait(false);
                return;
            case PlayniteSaveActionId when action.CommittedText is { } token:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.Route != PlayniteLibraryRoute.PlayniteConnection) return;
                await SavePlayniteCredentialAsync(token, cancellationToken)
                    .ConfigureAwait(false);
                return;
            case PlayniteDeleteActionId:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.Route != PlayniteLibraryRoute.PlayniteConnection) return;
                await DeletePlayniteCredentialAsync(cancellationToken).ConfigureAwait(false);
                return;
            case PlayniteLibraryActions.HiddenOpen:
                if (LifecycleState != WidgetLifecycleState.Interactive) return;
                if (_navigation.Push(PlayniteLibraryRoute.Hidden, action.SourceElementId) ==
                    WidgetNavigationResult.Changed)
                {
                    _model.Update(state => state with
                    {
                        PendingRestoredSavedId = null,
                        PreferLibraryContentFocus = false,
                    });
                    _ = _hiddenRows.Refresh();
                }
                return;
            case PlayniteLibraryActions.HiddenBack:
                if (_navigation.Back(action.SourceElementId) == WidgetNavigationResult.Changed)
                {
                    _hiddenRows.Reset();
                    _model.Update(state => state with
                    {
                        PendingRestoredSavedId = null,
                        PreferLibraryContentFocus = true,
                    });
                    await ReturnToLibraryAsync(resetPresentation: false).ConfigureAwait(false);
                }
                return;
            case PlayniteLibraryActions.SearchClear:
            case PlayniteLibraryActions.SearchCommit:
                var searchText = action.ActionId == PlayniteLibraryActions.SearchClear ? "" : action.CommittedText;
                if (searchText is null) return;
                _model.Update(state => state with { SearchExpanded = true });
                if (_navigation.Value.Route == PlayniteLibraryRoute.Hidden)
                {
                    _model.Update(state => state with
                    {
                        HiddenQuery = state.HiddenQuery with
                        {
                            SearchText = NormalizeSearch(searchText),
                        },
                    });
                }
                else
                {
                    ReplaceQuery(CollectionForRoute(
                        _navigation.Value.Route, _model.Value).Query with
                    {
                        SearchText = NormalizeSearch(searchText),
                    }, resetBrowseViewport:
                        _navigation.Value.Route == PlayniteLibraryRoute.Browse,
                        browseFocusId: "playnite-library.search");
                }
                if (action.ActionId == PlayniteLibraryActions.SearchClear && _navigation.Value.Route == PlayniteLibraryRoute.Browse)
                {
                    RequestContentEntry();
                    _model.Update(state => state with { SearchFocusPending = true });
                }
                return;
            case PlayniteLibraryActions.QueryClear:
                if (_navigation.Value.Route == PlayniteLibraryRoute.Hidden)
                {
                    _model.Update(state => state with
                    {
                        SearchExpanded = false,
                        HiddenQuery = InstalledGames,
                    });
                    return;
                }
                var resetBrowseViewport = _navigation.Value.Route ==
                    PlayniteLibraryRoute.Browse;
                var clearReload = resetBrowseViewport ? CreateBrowseReload() : null;
                var cleared = _model.Update(state =>
                {
                    var route = _navigation.Value.Route;
                    var prior = CollectionForRoute(route, state);
                    var collection = route == PlayniteLibraryRoute.Library
                        ? prior.ClearQuery(InstalledGames)
                        : prior.Reset(BrowseGames);
                    var semanticChange = !SameCollectionQuery(
                        prior, collection) ||
                        resetBrowseViewport && state.ActiveCategoryId is not null;
                    var next = state with
                    {
                        SearchExpanded = false,
                        ActiveCategoryId = resetBrowseViewport ? null : state.ActiveCategoryId,
                        BrowseInitialFocusId = resetBrowseViewport && semanticChange
                            ? "playnite-library.search"
                            : state.BrowseInitialFocusId,
                        ActiveBrowseReload = resetBrowseViewport && semanticChange
                            ? clearReload
                            : state.ActiveBrowseReload,
                    };
                    next = route == PlayniteLibraryRoute.Browse
                        ? next with { BrowseCollection = collection }
                        : next with { Collection = collection };
                    return (next, semanticChange);
                });
                if (cleared.Result)
                    ReloadQuery(retainCurrentItems: !resetBrowseViewport);
                return;
            case PlayniteLibraryActions.HomeOpen:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.Route is not (PlayniteLibraryRoute.Library or PlayniteLibraryRoute.Browse or PlayniteLibraryRoute.Achievements)) return;
                var homeNavigation = _navigation.Navigate(PlayniteLibraryRoute.Library, action.SourceElementId);
                RequestContentEntry();
                if (homeNavigation == WidgetNavigationResult.Changed)
                {
                    if (CanReuseHomeOnTabEntry()) LoadHomeActivity();
                    else await ReturnToLibraryAsync(resetPresentation: false).ConfigureAwait(false);
                }
                return;
            case PlayniteLibraryActions.BrowseOpen:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.Route is not (PlayniteLibraryRoute.Library or PlayniteLibraryRoute.Browse or PlayniteLibraryRoute.Achievements)) return;
                if (_navigation.Value.Route != PlayniteLibraryRoute.Browse &&
                    _navigation.Navigate(PlayniteLibraryRoute.Browse, action.SourceElementId) ==
                    WidgetNavigationResult.Changed)
                {
                    _model.Update(state => state with
                    {
                        SearchExpanded = false,
                    });
                    _ = EnsureIndexedBrowse();
                }
                RequestContentEntry();
                return;
            case PlayniteLibraryActions.FavoritesFilter:
                if (!TryOpenBrowse(action.SourceElementId)) return;
                var favoriteReload = CreateBrowseReload();
                _model.Update(state => state with
                {
                    BrowseCollection = action.SourceElementId == "playnite-library.home.view-favorites"
                        ? new PlayniteLibraryCollectionState(BrowseGames).ToggleFavorites(BrowseGames)
                        : state.BrowseCollection.ToggleFavorites(BrowseGames),
                    BrowseInitialFocusId = PlayniteLibraryActions.FavoritesFilter,
                    ActiveCategoryId = action.SourceElementId == "playnite-library.home.view-favorites" ? null : state.ActiveCategoryId,
                    ActiveBrowseReload = favoriteReload,
                });
                ReloadQuery(retainCurrentItems: false);
                return;
            case PlayniteLibraryActions.InstalledFilter:
                if (!TryOpenBrowse(action.SourceElementId)) return;
                var installedReload = CreateBrowseReload();
                _model.Update(state => state with
                {
                    BrowseCollection = state.BrowseCollection with
                    {
                        Query = state.BrowseCollection.Query with
                        {
                            InstalledOnly = !state.BrowseCollection.Query.InstalledOnly,
                        },
                    },
                    BrowseInitialFocusId = PlayniteLibraryActions.InstalledFilter,
                    ActiveBrowseReload = installedReload,
                });
                ReloadQuery(retainCurrentItems: false);
                return;
            case PlayniteLibraryActions.RecentlyPlayedFilter:
                if (!TryOpenBrowse(action.SourceElementId)) return;
                var recentReload = CreateBrowseReload();
                _model.Update(state => state with
                {
                    BrowseCollection = state.BrowseCollection.ToggleRecentlyPlayed(BrowseGames),
                    BrowseInitialFocusId = PlayniteLibraryActions.RecentlyPlayedFilter,
                    ActiveBrowseReload = recentReload,
                });
                ReloadQuery(retainCurrentItems: false);
                return;
            case PlayniteLibraryActions.CategoriesOpen:
                OpenCategories(action.SourceElementId);
                return;
            case PlayniteLibraryActions.CollectionPrevious:
                await SwitchCollectionAsync(
                        PlayniteLibraryCollectionDirection.Previous,
                        action.SourceElementId)
                    .ConfigureAwait(false);
                return;
            case PlayniteLibraryActions.CollectionNext:
                await SwitchCollectionAsync(
                        PlayniteLibraryCollectionDirection.Next,
                        action.SourceElementId)
                    .ConfigureAwait(false);
                return;
            case PlayniteLibraryActions.CategoriesBack:
                if (_navigation.Value.Route != PlayniteLibraryRoute.Categories) return;
                _model.Update(state => state with { PreferLibraryContentFocus = true });
                if (_navigation.Back(action.SourceElementId) == WidgetNavigationResult.Changed)
                {
                    await ReturnToLibraryAsync(preferContentFocus: true)
                        .ConfigureAwait(false);
                }
                return;
            case PlayniteLibraryActions.CategoryCreate:
                if (LifecycleState != WidgetLifecycleState.Interactive ||
                    _navigation.Value.Route != PlayniteLibraryRoute.Categories ||
                    action.CommittedText is null) return;
                await CreateCategoryAsync(action.CommittedText, cancellationToken)
                    .ConfigureAwait(false);
                return;
        }
        }
        finally
        {
            if (feedbackBeforeAction is not null &&
                !string.Equals(feedbackBeforeAction.ScopeId,
                    _navigation.Value.InputScopeId, StringComparison.Ordinal))
            {
                _actionFeedbackExpiry.Cancel();
                _model.Update(state => ReferenceEquals(
                        state.ActionFeedback, feedbackBeforeAction)
                    ? state with { ActionFeedback = null }
                    : state);
            }
        }
    }

    private bool TryResolveCategoryMembershipAction(
        string actionId,
        out string categoryId)
    {
        categoryId = string.Empty;
        if (!PlayniteLibraryActions.TryParseCategoryMembership(actionId, out var candidate))
            return false;
        lock (_gate)
        {
            if (!PresentationOrganizationLocked().Categories.Any(category =>
                    string.Equals(category.Id, candidate, StringComparison.Ordinal)))
                return false;
        }
        categoryId = candidate;
        return true;
    }

    private static string? NormalizeSearch(string value)
    {
        var normalized = string.Join(' ', value.Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length == 0 ? null : normalized;
    }

    private static bool SameCollectionQuery(
        PlayniteLibraryCollectionState left,
        PlayniteLibraryCollectionState right) =>
        left.Query == right.Query &&
        left.Selection == right.Selection &&
        left.FavoriteFilter == right.FavoriteFilter &&
        left.RecentlyPlayed == right.RecentlyPlayed;

    private ValueTask SelectSourceOptionAsync(WidgetActionEvent action)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive ||
            _navigation.Value.Route != PlayniteLibraryRoute.Browse ||
            !string.Equals(action.SourceElementId,
                PlayniteLibraryActions.SourceFilter, StringComparison.Ordinal))
            return ValueTask.CompletedTask;
        var local = _model.Value;
        string? source;
        if (string.Equals(action.ActionId,
                PlayniteLibraryActions.SourceAll, StringComparison.Ordinal))
        {
            source = null;
        }
        else
        {
            string[] choices;
            lock (_gate)
                choices = PlayniteLibrarySourceCatalog.SelectOptions(
                    PresentationOrganizationLocked().ProvenSources,
                    local.SourceObservations,
                    local.BrowseCollection.Query.SourceAttribution);
            source = choices.FirstOrDefault(choice => string.Equals(
                PlayniteLibraryActions.SourceOption(choice),
                action.ActionId,
                StringComparison.Ordinal));
            if (source is null) return ValueTask.CompletedTask;
        }
        ReplaceQuery(local.BrowseCollection.Query with { SourceAttribution = source },
            resetBrowseViewport: true,
            browseFocusId: PlayniteLibraryActions.SourceFilter);
        return ValueTask.CompletedTask;
    }

    private ValueTask SelectSortOptionAsync(WidgetActionEvent action)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive ||
            _navigation.Value.Route != PlayniteLibraryRoute.Browse ||
            _model.Value.BrowseCollection.RecentlyPlayed ||
            !string.Equals(action.SourceElementId,
                PlayniteLibraryActions.SortFilter, StringComparison.Ordinal))
            return ValueTask.CompletedTask;
        var sort = action.ActionId switch
        {
            PlayniteLibraryActions.SortDisplayName =>
                (WidgetAppLibrarySortOrder?)WidgetAppLibrarySortOrder.DisplayName,
            PlayniteLibraryActions.SortDisplayNameDescending =>
                WidgetAppLibrarySortOrder.DisplayNameDescending,
            PlayniteLibraryActions.SortSourceThenDisplayName =>
                WidgetAppLibrarySortOrder.SourceThenDisplayName,
            _ => null,
        };
        if (sort is null) return ValueTask.CompletedTask;
        ReplaceQuery(_model.Value.BrowseCollection.Query with { Sort = sort.Value },
            resetBrowseViewport: true,
            browseFocusId: PlayniteLibraryActions.SortFilter);
        return ValueTask.CompletedTask;
    }

    private void SelectCollection(string actionId)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive ||
            _navigation.Value.Route != PlayniteLibraryRoute.Library) return;
        PlayniteLibraryPrivateState organization;
        string[] provenSources;
        lock (_gate)
        {
            organization = PresentationOrganizationLocked();
            provenSources = ProvenSourcesLocked();
        }
        var update = _model.Update(state =>
        {
            var selected = PlayniteLibraryCollectionPolicy.Resolve(actionId,
                PlayniteLibraryCollectionPolicy.Options(
                    organization, provenSources, state.Collection.Selection));
            return selected is null || selected == state.Collection.Selection
                ? state
                : state with
                {
                    Collection = state.Collection.Select(selected, InstalledGames),
                };
        });
        if (!update.Changed) return;
        ReloadQuery(preserveContentFocus: true);
    }

    private void RequestContentEntry()
    {
        var scope = _navigation.Value.InputScopeId;
        _model.Update(state =>
        {
            var request = CreateFocusRequest().Id;
            return state with { ContentEntryRequestId = request, ContentEntryScopeId = scope };
        });
    }



    private bool TryOpenBrowse(string sourceElementId)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive) return false;
        if (_navigation.Value.Route == PlayniteLibraryRoute.Browse) return true;
        if (_navigation.Value.Route != PlayniteLibraryRoute.Library) return false;
        return _navigation.Navigate(PlayniteLibraryRoute.Browse, sourceElementId) ==
            WidgetNavigationResult.Changed;
    }

    private string[] ProvenSourcesLocked() =>
        _organization.ProvenSources.ToArray();

    private void ReplaceQuery(
        WidgetAppLibraryQuery query,
        bool force = false,
        bool resetBrowseViewport = false,
        string? browseFocusId = null)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive) return;
        var browseReload = resetBrowseViewport ? CreateBrowseReload() : null;
        var route = _navigation.Value.Route;
        var update = _model.Update(state => !force &&
                query == CollectionForRoute(route, state).Query
            ? state
            : ApplyCollectionForRoute(route, state, query) with
            {
                BrowseInitialFocusId = resetBrowseViewport
                    ? browseFocusId
                    : state.BrowseInitialFocusId,
                ActiveBrowseReload = resetBrowseViewport
                    ? browseReload
                    : state.ActiveBrowseReload,
            });
        if (!update.Changed) return;
        if (_navigation.Value.Route != PlayniteLibraryRoute.Hidden)
            ReloadQuery(retainCurrentItems: !resetBrowseViewport);
    }

    private WidgetOperationHandle? ReloadQuery(
        bool preserveContentFocus = false,
        bool retainCurrentItems = true)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive) return null;
        var route = _navigation.Value.RootRoute;
        Operations.Cancel("playnite-library.launch-lifecycle");
        _launchGeneration.Invalidate();
        _model.Update(state => state with
        {
            Status = "Applying library filters…",
            LaunchingSavedId = null,
            FixedRows = route == PlayniteLibraryRoute.Library
                ? PlayniteLibraryFixedRows.Empty
                : state.FixedRows,
            FixedRowsRevision = route == PlayniteLibraryRoute.Library
                ? state.FixedRowsRevision + 1
                : state.FixedRowsRevision,
            PreferLibraryContentFocus = route == PlayniteLibraryRoute.Library
                ? preserveContentFocus && state.PreferLibraryContentFocus
                : state.PreferLibraryContentFocus,
        });
        if (route == PlayniteLibraryRoute.Browse) return RefreshIndexedBrowse();
        if (!retainCurrentItems) RetireIndexedHome();
        return RefreshIndexedHome();
    }

    private PlayniteLibraryBrowseReload CreateBrowseReload() =>
        new(Interlocked.Increment(ref _browseReloadAttempt));

    private async Task ReloadQueryAsync(
        bool preserveContentFocus = false,
        bool retainCurrentItems = false)
    {
        var operation = ReloadQuery(preserveContentFocus, retainCurrentItems);
        if (operation is { } admitted)
            await admitted.Completion.ConfigureAwait(false);
    }

    private async Task ReturnToLibraryAsync(
        bool preferContentFocus = true,
        bool resetPresentation = true)
    {
        _model.Update(state => state with
        {
            FixedRows = resetPresentation ? PlayniteLibraryFixedRows.Empty : state.FixedRows,
            FixedRowsRevision = resetPresentation
                ? state.FixedRowsRevision + 1
                : state.FixedRowsRevision,
            ActiveCategoryId = resetPresentation ? null : state.ActiveCategoryId,
            PreferLibraryContentFocus = resetPresentation
                ? preferContentFocus
                : state.PreferLibraryContentFocus,
            BrowseInitialFocusId = resetPresentation ? null : state.BrowseInitialFocusId,
            ActiveBrowseReload = resetPresentation ? null : state.ActiveBrowseReload,
        });
        if (_navigation.Value.Route != PlayniteLibraryRoute.Library)
        {
            RefreshCatalogIfChanged();
            return;
        }
        var replacement = RefreshIndexedHome();
        await replacement.Completion.ConfigureAwait(false);
        _model.Update(state => state with { PendingRestoredSavedId = null });
    }

    private WidgetAppLibraryQuery EffectiveQueryLocked(
        PlayniteLibraryRoute route,
        PlayniteLibraryRenderState local)
    {
        var organization = PresentationOrganizationLocked();
        IEnumerable<string>? savedIds = null;
        if (route == PlayniteLibraryRoute.Browse && local.ActiveCategoryId is not null)
            savedIds = PlayniteLibraryCategoryPolicy.Find(
                organization, local.ActiveCategoryId)?.SavedIds ?? [];
        var collection = CollectionForRoute(route, local);
        if (collection.FavoriteFilter)
            savedIds = savedIds is null
                ? organization.FavoriteSavedIds
                : savedIds.Intersect(organization.FavoriteSavedIds,
                    StringComparer.Ordinal);
        if (collection.ManualFilter)
            savedIds = savedIds is null
                ? _organization.ManualSavedIds
                : savedIds.Intersect(_organization.ManualSavedIds, StringComparer.Ordinal);
        return collection.Query with
        {
            FavoriteSavedIds = savedIds?.Take(
                WidgetAppLibraryQuery.MaximumFavoriteSavedIds).ToArray() ?? [],
        };
    }

    private long QueryAuthorityGenerationLocked(PlayniteLibraryRoute route) =>
        route == PlayniteLibraryRoute.Browse
            ? _browseQueryAuthorityGeneration
            : _homeQueryAuthorityGeneration;

    private void RetireCurrentQueryAuthorityLocked(PlayniteLibraryRoute route)
    {
        if (route == PlayniteLibraryRoute.Browse)
            _browseQueryAuthorityGeneration++;
        else
            _homeQueryAuthorityGeneration++;
        _authorityRevision++;
        // Keep the last successful authority while new data is pending. Active
        // lifetime cancellation and the query generation still fence late work.
    }

    private void EnsureQueryAuthorityCurrent(
        PlayniteLibraryRoute route,
        long generation,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (generation == QueryAuthorityGenerationLocked(route)) return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        throw new OperationCanceledException("The Playnite query authority was retired.",
            cancellationToken);
    }

    private bool TryGetLivePlayniteAuthorityLocked(
        out PlayniteLibraryAuthorityProjection authority)
    {
        authority = _livePlayniteAuthority;
        return _hasLivePlayniteAuthority;
    }

    private bool TryPublishQueryAuthority(
        PlayniteLibraryRoute route,
        long generation,
        long authorityRevision,
        PlayniteLibraryAuthorityProjection authority,
        bool retainedLastGood,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentGeneration = QueryAuthorityGenerationLocked(route);
            if (generation == currentGeneration &&
                authorityRevision == _authorityRevision)
            {
                authority = ReconcileCreatedCategoryLocked(authority, retainedLastGood);
                _livePlayniteAuthority = authority;
                _presentationAuthority = authority;
                _hasLivePlayniteAuthority = true;
                _authorityRevision++;
                if (route != PlayniteLibraryRoute.Browse) ReprojectIndexedBrowseOrganization();
                if (route != PlayniteLibraryRoute.Library) ReprojectIndexedHomeOrganization();
                return true;
            }
            if (generation == currentGeneration) return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        throw new OperationCanceledException("The Playnite query authority was retired.",
            cancellationToken);
    }

    private void PublishAuthorityMutationLocked(
        PlayniteLibraryAuthorityProjection authority)
    {
        _livePlayniteAuthority = authority;
        _presentationAuthority = authority;
        _authorityRevision++;
        ReprojectIndexedBrowseOrganization();
        ReprojectIndexedHomeOrganization();
    }

    private void AdmitCreatedCategoryLocked(PlayniteLibraryCategory created)
    {
        if (!_hasLivePlayniteAuthority || _livePlayniteAuthority.Categories.Any(category =>
                string.Equals(category.Id, created.Id, StringComparison.Ordinal) ||
                string.Equals(category.Name, created.Name,
                    StringComparison.OrdinalIgnoreCase))) return;
        if (_livePlayniteAuthority.Categories.Count >=
            PlayniteLibraryPrivateState.MaximumCategories) return;
        _createdCategoriesPendingReconciliation.Add(created);
        PublishAuthorityMutationLocked(_livePlayniteAuthority with
        {
            Categories = _livePlayniteAuthority.Categories.Append(created)
                .OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(category => category.Id, StringComparer.Ordinal)
                .ToArray(),
        });
    }

    private PlayniteLibraryAuthorityProjection ReconcileCreatedCategoryLocked(
        PlayniteLibraryAuthorityProjection authority,
        bool retainedLastGood)
    {
        if (_createdCategoriesPendingReconciliation.Count == 0) return authority;
        if (!retainedLastGood)
        {
            _createdCategoriesPendingReconciliation.Clear();
            return authority;
        }
        var categories = authority.Categories.ToList();
        foreach (var created in _createdCategoriesPendingReconciliation)
        {
            if (categories.Count >= PlayniteLibraryPrivateState.MaximumCategories) break;
            if (categories.Any(category =>
                    string.Equals(category.Id, created.Id, StringComparison.Ordinal) ||
                    string.Equals(category.Name, created.Name,
                        StringComparison.OrdinalIgnoreCase))) continue;
            categories.Add(created);
        }
        return authority with
        {
            Categories = categories
                .OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(category => category.Id, StringComparer.Ordinal)
                .ToArray(),
        };
    }

    private async ValueTask LoadWarmStateAsync(CancellationToken cancellationToken)
    {
        await _stateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stored = await _application.ReadStateAsync(cancellationToken)
                .ConfigureAwait(false);
            var normalized = PlayniteLibraryOrganizationPolicy.Normalize(
                stored.Exists ? stored.Value : null);
            var revision = stored.Revision;
            if (stored.Exists && (ReferenceEquals(
                    normalized, PlayniteLibraryPrivateState.Empty) ||
                PlayniteLibraryCategoryPolicy.RequiresReset(stored.Value) ||
                PlayniteLibraryTitlePolicy.RequiresReset(stored.Value) ||
                stored.Value?.RecentSavedIds is { Count: > 0 }))
            {
                var reset = await PlayniteLibraryStateStore.SaveAsync(
                        state => PlayniteLibraryStateMutation.Apply(state),
                        (state, expected, token) => _application.WriteStateAsync(
                            state, expected, token),
                        token => _application.ReadStateAsync(token),
                        stored.Value!, stored.Revision, cancellationToken)
                    .ConfigureAwait(false);
                normalized = reset.State;
                revision = reset.Revision;
            }
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _organization = normalized;
                _stateRevision = revision;
                if (HomeState.Publication is null && normalized.Items.Count > 0)
                {
                    // Saved rows remain display-only logical items while the
                    // provider loads; do not expand them into the parent tree.
                    var warm = new PlayniteLibraryHomeQuery(PlayniteLibraryHomeQuery.Empty.Source,
                        normalized, PlayniteLibraryFixedRows.Empty, _model.Value.Collection.FavoriteFilter,
                        warmDisplayOnly: true);
                    var content = new PlayniteLibraryHomeContent(warm, actionsEnabled: false);
                    PublishHomeContent(content, replace: true);
                    UpdateHomeState(state => state with { Publication = content, Selection = _model.Value.Collection });
                }
            }
            if (HomeState.Publication is null && BrowseState.Publication is null)
                _model.Update(state => state with
                {
                    Status = normalized.Items.Count == 0
                        ? "Loading games…"
                        : $"Checking {normalized.Items.Count} saved display rows…",
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // A readiness probe cannot erase the retained non-authorizing
            // presentation projection. The current provider query remains the
            // only path that can replace it.
        }
        finally
        {
            _stateGate.Release();
        }
    }

    private async ValueTask<IReadOnlyList<PlayniteLibraryItem>> LoadHiddenRowsAsync(
        CancellationToken cancellationToken)
    {
        string[] hiddenSavedIds;
        lock (_gate)
            hiddenSavedIds = PresentationOrganizationLocked().ExcludedSavedIds
                .Distinct(StringComparer.Ordinal)
                .Take(PlayniteLibraryPrivateState.MaximumExcludedItems)
                .ToArray();
        if (hiddenSavedIds.Length == 0) return [];

        var requested = hiddenSavedIds.ToHashSet(StringComparer.Ordinal);
        var resolved = await _application.ResolveSavedAsync(
                hiddenSavedIds, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return resolved
            .Where(item => requested.Contains(item.SavedId) &&
                item.Presentation.Kind == WidgetAppLibraryKind.Game &&
                item.Presentation.Availability.State ==
                    WidgetAppLibraryAvailabilityState.Installed)
            .DistinctBy(item => item.SavedId, StringComparer.Ordinal)
            .Select(PlayniteLibraryItem.From)
            .ToArray();
    }

    public override ValueTask<WidgetArtworkSource?> OnResolveArtworkSourceAsync(WidgetArtworkHandle handle, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (handle.Value.StartsWith("playnite.capture.",StringComparison.Ordinal)) return ReadCaptureArtworkAsync(handle,token);
        if (handle.Value.StartsWith(PlayingAwards.ArtworkPrefix, StringComparison.Ordinal))
        {
            // Home remains rendered beneath Game Details, including during a late artwork read.
            var awards = _navigation.Value.RootRoute == PlayniteLibraryRoute.Library && PlayingId(_model.Value) is { } game
                ? VisiblePlayingAwards(game) : null;
            var badge = awards?.Badges.FirstOrDefault(b => b.LocalArtwork == handle);
            return ValueTask.FromResult<WidgetArtworkSource?>(badge?.Award.Icon is { } path
                ? new WidgetFileArtwork(path, handle.Value) : null);
        }
        if (handle.Value.StartsWith("playnite.progress.", StringComparison.Ordinal))
            return ValueTask.FromResult(ResolveProgressArtwork(handle));
        return _application.OwnsArtworkContent ? _application.ResolveArtworkSourceAsync(handle, token) : ValueTask.FromResult<WidgetArtworkSource?>(null);
    }

    public override ValueTask<WidgetEncodedArtwork?> OnResolveArtworkAsync(
        WidgetArtworkHandle handle,
        CancellationToken cancellationToken = default) =>
        _application.OwnsArtworkContent
            ? _application.ResolveArtworkAsync(handle, cancellationToken)
            : ValueTask.FromResult<WidgetEncodedArtwork?>(null);

    private async Task LaunchAsync(PlayniteLibraryGameTarget target, CancellationToken cancellationToken, string? approval = null)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive || !target.IsCurrent) return;
        var selected = target.Item;
        if (_model.Value.RunningGames?.Contains(selected.Value.SavedId) == true)
        {
            await ResumeGameAsync(selected.Value.SavedId, selected.Presentation.DisplayName, () => target.IsCurrent, cancellationToken);
            return;
        }
        if (PlayniteLibraryAvailabilityPresentation.IsUninstalled(selected))
        {
            ShowActionToast("Game not installed",
                "Open Playnite and install this game first. Then refresh your library here.", succeeded: false);
            return;
        }
        var generationReady = new TaskCompletionSource<long>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = Operations.RunSingleFlight(
            "playnite-library.launch-lifecycle",
            context => new ValueTask(LaunchAfterAdmissionAsync(
                target, approval, generationReady.Task,
                context.CancellationToken, cancellationToken)),
            WidgetOperationLifetime.Active);
        if (!_launchGeneration.CompleteAdmission(handle, generationReady)) return;
        await handle.Completion.ConfigureAwait(false);
    }

    private async Task LaunchAfterAdmissionAsync(
        PlayniteLibraryGameTarget target, string? approval,
        Task<long> generationReady,
        CancellationToken activeLifetime,
        CancellationToken requestCancellation)
    {
        var generation = await generationReady.WaitAsync(activeLifetime).ConfigureAwait(false);
        await LaunchCoreAsync(target, approval, generation, activeLifetime, requestCancellation)
            .ConfigureAwait(false);
    }

    private async Task LaunchCoreAsync(
        PlayniteLibraryGameTarget target, string? approval,
        long generation,
        CancellationToken activeLifetime,
        CancellationToken requestCancellation)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive || !target.IsCurrent) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            requestCancellation, activeLifetime);
        var selected = target.Item;
        try
        {
            target.SelectAnchor();
            lock (_gate)
            {
                RemoveLaunchStateLocked(selected.Value.SavedId);
            }
            _model.Update(state => state with
            {
                LaunchingSavedId = selected.Value.SavedId,
                Status = $"Launching {selected.Value.Presentation.DisplayName}…",
            });
            var resolved = await _application.ResolveSavedAsync(
                    [selected.Value.SavedId], lifetime.Token).ConfigureAwait(false);
            var current = resolved.SingleOrDefault(item => string.Equals(
                item.SavedId, selected.Value.SavedId, StringComparison.Ordinal));
            var stillCurrent = target.IsCurrent;
            if (current is null || !stillCurrent ||
                current.Presentation.Availability.State !=
                    WidgetAppLibraryAvailabilityState.Installed ||
                !current.Presentation.Availability.IsLaunchable ||
                !current.Presentation.Capabilities.Supports(WidgetAppLibraryAction.Launch))
                throw new WidgetCapabilityException(
                    "app_not_found", "The selected game is no longer available.");
            var launch = await _application.LaunchFromWidgetAsync(current.AppId, HostServices,
                () => LifecycleState == WidgetLifecycleState.Interactive && _launchGeneration.IsCurrent(generation) && target.IsCurrent,
                lifetime.Token, approval, () =>
                {
                    lock (_gate)
                    {
                        if (!_launchGeneration.IsCurrent(generation) || !target.IsCurrent || LifecycleState != WidgetLifecycleState.Interactive) return;
                        _model.Update(state => state with { LaunchSplash = PlayniteLibraryItem.From(current) });
                    }
                    Invalidate();
                }).ConfigureAwait(false);
            if (launch.Conflict is { } conflict)
            {
                lock (_gate)
                    if (_launchGeneration.IsCurrent(generation) && target.IsCurrent && LifecycleState == WidgetLifecycleState.Interactive)
                        _model.Update(state => state with { LaunchPrompt = new(target, conflict, generation) });
                return;
            }
            var observation = launch.Observation;
            var accepted = false;
            lock (_gate)
            {
                if (_launchGeneration.IsCurrent(generation) &&
                    target.IsCurrent)
                {
                    var modelUpdate = _model.Update(state =>
                        !target.IsCurrent
                            ? (state, false)
                            : (state with
                            {
                                Status = observation.State == WidgetAppLaunchObservationState.Running && state.RunningGames is not null ? state.Status : launch.Message ?? LaunchStatus(
                                    selected.Value.Presentation.DisplayName,
                                    observation.State),
                            }, true));
                    accepted = modelUpdate.Result;
                    if (accepted && !(observation.State == WidgetAppLaunchObservationState.Running && _model.Value.RunningGames is not null))
                        SetLaunchStateLocked(selected.Value.SavedId,
                            ToLaunchState(observation.State));
                }
            }
            if (accepted && launch.Message is not null)
                ShowActionToast(selected.Value.Presentation.DisplayName, launch.Message, succeeded: false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            if (requestCancellation.IsCancellationRequested) throw;
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                if (_launchGeneration.IsCurrent(generation) && target.IsCurrent)
                {
                    var modelUpdate = _model.Update(state =>
                        !target.IsCurrent
                            ? (state, false)
                            : (state with
                            {
                                Status = $"Failed · {LaunchError(exception)}",
                            }, true));
                    if (modelUpdate.Result)
                        SetLaunchStateLocked(
                            selected.Value.SavedId, PlayniteLibraryLaunchState.Failed);
                }
            }
        }
        finally
        {
            lock (_gate)
                if (_launchGeneration.IsCurrent(generation))
                {
                    var hadSplash = _model.Value.LaunchSplash is not null;
                    _model.Update(state => state with { LaunchingSavedId = null, LaunchSplash = null });
                    if (hadSplash && LifecycleState == WidgetLifecycleState.Interactive)
                        RefreshCatalogIfChanged();
                }
            Invalidate();
        }
    }

    private void SetLaunchStateLocked(string savedId, PlayniteLibraryLaunchState state)
    {
        RemoveLaunchStateLocked(savedId);
        _launchStates[savedId] = state;
        _launchStateRecency.AddLast(savedId);
        while (_launchStates.Count > MaximumRetainedLaunchStates)
            RemoveLaunchStateLocked(_launchStateRecency.First!.Value);
        UpdateIndexedHomePresentation();
        UpdateIndexedBrowsePresentation();
    }

    private void RemoveLaunchStateLocked(string savedId)
    {
        _launchStates.Remove(savedId);
        var node = _launchStateRecency.Find(savedId);
        if (node is not null) _launchStateRecency.Remove(node);
    }

    private static PlayniteLibraryLaunchState ToLaunchState(
        WidgetAppLaunchObservationState state) => state switch
        {
            WidgetAppLaunchObservationState.RequestAccepted =>
                PlayniteLibraryLaunchState.RequestAccepted,
            WidgetAppLaunchObservationState.LauncherStarted =>
                PlayniteLibraryLaunchState.LauncherStarted,
            WidgetAppLaunchObservationState.Running => PlayniteLibraryLaunchState.Running,
            WidgetAppLaunchObservationState.Ended => PlayniteLibraryLaunchState.Ended,
            _ => PlayniteLibraryLaunchState.RequestAccepted,
        };

    private static string LaunchStatus(
        string displayName,
        WidgetAppLaunchObservationState state) => state switch
        {
            WidgetAppLaunchObservationState.RequestAccepted =>
                $"Request accepted · {displayName}",
            WidgetAppLaunchObservationState.LauncherStarted =>
                $"Launcher started · {displayName}",
            WidgetAppLaunchObservationState.Running => $"Running · {displayName}",
            WidgetAppLaunchObservationState.Ended => $"Ended · {displayName}",
            _ => $"Request accepted · {displayName}",
        };

    private async Task ToggleFavoriteAsync(
        PlayniteLibraryGameTarget target,
        CancellationToken cancellationToken)
    {
        if (!target.IsCurrent) return;
        var display = target.Display;
        bool favorite;
        lock (_gate)
        {
            if (!TryGetLivePlayniteAuthorityLocked(out var authority)) return;
            favorite = !authority.FavoriteGameIds.Contains(
                display.SavedId, StringComparer.Ordinal);
        }
        _model.Update(state => state with { OrganizationBusy = true });
        var applied = false;
        string? status = null;
        try
        {
            applied = await _application.SetFavoriteAsync(
                    display.SavedId, favorite, cancellationToken).ConfigureAwait(false) is not null;
            if (applied)
                lock (_gate)
                {
                    if (!TryGetLivePlayniteAuthorityLocked(out var authority))
                    {
                        applied = false;
                        return;
                    }
                    var values = authority.FavoriteGameIds
                        .Where(value => value != display.SavedId).ToList();
                    if (favorite) values.Add(display.SavedId);
                    PublishAuthorityMutationLocked(authority with
                    {
                        FavoriteGameIds = values,
                    });
                    status = favorite
                        ? $"Favorited {display.DisplayName}"
                        : $"Removed {display.DisplayName} from favorites";
                }
        }
        finally
        {
            _model.Update(state => state with
            {
                OrganizationBusy = false,
                Status = status ?? state.Status,
            });
        }
        if (applied) await RefreshLoadedFavoriteQueriesAsync().ConfigureAwait(false);
    }

    private async Task RefreshLoadedFavoriteQueriesAsync()
    {
        var state = _model.Value;
        var refreshes = new List<WidgetOperationHandle>(2);
        if (state.Collection.FavoriteFilter &&
            IndexedHomeStatus.Status != WidgetPagedResourceStatus.NotLoaded)
            refreshes.Add(RefreshIndexedHome());
        if (state.BrowseCollection.FavoriteFilter &&
            IndexedBrowseStatus.Status != WidgetPagedResourceStatus.NotLoaded)
            refreshes.Add(RefreshIndexedBrowse());
        foreach (var refresh in refreshes)
            await refresh.Completion.ConfigureAwait(false);
    }

    private async Task RestoreHiddenAsync(
        string sourceElementId,
        CancellationToken cancellationToken)
    {
        await Operations.WhenIdleAsync(IndexedHomeOperation, cancellationToken).ConfigureAwait(false);
        if (LifecycleState != WidgetLifecycleState.Interactive ||
            _navigation.Value.Route != PlayniteLibraryRoute.Hidden) return;
        PlayniteLibraryDisplayItem? display;
        lock (_gate)
        {
            if (!TryGetLivePlayniteAuthorityLocked(out var authority)) return;
            var savedId = authority.HiddenGameIds.FirstOrDefault(candidate =>
                string.Equals(PlayniteLibraryIdentity.FocusId(
                        "hidden", PlayniteLibraryIdentity.Key(candidate)), sourceElementId,
                    StringComparison.Ordinal));
            display = savedId is null ? null : DisplayForSavedLocked(savedId);
        }
        if (display is not null) await SetHiddenAsync(display, false, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> SetHiddenAsync(PlayniteLibraryDisplayItem display, bool hidden,
        CancellationToken cancellationToken)
    {
        _model.Update(state => state with { OrganizationBusy = true });
        var applied = false;
        string? status = null;
        try
        {
            applied = await _application.SetHiddenAsync(
                    display.SavedId, hidden, cancellationToken).ConfigureAwait(false) is not null;
            if (applied)
                lock (_gate)
                {
                    if (!TryGetLivePlayniteAuthorityLocked(out var authority))
                    {
                        applied = false;
                        return false;
                    }
                    var values = authority.HiddenGameIds
                        .Where(value => value != display.SavedId).ToList();
                    if (hidden) values.Add(display.SavedId);
                    PublishAuthorityMutationLocked(authority with { HiddenGameIds = values });
                    status = hidden
                        ? $"Hidden {display.DisplayName}"
                        : $"Restored {display.DisplayName}";
                }
        }
        finally
        {
            _model.Update(state => state with
            {
                OrganizationBusy = false,
                Status = status ?? state.Status,
            });
        }
        if (applied)
        {
            if (!hidden)
                _model.Update(state => state with
                {
                    PendingRestoredSavedId = display.SavedId,
                });
            if (hidden || _navigation.Value.Route != PlayniteLibraryRoute.Hidden)
                await ReloadQueryAsync().ConfigureAwait(false);
        }
        return applied;
    }

    private async Task<string?> SetCompletionStatusAsync(
        PlayniteLibraryGameTarget target, string selectedStatus,
        CancellationToken cancellationToken)
    {
        if (!target.IsCurrent) return null;
        var display = target.Display;
        _model.Update(state => state with { OrganizationBusy = true });
        var status = "Completion status could not be changed. Refresh and try again.";
        try
        {
            var changed = await _application.SetCompletionStatusAsync(
                    display.SavedId, selectedStatus, cancellationToken).ConfigureAwait(false);
            if (changed is null) return null;
            lock (_gate)
            {
                if (!TryGetLivePlayniteAuthorityLocked(out var authority)) return null;
                var values = new Dictionary<string, string?>(
                    authority.CompletionStatuses, StringComparer.Ordinal)
                {
                    [display.SavedId] = selectedStatus,
                };
                PublishAuthorityMutationLocked(authority with
                {
                    CompletionStatuses = values,
                });
                status = $"Completion · {selectedStatus}";
            }
            return selectedStatus;
        }
        finally
        {
            _model.Update(state => state with
            {
                OrganizationBusy = false,
                Status = status,
            });
        }
    }

    private async Task ToggleManualAsync(
        string sourceElementId,
        CancellationToken cancellationToken)
    {
        var item = CurrentCollectionSnapshot.Items.FirstOrDefault(candidate => string.Equals(
            PlayniteLibraryIdentity.FocusId("add", candidate.Key), sourceElementId,
            StringComparison.Ordinal));
        if (item is null) return;
        if (item.Presentation.Kind == WidgetAppLibraryKind.Game)
        {
            _model.Update(state => state with
            {
                Status = "Games are included automatically",
            });
            return;
        }
        await SetManualCurrentAsync(item.Value, cancellationToken).ConfigureAwait(false);
    }

    private async Task SetManualCurrentAsync(
        WidgetAppLibraryItem item,
        CancellationToken cancellationToken)
    {
        if (item.Presentation.Kind == WidgetAppLibraryKind.Game)
        {
            _model.Update(state => state with
            {
                Status = "Games are included automatically",
            });
            return;
        }
        var display = new PlayniteLibraryDisplayItem(item.SavedId,
            item.Presentation.DisplayName, item.Presentation.Source.DisplayName);
        bool included;
        lock (_gate)
        {
            if (_organization.ExcludedSavedIds.Contains(
                    display.SavedId, StringComparer.Ordinal))
            {
                _model.Update(state => state with
                {
                    Status = "App is already retained in the library",
                });
                return;
            }
            included = _organization.ManualSavedIds.Contains(
                display.SavedId, StringComparer.Ordinal);
        }
        await MutateOrganizationAsync(
            state => PlayniteLibraryOrganizationPolicy.SetManual(state, display, !included),
            included ? $"Removed {display.DisplayName}" : $"Added {display.DisplayName}",
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> MutateOrganizationAsync(
        Func<PlayniteLibraryPrivateState, PlayniteLibraryStateMutation> apply,
        string success,
        CancellationToken cancellationToken,
        string failure = "Organization change was not saved")
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, ActiveCancellationToken);
        _model.Update(state => state with { OrganizationBusy = true });
        var result = PlayniteLibraryPersistenceResult.PolicyRejected;
        try
        {
            result = await SaveStateAsync(apply, lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            if (cancellationToken.IsCancellationRequested) throw;
        }
        finally
        {
            _model.Update(state => state with
            {
                OrganizationBusy = false,
                Status = LifecycleState is WidgetLifecycleState.Visible or
                    WidgetLifecycleState.Interactive
                    ? result.Saved ? success : PersistenceDiagnostic(result, failure)
                    : state.Status,
            });
        }
        return result.Saved;
    }

    private async Task<PlayniteLibraryPersistenceResult> SaveStateAsync(
        Func<PlayniteLibraryPrivateState, PlayniteLibraryStateMutation> apply,
        CancellationToken cancellationToken)
    {
        await _stateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PlayniteLibraryPrivateState baseline;
            long revision;
            lock (_gate)
            {
                baseline = _organization;
                revision = _stateRevision;
            }
            var saved = await PlayniteLibraryStateStore.SaveAsync(
                    apply,
                    (state, expected, token) => _application.WriteStateAsync(
                        state, expected, token),
                    token => _application.ReadStateAsync(token),
                    baseline,
                    revision,
                    cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                _organization = saved.State;
                _stateRevision = saved.Revision;
                ReprojectIndexedBrowseOrganization();
                ReprojectIndexedHomeOrganization();
            }
            return saved.Saved
                ? PlayniteLibraryPersistenceResult.SavedResult
                : PlayniteLibraryPersistenceResult.PolicyRejected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (WidgetCapabilityException exception)
        {
            return new(PlayniteLibraryPersistenceOutcome.CapabilityFailure,
                exception.ErrorCode);
        }
        catch (Exception)
        {
            return PlayniteLibraryPersistenceResult.UnexpectedFailure;
        }
        finally
        {
            _stateGate.Release();
        }
    }

    internal static string PersistenceDiagnostic(
        PlayniteLibraryPersistenceResult result,
        string rejectedMessage) => result.Outcome switch
        {
            PlayniteLibraryPersistenceOutcome.PolicyRejected => rejectedMessage,
            PlayniteLibraryPersistenceOutcome.CapabilityFailure
                when result.Code == "state_conflict" =>
                "Organization changed elsewhere; try again",
            PlayniteLibraryPersistenceOutcome.CapabilityFailure =>
                "Organization could not be saved",
            PlayniteLibraryPersistenceOutcome.UnexpectedFailure =>
                "Organization could not be saved",
            _ => rejectedMessage,
        };


    private PlayniteLibraryGameTarget? CaptureActionTarget(string sourceElementId)
    {
        if (sourceElementId is PlayniteLibraryDetailsPresentation.PlayId or PlayniteLibraryDetailsPresentation.OptionsId or PlayniteLibraryDetailsPresentation.FavoriteId &&
            _model.Value.DetailsCapturedTarget is { } captured)
            return captured.IsCurrent ? captured : null;
        if (_navigation.Value.Route == PlayniteLibraryRoute.Browse)
            return CaptureIndexedBrowseTarget(sourceElementId);
        return CaptureIndexedHomeTarget(sourceElementId);
    }

    private PlayniteLibraryPresentationState CapturePresentationStateLocked(
        PlayniteLibraryRoute route,
        PlayniteLibraryRenderState local)
    {
        var organization = PlayniteLibraryTitlePolicy.Project(
            PresentationOrganizationLocked());
        var gameCount = route == PlayniteLibraryRoute.Browse ? local.BrowseGameCount : local.HomeGameCount;
        var sourceCollection = route switch
        {
            PlayniteLibraryRoute.Browse => IndexedBrowseStatus,
            _ => IndexedHomeStatus,
        };
        var collection = sourceCollection with
        {
            Items = sourceCollection.Items.Select(item => item.WithProjectedValue(
                PlayniteLibraryTitlePolicy.Project(_organization, item.Value))).ToArray(),
        };
        var fixedRows = new PlayniteLibraryFixedRows(
            local.FixedRows.Recent.Select(item => item.WithProjectedValue(
                PlayniteLibraryTitlePolicy.Project(_organization, item.Value))).ToArray(),
            local.FixedRows.Manual.Select(item => item.WithProjectedValue(
                PlayniteLibraryTitlePolicy.Project(_organization, item.Value))).ToArray(),
            local.FixedRows.TitleMatches.Select(item => item.WithProjectedValue(
                PlayniteLibraryTitlePolicy.Project(_organization, item.Value))).ToArray());
        var actionFeedback = local.ActionFeedback;
        var ownedActionFeedback = actionFeedback is { } candidate &&
            string.Equals(candidate.ScopeId, _navigation.Value.InputScopeId,
                StringComparison.Ordinal)
            ? candidate
            : null;
        return new(
        collection,
        organization,
        StatusLocked(sourceCollection, local),
        local.LaunchingSavedId,
        new Dictionary<string, PlayniteLibraryLaunchState>(
            EffectiveLaunchStates(), StringComparer.Ordinal),
        local.OrganizationBusy,
        LifecycleState == WidgetLifecycleState.Interactive,
        route == PlayniteLibraryRoute.Hidden
            ? local.HiddenQuery
            : CollectionForRoute(route, local).Query,
        CollectionForRoute(route, local).RecentlyPlayed,
        CollectionForRoute(route, local).FavoriteFilter,
        route,
        fixedRows,
        _hiddenRows.Snapshot.Value ?? [],
        local.SourceObservations)
    {
        ActiveCategoryId = local.ActiveCategoryId,
        SetupRequired = local.SetupRequired,
        HomeWarmDisplayOnly = route == PlayniteLibraryRoute.Library && local.IndexedHome.Publication?.Query.IsWarmDisplayOnly == true,
        SearchFocusPending = local.SearchFocusPending,
        SearchExpanded = local.SearchExpanded,
        BrowseInitialFocusId = local.BrowseInitialFocusId,
        MatchingGameCount = gameCount?.Generation == QueryAuthorityGenerationLocked(route)
            ? gameCount.Count : null,
        BrowseRetained = route == PlayniteLibraryRoute.Browse &&
            local.ActiveBrowseReload is not null && BrowseState.Publication is not null,
        Collections = PlayniteLibraryCollectionPolicy.Options(
            organization, ProvenSourcesLocked(),
            CollectionForRoute(route, local).Selection),
        CompletionStatuses = _presentationAuthority.CompletionStatuses,
        ActionFeedback = ownedActionFeedback?.Message,
        ActionFeedbackTitle = ownedActionFeedback?.Title,
        ActionFeedbackSucceeded = ownedActionFeedback?.Succeeded == true,
        SuggestionSource = route == PlayniteLibraryRoute.Browse ? PrepareGameSuggestions() : null,
    };
    }

    private PlayniteLibraryPrivateState PresentationOrganizationLocked(
        PlayniteLibraryAuthorityProjection? authority = null)
    {
        authority ??= _presentationAuthority;
        return
        _organization with
        {
            FavoriteSavedIds = authority.FavoriteGameIds,
            ExcludedSavedIds = authority.HiddenGameIds,
            Categories = authority.Categories,
        };
    }

    private void OpenDetails(PlayniteLibraryItem item,
        PlayniteLibraryGameTarget? capturedTarget = null, WidgetActionEvent? openingAction = null,
        PlayniteDetailsExtras? initialDetails = null)
    {
        var origin = _navigation.Value.Route == PlayniteLibraryRoute.GameDetails ? _model.Value.DetailsParent : _navigation.Value;
        if (_navigation.Value.Route != PlayniteLibraryRoute.GameDetails)
        {
            var result = openingAction?.FocusedCollectionItem is { } target && openingAction.InputScopeId is not null
                ? _navigation.PushFromCollectionAction(PlayniteLibraryRoute.GameDetails, openingAction,
                    target.CollectionId == HomeActivityList ? homePosts.Descriptor :
                    _navigation.Value.Route == PlayniteLibraryRoute.Browse ? _indexedBrowse.Descriptor : _indexedHome.Descriptor)
                : _navigation.Push(PlayniteLibraryRoute.GameDetails, openingAction?.FocusedElementId ?? openingAction?.SourceElementId);
            if (result != WidgetNavigationResult.Changed) return;
        }
        CancelDetailsOperations();
        var tab = initialDetails?.Tab ?? PlayniteDetailsTab.Description;
        var generation = _model.Value.DetailsGeneration + 1;
        _model.Update(state => state with
        {
            DetailsParent = origin, DetailsItem = item, DetailsGeneration = generation,
            DetailsCapturedTarget = capturedTarget,
            DetailsOpening = state.DetailsOpening + 1,
            DetailsLoading = initialDetails?.Full is null, DetailsError = null,
            DetailsExtras = initialDetails ?? new() { Tab = tab },
        });
        if (initialDetails?.CaptureViewerFromHome == true) return;
        if (initialDetails?.Full is null) LoadDetailsOverview(item, generation);
        else LoadStoreMedia(_model.Value, _navigation.Value.RouteCancellationToken);
        LoadCompletionStatuses();
        LoadDetailsSection(tab);
    }

    private void LoadDetailsOverview(PlayniteLibraryItem item, long generation)
    {
        var routeLifetime = _navigation.Value.RouteCancellationToken;
        var operation = Operations.RunLatest("playnite-library.details", async context =>
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(
                context.CancellationToken, routeLifetime);
            try
            {
                var full = await _application.GetGameDetailsAsync(item.Value.SavedId, lifetime.Token)
                    .ConfigureAwait(false);
                lifetime.Token.ThrowIfCancellationRequested();
                _model.Update(state => state.DetailsGeneration != generation || state.DetailsItem is null
                    ? state : state with
                    {
                        DetailsItem = full is null ? item : PlayniteLibraryItem.From(full.Item),
                        DetailsExtras = state.DetailsExtras with { Full = full },
                        DetailsLoading = false,
                        DetailsError = full is null ? "This game is no longer available from Playnite." : null,
                    });
                var current = _model.Value;
                if (current.DetailsGeneration == generation && !lifetime.IsCancellationRequested)
                    LoadStoreMedia(current, routeLifetime);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception)
            {
                _model.Update(state => state.DetailsGeneration != generation || state.DetailsItem is null
                    ? state : state with { DetailsLoading = false, DetailsError = "Game details could not be loaded." });
            }
        }, WidgetOperationLifetime.Active);
        if (!operation.IsAccepted)
            _model.Update(state => state.DetailsGeneration != generation || state.DetailsItem is null
                ? state : state with { DetailsLoading = false, DetailsError = "Game details could not be loaded." });
    }

    internal async Task WhenDetailsIdleAsync(CancellationToken cancellationToken = default)
    {
        await Task.WhenAll(Operations.WhenIdleAsync("playnite-library.details", cancellationToken),
            Operations.WhenIdleAsync("playnite-library.details.achievements", cancellationToken),
            Operations.WhenIdleAsync("playnite-library.details.activity", cancellationToken),
            relatedCaptures.WhenIdleAsync(cancellationToken),
            timelineCaptures.WhenIdleAsync(cancellationToken),
            capturePicker.WhenIdleAsync(cancellationToken),
            Operations.WhenIdleAsync("playnite-library.details.operation", cancellationToken),
            Operations.WhenIdleAsync("playnite-library.details.statuses", cancellationToken));
        await storeMedia.WhenIdleAsync(cancellationToken);
        await sessionAnalysis.WhenIdleAsync(cancellationToken);
    }

    private void OpenCategories(string sourceElementId)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive ||
            _navigation.Value.Route is not (PlayniteLibraryRoute.Library or
                PlayniteLibraryRoute.Browse)) return;
        _model.Update(state => state with
        {
            PreferLibraryContentFocus = false,
            BrowseInitialFocusId = null,
            ActiveBrowseReload = null,
        });
        _navigation.Push(PlayniteLibraryRoute.Categories, sourceElementId);
    }

    private void OpenCategory(string categoryId, string sourceElementId)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive) return;
        if (_navigation.Value.Route == PlayniteLibraryRoute.Browse)
        {
            SelectBrowseCategory(categoryId, sourceElementId);
            return;
        }
        if (_navigation.Value.Route != PlayniteLibraryRoute.Categories) return;
        if (_navigation.Back(sourceElementId) != WidgetNavigationResult.Changed) return;
        if (_navigation.Navigate(PlayniteLibraryRoute.Browse, sourceElementId) is not
            (WidgetNavigationResult.Changed or WidgetNavigationResult.Unchanged)) return;
        SelectBrowseCategory(categoryId, sourceElementId);
    }

    private void SelectBrowseCategory(string? categoryId, string sourceElementId)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive ||
            _navigation.Value.Route != PlayniteLibraryRoute.Browse) return;
        lock (_gate)
            if (categoryId is not null && PlayniteLibraryCategoryPolicy.Find(
                    PresentationOrganizationLocked(), categoryId) is null) return;
        var local = _model.Value;
        if (string.Equals(local.ActiveCategoryId, categoryId, StringComparison.Ordinal)) return;
        var reload = CreateBrowseReload();
        _model.Update(state => state with
        {
            ActiveCategoryId = categoryId,
            BrowseCollection = state.BrowseCollection.Reset(BrowseGames),
            BrowseInitialFocusId = PlayniteLibraryActions.CategoryFilter,
            ActiveBrowseReload = reload,
        });
        ReloadQuery(retainCurrentItems: false);
    }

    private async Task CreateCategoryAsync(
        string name,
        CancellationToken cancellationToken)
    {
        var normalized = PlayniteLibraryCategoryPolicy.NormalizeName(name);
        if (normalized is null)
        {
            var message =
                $"Category name must be 1–{PlayniteLibraryPrivateState.MaximumCategoryNameLength} characters";
            _model.Update(state => state with { Status = message });
            ShowActionFeedback(message, succeeded: false);
            return;
        }
        lock (_gate)
        {
            if (!_hasLivePlayniteAuthority) return;
        }
        _model.Update(state => state with
        {
            OrganizationBusy = true,
            ActionFeedback = null,
        });
        string? status = null;
        try
        {
            var created = await _application.CreateCategoryAsync(
                    normalized, cancellationToken).ConfigureAwait(false);
            if (created is not null)
                await RefreshIndexedHome().Completion.ConfigureAwait(false);
            lock (_gate)
            {
                if (created is not null) AdmitCreatedCategoryLocked(created);
                status = created is null
                    ? "Category was not created"
                    : $"Created category {normalized}";
            }
        }
        finally
        {
            _model.Update(state => state with
            {
                OrganizationBusy = false,
                Status = status ?? state.Status,
            });
            if (status is not null)
                ShowActionFeedback(status, status.StartsWith(
                    "Created category ", StringComparison.Ordinal));
        }
    }

    private async Task ToggleCategoryMembershipAsync(
        string categoryId,
        PlayniteLibraryGameTarget target,
        CancellationToken cancellationToken)
    {
        if (LifecycleState != WidgetLifecycleState.Interactive || !target.IsCurrent) return;
        var display = target.Display;
        string? categoryName;
        lock (_gate)
        {
            if (!TryGetLivePlayniteAuthorityLocked(out var authority)) return;
            var category = PlayniteLibraryCategoryPolicy.Find(
                PresentationOrganizationLocked(authority), categoryId);
            categoryName = category?.Name;
        }
        if (categoryName is null) return;
        var included = false;
        lock (_gate)
        {
            if (!TryGetLivePlayniteAuthorityLocked(out var authority)) return;
            included = PlayniteLibraryCategoryPolicy.Find(
                    PresentationOrganizationLocked(authority), categoryId) is { } category &&
                PlayniteLibraryCategoryPolicy.Contains(category, display.SavedId);
        }
        _model.Update(state => state with
        {
            OrganizationBusy = true,
            ActionFeedback = null,
        });
        string? status = null;
        try
        {
            var changed = await _application.SetCategoryMembershipAsync(
                    display.SavedId, categoryName, !included, cancellationToken)
                .ConfigureAwait(false);
            if (changed is null)
            {
                status = "Playnite did not accept the category change";
            }
            else
            {
                await RefreshCollection(_navigation.Value.Route).Completion.ConfigureAwait(false);
                if (_navigation.Value.RootRoute == PlayniteLibraryRoute.Library &&
                    string.Equals(_model.Value.ActiveCategoryId, categoryId,
                        StringComparison.Ordinal))
                {
                    await RefreshIndexedBrowse().Completion.ConfigureAwait(false);
                }
                lock (_gate)
                {
                    var confirmedCategory = PlayniteLibraryCategoryPolicy.Find(
                        PresentationOrganizationLocked(), categoryId);
                    var confirmedIncluded = confirmedCategory is not null &&
                        PlayniteLibraryCategoryPolicy.Contains(
                            confirmedCategory, display.SavedId);
                    status = confirmedIncluded == !included
                        ? included
                        ? $"Removed {display.DisplayName} from {categoryName}"
                        : $"Added {display.DisplayName} to {categoryName}"
                        : "Playnite did not confirm the category change";
                }
            }
        }
        finally
        {
            _model.Update(state => state with
            {
                OrganizationBusy = false,
                Status = status ?? state.Status,
            });
            if (status is not null)
                ShowActionFeedback(status,
                    status.StartsWith("Added ", StringComparison.Ordinal) ||
                    status.StartsWith("Removed ", StringComparison.Ordinal));
        }
    }

    private void ShowActionFeedback(string message, bool succeeded) =>
        ShowActionToast(succeeded ? "Categories updated" : "Category update failed", message, succeeded);

    private void ShowActionToast(string title, string message, bool succeeded)
    {
        var route = _navigation.Value;
        var scopeId = route.InputScopeId;
        var feedback = new PlayniteLibraryActionFeedback(
            title, message, succeeded, scopeId);
        _model.Update(state => state with { ActionFeedback = feedback });
        _ = _actionFeedbackExpiry.ScheduleLatest(
            UI.DefaultToastDuration,
            () => _model.Update(state =>
                ReferenceEquals(state.ActionFeedback, feedback)
                    ? state with { ActionFeedback = null }
                    : state),
            route.RouteCancellationToken);
    }

    private ValueTask SwitchCollectionAsync(
        PlayniteLibraryCollectionDirection direction,
        string sourceElementId)
    {
        var route = _navigation.Value.Route;
        if (LifecycleState != WidgetLifecycleState.Interactive ||
            route is not (PlayniteLibraryRoute.Library or PlayniteLibraryRoute.Browse))
            return ValueTask.CompletedTask;

        PlayniteLibraryPrivateState organization;
        string? currentCategoryId;
        var local = _model.Value;
        lock (_gate)
        {
            if (local.OrganizationBusy) return ValueTask.CompletedTask;
            organization = PresentationOrganizationLocked();
            currentCategoryId = route == PlayniteLibraryRoute.Browse
                ? local.ActiveCategoryId
                : null;
        }
        if (organization.Categories.Count == 0) return ValueTask.CompletedTask;
        var targetCategoryId = PlayniteLibraryCategoryPolicy.Cycle(
            organization.Categories, currentCategoryId, direction);

        Operations.Cancel("playnite-library.launch-lifecycle");
        if (targetCategoryId is null)
        {
            if (route != PlayniteLibraryRoute.Browse) return ValueTask.CompletedTask;
            SelectBrowseCategory(null, sourceElementId);
            return ValueTask.CompletedTask;
        }

        if (PlayniteLibraryCategoryPolicy.Find(organization, targetCategoryId) is null)
                return ValueTask.CompletedTask;
        if (route == PlayniteLibraryRoute.Library)
        {
            if (_navigation.Navigate(PlayniteLibraryRoute.Browse, sourceElementId) !=
                    WidgetNavigationResult.Changed)
                return ValueTask.CompletedTask;
        }
        SelectBrowseCategory(targetCategoryId, sourceElementId);
        return ValueTask.CompletedTask;
    }

    private PlayniteLibraryDisplayItem? DisplayForSavedLocked(string savedId) =>
        _organization.Items.FirstOrDefault(item => item.SavedId == savedId) ??
        (_hiddenRows.Snapshot.Value ?? []).Where(item =>
                string.Equals(item.Value.SavedId, savedId, StringComparison.Ordinal))
            .Select(item => new PlayniteLibraryDisplayItem(
                item.Value.SavedId,
                item.Value.Presentation.DisplayName,
                item.Value.Presentation.Source.DisplayName))
            .FirstOrDefault() ??
        HomeState.Publication?.Query.Find(PlayniteLibraryIdentity.Key(savedId))?.Row.Display ?? BrowseState.Publication?.Query.Find(PlayniteLibraryIdentity.Key(savedId))?.Row.Display;

    private static bool MatchesFixedQuery(
        WidgetAppLibraryItem item,
        WidgetAppLibraryQuery query) =>
        (query.SearchText is null || item.Presentation.DisplayName.Contains(
            query.SearchText, StringComparison.OrdinalIgnoreCase)) &&
        (query.SourceAttribution is null || string.Equals(
            item.Presentation.Source.DisplayName, query.SourceAttribution,
            StringComparison.OrdinalIgnoreCase)) &&
        (query.FavoriteSavedIds.Count == 0 || query.FavoriteSavedIds.Contains(
            item.SavedId, StringComparer.Ordinal));

    private string StatusLocked(
        WidgetCursorResourceSnapshot<PlayniteLibraryItem> snapshot,
        PlayniteLibraryRenderState local) =>
        snapshot.Status switch
        {
            WidgetPagedResourceStatus.Loading when _organization.Items.Count == 0 =>
                "Loading games…",
            WidgetPagedResourceStatus.Refreshing when snapshot.Items.Count == 0 =>
                "Refreshing games…",
            WidgetPagedResourceStatus.LoadingAdjacent => "Loading more games…",
            WidgetPagedResourceStatus.Error when snapshot.Items.Count != 0 =>
                $"{snapshot.Items.Count} games · some sources unavailable",
            WidgetPagedResourceStatus.Error => "Installed game library unavailable",
            _ => local.Status,
        };

    protected override void OnActionDiagnostic(WidgetActionEvent action, string stage, string code)
    {
        if (action.ActionId == PlayniteLibraryActions.Refresh ||
            action.ActionId == "playnite-library.library.cursor.before" || action.ActionId == "playnite-library.library.cursor.after" ||
            action.ActionId == "playnite-library.browse.cursor.before" || action.ActionId == "playnite-library.browse.cursor.after")
            CursorDiagnostic("queue-" + stage, code, _navigation.Value.Route);
    }

    private void CursorDiagnostic(string stage, string code, PlayniteLibraryRoute route, int resultCount = -1)
    {
        if (!CursorTestMode) return;
        var snapshot = CollectionSnapshot(route);
        PlayniteLibraryCursorDiagnostics.Record(stage, code, route, LifecycleState,
            snapshot, route == PlayniteLibraryRoute.Browse ? Operations.IsBusy(IndexedBrowseOperation) : Operations.IsBusy(IndexedHomeOperation), resultCount);
    }

    private void ObserveCursorOperation(string stage, PlayniteLibraryRoute route, WidgetOperationHandle operation)
    {
        if (!CursorTestMode) return;
        CursorDiagnostic(stage + "-admission", operation.Admission.ToString(), route);
        _ = ObserveAsync();
        async Task ObserveAsync()
        {
            var result = await operation.Completion.ConfigureAwait(false);
            CursorDiagnostic(stage + "-completion", result.Status.ToString(), route);
        }
    }

    private static WidgetResourceError MapError(Exception exception) => exception switch
    {
        WidgetCapabilityException capability when capability.ErrorCode == "credential_missing" =>
            new("credential_missing", "Install and enable WidgetRail for Playnite in Playnite, then copy its token. Select Set up connection to enter it here."),
        WidgetCapabilityException capability when capability.ErrorCode == "authentication_required" =>
            new("authentication_required", "The saved WidgetRail for Playnite token was rejected. Copy the current token from WidgetRail for Playnite settings and update it here."),
        WidgetCapabilityException capability when capability.ErrorCode is
            "permission_denied" or "capability_not_declared" or "capability_revoked" =>
            new("permission_denied", "Allow Playnite Library access in Settings."),
        WidgetCapabilityException capability when capability.ErrorCode == "lifecycle_denied" =>
            new("lifecycle_denied", "Return to Playnite Library to load installed games."),
        WidgetCapabilityException capability when capability.ErrorCode is
            "platform_unavailable" or "source_unavailable" or "offline" =>
            new("library_offline", "The installed game library is offline. Try again."),
        WidgetCapabilityException =>
            new("library_unavailable", "Installed games are temporarily unavailable."),
        InvalidOperationException => WidgetResourceError.InvalidPage,
        _ => WidgetResourceError.Unexpected,
    };

    private static string LaunchError(Exception exception) => exception switch
    {
        WidgetCapabilityException capability when capability.ErrorCode == "app_not_found" =>
            "The selected game is no longer installed",
        WidgetCapabilityException capability when capability.ErrorCode is
            "permission_denied" or "capability_not_declared" or "capability_revoked" =>
            "Allow Playnite Library launch access in Settings",
        WidgetCapabilityException => "The selected game could not be opened",
        _ => "The selected game could not be opened",
    };
}
