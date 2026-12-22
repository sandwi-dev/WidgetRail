using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public sealed partial class StandaloneMusicWidget
{
    public override WidgetView Render()
    {
        lock (_gate)
        {
            var state = _service.State;
            if (_dockSelection.IsCancellationRequested || !ReferenceEquals(state.Queue, _dockQueue)) _dockQueue = null;
            var panel = _panel;
            var compact = panel is not null;
            var content = panel == "setup" ? Setup(state) : Browse(state);
            var entry = EntryFocus(state);
            var group = UI.Stack(compact ? ContentGroupId : _browse.GroupId, content).Classes(compact ? "music-panel-body" : "music-body");
            if (group.Id == ContentGroupId && !entry.StartsWith("music.nav.", StringComparison.Ordinal))
                group = group.RememberChildFocus(entry);
            var status = (panel == "setup" ? _preferenceError : null) ?? state.Player.Error ?? state.PlaybackNotice ?? _status;
            if (string.IsNullOrWhiteSpace(status) || status == "Loading…" || _signingIn) status = string.Empty;
            var children = new List<WidgetElement> { Header(panel, status) };
            if (compact) children.Add(group);
            else
            {
                var parts = UI.NavigationShellParts("music.nav", _tab, entry, group,
                    Tabs.Select(tab => new NavigationShellDestination(tab, Title(tab), "tab." + tab, WidgetGlyph.Music)
                        { Icon = MusicIcons.ForTab(tab) }).ToArray(),
                    compactLeadingAdornment: CompactControllerKey(ControllerButton.LeftTrigger, "Left trigger, previous section", "tabs.previous"),
                    compactTrailingAdornment: CompactControllerKey(ControllerButton.RightTrigger, "Right trigger, next section", "tabs.next")).WithTransitions();
                children.Add(UI.Row("music.navigation.header",
                    parts.CompactNavigation.VisibleWhen(ResponsiveVisibility.Always).AddClasses("music-navigation-tabs"),
                    UI.ControllerHint(ControllerButton.Y, "Settings", "hint.settings").Classes("music-settings-hint"))
                    .Classes("music-navigation-header").RememberChildFocus(NavigationFocusId));
                children.Add(UI.Row("music.panes", Player(state, "main", entry),
                    parts.TransitionContent(group, new("music-tab"))).Classes("music-panes"));
            }
            var root = UI.Stack("music.root", children.ToArray()).InputScope("music.root").Classes("music-root");
            if (panel is not null) root = root.Shortcut(ControllerButton.B, "panel.back", label: "Back to music");
            else
            {
                root = root.Shortcut(ControllerButton.LeftTrigger, "tab.previous", label: "Previous tab")
                    .Shortcut(ControllerButton.RightTrigger, "tab.next", label: "Next tab")
                    .Shortcut(ControllerButton.Y, "tab.setup", label: "Settings");
                if (_history.Count != 0) root = root.Shortcut(ControllerButton.B, "back", label: "Back");
            }
            if (state.Current is not null)
                root = PlaybackShortcuts(root);

            var view = new WidgetView(root, InitialFocusId: entry, Surface: new()
            {
                Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
                Mode = WidgetSurfaceMode.Adaptive, PreferredWidth = compact ? 760 : 840,
                PreferredHeight = compact ? 440 : 580, MinimumWidth = 620, MinimumHeight = compact ? 360 : 400,
            })
            {
                FocusGroupEntryRequest = _focusRequest?.IndexedItem is { } target &&
                    target.QueryGeneration != _browse.Collection.Descriptor.QueryGeneration ? null : _focusRequest,
                QuickActions = state.Current is null ? [] :
                    [new(ControllerButton.X, "player.toggle", state.Player.Playing ? "Pause" : "Play") { TrayOffer = _service.GetTrayOffer(state, "play-pause") },
                     new(ControllerButton.LeftBumper, "player.previous", "Previous song") { TrayOffer = _service.GetTrayOffer(state, "previous") },
                     new(ControllerButton.RightBumper, "player.next", "Next song") { TrayOffer = _service.GetTrayOffer(state, "next") }],
                PinnedLayouts = state.Current is null ? [] : [_playerPin.PresentWithDock(
                    () => PlaybackShortcuts(UI.Stack("music.pinned", Player(state, "pinned", showWaveform: notificationSettings.WaveformInPins))
                        .InputScope("music.pinned").Classes("music-root", "music-pinned-root")),
                    () => DockPlayer(state), new(380, 320, HideHeading: true))],
            };
            view = ExportView(view);
            if (!state.Connected || state.Current is null)
                return view.WithUnavailableTrayActions(state.Connected ? "Play a song in YouTube Music first." :
                    "Connect to YouTube Music to use playback controls.", "play-pause", "previous", "next");
            return view.WithUnavailableTrayActions(state.Player.Buffering ? "The song is buffering." :
                    "Open YouTube Music to check the player.", "play-pause")
                .WithUnavailableTrayActions(state.Index == 0 ? "This is the first song in the queue." :
                    "The previous song is unavailable.", "previous")
                .WithUnavailableTrayActions(MusicQueue.Next(state.Queue.Count, state.Index, state.Repeat, ended: false) < 0 ?
                    "There is no next song in the queue." : "The next song is unavailable.", "next");
        }
    }

    protected override async ValueTask<TrayActionResult> OnTrayActionAsync(TrayActionOffer offer, CancellationToken token) =>
        await _service.InvokeTrayAsync(offer, token).ConfigureAwait(false) ? TrayActionResult.Success :
            TrayActionResult.Unavailable("The song or queue changed. Try again with the current song.");

    private static StackElement PlaybackShortcuts(StackElement root) =>
        root.Shortcut(ControllerButton.X, "player.toggle", label: "Play or pause")
            .Shortcut(ControllerButton.LeftBumper, "player.previous", label: "Previous song")
            .Shortcut(ControllerButton.RightBumper, "player.next", label: "Next song");

    private static WidgetElement Header(string? panel, string status)
    {
        var children = new List<WidgetElement>
        {
            UI.Icon(WidgetIcon.PackageSvg("ytmusic.mark", WidgetPackageIconColorMode.OriginalColor, WidgetGlyph.Music),
                "music.brand", "YouTube Music").Classes("music-brand"),
            UI.Text(panel == "setup" ? "YouTube Music · Settings" : "YouTube Music", "music.title")
                .Classes("music-title"),
            UI.Text(status, "music.status").Classes("music-status"),
        };
        if (panel is not null)
            children.Add(UI.Button("Back", "panel.back", "panel.back")
                .Shortcut(ControllerButton.B, "Back to music").Classes("music-secondary"));
        return UI.Row("music.header", children.ToArray()).Classes("music-header");
    }

    private static ControllerGlyphElement CompactControllerKey(
        ControllerButton button, string accessibilityLabel, string id) =>
        UI.ControllerGlyph(button, id, accessibilityLabel).Classes("music-section-trigger-key");

    private WidgetElement Setup(MusicState state)
    {
        var children = new List<WidgetElement>();
        if (_signingIn)
        {
            children.Add(UI.Row("setup.progress", UI.LoadingIndicator("setup.spinner"),
                UI.Text("Finish signing in", "setup.title").Classes("music-hero-title")).Classes("music-controls"));
            children.Add(UI.Text("Complete sign-in in the browser, then return to WidgetRail.", "setup.description").Classes("music-copy"));
            children.Add(UI.Button("Cancel sign-in", "signin.cancel", "setup.primary").Classes("music-primary"));
        }
        else
        {
            children.Add(UI.Icon(state.Connected ? WidgetGlyph.Check : WidgetGlyph.Music, "setup.icon",
                state.Connected ? "Connected" : "YouTube Music").Classes("music-hero-icon"));
            children.Add(UI.Text(state.Connected ? "Your library is connected" : "Your music, ready to play", "setup.title").Classes("music-hero-title"));
            children.Add(UI.Text(state.Connected ? "Browse your library or discover something new."
                : "Connect your account for your playlists, albums and saved songs.", "setup.description").Classes("music-copy"));
            children.Add(UI.Button(state.Connected ? "Browse library" : "Sign in with Google", state.Connected ? "tab.library" : "signin", "setup.primary")
                .Classes("music-primary"));
            var disconnecting = Operations.IsBusy("music.disconnect");
            var secondary = new List<WidgetElement>
            {
                UI.Button(state.Connected ? "Reconnect" : "Browse without signing in", state.Connected ? "signin" : "tab.home", "setup.secondary.action")
                    .Disabled(disconnecting).Classes("music-secondary"),
            };
            if (state.Connected) secondary.Add(UI.Button(disconnecting ? "Disconnecting…" : "Disconnect", "disconnect", "disconnect")
                .Disabled(disconnecting).Classes("music-secondary"));
            children.Add(UI.Row("setup.secondary", secondary.ToArray()).Classes("music-controls"));
        }
        children.Add(UI.Switch("Waveform in pins and flyouts", notificationSettings.WaveformInPins,
            "setup.waveform", "setup.waveform", isDisabled: !notificationSettingsReady));
        children.Add(UI.Stack("setup.notifications", (WidgetElement[])[
            UI.Text("Song notifications", "notifications.heading").Classes("music-section-title"),
            UI.Button("Manage song notifications", "notifications.configure", "notifications.configure").Classes("music-secondary"),
            UI.Text("Song-change banners start on for new installations. Turn them off or adjust banner opacity in notification preferences. Banners clear automatically and work with the overlay open or hidden.",
                "notifications.description").Classes("music-copy")]).Classes("music-setup-notifications"));
        children.Add(UI.ControllerHint(ControllerButton.B, "Back to music", "setup.back.hint"));
        children.Add(UI.Text("Unofficial YouTube Music client", "setup.notice").Classes("music-muted"));
        return UI.VerticalScroll("setup.scroll", UI.Stack("setup.card", children.ToArray()).Classes("music-setup-card"))
            .Classes("music-panel-scroll");
    }

    private WidgetElement Browse(MusicState state)
    {
        IReadOnlyList<BrowseEntry> entries = _browse.Items;
        var content = new List<WidgetElement>();
        var rows = new List<WidgetElement>();
        if (_tab == "search")
            content.Add(UI.TextEntry(_query, "Search music or paste a playlist link", "search", "search", TextSuggestionContract.MaximumQueryLength)
                .Suggest(new(_suggestionSource, 2, 6) { DebounceMilliseconds = 500, MinimumRequestIntervalMilliseconds = 1000, TimeoutMilliseconds = 4000 })
                .Classes("music-search"));
        if (_tab == "library" && _history.Count == 0)
        {
            var filters = new[] { "playlists", "songs", "albums", "artists" }.Select(filter =>
                (WidgetElement)UI.Button(Title(filter), "library." + filter, "library." + filter)
                    .Selected(_value == filter).Classes("music-filter")).ToArray();
            content.Add(UI.Row("library.toolbar",
                UI.ResponsiveGrid("library.filters", 72, 4, filters).Classes("music-filters"),
                RefreshControl()).Classes("music-library-toolbar"));
        }
        if (!state.Connected && _tab == "library")
        {
            content.Add(UI.Text("Your library", "page.title").Classes("music-section-title"));
            content.Add(UI.Text("Sign in to see your playlists and saved music.", "library.connect.copy").Classes("music-copy"));
            content.Add(UI.Button("Connect account", "tab.setup", "connect.prompt").Classes("music-primary"));
        }
        else
        {
            var heading = new List<WidgetElement>();
            heading.Add(UI.Text(_tab == "queue" ? "Up next" : Page.Title, "page.title").Classes("music-section-title", "music-grow"));
            if (_tab != "library" || _history.Count != 0)
            {
                if (_loading || _tab != "queue") heading.Add(RefreshControl());
            }
            content.Add(UI.Row("page.heading", heading.ToArray()).Classes("music-controls"));
            if (!_loading && entries.Count == 0)
            {
                rows.Add(UI.Icon(WidgetGlyph.Music, "empty.icon", "Music").Classes("music-empty-icon"));
                rows.Add(UI.Text(_tab == "queue" ? "Your next songs appear here" : _tab == "search" && _query.Length == 0 ? "Find your next song" : "No music to show yet", "page.empty.title")
                    .Classes("music-section-title"));
                rows.Add(UI.Text(_tab == "queue" ? "Play a song, or open its options and choose Start radio." : "Search for a song, artist, album or playlist.", "page.empty")
                    .Classes("music-muted"));
                if (_tab != "search") rows.Add(UI.Button("Search music", "tab.search", "empty.search").Classes("music-primary"));
            }
        }
        if (entries.Count > 0 && (state.Connected || _tab != "library"))
        {
            var scroll = _kind == "home"
                ? UI.CollectionGrid(_browse.ScrollId, _browse.Collection, 130, 230, "Music recommendations", 4)
                    .Grouped(HomeGroups(entries))
                : UI.CollectionList(_browse.ScrollId, _browse.Collection, 90, "Music");
            content.Add(scroll.Classes("music-scroll"));
        }
        else
        {
            var empty = UI.VerticalScroll(_browse.ScrollId, rows.ToArray()).Classes("music-scroll");
            if (_kind == "library" && state.Connected && !_loading) empty = empty.RememberChildFocus("empty.search");
            content.Add(empty);
        }
        return UI.Stack("music.browse", content.ToArray()).Classes("music-browse");
    }

    private static IndexedCollectionGroup[] HomeGroups(IReadOnlyList<BrowseEntry> entries)
    {
        var groups = new List<IndexedCollectionGroup>();
        foreach (var entry in entries)
        {
            var title = string.IsNullOrWhiteSpace(entry.Item.Section) ? "Recommendations" : entry.Item.Section;
            if (groups.Count == 0 || groups[^1].Header != title)
                groups.Add(new("section." + entry.Index, title, 1));
            else groups[^1] = groups[^1] with { Count = groups[^1].Count + 1 };
        }
        return groups.ToArray();
    }

    // Every factory input is immutable and explicit, including focus neighbours
    // and playback state. Timer/status updates can reuse unchanged declarations.
    private sealed record BrowseRow(BrowseEntry Entry, bool Home, bool Playing, string? FocusUp, bool HasPlayer, bool Queue, MusicState RatingState);

    private static WidgetElement RenderBrowseRow(BrowseRow input)
    {
        var item = input.Entry.Item;
        var index = input.Entry.Index;
        var action = "item." + index;
        // A shifted queue occurrence keeps its visual identity. Its commands
        // still carry the captured index and are checked against the live queue.
        var rowId = input.Queue ? input.Entry.Key.Value : action;
        var subtitle = string.IsNullOrWhiteSpace(item.Subtitle) ? null : item.Subtitle;
        var label = (item.Kind == "song" ? "Play " : "Open ") + item.Title + ". " + item.Subtitle;
        var row = input.Home
            ? UI.PosterTile(item.Title, Title(item.Kind), action, rowId,
                subtitle: subtitle, artwork: item.Artwork.StartsWith("https://", StringComparison.Ordinal) ? Artwork(item) : null,
                accessibilityLabel: label).Classes("music-home-poster")
            : UI.Tile(item.Title, input.Playing ? "Now playing" : Title(item.Kind), action, rowId,
                subtitle: subtitle, artwork: Artwork(item), accessibilityLabel: label).Classes("music-track");
        row = row.Selected(input.Playing);
        if (input.FocusUp is not null) row = row.FocusUp(input.FocusUp);
        if (!input.Home && input.HasPlayer) row = row.FocusLeft("player.main.toggle");
        if (item.Kind is "song" or "playlist" or "album") row = row.ContextMenuShortcut(ControllerButton.Menu)
            .ContextAction("next." + index, "Play next");
        if (item.Kind == "song") row = row.ContextAction("radio." + index, "Start radio");
        if (input.Queue) row = row.ContextAction("remove." + index, "Remove from queue");
        if (item.Kind == "song" && input.RatingState.Connected)
            row = row.ContextAction("like." + index, input.RatingState.LikeFor(item) == true ? "Unlike song" : "Like song",
                disabled: false, busy: input.RatingState.PendingLikes.Count > 0);
        return row;
    }

    private WidgetElement RefreshControl() => _loading
        ? UI.LoadingIndicator("page.loading")
        : UI.Button("", "refresh", "refresh").Icon(WidgetGlyph.Refresh, "Refresh this page").Classes("music-refresh");

    private string TopEntry(MusicState state) => _tab == "search" ? "search" : _tab == "library" && _history.Count == 0 ? "library." + _libraryFilter : NavigationFocusId;

    private string EntryFocus(MusicState state)
    {
        if (_panel == "setup") return "setup.primary";
        var entries = _browse.Items;
        if (_tab == "search") return "search";
        if (_tab == "library" && !state.Connected) return "connect.prompt";
        if (entries.Length > 0) return _browse.ScrollId;
        if (_tab == "library" && _history.Count == 0 && _loading) return "library." + _libraryFilter;
        if (!_loading) return "empty.search";
        return NavigationFocusId;
    }

    private string NavigationFocusId => WidgetIds.Scope("music.nav").KeyedId("compact", _tab);

    private static WidgetElement Player(MusicState state, string mode, string? adjacentFocus = null, bool showWaveform = true, bool dock = false)
    {
        var prefix = "player." + mode;
        var pane = mode == "main";
        var current = state.Current;
        if (current is null)
            return UI.EmptyState("Nothing playing", "Choose a song or start a radio.", prefix + ".empty", glyph: WidgetGlyph.Music)
                .Classes("music-player", pane ? "music-player-pane" : "music-player-pinned");
        var p = state.Player;
        var toggle = UI.IconButton(p.Playing ? WidgetGlyph.Pause : WidgetGlyph.Play, "player.toggle", prefix + ".toggle",
                p.Playing ? "Pause" : "Play", IconButtonVariant.Primary, IconButtonSize.Large)
            .FocusLeft(prefix + ".previous").FocusRight(prefix + ".next").FocusUp(prefix + ".seek.slider").Classes("music-play");
        var repeat = UI.IconButton(state.Repeat == "one" ? WidgetGlyph.RepeatOne : WidgetGlyph.Repeat, "player.repeat", prefix + ".repeat", "Repeat: " + state.Repeat,
                size: IconButtonSize.Small).Selected(state.Repeat != "off")
            .FocusLeft(prefix + ".next").FocusUp(prefix + ".seek.slider").Classes("music-secondary-action");
        if (adjacentFocus is not null) repeat = repeat.FocusRight(adjacentFocus);
        var transport = new List<WidgetElement>{
            UI.IconButton(WidgetGlyph.Shuffle, "player.shuffle", prefix + ".shuffle", "Shuffle", size: IconButtonSize.Small)
                .Selected(state.Shuffle).FocusRight(prefix + ".previous").FocusUp(prefix + ".seek.slider").Classes("music-secondary-action"),
            UI.IconButton(WidgetGlyph.Previous, "player.previous", prefix + ".previous", "Previous song")
                .FocusLeft(prefix + ".shuffle").FocusRight(prefix + ".toggle").FocusUp(prefix + ".seek.slider").Classes("music-transport"),
            toggle,
            UI.IconButton(WidgetGlyph.Next, "player.next", prefix + ".next", "Next song")
                .FocusLeft(prefix + ".toggle").FocusRight(prefix + ".repeat").FocusUp(prefix + ".seek.slider").Classes("music-transport"),
            repeat};
        var seek = UI.Scrubber(TimeSpan.FromSeconds(Math.Clamp(p.Position, 0, Math.Max(1, p.Duration))),
                TimeSpan.FromSeconds(Math.Max(1, p.Duration)), TimeSpan.FromSeconds(Math.Min(5, Math.Max(1, p.Duration))), "player.seek", prefix + ".seek", "Playback position")
            .RequireControllerActivation().Disabled(p.Duration <= 0).FocusDown(prefix + ".toggle").AddClasses("music-scrubber");
        if (state.Connected) seek = seek.FocusRight(prefix + ".like");
        WidgetElement seekRow = showWaveform && p.Duration > 0
            ? Shared.PlaybackScrubber.Decorate(seek, p.Playing && !p.Buffering && p.Error == null && p.TrackId == current.Id, compact: !pane)
            : seek;
        if(state.Connected)
        {
            var liked=state.LikeFor(current)==true;
            var like=UI.IconButton(WidgetIcon.PackageSvg(liked?"ytmusic.liked.filled":"ytmusic.liked.outline",
                    WidgetPackageIconColorMode.ThemeTint,WidgetGlyph.Like),"song.like",prefix+".like",
                    liked?"Unlike song":"Like song",size:IconButtonSize.Small)
                .Selected(liked).Busy(state.PendingLikes.Count>0).FocusLeft(prefix+".seek.slider").FocusDown(prefix+".toggle").Classes("music-like-action");
            if(adjacentFocus is not null)like=like.FocusRight(adjacentFocus);
            seekRow = UI.Grid(prefix + ".seek.row", [GridTrack.Auto()], [GridTrack.Star(), GridTrack.Auto()],
                seekRow.InGrid(column: 0), like.InGrid(column: 1))
                .Spacing(0, 8).Classes("music-seek-row");
        }
        var controls=UI.Row(prefix+".controls",transport.ToArray()).Classes("music-transport-row");
        WidgetElement artwork = current.Artwork.StartsWith("https://", StringComparison.Ordinal)
            ? UI.Image(current.Artwork, prefix + ".artwork", current.Title, ImageFit.Cover).Classes("music-artwork")
            : UI.Icon(WidgetGlyph.Music, prefix + ".artwork", "No artwork").Classes("music-artwork", "music-artwork-placeholder");
        if (!pane) artwork = artwork.AddClasses("music-pinned-artwork");
        var title = UI.Text(current.Title,prefix+".title").Classes("music-track-title");
        var artist = UI.Text(p.Buffering ? "Buffering…" : current.Subtitle, prefix + ".artist").Classes("music-player-subtitle");
        var volume = UI.Row(prefix + ".volume.row",
            UI.Icon(p.Muted || p.Volume == 0 ? WidgetGlyph.Muted : WidgetGlyph.Volume,
                prefix + ".volume.icon", p.Muted ? "Muted" : "Volume").Classes("music-volume-icon"),
            UI.Slider(p.Volume, 0, 1, .05, "player.volume", prefix + ".volume", "Volume", Math.Round(p.Volume * 100) + "%")
                .RequireControllerActivation().Classes("music-grow")).Classes("music-volume-row");
        if (dock)
        {
            var heading = UI.Row(prefix + ".identity", artwork.AddClasses("music-dock-art"),
                UI.Stack(prefix + ".copy", title.AddClasses("music-dock-title"),
                    artist.AddClasses("music-dock-artist")).Classes("music-grow")).Classes("music-dock-header");
            return UI.Stack(prefix + ".player", heading, seekRow, controls, volume).Classes("music-dock-player");
        }
        var cover = UI.Row(prefix + ".artwork.frame", artwork).Classes("music-artwork-frame");
        if (!pane)
        {
            var body = UI.Stack(prefix + ".body", cover, title.AddClasses("music-pin-title"), artist,
                seekRow, controls, volume).Classes("music-pin-body");
            return UI.VerticalScroll(prefix + ".scroll", body)
                .Classes("music-player", "music-player-pinned") with { ShowScrollbar = false };
        }
        return UI.VerticalScroll(prefix + ".scroll", cover, title, artist, seekRow, controls, volume)
            .Classes("music-player", "music-player-pane") with { ShowScrollbar = false };
    }

    private static IEnumerable<int> Upcoming(MusicState state)
    {
        var index = state.Index;
        for (var step = 0; step < 10; ++step)
        {
            index = MusicQueue.Next(state.Queue.Count, index, state.Repeat, ended: false);
            if (index < 0 || index == state.Index) yield break;
            yield return index;
        }
    }

    private WidgetElement DockPlayer(MusicState state)
    {
        // A new flyout can be selected without an intervening unselected render.
        // Keep row identities stable only within this selection and queue order.
        var selection = _playerPin.SelectionCancellationToken;
        if (selection != _dockSelection || !ReferenceEquals(_dockQueue, state.Queue))
        {
            _dockSelection = selection;
            _dockQueue = state.Queue;
            _dockGeneration++;
        }
        var entries = new List<WidgetElement>();
        foreach (var index in Upcoming(state))
        {
            var item = state.Queue[index];
            var id = $"music.dock.row.{_dockGeneration}.{index}";
            WidgetElement image = item.Artwork.StartsWith("https://", StringComparison.Ordinal)
                ? UI.Image(item.Artwork, id + ".art", item.Title, ImageFit.Cover).Classes("music-row-art")
                : UI.Icon(WidgetGlyph.Music, id + ".art", "No artwork").Classes("music-row-art", "music-row-icon");
            var copy = UI.Stack(id + ".copy",
                UI.Text(item.Title, id + ".title").Classes("music-row-title"),
                UI.Text(item.Subtitle, id + ".artist").Classes("music-row-artist")).Classes("music-grow");
            entries.Add(UI.ActionSurface($"dock.play.{_dockGeneration}.{index}", id,
                WidgetPlayerTimeline.Label("Play " + item.Title + ". " + item.Subtitle),
                ActionSurfaceOrientation.Horizontal, image, copy).Classes("music-track", "music-dock-track"));
        }
        var body = new List<WidgetElement> { Player(state, "pinned", showWaveform: notificationSettings.WaveformInPins, dock: true) };
        if (entries.Count == 0)
            body.Add(UI.Text("End of queue", "music.dock.end").Classes("music-player-subtitle"));
        else
        {
            body.Add(UI.Text("Up next", "music.dock.heading").Classes("music-section-title"));
            body.Add(UI.VerticalScroll("music.dock.queue", entries.ToArray()).Classes("music-dock-queue"));
        }
        return PlaybackShortcuts(UI.Stack("music.pinned", body.ToArray()).InputScope("music.pinned").Classes("music-dock"));
    }

    private static TileArtwork Artwork(MusicItem item) => item.Artwork.StartsWith("https://", StringComparison.Ordinal)
        ? TileArtwork.FromHttps(item.Artwork, item.Title) : TileArtwork.FromGlyph(WidgetGlyph.Music, item.Title);
    private static string Title(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
