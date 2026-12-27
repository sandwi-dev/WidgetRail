using WidgetRail.Samples.SpotifyWidget;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

internal static class SpotifyResponsiveLayoutTests
{
    internal static Task PersistentPlayerNavigationAndMetadataContract()
    {
        var theme = CompileTheme();
        var handles = new SpotifyPresentationHandleFixture();
        var snapshot = SpotifyPresentation.Render(
                ReadyState(), handles.Compact, handles.UpNext)
            .CreateSnapshot("spotify.responsive-fit", 1);
        Equal(840d, snapshot.Surface!.PreferredWidth);
        Equal(580d, snapshot.Surface.PreferredHeight);

        Equal(ViewNodeKind.Row, Find(snapshot.Root, "spotify.connected.panes").Kind);
        var player = Find(snapshot.Root, "spotify.card");
        Equal(ViewNodeKind.Scroll, player.Kind);
        HasClass(player, "spotify-player-pane");
        HasClass(player, "spotify-player-card");
        Equal(1, Count(snapshot.Root, "spotify.card"));
        var state = ReadyState();
        var paused = SpotifyPresentation.Render(state with { Playback = state.Playback! with { IsPlaying = false } },
            handles.Compact, handles.UpNext).CreateSnapshot("spotify.responsive-fit", 2);
        foreach (var band in new[] { "bass", "lead" })
        foreach (var part in new[] { "played", "remaining" })
        {
            var id = $"spotify.seek.wave.{band}.{part}";
            var running = Find(player, id);
            var stopped = Find(paused.Root, id);
            Equal(new DrawingSliderTrack("spotify.seek.slider", part == "remaining"), running.Drawing!.SliderTrack);
            Equal(running.Drawing, stopped.Drawing);
            HasClass(running, "moving");
            True(!stopped.StyleClasses.Contains("moving"), "Paused waveform is stationary");
            foreach (var pin in snapshot.PinnedLayouts)
            {
                var mode = pin.Id == SpotifyPresentation.UpNextPinnedLayoutId ? "pinned-up-next" : "pinned-compact";
                var seek = $"spotify.player.{mode}.seek";
                var ink = Find(pin.Root!, $"{seek}.wave.{band}.{part}");
                Equal(new DrawingSliderTrack(seek + ".slider", part == "remaining"), ink.Drawing!.SliderTrack);
                HasClass(ink, "moving");
                var still = Find(paused.PinnedLayouts.Single(p => p.Id == pin.Id).Root!, ink.Id);
                Equal(ink.Drawing, still.Drawing);
                True(!still.StyleClasses.Contains("moving"), "Paused pin keeps the waveform still");
            }
        }
        var standard = SpotifyPresentation.Render(state with { WaveformInPins = false },
            handles.Compact, handles.UpNext).CreateSnapshot("spotify.responsive-fit", 3);
        Equal(1, Count(standard.Root, "spotify.seek.wave"));
        foreach (var pin in standard.PinnedLayouts)
        {
            var mode = pin.Id == SpotifyPresentation.UpNextPinnedLayoutId ? "pinned-up-next" : "pinned-compact";
            Equal(0, Count(pin.Root!, $"spotify.player.{mode}.seek.wave"));
            Equal(1, Count(pin.Root!, $"spotify.player.{mode}.seek.slider"));
        }
        Equal(1, Count(snapshot.Root, "spotify.track-title"));
        Equal("Small Hours", Find(snapshot.Root, "spotify.track-title").Text);
        Equal("Northern Lines", Find(snapshot.Root, "spotify.track-subtitle").Text);
        Equal("Now playing · Night Drive", Find(snapshot.Root, "spotify.context").Text);
        Equal(0, Count(snapshot.Root, "spotify.attribution"));

        var compactNavigation = FindClass(snapshot.Root,
            "wrail-navigation-shell__compact");
        Equal(ResponsiveVisibility.Always, compactNavigation.VisibleWhen);
        Equal(6, compactNavigation.Children.Count);
        Equal(4, compactNavigation.Children.Count(child => child.ActionId is not null));
        Equal(2, compactNavigation.Children.Count(child => child.ActionId is null));
        Equal<string?>(null, Find(snapshot.Root,
            "spotify.section.previous.hint").ActionId);
        Equal<string?>(null, Find(snapshot.Root,
            "spotify.section.next.hint").ActionId);
        MissingAction(snapshot.Root, "spotify.nav.player");
        foreach (var action in new[]
                 {
                     "spotify.nav.search", "spotify.nav.queue", "spotify.nav.playlists", "spotify.nav.devices",
                 })
        {
            _ = FindAction(compactNavigation, action);
        }

        var paneStyle = Resolve(theme, "stack", "spotify.card",
            "spotify-player-card", "spotify-player-card-wide", "spotify-player-pane");
        Equal("320px", paneStyle.Get("width")?.Text);
        Equal("0", paneStyle.Get("flex-grow")?.Text);
        Equal("260px", paneStyle.Get("min-width")?.Text);
        Equal("340px", paneStyle.Get("max-width")?.Text);
        var bodyStyle = Resolve(theme, "row", "spotify.connected.panes",
            "spotify-connected-panes");
        Equal("0px", bodyStyle.Get("min-width")?.Text);
        Equal("1", bodyStyle.Get("flex-grow")?.Text);
        Equal("12px", bodyStyle.Get("gap")?.Text);
        // Grid cells adapt to the page width; a fixed-width tile centers inside
        // the cell and leaves its artwork inset from the list's leading edge.
        var playlistStyle = Resolve(theme, "row", "spotify.playlist.item",
            "spotify-media-row", "spotify-playlist-row");
        Equal("100%", playlistStyle.Get("width")?.Text);
        Equal("0px", playlistStyle.Get("min-width")?.Text);
        Equal<string?>(null, playlistStyle.Get("max-width")?.Text);
        var compactPin = snapshot.PinnedLayouts.Single(layout => layout.Id == SpotifyPresentation.CompactPinnedLayoutId);
        Equal(344d, compactPin.Surface.PreferredWidth);
        Equal(404d, compactPin.Surface.PreferredHeight);
        var queuePin = snapshot.PinnedLayouts.Single(layout => layout.Id == SpotifyPresentation.UpNextPinnedLayoutId);
        Equal(680d, queuePin.Surface.PreferredWidth);
        Equal(404d, queuePin.Surface.PreferredHeight);
        Equal(ViewNodeKind.Grid, Find(queuePin.Root!, "spotify.pinned-up-next.shell").Kind);
        Equal(320d, compactPin.Surface.MinimumWidth);
        Equal(300d, compactPin.Surface.MinimumHeight);
        Equal(ViewNodeKind.Scroll, Find(compactPin.Root!, "spotify.player.pinned-compact.card").Kind);
        Equal(0, Count(compactPin.Root!, "spotify.player.pinned-compact.attribution"));
        Equal(ViewNodeKind.Image, Find(compactPin.Root!, "spotify.player.pinned-compact.artwork").Kind);
        foreach (var playerTree in new[] { snapshot.Root, compactPin.Root! })
        {
            var toggle = FindAction(playerTree, "spotify.play-toggle");
            Equal(string.Empty, toggle.Text);
            Equal<WidgetGlyph?>(WidgetGlyph.Pause, toggle.Glyph);
            HasClass(toggle, "wrail-icon-button--primary");
            HasClass(toggle, "spotify-play");
        }
        var toggleStyle = Resolve(theme, "button", "spotify.play-toggle", "spotify-play");
        Equal("52px", toggleStyle.Get("width")?.Text);
        Equal("52px", toggleStyle.Get("height")?.Text);
        foreach (var classes in new[] { new[] { "spotify-text-action" }, new[] { "spotify-page-action", "is-quiet" }, new[] { "wrail-settings-row__action" } })
        {
            var actionStyle = Resolve(theme, "button", "spotify.text.action", classes);
            True(actionStyle.Get("background")?.Text != "transparent" && actionStyle.Get("border-color")?.Text != "transparent",
                "Spotify text actions need a themed visible button surface and border.");
            Equal("44px", actionStyle.Get("min-height")?.Text);
            Equal("14px", actionStyle.Get("font-size")?.Text);
        }
        var pinStyle = Resolve(theme, "scroll", "spotify.player.pinned-compact.card",
            "spotify-player-card", "spotify-player-card-compact", "spotify-pinned-player");
        Equal(1d, pinStyle.Get("flex-grow")?.Number);
        WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture("Spotify-Player", snapshot);
        WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture("Spotify-Compact-Pin", snapshot with
        { Root = compactPin.Root!, Surface = compactPin.Surface, InitialFocusId = compactPin.InitialFocusId,
            ActiveInputScopeId = compactPin.ActiveInputScopeId!, PinnedLayouts = [], FocusGroupEntryRequest = null });
        var upNext = snapshot.PinnedLayouts.Single(pin => pin.Id == SpotifyPresentation.UpNextPinnedLayoutId);
        WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture("Spotify-UpNext-Pin", snapshot with
        { Root = upNext.Root!, Surface = upNext.Surface, InitialFocusId = upNext.InitialFocusId,
            ActiveInputScopeId = upNext.ActiveInputScopeId!, PinnedLayouts = [], FocusGroupEntryRequest = null });
        return Task.CompletedTask;
    }

    internal static Task DesktopAcrylicBoundaries()
    {
        var theme = CompileTheme();
        var handles = new SpotifyPresentationHandleFixture();
        var ready = ReadyState();
        foreach (var playback in new[] { ready.Playback! with { Item = null }, ready.Playback! with { IsAvailable = false } })
        {
            var empty = SpotifyPresentation.Render(ready with { Playback = playback },
                handles.Compact, handles.UpNext).CreateSnapshot("spotify.no-track", 1);
            Equal(0, empty.PinnedLayouts.Count);
        }
        foreach (var state in Enum.GetValues<SpotifyWidgetViewState>())
        {
            var snapshot = SpotifyPresentation.Render(ReadyState() with { ViewState = state },
                handles.Compact, handles.UpNext).CreateSnapshot("spotify.acrylic", 1);
            Equal(WidgetSurfaceAppearance.DesktopAcrylic, snapshot.Surface!.Appearance);
            True(snapshot.ProtocolVersion >= ProtocolConstants.DesktopAcrylicVersion,
                "Desktop acrylic must advertise its protocol requirement.");
            True(ViewSnapshotValidator.Validate(snapshot with { ProtocolVersion = ProtocolConstants.DesktopAcrylicVersion - 1 })
                .Any(error => error.Path == "$.surface" && error.Code == "feature_requires_version"),
                "Older protocols must reject the desktop acrylic declaration.");
            Equal(state == SpotifyWidgetViewState.Ready ? 2 : 0, snapshot.PinnedLayouts.Count);
            foreach (var pin in snapshot.PinnedLayouts)
            {
                Equal(WidgetSurfaceAppearance.DesktopAcrylic, pin.Surface.Appearance);
                Equal("transparent", Resolve(theme, "stack", pin.Root!.Id,
                    pin.Root.StyleClasses.ToArray()).Get("background")?.Text);
                var player = FindClass(pin.Root, "spotify-pinned-player");
                Equal("transparent", Resolve(theme, "scroll", player.Id,
                    player.StyleClasses.ToArray()).Get("background")?.Text);
                if (pin.Id == SpotifyPresentation.UpNextPinnedLayoutId)
                {
                    var queue = FindClass(pin.Root, "spotify-pinned-queue");
                    var style = Resolve(theme, "stack", queue.Id, queue.StyleClasses.ToArray());
                    Equal("transparent", style.Get("background")?.Text);
                    Equal("1px", style.Get("border-left-width")?.Text);
                }
            }
            Equal("transparent", Resolve(theme, "stack", snapshot.Root.Id,
                snapshot.Root.StyleClasses.ToArray()).Get("background")?.Text);
            var roundTrip = SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot));
            Equal(WidgetSurfaceAppearance.DesktopAcrylic, roundTrip.Surface!.Appearance);
            True(roundTrip.PinnedLayouts.All(pin => pin.Surface.Appearance == WidgetSurfaceAppearance.DesktopAcrylic),
                "Serialization lost a pinned material declaration.");
        }
        foreach (var panel in new[] { "spotify-player-card", "spotify-page", "spotify-state-card" })
            True(Resolve(theme, "stack", "panel", panel).Get("background")?.Text is not null and not "transparent",
                $"The {panel} content fill must remain visible over the acrylic base.");
        return Task.CompletedTask;
    }

    private static SpotifyPresentationState ReadyState()
    {
        var playlist = new SpotifyPlaylistSummary(
            "playlist-one", "Night Drive", "Late-night focus",
            "https://i.scdn.co/image/playlist",
            "https://open.spotify.com/playlist/playlist-one",
            "spotify:playlist:playlist-one", "Listener", false, true, 1);
        var playlistItem = new SpotifyPlaylistCollectionItem(
            playlist, new WidgetCollectionItemKey("playlist.fixture"));
        var playlistSnapshot = new WidgetCursorResourceSnapshot<SpotifyPlaylistCollectionItem>(
            WidgetPagedResourceStatus.Ready, [playlistItem], null, null,
            playlistItem.Key, null, null, 1);
        var navigation = new WidgetNavigationSnapshot<SpotifyRoute>(
            SpotifyRoute.Playlists, SpotifyRoute.Playlists, 0,
            "spotify.window", null, null, 1, CancellationToken.None);
        return new(
            new(1, 1, 0, null), SpotifyWidgetViewState.Ready, static (_, _) => ValueTask.CompletedTask,
            new SpotifyPlaybackSummary(true, true, 60_000, 240_000, 1,
                SpotifyRepeatState.Off, false,
                new SpotifyPlaybackItemSummary(SpotifyPlaybackItemType.Track,
                    "Small Hours", "Northern Lines", "Night Drive",
                    "https://i.scdn.co/image/current", "spotify:track:current"),
                new(false, false, false, false, false, false, false, false), "Spotify"),
            null, "Playing Small Hours", null, 0, false, navigation,
            EmptyCursor<SpotifyMediaCollectionItem>(),
            new(SpotifyPresentationHandleFixture.Discovered("spotify.playlists.scroll", grid: true)),
            null, null, null, false, null, false, null);
    }

    private static WidgetCursorResourceSnapshot<T> EmptyCursor<T>() where T : notnull =>
        new(WidgetPagedResourceStatus.Ready, [], null, null, null, null, null, 0);

    private static WrssTheme CompileTheme()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "styles", "default.wrss"));
        var parsed = WrssParser.Parse(source, "styles/default.wrss");
        True(parsed.IsValid, string.Join(Environment.NewLine, parsed.Diagnostics));
        var compiled = WrssThemeCompiler.Compile([parsed.Document]);
        True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
        return compiled.Theme!;
    }

    private static WrssResolvedStyle Resolve(
        WrssTheme theme, string role, string id, params string[] classes) =>
        theme.Resolve(new WrssElement(role, id,
            new HashSet<string>(classes, StringComparer.Ordinal)))!;

    private static ViewNode Find(ViewNode node, string id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
            try { return Find(child, id); }
            catch (InvalidOperationException) { }
        throw new InvalidOperationException($"Missing node '{id}'.");
    }

    private static ViewNode FindClass(ViewNode node, string value)
    {
        if (node.StyleClasses.Contains(value)) return node;
        foreach (var child in node.Children)
            try { return FindClass(child, value); }
            catch (InvalidOperationException) { }
        throw new InvalidOperationException($"Missing class '{value}'.");
    }

    private static ViewNode FindAction(ViewNode node, string action)
    {
        if (node.ActionId == action) return node;
        foreach (var child in node.Children)
            try { return FindAction(child, action); }
            catch (InvalidOperationException) { }
        throw new InvalidOperationException($"Missing action '{action}'.");
    }

    private static int Count(ViewNode node, string id) =>
        (node.Id == id ? 1 : 0) + node.Children.Sum(child => Count(child, id));

    private static void MissingAction(ViewNode node, string action)
    {
        True(node.ActionId != action, $"Unexpected action '{action}'.");
        foreach (var child in node.Children) MissingAction(child, action);
    }

    private static void HasClass(ViewNode node, string value) =>
        True(node.StyleClasses.Contains(value), $"Missing class '{value}'.");

    private static void True(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}.");
    }
}
