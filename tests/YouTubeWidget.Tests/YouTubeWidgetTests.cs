using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.Samples.YouTubeWidget;
using WidgetRail.EmbeddedMediaAdapterConformance;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.YouTubeWidget.Tests;

[TestClass]
public sealed partial class YouTubeWidgetTests
{
    private const string VideoId = "M7lc1UVf-VE";

    [TestMethod]
    public async Task ExportPlayerLayoutForNativeSliderSpacing()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        try
        {
            await CommitAsync(widget, $"https://youtu.be/{VideoId}");
            var loading = widget.RenderSnapshot("youtube-layout", 1);
            await ObserveAsync(widget, loading.EmbeddedMediaSession!.PendingCommand!, EmbeddedMediaPlaybackState.Paused, 1,
                duration: 120, volume: .8);
            WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture("youtube-player", widget.RenderSnapshot("youtube-layout", 2));
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    [TestMethod]
    public void StrictParserAcceptsSupportedYouTubeLinks()
    {
        var links = new[]
        {
            $"https://youtu.be/{VideoId}",
            $"https://www.youtube.com/watch?v={VideoId}",
            $"https://youtube.com/watch?feature=share&v={VideoId}&t=4",
            $"https://m.youtube.com/shorts/{VideoId}",
            $"https://www.youtube.com/live/{VideoId}",
            $"https://www.youtube.com/embed/{VideoId}",
        };
        foreach (var link in links)
        {
            Assert.IsTrue(YouTubeLinkParser.TryParse(link, out var parsed), link);
            Assert.AreEqual(VideoId, parsed, link);
        }
    }

    [TestMethod]
    public void StrictParserRejectsForeignMalformedAndUnboundedLinks()
    {
        var links = new[]
        {
            $"http://www.youtube.com/watch?v={VideoId}",
            $"https://youtube.example/watch?v={VideoId}",
            $"https://www.youtube.com.evil.invalid/watch?v={VideoId}",
            "https://youtu.be/not-valid",
            $"https://user@youtu.be/{VideoId}",
            $"https://youtu.be:444/{VideoId}",
            "https://youtu.be/" + new string('a', YouTubeLinkParser.MaximumLinkCharacters),
        };
        foreach (var link in links)
            Assert.IsFalse(YouTubeLinkParser.TryParse(link, out _), link);
    }

    [TestMethod]
    public async Task SnapshotUsesV26BoundedYouTubeAuthorityAndAccessibleNativeControls()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var snapshot = widget.RenderSnapshot("youtube-test", 1);
        Assert.IsGreaterThanOrEqualTo(
            ProtocolConstants.EmbeddedMediaFrameDomainFamiliesVersion,
            snapshot.ProtocolVersion);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(snapshot));
        var media = snapshot.EmbeddedMediaSession!;
        Assert.AreEqual(200d, media.Surface.MinimumHeight);
        Assert.IsGreaterThanOrEqualTo(200d, media.Surface.MinimumWidth!.Value);
        CollectionAssert.AreEqual(
            new[] { "youtube.com", "googlevideo.com", "ytimg.com", "gstatic.com" },
            media.AllowedFrameDomainFamilies.ToArray());
        Assert.Contains("https://www.youtube.com", media.AllowedFrameOrigins);
        Assert.HasCount(8, media.AllowedFrameOrigins);
        Assert.IsEmpty(snapshot.PinnedLayouts);
        Assert.AreEqual("youtube.link", snapshot.InitialFocusId);
        Assert.AreEqual("youtube.root", snapshot.ActiveInputScopeId);
        Assert.AreEqual(ViewNodeKind.MediaViewport,
            Find(snapshot.Root, "youtube.viewport").Kind);
        Assert.AreEqual(YouTubeVideoWidget.ToggleActionId,
            Find(snapshot.Root, "youtube.playback.toggle").ActionId);
        Assert.AreEqual(ViewNodeKind.Slider, Find(snapshot.Root, "youtube.timeline").Kind);
        Assert.AreEqual(ViewNodeKind.Slider, Find(snapshot.Root, "youtube.volume").Kind);
    }

    [TestMethod]
    public async Task AcceptedRoutesGateFocusQuickActionsAndPageShortcuts()
    {
        var widget = await CreateConfiguredSearchWidgetAsync();

        var search = widget.RenderSnapshot("youtube-test", 1);
        Assert.AreEqual("youtube.search.query", search.InitialFocusId);
        Assert.AreEqual("youtube.search.query",
            Find(search.Root, "youtube.search.page").InitialChildFocusId);
        Assert.IsNotNull(TryFind(search.Root, "youtube.section.header"));
        Assert.IsNotNull(TryFind(search.Root, "youtube.section.settings.hint"));
        var searchRoot = Find(search.Root, "youtube.root");
        AssertSectionShortcuts(searchRoot);
        Assert.IsEmpty(search.QuickActions);
        Assert.IsEmpty(Find(search.Root, "youtube.search.page").Shortcuts);

        var playerInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.RightBumper,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.search.query",
            Sequence: 1,
            ActiveInputScopeId: search.ActiveInputScopeId,
            SnapshotSequence: search.Sequence)));
        await playerInvalidated;
        var link = widget.RenderSnapshot("youtube-test", 2);
        Assert.AreEqual("youtube.link", link.InitialFocusId);
        Assert.AreEqual("youtube.player.page", link.FocusGroupEntryRequest!.GroupId);
        Assert.AreEqual(1L, link.FocusGroupEntryRequest.RequestId);
        Assert.IsEmpty(link.QuickActions);
        AssertSectionShortcuts(Find(link.Root, "youtube.root"));

        var discoverInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.LeftBumper,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.link",
            Sequence: 2,
            ActiveInputScopeId: link.ActiveInputScopeId,
            SnapshotSequence: link.Sequence)));
        await discoverInvalidated;
        var returnedSearch = widget.RenderSnapshot("youtube-test", 3);
        Assert.AreEqual("youtube.search.page",
            returnedSearch.FocusGroupEntryRequest!.GroupId);
        Assert.AreEqual(2L, returnedSearch.FocusGroupEntryRequest.RequestId);

        var playerHeaders = Descendants(returnedSearch.Root).Where(node =>
            node.ActionId == "youtube.link.open" && node.IsFocusable).ToArray();
        Assert.HasCount(2, playerHeaders,
            "Compact and expanded navigation must expose the same Player destination.");
        Assert.AreEqual(playerHeaders[0].FocusPersistenceId,
            playerHeaders[1].FocusPersistenceId);
        var playerHeader = playerHeaders[0];
        var headerInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.A,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: playerHeader.Id,
            Sequence: 3,
            ActiveInputScopeId: returnedSearch.ActiveInputScopeId,
            SnapshotSequence: returnedSearch.Sequence)));
        await headerInvalidated;
        var headerSelectedPlayer = widget.RenderSnapshot("youtube-test", 4);
        Assert.IsNull(headerSelectedPlayer.FocusGroupEntryRequest,
            "A on a persistent section header must not force content entry.");
        var selectedPlayerHeaders = Descendants(headerSelectedPlayer.Root).Where(node =>
            node.ActionId == "youtube.link.open" && node.IsSelected == true).ToArray();
        Assert.HasCount(2, selectedPlayerHeaders);
        Assert.IsTrue(selectedPlayerHeaders.All(node =>
                node.FocusPersistenceId == playerHeader.FocusPersistenceId),
            "The logical Player header must retain its responsive focus identity.");

        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var loading = widget.RenderSnapshot("youtube-test", 5);
        Assert.AreEqual("youtube.link", loading.InitialFocusId);
        Assert.IsEmpty(loading.QuickActions);
        AssertSectionShortcuts(Find(loading.Root, "youtube.root"));
        var load = loading.EmbeddedMediaSession!.PendingCommand!;

        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, 1,
            duration: 120);
        var ready = widget.RenderSnapshot("youtube-test", 6);
        var expectedQuickActions = new[]
        {
            new WidgetQuickAction(ControllerButton.X,
                YouTubeVideoWidget.ToggleActionId, "Play"),
            new WidgetQuickAction(ControllerButton.LeftTrigger,
                YouTubeVideoWidget.SeekBackwardActionId, "Seek backward 10 seconds",
                RepeatPolicy: ControllerActionRepeatPolicy.WhileHeld) { TrayOffer = new("seek-back", VideoId) { EmbeddedSessionId = YouTubeVideoWidget.SessionId } },
            new WidgetQuickAction(ControllerButton.RightTrigger,
                YouTubeVideoWidget.SeekForwardActionId, "Seek forward 10 seconds",
                RepeatPolicy: ControllerActionRepeatPolicy.WhileHeld) { TrayOffer = new("seek-forward", VideoId) { EmbeddedSessionId = YouTubeVideoWidget.SessionId } },
        };
        Assert.AreEqual("youtube.playback.toggle", ready.InitialFocusId);
        CollectionAssert.AreEqual(expectedQuickActions, ready.QuickActions.ToArray());
        var readyRoot = Find(ready.Root, "youtube.root");
        AssertSectionShortcuts(readyRoot);
        Assert.IsTrue(readyRoot.Shortcuts.Any(shortcut =>
            shortcut.Button == ControllerButton.X &&
            shortcut.ActionId == YouTubeVideoWidget.ToggleActionId));
        Assert.IsTrue(readyRoot.Shortcuts.Any(shortcut =>
            shortcut.Button == ControllerButton.LeftTrigger &&
            shortcut.ActionId == YouTubeVideoWidget.SeekBackwardActionId &&
            shortcut.RepeatPolicy == ControllerActionRepeatPolicy.WhileHeld));
        Assert.IsTrue(readyRoot.Shortcuts.Any(shortcut =>
            shortcut.Button == ControllerButton.RightTrigger &&
            shortcut.ActionId == YouTubeVideoWidget.SeekForwardActionId &&
            shortcut.RepeatPolicy == ControllerActionRepeatPolicy.WhileHeld));

        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.search.open-route", "youtube.root"));
        var finalSearch = widget.RenderSnapshot("youtube-test", 7);
        Assert.AreEqual("youtube.search.query", finalSearch.InitialFocusId);
        Assert.IsEmpty(finalSearch.QuickActions.Where(action => action.OnDashboard));
        Assert.IsFalse(finalSearch.QuickActions.Any(action => action.TrayOffer?.Id == "play-pause"),
            "An unstarted video requires visible activation.");
        AssertSectionShortcuts(Find(finalSearch.Root, "youtube.root"));
        await WidgetTestHost.DestroyAsync(widget);

        var errorWidget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(errorWidget, $"https://youtu.be/{VideoId}");
        var errorLoad = errorWidget.RenderSnapshot("youtube-test", 1)
            .EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(errorWidget, errorLoad, EmbeddedMediaPlaybackState.Error, 1,
            errorCode: "embedding-disabled");
        var error = errorWidget.RenderSnapshot("youtube-test", 2);
        Assert.IsEmpty(error.QuickActions);
        var errorRoot = Find(error.Root, "youtube.root");
        AssertSectionShortcuts(errorRoot);
        Assert.IsFalse(errorRoot.Shortcuts.Any(shortcut => shortcut.Button is
            ControllerButton.X or ControllerButton.LeftTrigger or ControllerButton.RightTrigger));
        await WidgetTestHost.DestroyAsync(errorWidget);
    }

    [TestMethod]
    public async Task RetainedVideoLinkRouteAndFullscreenStatesRemainValid()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");

        var loading = widget.RenderSnapshot("youtube-test", 1);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(loading));
        var loadingFullscreen = Find(loading.Root, "youtube.player.fullscreen");
        Assert.IsTrue(loadingFullscreen.IsDisabled);
        Assert.IsNull(Find(loading.Root, "youtube.link").Focus!.Up);

        var load = loading.EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, 1,
            duration: 120);
        var ready = widget.RenderSnapshot("youtube-test", 2);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(ready));
        Assert.IsTrue(Find(ready.Root, "youtube.player.fullscreen").IsDisabled is not true);
        Assert.IsNull(Find(ready.Root, "youtube.link").Focus!.Up);

        // Fullscreen is host-owned: the player route declares only the capability
        // and offers the reserved entry action. The widget holds no fullscreen
        // state, so repeated renders cannot disagree about the mode, and no B
        // shortcut is needed - or possible - to leave it.
        Assert.IsTrue(ready.EmbeddedMediaSession!.SupportedPresentations.Contains(
            MediaPresentationKind.OverlayFullscreen));
        Assert.AreEqual("host.embeddedMediaSession.enterFullscreen",
            Find(ready.Root, "youtube.player.fullscreen").ActionId);
        var settingsShortcut = Find(ready.Root, "youtube.root").Shortcuts
            .Single(shortcut => shortcut.Button == ControllerButton.Y);
        Assert.AreEqual("youtube.setup.open", settingsShortcut.ActionId);
        Assert.IsNull(settingsShortcut.Label);
        Assert.IsEmpty(Find(ready.Root, "youtube.root").Shortcuts
            .Where(shortcut => shortcut.Button == ControllerButton.B));

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.EnterFullscreenActionId, "youtube.player.fullscreen"));
        var afterEnter = widget.RenderSnapshot("youtube-test", 3);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(afterEnter));
        Assert.IsTrue(afterEnter.EmbeddedMediaSession!.SupportedPresentations.Contains(
            MediaPresentationKind.OverlayFullscreen));
        Assert.AreEqual("host.embeddedMediaSession.enterFullscreen",
            Find(afterEnter.Root, "youtube.player.fullscreen").ActionId);

        // The Link route renders the same retained live player, so it preserves
        // the host-owned fullscreen capability while Y remains Settings.
        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.search.open-route", "youtube.root"));
        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.link.open", "youtube.link.open"));
        var retainedLink = widget.RenderSnapshot("youtube-test", 4);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(retainedLink));
        Assert.IsNotNull(TryFind(retainedLink.Root, "youtube.player.fullscreen"));
        Assert.IsNull(Find(retainedLink.Root, "youtube.link").Focus!.Up);
        Assert.IsTrue(retainedLink.EmbeddedMediaSession!.SupportedPresentations.Contains(
            MediaPresentationKind.OverlayFullscreen));
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task SettingsShortcutReturnsToItsActualFocusedOpener()
    {
        var widget = await CreateConfiguredSearchWidgetAsync();
        var search = widget.RenderSnapshot("youtube-test", 1);
        var setupInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.Y,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.search.query",
            Sequence: 1,
            ActiveInputScopeId: search.ActiveInputScopeId,
            SnapshotSequence: search.Sequence)));
        await setupInvalidated;

        var setup = widget.RenderSnapshot("youtube-test", 2);
        var appBar = Find(setup.Root, "youtube.setup.appbar");
        Assert.AreEqual("youtube.setup.back", appBar.InitialChildFocusId);
        Assert.AreNotEqual(true,
            Find(setup.Root, "youtube.setup.back").IsDisabled);
        Assert.AreEqual("youtube.setup.back", Find(setup.Root, "youtube.application.root")
            .Shortcuts.Single(shortcut => shortcut.Button == ControllerButton.B).ActionId);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(setup));

        var returnInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.B,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.setup.key",
            Sequence: 2,
            ActiveInputScopeId: setup.ActiveInputScopeId,
            SnapshotSequence: setup.Sequence)));
        await returnInvalidated;
        var returned = widget.RenderSnapshot("youtube-test", 3);
        Assert.AreEqual("youtube.search.query", returned.InitialFocusId);
        Assert.IsNotNull(TryFind(returned.Root, "youtube.search.page"));
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task UnconfiguredPlayerKeepsSettingsReturnWithoutAdvertisingDiscoverBumpers()
    {
        var widget = WidgetTestHost.Attach(
            new YouTubeVideoWidget(new FakeApplicationService(configured: false)),
            new WidgetTestHostServicesBuilder().Build());
        var probed = NextInvalidation(widget);
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        await probed;

        var firstRunSetup = widget.RenderSnapshot("youtube-test", 1);
        Assert.IsEmpty(Find(firstRunSetup.Root, "youtube.application.root").Shortcuts
            .Where(shortcut => shortcut.Button == ControllerButton.B));

        var playerInvalidated = NextInvalidation(widget);
        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.link.open", "youtube.link.open"));
        await playerInvalidated;
        var player = widget.RenderSnapshot("youtube-test", 2);
        var playerRoot = Find(player.Root, "youtube.root");
        Assert.IsFalse(playerRoot.Shortcuts.Any(shortcut => shortcut.Button is
            ControllerButton.LeftBumper or ControllerButton.RightBumper));
        Assert.AreEqual("youtube.setup.open", playerRoot.Shortcuts
            .Single(shortcut => shortcut.Button == ControllerButton.Y).ActionId);
        var discover = Descendants(player.Root).Where(node =>
            node.ActionId == "youtube.search.open-route" && node.IsFocusable).ToArray();
        Assert.HasCount(2, discover);
        Assert.IsTrue(discover.All(node => node.IsDisabled == true));

        var setupInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.Y,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.link",
            Sequence: 1,
            ActiveInputScopeId: player.ActiveInputScopeId,
            SnapshotSequence: player.Sequence)));
        await setupInvalidated;
        var setup = widget.RenderSnapshot("youtube-test", 3);
        Assert.AreEqual("youtube.setup.back", Find(setup.Root, "youtube.application.root")
            .Shortcuts.Single(shortcut => shortcut.Button == ControllerButton.B).ActionId);

        var returnInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.B,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.setup.key",
            Sequence: 2,
            ActiveInputScopeId: setup.ActiveInputScopeId,
            SnapshotSequence: setup.Sequence)));
        await returnInvalidated;
        var returned = widget.RenderSnapshot("youtube-test", 4);
        Assert.AreEqual("youtube.link", returned.InitialFocusId);
        Assert.IsNotNull(TryFind(returned.Root, "youtube.player.page"));
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task AcceptedPlayerSnapshotAndStylesStayCompactAccessibleAndStateful()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        var empty = widget.RenderSnapshot("youtube-test", 1);
        var emptyLink = Find(empty.Root, "youtube.link");
        Assert.AreEqual("Paste a YouTube link", emptyLink.Text);
        Assert.IsNull(empty.EmbeddedMediaSession);
        Assert.IsNull(TryFind(empty.Root, "youtube.control-deck"));
        Assert.AreEqual(string.Empty, emptyLink.TextEntryValue);
        Assert.Contains("youtube-link", emptyLink.StyleClasses);
        Assert.Contains("is-empty", emptyLink.StyleClasses);
        Assert.DoesNotContain("has-value", emptyLink.StyleClasses);

        var link = $"https://youtu.be/{VideoId}";
        await CommitAsync(widget, link);
        var loading = widget.RenderSnapshot("youtube-test", 2);
        var load = loading.EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, 1,
            duration: 120);
        var ready = widget.RenderSnapshot("youtube-test", 3);
        var enteredLink = Find(ready.Root, "youtube.link");
        Assert.AreEqual(link, enteredLink.Text);
        Assert.AreEqual(link, enteredLink.TextEntryValue);
        Assert.Contains("youtube-link", enteredLink.StyleClasses);
        Assert.Contains("has-value", enteredLink.StyleClasses);
        Assert.DoesNotContain("is-empty", enteredLink.StyleClasses);

        Assert.AreEqual("Now playing", Find(ready.Root, "youtube.title").Text);
        Assert.IsNotNull(Find(ready.Root, "youtube.status").Text);
        var header = Find(ready.Root, "youtube.section.header");
        CollectionAssert.AreEqual(
            new[] { "youtube.sections.compact", "youtube.setup.open" },
            header.Children.Select(child => child.Id).ToArray());
        var compactNavigation = Find(ready.Root, "youtube.sections.compact");
        Assert.AreEqual(ResponsiveVisibility.CompactOnly, compactNavigation.VisibleWhen);
        Assert.AreEqual("youtube.section.previous.hint", compactNavigation.Children[0].Id);
        Assert.AreEqual("youtube.section.next.hint", compactNavigation.Children[^1].Id);
        Assert.IsFalse(Find(ready.Root, "youtube.section.settings.hint").IsFocusable);
        Assert.AreEqual("youtube.setup.open", Find(ready.Root, "youtube.setup.open").ActionId);
        Assert.AreEqual("youtube.sections.body", ready.Root.Children[1].Id);
        Assert.AreEqual(1, Descendants(ready.Root).Count(node =>
            node.Id == "youtube.player.page"));

        var toggle = Find(ready.Root, "youtube.playback.toggle");
        Assert.AreEqual(WidgetGlyph.Play, toggle.Glyph);
        Assert.AreEqual(YouTubeVideoWidget.ToggleActionId, toggle.ActionId);
        Assert.AreEqual("Play", toggle.AccessibilityLabel);
        Assert.IsNull(TryFind(ready.Root, "youtube.playback.seek-backward"));
        Assert.IsNull(TryFind(ready.Root, "youtube.playback.seek-forward"));
        var fullscreen = Find(ready.Root, "youtube.player.fullscreen");
        Assert.AreEqual(WidgetGlyph.Fullscreen, fullscreen.Glyph);
        Assert.AreEqual(YouTubeVideoWidget.EnterFullscreenActionId, fullscreen.ActionId);
        Assert.AreEqual("Fullscreen", fullscreen.AccessibilityLabel);
        var captions = Find(ready.Root, YouTubeVideoWidget.CaptionsActionId);
        Assert.AreEqual(YouTubeVideoWidget.CaptionsActionId, captions.ActionId);
        Assert.AreEqual("Captions and player settings", captions.AccessibilityLabel);

        CollectionAssert.AreEqual(
            new[]
            {
                "youtube.playback.toggle",
                "youtube.player.fullscreen",
                "youtube.player.captions",
                "youtube.timeline-group",
            },
            Find(ready.Root, "youtube.controls").Children.Select(child => child.Id).ToArray());
        CollectionAssert.AreEqual(
            new[] { "youtube.position", "youtube.timeline", "youtube.duration", "youtube.volume" },
            Find(ready.Root, "youtube.timeline-group").Children
                .Select(child => child.Id).ToArray());
        Assert.AreEqual(ViewNodeKind.Slider, Find(ready.Root, "youtube.timeline").Kind);
        Assert.AreEqual(ViewNodeKind.Slider, Find(ready.Root, "youtube.volume").Kind);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.ToggleActionId, "youtube.playback.toggle"));
        var play = widget.RenderSnapshot("youtube-test", 4).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, play, EmbeddedMediaPlaybackState.Playing, 2,
            position: 10, duration: 120);
        var playingToggle = Find(widget.RenderSnapshot("youtube-test", 5).Root,
            "youtube.playback.toggle");
        Assert.AreEqual(WidgetGlyph.Pause, playingToggle.Glyph);
        Assert.AreEqual(YouTubeVideoWidget.ToggleActionId, playingToggle.ActionId);
        Assert.AreEqual("Pause", playingToggle.AccessibilityLabel);

        var styles = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "styles", "default.wrss"));
        StringAssert.Contains(styles,
            ".youtube-link { width: 100%; min-height: 36px; padding: 3px 12px; color: var(--text);");
        StringAssert.Contains(styles,
            ".youtube-link.is-empty { color: var(--text-subdued); }");
        Assert.DoesNotContain(".youtube-link.has-value", styles);
        StringAssert.Contains(styles,
            ".youtube-controls { width: 100%; min-width: 0px; min-height: 36px;");
        StringAssert.Contains(styles,
            ".youtube-timeline-group { min-width: 156px; min-height: 34px;");
        StringAssert.Contains(styles,
            ".youtube-volume { min-width: 80px; height: 32px; flex-grow: 1;");
        StringAssert.Contains(styles,
            ".youtube-section-header { width: 100%; min-width: 0px; align: center; justify: end; gap: 12px;");
        StringAssert.Contains(styles,
            ".youtube-section-navigation { min-width: 0px; flex-grow: 1; }");
        StringAssert.Contains(styles,
            ".youtube-section-bumper-key { font-size: var(--controller-glyph-size, 24px);");
        Assert.DoesNotContain(".youtube-section-bumper-key { height: 100%", styles);
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task PlayerSettingsPublishBoundedPreferencesAndRetainLastObservationOnRejection()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var load = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Paused, 1,
            duration: 120, playbackRate: 1);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.CaptionsActionId, YouTubeVideoWidget.CaptionsActionId));
        var settings = widget.RenderSnapshot("youtube-test", 2);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(settings));
        Assert.IsFalse(Descendants(settings.Root).SelectMany(node => node.Shortcuts)
            .Any(shortcut => shortcut.Button is ControllerButton.LeftBumper or
                ControllerButton.RightBumper or ControllerButton.Y),
            "Root section and configuration shortcuts must not leak into player dialogs.");
        Assert.AreEqual(WidgetSurfaceAxisMode.Preferred, settings.Surface!.HeightMode);
        var settingsRoot = Find(settings.Root, "youtube.player.settings");
        var settingsTitle = Find(settings.Root, "youtube.player.settings.title");
        var settingsContent = Find(settings.Root, "youtube.player.settings.content");
        var settingsScroll = Find(settings.Root, "youtube.player.settings.scroll");
        Assert.AreSame(settingsTitle, settingsRoot.Children[0]);
        Assert.AreSame(settingsContent, settingsRoot.Children[1]);
        Assert.Contains("wrail-dialog__content", settingsContent.StyleClasses);
        Assert.AreSame(settingsScroll, settingsContent.Children.Single());
        Assert.AreEqual(ViewNodeKind.Scroll, settingsScroll.Kind);
        Assert.AreEqual(ScrollAxis.Vertical, settingsScroll.ScrollAxis);
        Assert.Contains("youtube-player-settings-scroll", settingsScroll.StyleClasses);
        Assert.IsNull(TryFind(settingsScroll, "youtube.player.settings.title"));
        foreach (var (id, action) in new[]
                 {
                     ("youtube.player.settings.rate-row.action", YouTubeVideoWidget.PlaybackRateActionId),
                     ("youtube.player.settings.muted", YouTubeVideoWidget.MutedActionId),
                     ("youtube.player.settings.loop", YouTubeVideoWidget.LoopActionId),
                     ("youtube.player.settings.captions-row.action", YouTubeVideoWidget.CaptionsActionId),
                     ("youtube.player.settings.open-row.action", YouTubeVideoWidget.OpenInYouTubeActionId),
                 })
        {
            var actionNode = Find(settingsScroll, id);
            Assert.AreEqual(action, actionNode.ActionId, $"{id} lost its exact action authority.");
            Assert.AreNotEqual(true, actionNode.IsDisabled, $"{id} became unreachable.");
        }
        Assert.AreEqual(YouTubeVideoWidget.PlayerSettingsBackActionId,
            settingsRoot.Shortcuts.Single(shortcut => shortcut.Button == ControllerButton.B).ActionId);
        Assert.AreEqual("Auto · managed by YouTube",
            Find(settings.Root, "youtube.player.settings.quality.value").Text);
        var settingsStyles = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "styles", "default.wrss"));
        var parsedStyles = WidgetRail.WidgetStyling.WrssParser.Parse(settingsStyles, "styles/default.wrss");
        Assert.IsTrue(parsedStyles.IsValid);
        Assert.IsEmpty(WidgetRail.WidgetStyling.WinUiStyleDiagnostics.Analyze(parsedStyles.Document));
        StringAssert.Contains(settingsStyles,
            ".youtube-player-settings { width: 100%; min-width: 0px; min-height: 0px;");
        Assert.DoesNotContain(".youtube-player-settings { width: 100%; height: 100%;",
            settingsStyles);
        StringAssert.Contains(settingsStyles,
            ".wrail-dialog__content { min-height: 0px; flex-grow: 1; }");
        StringAssert.Contains(settingsStyles,
            ".youtube-player-settings-scroll { width: 100%; min-width: 0px; min-height: 0px; flex-grow: 1;");

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.PlaybackRateActionId,
            "youtube.player.settings.rate-row.action"));
        var picker = widget.RenderSnapshot("youtube-test", 3);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(picker));
        Assert.AreEqual(WidgetSurfaceAxisMode.Content, picker.Surface!.HeightMode);
        foreach (var rate in new[] { "0.5", "0.75", "1", "1.25", "1.5", "2" })
            Assert.IsNotNull(TryFind(picker.Root, $"youtube.player.settings.rate.{rate}"));

        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.player.settings.rate.1.5", "youtube.player.settings.rate.1.5"));
        var setRate = widget.RenderSnapshot("youtube-test", 4).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.SetPlaybackRate, setRate.Kind);
        Assert.AreEqual(1.5, setRate.PlaybackRate);
        await ObserveAsync(widget, setRate, EmbeddedMediaPlaybackState.Paused, 2,
            duration: 120, playbackRate: 1.5);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.PlaybackRateBackActionId,
            "youtube.player.settings.rate-picker"));
        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.MutedActionId, "youtube.player.settings.muted"));
        var setMuted = widget.RenderSnapshot("youtube-test", 5).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.SetMuted, setMuted.Kind);
        Assert.AreEqual(true, setMuted.Muted);
        await ObserveAsync(widget, setMuted, EmbeddedMediaPlaybackState.Paused, 3,
            duration: 120, playbackRate: 1.5, muted: true);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.LoopActionId, "youtube.player.settings.loop"));
        var setLoop = widget.RenderSnapshot("youtube-test", 6).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.SetLoop, setLoop.Kind);
        Assert.AreEqual(true, setLoop.Loop);
        await ObserveAsync(widget, setLoop, EmbeddedMediaPlaybackState.Paused, 4,
            duration: 120, playbackRate: 1.5, muted: true, loop: true);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.PlaybackRateActionId,
            "youtube.player.settings.rate-row.action"));
        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.player.settings.rate.1.25", "youtube.player.settings.rate.1.25"));
        var rejected = widget.RenderSnapshot("youtube-test", 7).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, rejected, EmbeddedMediaPlaybackState.Error, 5,
            duration: 120, playbackRate: 1.5, muted: true, loop: true,
            errorCode: "command-unsupported");
        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.PlaybackRateBackActionId,
            "youtube.player.settings.rate-picker"));
        var afterRejection = widget.RenderSnapshot("youtube-test", 8);
        Assert.IsNull(afterRejection.EmbeddedMediaSession!.PendingCommand);
        Assert.AreEqual("That setting is unavailable for the current YouTube video.",
            Find(afterRejection.Root, "youtube.player.settings.error").Text);
        Assert.IsNotNull(TryFind(
            Find(afterRejection.Root, "youtube.player.settings.scroll"),
            "youtube.player.settings.error"));
        Assert.AreEqual("1.5×",
            Find(afterRejection.Root, "youtube.player.settings.rate-row.value").Text);
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task SearchRetainsOnlyAnEstablishedSessionAndPlayerReturnDoesNotReload()
    {
        var widget = WidgetTestHost.Attach(
            new YouTubeVideoWidget(new FakeApplicationService()),
            new WidgetTestHostServicesBuilder().Build());
        var configured = NextInvalidation(widget);
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        await configured;

        var home = widget.RenderSnapshot("youtube-test", 1);
        Assert.IsNull(home.EmbeddedMediaSession);
        Assert.IsNotNull(TryFind(home.Root, "youtube.search.page"));
        Assert.IsNull(TryFind(home.Root, "youtube.video.pin"));

        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.link.open", "youtube.link.open"));
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var loading = widget.RenderSnapshot("youtube-test", 2);
        var load = loading.EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Playing, 1,
            position: 37, duration: 120, volume: 0.55);

        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.search.open-route", "youtube.root"));
        var hidden = widget.RenderSnapshot("youtube-test", 3);
        Assert.AreEqual("host.embeddedMediaSession.pin", Find(hidden.Root, "youtube.video.pin").ActionId);
        Assert.IsTrue(hidden.EmbeddedMediaSession!.SupportedPresentations.Contains(MediaPresentationKind.CompactPinned));
        Assert.IsTrue(hidden.QuickActions.Single(action => action.TrayOffer?.Id == "play-pause").DockSelected);
        Assert.IsTrue(hidden.QuickActions.All(action => !action.OnDashboard));
        Assert.AreEqual(ProtocolConstants.DockSelectionVersion, hidden.ProtocolVersion);
        Assert.AreEqual("youtube.search.query",
            Find(hidden.Root, "youtube.search.controls").InitialChildFocusId);
        Assert.IsNotNull(hidden.EmbeddedMediaSession);
        Assert.IsNull(hidden.EmbeddedMediaSession.PendingCommand);
        Assert.IsNull(TryFind(hidden.Root, "youtube.viewport"));
        Assert.IsNotNull(TryFind(hidden.Root, "youtube.player.return"));
        Assert.IsEmpty(ViewSnapshotValidator.Validate(hidden));

        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.player.return", "youtube.player.return"));
        var returned = widget.RenderSnapshot("youtube-test", 4);
        Assert.IsNotNull(returned.EmbeddedMediaSession);
        Assert.IsNull(returned.EmbeddedMediaSession.PendingCommand);
        Assert.IsNotNull(TryFind(returned.Root, "youtube.viewport"));
        Assert.AreEqual("host.embeddedMediaSession.pin", Find(returned.Root, "youtube.video.pin").ActionId);
        Assert.IsFalse(returned.Root.Shortcuts.Any(shortcut => shortcut.Button == ControllerButton.B));
        Assert.AreEqual(hidden.EmbeddedMediaSession.EntryAsset, returned.EmbeddedMediaSession.EntryAsset);
        CollectionAssert.AreEqual(
            hidden.EmbeddedMediaSession.Resources.ToArray(),
            returned.EmbeddedMediaSession.Resources.ToArray());
        Assert.IsEmpty(ViewSnapshotValidator.Validate(returned));
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task CommittedLinkCuesWithoutAutoplayThenPlayUsesTypedCommand()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var loading = widget.RenderSnapshot("youtube-test", 1);
        var load = loading.EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Load, load.Kind);
        Assert.AreEqual(VideoId, load.MediaKey);

        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, eventSequence: 1);
        var ready = widget.RenderSnapshot("youtube-test", 2);
        Assert.IsNull(ready.EmbeddedMediaSession!.PendingCommand);
        StringAssert.Contains(Find(ready.Root, "youtube.status").Text!, "press Play");

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.ToggleActionId, "youtube.playback.toggle"));
        var play = widget.RenderSnapshot("youtube-test", 3).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Play, play.Kind);
        Assert.IsGreaterThan(load.Sequence, play.Sequence);
    }

    [TestMethod]
    public async Task TypedPlaybackEventsDrivePauseSeekVolumeAndRejectStaleAuthority()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://www.youtube.com/watch?v={VideoId}");
        var load = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, 1);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.ToggleActionId, "youtube.playback.toggle"));
        var play = widget.RenderSnapshot("youtube-test", 2).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, play, EmbeddedMediaPlaybackState.Playing, 2,
            position: 14, duration: 120, volume: 0.65);
        var playing = widget.RenderSnapshot("youtube-test", 3);
        Assert.AreEqual("Playing", Find(playing.Root, "youtube.status").Text);
        Assert.AreEqual(14d, Find(playing.Root, "youtube.timeline").Value);
        Assert.AreEqual(0.65d, Find(playing.Root, "youtube.volume").Value);

        await widget.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = YouTubeVideoWidget.SessionId,
            Sequence = 3,
            CommandSequence = play.Sequence - 1,
            MediaKey = VideoId,
            State = EmbeddedMediaPlaybackState.Error,
            PositionSeconds = 0,
            DurationSeconds = 0,
            Volume = 0,
            ErrorCode = "embedding-disabled",
        });
        Assert.AreEqual("Playing",
            Find(widget.RenderSnapshot("youtube-test", 4).Root, "youtube.status").Text);
    }

    [TestMethod]
    public async Task Widge93CorrelatedSeekLoadingKeepsOtherControlsAvailableUntilPlaybackSettles()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://www.youtube.com/watch?v={VideoId}");
        var load = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, 1);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.ToggleActionId, "youtube.playback.toggle"));
        var play = widget.RenderSnapshot("youtube-test", 2).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, play, EmbeddedMediaPlaybackState.Playing, 2,
            position: 14, duration: 120, volume: 0.65);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.SeekForwardActionId, "youtube.root"));
        var seek = widget.RenderSnapshot("youtube-test", 3).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, seek, EmbeddedMediaPlaybackState.Loading, 3,
            position: 24, duration: 120, volume: 0.65);

        var buffering = widget.RenderSnapshot("youtube-test", 4);
        Assert.IsNull(buffering.EmbeddedMediaSession!.PendingCommand);
        Assert.AreEqual("Buffering YouTube video…", Find(buffering.Root, "youtube.status").Text);
        var bufferingToggle = Find(buffering.Root, "youtube.playback.toggle");
        Assert.AreEqual(WidgetGlyph.Pause, bufferingToggle.Glyph);
        Assert.AreEqual("Pause", bufferingToggle.AccessibilityLabel);
        Assert.IsTrue(bufferingToggle.IsDisabled is not true);
        Assert.IsNull(TryFind(buffering.Root, "youtube.playback.seek-backward"));
        Assert.IsNull(TryFind(buffering.Root, "youtube.playback.seek-forward"));
        AssertHeldSeekDeclared(buffering, "while buffering");
        Assert.IsTrue(Find(buffering.Root, "youtube.timeline").IsDisabled is not true);
        Assert.IsTrue(Find(buffering.Root, "youtube.volume").IsDisabled is not true);

        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.search.open-route", "youtube.root"));
        var hidden = widget.RenderSnapshot("youtube-test", 5);
        StringAssert.Contains(Find(hidden.Root, "youtube.player.return").Text!, "Playing",
            "The retained row must use the same settled playback semantic as the transport glyph.");
        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.player.return", "youtube.player.return"));

        await widget.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = YouTubeVideoWidget.SessionId,
            Sequence = 4,
            CommandSequence = 0,
            MediaKey = VideoId,
            State = EmbeddedMediaPlaybackState.Playing,
            PositionSeconds = 24,
            DurationSeconds = 120,
            Volume = 0.65,
        });
        var settled = widget.RenderSnapshot("youtube-test", 6);
        Assert.AreEqual("Playing", Find(settled.Root, "youtube.status").Text);
        Assert.IsTrue(Find(settled.Root, "youtube.playback.toggle").IsDisabled is not true);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(settled));
    }

    [TestMethod]
    public async Task Widge93PausedSeekLoadingRetainsPlaySemanticUntilPlaybackSettles()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://www.youtube.com/watch?v={VideoId}");
        var load = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, 1,
            duration: 120, volume: 0.65);
        await widget.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = YouTubeVideoWidget.SessionId,
            Sequence = 2,
            CommandSequence = 0,
            MediaKey = VideoId,
            State = EmbeddedMediaPlaybackState.Paused,
            PositionSeconds = 14,
            DurationSeconds = 120,
            Volume = 0.65,
        });

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.SeekForwardActionId, "youtube.root"));
        var seek = widget.RenderSnapshot("youtube-test", 2).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, seek, EmbeddedMediaPlaybackState.Loading, 3,
            position: 24, duration: 120, volume: 0.65);

        var buffering = widget.RenderSnapshot("youtube-test", 3);
        var toggle = Find(buffering.Root, "youtube.playback.toggle");
        Assert.AreEqual("Buffering YouTube video…", Find(buffering.Root, "youtube.status").Text);
        Assert.AreEqual(WidgetGlyph.Play, toggle.Glyph);
        Assert.AreEqual("Play", toggle.AccessibilityLabel);
        Assert.IsTrue(toggle.IsDisabled is not true);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(buffering));

        await widget.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = YouTubeVideoWidget.SessionId,
            Sequence = 4,
            CommandSequence = 0,
            MediaKey = VideoId,
            State = EmbeddedMediaPlaybackState.Paused,
            PositionSeconds = 24,
            DurationSeconds = 120,
            Volume = 0.65,
        });
        var settled = widget.RenderSnapshot("youtube-test", 4);
        Assert.AreEqual("Paused", Find(settled.Root, "youtube.status").Text);
        Assert.AreEqual(WidgetGlyph.Play, Find(settled.Root, "youtube.playback.toggle").Glyph);
    }

    [TestMethod]
    public async Task Widge93TransportShortcutsDispatchExactCommandsInStableAndSeekBufferingStates()
    {
        var cases = new[]
        {
            (EmbeddedMediaPlaybackState.Playing, false),
            (EmbeddedMediaPlaybackState.Paused, false),
            (EmbeddedMediaPlaybackState.Playing, true),
            (EmbeddedMediaPlaybackState.Paused, true),
        };
        var routes = new[]
        {
            ControllerInputContext.DashboardQuickAction,
            ControllerInputContext.OpenWidget,
        };
        var buttons = new[]
        {
            ControllerButton.X,
            ControllerButton.LeftTrigger,
            ControllerButton.RightTrigger,
        };

        foreach (var (playbackState, seekBuffering) in cases)
        foreach (var route in routes)
        foreach (var button in buttons)
        {
            var (widget, snapshot, position) = await CreateTransportWidgetAsync(
                playbackState, seekBuffering);
            var expectedActionId = button switch
            {
                ControllerButton.X => YouTubeVideoWidget.ToggleActionId,
                ControllerButton.LeftTrigger => YouTubeVideoWidget.SeekBackwardActionId,
                ControllerButton.RightTrigger => YouTubeVideoWidget.SeekForwardActionId,
                _ => throw new InvalidOperationException(),
            };
            Assert.IsTrue(snapshot.QuickActions.Any(action =>
                action.Button == button && action.ActionId == expectedActionId));
            Assert.IsTrue(Find(snapshot.Root, "youtube.root").Shortcuts.Any(shortcut =>
                shortcut.Button == button && shortcut.ActionId == expectedActionId));

            var invalidated = NextInvalidation(widget);
            var handled = await widget.OnControllerInputAsync(new ControllerInputEvent(
                button,
                ControllerEventPhase.Pressed,
                route,
                FocusedElementId: route == ControllerInputContext.OpenWidget
                    ? "youtube.playback.toggle" : null,
                Sequence: 91,
                ActiveInputScopeId: route == ControllerInputContext.OpenWidget
                    ? snapshot.ActiveInputScopeId : null,
                SnapshotSequence: snapshot.Sequence));
            Assert.IsTrue(handled,
                $"{route} {button} was not admitted from {playbackState}, buffering={seekBuffering}.");
            await invalidated;

            var command = widget.RenderSnapshot("youtube-test", snapshot.Sequence + 1)
                .EmbeddedMediaSession!.PendingCommand!;
            if (button == ControllerButton.X)
            {
                Assert.AreEqual(
                    playbackState == EmbeddedMediaPlaybackState.Playing
                        ? EmbeddedMediaPlaybackCommandKind.Pause
                        : EmbeddedMediaPlaybackCommandKind.Play,
                    command.Kind,
                    $"{route} X selected the wrong toggle command from {playbackState}, buffering={seekBuffering}.");
                Assert.IsNull(command.PositionSeconds);
            }
            else
            {
                Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Seek, command.Kind);
                Assert.AreEqual(
                    button == ControllerButton.LeftTrigger ? position - 10 : position + 10,
                    command.PositionSeconds,
                    $"{route} {button} selected the wrong bounded seek target from {playbackState}, buffering={seekBuffering}.");
            }
            Assert.AreEqual(VideoId, command.MediaKey);
            await WidgetTestHost.DestroyAsync(widget);
        }
    }

    [TestMethod]
    public async Task Widge93TransportShortcutsFailClosedOutsideCurrentActionablePlayer()
    {
        var search = await CreateConfiguredSearchWidgetAsync();
        await AssertTransportInputsRejectedAsync(
            search, search.RenderSnapshot("youtube-test", 1), "Search route");
        await WidgetTestHost.DestroyAsync(search);

        var loading = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(loading, $"https://youtu.be/{VideoId}");
        await AssertTransportInputsRejectedAsync(
            loading, loading.RenderSnapshot("youtube-test", 1), "Initial Load");
        await WidgetTestHost.DestroyAsync(loading);

        var error = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(error, $"https://youtu.be/{VideoId}");
        var errorLoad = error.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(error, errorLoad, EmbeddedMediaPlaybackState.Error, 1,
            errorCode: "embedding-disabled");
        await AssertTransportInputsRejectedAsync(
            error, error.RenderSnapshot("youtube-test", 2), "Error state");
        await WidgetTestHost.DestroyAsync(error);

        var wrongRoute = await CreateTransportWidgetAsync(
            EmbeddedMediaPlaybackState.Paused, seekBuffering: false);
        await wrongRoute.Widget.OnActionAsync(new WidgetActionEvent(
            "youtube.search.open-route", "youtube.root"));
        await AssertTransportInputsRejectedAsync(
            wrongRoute.Widget,
            wrongRoute.Widget.RenderSnapshot("youtube-test", 21),
            "Non-player route");
        await WidgetTestHost.DestroyAsync(wrongRoute.Widget);

        var inactive = await CreateTransportWidgetAsync(
            EmbeddedMediaPlaybackState.Playing, seekBuffering: false);
        await WidgetTestHost.SetLifecycleStateAsync(
            inactive.Widget, WidgetLifecycleState.Background);
        await AssertTransportInputsRejectedAsync(
            inactive.Widget,
            inactive.Widget.RenderSnapshot("youtube-test", 21),
            "Deactivated player");
        var parked = inactive.Widget.RenderSnapshot("youtube-test", 22);
        var pause = parked.QuickActions.Single(action => action.TrayOffer?.Id == "play-pause");
        Assert.IsTrue(pause.TrayOffer!.TrayOnly);
        Assert.IsTrue((await WidgetTestHost.InvokeTrayActionAsync(inactive.Widget, parked, pause)).Handled);
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Pause,
            inactive.Widget.RenderSnapshot("youtube-test", 23).EmbeddedMediaSession!.PendingCommand!.Kind);
        await WidgetTestHost.DestroyAsync(inactive.Widget);

        var stale = await CreateTransportWidgetAsync(
            EmbeddedMediaPlaybackState.Playing, seekBuffering: false);
        var staleSnapshot = stale.Widget.RenderSnapshot("youtube-test", 21);
        _ = stale.Widget.RenderSnapshot("youtube-test", 22);
        await AssertTransportInputsRejectedAsync(
            stale.Widget, staleSnapshot, "Stale snapshot authority",
            expectDeclarationsAbsent: false);
        await WidgetTestHost.DestroyAsync(stale.Widget);
    }

    [TestMethod]
    public async Task RetainedPlayerLifecycleUsesSdkActivityAndRepublishesBothTransportSurfaces()
    {
        var fields = typeof(YouTubeVideoWidget).GetFields(
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.DeclaredOnly)
            .Select(field => field.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        CollectionAssert.AreEqual(
            new[]
            {
                "_application", "_model", "_playbackCommand", "_searchResults",
                "_setupCommand", "_timeProvider", "_volumePreference",
            },
            fields,
            "WidgetModel, SDK command facilities, the search cursor, provider, clock, and preference store are " +
            "the only package owners; no pre-WidgetModel route, lifecycle, playback, task, " +
            "sequence, or gate field may remain.");

        var (widget, _, _) = await CreateTransportWidgetAsync(
            EmbeddedMediaPlaybackState.Playing, seekBuffering: false);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        await AssertTransportInputsRejectedAsync(
            widget, widget.RenderSnapshot("youtube-test", 21), "Background player");

        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        await widget.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = YouTubeVideoWidget.SessionId,
            Sequence = 3,
            CommandSequence = 0,
            MediaKey = VideoId,
            State = EmbeddedMediaPlaybackState.Playing,
            PositionSeconds = 51,
            DurationSeconds = 120,
            Volume = 0.65,
        });

        var reactivated = widget.RenderSnapshot("youtube-test", 22);
        var root = Find(reactivated.Root, "youtube.root");
        foreach (var (button, actionId) in new[]
                 {
                     (ControllerButton.X, YouTubeVideoWidget.ToggleActionId),
                     (ControllerButton.LeftTrigger, YouTubeVideoWidget.SeekBackwardActionId),
                     (ControllerButton.RightTrigger, YouTubeVideoWidget.SeekForwardActionId),
                 })
        {
            Assert.IsTrue(reactivated.QuickActions.Any(action =>
                    action.Button == button && action.ActionId == actionId),
                $"Reactivated dashboard omitted {button} -> {actionId}.");
            Assert.IsTrue(root.Shortcuts.Any(shortcut =>
                    shortcut.Button == button && shortcut.ActionId == actionId),
                $"Reactivated page scope omitted {button} -> {actionId}.");
        }

        var pauseInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.X,
            ControllerEventPhase.Pressed,
            ControllerInputContext.DashboardQuickAction,
            Sequence: 94,
            SnapshotSequence: reactivated.Sequence)));
        await pauseInvalidated;
        var pause = widget.RenderSnapshot("youtube-test", 23).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Pause, pause.Kind);
        await ObserveAsync(widget, pause, EmbeddedMediaPlaybackState.Paused, 4,
            position: 51, duration: 120, volume: 0.65);

        var paused = widget.RenderSnapshot("youtube-test", 24);
        var seekInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.RightTrigger,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.playback.toggle",
            Sequence: 95,
            ActiveInputScopeId: paused.ActiveInputScopeId,
            SnapshotSequence: paused.Sequence)));
        await seekInvalidated;
        var seek = widget.RenderSnapshot("youtube-test", 25).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Seek, seek.Kind);
        Assert.AreEqual(61d, seek.PositionSeconds);
        Assert.AreEqual(VideoId, seek.MediaKey);
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task RetainedPlayerResumesRepeatedlyWithoutAnActivationOrRouteChange()
    {
        var (widget, _, _) = await CreateTransportWidgetAsync(EmbeddedMediaPlaybackState.Playing, false);
        await widget.OnActionAsync(new WidgetActionEvent("youtube.search.open-route", "youtube.root"));
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        long snapshot = 30, observation = 2;
        for (var cycle = 0; cycle < 10; ++cycle)
        {
            await Press("play-pause", EmbeddedMediaPlaybackCommandKind.Pause, EmbeddedMediaPlaybackState.Paused);
            await Press("seek-forward", EmbeddedMediaPlaybackCommandKind.Seek, EmbeddedMediaPlaybackState.Paused);
            await Press("seek-back", EmbeddedMediaPlaybackCommandKind.Seek, EmbeddedMediaPlaybackState.Paused);
            await Press("play-pause", EmbeddedMediaPlaybackCommandKind.Resume, EmbeddedMediaPlaybackState.Playing);
        }
        await Press("play-pause", EmbeddedMediaPlaybackCommandKind.Pause, EmbeddedMediaPlaybackState.Paused);
        await Press("play-pause", EmbeddedMediaPlaybackCommandKind.Resume, EmbeddedMediaPlaybackState.Error);
        var blocked = widget.RenderSnapshot("youtube-test", ++snapshot);
        Assert.IsNull(blocked.EmbeddedMediaSession!.PendingCommand);
        Assert.IsFalse(blocked.QuickActions.Any(item => item.TrayOffer?.Id == "play-pause"));
        Assert.IsTrue(blocked.UnavailableTrayActions!.ContainsKey("play-pause"));
        await WidgetTestHost.DestroyAsync(widget);

        async Task Press(string id, EmbeddedMediaPlaybackCommandKind kind, EmbeddedMediaPlaybackState observed)
        {
            var displayed = widget.RenderSnapshot("youtube-test", ++snapshot);
            Assert.IsEmpty(ViewSnapshotValidator.Validate(displayed));
            var action = displayed.QuickActions.Single(item => item.TrayOffer?.Id == id);
            Assert.IsTrue(action.TrayOffer!.TrayOnly);
            if (id == "play-pause") Assert.AreEqual(kind == EmbeddedMediaPlaybackCommandKind.Pause, action.DockSelected);
            Assert.IsTrue((await WidgetTestHost.InvokeTrayActionAsync(widget, displayed, action)).Handled);
            var issued = widget.RenderSnapshot("youtube-test", ++snapshot);
            var command = issued.EmbeddedMediaSession!.PendingCommand!;
            Assert.AreEqual(kind, command.Kind);
            Assert.IsEmpty(ViewSnapshotValidator.Validate(issued));
            if (kind == EmbeddedMediaPlaybackCommandKind.Resume)
            {
                Assert.AreEqual(ProtocolConstants.EmbeddedResumeVersion, issued.ProtocolVersion);
                Assert.IsNotEmpty(ViewSnapshotValidator.Validate(issued with { ProtocolVersion = ProtocolConstants.EmbeddedResumeVersion - 1 }));
            }
            await ObserveAsync(widget, command, observed, ++observation, 50, 120,
                errorCode: observed == EmbeddedMediaPlaybackState.Error ? "resume-unavailable" : null);
        }
    }

    [TestMethod]
    public async Task DashboardYieldPreservesSearchAndLiveLinkRouteAuthority()
    {
        var (widget, _, _) = await CreateTransportWidgetAsync(
            EmbeddedMediaPlaybackState.Playing, seekBuffering: false);
        await WidgetTestHost.SetLifecycleStateAsync(
            widget, WidgetLifecycleState.Interactive);

        for (var cycle = 0; cycle < 2; cycle++)
        {
            await widget.OnActionAsync(new WidgetActionEvent(
                "youtube.search.open-route", "youtube.root"));

            var search = widget.RenderSnapshot("youtube-test", 30 + cycle * 10);
            Assert.IsNotNull(TryFind(search.Root, "youtube.search.page"));
            Assert.IsNull(TryFind(search.Root, "youtube.viewport"));
            Assert.IsTrue(search.QuickActions.Count == 3 && search.QuickActions.All(action => !action.OnDashboard));
            Assert.IsEmpty(Find(search.Root, "youtube.search.page").Shortcuts);
            Assert.IsNotNull(search.EmbeddedMediaSession);

            await WidgetTestHost.SetLifecycleStateAsync(
                widget, WidgetLifecycleState.Visible);
            var dashboardSearch = widget.RenderSnapshot("youtube-test", 31 + cycle * 10);
            Assert.IsNotNull(TryFind(dashboardSearch.Root, "youtube.search.page"),
                "Yielding Search to the dashboard must not rewrite the authored route.");
            Assert.IsTrue(dashboardSearch.QuickActions.Count == 3 && dashboardSearch.QuickActions.All(action => !action.OnDashboard));

            await WidgetTestHost.SetLifecycleStateAsync(
                widget, WidgetLifecycleState.Interactive);
            await widget.OnActionAsync(new WidgetActionEvent(
                "youtube.link.open", "youtube.link.open"));
            var link = widget.RenderSnapshot("youtube-test", 32 + cycle * 10);
            Assert.AreEqual("youtube.playback.toggle", link.InitialFocusId);
            Assert.IsNotNull(TryFind(link.Root, "youtube.player.fullscreen"));
            Assert.IsTrue(link.EmbeddedMediaSession!.SupportedPresentations.Contains(
                MediaPresentationKind.OverlayFullscreen));

            await WidgetTestHost.SetLifecycleStateAsync(
                widget, WidgetLifecycleState.Visible);
            var dashboardLink = widget.RenderSnapshot("youtube-test", 33 + cycle * 10);
            Assert.AreEqual("youtube.playback.toggle", dashboardLink.InitialFocusId,
                "Yielding Link-player to the dashboard must preserve its route.");
            Assert.IsNotNull(TryFind(dashboardLink.Root, "youtube.player.fullscreen"));
            Assert.IsTrue(dashboardLink.EmbeddedMediaSession!.SupportedPresentations.Contains(
                MediaPresentationKind.OverlayFullscreen));

            var root = Find(dashboardLink.Root, "youtube.root");
            foreach (var (button, actionId) in new[]
                     {
                         (ControllerButton.X, YouTubeVideoWidget.ToggleActionId),
                         (ControllerButton.LeftTrigger, YouTubeVideoWidget.SeekBackwardActionId),
                         (ControllerButton.RightTrigger, YouTubeVideoWidget.SeekForwardActionId),
                     })
            {
                Assert.IsTrue(dashboardLink.QuickActions.Any(action =>
                        action.Button == button && action.ActionId == actionId),
                    $"Dashboard Link-player omitted {button} -> {actionId} on cycle {cycle}.");
                Assert.IsTrue(root.Shortcuts.Any(shortcut =>
                        shortcut.Button == button && shortcut.ActionId == actionId),
                    $"Visible Link-player omitted {button} -> {actionId} on cycle {cycle}.");
            }

            var toggleInvalidated = NextInvalidation(widget);
            Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
                ControllerButton.X,
                ControllerEventPhase.Pressed,
                ControllerInputContext.DashboardQuickAction,
                Sequence: 96 + cycle,
                SnapshotSequence: dashboardLink.Sequence)));
            await toggleInvalidated;
            var toggle = widget.RenderSnapshot("youtube-test", 34 + cycle * 10)
                .EmbeddedMediaSession!.PendingCommand!;
            var expectedState = cycle == 0
                ? EmbeddedMediaPlaybackState.Paused
                : EmbeddedMediaPlaybackState.Playing;
            Assert.AreEqual(cycle == 0
                    ? EmbeddedMediaPlaybackCommandKind.Pause
                    : EmbeddedMediaPlaybackCommandKind.Play,
                toggle.Kind);
            await ObserveAsync(widget, toggle, expectedState, 3 + cycle,
                position: 50, duration: 120, volume: 0.65);

            await WidgetTestHost.SetLifecycleStateAsync(
                widget, WidgetLifecycleState.Interactive);
        }
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task LiveLinkPlayerAdmitsVisibleScopedTransportAndFullscreen()
    {
        var (widget, _, _) = await CreateTransportWidgetAsync(
            EmbeddedMediaPlaybackState.Playing, seekBuffering: false);
        await WidgetTestHost.SetLifecycleStateAsync(
            widget, WidgetLifecycleState.Interactive);
        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.search.open-route", "youtube.root"));
        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.link.open", "youtube.link.open"));

        var link = widget.RenderSnapshot("youtube-test", 40);
        Assert.AreEqual("youtube.playback.toggle", link.InitialFocusId);
        Assert.AreEqual(YouTubeVideoWidget.EnterFullscreenActionId,
            Find(link.Root, "youtube.player.fullscreen").ActionId);
        Assert.IsTrue(link.EmbeddedMediaSession!.SupportedPresentations.Contains(
            MediaPresentationKind.OverlayFullscreen));
        foreach (var id in new[]
                 {
                     "youtube.playback.toggle",
                     "youtube.timeline",
                 })
            Assert.IsTrue(Find(link.Root, id).IsDisabled is not true,
                $"The live Link-player control {id} must be enabled.");

        var expected = new (ControllerButton Button, string ActionId, string? Label)[]
        {
            (ControllerButton.X, YouTubeVideoWidget.ToggleActionId, "Play or pause"),
            (ControllerButton.Y, "youtube.setup.open", null),
            (ControllerButton.LeftTrigger, YouTubeVideoWidget.SeekBackwardActionId,
                "Seek backward 10 seconds"),
            (ControllerButton.RightTrigger, YouTubeVideoWidget.SeekForwardActionId,
                "Seek forward 10 seconds"),
        };
        var root = Find(link.Root, "youtube.root");
        foreach (var (button, actionId, label) in expected)
        {
            if (button != ControllerButton.Y)
                Assert.IsTrue(link.QuickActions.Any(action =>
                        action.Button == button && action.ActionId == actionId),
                    $"Live Link-player dashboard action {button} -> {actionId} was omitted.");
            Assert.IsTrue(root.Shortcuts.Any(shortcut =>
                    shortcut.Button == button && shortcut.ActionId == actionId &&
                    shortcut.Label == label),
                $"Live Link-player scoped shortcut {button} -> {actionId} was omitted.");
        }

        var pauseInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.A,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.playback.toggle",
            Sequence: 101,
            ActiveInputScopeId: link.ActiveInputScopeId,
            SnapshotSequence: link.Sequence)));
        await pauseInvalidated;
        var pause = widget.RenderSnapshot("youtube-test", 41).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Pause, pause.Kind);
        await ObserveAsync(widget, pause, EmbeddedMediaPlaybackState.Paused, 3,
            position: 50, duration: 120, volume: 0.65);

        var paused = widget.RenderSnapshot("youtube-test", 42);
        var seekInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.RightTrigger,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.playback.toggle",
            Sequence: 102,
            ActiveInputScopeId: paused.ActiveInputScopeId,
            SnapshotSequence: paused.Sequence)));
        await seekInvalidated;
        var seek = widget.RenderSnapshot("youtube-test", 43).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Seek, seek.Kind);
        Assert.AreEqual(60d, seek.PositionSeconds);
        await ObserveAsync(widget, seek, EmbeddedMediaPlaybackState.Paused, 4,
            position: 60, duration: 120, volume: 0.65);

        var settled = widget.RenderSnapshot("youtube-test", 44);
        var playInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.X,
            ControllerEventPhase.Pressed,
            ControllerInputContext.DashboardQuickAction,
            Sequence: 103,
            SnapshotSequence: settled.Sequence)));
        await playInvalidated;
        var play = widget.RenderSnapshot("youtube-test", 45).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Play, play.Kind);
        await ObserveAsync(widget, play, EmbeddedMediaPlaybackState.Playing, 5,
            position: 60, duration: 120, volume: 0.65);

        var playing = widget.RenderSnapshot("youtube-test", 46);
        var backInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.LeftTrigger,
            ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget,
            FocusedElementId: "youtube.playback.toggle",
            Sequence: 104,
            ActiveInputScopeId: playing.ActiveInputScopeId,
            SnapshotSequence: playing.Sequence)));
        await backInvalidated;
        var back = widget.RenderSnapshot("youtube-test", 47).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Seek, back.Kind);
        Assert.AreEqual(50d, back.PositionSeconds);
        await ObserveAsync(widget, back, EmbeddedMediaPlaybackState.Playing, 6,
            position: 50, duration: 120, volume: 0.65);

        var afterBack = widget.RenderSnapshot("youtube-test", 48);
        var forwardInvalidated = NextInvalidation(widget);
        Assert.IsTrue(await widget.OnControllerInputAsync(new ControllerInputEvent(
            ControllerButton.RightTrigger,
            ControllerEventPhase.Pressed,
            ControllerInputContext.DashboardQuickAction,
            Sequence: 105,
            SnapshotSequence: afterBack.Sequence)));
        await forwardInvalidated;
        var forward = widget.RenderSnapshot("youtube-test", 49).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.Seek, forward.Kind);
        Assert.AreEqual(60d, forward.PositionSeconds);
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public async Task ProviderErrorsRemainFixedClearAndNonSecret()
    {
        var expected = new Dictionary<string, string>
        {
            ["invalid-video"] = "rejected this video ID",
            ["video-private-or-missing"] = "private, unavailable",
            ["embedding-disabled"] = "does not allow embedded playback",
            ["client-identity-rejected"] = "verify this desktop client",
            ["media-key-mismatch"] = "playback session changed",
        };
        foreach (var pair in expected)
        {
            var widget = await CreateConfiguredLinkWidgetAsync();
            await CommitAsync(widget, $"https://youtu.be/{VideoId}");
            var command = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
            await ObserveAsync(widget, command, EmbeddedMediaPlaybackState.Error, 1,
                errorCode: pair.Key);
            var text = Find(widget.RenderSnapshot("youtube-test", 2).Root, "youtube.status").Text!;
            StringAssert.Contains(text, pair.Value);
            Assert.DoesNotContain(VideoId, text);
        }
    }

    [TestMethod]
    public async Task RetainedControllerReactivationPreservesPlaybackAndAcceptsNextCommand()
    {
        var widget = WidgetTestHost.Attach(
            new YouTubeVideoWidget(), new WidgetTestHostServicesBuilder().Build());
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        await widget.OnActionAsync(new("youtube.link.open", "youtube.link.open"));
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var load = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, 1);
        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.ToggleActionId, "youtube.playback.toggle"));
        var play = widget.RenderSnapshot("youtube-test", 2).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, play, EmbeddedMediaPlaybackState.Playing, 2,
            position: 37, duration: 120, volume: 0.55);

        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        var hidden = widget.RenderSnapshot("youtube-test", 3);
        Assert.IsNull(hidden.EmbeddedMediaSession!.PendingCommand);
        Assert.AreEqual(37d, Find(hidden.Root, "youtube.timeline").Value);
        Assert.AreEqual("Playing", Find(hidden.Root, "youtube.status").Text);

        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        var retained = widget.RenderSnapshot("youtube-test", 5);
        Assert.IsNull(retained.EmbeddedMediaSession!.PendingCommand);
        Assert.AreEqual(37d, Find(retained.Root, "youtube.timeline").Value);
        Assert.AreEqual("Playing", Find(retained.Root, "youtube.status").Text);

        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.VolumeActionId, "youtube.volume") { RequestedValue = 0.6 });
        var volume = widget.RenderSnapshot("youtube-test", 6).EmbeddedMediaSession!.PendingCommand!;
        Assert.AreEqual(EmbeddedMediaPlaybackCommandKind.SetVolume, volume.Kind);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        Assert.AreEqual(volume,
            widget.RenderSnapshot("youtube-test", 7).EmbeddedMediaSession!.PendingCommand);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        Assert.AreEqual(volume,
            widget.RenderSnapshot("youtube-test", 8).EmbeddedMediaSession!.PendingCommand);
        await ObserveAsync(widget, volume, EmbeddedMediaPlaybackState.Playing, 3,
            position: 38, duration: 120, volume: 0.6);
        Assert.IsNull(widget.RenderSnapshot("youtube-test", 9).EmbeddedMediaSession!.PendingCommand);
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public void SealedAdapterUsesOfficialApiAndFixedErrorVocabulary()
    {
        var mediaDirectory = Path.Combine(AppContext.BaseDirectory, "media");
        var adapter = File.ReadAllText(Path.Combine(mediaDirectory, "adapter.html"));
        var runtime = File.ReadAllText(
            Path.Combine(mediaDirectory, "adapter-runtime.js"));
        StringAssert.Contains(adapter, "<script src=\"adapter-runtime.js\"></script>");
        StringAssert.Contains(adapter, "https://www.youtube.com/iframe_api");
        StringAssert.Contains(adapter, "new YT.Player");
        StringAssert.Contains(adapter, "autoplay: 0");
        StringAssert.Contains(adapter, "controls: 0");
        StringAssert.Contains(adapter, "fs: 0");
        StringAssert.Contains(adapter, "WidgetRailEmbeddedMediaAdapter.create({");
        Assert.AreEqual(0, CountOccurrences(adapter, "chrome.webview.postMessage("),
            "The provider driver must not publish host envelopes directly.");
        Assert.AreEqual(1, CountOccurrences(runtime, "global.chrome.webview.postMessage("),
            "The shared runtime must remain the sole host-envelope writer.");
        StringAssert.Contains(runtime, "if (mediaKey.length > 0)");
        StringAssert.Contains(runtime, "emit(\"ready\", initial)");
        StringAssert.Contains(runtime, "\"arm-activate\": \"activate\"");
        StringAssert.Contains(adapter, "async load(command)");
        StringAssert.Contains(adapter, "async cue(command)");
        StringAssert.Contains(adapter, "async toggle(command)");
        StringAssert.Contains(adapter, "onPlaybackRateChange");
        StringAssert.Contains(adapter, "getAvailablePlaybackRates()");
        StringAssert.Contains(adapter, "waitForPlaybackRate(command)");
        StringAssert.Contains(adapter, "waitForMuted(command)");
        StringAssert.Contains(adapter, "player-operation-timeout");
        StringAssert.Contains(adapter, "client-identity-rejected");
        StringAssert.Contains(adapter, "embedding-disabled");
        Assert.DoesNotContain("fetch(", adapter);
        Assert.DoesNotContain("XMLHttpRequest", adapter);
        Assert.DoesNotContain("apiKey", adapter, StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task DeclaredAdapterCapabilitiesCloseCorrelatedOperations()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var snapshot = widget.RenderSnapshot("youtube-test", 1);
        var adapterPath = Path.Combine(AppContext.BaseDirectory, "media", "adapter.html");
        await EmbeddedMediaAdapterConformanceGate.VerifyAsync(
            snapshot,
            adapterPath,
            EmbeddedMediaFakePlayerProfile.StateCallbackPlayer,
            [
                EmbeddedMediaPlaybackCommandKind.Load,
                EmbeddedMediaPlaybackCommandKind.Cue,
                EmbeddedMediaPlaybackCommandKind.Play,
                EmbeddedMediaPlaybackCommandKind.Pause,
                EmbeddedMediaPlaybackCommandKind.Resume,
                EmbeddedMediaPlaybackCommandKind.Seek,
                EmbeddedMediaPlaybackCommandKind.SetVolume,
                EmbeddedMediaPlaybackCommandKind.SetPlaybackRate,
                EmbeddedMediaPlaybackCommandKind.SetMuted,
                EmbeddedMediaPlaybackCommandKind.SetLoop,
            ]);

        var missingToggleRoot = Path.Combine(
            Path.GetTempPath(), $"wrail-youtube-adapter-{Guid.NewGuid():N}");
        var missingTogglePath = Path.Combine(missingToggleRoot, "adapter.html");
        try
        {
            Directory.CreateDirectory(missingToggleRoot);
            var adapter = await File.ReadAllTextAsync(adapterPath);
            const string toggleHandler = "async toggle(command)";
            Assert.IsTrue(adapter.Contains(toggleHandler, StringComparison.Ordinal));
            await File.WriteAllTextAsync(
                missingTogglePath,
                adapter.Replace(toggleHandler, "async removedToggle(command)",
                    StringComparison.Ordinal));
            File.Copy(
                Path.Combine(AppContext.BaseDirectory, "media", "adapter-runtime.js"),
                Path.Combine(missingToggleRoot, "adapter-runtime.js"));
            var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                EmbeddedMediaAdapterConformanceGate.VerifyAsync(
                    snapshot,
                    missingTogglePath,
                    EmbeddedMediaFakePlayerProfile.StateCallbackPlayer,
                    [
                        EmbeddedMediaPlaybackCommandKind.Load,
                        EmbeddedMediaPlaybackCommandKind.Cue,
                        EmbeddedMediaPlaybackCommandKind.Play,
                        EmbeddedMediaPlaybackCommandKind.Pause,
                        EmbeddedMediaPlaybackCommandKind.Seek,
                        EmbeddedMediaPlaybackCommandKind.SetVolume,
                        EmbeddedMediaPlaybackCommandKind.SetPlaybackRate,
                        EmbeddedMediaPlaybackCommandKind.SetMuted,
                        EmbeddedMediaPlaybackCommandKind.SetLoop,
                    ]));
            StringAssert.Contains(failure.Message,
                "command-unsupported: declared:togglePlayback requires adapter message 'toggle'");
        }
        finally
        {
            if (Directory.Exists(missingToggleRoot))
            {
                Directory.Delete(missingToggleRoot, recursive: true);
            }
        }
        await WidgetTestHost.DestroyAsync(widget);
    }

    [TestMethod]
    public void ManifestIsCredentialFreeSuspendedAndImmutableVersioned()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "manifest.json")));
        var root = document.RootElement;
        Assert.AreEqual("widgetrail.samples.youtube-video", root.GetProperty("id").GetString());
        var presentation = root.GetProperty("presentation");
        Assert.AreEqual("play", presentation.GetProperty("icon").GetString());
        var packageIcon = presentation.GetProperty("packageIcon");
        Assert.AreEqual("youtube.brand.red", packageIcon.GetProperty("assetId").GetString());
        Assert.AreEqual("originalColor", packageIcon.GetProperty("colorMode").GetString());
        Assert.AreEqual("assets/icons/youtube-red.svg",
            root.GetProperty("iconAssets").GetProperty("youtube.brand.red")
                .GetProperty("path").GetString());
        Assert.IsTrue(File.Exists(Path.Combine(
            AppContext.BaseDirectory, "assets", "icons", "youtube-red.svg")));
        // Installed versions are immutable, so every package change bumps this.
        // Pin the shape, not the number: a literal here only ever records the
        // last bump someone remembered to mirror.
        var version = root.GetProperty("version").GetString();
        Assert.IsNotNull(version);
        StringAssert.Matches(version, VersionPattern(),
            "The manifest version must be a real three-part version.");
        Assert.IsTrue(root.GetProperty("pinningSupported").GetBoolean());
        Assert.AreEqual("full-trust-application-v1",
            root.GetProperty("entrypoint").GetProperty("runtime").GetString());
        Assert.AreEqual(0, root.GetProperty("permissions").GetArrayLength());
        Assert.AreEqual(0, root.GetProperty("optionalPermissions").GetArrayLength());
        Assert.AreEqual("keep-alive",
            root.GetProperty("residencyPolicy").GetProperty("mode").GetString());
    }

    private static Task NextInvalidation(Widget widget)
    {
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<WidgetInvalidatedEventArgs>? handler = null;
        handler = (_, _) =>
        {
            widget.Invalidated -= handler;
            completion.TrySetResult();
        };
        widget.Invalidated += handler;
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    private sealed class FakeApplicationService : IYouTubeApplicationService
    {
        private readonly bool _configured;

        internal FakeApplicationService(bool configured = true) => _configured = configured;
        internal Task<YouTubeConfigurationSummary>? Configuration { get; init; }

        public ValueTask<YouTubeConfigurationSummary> GetConfigurationAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Configuration is { } pending ? new(pending.WaitAsync(cancellationToken))
                : ValueTask.FromResult(new YouTubeConfigurationSummary(_configured));
        }

        public ValueTask ConfigureApiKeyAsync(
            string apiKey, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask DeleteApiKeyAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask<YouTubeSearchPage> SearchAsync(
            string query,
            string? pageToken,
            int pageSize,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new YouTubeSearchPage([], null, 0));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task CommitAsync(YouTubeVideoWidget widget, string link)
    {
        var frame = widget.RenderSnapshot("youtube.test", widget.Revision + 1);
        WidgetTestHost.EnterText(widget, frame, "youtube.link", link);
        await WidgetTestHost.WaitForActionsAsync(widget);
    }

    private static async Task<YouTubeVideoWidget> CreateConfiguredLinkWidgetAsync()
    {
        var widget = await CreateConfiguredSearchWidgetAsync();
        await widget.OnActionAsync(new WidgetActionEvent(
            "youtube.link.open", "youtube.link.open"));
        return widget;
    }

    private static async Task<YouTubeVideoWidget> CreateConfiguredSearchWidgetAsync()
    {
        var widget = WidgetTestHost.Attach(
            new YouTubeVideoWidget(new FakeApplicationService()),
            new WidgetTestHostServicesBuilder().Build());
        var configured = NextInvalidation(widget);
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        await configured;
        return widget;
    }

    private static int CountOccurrences(string value, string token)
    {
        var count = 0;
        for (var index = 0; (index = value.IndexOf(token, index, StringComparison.Ordinal)) >= 0;
             index += token.Length)
            count++;
        return count;
    }

    private static async Task ObserveAsync(
        YouTubeVideoWidget widget,
        EmbeddedMediaPlaybackCommand command,
        EmbeddedMediaPlaybackState state,
        long eventSequence,
        double position = 0,
        double duration = 0,
        double volume = 0.8,
        double playbackRate = 1,
        bool muted = false,
        bool loop = false,
        string? errorCode = null) =>
        await widget.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = YouTubeVideoWidget.SessionId,
            Sequence = eventSequence,
            CommandSequence = command.Sequence,
            MediaKey = command.MediaKey,
            State = state,
            PositionSeconds = position,
            DurationSeconds = duration,
            Volume = volume,
            PlaybackRate = playbackRate,
            Muted = muted,
            Loop = loop,
            ErrorCode = errorCode,
        });

    private static async Task<(YouTubeVideoWidget Widget, ViewSnapshot Snapshot, double Position)>
        CreateTransportWidgetAsync(
            EmbeddedMediaPlaybackState playbackState,
            bool seekBuffering)
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var load = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Ready, 1,
            position: 50, duration: 120, volume: 0.65);
        await widget.OnEmbeddedMediaPlaybackEventAsync(new EmbeddedMediaPlaybackEvent
        {
            SessionId = YouTubeVideoWidget.SessionId,
            Sequence = 2,
            CommandSequence = 0,
            MediaKey = VideoId,
            State = playbackState,
            PositionSeconds = 50,
            DurationSeconds = 120,
            Volume = 0.65,
        });
        var position = 50d;
        if (seekBuffering)
        {
            await widget.OnActionAsync(new WidgetActionEvent(
                YouTubeVideoWidget.SeekForwardActionId, "youtube.root"));
            var seek = widget.RenderSnapshot("youtube-test", 2).EmbeddedMediaSession!.PendingCommand!;
            await ObserveAsync(widget, seek, EmbeddedMediaPlaybackState.Loading, 3,
                position: 60, duration: 120, volume: 0.65);
            position = 60;
        }
        return (widget, widget.RenderSnapshot("youtube-test", 20), position);
    }

    private static async Task AssertTransportInputsRejectedAsync(
        YouTubeVideoWidget widget,
        ViewSnapshot snapshot,
        string state,
        bool expectDeclarationsAbsent = true)
    {
        if (expectDeclarationsAbsent)
            Assert.IsEmpty(snapshot.QuickActions.Where(action => action.OnDashboard), $"{state} exposed dashboard QuickActions.");
        foreach (var button in new[]
                 {
                     ControllerButton.X,
                     ControllerButton.LeftTrigger,
                     ControllerButton.RightTrigger,
                 })
        {
            Assert.IsFalse(await widget.OnControllerInputAsync(new ControllerInputEvent(
                    button,
                    ControllerEventPhase.Pressed,
                    ControllerInputContext.DashboardQuickAction,
                    Sequence: 92,
                    SnapshotSequence: snapshot.Sequence)),
                $"{state} admitted dashboard {button}.");
            Assert.IsFalse(await widget.OnControllerInputAsync(new ControllerInputEvent(
                    button,
                    ControllerEventPhase.Pressed,
                    ControllerInputContext.OpenWidget,
                    Sequence: 93,
                    ActiveInputScopeId: snapshot.ActiveInputScopeId,
                    SnapshotSequence: snapshot.Sequence)),
                $"{state} admitted page-scoped {button}.");
        }
    }

    /// <summary>
    /// A held button repeats only while the host can still resolve the exact
    /// binding it captured on the press. Any snapshot that drops the LT/RT
    /// declaration, or disables the node that declares it, retires the hold --
    /// so the transport declaration must survive a pending command and the
    /// buffering the seek itself causes.
    /// </summary>
    [TestMethod]
    public async Task HeldSeekBindingsSurviveTheirOwnPendingCommandAndBuffering()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var load = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Playing, 1,
            position: 50, duration: 600, volume: 0.65);

        AssertHeldSeekDeclared(widget.RenderSnapshot("youtube-test", 2), "at rest");

        // First repeat: a seek is queued and still in flight.
        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.SeekForwardActionId, "youtube.root"));
        var pendingSnapshot = widget.RenderSnapshot("youtube-test", 3);
        Assert.IsNotNull(pendingSnapshot.EmbeddedMediaSession!.PendingCommand,
            "The seek must actually be in flight for this to prove anything.");
        AssertHeldSeekDeclared(pendingSnapshot, "with a command pending");

        // The seek drives the player into Loading. This is the state that used
        // to withdraw the declaration and end the hold after one step.
        var seek = pendingSnapshot.EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, seek, EmbeddedMediaPlaybackState.Loading, 2,
            position: 60, duration: 600, volume: 0.65);
        AssertHeldSeekDeclared(widget.RenderSnapshot("youtube-test", 4), "while buffering");

        // Second repeat while already Loading: the widget records no buffering
        // sentinel on this path, which is exactly where the hold used to die.
        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.SeekForwardActionId, "youtube.root"));
        var second = widget.RenderSnapshot("youtube-test", 5);
        AssertHeldSeekDeclared(second, "on a second seek while still loading");
        if (second.EmbeddedMediaSession!.PendingCommand is { } queued)
            await ObserveAsync(widget, queued, EmbeddedMediaPlaybackState.Loading, 3,
                position: 70, duration: 600, volume: 0.65);
        AssertHeldSeekDeclared(
            widget.RenderSnapshot("youtube-test", 6), "after repeated seeking");
    }

    /// <summary>
    /// The seek binding is declared on the scope root, not on the focused
    /// control. A transiently disabled or busy sibling must not be able to
    /// speak for it.
    /// </summary>
    [TestMethod]
    public async Task HeldSeekOwnerStaysActionableWhileSiblingControlsSettle()
    {
        var widget = await CreateConfiguredLinkWidgetAsync();
        await CommitAsync(widget, $"https://youtu.be/{VideoId}");
        var load = widget.RenderSnapshot("youtube-test", 1).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, load, EmbeddedMediaPlaybackState.Playing, 1,
            position: 50, duration: 600, volume: 0.65);
        await widget.OnActionAsync(new WidgetActionEvent(
            YouTubeVideoWidget.SeekForwardActionId, "youtube.root"));
        var seek = widget.RenderSnapshot("youtube-test", 2).EmbeddedMediaSession!.PendingCommand!;
        await ObserveAsync(widget, seek, EmbeddedMediaPlaybackState.Loading, 2,
            position: 60, duration: 600, volume: 0.65);

        var snapshot = widget.RenderSnapshot("youtube-test", 3);
        var owner = Find(snapshot.Root, snapshot.ActiveInputScopeId);
        Assert.IsTrue(
            owner.Shortcuts.Any(shortcut =>
                shortcut.Button == ControllerButton.RightTrigger &&
                shortcut.RepeatPolicy == ControllerActionRepeatPolicy.WhileHeld),
            "The scope root must own the held seek binding.");
        Assert.IsFalse(owner.IsDisabled is true, "The binding owner must stay actionable.");
        Assert.IsFalse(owner.IsBusy is true, "The binding owner must stay actionable.");

        Assert.IsNull(TryFind(snapshot.Root, "youtube.playback.seek-backward"));
        Assert.IsNull(TryFind(snapshot.Root, "youtube.playback.seek-forward"));
        Assert.IsFalse(Find(snapshot.Root, "youtube.timeline").IsDisabled is true,
            "The visible timeline must stay enabled while a relative seek settles.");
    }

    private static void AssertHeldSeekDeclared(ViewSnapshot snapshot, string stage)
    {
        var root = Find(snapshot.Root, "youtube.root");
        foreach (var button in new[]
                 { ControllerButton.LeftTrigger, ControllerButton.RightTrigger })
        {
            Assert.IsTrue(
                root.Shortcuts.Any(shortcut =>
                    shortcut.Button == button &&
                    shortcut.Phase == ControllerEventPhase.Pressed &&
                    shortcut.RepeatPolicy == ControllerActionRepeatPolicy.WhileHeld),
                $"{button} held shortcut was withdrawn {stage}.");
            Assert.IsTrue(
                (snapshot.QuickActions ?? []).Any(action =>
                    action.Button == button &&
                    action.RepeatPolicy == ControllerActionRepeatPolicy.WhileHeld),
                $"{button} held quick action was withdrawn {stage}.");
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d+\.\d+\.\d+$")]
    private static partial System.Text.RegularExpressions.Regex VersionPattern();

    private static ViewNode Find(ViewNode node, string id)
    {
        if (string.Equals(node.Id, id, StringComparison.Ordinal)) return node;
        foreach (var child in node.Children)
        {
            var found = TryFind(child, id);
            if (found is not null) return found;
        }
        Assert.Fail($"Missing node '{id}'.");
        throw new InvalidOperationException();
    }

    private static IEnumerable<ViewNode> Descendants(ViewNode node)
    {
        yield return node;
        foreach (var child in node.Children)
        foreach (var descendant in Descendants(child))
            yield return descendant;
    }

    private static void AssertSectionShortcuts(ViewNode root)
    {
        var left = root.Shortcuts.Single(shortcut =>
            shortcut.Button == ControllerButton.LeftBumper);
        Assert.AreEqual("youtube.section.previous", left.ActionId);
        Assert.AreEqual("Previous section", left.Label);
        var right = root.Shortcuts.Single(shortcut =>
            shortcut.Button == ControllerButton.RightBumper);
        Assert.AreEqual("youtube.section.next", right.ActionId);
        Assert.AreEqual("Next section", right.Label);
        var settings = root.Shortcuts.Single(shortcut =>
            shortcut.Button == ControllerButton.Y);
        Assert.AreEqual("youtube.setup.open", settings.ActionId);
        Assert.IsNull(settings.Label,
            "Y Settings is described inside the widget, not in the host controller guide.");
    }

    private static ViewNode? TryFind(ViewNode node, string id)
    {
        if (string.Equals(node.Id, id, StringComparison.Ordinal)) return node;
        foreach (var child in node.Children)
        {
            var found = TryFind(child, id);
            if (found is not null) return found;
        }
        return null;
    }
}
