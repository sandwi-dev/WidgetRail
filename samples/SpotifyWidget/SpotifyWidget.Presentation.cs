using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using System.Text.Json;

namespace WidgetRail.Samples.SpotifyWidget;

internal static class SpotifyPresentation
{
    internal const int PinnedUpNextMaximumItems = 10;
    // Stable row identity preserves focus while the action is bound to the
    // specific panel lifetime and complete queue from which it was offered.
    internal static string UpNextAction((long Lifetime, long Query) target, WidgetCollectionItemKey key) =>
        $"spotify.queue.play.{target.Lifetime:x}.{target.Query:x}.{key.Value}";
    internal const string InputScope = "spotify.window";
    private static readonly WidgetIcon SpotifyFullLogo = WidgetIcon.PackageSvg(
        "spotify.brand.full-green", WidgetPackageIconColorMode.OriginalColor,
        WidgetGlyph.Music);
    internal const string CompactPinnedLayoutId = "spotify.pinned.compact";
    internal const string UpNextPinnedLayoutId = "spotify.pinned.up-next";
    internal const string CompactPinnedLayoutName = "Compact now playing";
    internal const string UpNextPinnedLayoutName = "Now playing + up next";
    internal const string CompactPinnedScope = "spotify.pinned.compact.scope";
    internal const string UpNextPinnedScope = "spotify.pinned.up-next.scope";
    private static readonly WidgetSurfaceHints StandardSurface = new()
    {
        Mode = WidgetSurfaceMode.Adaptive,
        Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
        PreferredWidth = 840,
        PreferredHeight = 580,
        MinimumWidth = 620,
        MinimumHeight = 400,
    };
    internal static readonly WidgetSurfaceHints CompactPinnedSurface = new()
    {
        Mode = WidgetSurfaceMode.Compact,
        Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
        PreferredWidth = 344,
        PreferredHeight = 404,
        MinimumWidth = 320,
        MinimumHeight = 300,
    };
    private const int UpNextWidth = 680, UpNextMinimumWidth = 640;
    internal static readonly WidgetSurfaceHints UpNextPinnedSurface = new()
    {
        Mode = WidgetSurfaceMode.Wide,
        Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
        PreferredWidth = UpNextWidth,
        PreferredHeight = 404,
        MinimumWidth = UpNextMinimumWidth,
        MinimumHeight = 340,
    };

    internal static WidgetView Render(
        SpotifyPresentationState presentation,
        PinnedLayoutHandle compactPinnedLayout,
        PinnedLayoutHandle upNextPinnedLayout)
    {
        var view = presentation.Navigation.Route == SpotifyRoute.Setup &&
            presentation.ViewState != SpotifyWidgetViewState.Ready
            ? RenderSetup(
                presentation.Status, presentation.SetupViewGeneration,
                presentation.SetupBusy, presentation.WaveformInPins)
            : presentation.ViewState switch
            {
                SpotifyWidgetViewState.Unconfigured => RenderUnconfigured(
                    Header(presentation.Status, presentation.ViewState)),
                SpotifyWidgetViewState.Disconnected => RenderDisconnected(
                    Header(presentation.Status, presentation.ViewState), false),
                SpotifyWidgetViewState.Authorizing => RenderAuthorizing(
                    Header(presentation.Status, presentation.ViewState)),
                SpotifyWidgetViewState.PermissionDenied => RenderError(
                    Header(presentation.Status, presentation.ViewState),
                    "Spotify declined this request", "Spotify did not allow this action for the current account."),
                SpotifyWidgetViewState.ServiceUnavailable => RenderError(
                    Header(presentation.Status, presentation.ViewState),
                    "Spotify service unavailable",
                    "The trusted Spotify provider is not available. Try again after the host recovers."),
                SpotifyWidgetViewState.Error => RenderError(
                    Header(presentation.Status, presentation.ViewState),
                    "Spotify could not be loaded",
                    "The provider returned an unexpected error. Retry without leaving the overlay."),
                SpotifyWidgetViewState.Ready => RenderConnected(presentation),
                _ => RenderLoading(Header(presentation.Status, presentation.ViewState)),
            };
        var reason = presentation.ViewState switch
        {
            SpotifyWidgetViewState.Unconfigured or SpotifyWidgetViewState.Disconnected or SpotifyWidgetViewState.Authorizing =>
                "Connect your Spotify account to use playback controls.",
            SpotifyWidgetViewState.PermissionDenied => "Spotify did not allow this action for the current account.",
            SpotifyWidgetViewState.Ready when presentation.PendingOperation is not null => "Wait for the current Spotify command to finish.",
            SpotifyWidgetViewState.Ready when presentation.Playback?.DeviceId is null => "Start playback on a Spotify device.",
            SpotifyWidgetViewState.Ready => "Spotify cannot use this control for the current playback.",
            _ => "Open Spotify to check its connection."
        };
        return view.WithUnavailableTrayActions(reason, "play-pause", "previous", "next") with
        {
            // A loaded track owns the session. Pause, buffering or a pending
            // transport action alone must never withdraw its pin or flyout.
            PinnedLayouts = presentation.ViewState == SpotifyWidgetViewState.Ready &&
                presentation.Playback is { IsAvailable: true, Item: not null }
                ? [
                    CreatePinnedLayout(presentation, compactPinnedLayout, includeUpNext: false),
                    CreatePinnedLayout(presentation, upNextPinnedLayout, includeUpNext: true)
                ] : [],
        };
    }

    private static PinnedPresentationLayout CreatePinnedLayout(
        SpotifyPresentationState presentation,
        PinnedLayoutHandle layout,
        bool includeUpNext)
    {
        var mode = includeUpNext ? "pinned-up-next" : "pinned-compact";
        var inputScope = layout.ActiveInputScopeId!;
        var playerFocusId = $"spotify.player.{mode}.play-toggle";
        var nextItemId = includeUpNext && presentation.Queue.Items.Count != 0
            ? SpotifyCollectionIdentity.FocusId(
                "spotify.queue.item", mode, presentation.Queue.Items[0].Key)
            : null;
        var player = PlayerPanel(
            presentation.Playback, presentation.PendingOperation, mode,
            pinned: true, showWaveform: presentation.WaveformInPins, account: presentation.PlaybackAccount,
            adjacentFocusId: nextItemId, savedSong: presentation.SavedSong);
        // A pin gets a finite height from its window. The desktop flyout
        // measures its content vertically, so bound only its queue.
        WidgetElement Body(bool dock)
        {
            var content = includeUpNext
                ? UI.Grid($"spotify.{mode}.shell", [GridTrack.Star()], [GridTrack.Star(), GridTrack.Star()],
                        player.InGrid(column: 0),
                        PinnedUpNext(presentation.Queue, presentation.UpNextTarget, mode, playerFocusId, dock).InGrid(column: 1))
                    .Spacing(0, 10).Classes("spotify-pinned-shell")
                : player;
            var root = UI.Stack($"spotify.{mode}.root", content)
                .InputScope(inputScope)
                .Classes("spotify-pinned-root",
                    includeUpNext ? "spotify-pinned-up-next" : "spotify-pinned-now-playing");
            root = ApplyPlaybackShortcuts(root, presentation.Playback)
                .Shortcut(ControllerButton.Y, "spotify.refresh", label: "Refresh");
            return root;
        }
        return includeUpNext
            ? layout.PresentWithDock(() => Body(false), () => Body(true),
                new(UpNextWidth, UpNextMinimumWidth), playerFocusId)
            : layout.Present(Body(false), playerFocusId);
    }

    private static WidgetElement PinnedUpNext(
        WidgetCursorResourceSnapshot<SpotifyMediaCollectionItem> queue,
        (long Lifetime, long Query) target,
        string mode,
        string playerFocusId,
        bool dock)
    {
        WidgetElement content;
        if (queue.Items.Count != 0)
        {
            var items = queue.Items.Take(PinnedUpNextMaximumItems).ToArray();
            var rows = items.Select((item, index) =>
            {
                var itemId = SpotifyCollectionIdentity.FocusId(
                    "spotify.queue.item", mode, item.Key);
                var row = MediaRow(item.Value,
                        UpNextAction(target, item.Key), itemId,
                        SpotifyCollectionIdentity.FocusId(
                            "spotify.queue.persist", "shared", item.Key),
                        index == 0 ? "Next track" : "Play from here")
                    .FocusLeft(playerFocusId);
                if (index != 0)
                    row = row.FocusUp(SpotifyCollectionIdentity.FocusId(
                        "spotify.queue.item", mode, items[index - 1].Key));
                if (index + 1 != items.Length)
                    row = row.FocusDown(SpotifyCollectionIdentity.FocusId(
                        "spotify.queue.item", mode, items[index + 1].Key));
                // IDs, persistence IDs and action IDs already encode the exact
                // occurrence. CollectionItem would imply a legacy cursor here.
                return row.AddClasses("spotify-pinned-next-row");
            }).ToArray();
            // A finite preview needs no virtual window or cursor anchor.
            content = UI.VerticalScroll($"spotify.{mode}.scroll", rows)
                .Classes("spotify-pinned-queue-scroll");
            if (dock) content = content.AddClasses("spotify-dock-queue-scroll");
        }
        else if (queue.Status is WidgetPagedResourceStatus.Loading or
                 WidgetPagedResourceStatus.NotLoaded)
        {
            content = UI.LoadingIndicator(
                $"spotify.{mode}.loading", "Loading next queue item");
        }
        else if (queue.Error is { } error)
        {
            content = UI.Alert("Queue unavailable", error.Message, AlertTone.Warning,
                $"spotify.{mode}.error",
                new ComponentAction("Retry", "spotify.refresh", WidgetGlyph.Refresh));
        }
        else
        {
            content = UI.EmptyState("Queue is empty", "Spotify has no upcoming item.",
                $"spotify.{mode}.empty",
                new ComponentAction("Refresh", "spotify.refresh", WidgetGlyph.Refresh),
                WidgetGlyph.Next);
        }

        return UI.Stack($"spotify.{mode}.queue",
                UI.SectionHeader("Up next", $"spotify.{mode}.header"),
                content)
            .Classes("spotify-pinned-queue");
    }

    private static StackElement Header(
        string status,
        SpotifyWidgetViewState state)
    {
        var statusText = UI.Text(status, "spotify.status", status).Classes(
            "spotify-status",
            state is SpotifyWidgetViewState.Error or
                SpotifyWidgetViewState.PermissionDenied
                ? "is-error" : state == SpotifyWidgetViewState.Ready
                    ? "is-live" : "is-neutral");
        return UI.Stack("spotify.header",
                UI.Row("spotify.heading",
                        UI.Icon(SpotifyFullLogo, "spotify.brand.full-logo", "Spotify")
                            .Classes("spotify-full-logo"),
                        statusText)
                    .Classes("spotify-heading"))
            .Classes("spotify-header");
    }

    private static WidgetView RenderLoading(StackElement header) => new(
        UI.Stack("spotify.root", header,
                StateCard(WidgetGlyph.Music, "Loading Spotify", "Checking your local account state…"))
            .InputScope(InputScope).Classes("spotify-widget"),
        Surface: StandardSurface);

    private static WidgetView RenderUnconfigured(StackElement header) => new(
        UI.Stack("spotify.root", header,
                StateCard(WidgetGlyph.Settings, "Client ID required",
                    "Add your own Spotify developer Client ID. No client secret belongs in this widget.",
                    UI.Button("Setup instructions", "spotify.setup.open", "spotify.setup.open")
                        .Icon(WidgetGlyph.Settings, "Open Spotify setup instructions")
                        .Classes("spotify-primary")))
            .InputScope(InputScope).Classes("spotify-widget"),
        InitialFocusId: "spotify.setup.open", Surface: StandardSurface);

    private static WidgetView RenderDisconnected(StackElement header, bool reconnect) => new(
        UI.Stack("spotify.root", header,
                StateCard(WidgetGlyph.Music, reconnect ? "Reconnect Spotify" : "Connect Spotify",
                    "Spotify opens a browser and uses PKCE. Your credentials stay in the trusted host.",
                    UI.Row("spotify.connect-actions",
                            UI.Button(reconnect ? "Reconnect" : "Connect", "spotify.connect",
                                    "spotify.connect")
                                .Icon(SpotifyIcons.SignIn, "Connect Spotify account")
                                .FocusRight("spotify.setup.open")
                                .Classes("spotify-primary", "spotify-responsive-action"),
                            UI.Button("Setup", "spotify.setup.open", "spotify.setup.open")
                                .Icon(WidgetGlyph.Settings, "Open setup instructions")
                                .FocusLeft("spotify.connect")
                                .Classes("spotify-secondary", "spotify-responsive-action"))
                        .Classes("spotify-connect-actions")))
            .InputScope(InputScope).Classes("spotify-widget"),
        InitialFocusId: "spotify.connect", Surface: StandardSurface);

    private static WidgetView RenderAuthorizing(StackElement header) => new(
        UI.Stack("spotify.root", header,
                StateCard(WidgetGlyph.Music, "Finish in your browser",
                    "The overlay is waiting for Spotify. Canceling or closing the browser will leave you disconnected."))
            .InputScope(InputScope).Classes("spotify-widget"),
        Surface: StandardSurface);

    private static WidgetView RenderError(StackElement header, string title, string detail) => new(
        UI.Stack("spotify.root", header,
                StateCard(WidgetGlyph.Music, title, detail,
                    UI.Button("Try again", "spotify.retry", "spotify.retry")
                        .Icon(WidgetGlyph.Refresh, "Try Spotify again")
                        .Classes("spotify-primary")))
            .InputScope(InputScope).Classes("spotify-widget"),
        InitialFocusId: "spotify.retry", Surface: StandardSurface);

    private static WidgetView RenderIdle(StackElement header) => new(
        UI.Stack("spotify.root", header,
                StateCard(WidgetGlyph.Music, "Nothing playing",
                    "Start playback in Spotify on one of your devices, then refresh here.",
                    UI.Row("spotify.idle-actions",
                            UI.Button("Refresh", "spotify.refresh", "spotify.refresh")
                                .Icon(WidgetGlyph.Refresh, "Refresh Spotify playback")
                                .FocusRight("spotify.disconnect")
                                .Classes("spotify-primary", "spotify-responsive-action"),
                            UI.Button("Disconnect", "spotify.disconnect", "spotify.disconnect")
                                .FocusLeft("spotify.refresh")
                                .Classes("spotify-secondary", "spotify-responsive-action"))
                        .Classes("spotify-connect-actions")))
            .InputScope(InputScope).Classes("spotify-widget"),
        InitialFocusId: "spotify.refresh", Surface: StandardSurface);

    private static WidgetView RenderSetup(
        string status,
        long setupViewGeneration,
        bool setupBusy, bool waveformInPins)
    {
        var setupScroll = SetupContent(
            setupViewGeneration, setupBusy, waveformInPins, includeDisconnect: false);
        var root = UI.Stack("spotify.setup-root",
                Header(status, SpotifyWidgetViewState.Unconfigured),
                setupScroll)
            .Classes("spotify-widget", "spotify-setup");
        return new WidgetView(root, "spotify.setup.dashboard", Surface: StandardSurface);
    }

    private static ScrollElement SetupContent(
        long setupViewGeneration,
        bool setupBusy,
        bool waveformInPins,
        bool includeDisconnect)
    {
        var actions = new List<WidgetElement>
        {
            UI.Text("Spotify setup", "spotify.setup-title",
                    "Spotify developer app setup")
                .Classes("spotify-state-title", "spotify-setup-title"),
            UI.Text("1. Create an app in the Spotify developer dashboard.",
                    "spotify.setup-step-1").Classes("spotify-setup-step"),
            UI.Button("Open developer dashboard", "spotify.setup.dashboard",
                    "spotify.setup.dashboard")
                .OpenIntent(WidgetIntentContracts.Web,
                    WidgetIntentPayload.Web(SpotifyApplicationContract.DeveloperDashboardUri),
                    WidgetIntentRouting.Windows)
                .Busy(setupBusy)
                .FocusDown("spotify.setup.copy-redirect")
                .Classes("spotify-secondary", "spotify-setup-action"),
            UI.Text($"2. Add this exact redirect URI: {SpotifyApplicationContract.ExactRedirectUri}",
                    "spotify.setup-step-2").Classes("spotify-setup-step"),
            UI.Button("Copy redirect URI", "spotify.setup.copy-redirect",
                    "spotify.setup.copy-redirect")
                .Busy(setupBusy)
                .FocusUp("spotify.setup.dashboard")
                .FocusDown("spotify.setup.client-id")
                .Classes("spotify-secondary", "spotify-setup-action"),
            UI.Text("3. Save only the public Client ID; never enter a Client Secret.",
                    "spotify.setup-step-3").Classes("spotify-setup-step"),
            (UI.TextEntry(string.Empty, "Enter public Spotify Client ID",
                    "spotify.setup.client-id", "spotify.setup.client-id",
                    SpotifyApplicationContract.MaximumClientIdInputCharacters) with { InputKind = TextEntryInputKind.Ordinary })
                .Disabled(setupBusy)
                .FocusUp("spotify.setup.copy-redirect")
                .FocusDown("spotify.setup.done")
                .Classes("spotify-setup-input"),
            UI.Button("Check configuration", "spotify.setup.done",
                    "spotify.setup.done")
                .Busy(setupBusy)
                .FocusUp("spotify.setup.client-id")
                .Classes("spotify-primary", "spotify-setup-action"),
        };
        var closeFocusUp = "spotify.setup.done";
        if (includeDisconnect)
        {
            actions[^1] = ((ButtonElement)actions[^1])
                .FocusDown("spotify.disconnect.setup");
            actions.Add(UI.Button("Disconnect account", "spotify.disconnect",
                    "spotify.disconnect.setup")
                .Busy(setupBusy)
                .FocusUp("spotify.setup.done")
                .FocusDown("spotify.notifications.configure")
                .Classes("spotify-secondary", "spotify-setup-action", "is-quiet"));
            closeFocusUp = "spotify.disconnect.setup";
        }
        else
            actions[^1] = ((ButtonElement)actions[^1])
                .FocusDown("spotify.notifications.configure");
        actions.Add(UI.Text("Song-change banners start on for new installations. Turn them off or adjust banner opacity in notification preferences.", "spotify.notifications.description").Classes("spotify-setup-step"));
        actions.Add(UI.Button("Manage song notifications", "spotify.notifications.configure", "spotify.notifications.configure")
            .FocusUp(closeFocusUp).FocusDown("spotify.setup.waveform").Classes("spotify-secondary", "spotify-setup-action"));
        actions.Add(UI.Switch("Waveform in pins and flyouts", waveformInPins, "spotify.setup.waveform", "spotify.setup.waveform")
            .FocusUp("spotify.notifications.configure").FocusDown("spotify.setup.close"));
        closeFocusUp = "spotify.setup.waveform";
        actions.Add(UI.Button("Close setup", "spotify.setup.close",
                "spotify.setup.close")
            .FocusUp(closeFocusUp)
            .Classes("spotify-secondary", "spotify-setup-action", "is-quiet"));
        var instructions = UI.Stack("spotify.setup-card", actions.ToArray())
            .Classes("spotify-setup-card");
        return UI.VerticalScroll(
                $"spotify.setup-scroll.{setupViewGeneration}", instructions)
            .Classes("spotify-setup-scroll");
    }

    private static WidgetView RenderConnected(SpotifyPresentationState presentation)
    {
        var playback = presentation.Playback;
        var pending = presentation.PendingOperation;
        var route = presentation.Navigation;
        var destination = SpotifyRouteActionPolicy.Destination(route.RootRoute);
        var playlists = presentation.Playlists;
        // Selection can be prepared before the navigator publishes its route.
        // Both page content and its entry links must follow the captured route.
        var playlistDetail = route.Route == SpotifyRoute.PlaylistDetail
            ? presentation.PlaylistDetail : null;
        var setup = route.Route == SpotifyRoute.Setup;
        var page = setup
            ? SetupContent(
                presentation.SetupViewGeneration,
                presentation.SetupBusy,
                presentation.WaveformInPins,
                includeDisconnect: true)
            : route.Route == SpotifyRoute.LikedSongs && presentation.LikedSongs is { } liked ? LikedSongsPage(liked)
            : destination == SpotifyDestination.Search ? SearchPage(presentation.Search)
            : DestinationPage(destination, presentation.Queue, playlists,
                playlistDetail, presentation.Devices, presentation.LocalPlayback,
                presentation.LocalPlaybackBusy, presentation.LocalPlaybackFeedback,
                presentation.PageLoading,
                presentation.PageError, "shared", presentation.IndexedQueue);
        var contentEntry = PageEntryFocusId(presentation, destination);
        var pageGroup = UI.Stack(SpotifyRouteActionPolicy.FocusGroupId(route.Route), page)
            .RememberChildFocus(contentEntry)
            .Classes("spotify-page-group");
        NavigationShellDestination[] destinations =
        [
            new("devices", "Devices", "spotify.nav.devices", WidgetGlyph.Connection,
                IsDisabled: setup) { Icon = SpotifyIcons.Devices },
            new("search", "Search", "spotify.nav.search", WidgetGlyph.Music,
                IsDisabled: setup) { Icon = SpotifyIcons.Search },
            new("queue", "Queue", "spotify.nav.queue", WidgetGlyph.Next,
                IsDisabled: setup) { Icon = SpotifyIcons.Queue },
            new("playlists", "Playlists", "spotify.nav.playlists", WidgetGlyph.Music,
                IsDisabled: setup) { Icon = SpotifyIcons.Playlists },
        ];
        var parts = UI.NavigationShellParts(
            "spotify.nav",
            DestinationToken(destination),
            contentEntry,
            pageGroup,
            destinations,
            compactLeadingAdornment: CompactControllerKey(
                ControllerButton.LeftTrigger, "Left trigger, previous section", "spotify.section.previous.hint"),
            compactTrailingAdornment: CompactControllerKey(
                ControllerButton.RightTrigger, "Right trigger, next section", "spotify.section.next.hint")).WithTransitions();

        var header = Header(presentation.Status, presentation.ViewState);
        var content = new List<WidgetElement> { header };
        if (presentation.ActionToast is { } toast) content.Add(toast);
        if (!setup && presentation.RefreshWarning is { } warning)
            content.Add(UI.Alert(
                    warning.ConsecutiveFailures ==
                        SpotifyRefreshFailurePolicy.MaximumTrackedFailures
                            ? "Spotify updates still delayed"
                            : "Spotify update delayed",
                    $"{warning.Detail} Diagnostic: {warning.DiagnosticCode}.",
                    AlertTone.Warning,
                    "spotify.refresh-warning",
                    new ComponentAction("Retry now", "spotify.refresh", WidgetGlyph.Refresh))
                .Classes("spotify-refresh-warning"));
        content.Add(UI.Row(
                "spotify.navigation.header",
                parts.CompactNavigation
                    .VisibleWhen(ResponsiveVisibility.Always)
                    .AddClasses("spotify-navigation-tabs"),
                UI.ControllerHint(
                        ControllerButton.Y,
                        "Settings",
                        "spotify.navigation.settings.hint")
                    .AddClasses("spotify-navigation-settings-hint"))
            .Classes("spotify-navigation-header"));
        if (!setup && presentation.LocalPlayback is
                { State: SpotifyLocalPlaybackState.AutoplayBlocked } blockedLocalPlayback)
            content.Add(UI.Alert(
                    "Local playback blocked",
                    blockedLocalPlayback.DisplayMessage ??
                        "Spotify audio was blocked by browser autoplay policy.",
                    AlertTone.Warning,
                    "spotify.local.autoplay-blocked")
                .Classes("spotify-local-feedback"));
        content.Add(UI.Row(
                "spotify.connected.panes",
                PlayerPanel(
                    playback, pending, "wide", pane: true, account: presentation.PlaybackAccount,
                    controlsEnabled: !setup, savedSong: presentation.SavedSong),
                pageGroup.TransitionContent("spotify.pages", route.Route.ToString(), setup ? destinations.Length * 2 :
                    Array.FindIndex(destinations, item => item.Id == DestinationToken(destination)) * 2 +
                        (route.Route is SpotifyRoute.PlaylistDetail or SpotifyRoute.LikedSongs ? 1 : 0)))
            .Classes("spotify-connected-panes"));
        var root = UI.Stack("spotify.root", content.ToArray())
            .Classes("spotify-widget", "is-ready");
        if (!setup)
            root = ApplyPlaybackShortcuts(root, playback)
                .Shortcut(ControllerButton.Y, "spotify.setup.open", label: "Settings");
        if (SpotifyRouteActionPolicy.CanSwitchSection(route.Route, route.Depth))
            root = root
                .Shortcut(ControllerButton.LeftTrigger,
                    "spotify.nav.previous-section", label: "Previous section")
                .Shortcut(ControllerButton.RightTrigger,
                    "spotify.nav.next-section", label: "Next section");

        var quickActions = new List<WidgetQuickAction>();
        if (!setup && playback is { IsAvailable: true })
        {
            var blocked = playback.DisallowedActions;
            // Waiting for an observation after a successful write is distinct
            // from an in-flight command. The dock rechecks live restrictions.
            TrayActionOffer? Offer(string id) => presentation.PendingOperation is null || presentation.RecheckTrayToggle
                ? SpotifyPlaybackPolicy.TrayOffer(playback, id, presentation.PlaybackAccount) : null;
            if (!blocked.SkippingPrevious)
                quickActions.Add(new(ControllerButton.LeftBumper, "spotify.previous",
                    "Previous track") { TrayOffer = Offer("previous") });
            if (!(playback.IsPlaying ? blocked.Pausing : blocked.Resuming))
                quickActions.Add(new(ControllerButton.X, "spotify.play-toggle",
                    playback.IsPlaying ? "Pause" : "Play") { TrayOffer = Offer("play-pause") });
            else if (presentation.RecheckTrayToggle && Offer("play-pause") is { } toggle)
                quickActions.Add(WidgetQuickAction.ForTray(playback.IsPlaying ? "Pause" : "Play", toggle));
            if (!blocked.SkippingNext)
                quickActions.Add(new(ControllerButton.RightBumper, "spotify.next",
                    "Next track") { TrayOffer = Offer("next") });
        }
        return new WidgetView(root, contentEntry,
            quickActions, Surface: StandardSurface);
    }

    private static string PageEntryFocusId(
        SpotifyPresentationState presentation,
        SpotifyDestination destination)
    {
        if (presentation.Navigation.Route == SpotifyRoute.Setup)
            return "spotify.setup.dashboard";
        if (presentation.Navigation.Route == SpotifyRoute.LikedSongs && presentation.LikedSongs is { } liked)
            return liked.Source.Count > 0 ? liked.Collection.Id : "spotify.liked.refresh.shared";
        if (presentation.Navigation.Route == SpotifyRoute.PlaylistDetail &&
            presentation.PlaylistDetail is { } detail)
        {
            return detail.Items.Source.Count > 0 || !detail.Items.State.HasMore
                ? "spotify.playlist.play.shared" : detail.Items.Collection.Id;
        }
        if (destination == SpotifyDestination.Search) return "spotify.search.query";
        if (destination == SpotifyDestination.Queue)
        {
            var queue = presentation.Queue;
            if (queue.Items.Count != 0)
            {
                return "spotify.queue.scroll";
            }
            if (queue.Status is WidgetPagedResourceStatus.Loading or
                WidgetPagedResourceStatus.NotLoaded)
                return "spotify.page.loading.shared.action";
            if (queue.Error is not null || presentation.PageError is not null)
                return "spotify.page.error.shared.action";
            return "spotify.queue.empty.shared.action";
        }
        if (destination == SpotifyDestination.Playlists)
        {
            return presentation.Playlists.Collection.Id;
        }
        if (presentation.PageLoading && presentation.Devices is null)
            return "spotify.page.loading.shared.action";
        if (presentation.PageError is not null)
            return "spotify.page.error.shared.action";
        if (presentation.LocalPlayback is { State: not (
                SpotifyLocalPlaybackState.PremiumRequired or
                SpotifyLocalPlaybackState.Unavailable) })
            return "spotify.local.shared.action";
        var remote = presentation.Devices?.Devices
            .Select((device, index) => (device, index))
            .FirstOrDefault(entry => !entry.device.IsLocalHost && !entry.device.IsRestricted);
        return remote is { device: not null }
            ? $"spotify.device.shared.{remote.Value.index}"
            : presentation.Devices is { Devices.Count: > 0 } ||
                presentation.LocalPlayback is not null
                ? "spotify.devices.refresh.shared"
                : "spotify.devices.empty.shared.action";
    }

    private static ControllerGlyphElement CompactControllerKey(
        ControllerButton button, string accessibilityLabel, string id) =>
        UI.ControllerGlyph(button, id, accessibilityLabel).Classes("spotify-section-trigger-key");

    private static WidgetElement PlayerPanel(
        SpotifyPlaybackSummary? playback,
        SpotifyPlaybackOperation? pending,
        string mode,
        bool pinned = false,
        string? adjacentFocusId = null,
        bool docked = false,
        bool pane = false,
        bool showWaveform = true,
        bool controlsEnabled = true, SpotifySavedPresentation? savedSong = null, string? account = null)
    {
        if (playback is not { IsAvailable: true, Item: not null })
        {
            if (docked)
            {
                return UI.Row(
                        $"spotify.player.empty.{mode}",
                        UI.Icon(WidgetGlyph.Music,
                                $"spotify.player.empty.{mode}.icon", "Nothing playing")
                            .Classes("spotify-player-empty-icon"),
                        UI.Stack(
                                $"spotify.player.empty.{mode}.copy",
                                UI.Text("Nothing playing",
                                        $"spotify.player.empty.{mode}.title",
                                        "Nothing playing")
                                    .Classes("spotify-player-empty-title"),
                                UI.Text("Choose a playlist or start Spotify on a device.",
                                        $"spotify.player.empty.{mode}.message",
                                        "Choose a playlist or start Spotify on a device.")
                                    .Classes("spotify-player-empty-message"))
                            .Classes("spotify-player-empty-copy"))
                    .Classes("wrail-surface-raised", "spotify-player-card", "spotify-player-dock",
                        "spotify-player-standard", "spotify-player-empty");
            }
            var empty = UI.EmptyState("Nothing playing",
                    "Choose a playlist or start Spotify on a device.",
                    $"spotify.player.empty.{mode}",
                    controlsEnabled && !pane
                        ? new ComponentAction(
                            "Refresh", "spotify.refresh", WidgetGlyph.Refresh)
                        : null,
                    WidgetGlyph.Music);
            if (pane)
                return empty.Classes("wrail-surface-raised", "spotify-player-card", "spotify-player-pane",
                    "spotify-player-standard");
            return docked
                ? empty.Classes("wrail-surface-raised", "spotify-player-card", "spotify-player-dock",
                    "spotify-player-standard")
                : empty.Classes("wrail-surface-raised", "spotify-player-card");
        }

        var item = playback.Item;
        var duration = Math.Max(1, playback.DurationMilliseconds);
        var position = Math.Clamp(playback.ProgressMilliseconds, 0, duration);
        var disallowed = playback.DisallowedActions;
        var togglePending = pending is SpotifyPlaybackOperation.Play or SpotifyPlaybackOperation.Pause;
        var toggleBlocked = !togglePending && (playback.IsPlaying ? disallowed.Pausing : disallowed.Resuming);
        // Preserve the original wide-player IDs so focus restoration and
        // controller gestures survive the 0.2 navigation-shell upgrade.
        var legacy = mode == "wide";
        var prefix = legacy ? "spotify" : $"spotify.player.{mode}";
        var artworkId = legacy ? "spotify.artwork" : $"{prefix}.artwork";
        var placeholderId = legacy ? "spotify.artwork-placeholder" : $"{prefix}.artwork-placeholder";
        var frameId = legacy ? "spotify.artwork-frame" : $"{prefix}.artwork-frame";
        var detailsId = legacy ? "spotify.details" : $"{prefix}.details";
        var titleId = legacy ? "spotify.track-title" : $"{prefix}.title";
        var subtitleId = legacy ? "spotify.track-subtitle" : $"{prefix}.subtitle";
        var contextId = legacy ? "spotify.context" : $"{prefix}.context";
        var controlsId = legacy ? "spotify.primary-controls" : $"{prefix}.controls";
        var previousId = $"{prefix}.previous";
        var toggleId = $"{prefix}.play-toggle";
        var nextId = $"{prefix}.next";
        var shuffleId = $"{prefix}.shuffle";
        var repeatId = $"{prefix}.repeat";
        var seekId = $"{prefix}.seek";
        var seekSliderId = $"{seekId}.slider";
        var compact = mode == "compact" || pinned || docked;
        WidgetElement artwork = string.IsNullOrWhiteSpace(item.ArtworkUrl)
            ? UI.Icon(WidgetGlyph.Music, placeholderId, "No artwork")
                .Classes("spotify-artwork-placeholder",
                    compact ? "spotify-compact-artwork-placeholder" :
                        "spotify-wide-artwork-placeholder")
            : UI.Image(item.ArtworkUrl, artworkId, $"Artwork for {item.Title}",
                    ImageFit.Cover)
                .Classes("spotify-artwork",
                    compact ? "spotify-compact-artwork" : "spotify-wide-artwork");
        if (docked)
            artwork = artwork.AddClasses(string.IsNullOrWhiteSpace(item.ArtworkUrl)
                ? "spotify-dock-artwork-placeholder" : "spotify-dock-artwork");
        var previous = UI.IconButton(WidgetGlyph.Previous, "spotify.previous",
                previousId, "Previous track", size: IconButtonSize.Medium)
            .Disabled(!controlsEnabled || disallowed.SkippingPrevious)
            .Busy(pending == SpotifyPlaybackOperation.Previous)
            .PersistFocusAs("spotify.transport.previous")
            .FocusLeft(shuffleId).FocusUp(seekSliderId).FocusRight(toggleId)
            .Classes("spotify-transport");
        var toggle = UI.IconButton(playback.IsPlaying ? WidgetGlyph.Pause : WidgetGlyph.Play,
                "spotify.play-toggle", toggleId,
                playback.IsPlaying ? "Pause" : "Play", IconButtonVariant.Primary,
                IconButtonSize.Large)
            .Disabled(!controlsEnabled || toggleBlocked)
            .Busy(pending is SpotifyPlaybackOperation.Play or
                SpotifyPlaybackOperation.Pause)
            .PersistFocusAs("spotify.transport.play-toggle")
            .FocusLeft(previousId).FocusUp(seekSliderId).FocusRight(nextId)
            .Classes("spotify-play");
        var next = UI.IconButton(WidgetGlyph.Next, "spotify.next", nextId,
                "Next track", size: IconButtonSize.Medium)
            .Disabled(!controlsEnabled || disallowed.SkippingNext)
            .Busy(pending == SpotifyPlaybackOperation.Next)
            .PersistFocusAs("spotify.transport.next")
            .FocusLeft(toggleId).FocusUp(seekSliderId).FocusRight(repeatId)
            .Classes("spotify-transport");
        var shuffle = UI.IconButton(WidgetGlyph.Shuffle, "spotify.shuffle",
                shuffleId, "Toggle shuffle", size: IconButtonSize.Small)
            .Selected(playback.ShuffleState)
            .Disabled(!controlsEnabled || disallowed.TogglingShuffle)
            .Busy(pending == SpotifyPlaybackOperation.SetShuffle)
            .PersistFocusAs("spotify.transport.shuffle")
            .FocusUp(seekSliderId).FocusRight(previousId)
            .Classes("spotify-secondary-action");
        var repeat = UI.IconButton(playback.RepeatState == SpotifyRepeatState.Track ? WidgetGlyph.RepeatOne : WidgetGlyph.Repeat, "spotify.repeat",
                repeatId, $"Repeat {playback.RepeatState.ToString().ToLowerInvariant()}",
                size: IconButtonSize.Small)
            .Selected(playback.RepeatState != SpotifyRepeatState.Off)
            .Disabled(!controlsEnabled || RepeatUnavailable(playback))
            .Busy(pending == SpotifyPlaybackOperation.SetRepeat)
            .PersistFocusAs("spotify.transport.repeat")
            .FocusUp(seekSliderId).FocusLeft(nextId)
            .Classes("spotify-secondary-action");
        var seek = UI.Scrubber(TimeSpan.FromMilliseconds(position),
                TimeSpan.FromMilliseconds(duration), TimeSpan.FromSeconds(5), "spotify.seek",
                seekId, "Spotify playback position")
            .Disabled(!controlsEnabled || disallowed.Seeking)
            .Busy(pending == SpotifyPlaybackOperation.Seek)
            .PersistFocusAs("spotify.transport.seek")
            .FocusDown(toggleId)
            .RequireControllerActivation()
            .AddClasses("spotify-scrubber");
        if (adjacentFocusId is not null)
            repeat = repeat.FocusRight(adjacentFocusId);

        var title = UI.Text(item.Title, titleId, item.Title)
            .Classes("spotify-track-title",
                compact ? "spotify-compact-track-title" : "spotify-wide-track-title");
        var subtitle = UI.Text(item.Subtitle, subtitleId, item.Subtitle)
            .Classes("spotify-track-subtitle");
        if (docked)
        {
            title = title.AddClasses("spotify-dock-track-title");
            subtitle = subtitle.AddClasses("spotify-dock-track-subtitle");
        }
        WidgetElement heading = title;
        if (SpotifySavedLibrary.IsTrack(item.Uri))
        {
            var saved = savedSong?.Saved == true;
            var save = UI.IconButton(WidgetIcon.PackageSvg(saved ? "spotify.saved.filled" : "spotify.saved.outline",
                    WidgetPackageIconColorMode.ThemeTint, WidgetGlyph.Like),
                "spotify.saved.toggle." + SpotifyCollectionIdentity.Media(item.Uri).Value, prefix + ".saved",
                saved ? "Remove from liked songs" : "Save to liked songs", size: IconButtonSize.Medium)
                .Selected(saved).Busy(savedSong?.Busy == true).Disabled(!controlsEnabled)
                .Classes("spotify-saved-action");
            heading = docked
                ? UI.Row(prefix + ".track-heading", title.AddClasses("spotify-title-grow"), save)
                    .Classes("spotify-track-heading")
                : UI.Row(prefix + ".track-heading",
                    UI.Stack(prefix + ".title-balance").Classes("spotify-title-balance"),
                    title.AddClasses("spotify-title-grow", "spotify-title-centered"), save)
                    .Classes("spotify-track-heading");
        }
        var detailsChildren = new List<WidgetElement> { heading, subtitle };
        if (!pinned)
        {
            var context = UI.Text("Now playing · " + (item.ContextName ?? "Spotify"), contextId,
                    "Now playing · " + (item.ContextName ?? "Spotify"))
                .Classes("spotify-context");
            detailsChildren.Add(docked ? context.AddClasses("spotify-dock-context") : context);
        }
        var details = UI.Stack(detailsId, detailsChildren.ToArray())
                .Classes("spotify-details",
                    compact ? "spotify-compact-details" : "spotify-wide-details");
        if (docked) details = details.AddClasses("spotify-dock-details");
        var artworkFrame = UI.Stack(frameId, artwork).Classes("spotify-artwork-frame",
            compact ? "spotify-compact-artwork-frame" : "spotify-wide-artwork-frame");
        if (docked) artworkFrame = artworkFrame.AddClasses("spotify-dock-artwork-frame");
        if (mode == "pinned-up-next")
            artworkFrame = UI.Stack(frameId, artwork.AddClasses("spotify-queue-art")).Classes("spotify-artwork-frame","spotify-queue-art");
        WidgetElement[] volume = playback is { DeviceId: { Length: > 0 } device, VolumePercent: int percent }
            ? [UI.Row(prefix + ".volume.row",
                UI.Icon(percent == 0 ? WidgetGlyph.Muted : WidgetGlyph.Volume, prefix + ".volume.icon", "Volume").Classes("spotify-volume-icon"),
                UI.Slider(percent, 0, 100, 5, SpotifyRouteActionPolicy.VolumeAction(device, account),
                    prefix + ".volume", "Playback volume", percent + "%").RequireControllerActivation()
                    .Disabled(!controlsEnabled).Classes("spotify-volume-slider")).Classes("spotify-volume-row")]
            : [];
        seek = seek.AddClasses(compact ? "spotify-compact-scrubber" : "spotify-wide-scrubber");
        var transport = UI.Stack($"{prefix}.transport", [
                showWaveform && playback.DurationMilliseconds > 0
                    ? Shared.PlaybackScrubber.Decorate(seek, playback.IsPlaying, compact: pinned) : seek,
                UI.Row(controlsId, shuffle, previous, toggle, next, repeat)
                    .Classes("spotify-primary-controls",
                        compact ? "spotify-compact-primary-controls" :
                            "spotify-wide-primary-controls"),
                ..volume])
            .Classes("spotify-player-transport");
        if (pane) transport = transport.AddClasses("spotify-player-pane-transport");
        if (docked)
            return UI.Row($"{prefix}.card", artworkFrame, details, transport)
                .Classes("wrail-surface-raised", "spotify-player-card", "spotify-player-dock",
                    "spotify-player-standard");

        // Both the main pane and pins can have less height than their content.
        // Keep transport reachable at minimum size and with larger text settings.
        WidgetElement card = pinned || pane
            ? UI.VerticalScroll($"{prefix}.card", artworkFrame, details, transport) with { ShowScrollbar = false }
            : UI.Stack($"{prefix}.card", artworkFrame, details, transport);
        return card
            .Classes("wrail-surface-raised", "spotify-player-card",
                compact ? "spotify-player-card-compact" :
                    "spotify-player-card-wide",
                pane ? "spotify-player-pane" :
                    "spotify-player-flow",
                pinned ? "spotify-pinned-player" : "spotify-player-standard");
    }

    private static StackElement ApplyPlaybackShortcuts(
        StackElement root,
        SpotifyPlaybackSummary? playback)
    {
        if (playback is not { IsAvailable: true }) return root;
        var disallowed = playback.DisallowedActions;
        var toggleBlocked = playback.IsPlaying ? disallowed.Pausing : disallowed.Resuming;
        if (!disallowed.SkippingPrevious)
            root = root.Shortcut(
                ControllerButton.LeftBumper, "spotify.previous", label: "Previous track");
        if (!toggleBlocked)
            root = root.Shortcut(
                ControllerButton.X, "spotify.play-toggle",
                label: playback.IsPlaying ? "Pause" : "Play");
        if (!disallowed.SkippingNext)
            root = root.Shortcut(
                ControllerButton.RightBumper, "spotify.next", label: "Next track");
        return root;
    }

    private static WidgetElement DestinationPage(
        SpotifyDestination destination,
        WidgetCursorResourceSnapshot<SpotifyMediaCollectionItem> queue,
        SpotifyDiscoveredPresentation playlists,
        SpotifyPlaylistDetailPresentation? playlistDetail,
        SpotifyDevicesSummary? devices,
        SpotifyLocalPlaybackSummary? localPlayback,
        bool localPlaybackBusy,
        string? localPlaybackFeedback,
        bool loading,
        string? error,
        string mode, IndexedCollectionElement? indexedQueue = null) =>
        destination switch
        {
            SpotifyDestination.Queue => QueuePage(queue, loading, error, mode, indexedQueue),
            SpotifyDestination.Playlists => PlaylistsPage(playlists, playlistDetail, mode),
            SpotifyDestination.Devices => DevicesPage(devices, localPlayback,
                localPlaybackBusy, localPlaybackFeedback, loading, error, mode),
            _ => PlaylistsPage(playlists, playlistDetail, mode),
        };

    private static WidgetElement QueuePage(
        WidgetCursorResourceSnapshot<SpotifyMediaCollectionItem> queue,
        bool loading, string? error, string mode, IndexedCollectionElement? indexedQueue = null)
    {
        if (queue.Items.Count == 0 && queue.Status is (
                WidgetPagedResourceStatus.Loading or
                WidgetPagedResourceStatus.NotLoaded))
            return LoadingPage("Loading queue", mode);
        if (queue.Error is { } queueError && queue.Items.Count == 0)
            return PageFailure("Queue unavailable", queueError.Message, mode);
        if (error is not null && queue.Items.Count == 0)
            return PageFailure("Queue unavailable", error, mode);
        if (queue.Items.Count == 0)
            return UI.EmptyState("Queue is empty", "Spotify has no upcoming items.",
                $"spotify.queue.empty.{mode}",
                new ComponentAction("Refresh", "spotify.page.retry", WidgetGlyph.Refresh),
                WidgetGlyph.Next).Classes("spotify-page");
        var scroll = indexedQueue ?? throw new InvalidOperationException("A populated Spotify queue requires its complete indexed source.");
        var content = new List<WidgetElement>
        {
            UI.SectionHeader("Up next", $"spotify.queue.header.{mode}", "QUEUE",
                $"{queue.Items.Count} upcoming items · Play from here uses the loaded queue",
                SectionRefresh("queue", mode)),
        };
        if (queue.Error is { } refreshError)
            content.Add(UI.Alert("Queue refresh failed", refreshError.Message, AlertTone.Warning,
                $"spotify.queue.refresh-warning.{mode}"));
        content.Add(scroll);
        return UI.Stack($"spotify.queue.page.{mode}", content.ToArray())
            .Classes("spotify-page");
    }

    private static WidgetElement PlaylistsPage(SpotifyDiscoveredPresentation playlists,
        SpotifyPlaylistDetailPresentation? detail, string mode)
    {
        if (detail is not null) return PlaylistDetail(detail.Selection.Playlist, detail.Items, mode);
        return UI.Stack($"spotify.playlists.page.{mode}",
            UI.SectionHeader("Your playlists", $"spotify.playlists.header.{mode}", "LIBRARY",
                trailing: SectionRefresh("playlists", mode)),
            UI.Button("Liked Songs", "spotify.liked.open", "spotify.liked.open")
                .Icon(WidgetIcon.PackageSvg("spotify.saved.filled", WidgetPackageIconColorMode.ThemeTint, WidgetGlyph.Like), "Liked Songs")
                .FocusDown(playlists.Collection.Id).Classes("spotify-page-action", "spotify-liked-open"),
            playlists.Collection).Classes("spotify-page");
    }

    private static WidgetElement LikedSongsPage(SpotifyDiscoveredPresentation liked)
    {
        var refresh = UI.IconButton(WidgetGlyph.Refresh, "spotify.refresh", "spotify.liked.refresh.shared", "Refresh Liked Songs");
        var header = new List<WidgetElement> { UI.Text("Liked Songs", "spotify.liked.title").Classes("spotify-liked-title") };
        if (liked.Source.Count > 0)
        {
            header.Add(UI.IconButton(WidgetGlyph.Play, "spotify.liked.play", "spotify.liked.play", "Play Liked Songs")
                .FocusDown(liked.Collection.Id));
            refresh = refresh.FocusDown(liked.Collection.Id);
        }
        header.Add(refresh);
        var empty = liked.Source.Count == 0 && !liked.State.HasMore && liked.State.Status == DiscoveredCollectionStatus.Ready;
        return UI.Stack("spotify.liked.page",
            UI.Row("spotify.liked.header", header.ToArray()).Classes("spotify-liked-header"),
            empty ? UI.Text("Songs you like on Spotify will appear here.", "spotify.liked.empty").Classes("spotify-search-message")
                : liked.Collection).Classes("spotify-page", "spotify-playlist-detail");
    }

    internal static WidgetElement LikedSongRow(SpotifyLikedSong song)
    {
        var row = MediaRow(song.Track, "spotify.liked.track." + song.Key.Value,
            SpotifyCollectionIdentity.FocusId("spotify.liked.item", "shared", song.Key),
            SpotifyCollectionIdentity.FocusId("spotify.liked.persist", "shared", song.Key))
            .ContextMenuShortcut(ControllerButton.Menu);
        if (song.Track.IsPlayable)
            row = row.ContextAction("spotify.liked.enqueue." + song.Key.Value, "Add to queue");
        return row.ContextAction("spotify.library.remove", "Remove from liked songs");
    }

    internal static WidgetElement IndexedPlaylistRow(SpotifyPlaylistCollectionItem item) =>
        UI.Tile(item.Value.Name, $"{item.Value.ItemCount} items", "spotify.playlist.open." + item.Key.Value,
            SpotifyCollectionIdentity.FocusId("spotify.playlist.item", "shared", item.Key), item.Value.OwnerName,
            item.Value.Description, Artwork(item.Value.ArtworkUrl, item.Value.Name), "Open playlist " + item.Value.Name)
            .PersistFocusAs(SpotifyCollectionIdentity.FocusId("spotify.playlist.persist", "shared", item.Key))
            .Classes("spotify-media-row", "spotify-playlist-row");

    private static WidgetElement PlaylistDetail(SpotifyPlaylistSummary playlist, SpotifyDiscoveredPresentation items, string mode)
    {
        var waiting = items.Source.Count == 0 && items.State.HasMore &&
            items.State.Status is DiscoveredCollectionStatus.Ready or DiscoveredCollectionStatus.Loading;
        var play = UI.Button("Play", "spotify.playlist.play", $"spotify.playlist.play.{mode}")
            .Icon(WidgetGlyph.Play, "Play " + playlist.Name).Busy(waiting)
            .Disabled(items.Source.Count == 0 && items.State.Status == DiscoveredCollectionStatus.Failed)
            .PersistFocusAs("spotify.playlist.play").Classes("spotify-page-action", "spotify-playlist-header-action");
        if (items.Source.Count > 0) play = play.FocusDown(items.Collection.Id);
        return UI.Stack($"spotify.playlist.detail.{mode}",
            UI.SectionHeader(playlist.Name, $"spotify.playlist.detail.header.{mode}", "PLAYLIST", playlist.Description, play)
                .Classes("spotify-playlist-header"), items.Collection).Classes("spotify-page", "spotify-playlist-detail");
    }

    private static WidgetElement DevicesPage(
        SpotifyDevicesSummary? devices,
        SpotifyLocalPlaybackSummary? local,
        bool localPlaybackBusy,
        string? localPlaybackFeedback,
        bool loading,
        string? error,
        string mode)
    {
        if (loading && devices is null) return LoadingPage("Loading devices", mode);
        if (error is not null) return PageFailure("Devices unavailable", error, mode);
        var rows = new List<WidgetElement>();
        if (local is not null)
        {
            var localActive = local.State is SpotifyLocalPlaybackState.Active or
                SpotifyLocalPlaybackState.AutoplayBlocked;
            var localStarting = local.State == SpotifyLocalPlaybackState.Starting;
            var localPending = localStarting || localPlaybackBusy;
            var localNeedsReconnect = local.State ==
                SpotifyLocalPlaybackState.ReauthorizationRequired;
            rows.Add(UI.SettingsRow("This overlay",
                    new ComponentAction(localActive ? "Stop" : localPending ? "Starting…" :
                        localNeedsReconnect ? "Reconnect" : "Play here",
                        localActive ? "spotify.local.stop" : localNeedsReconnect
                            ? "spotify.connect.features" : "spotify.local.start",
                        localActive ? WidgetGlyph.Pause : localNeedsReconnect
                            ? WidgetGlyph.Refresh : WidgetGlyph.Play) { Icon = localActive ? SpotifyIcons.Stop : null },
                    $"spotify.local.{mode}",
                    local.DisplayMessage ?? "Web Playback SDK audio stays in the trusted host.",
                    local.DeviceName,
                    localPlaybackBusy ? "Starting" : LocalStateLabel(local.State),
                    localPlaybackBusy ? StatusTone.Info : LocalStateTone(local.State),
                    isDisabled: local.State is SpotifyLocalPlaybackState.PremiumRequired or
                        SpotifyLocalPlaybackState.Unavailable,
                    isBusy: localPending,
                    glyph: WidgetGlyph.Music)
                .Classes("spotify-device-row"));
        }
        if (localPlaybackFeedback is not null)
            rows.Add(UI.Alert(
                    "Local playback unavailable",
                    localPlaybackFeedback,
                    AlertTone.Warning,
                    $"spotify.local.feedback.{mode}")
                .Classes("spotify-local-feedback"));
        if (devices is not null)
        {
            rows.AddRange(devices.Devices.Select((device, index) => (device, index))
                .Where(entry => !entry.device.IsLocalHost)
                .Select(entry => UI.ChoiceRow(
                        entry.device.Name, $"spotify.device.select.{entry.index}",
                        $"spotify.device.{mode}.{entry.index}", entry.device.IsActive,
                        entry.device.IsRestricted, false, WidgetGlyph.Connection,
                        $"{entry.device.Name}, {entry.device.Type}" )
                    .PersistFocusAs($"spotify.device.remote.{entry.index}")
                    .Classes("spotify-device-row")));
        }
        if (rows.Count == 0)
            return UI.EmptyState("No Spotify devices", "Open Spotify on another device or play here.",
                $"spotify.devices.empty.{mode}",
                new ComponentAction("Refresh", "spotify.page.retry", WidgetGlyph.Refresh),
                WidgetGlyph.Connection).Classes("spotify-page");
        return UI.Stack($"spotify.devices.page.{mode}",
                UI.SectionHeader("Playback devices", $"spotify.devices.header.{mode}",
                    "DEVICES", trailing: SectionRefresh("devices", mode)),
                UI.VerticalScroll($"spotify.devices.scroll.{mode}", rows.ToArray())
                    .Classes("spotify-page-scroll"))
            .Classes("spotify-page");
    }

    private static ButtonElement SectionRefresh(string section, string mode) =>
        UI.Button("Refresh", "spotify.refresh", $"spotify.{section}.refresh.{mode}")
            .Icon(WidgetGlyph.Refresh, $"Refresh Spotify {section}")
            .PersistFocusAs($"spotify.{section}.refresh")
            .Classes("spotify-page-action", "is-quiet", "spotify-section-refresh");

    private static WidgetElement LoadingPage(string label, string mode) =>
        UI.Stack($"spotify.page.loading.{mode}",
                UI.LoadingIndicator($"spotify.page.loading.indicator.{mode}", label),
                UI.Text(label, $"spotify.page.loading.label.{mode}", label),
                UI.Button("Refresh", "spotify.page.retry",
                        $"spotify.page.loading.{mode}.action")
                    .Icon(WidgetGlyph.Refresh, $"Refresh {label}")
                    .Classes("spotify-page-action", "is-quiet"))
            .Classes("spotify-page", "spotify-page-loading");

    private static WidgetElement PageFailure(string title, string error, string mode) =>
        UI.Alert(title, error, AlertTone.Warning, $"spotify.page.error.{mode}",
                new ComponentAction(
                    error.Contains("Reconnect", StringComparison.OrdinalIgnoreCase)
                        ? "Reconnect" : "Try again",
                    error.Contains("Reconnect", StringComparison.OrdinalIgnoreCase)
                        ? "spotify.connect.features" : "spotify.page.retry",
                    WidgetGlyph.Refresh))
            .Classes("spotify-page", "spotify-page-error");

    private static ActionSurfaceElement MediaRow(
        SpotifyMediaItemSummary item,
        string action,
        string id,
        string focusPersistenceId,
        string? playbackLabel = null) => UI.Tile(
            item.Title, (playbackLabel is null ? "" : playbackLabel + " · ") + FormatTime(item.DurationMilliseconds),
            action, id, item.Subtitle, null, Artwork(item.ArtworkUrl, item.Title),
            $"Play {item.Title} by {item.Subtitle}")
        .Disabled(!item.IsPlayable)
        .PersistFocusAs(focusPersistenceId)
        .Classes("spotify-media-row");

    internal static WidgetElement IndexedQueueRow(SpotifyMediaCollectionItem item, bool first, bool? saved = null)
    {
        var row = MediaRow(item.Value, $"spotify.queue.play.{item.Key.Value}",
            SpotifyCollectionIdentity.FocusId("spotify.queue.item", "shared", item.Key),
            SpotifyCollectionIdentity.FocusId("spotify.queue.persist", "shared", item.Key),
            first ? "Next track" : "Play from here");
        // Native lazy collection owns neighbors; item fragments never point at
        // unrealized siblings or confuse the first row of a range with queue head.
        row = saved is { } value && SpotifySavedLibrary.IsTrack(item.Value.Uri)
            ? row.ContextMenuShortcut(ControllerButton.Menu).ContextAction(
                value ? "spotify.library.remove" : "spotify.library.save",
                value ? "Remove from liked songs" : "Save to liked songs")
            : SavedSongActions(row, item.Value.Uri);
        return row with { AccessibilityLabel = (first ? "Next track: " : "Play from here: ") + item.Value.Title };
    }

    internal static WidgetElement IndexedPlaylistTrackRow(SpotifyMediaCollectionItem item) =>
        SavedSongActions(MediaRow(item.Value, "spotify.playlist.track." + item.Key.Value,
            SpotifyCollectionIdentity.FocusId("spotify.playlist.track", "shared", item.Key),
            SpotifyCollectionIdentity.FocusId("spotify.playlist.track.persist", "shared", item.Key))
            .ContextMenuShortcut(ControllerButton.Menu)
            .ContextAction("spotify.playlist.enqueue." + item.Key.Value, "Add to queue"), item.Value.Uri);

    internal static WidgetElement IndexedSearchRow(SpotifySearchCollectionItem item)
    {
        var row = UI.Tile(item.Value.Title,
            item.Value.IsPlayable ? "Play " + item.Value.Kind.ToString().ToLowerInvariant() : "Unavailable",
            "spotify.search.play." + item.Key.Value, "spotify.search.item." + item.Key.Value,
            item.Value.Subtitle, artwork: Artwork(item.Value.ArtworkUrl, item.Value.Title),
            accessibilityLabel: "Play " + item.Value.Kind.ToString().ToLowerInvariant() + " " + item.Value.Title)
            .Disabled(!item.Value.IsPlayable).Classes("spotify-media-row");
        return item.Value.Kind == SpotifySearchKind.Track ? SavedSongActions(row.ContextMenuShortcut(ControllerButton.Menu)
            .ContextAction("spotify.search.enqueue." + item.Key.Value, "Add to queue")
            .ContextAction("spotify.search.replace." + item.Key.Value, "Play and replace queue"), item.Value.Uri) : row;
    }

    private static ActionSurfaceElement SavedSongActions(ActionSurfaceElement row, string uri) =>
        SpotifySavedLibrary.IsTrack(uri) ? row.ContextMenuShortcut(ControllerButton.Menu)
            .ContextAction("spotify.library.save", "Save to liked songs")
            .ContextAction("spotify.library.remove", "Remove from liked songs") : row;

    private static TileArtwork Artwork(string? url, string label) =>
        string.IsNullOrWhiteSpace(url)
            ? TileArtwork.FromGlyph(WidgetGlyph.Music, label)
            : TileArtwork.FromHttps(url, label);

    private static string LocalStateLabel(SpotifyLocalPlaybackState state) => state switch
    {
        SpotifyLocalPlaybackState.Active => "Active device",
        SpotifyLocalPlaybackState.Ready => "Ready",
        SpotifyLocalPlaybackState.Starting => "Starting",
        SpotifyLocalPlaybackState.AutoplayBlocked => "Playback blocked",
        SpotifyLocalPlaybackState.PremiumRequired => "Premium required",
        SpotifyLocalPlaybackState.ReauthorizationRequired => "Reconnect required",
        SpotifyLocalPlaybackState.Unavailable => "Unavailable",
        SpotifyLocalPlaybackState.Error => "Error",
        _ => "Stopped",
    };

    private static StatusTone LocalStateTone(SpotifyLocalPlaybackState state) => state switch
    {
        SpotifyLocalPlaybackState.Active or SpotifyLocalPlaybackState.Ready =>
            StatusTone.Success,
        SpotifyLocalPlaybackState.Starting => StatusTone.Info,
        SpotifyLocalPlaybackState.AutoplayBlocked => StatusTone.Warning,
        SpotifyLocalPlaybackState.PremiumRequired or
            SpotifyLocalPlaybackState.ReauthorizationRequired => StatusTone.Warning,
        SpotifyLocalPlaybackState.Error => StatusTone.Danger,
        _ => StatusTone.Neutral,
    };

    private static string DestinationToken(SpotifyDestination destination) =>
        destination.ToString().ToLowerInvariant();

    private static WidgetElement StateCard(
        WidgetGlyph glyph,
        string title,
        string detail,
        WidgetElement? action = null)
    {
        var children = new List<WidgetElement>
        {
            UI.Icon(glyph, "spotify.state-icon", title).Classes("spotify-state-icon"),
            UI.Text(title, "spotify.state-title", title).Classes("spotify-state-title"),
            UI.Text(detail, "spotify.state-detail", detail).Classes("spotify-state-detail"),
        };
        if (action is not null) children.Add(action);
        var card = UI.Stack("spotify.state-card", children.ToArray())
            .Classes("spotify-state-card");
        return UI.VerticalScroll("spotify.state-scroll", card)
            .Classes("spotify-state-scroll");
    }

    private static bool RepeatUnavailable(SpotifyPlaybackSummary playback) =>
        playback.RepeatState switch
        {
            SpotifyRepeatState.Off => playback.DisallowedActions.TogglingRepeatContext,
            _ => false,
        };

    internal static string FormatTime(long milliseconds)
    {
        var totalSeconds = Math.Max(0, milliseconds / 1_000);
        var span = TimeSpan.FromSeconds(totalSeconds);
        return span.TotalHours >= 1
            ? $"{(long)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes}:{span.Seconds:00}";
    }

    private static WidgetElement SearchPage(SpotifySearchPresentation? search)
    {
        var query = search?.Query ?? string.Empty;
        var kind = search?.Kind ?? SpotifySearchKind.Track;
        var entry = UI.TextEntry(query, "Search Spotify", "spotify.search.query",
                "spotify.search.query", ProtocolConstants.MaximumTextEntryLength)
            .Classes("spotify-search-entry");
        if (search?.SuggestionSource is { } source) entry = entry.Suggest(source);
        var kinds = Enum.GetValues<SpotifySearchKind>().Select(value => new SelectOption(
            "spotify.search.type." + value, value + "s", "spotify.search.type." + value,
            IsSelected: value == kind)).ToArray();
        var selector = UI.Select("Results", kinds, "spotify.search.type", "Search result type")
            .FocusUp("spotify.search.query").Classes("spotify-search-type");
        var controls = UI.Row("spotify.search.controls", selector,
            UI.Button("Clear", "spotify.search.clear", "spotify.search.clear")
                .Disabled(query.Length == 0).Classes("spotify-page-action", "spotify-search-clear"))
            .Classes("spotify-search-controls");
        var children = new List<WidgetElement> { entry, controls };
        if (query.Length == 0)
            children.Add(UI.Text("Find tracks, albums, artists and playlists.", "spotify.search.prompt").Classes("spotify-search-message"));
        else if (search is not null) children.Add(search.Results.Collection);
        return UI.Stack("spotify.search.page", children.ToArray()).Classes("spotify-page", "spotify-search-page");
    }

}
