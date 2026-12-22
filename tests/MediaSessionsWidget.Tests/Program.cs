using System.Threading.Channels;
using WidgetRail.FirstPartyWidgets.MediaSessions;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

if (args is ["--export-players", var directory])
{
    Directory.CreateDirectory(directory);
    var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(ProjectDirectory(), "styles/default.wrss");
    var browser = Session("one", "msedgewebview2", "A site is playing media", true, true)
        with { Artist = "Unknown artist", DurationMilliseconds = 0, PositionMilliseconds = 0 };
    var song = Session("two", "Music", "Calling You Home", true)
        with { Artist = "Seven Lions", DurationMilliseconds = 242000, PositionMilliseconds = 65000 };
    foreach (var (name, sessions) in new (string, WidgetMediaSession[])[]
    {
        ("Browser", [browser]), ("Single", [song]),
        ("Multiple", [song, browser with { IsCurrent = false }]),
        ("Windows-current", [song with { IsCurrent = false, WidgetPlayerId = "widget" }, browser]),
        ("Widget-and-Windows", [browser, song with { IsCurrent = false, WidgetPlayerId = "widget", PlaybackStatus = WidgetMediaPlaybackStatus.Playing }]),
        ("Many", [.. Enumerable.Range(0, 12).Select(i => song with { SessionId = $"player-{i}", IsCurrent = i == 0 })])
    })
    {
        var widget = Create(new FakeMediaHost { Sessions = sessions });
        await Interactive(widget);
        await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
        var snapshot = widget.RenderSnapshot("player.sample", 1);
        Assert.Equal(0, ViewSnapshotValidator.Validate(snapshot).Count);
        WidgetRail.Tests.RendererFixtureExporter.Write(Path.Combine(directory, name + ".renderer.json"), snapshot, theme);
        await Background(widget);
    }
    return;
}

var tests = new (string Name, Func<Task> Run)[]
{
    ("One widget-first strip preserves exact selection through replacement", WidgetPlayerSelection),
    ("Directional player commands wait for confirmation and keep their guide stable", DirectionalCommands),
    ("Generic sessions omit missing fields, duplicate labels and zero duration", GenericMetadata),
    ("Visible lifecycle subscribes before fetching the initial snapshot", SubscriptionBeforeSnapshot),
    ("Compact UI exposes honest focusable transport capability states", HonestTransportStates),
    ("X and bumpers route through the selected session from any focused control", ControllerShortcutsRoute),
    ("An in-flight play command does not flash or disable sibling transports", PendingToggleKeepsSiblingControlsStable),
    ("Quick actions expose exact media control authority while visible", DashboardQuickActions),
    ("Session selector appears for multiple players and remembers the selected session", DynamicSelectorKeepsOneRememberedScroll),
    ("Anonymous browser labels survive an earlier player leaving", BrowserLabelsRemainStable),
    ("Session pills keep hashed focus identity and honest metadata through churn", SessionPillsKeepStableFocusIdentity),
    ("Removed remembered selection falls back to the current session pill", RemovedRememberedSelectionFallsBack),
    ("Session selector styles keep a bounded non-growing horizontal rail", SessionSelectorStylesStayBounded),
    ("Session selection remains stable across reorder and metadata churn", SelectionSurvivesChurn),
    ("Session selection publishes one model invalidation and suppresses repeats", SelectionInvalidatesOnce),
    ("Removed selection falls back to Windows current session", RemovedSelectionFallsBack),
    ("Identity-less updates retain current media and recover through Retry", IdentitylessUpdateRetainsCurrent),
    ("Late control completion cannot mutate a replacement session", LateControlCompletionCannotMutateReplacement),
    ("Late control failure cannot mutate a replacement session", LateControlFailureCannotMutateReplacement),
    ("Late control failure cannot mutate a replacement Active generation", LateControlFailureCannotMutateActiveGeneration),
    ("Playing progress interpolates locally without capability polling", ProgressInterpolatesLocally),
    ("Current media artwork renders through the bounded inline image node", ArtworkRenders),
    ("Missing media artwork renders a semantic placeholder", MissingArtworkUsesPlaceholder),
    ("A failed live subscription does not discard a valid current snapshot", SubscriptionFailurePreservesSnapshot),
    ("A live channel failure after loading preserves the last valid snapshot", ChannelFailurePreservesSnapshot),
    ("Try again starts a fresh read and subscription attempt", RetryStartsFreshAttempt),
    ("Try again cannot cancel its own in-flight native reload", RetryDoesNotRestartWhileLoading),
    ("A failed refresh preserves last-good sessions and offers reconnect", RefreshFailurePreservesLastGood),
    ("A new active lifetime recovers an untyped snapshot failure", ActivationRecoversUntypedFailure),
    ("Untyped request failures expose a safe stage and recover through Retry", UntypedFailureIsDiagnosableAndRecoverable),
    ("Untyped refresh failure retains last-good media with a safe stage", UntypedRefreshFailureRetainsLastGood),
    ("Active cancellation rejects a cancellation-ignoring stale snapshot", StaleSnapshotCannotPublishAfterDeactivation),
    ("A successful empty snapshot remains an empty state without live updates", EmptySnapshotIsSuccessful),
    ("Capability and channel failures render recoverable states", FailureStates),
    ("Manifest permissions and WRSS package validate", PackageValidates),
};

var failures = 0;
foreach (var (name, run) in tests)
{
    try { await run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception exception)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}: {exception}");
    }
}
if (failures != 0) Environment.Exit(1);
Console.WriteLine($"MediaSessionsWidget.Tests passed ({tests.Length} tests)");

static async Task WidgetPlayerSelection()
{
    var native = Session("windows", "Browser", "Song", current: true);
    var local = Session("first", "Music", "Song", playing: true) with { WidgetPlayerId = "stable" };
    var fake = new FakeMediaHost { Sessions = [native, local] };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.Sessions.Count == 2);
    var selected = widget.RenderSnapshot("media.sources", 1);
    Assert.Equal(0, ViewSnapshotValidator.Validate(selected).Count);
    Assert.False(Nodes(selected.Root).Any(n => n.ActionId == "media.sources"));
    var pills = Nodes(selected.Root).Where(n => n.ActionId == "media.select").ToArray();
    Assert.SequenceEqual(new[] { "Music", "Browser" }, pills.Select(n => n.Text!));
    Assert.True(pills[0].IsSelected == true);
    Assert.Equal(2, Nodes(selected.PinnedLayouts.Single().Root!).Count(n => n.ActionId == "media.select"));
    await widget.OnActionAsync(new("media.select", pills[1].Id));
    Assert.Equal("windows", widget.SelectedSessionId);
    await widget.OnActionAsync(new("media.select", pills[0].Id));
    Assert.Equal("first", widget.SelectedSessionId);
    Assert.True(selected.PinnedLayouts.Single().Id == "media.player");
    Assert.True(selected.QuickActions.All(x => x.TrayOffer?.MediaCommand?.SessionId == "first"));
    fake.Publish([local with { SessionId = "second", Title = "New song" }, native]);
    await WaitUntil(() => widget.SelectedSessionId == "second");
    var next = widget.RenderSnapshot("media.sources", 3);
    Assert.True(next.QuickActions.All(x => x.TrayOffer?.MediaCommand?.SessionId == "second"));
    Assert.False((await WidgetTestHost.InvokeTrayActionAsync(widget, selected, selected.QuickActions[0])).Handled);
    Assert.Equal(0, fake.Commands.Count);
    await widget.OnActionAsync(new("media.follow", "media.follow"));
    Assert.Equal("windows", widget.SelectedSessionId);
    fake.Publish([native]);
    await WaitUntil(() => widget.Sessions.Count == 1);
    Assert.False(Nodes(widget.RenderSnapshot("media.sources", 4).Root).Any(n => n.ActionId == "media.sources"));
    await Background(widget);
}

static async Task DirectionalCommands()
{
    var playing = Session("video", "YouTube", "Same track", playing: true) with
    {
        WidgetPlayerId = "stable", CanPlay = false, CanTogglePlayPause = false, CanPrevious = false, CanNext = false
    };
    var paused = playing with { PlaybackStatus = WidgetMediaPlaybackStatus.Paused, CanPlay = true, CanPause = false };
    var browser = Session("windows", "YouTube", "Same track", current: true);
    var fake = new FakeMediaHost { Sessions = [browser, playing] };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.SelectedSessionId == "video");
    var initial = widget.RenderSnapshot("media.test", 1);
    Assert.SequenceEqual(new[] { "YouTube", "YouTube 2" }, Nodes(initial.Root)
        .Where(n => n.ActionId == "media.select").Select(n => n.Text!));
    var pending = new TaskCompletionSource<WidgetCapabilityAcknowledgement>(TaskCreationOptions.RunContinuationsAsynchronously);
    fake.PendingControl = pending;
    var action = widget.OnActionAsync(new("media.toggle", "media.play-toggle")).AsTask();
    await WaitUntil(() => fake.Commands.Count == 1);
    var waiting = widget.RenderSnapshot("media.test", 2);
    var toggle = Nodes(waiting.Root).Single(n => n.Id == "media.play-toggle");
    Assert.True(toggle.Glyph == WidgetGlyph.Pause && toggle.IsDisabled != true && toggle.IsBusy != true);
    Assert.SequenceEqual(initial.Root.Shortcuts, waiting.Root.Shortcuts);
    Assert.False(waiting.QuickActions.Any(q => q.TrayOffer != null));
    pending.SetResult(new WidgetCapabilityAcknowledgement(true));
    await action;
    fake.PendingControl = null;
    Assert.Equal(WidgetMediaPlaybackStatus.Playing, widget.Sessions[0].PlaybackStatus);
    fake.Publish([paused, browser]);
    await WaitUntil(() => widget.Sessions[0].CanPlay);
    var confirmed = widget.RenderSnapshot("media.test", 3);
    Assert.SequenceEqual(initial.Root.Shortcuts, confirmed.Root.Shortcuts);
    Assert.True(Nodes(confirmed.Root).Single(n => n.Id == "media.play-toggle").Glyph == WidgetGlyph.Play);
    await Visible(widget);
    for (var n = 0; n < 8; n++)
    {
        var start = n % 2 == 0;
        var frame = widget.RenderSnapshot("media.test", 10 + n);
        var command = frame.QuickActions.Single();
        Assert.True(command.DockSelected == !start);
        Assert.Equal(start ? "Play" : "Pause", command.TrayOffer!.MediaCommand!.Command);
        Assert.True((await WidgetTestHost.InvokeTrayActionAsync(widget, frame, command)).Handled);
        Assert.Equal("video", fake.Commands.Last().SessionId);
        Assert.Equal(start ? WidgetMediaSessionCommand.Play : WidgetMediaSessionCommand.Pause, fake.Commands.Last().Command);
        fake.Publish([browser, start ? playing : paused]);
        await WaitUntil(() => widget.Sessions[0].CanPause == start);
        Assert.False((await WidgetTestHost.InvokeTrayActionAsync(widget, frame, command)).Handled);
    }
    Assert.Equal(9, fake.Commands.Count);
    await Background(widget);
    fake.Sessions = [browser, playing];
    await Visible(widget);
    await WaitUntil(() => widget.LiveUpdatesAvailable && widget.Sessions[0].CanPause);
    Assert.True(widget.RenderSnapshot("media.test", 22).QuickActions.Single().DockSelected == true);
    await Background(widget);
}

static async Task GenericMetadata()
{
    var browser = Session("web", "msedgewebview2", "A site is playing media", current: true)
        with { Artist = "Unknown artist", DurationMilliseconds = 0, PositionMilliseconds = 0 };
    var fake = new FakeMediaHost { Sessions = [browser] };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.Sessions.Count == 1);
    var snapshot = widget.RenderSnapshot("media.generic", 1);
    var nodes = Nodes(snapshot.Root).ToArray();
    Assert.Equal(1, nodes.Count(n => n.Text == "Browser audio"));
    Assert.False(nodes.Any(n => n.Id is "media.timeline" or "media.status" or "media.eyebrow" || n.Text == "Unknown artist"));
    fake.Publish([browser, browser with { SessionId = "other", IsCurrent = false }]);
    await WaitUntil(() => widget.Sessions.Count == 2);
    var labels = Nodes(widget.RenderSnapshot("media.generic", 2).Root).Where(n => n.ActionId == "media.select").ToArray();
    Assert.Equal(2, labels.Length);
    Assert.True(labels[0].Text != labels[1].Text);
    fake.Publish([browser with { DurationMilliseconds = 148000 },
        browser with { SessionId = "other", IsCurrent = false, DurationMilliseconds = 249000 },
        Session("local", "OverlayFrontend.WinUI", "Motion study")]);
    await WaitUntil(() => widget.Sessions.Count == 3);
    var sources = Nodes(widget.RenderSnapshot("media.generic", 3).Root).Where(n => n.ActionId == "media.select").ToArray();
    Assert.Equal("Browser audio · 2:28", sources.Single(n => n.Id == labels[0].Id).Text);
    Assert.Equal("Browser audio 2 · 4:09", sources.Single(n => n.Id == labels[1].Id).Text);
    Assert.True(sources.Any(n => n.Text == "WidgetRail"));
    await Background(widget);
}

static async Task SubscriptionBeforeSnapshot()
{
    var fake = new FakeMediaHost { Sessions = [Session("one", current: true)] };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    Assert.Equal("subscribe", fake.CallOrder[0]);
    Assert.Equal("get", fake.CallOrder[1]);
    Assert.Equal(1, fake.GetCalls);
    await Background(widget);
    await WaitUntil(() => fake.CanceledSubscriptions == 1);
}

static async Task HonestTransportStates()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true) with
        {
            CanPrevious = false,
            CanNext = false,
            CanTogglePlayPause = false,
            CanPlay = false,
            CanPause = false,
        }],
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    var snapshot = widget.RenderSnapshot("media.test", 1);
    Assert.Equal(WidgetSurfaceMode.Compact, snapshot.Surface!.Mode);
    Assert.Equal(WidgetSurfaceAppearance.DesktopAcrylic, snapshot.Surface.Appearance);
    Assert.Equal(ProtocolConstants.TrayActionOfferVersion, snapshot.ProtocolVersion);
    Assert.Equal(3, snapshot.UnavailableTrayActions!.Count);
    Assert.Equal("The selected player does not support this control.", snapshot.UnavailableTrayActions["play-pause"]);
    Assert.Equal(WidgetSurfaceAxisMode.Content, snapshot.Surface.HeightMode);
    Assert.Equal(260d, snapshot.Surface.MinimumHeight!.Value);
    Assert.Equal("media-sessions", snapshot.ActiveInputScopeId);
    Assert.Equal(0, snapshot.QuickActions.Count);
    var controls = Nodes(snapshot.Root).Where(node =>
        node.Id is "media.previous" or "media.play-toggle" or "media.next").ToArray();
    Assert.Equal(3, controls.Length);
    Assert.True(controls.All(node => node.IsDisabled is true));
    Assert.Equal(0, ViewSnapshotValidator.Validate(snapshot).Count);
}

static async Task ControllerShortcutsRoute()
{
    var fake = new FakeMediaHost { Sessions = [Session("one", current: true)] };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    var snapshot = widget.RenderSnapshot("media.test", 2);
    foreach (var button in new[]
             { ControllerButton.LeftBumper, ControllerButton.X, ControllerButton.RightBumper })
    {
        var handled = await widget.OnControllerInputAsync(new ControllerInputEvent(
            button, ControllerEventPhase.Pressed, ControllerInputContext.OpenWidget,
            "media.play-toggle", SnapshotSequence: snapshot.Sequence,
            ActiveInputScopeId: snapshot.ActiveInputScopeId));
        Assert.True(handled);
        await WaitUntil(() => fake.Commands.Count == Array.IndexOf(
            new[] { ControllerButton.LeftBumper, ControllerButton.X, ControllerButton.RightBumper },
            button) + 1);
    }
    Assert.SequenceEqual(new[]
    {
        WidgetMediaSessionCommand.Previous,
        WidgetMediaSessionCommand.Play,
        WidgetMediaSessionCommand.Next,
    }, fake.Commands.Select(item => item.Command));
    Assert.True(fake.Commands.All(item => item.SessionId == "one"));
    await Background(widget);
}

static async Task PendingToggleKeepsSiblingControlsStable()
{
    var pending = new TaskCompletionSource<WidgetCapabilityAcknowledgement>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true)],
        PendingControl = pending,
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);

    var baseline = widget.RenderSnapshot("media.test", 90);
    var baselinePrevious = Nodes(baseline.Root).Single(node => node.Id == "media.previous");
    var baselineNext = Nodes(baseline.Root).Single(node => node.Id == "media.next");
    var playTask = widget.OnActionAsync(new("media.toggle", "media.play-toggle")).AsTask();
    await WaitUntil(() => fake.Commands.Count == 1);

    var inFlight = widget.RenderSnapshot("media.test", 91);
    var inFlightPrevious = Nodes(inFlight.Root).Single(node => node.Id == "media.previous");
    var inFlightToggle = Nodes(inFlight.Root).Single(node => node.Id == "media.play-toggle");
    var inFlightNext = Nodes(inFlight.Root).Single(node => node.Id == "media.next");
    Assert.Equal(baselinePrevious.IsDisabled, inFlightPrevious.IsDisabled);
    Assert.Equal(baselinePrevious.IsBusy, inFlightPrevious.IsBusy);
    Assert.Equal(baselinePrevious.Glyph, inFlightPrevious.Glyph);
    Assert.Equal(baselineNext.IsDisabled, inFlightNext.IsDisabled);
    Assert.Equal(baselineNext.IsBusy, inFlightNext.IsBusy);
    Assert.Equal(baselineNext.Glyph, inFlightNext.Glyph);
    Assert.True(inFlightToggle.IsDisabled is true && inFlightToggle.IsBusy is true);
    Assert.True(inFlightToggle.Glyph != Nodes(baseline.Root)
        .Single(node => node.Id == "media.play-toggle").Glyph);

    // The sibling remains visually enabled, but the widget-level single-flight
    // gate consumes the attempted action without issuing another command.
    await widget.OnActionAsync(new("media.previous", "media.previous"));
    Assert.Equal(1, fake.Commands.Count);
    var afterRejectedSibling = widget.RenderSnapshot("media.test", 92);
    Assert.Equal(inFlightPrevious.IsDisabled, Nodes(afterRejectedSibling.Root)
        .Single(node => node.Id == "media.previous").IsDisabled);

    pending.SetResult(new WidgetCapabilityAcknowledgement(true));
    await playTask;
    var succeeded = widget.RenderSnapshot("media.test", 93);
    var succeededToggle = Nodes(succeeded.Root)
        .Single(node => node.Id == "media.play-toggle");
    Assert.True(succeededToggle.IsBusy is not true);
    Assert.Equal(inFlightToggle.Glyph, succeededToggle.Glyph);
    Assert.Equal(baselinePrevious.IsDisabled, Nodes(succeeded.Root)
        .Single(node => node.Id == "media.previous").IsDisabled);
    Assert.Equal(baselineNext.IsDisabled, Nodes(succeeded.Root)
        .Single(node => node.Id == "media.next").IsDisabled);

    var failing = new TaskCompletionSource<WidgetCapabilityAcknowledgement>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    fake.PendingControl = failing;
    var failureTask = widget.OnActionAsync(new("media.toggle", "media.play-toggle")).AsTask();
    await WaitUntil(() => fake.Commands.Count == 2);
    var failingSnapshot = widget.RenderSnapshot("media.test", 94);
    var failingToggle = Nodes(failingSnapshot.Root)
        .Single(node => node.Id == "media.play-toggle");
    Assert.True(failingToggle.IsBusy is true);
    Assert.True(failingToggle.Glyph != succeededToggle.Glyph);
    Assert.Equal(baselinePrevious.IsDisabled, Nodes(failingSnapshot.Root)
        .Single(node => node.Id == "media.previous").IsDisabled);
    Assert.Equal(baselineNext.IsDisabled, Nodes(failingSnapshot.Root)
        .Single(node => node.Id == "media.next").IsDisabled);
    failing.SetException(new WidgetCapabilityException("not_supported", "rejected"));
    await failureTask;
    var recovered = widget.RenderSnapshot("media.test", 95);
    var recoveredToggle = Nodes(recovered.Root).Single(node => node.Id == "media.play-toggle");
    Assert.True(recoveredToggle.IsBusy is not true && recoveredToggle.IsDisabled is not true);
    Assert.Equal(succeededToggle.Glyph, recoveredToggle.Glyph);
    Assert.Equal(baselinePrevious.IsDisabled, Nodes(recovered.Root)
        .Single(node => node.Id == "media.previous").IsDisabled);
    Assert.Equal(baselineNext.IsDisabled, Nodes(recovered.Root)
        .Single(node => node.Id == "media.next").IsDisabled);
    await Background(widget);
}

static async Task DashboardQuickActions()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true) with { CanPrevious = false }],
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    var snapshot = widget.RenderSnapshot("media.test", 2);
    Assert.Equal(2, snapshot.QuickActions.Count);
    Assert.SequenceEqual(
        new[] { ControllerButton.X, ControllerButton.RightBumper },
        snapshot.QuickActions.Select(item => item.Button));
    Assert.True(snapshot.QuickActions.All(item =>
        item.Capability == new WidgetQuickActionCapability(
            WidgetMediaCapabilities.Control.CapabilityId,
            WidgetMediaCapabilities.Control.OperationId)));
    var handled = await widget.OnControllerInputAsync(new ControllerInputEvent(
        ControllerButton.RightBumper, ControllerEventPhase.Pressed,
        ControllerInputContext.DashboardQuickAction,
        Sequence: 1,
        SnapshotSequence: snapshot.Sequence));
    Assert.True(handled);
    await WaitUntil(() => fake.Commands.Count == 1);
    Assert.Equal(WidgetMediaSessionCommand.Next, fake.Commands[0].Command);
    await Background(widget);
    var background = widget.RenderSnapshot("media.test", 3);
    var next = background.QuickActions.Single(action => action.TrayOffer?.Id == "next");
    Assert.True((await WidgetTestHost.InvokeTrayActionAsync(widget, background, next)).Handled);
    Assert.Equal("one", fake.Commands.Last().SessionId);
    Assert.True(!widget.IsActive);
}

static async Task DynamicSelectorKeepsOneRememberedScroll()
{
    var fake = new FakeMediaHost { Sessions = [Session("one", current: true)] };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);

    var single = widget.RenderSnapshot("media.selector", 1);
    Assert.False(Nodes(single.Root).Any(node => node.Id is "media.session-scroll" or "media.follow"));
    Assert.Equal("Player", Nodes(single.Root).Single(node => node.Id == "media.source").Text);
    Assert.Equal(0, ViewSnapshotValidator.Validate(single).Count);

    fake.Publish([
        Session("one", current: true),
        Session("two", app: "Second"),
    ]);
    await WaitUntil(() => widget.Sessions.Count == 2);
    var multiple = widget.RenderSnapshot("media.selector", 2);
    var multipleScroll = Nodes(multiple.Root).Single(node => node.Id == "media.session-scroll");
    Assert.Equal(2, multipleScroll.Children.Count);
    Assert.True(multipleScroll.ShowScrollbar == false && multipleScroll.ScrollAxis == ScrollAxis.Horizontal);
    Assert.True(Nodes(multiple.PinnedLayouts.Single().Root!).Single(n => n.Id == multipleScroll.Id).ShowScrollbar == false);
    Assert.Equal(multipleScroll.Children.Single(item => item.IsSelected == true).Id, multipleScroll.InitialChildFocusId);
    Assert.True(multiple.ProtocolVersion >= ProtocolConstants.RememberedChildFocusGroupVersion);
    Assert.True(Nodes(multiple.Root).Any(node => node.Id == "media.follow"));
    Assert.Equal(0, ViewSnapshotValidator.Validate(multiple).Count);
    await Background(widget);
}

static async Task BrowserLabelsRemainStable()
{
    var one = Session("first", "msedgewebview2", "A site is playing media", current: true);
    var two = one with { SessionId = "second", IsCurrent = false };
    var fake = new FakeMediaHost { Sessions = [one, two] };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.Sessions.Count == 2);
    var original = Nodes(widget.RenderSnapshot("media.source", 1).Root)
        .Single(item => item.ActionId == "media.select" && item.Text == "Browser audio 2 · 0:10");
    fake.Publish([one with { SessionId = "third" }, two]);
    await WaitUntil(() => widget.Sessions.Any(item => item.SessionId == "third"));
    var after = Nodes(widget.RenderSnapshot("media.source", 2).Root).Single(item => item.Id == original.Id);
    Assert.Equal(original.Text, after.Text);
    Assert.Equal(original.FocusPersistenceId, after.FocusPersistenceId);
    await Background(widget);
}

static async Task SessionPillsKeepStableFocusIdentity()
{
    var fake = new FakeMediaHost
    {
        Sessions = [
            Session("stable/provider:id", app: "Player", title: "Original", current: true),
            Session("other/provider:id", app: "Second", title: "Other"),
        ],
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.Sessions.Count == 2);

    var first = widget.RenderSnapshot("media.identity", 1);
    var pills = Nodes(first.Root).Where(node => node.ActionId == "media.select").ToArray();
    Assert.Equal(2, pills.Length);
    Assert.True(pills.All(node => node.Id.StartsWith("media.session.", StringComparison.Ordinal)));
    Assert.True(pills.All(node => node.Id.Length == "media.session.".Length + 16));
    Assert.True(pills.All(node => !node.Id.Contains("provider", StringComparison.Ordinal)));
    Assert.True(pills.Select(node => node.Id).Distinct(StringComparer.Ordinal).Count() == 2);
    Assert.True(pills.All(node => node.FocusPersistenceId == node.Id + ".focus"));
    var stable = pills.Single(node => node.Text == "Player");
    Assert.Equal("Player. Original. Select this session.", stable.AccessibilityLabel);

    fake.Publish([
        Session("other/provider:id", app: "Second renamed", title: "Other updated"),
        Session("stable/provider:id", app: "Player renamed", title: "Updated", current: true),
    ]);
    await WaitUntil(() => widget.Sessions.Any(item => item.Title == "Updated"));
    var updated = Nodes(widget.RenderSnapshot("media.identity", 2).Root)
        .Single(node => node.ActionId == "media.select" && node.Text == "Player renamed");
    Assert.Equal(stable.Id, updated.Id);
    Assert.Equal(stable.FocusPersistenceId, updated.FocusPersistenceId);
    Assert.Equal("Player renamed. Updated. Select this session.", updated.AccessibilityLabel);
    Assert.Equal("stable/provider:id", widget.SelectedSessionId);
    await Background(widget);
}

static async Task RemovedRememberedSelectionFallsBack()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true), Session("two", app: "Second")],
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.Sessions.Count == 2);

    var initial = widget.RenderSnapshot("media.fallback", 1);
    var second = Nodes(initial.Root)
        .Single(node => node.ActionId == "media.select" && node.Text == "Second");
    await widget.OnActionAsync(new("media.select", second.Id));
    var selected = widget.RenderSnapshot("media.fallback", 2);
    Assert.Equal(second.Id, Nodes(selected.Root)
        .Single(node => node.Id == "media.session-scroll").InitialChildFocusId);

    fake.Publish([Session("one", current: true, title: "Current survives")]);
    await WaitUntil(() => widget.Sessions.Count == 1 && widget.SelectedSessionId == "one");
    var fallback = widget.RenderSnapshot("media.fallback", 3);
    Assert.False(Nodes(fallback.Root).Any(node => node.Id is "media.session-scroll" or "media.follow"));
    Assert.Equal("Current survives", Nodes(fallback.Root).Single(node => node.Id == "media.track-title").Text);
    Assert.True(fallback.QuickActions.All(item => item.TrayOffer?.MediaCommand?.SessionId == "one"));
    Assert.Equal(3, fallback.QuickActions.Count);
    Assert.Equal(0, ViewSnapshotValidator.Validate(fallback).Count);
    await Background(widget);
}

static Task SessionSelectorStylesStayBounded()
{
    var style = File.ReadAllText(Path.Combine(ProjectDirectory(), "styles", "default.wrss"))
        .Replace("\r\n", "\n", StringComparison.Ordinal);
    var list = StyleBlock(style, ".media-session-list");
    Assert.True(StyleBlock(style, ".media-sessions-widget").Contains("background: transparent;", StringComparison.Ordinal));
    Assert.True(list.Contains("width: 100%;", StringComparison.Ordinal));
    Assert.True(list.Contains("min-width: 0px;", StringComparison.Ordinal));
    Assert.True(list.Contains("max-height: 46px;", StringComparison.Ordinal));
    Assert.True(list.Contains("overflow: clip;", StringComparison.Ordinal));
    var pill = StyleBlock(style, ".media-session-pill");
    Assert.True(pill.Contains("min-width: 112px;", StringComparison.Ordinal));
    Assert.True(pill.Contains("max-width: 208px;", StringComparison.Ordinal));
    Assert.True(pill.Contains("flex-grow: 0;", StringComparison.Ordinal));
    Assert.True(pill.Contains("text-overflow: ellipsis;", StringComparison.Ordinal));
    return Task.CompletedTask;
}

static async Task SelectionSurvivesChurn()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true), Session("two", app: "Second")],
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.Sessions.Count == 2);
    var snapshot = widget.RenderSnapshot("media.test", 4);
    var second = Nodes(snapshot.Root).Single(node => node.ActionId == "media.select" && node.Text == "Second");
    await widget.OnActionAsync(new("media.select", second.Id));
    Assert.Equal("two", widget.SelectedSessionId);
    fake.Publish([Session("two", app: "Second", title: "Updated"), Session("one", current: true)]);
    await WaitUntil(() => widget.Sessions.Last().Title == "Updated");
    Assert.SequenceEqual(new[] { "one", "two" }, widget.Sessions.Select(item => item.SessionId));
    Assert.Equal("two", widget.SelectedSessionId);
    await widget.OnActionAsync(new("media.follow", "media.follow"));
    Assert.Equal("one", widget.SelectedSessionId);
    fake.Publish([Session("two", current: true), Session("one")]);
    await WaitUntil(() => widget.SelectedSessionId == "two");
    Assert.Equal("one", widget.Sessions[0].SessionId);
    await Background(widget);
}

static async Task SelectionInvalidatesOnce()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true), Session("two", app: "Second")],
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.Sessions.Count == 2);
    var second = Nodes(widget.RenderSnapshot("media.test", 40).Root)
        .Single(node => node.ActionId == "media.select" && node.Text == "Second");
    var invalidations = 0;
    widget.Invalidated += (_, _) => invalidations++;

    await widget.OnActionAsync(new("media.select", second.Id));
    Assert.Equal(1, invalidations);
    await widget.OnActionAsync(new("media.select", second.Id));
    Assert.Equal(1, invalidations);
    Assert.Equal("two", widget.SelectedSessionId);
    await Background(widget);
}

static async Task RemovedSelectionFallsBack()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true), Session("two", app: "Second")],
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.Sessions.Count == 2);
    var second = Nodes(widget.RenderSnapshot("media.test", 5).Root)
        .Single(node => node.ActionId == "media.select" && node.Text == "Second");
    await widget.OnActionAsync(new("media.select", second.Id));
    fake.Publish([Session("three", app: "Third"), Session("one", current: true)]);
    await WaitUntil(() => widget.Sessions.Any(item => item.SessionId == "three"));
    Assert.Equal("one", widget.SelectedSessionId);
    await Background(widget);
}

static async Task IdentitylessUpdateRetainsCurrent()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("current", current: true, title: "Current track")],
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);

    fake.Publish([Session(string.Empty, current: true, title: "Unowned track")]);
    await WaitUntil(() => !widget.LiveUpdatesAvailable && widget.Status.Contains(
        "invalid_backend_data", StringComparison.Ordinal));
    Assert.Equal("current", widget.SelectedSessionId);
    Assert.Equal("Current track", widget.Sessions.Single().Title);
    Assert.True(widget.RenderSnapshot("media.identityless", 1).QuickActions.Count > 0);

    fake.Sessions = [Session("replacement", current: true, title: "Replacement track")];
    await widget.OnActionAsync(new("media.retry", "media.retry.live"));
    await WaitUntil(() => widget.SelectedSessionId == "replacement");
    Assert.Equal("Replacement track", widget.Sessions.Single().Title);
    await Background(widget);
}

static async Task LateControlCompletionCannotMutateReplacement()
{
    var pending = new TaskCompletionSource<WidgetCapabilityAcknowledgement>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeMediaHost
    {
        Sessions = [Session("old", current: true, title: "Old track")],
        PendingControl = pending,
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.SelectedSessionId == "old");

    var command = widget.OnActionAsync(new(
        "media.toggle", "media.play-toggle")).AsTask();
    await WaitUntil(() => fake.Commands.Count == 1);
    fake.Publish([Session("new", current: true, title: "New track")]);
    await WaitUntil(() => widget.SelectedSessionId == "new" &&
        widget.Status.Contains("active media session", StringComparison.Ordinal));
    var replacementStatus = widget.Status;
    pending.SetResult(new WidgetCapabilityAcknowledgement(true));
    await command;

    Assert.Equal("new", widget.SelectedSessionId);
    Assert.Equal("New track", widget.Sessions.Single().Title);
    Assert.Equal(replacementStatus, widget.Status);
    await Background(widget);
}

static async Task LateControlFailureCannotMutateReplacement()
{
    var pending = new TaskCompletionSource<WidgetCapabilityAcknowledgement>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeMediaHost
    {
        Sessions = [Session("old", current: true, title: "Old track")],
        PendingControl = pending,
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.SelectedSessionId == "old");

    var command = widget.OnActionAsync(new(
        "media.toggle", "media.play-toggle")).AsTask();
    await WaitUntil(() => fake.Commands.Count == 1);
    fake.Publish([Session("new", current: true, title: "New track")]);
    await WaitUntil(() => widget.SelectedSessionId == "new" &&
        widget.Status.Contains("active media session", StringComparison.Ordinal));
    var replacementStatus = widget.Status;
    pending.SetException(new WidgetCapabilityException(
        "not_supported", "stale provider failure"));
    await command;

    Assert.Equal("new", widget.SelectedSessionId);
    Assert.Equal("New track", widget.Sessions.Single().Title);
    Assert.Equal(replacementStatus, widget.Status);
    Assert.True(widget.Sessions.Single().PlaybackStatus ==
        WidgetMediaPlaybackStatus.Paused);
    await Background(widget);
}

static async Task LateControlFailureCannotMutateActiveGeneration()
{
    var pending = new TaskCompletionSource<WidgetCapabilityAcknowledgement>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeMediaHost
    {
        Sessions = [Session("old", current: true, title: "Old generation")],
        PendingControl = pending,
        IgnoreControlCancellation = true,
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.SelectedSessionId == "old");

    var command = widget.OnActionAsync(new(
        "media.toggle", "media.play-toggle")).AsTask();
    await WaitUntil(() => fake.Commands.Count == 1);
    var background = Background(widget);
    await fake.ControlCancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(2));
    fake.Sessions = [Session("new", current: true, title: "New generation")];
    var replacement = Interactive(widget);
    pending.SetException(new WidgetCapabilityException(
        "not_supported", "stale active failure"));
    await Task.WhenAll(command, background, replacement).WaitAsync(TimeSpan.FromSeconds(2));
    await WaitUntil(() => widget.SelectedSessionId == "new");

    Assert.Equal("New generation", widget.Sessions.Single().Title);
    Assert.True(widget.Status.Contains("active media session", StringComparison.Ordinal));
    Assert.True(!widget.Status.Contains("rejected", StringComparison.OrdinalIgnoreCase));
    await Background(widget);
}

static async Task ProgressInterpolatesLocally()
{
    var time = new ManualTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(10_000));
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true, playing: true) with
        {
            PositionMilliseconds = 2_000,
            DurationMilliseconds = 10_000,
            CapturedAtUnixMilliseconds = 10_000,
        }],
    };
    var widget = Create(fake, time);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    var first = Nodes(widget.RenderSnapshot("media.test", 6).Root)
        .Single(node => node.Kind == ViewNodeKind.Progress).Value;
    time.Advance(TimeSpan.FromMilliseconds(1_500));
    var second = Nodes(widget.RenderSnapshot("media.test", 7).Root)
        .Single(node => node.Kind == ViewNodeKind.Progress).Value;
    Assert.Equal(2_000D, first!.Value);
    Assert.Equal(3_500D, second!.Value);
    Assert.Equal(1, fake.GetCalls);
    await Background(widget);
}

static async Task ArtworkRenders()
{
    const string png =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lK3xWQAAAABJRU5ErkJggg==";
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", title: "Covered", current: true, playing: true) with
        {
            ArtworkPngBase64 = png,
        }],
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    var snapshot = widget.RenderSnapshot("media.test", 80);
    var artwork = Nodes(snapshot.Root).Single(node => node.Id == "media.artwork");
    Assert.Equal(ViewNodeKind.Image, artwork.Kind);
    Assert.Equal($"data:image/png;base64,{png}", artwork.ImageSource);
    Assert.Equal("Artwork for Covered", artwork.AccessibilityLabel);
    await WaitUntil(() => fake.Reports.LastOrDefault()?.Icon?.WideWidth == 182);
    var tile = fake.Reports.Last().Icon!;
    Assert.True(tile.WideRoot!.Children.Any(n => n.Text == "Covered"));
    Assert.True(tile.ProgressTimestamp != null && tile.IsValid());
    var handle = new WidgetArtworkHandle(tile.ImageNode()!.ArtworkHandle!);
    Assert.True(await widget.OnResolveArtworkAsync(handle) != null);
    fake.Publish([Session("one", title: "Next", current: true, playing: true)]);
    await WaitUntil(() => fake.Reports.LastOrDefault()?.Icon?.WideRoot?.Children.Any(n => n.Text == "Next") == true);
    Assert.True(await widget.OnResolveArtworkAsync(handle) == null);
    fake.Publish([Session("one", title: "Next", current: true)]);
    await WaitUntil(() => fake.Reports.LastOrDefault()?.Icon is { ProgressTimestamp: null } paused &&
        paused.WideRoot!.Children.Any(n => n.Text?.StartsWith("Paused", StringComparison.Ordinal) == true));
    Assert.Equal(1, fake.GetCalls);
    Assert.Equal(0, ViewSnapshotValidator.Validate(snapshot).Count);
    await Background(widget);
}

static async Task MissingArtworkUsesPlaceholder()
{
    var fake = new FakeMediaHost { Sessions = [Session("one", current: true)] };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    var snapshot = widget.RenderSnapshot("media.test", 81);
    var placeholder = Nodes(snapshot.Root).Single(node => node.Id == "media.artwork-placeholder");
    Assert.Equal(ViewNodeKind.Icon, placeholder.Kind);
    Assert.Equal(WidgetGlyph.Music, placeholder.Glyph);
    Assert.Equal(0, ViewSnapshotValidator.Validate(snapshot).Count);
    await Background(widget);
}

static async Task SubscriptionFailurePreservesSnapshot()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true)],
        SubscriptionOpenException = new WidgetCapabilityException(
            "channel_closed", "subscription failed"),
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    Assert.Equal(1, widget.Sessions.Count);
    Assert.Equal(1, fake.GetCalls);
    Assert.Equal(1, fake.SubscriptionCalls);
    Assert.False(widget.LiveUpdatesAvailable);
    Assert.True(widget.Status.Contains("live updates disconnected", StringComparison.Ordinal));
    Assert.True(widget.Status.Contains(
        "subscription-open/channel_closed", StringComparison.Ordinal));
    await Background(widget);
}

static async Task ChannelFailurePreservesSnapshot()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true)],
        SubscriptionReadException = new WidgetCapabilityException(
            "malformed_event", "invalid event"),
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.Status.Contains("response was invalid", StringComparison.Ordinal));
    Assert.Equal(MediaSessionsViewState.Ready, widget.ViewState);
    Assert.Equal("one", widget.Sessions.Single().SessionId);
    Assert.False(widget.LiveUpdatesAvailable);
    Assert.True(widget.Status.Contains(
        "subscription-read/malformed_event", StringComparison.Ordinal));
    await Background(widget);
}

static async Task RetryStartsFreshAttempt()
{
    var fake = new FakeMediaHost
    {
        ReadException = new WidgetCapabilityException("platform_unavailable", "first read failed"),
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.ServiceUnavailable);
    Assert.Equal(1, fake.GetCalls);
    Assert.Equal(1, fake.SubscriptionCalls);

    fake.ReadException = null;
    fake.Sessions = [Session("recovered", current: true)];
    await widget.OnActionAsync(new("media.retry", "media.retry"));
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    Assert.Equal(2, fake.GetCalls);
    Assert.Equal(2, fake.SubscriptionCalls);
    Assert.Equal("recovered", widget.Sessions.Single().SessionId);
    Assert.True(widget.LiveUpdatesAvailable);
    await Background(widget);
}

static async Task RetryDoesNotRestartWhileLoading()
{
    var fake = new FakeMediaHost
    {
        ReadException = new WidgetCapabilityException("platform_unavailable", "first read failed"),
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.ServiceUnavailable);

    fake.ReadException = null;
    fake.PendingRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var failed = widget.RenderSnapshot("media.retry", 10);
    var handled = await widget.OnControllerInputAsync(new ControllerInputEvent(
        ControllerButton.A,
        ControllerEventPhase.Pressed,
        ControllerInputContext.OpenWidget,
        "media.retry",
        SnapshotSequence: failed.Sequence,
        ActiveInputScopeId: failed.ActiveInputScopeId));
    Assert.True(handled);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Loading);
    await WaitUntil(() => fake.GetCalls == 2);

    var loading = widget.RenderSnapshot("media.retry", 11);
    var retry = Nodes(loading.Root).Single(node => node.Id == "media.retry");
    Assert.True(retry.IsDisabled is true);
    Assert.True(retry.IsBusy is true);
    Assert.Equal("Loading…", retry.Text);
    Assert.Equal(retry.Text, retry.AccessibilityLabel);

    // Even a stale action already queued by the host must not cancel and
    // replace the native request currently making progress.
    await widget.OnActionAsync(new("media.retry", "media.retry"));
    Assert.Equal(2, fake.GetCalls);
    Assert.Equal(2, fake.SubscriptionCalls);

    fake.PendingRead.SetResult([Session("recovered", current: true)]);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    Assert.Equal("recovered", widget.Sessions.Single().SessionId);
    await Background(widget);
}

static async Task RefreshFailurePreservesLastGood()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("one", current: true)],
        SubscriptionReadException = new WidgetCapabilityException(
            "channel_closed", "initial channel closed"),
    };
    var widget = Create(fake);
    await Interactive(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready &&
        !widget.LiveUpdatesAvailable);

    fake.SubscriptionReadException = null;
    fake.ReadException = new WidgetCapabilityException(
        "platform_unavailable", "refresh failed");
    fake.SubscriptionOpenException = new WidgetCapabilityException(
        "channel_closed", "replacement channel failed");
    await widget.OnActionAsync(new("media.retry", "media.retry.live"));
    await WaitUntil(() => fake.GetCalls == 2 &&
        widget.Status.Contains("unavailable", StringComparison.Ordinal));

    Assert.Equal(MediaSessionsViewState.Ready, widget.ViewState);
    Assert.Equal("one", widget.Sessions.Single().SessionId);
    Assert.False(widget.LiveUpdatesAvailable);
    Assert.True(widget.Status.Contains("unavailable", StringComparison.Ordinal));
    var snapshot = widget.RenderSnapshot("media.refresh", 1);
    Assert.True(Nodes(snapshot.Root).Any(node => node.Id == "media.retry.live"));
    Assert.True(Nodes(snapshot.Root).Any(node => node.Id == "media.play-toggle"));
    await Background(widget);
}

static async Task ActivationRecoversUntypedFailure()
{
    var fake = new FakeMediaHost
    {
        ReadException = new InvalidOperationException("first active lifetime failed"),
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Error);
    await Background(widget);

    fake.ReadException = null;
    fake.Sessions = [Session("activation-recovered", current: true)];
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    Assert.Equal("activation-recovered", widget.Sessions.Single().SessionId);
    Assert.Equal(2, fake.GetCalls);
    Assert.Equal(2, fake.SubscriptionCalls);
    await Background(widget);
}

static async Task UntypedFailureIsDiagnosableAndRecoverable()
{
    var fake = new FakeMediaHost
    {
        ReadException = new InvalidOperationException("provider body C:\\private\\session.json"),
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Error);
    Assert.True(widget.Status.Contains(
        "snapshot-read/unexpected_failure", StringComparison.Ordinal));
    Assert.False(widget.Status.Contains("private", StringComparison.OrdinalIgnoreCase));
    Assert.False(widget.Status.Contains('\\'));

    fake.ReadException = null;
    fake.Sessions = [Session("recovered", current: true)];
    await widget.OnActionAsync(new("media.retry", "media.retry"));
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready);
    Assert.Equal("recovered", widget.Sessions.Single().SessionId);
    Assert.Equal(2, fake.GetCalls);
    Assert.Equal(2, fake.SubscriptionCalls);
    await Background(widget);
}

static async Task UntypedRefreshFailureRetainsLastGood()
{
    var fake = new FakeMediaHost
    {
        Sessions = [Session("healthy", current: true)],
        SubscriptionReadException = new WidgetCapabilityException(
            "channel_closed", "initial channel closed"),
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Ready &&
        !widget.LiveUpdatesAvailable);

    fake.SubscriptionReadException = null;
    fake.SubscriptionOpenException = new TimeoutException("C:\\private\\provider.log");
    fake.ReadException = new TimeoutException("C:\\private\\provider.log");
    await widget.OnActionAsync(new("media.retry", "media.retry.live"));
    await WaitUntil(() => fake.GetCalls == 2 &&
        widget.Status.Contains("snapshot-read/request_timeout", StringComparison.Ordinal));
    Assert.Equal(MediaSessionsViewState.Ready, widget.ViewState);
    Assert.Equal("healthy", widget.Sessions.Single().SessionId);
    Assert.False(widget.Status.Contains("private", StringComparison.OrdinalIgnoreCase));
    Assert.True(Nodes(widget.RenderSnapshot("media.untyped-refresh", 1).Root)
        .Any(node => node.Id == "media.play-toggle"));
    await Background(widget);
}

static async Task StaleSnapshotCannotPublishAfterDeactivation()
{
    var pending = new TaskCompletionSource<IReadOnlyList<WidgetMediaSession>>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeMediaHost
    {
        PendingRead = pending,
        IgnoreReadCancellation = true,
    };
    var widget = Create(fake);
    await Visible(widget);
    await fake.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

    var background = Background(widget);
    await fake.ReadCancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(2));
    pending.SetResult([Session("stale", current: true)]);
    await background.WaitAsync(TimeSpan.FromSeconds(2));
    Assert.False(widget.Sessions.Any(item => item.SessionId == "stale"));

    fake.PendingRead = null;
    fake.IgnoreReadCancellation = false;
    fake.Sessions = [Session("fresh", current: true)];
    await Visible(widget);
    await WaitUntil(() => widget.Sessions.Any(item => item.SessionId == "fresh"));
    Assert.False(widget.Sessions.Any(item => item.SessionId == "stale"));
    await Background(widget);
}

static async Task EmptySnapshotIsSuccessful()
{
    var fake = new FakeMediaHost
    {
        Sessions = [],
        SubscriptionOpenException = new WidgetCapabilityException(
            "channel_closed", "subscription failed"),
    };
    var widget = Create(fake);
    await Visible(widget);
    await WaitUntil(() => widget.ViewState == MediaSessionsViewState.Empty);
    Assert.Equal(0, widget.Sessions.Count);
    Assert.True(widget.Status.Contains("No active Windows media sessions", StringComparison.Ordinal));
    Assert.False(widget.LiveUpdatesAvailable);
    await Background(widget);
}

static async Task FailureStates()
{
    foreach (var (error, state) in new[]
    {
        ("permission_denied", MediaSessionsViewState.PermissionDenied),
        ("lifecycle_denied", MediaSessionsViewState.LifecycleDenied),
        ("platform_unavailable", MediaSessionsViewState.ServiceUnavailable),
        ("channel_closed", MediaSessionsViewState.ChannelClosed),
    })
    {
        var fake = new FakeMediaHost { ReadException = new WidgetCapabilityException(error, error) };
        var widget = Create(fake);
        await Visible(widget);
        await WaitUntil(() => widget.ViewState == state);
        Assert.True(widget.Status.Contains(
            $"snapshot-read/{error}", StringComparison.Ordinal));
        var retry = Nodes(widget.RenderSnapshot("media.failure", 1).Root)
            .Single(node => node.ActionId == "media.retry");
        Assert.Equal(state == MediaSessionsViewState.PermissionDenied ? "Allow access" : "Try again", retry.Text);
        Assert.Equal(retry.Text, retry.AccessibilityLabel);
        await Background(widget);
    }
}

static Task PackageValidates()
{
    var root = ProjectDirectory();
    var manifest = ManifestJson.Deserialize(File.ReadAllBytes(Path.Combine(root, "manifest.json")));
    Assert.Equal(0, WidgetManifestValidator.Validate(manifest).Count);
    Assert.True(manifest.Permissions.Contains("system.media.sessions.read.v1"));
    Assert.True(manifest.OptionalPermissions.Contains("system.media.sessions.control.v1"));
    var package = WrssPackageLoader.Load("styles/default.wrss", new WrssFileSourceProvider(root));
    Assert.True(WrssThemeCompiler.Compile(package).IsValid);
    return Task.CompletedTask;
}

static WidgetMediaSession Session(
    string id,
    string app = "Player",
    string title = "Track",
    bool current = false,
    bool playing = false) =>
    new(id, app, title, "Artist",
        playing ? WidgetMediaPlaybackStatus.Playing : WidgetMediaPlaybackStatus.Paused,
        1_000, 10_000, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1,
        current, true, true, true, true, true);

static MediaSessionsWidget Create(FakeMediaHost fake, TimeProvider? time = null) =>
    WidgetTestHost.Attach(new MediaSessionsWidget(time), fake.Build());
static async Task Visible(MediaSessionsWidget widget) =>
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
static async Task Interactive(MediaSessionsWidget widget) =>
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
static async Task Background(MediaSessionsWidget widget) =>
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);

static IEnumerable<ViewNode> Nodes(ViewNode node)
{
    yield return node;
    foreach (var child in node.Children)
    foreach (var descendant in Nodes(child)) yield return descendant;
}

static async Task WaitUntil(Func<bool> condition, int timeoutMilliseconds = 2_000)
{
    var deadline = Environment.TickCount64 + timeoutMilliseconds;
    while (!condition())
    {
        if (Environment.TickCount64 >= deadline) throw new TimeoutException();
        await Task.Delay(10);
    }
}

static string ProjectDirectory()
{
    var current = new DirectoryInfo(AppContext.BaseDirectory);
    while (current is not null)
    {
        var candidate = Path.Combine(current.FullName,
            "src", "FirstPartyWidgets", "MediaSessionsWidget");
        if (Directory.Exists(candidate)) return candidate;
        current = current.Parent;
    }
    throw new DirectoryNotFoundException();
}

static string StyleBlock(string style, string selector)
{
    var start = style.IndexOf(selector + " {", StringComparison.Ordinal);
    Assert.True(start >= 0);
    var end = style.IndexOf('}', start);
    Assert.True(end > start);
    return style[start..end];
}

file sealed class FakeMediaHost
{
    private readonly Channel<WidgetMediaSessionsChanged> _events =
        Channel.CreateUnbounded<WidgetMediaSessionsChanged>();
    private int _canceledSubscriptions;
    internal IReadOnlyList<WidgetMediaSession> Sessions { get; set; } = [];
    internal Exception? ReadException { get; set; }
    internal Exception? ControlException { get; set; }
    internal Exception? SubscriptionOpenException { get; set; }
    internal Exception? SubscriptionReadException { get; set; }
    internal TaskCompletionSource<IReadOnlyList<WidgetMediaSession>>? PendingRead { get; set; }
    internal TaskCompletionSource<WidgetCapabilityAcknowledgement>? PendingControl { get; set; }
    internal TaskCompletionSource<bool> ReadStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource<bool> ReadCancellationObserved { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool IgnoreReadCancellation { get; set; }
    internal bool IgnoreControlCancellation { get; set; }
    internal TaskCompletionSource<bool> ControlCancellationObserved { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal List<string> CallOrder { get; } = [];
    internal List<ControlWidgetMediaSessionRequest> Commands { get; } = [];
    internal int GetCalls { get; private set; }
    internal int SubscriptionCalls { get; private set; }
    internal int CanceledSubscriptions => Volatile.Read(ref _canceledSubscriptions);

    internal readonly System.Collections.Concurrent.ConcurrentQueue<WidgetActivity> Reports = new();
    internal WidgetHostServices Build() => new WidgetTestHostServicesBuilder()
        .WithHandler(WidgetActivityCapabilities.Report, (value, _) =>
        {
            Reports.Enqueue(value);
            return ValueTask.FromResult(new WidgetActivityReceipt(true));
        })
            .WithHandler(WidgetPermissionCapabilities.Check, (query, _) => ValueTask.FromResult(
                new WidgetPermissionStatuses(query.CapabilityIds.Select(id => new WidgetPermissionStatus(id, WidgetPermissionState.Granted)).ToArray())))
        .WithHandler(WidgetMediaCapabilities.GetSessions, GetAsync)
        .WithHandler(WidgetMediaCapabilities.Control, ControlAsync)
        .WithEventStream(WidgetMediaCapabilities.Changed, Subscribe)
        .Build();

    internal void Publish(IReadOnlyList<WidgetMediaSession> sessions) =>
        _events.Writer.TryWrite(new(sessions));

    private ValueTask<IReadOnlyList<WidgetMediaSession>> GetAsync(
        WidgetCapabilityQuery request, CancellationToken cancellationToken)
    {
        CallOrder.Add("get");
        GetCalls++;
        ReadStarted.TrySetResult(true);
        cancellationToken.Register(() => ReadCancellationObserved.TrySetResult(true));
        if (ReadException is not null)
            return ValueTask.FromException<IReadOnlyList<WidgetMediaSession>>(ReadException);
        if (PendingRead is not null)
            return new ValueTask<IReadOnlyList<WidgetMediaSession>>(
                IgnoreReadCancellation
                    ? PendingRead.Task
                    : PendingRead.Task.WaitAsync(cancellationToken));
        return ValueTask.FromResult(Sessions);
    }

    private ValueTask<WidgetCapabilityAcknowledgement> ControlAsync(
        ControlWidgetMediaSessionRequest request, CancellationToken cancellationToken)
    {
        Commands.Add(request);
        cancellationToken.Register(() => ControlCancellationObserved.TrySetResult(true));
        if (PendingControl is not null)
            return new ValueTask<WidgetCapabilityAcknowledgement>(
                IgnoreControlCancellation
                    ? PendingControl.Task
                    : PendingControl.Task.WaitAsync(cancellationToken));
        if (ControlException is not null)
            return ValueTask.FromException<WidgetCapabilityAcknowledgement>(ControlException);
        return ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));
    }

    private IAsyncEnumerable<WidgetMediaSessionsChanged> Subscribe(CancellationToken cancellationToken)
    {
        CallOrder.Add("subscribe");
        SubscriptionCalls++;
        if (SubscriptionOpenException is not null) throw SubscriptionOpenException;
        return ReadEvents(cancellationToken);
    }

    private async IAsyncEnumerable<WidgetMediaSessionsChanged> ReadEvents(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            if (SubscriptionReadException is not null) throw SubscriptionReadException;
            await foreach (var change in _events.Reader.ReadAllAsync(cancellationToken))
                yield return change;
        }
        finally { Interlocked.Increment(ref _canceledSubscriptions); }
    }
}

file sealed class ManualTimeProvider(DateTimeOffset current) : TimeProvider
{
    private DateTimeOffset _current = current;
    public override DateTimeOffset GetUtcNow() => _current;
    internal void Advance(TimeSpan duration) => _current += duration;
}

file static class Assert
{
    internal static void True(bool value)
    {
        if (!value) throw new InvalidOperationException("Expected true.");
    }
    internal static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; actual {actual}.");
    }
    internal static void False(bool value) => True(!value);
    internal static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual)) throw new InvalidOperationException("Sequences differ.");
    }
}
