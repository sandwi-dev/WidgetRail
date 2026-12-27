using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using WidgetRail.FirstPartyWidgets.AudioMixer;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

if (args is ["--export-renderer-fixture" or "--export-shared-mixer", var rendererFixturePath])
{
    await ExportRendererFixture(rendererFixturePath, args[0] == "--export-shared-mixer");
    return 0;
}

var tests = new (string Name, Func<Task> Run)[]
{
    ("Slider stars persist across session identities and preserve focus and mute", StarredApplications),
    ("WebView relabeling isolates application stars and retains a pending slider target", WebViewApplicationStars),
    ("Failed star saves retain ordering and slider focus", FailedStarSave),
    ("Starred section precedes master with connected focus and no duplicate rows", StarredSectionNavigation),
    ("Mixer permission review groups core access and keeps approved controls independent", GroupedMixerPermissions),
    ("Snapshot-only presentation is repeatable and preserves the focus contract", PresentationIsRepeatable),
    ("Provider session subscribes before every snapshot and closes the fetch gap", AudioMixerProviderSessionScenarios.SubscriptionPrecedesEverySnapshot),
    ("Provider session retries one optional section without replacing healthy streams", AudioMixerProviderSessionScenarios.OptionalRetryIsIsolated),
    ("Provider retry and terminal stop are one exception-free ownership transition", AudioMixerProviderSessionScenarios.RetryAndStopAreAtomic),
    ("Provider session drains cancellation-ignoring results and events without publication", AudioMixerProviderSessionScenarios.CancellationIgnoringWorkDrains),
    ("Replacement provider session rejects the canceled session's late snapshot", AudioMixerProviderSessionScenarios.ReplacementRejectsLateSnapshot),
    ("Provider session classifies required failure and stream completion with bounded state", AudioMixerProviderSessionScenarios.RequiredFailureIsClassified),
    ("Provider session exclusively owns subscription retry and lifetime coordination", AudioMixerProviderSessionScenarios.SessionOwnsProviderCoordination),
    ("Output volume and confirmation remain independent across targets", IndependentOutputs),
    ("Output policy owns coalescing acknowledgement and provider confirmation", OutputPolicyTransitions),
    ("Input policy owns failure rollback and cancellation terminals", InputPolicyTransitions),
    ("Session policy owns removal abandonment and lifecycle reset", SessionPolicyTransitions),
    ("One whole-widget scroll surface keeps every audio control revealable", StateSurfaces),
    ("D-pad and analog focus graph covers every row", ExplicitFocusGraph),
    ("Whole-list focus reaches both extents and restores the last controller row", WholeListFocusRestoration),
    ("Per-row actions route by stable identity without session shortcuts", ControllerRoutes),
    ("Dashboard master actions expose current exact volume and mute authority", DashboardMasterActions),
    ("Rapid dashboard volume presses coalesce to the latest bounded target", DashboardVolumeCoalesces),
    ("Dashboard master failure restores authoritative state with safe feedback", DashboardFailureRollsBack),
    ("Volume updates immediately and resists stale in-flight events", OptimisticVolume),
    ("Rapid slider changes coalesce latest-wins without freezing other rows", RapidVolumeCoalescing),
    ("Older request failure cannot roll back a newer slider target", OlderFailurePreservesNewerTarget),
    ("Provider confirmation cannot release a setter worker still awaiting", ConfirmationKeepsWorkerOwnership),
    ("Volume remains adjustable while mute is pending", VolumeDuringPendingMute),
    ("App mute retains the exact slider focus target while pending", MuteRetainsFocusTarget),
    ("Post-ack stale events cannot snap a slider back", PostAckStaleEvent),
    ("External authoritative changes apply when no command is pending", ExternalAuthoritativeUpdate),
    ("Mute and volume failures roll back with bounded feedback", OptimisticRollback),
    ("Timed-out output command restores the authoritative value", TimeoutRollbackIsAuthoritative),
    ("Master output updates immediately reconciles and rolls back", MasterOutputControls),
    ("Default devices and microphone controls are live controller-native and stable", DeviceAndInputControls),
    ("Device selectors keep confirmed selection focus and safe failure feedback", DeviceSelection),
    ("Spatial error toast expires replaces and retires without stealing focus", SpatialToastLifetime),
    ("Spatial licensing exceptions malformed data and retry leave the mixer alive", SpatialSelectionFailures),
    ("Optional audio stream revocation and completion clear only their own state", OptionalStreamTerminationIsIsolated),
    ("Optional audio startup failures cannot replace the working mixer with an error", OptionalStartupFailureIsIsolated),
    ("Optional permission denial recovers without restarting healthy mixer sections", OptionalPermissionRecoveryIsIndependent),
    ("Microphone revocation preserves semantic focus and recovers in place", OptionalRevocationPreservesSemanticFocus),
    ("Optional availability session and lifecycle churn are generation safe", OptionalAvailabilityChurnIsGenerationSafe),
    ("Session churn preserves stable row identity and nearest anchor", StableSelectionDuringChurn),
    ("Many sessions and long labels remain bounded and uniquely focusable", ManySessionsRemainBounded),
    ("Capability failure codes render distinct recovery states", CapabilityFailureStates),
    ("Live provider loss remains distinct from an empty session list", LiveProviderAvailability),
    ("Unavailable host service fails closed without OS fallback", UnavailableService),
    ("First visible activation awaits one typed provider publication without polling", LifecycleAndNoPolling),
    ("Acknowledged subscription closes the snapshot fetch event gap", SubscriptionPrecedesSnapshot),
    ("Lifecycle cancellation rolls back without an error state", CancellationIsNotFailure),
    ("Cancellation-ignoring session completion cannot publish after deactivation", CancellationIgnoringCompletionIsStale),
    ("Manifest permissions and polished WRSS validate", ShippedAssetsValidate),
};

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        var detail = exception is ProtocolValidationException invalid
            ? string.Join(", ", invalid.Errors.Select(error => $"{error.Path} {error.Code} {error.Message}"))
            : exception.Message;
        failures.Add($"FAIL {test.Name}: {detail}");
        Console.Error.WriteLine(failures[^1]);
    }
}

Console.WriteLine($"{tests.Length - failures.Count}/{tests.Length} tests passed.");
return failures.Count == 0 ? 0 : 1;

static async Task StarredApplications()
{
    var fake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5), Session("chat", "Chat", 0.6)] };
    var widget = Create(fake);
    await ActivateReady(widget);
    try
    {
        var chat = AudioMixerSessionControlIds.For(fake.Sessions[1]);
        var initial = widget.RenderSnapshot("audio.test", 42);
        Assert.True(!await Route(widget, initial, ControllerButton.Y, "audio.master.volume.slider"), "Star escaped its application slider.");
        Assert.True(await Route(widget, initial, ControllerButton.Y, chat.VolumeSlider), "Y did not star the focused slider.");
        await WaitUntil(() => Nodes(widget.Render().CreateSnapshot("audio.test", 1).Root).Any(node => node.Id == chat.Row + ".star"));
        var starred = widget.RenderSnapshot("audio.test", 43);
        Assert.Equal(chat.VolumeSlider, starred.InitialFocusId);
        Assert.Equal(chat.Row, Nodes(starred.Root).Single(node => node.Id == "audio.starred.list").Children[0].Id);
        Assert.True(Nodes(starred.Root).Any(node => node.Id == chat.Row + ".star"), "Star marker missing.");
        Assert.True(fake.PrivateState.Json?.Contains("Chat") == true, "Star was not persisted.");
        Assert.True(!widget.Sessions.Single(s => s.SessionId == "chat").IsMuted, "Starring changed audio.");
        Assert.True(await Route(widget, starred, ControllerButton.A, chat.VolumeSlider), "Slider mute stopped working.");
        await WaitUntil(() => fake.MuteRequests.Count == 1);
        await widget.DrainCommandWorkersAsync();
        Assert.Equal("chat", fake.MuteRequests[0].SessionId);
        Assert.True(fake.MuteRequests[0].IsMuted, "Mute did not target the starred application.");
        fake.Emit([Session("game", "Game", 0.4), Session("chat", "Chat", 0.2)]);
        await WaitUntil(() => widget.Sessions.Any(s => s.SessionId == "chat" && Math.Abs(s.Volume - 0.2) < 0.001));
        Assert.Equal(chat.Row, Nodes(widget.RenderSnapshot("audio.test", 44).Root).Single(node => node.Id == "audio.starred.list").Children[0].Id);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }

    var reopenedFake = new FakeCapabilityClient { PrivateState = fake.PrivateState,
        Sessions = [Session("new-game", "Game", 0.5), Session("new-chat", "Chat", 0.6)] };
    var reopened = Create(reopenedFake);
    await ActivateReady(reopened);
    try
    {
        var chat = AudioMixerSessionControlIds.For(reopenedFake.Sessions[1]);
        var restored = reopened.RenderSnapshot("audio.test", 44);
        Assert.Equal(chat.Row, Nodes(restored.Root).Single(node => node.Id == "audio.starred.list").Children[0].Id);
        Assert.True(await Route(reopened, restored, ControllerButton.Y, chat.VolumeSlider), "Unstar was not handled.");
        await WaitUntil(() => fake.PrivateState.Json?.Contains("Chat") == false);
        var cleared = reopened.RenderSnapshot("audio.test", 45);
        Assert.Equal(chat.VolumeSlider, cleared.InitialFocusId);
        Assert.Equal(AudioMixerSessionControlIds.For(reopenedFake.Sessions[0]).Row,
            Nodes(cleared.Root).Single(node => node.Id == "audio.sessions.list").Children[0].Id);
        Assert.True(!Nodes(cleared.Root).Any(node => node.Id == chat.Row + ".star"), "Unstar left its marker.");
        Assert.True(fake.PrivateState.Json?.Contains("Chat") == false, "Unstar was not persisted.");
    }
    finally { await WidgetTestHost.DestroyAsync(reopened); }
}

static async Task WebViewApplicationStars()
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var local = Session("local", "msedgewebview2", 0.5);
    var external = Session("external", "msedgewebview2", 0.8);
    var fake = new FakeCapabilityClient { Sessions = [local, external], ControlGate = gate.Task };
    var widget = Create(fake);
    await ActivateReady(widget);
    try
    {
        var other = AudioMixerSessionControlIds.For(external);
        var own = AudioMixerSessionControlIds.For(local);
        await widget.OnActionAsync(new(other.Star, other.VolumeSlider));
        await widget.OnActionAsync(new(own.VolumeSet, own.VolumeSlider, RequestedValue: 0.55));
        await WaitUntil(() => fake.VolumeRequests.Count == 1);
        var labeled = local with { DisplayName = "WidgetRail WebView", IsSharedWebView = true };
        fake.Emit([external, labeled]);
        await WaitUntil(() => widget.Sessions.Any(s => s.DisplayName == labeled.DisplayName));
        var snapshot = Snapshot(widget, 1);
        Assert.Equal(other.Row, Node(snapshot.Root, "audio.starred.list").Children.Single().Id);
        Assert.Equal(own.Row, Node(snapshot.Root, "audio.sessions.list").Children.Single().Id);
        Assert.Equal("SHARED", Node(snapshot.Root, own.State).Text);
        Assert.True(Node(snapshot.Root, own.VolumeSlider).AccessibilityLabel!.Contains("Shared volume", StringComparison.Ordinal), "A shared volume needs an explicit scope.");
        Assert.Equal(own.VolumeSlider, snapshot.InitialFocusId);
        Assert.Equal("local", widget.SelectedSessionId);
        Assert.Equal("local", fake.VolumeRequests.Single().SessionId);
        Assert.Equal(0.55D, Node(snapshot.Root, own.VolumeSlider).Value);
        Assert.Equal(0.8D, Node(snapshot.Root, other.VolumeSlider).Value);
        gate.SetResult();
        fake.Emit([external, labeled with { Volume = 0.55 }]);
        await widget.DrainCommandWorkersAsync().WaitAsync(TimeSpan.FromSeconds(2));
        await widget.OnActionAsync(new(own.Star, own.VolumeSlider));
        Assert.True(fake.PrivateState.Json?.Contains("WidgetRail WebView") == true &&
            fake.PrivateState.Json.Contains("msedgewebview2"), "WebView stars must persist independently.");
    }
    finally
    {
        gate.TrySetResult();
        await WidgetTestHost.DestroyAsync(widget);
    }
}

static async Task FailedStarSave()
{
    var fake = new FakeCapabilityClient { PrivateState = new(initialRevision: long.MaxValue),
        Sessions = [Session("game", "Game", 0.5), Session("chat", "Chat", 0.6)] };
    var widget = Create(fake);
    await ActivateReady(widget);
    try
    {
        var chat = AudioMixerSessionControlIds.For(fake.Sessions[1]);
        await widget.OnActionAsync(new(chat.Star, chat.VolumeSlider));
        var snapshot = widget.RenderSnapshot("audio.test", 1);
        Assert.Equal(chat.VolumeSlider, snapshot.InitialFocusId);
        Assert.Equal(AudioMixerSessionControlIds.For(fake.Sessions[0]).Row,
            Nodes(snapshot.Root).Single(node => node.Id == "audio.sessions.list").Children[0].Id);
        Assert.True(!Nodes(snapshot.Root).Any(node => node.Id == chat.Row + ".star"), "Failed write displayed a saved star.");
        Assert.True(Nodes(snapshot.Root).Any(node => node.Text == "Could not save starred applications. Try again."), "Save failure was hidden.");
        Assert.Equal(long.MaxValue, fake.PrivateState.Revision);
        Assert.Equal(0, fake.MuteRequests.Count);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static Task StarredSectionNavigation()
{
    foreach (var allStarred in new[] { false, true })
    foreach (var microphone in new[] { false, true })
    {
        var sessions = new[] { Session("game", "Game", 0.5), Session("chat", "Chat", 0.6) };
        var state = new AudioMixerPresentationState(AudioMixerViewState.Ready,
            sessions.Select((s, i) => new AudioMixerSessionPresentation(s, AudioMixerSessionControlIds.For(s), allStarred || i == 1)).ToArray(),
            new(0.6, false), [], microphone ? new(0.5, false) : null,
            AudioOptionalSectionState.Empty, microphone ? AudioOptionalSectionState.Healthy : AudioOptionalSectionState.Empty,
            AudioMixerPreferredFocusTarget.MasterOutput, null, "Ready", false);
        var snapshot = AudioMixerPresentation.Render(state).CreateSnapshot("audio.test", 1);
        var nodes = Nodes(snapshot.Root).ToArray();
        var root = nodes.Single(n => n.Id == "audio.root");
        var ids = root.Children.Select(n => n.Id).ToArray();
        Assert.True(Array.IndexOf(ids, "audio.starred.list") < Array.IndexOf(ids, "audio.master.card"), "Stars are below master.");
        var starred = nodes.Single(n => n.Id == "audio.starred.list");
        var lastStar = Nodes(starred).Last(n => n.Kind == ViewNodeKind.Slider);
        Assert.Equal("audio.master.volume.slider", lastStar.Focus!.Down);
        Assert.Equal(lastStar.Id, nodes.Single(n => n.Id == "audio.master.volume.slider").Focus!.Up);
        Assert.Equal(allStarred ? 2 : 1, starred.Children.Count);
        Assert.Equal(allStarred ? 0 : 1, nodes.Count(n => n.Id == "audio.sessions.list"));
        foreach (var session in sessions)
            Assert.Equal(1, nodes.Count(n => n.Id == AudioMixerSessionControlIds.For(session).VolumeSlider));
        foreach (var node in nodes)
            foreach (var target in new[] { node.Focus?.Up, node.Focus?.Down }.Where(id => id is not null))
                Assert.True(nodes.Any(n => n.Id == target), "Navigation references an absent control: " + target);
        Assert.Equal(0, WidgetTestHost.ValidateWinUiPresentation(snapshot).Count);
    }
    return Task.CompletedTask;
}

static async Task GroupedMixerPermissions()
{
    var fake = new FakeCapabilityClient { CheckPermissionGrants = true, Sessions = [Session("game", "Game", 0.5)] };
    var widget = Create(fake);
    await ActivateReady(widget);
    try
    {
        await widget.OnActionAsync(new("output.mute.toggle", "audio.master.volume.slider"));
        await WaitUntil(() => fake.OutputMuteRequests.Count == 1);
        Assert.Equal(1, fake.PermissionRequests.Count);
        var requested = fake.PermissionRequests[0];
        Assert.Equal(8, requested.Length);
        Assert.True(requested.Contains("system.audio.input.control.v1") && requested.Contains("system.audio.devices.control.v1") &&
            requested.Contains("system.audio.sessions.control.v1"), "Core mixer access was not bundled.");
        Assert.True(!requested.Any(id => id.Contains("spatial")), "Spatial sound was requested without its action.");
        await widget.DrainCommandWorkersAsync();
        var game = AudioMixerSessionControlIds.For(fake.Sessions[0]);
        await widget.OnActionAsync(new(game.Mute, game.VolumeSlider));
        await WaitUntil(() => fake.MuteRequests.Count == 1);
        Assert.Equal(1, fake.PermissionRequests.Count);
        fake.GrantedPermissions.Remove("system.audio.input.control.v1");
        await widget.OnActionAsync(new(game.Star, game.VolumeSlider));
        Assert.Equal(1, fake.PermissionRequests.Count);
        await widget.OnActionAsync(new("output.volume.set", "audio.master.volume.slider", RequestedValue: 0.4));
        await WaitUntil(() => fake.OutputVolumeRequests.Count > 0);
        Assert.Equal(1, fake.PermissionRequests.Count);
        await widget.OnActionAsync(new("spatial.retry", "audio.spatial.retry"));
        await WaitUntil(() => fake.PermissionRequests.Count == 2);
        Assert.SequenceEqual(new[] { "system.audio.spatial.read.v1", "system.audio.spatial.control.v1" }, fake.PermissionRequests[1]);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static Task PresentationIsRepeatable()
{
    var session = Session("game", "Space Game", 0.72, active: true);
    var controls = AudioMixerSessionControlIds.For(session);
    var state = new AudioMixerPresentationState(
        AudioMixerViewState.Ready,
        [new AudioMixerSessionPresentation(session, controls)],
        new WidgetAudioOutput(0.6, false),
        [],
        new WidgetAudioInput(0.5, false),
        AudioOptionalSectionState.Empty,
        AudioOptionalSectionState.Healthy,
        AudioMixerPreferredFocusTarget.Session,
        session.SessionId,
        "Master output · 1 audio session · live updates",
        StatusIsError: false);

    var first = AudioMixerPresentation.Render(state).CreateSnapshot("audio.direct", 7);
    var second = AudioMixerPresentation.Render(state).CreateSnapshot("audio.direct", 7);
    Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
    Assert.Equal(controls.VolumeSlider, first.InitialFocusId);
    Assert.Equal("audio.input.volume.slider", Node(first.Root, controls.VolumeSlider).Focus!.Up);
    Assert.Equal("audio.shell", first.Root.Id);
    Assert.Valid(first);
    Assert.Valid(second);
    return Task.CompletedTask;
}

static Task IndependentOutputs()
{
    var a = new AudioMixerOutputCommandPolicy();
    var b = new AudioMixerOutputCommandPolicy();
    var initial = new WidgetAudioOutput(0.4, false);
    var first = a.QueueVolume(a.ReconcileProvider(initial, VolumesNear), 0.6);
    var second = b.QueueVolume(b.ReconcileProvider(initial, VolumesNear), 0.8);
    Assert.True(a.TryBeginVolumeWork(out var sentA), "Missing A");
    Assert.True(b.TryBeginVolumeWork(out var sentB), "Missing B");
    a.ReconcileProvider(new WidgetAudioOutput(0.2, false), VolumesNear);
    Assert.Near(0.2, a.FailVolume(sentA.Revision).Authoritative);
    Assert.True(b.AcknowledgeVolume(sentB.Revision).StartConfirmation, "A affected B");
    Assert.True(b.VolumeIsPending, "Acknowledgment alone confirmed the value");
    var replacement = b.QueueVolume(second.State, 0.9);
    Assert.True(b.TryBeginVolumeWork(out var latest), "Missing replacement");
    Assert.True(!b.AbandonVolumeConfirmation(sentB.Revision), "Old timeout canceled newer volume");
    Assert.Equal(AudioMixerCommandTransitionKind.NewerRevision,
        b.ConfirmVolume(sentB.Revision, replacement.State, 0.8, VolumesNear).Kind);
    Assert.True(b.AcknowledgeVolume(latest.Revision).StartConfirmation, "New volume lost confirmation");
    Assert.True(b.AbandonVolumeConfirmation(latest.Revision) && !b.VolumeIsPending, "Current timeout left a pending value");
    b.Reset();
    Assert.Equal(AudioMixerCommandTransitionKind.NewerRevision,
        b.ConfirmVolume(latest.Revision, initial, 0.9, VolumesNear).Kind);
    return Task.CompletedTask;
}

static Task OutputPolicyTransitions()
{
    var policy = new AudioMixerOutputCommandPolicy();
    var current = policy.ReconcileProvider(new WidgetAudioOutput(0.4, false), VolumesNear);
    var first = policy.QueueVolume(current, 0.65);
    Assert.True(first.StartWorker, "The first output target did not acquire the worker.");
    Assert.True(policy.TryBeginVolumeWork(out var firstWork), "The first output work item was missing.");
    var newer = policy.QueueVolume(first.State, 0.75);
    Assert.True(!newer.StartWorker, "A coalesced output target acquired a second worker.");
    Assert.Equal(AudioMixerCommandTransitionKind.NewerRevision,
        policy.AcknowledgeVolume(firstWork.Revision).Kind);
    Assert.Equal(AudioMixerCommandTransitionKind.NewerRevision,
        policy.FailVolume(firstWork.Revision).Kind);

    Assert.True(policy.TryBeginVolumeWork(out var latestWork), "The latest output work item was missing.");
    var acknowledged = policy.AcknowledgeVolume(latestWork.Revision);
    Assert.Equal(AudioMixerCommandTransitionKind.Applied, acknowledged.Kind);
    Assert.True(acknowledged.StartConfirmation && policy.VolumeAwaitingConfirmation,
        "Output acknowledgement did not retain the target for provider confirmation.");
    var staleProvider = policy.ReconcileProvider(new WidgetAudioOutput(0.4, false), VolumesNear);
    Assert.Near(0.75, staleProvider.Volume);
    Assert.True(policy.VolumeIsPending,
        "A mismatching output provider event cleared the acknowledged target.");
    var matchedProvider = policy.ReconcileProvider(new WidgetAudioOutput(0.75, false), VolumesNear);
    Assert.Near(0.75, matchedProvider.Volume);
    Assert.True(!policy.VolumeIsPending && !policy.VolumeAwaitingConfirmation,
        "A matching output provider event did not terminally confirm the target.");

    var mute = policy.QueueMute(matchedProvider, true);
    Assert.True(policy.TryBeginMuteWork(out var muteWork), "Output mute work was missing.");
    Assert.True(policy.AcknowledgeMute(muteWork.Revision).StartConfirmation,
        "Output mute acknowledgement did not enter confirmation.");
    var rejected = policy.ConfirmMute(muteWork.Revision, mute.State, authoritative: false);
    Assert.Equal(AudioMixerCommandTransitionKind.Applied, rejected.Kind);
    Assert.True(!rejected.Matched && !rejected.State.IsMuted && !policy.MuteIsPending,
        "Output confirmation mismatch did not restore the authoritative mute state.");
    return Task.CompletedTask;
}

static Task InputPolicyTransitions()
{
    var policy = new AudioMixerInputCommandPolicy();
    var current = policy.ReconcileProvider(new WidgetAudioInput(0.45, false), VolumesNear);
    var volume = policy.QueueVolume(current, 0.8);
    Assert.True(policy.TryBeginVolumeWork(out var volumeWork), "Input volume work was missing.");
    var failed = policy.FailVolume(volumeWork.Revision);
    Assert.Equal(AudioMixerCommandTransitionKind.Applied, failed.Kind);
    Assert.True(failed.HasAuthoritative, "Input failure did not retain an authoritative rollback.");
    Assert.Near(0.45, failed.Authoritative);
    Assert.True(!policy.VolumeIsPending && !policy.IsSending,
        "Input failure left pending or worker state behind.");

    var mute = policy.QueueMute(volume.State, true);
    Assert.True(mute.StartWorker, "Input mute did not acquire its independent worker.");
    Assert.True(policy.TryBeginMuteWork(out _), "Input mute work was missing.");
    var canceled = policy.CancelMute();
    Assert.Equal(AudioMixerCommandTransitionKind.Applied, canceled.Kind);
    Assert.Equal(false, canceled.Authoritative);
    Assert.True(!policy.MuteIsPending && !policy.IsSending,
        "Input cancellation left pending or worker state behind.");
    return Task.CompletedTask;
}

static Task SessionPolicyTransitions()
{
    var session = Session("game", "Game", 0.5, muted: false);
    var policy = new AudioMixerSessionCommandPolicy(session);
    var admission = policy.QueueMute(session, true);
    Assert.True(admission.StartWorker && !policy.CanDiscard,
        "A sending session policy was incorrectly removable.");
    Assert.True(policy.TryBeginMuteWork(out var work), "Session mute work was missing.");
    var acknowledged = policy.AcknowledgeMute(work.Revision);
    Assert.True(acknowledged.StartConfirmation && policy.CanDiscard,
        "An acknowledged session did not move from worker ownership to confirmation.");
    Assert.True(policy.AbandonMuteConfirmation(work.Revision),
        "Session removal did not abandon the exact confirmation revision.");
    Assert.True(!policy.MuteIsPending, "Session removal retained an abandoned target.");

    var pending = policy.QueueVolume(session, 0.8);
    var restored = policy.RestoreAndReset(pending.State);
    Assert.Near(0.5, restored.Volume);
    Assert.True(!policy.VolumeIsPending && !policy.MuteIsPending && policy.CanDiscard,
        "Lifecycle reset retained session command ownership.");
    return Task.CompletedTask;
}

static async Task StateSurfaces()
{
    var fake = new FakeCapabilityClient();
    var widget = Create(fake);
    var initial = Snapshot(widget, 0);
    Assert.Equal(AudioMixerViewState.Initial, widget.ViewState);
    Assert.Equal("audio.retry", initial.InitialFocusId);
    Assert.Equal(WidgetSurfaceMode.Compact, initial.Surface!.Mode);
    Assert.Equal(520D, initial.Surface.PreferredWidth);
    Assert.Equal(580D, initial.Surface.PreferredHeight);
    Assert.Equal(360D, initial.Surface.MinimumHeight);
    Assert.Valid(initial);

    await Activate(widget);
    await WaitUntil(() => widget.ViewState == AudioMixerViewState.Empty);
    var empty = Snapshot(widget, 1);
    Assert.Contains("No application audio", Text(empty.Root, "audio.state.title").Text!);
    Assert.Equal(0.6D, Node(empty.Root, "audio.master.volume.slider").Value);
    Assert.Equal("audio.master.volume.slider", empty.InitialFocusId);
    Assert.Valid(empty);

    fake.Emit([Session("game", "Space Game", 0.72, active: true)]);
    await WaitUntil(() => widget.ViewState == AudioMixerViewState.Ready);
    var session = Snapshot(widget, 2);
    Assert.Equal("audio.master.volume.slider", session.InitialFocusId);
    var prefix = SessionPrefix(session.Root, "Space Game");
    Assert.Equal("Space Game", Text(session.Root, $"{prefix}.name").Text);
    Assert.Equal(0.72D, Node(session.Root, $"{prefix}.volume.slider").Value);
    Assert.Equal(WidgetGlyph.Volume, Node(session.Root, $"{prefix}.mute.icon").Glyph);
    Assert.True(!Buttons(session.Root).Any(button => button.Text is "−" or "+" or "Mute" or "Unmute"),
        "The old stepper/mute pill controls are still rendered.");
    Assert.Equal(ViewNodeKind.Scroll, Node(session.Root, "audio.root").Kind);
    Assert.Equal(ScrollAxis.Vertical, Node(session.Root, "audio.root").ScrollAxis);
    Assert.Equal(ViewNodeKind.Stack, Node(session.Root, "audio.sessions.list").Kind);
    Assert.Equal(1, Node(session.Root, "audio.sessions.list").Children.Count);
    Assert.Equal(1, Nodes(session.Root).Count(node => node.Kind == ViewNodeKind.Scroll));
    Assert.Valid(session);
    await Background(widget);
}

static async Task ExplicitFocusGraph()
{
    var fake = new FakeCapabilityClient { Sessions = [Session("a", "Game", 0.5), Session("b", "Chat", 0.4)] };
    var widget = Create(fake);
    await ActivateReady(widget);
    // Required session data can be ready before the independent device,
    // spatial and microphone observations that make up this focus graph.
    await WaitUntil(() =>
    {
        var ids = Nodes(Snapshot(widget, 1).Root).Select(node => node.Id).ToHashSet();
        return ids.Contains("audio.input.volume.slider") && ids.Contains("audio.devices.input.select") &&
            ids.Contains("audio.devices.output.select") && ids.Contains("audio.spatial.retry");
    });
    var snapshot = Snapshot(widget, 1);
    var sliders = Sliders(snapshot.Root).ToDictionary(node => node.Id, StringComparer.Ordinal);
    var game = SessionPrefix(snapshot.Root, "Game");
    var chat = SessionPrefix(snapshot.Root, "Chat");
    Assert.SequenceEqual(
        ["audio.master.volume.slider", "audio.input.volume.slider", $"{game}.volume.slider", $"{chat}.volume.slider"],
        sliders.Keys);
    Assert.Equal("audio.devices.output.select", sliders["audio.master.volume.slider"].Focus!.Down);
    Assert.Equal("audio.spatial.retry", Node(snapshot.Root, "audio.devices.output.select").Focus!.Down);
    Assert.Equal("audio.devices.input.select", Node(snapshot.Root, "audio.spatial.retry").Focus!.Down);
    Assert.Equal("audio.input.volume.slider", Node(snapshot.Root, "audio.devices.input.select").Focus!.Down);
    Assert.Equal("audio.devices.input.select", sliders["audio.input.volume.slider"].Focus!.Up);
    Assert.Equal($"{game}.volume.slider", sliders["audio.input.volume.slider"].Focus!.Down);
    Assert.Equal("audio.input.volume.slider", sliders[$"{game}.volume.slider"].Focus!.Up);
    Assert.Equal($"{chat}.volume.slider", sliders[$"{game}.volume.slider"].Focus!.Down);
    Assert.Equal($"{game}.volume.slider", sliders[$"{chat}.volume.slider"].Focus!.Up);
    Assert.True(sliders.Values.All(slider => slider.Focus?.Left is null && slider.Focus?.Right is null),
        "A slider leaked horizontal focus instead of owning Left/Right adjustment.");
    Assert.True(sliders.Values.All(slider => slider.ActionId is not null),
        "A slider does not expose its A-button mute activation.");
    Assert.Valid(snapshot);
    await Background(widget);
}

static async Task WholeListFocusRestoration()
{
    var sessions = Enumerable.Range(0, 12)
        .Select(index => Session($"session-{index}", $"Application {index:00}", 0.5))
        .ToArray();
    var fake = new FakeCapabilityClient { Sessions = sessions };
    var widget = Create(fake);
    await ActivateReady(widget);
    await WaitUntil(() => widget.Input is not null);
    var snapshot = widget.RenderSnapshot("audio.test", 20);
    var expected = new List<string>
    {
        "audio.master.volume.slider",
        "audio.devices.output.select",
        "audio.spatial.retry",
        "audio.devices.input.select",
        "audio.input.volume.slider",
    };
    expected.AddRange(sessions.Select(session =>
        $"{SessionPrefix(snapshot.Root, session.DisplayName)}.volume.slider"));

    Assert.Equal(1, Nodes(snapshot.Root).Count(node => node.Kind == ViewNodeKind.Scroll));
    Assert.Equal("audio.root", Nodes(snapshot.Root).Single(node =>
        node.Kind == ViewNodeKind.Scroll).Id);
    for (var index = 0; index < expected.Count; index++)
    {
        var control = Node(snapshot.Root, expected[index]);
        Assert.Equal(index == 0 ? null : expected[index - 1], control.Focus?.Up);
        Assert.Equal(index + 1 == expected.Count ? null : expected[index + 1], control.Focus?.Down);
    }

    var lastSession = expected[^1];
    Assert.True(!await Route(widget, snapshot, ControllerButton.B, lastSession),
        "B should remain host-owned while Audio remembers the focused row.");
    await Background(widget);
    await ActivateReady(widget);
    await WaitUntil(() => widget.Input is not null);
    var reopened = widget.RenderSnapshot("audio.test", 21);
    Assert.Equal(lastSession, reopened.InitialFocusId);

    Assert.True(!await Route(widget, reopened, ControllerButton.B, "audio.input.volume.slider"),
        "B should remain host-owned while Audio remembers the microphone row.");
    await Background(widget);
    await ActivateReady(widget);
    await WaitUntil(() => widget.Input is not null);
    Assert.Equal("audio.input.volume.slider", Snapshot(widget, 22).InitialFocusId);
    Assert.Valid(snapshot);
    Assert.Valid(reopened);
    await Background(widget);
}

static async Task ControllerRoutes()
{
    var fake = new FakeCapabilityClient { Sessions = [Session("a", "Game", 0.5), Session("b", "Chat", 0.4)] };
    var widget = Create(fake);
    await ActivateReady(widget);
    var snapshot = widget.RenderSnapshot("audio.test", 42);
    Assert.Equal(3, snapshot.QuickActions.Count);
    Assert.Equal(snapshot.Root.InputScopeId, snapshot.ActiveInputScopeId);
    Assert.True(!await Route(widget, snapshot, ControllerButton.B, "audio.master.volume.slider"),
        "The root mixer must leave B unhandled for the host tray exit.");
    var scope = snapshot.Root;
    Assert.Equal(0, scope.Shortcuts.Count);
    Assert.True(!await Route(widget, snapshot, ControllerButton.LeftBumper, "audio.master.volume.slider"),
        "LB retained the removed session-cycle shortcut.");
    Assert.True(!await Route(widget, snapshot, ControllerButton.RightBumper, "audio.master.volume.slider"),
        "RB retained the removed session-cycle shortcut.");
    Assert.True(!await Route(widget, snapshot, ControllerButton.LeftTrigger, "audio.master.volume.slider"),
        "LT retained the removed session-volume shortcut.");
    Assert.True(!await Route(widget, snapshot, ControllerButton.RightTrigger, "audio.master.volume.slider"),
        "RT retained the removed session-volume shortcut.");

    var chat = SessionPrefix(snapshot.Root, "Chat");
    Assert.True(await Route(widget, snapshot, ControllerButton.A, $"{chat}.volume.slider"),
        "A did not activate the focused Chat mute control.");
    await WaitUntil(() => fake.MuteRequests.Count == 1);
    Assert.Equal("b", fake.MuteRequests[0].SessionId);
    Assert.Equal(true, fake.MuteRequests[0].IsMuted);
    var current = widget.RenderSnapshot("audio.test", 43);
    var game = SessionPrefix(current.Root, "Game");
    Assert.True(await Route(widget, current, ControllerButton.DPadLeft, $"{game}.volume.slider", 0.45),
        "Left did not adjust the focused Game slider.");
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    Assert.Equal("a", fake.VolumeRequests[0].SessionId);
    Assert.Near(0.45D, fake.VolumeRequests[0].Volume);
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.451));
    await Task.Delay(30);
    Assert.Equal(1, fake.VolumeRequests.Count);

    var master = widget.RenderSnapshot("audio.test", 44);
    Assert.True(await Route(widget, master, ControllerButton.A, "audio.master.volume.slider"),
        "A did not activate the master slider mute action.");
    await WaitUntil(() => fake.OutputMuteRequests.Count == 1);
    Assert.Equal(true, fake.OutputMuteRequests[0].IsMuted);

    await Background(widget);
}

static async Task DashboardMasterActions()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Output = new WidgetAudioOutput(0.72, false),
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    var snapshot = widget.RenderSnapshot("audio.test", 45);
    Assert.SequenceEqual(
        [ControllerButton.LeftBumper, ControllerButton.X, ControllerButton.RightBumper],
        snapshot.QuickActions.Select(action => action.Button));
    Assert.SequenceEqual(
        ["output.volume.decrease", "output.mute.toggle", "output.volume.increase"],
        snapshot.QuickActions.Select(action => action.ActionId));
    Assert.Contains("72% to 67%", snapshot.QuickActions[0].Label);
    Assert.Contains("Mute master output at 72%", snapshot.QuickActions[1].Label);
    Assert.Contains("72% to 77%", snapshot.QuickActions[2].Label);
    Assert.Equal(new WidgetQuickActionCapability(
            WidgetAudioCapabilities.SetOutputVolume.CapabilityId,
            WidgetAudioCapabilities.SetOutputVolume.OperationId),
        snapshot.QuickActions[0].Capability);
    Assert.Equal(new WidgetQuickActionCapability(
            WidgetAudioCapabilities.SetOutputMuted.CapabilityId,
            WidgetAudioCapabilities.SetOutputMuted.OperationId),
        snapshot.QuickActions[1].Capability);
    Assert.True(!await DashboardRoute(widget, snapshot, ControllerButton.LeftBumper,
            inputSequence: 1, snapshotSequence: snapshot.Sequence - 1),
        "A stale dashboard snapshot changed master volume.");
    Assert.Equal(0, fake.OutputVolumeRequests.Count);

    Assert.True(await DashboardRoute(widget, snapshot, ControllerButton.LeftBumper, 2),
        "Dashboard LB was not accepted.");
    await WaitUntil(() => fake.OutputVolumeRequests.Count == 1);
    await widget.DrainCommandWorkersAsync();
    Assert.Near(0.67, fake.OutputVolumeRequests[0].Volume);
    var lowered = widget.RenderSnapshot("audio.test", 46);
    Assert.Contains("67% to 62%", lowered.QuickActions[0].Label);

    Assert.True(await DashboardRoute(widget, lowered, ControllerButton.X, 3),
        "Dashboard X was not accepted.");
    await WaitUntil(() => fake.OutputMuteRequests.Count == 1);
    await widget.DrainCommandWorkersAsync();
    Assert.Equal(true, fake.OutputMuteRequests[0].IsMuted);
    var muted = widget.RenderSnapshot("audio.test", 47);
    Assert.Contains("Unmute master output at 67%", muted.QuickActions[1].Label);

    await Background(widget);
    Assert.True(!await DashboardRoute(widget, muted, ControllerButton.RightBumper, 4),
        "A Background dashboard action was accepted.");
    Assert.Equal(1, fake.OutputVolumeRequests.Count);
}

static async Task DashboardVolumeCoalesces()
{
    var firstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Output = new WidgetAudioOutput(0.5, false),
    };
    fake.PlanOutputVolume(firstRequest.Task);
    fake.PlanOutputVolume();
    var widget = Create(fake);
    await ActivateReady(widget);
    var snapshot = widget.RenderSnapshot("audio.test", 50);

    Assert.True(await DashboardRoute(widget, snapshot, ControllerButton.RightBumper, 10),
        "The first dashboard volume press was not accepted.");
    Assert.True(await DashboardRoute(widget, snapshot, ControllerButton.RightBumper, 11),
        "The second dashboard volume press was not accepted.");
    Assert.True(await DashboardRoute(widget, snapshot, ControllerButton.RightBumper, 12),
        "The third dashboard volume press was not accepted.");
    await WaitUntil(() => fake.OutputVolumeRequests.Count == 1);
    await WaitUntil(() => VolumesNear(widget.Output!.Volume, 0.65));
    Assert.Near(0.55, fake.OutputVolumeRequests[0].Volume);
    Assert.Equal(1, fake.OutputVolumeRequests.Count);

    firstRequest.SetResult();
    await WaitUntil(() => fake.OutputVolumeRequests.Count == 2);
    await widget.DrainCommandWorkersAsync();
    Assert.Near(0.65, fake.OutputVolumeRequests[1].Volume);
    Assert.Near(0.65, widget.Output!.Volume);
    Assert.Contains("65%", Text(Snapshot(widget, 51).Root, "audio.status").Text!);
    await Background(widget);
}

static async Task DashboardFailureRollsBack()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Output = new WidgetAudioOutput(0.6, false),
    };
    fake.PlanOutputMute(failure: new WidgetCapabilityException(
        "permission_denied", "private provider details"));
    var widget = Create(fake);
    await ActivateReady(widget);
    var snapshot = widget.RenderSnapshot("audio.test", 60);

    Assert.True(await DashboardRoute(widget, snapshot, ControllerButton.X, 20),
        "The dashboard mute press was not accepted.");
    await WaitUntil(() => fake.OutputMuteRequests.Count == 1);
    await WaitUntil(() => Text(Snapshot(widget, 61).Root, "audio.status").Text!
        .Contains("permission denied", StringComparison.Ordinal));
    Assert.Equal(false, widget.Output!.IsMuted);
    var failed = widget.RenderSnapshot("audio.test", 62);
    Assert.Contains("Mute master output at 60%", failed.QuickActions[1].Label);
    Assert.True(!Text(failed.Root, "audio.status").Text!
            .Contains("private provider details", StringComparison.Ordinal),
        "Dashboard failure feedback leaked provider details.");
    await Background(widget);
}

static async Task OptimisticVolume()
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        ControlGate = gate.Task,
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    var before = Snapshot(widget, 0);
    var game = SessionPrefix(before.Root, "Game");
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.55));
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    var optimistic = Snapshot(widget, 1);
    Assert.Equal(0.55D, Node(optimistic.Root, $"{game}.volume.slider").Value);
    Assert.True(Node(optimistic.Root, $"{game}.row").StyleClasses.Contains("is-ready") &&
                !Node(optimistic.Root, $"{game}.row").StyleClasses.Contains("is-pending"),
        "Continuous volume pending state changed the whole application card.");
    Assert.True(Node(optimistic.Root, $"{game}.volume.slider").IsBusy is not true,
        "A pending volume blocked latest-wins slider input.");

    fake.Emit([Session("game", "Game", 0.5)]);
    await Task.Delay(30);
    Assert.Equal(0.55D, Node(Snapshot(widget, 2).Root, $"{game}.volume.slider").Value);
    gate.SetResult();
    await Task.Delay(30);
    Assert.Equal(0.55D, Node(Snapshot(widget, 3).Root, $"{game}.volume.slider").Value);
    fake.Emit([Session("game", "Game", 0.55)]);
    await widget.DrainCommandWorkersAsync().WaitAsync(TimeSpan.FromSeconds(2));
    var confirmed = Snapshot(widget, 4);
    Assert.Equal(0.55D, Node(confirmed.Root, $"{game}.volume.slider").Value);
    Assert.True(Node(confirmed.Root, $"{game}.row").StyleClasses.Contains("is-ready"),
        "Provider confirmation did not retain the non-flashing ready card state.");
    await Background(widget);
}

static async Task RapidVolumeCoalescing()
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5), Session("chat", "Chat", 0.4)],
        ControlGate = gate.Task,
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    var first = Snapshot(widget, 0);
    var game = SessionPrefix(first.Root, "Game");
    var chat = SessionPrefix(first.Root, "Chat");
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.55));
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.6));
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.65));
    await widget.OnActionAsync(new($"{chat}.mute", $"{chat}.volume.slider"));
    await WaitUntil(() => fake.MuteRequests.Count == 1);
    var pending = Snapshot(widget, 1);
    Assert.Equal(0.65D, Node(pending.Root, $"{game}.volume.slider").Value);
    Assert.True(Node(pending.Root, $"{chat}.volume.slider").IsBusy is not true,
        "Pending mute blocked independent volume adjustment.");
    Assert.Equal($"{chat}.volume.slider", Node(pending.Root, $"{chat}.volume.slider").Id);
    gate.SetResult();
    await WaitUntil(() => fake.VolumeRequests.Count == 2);
    Assert.Near(0.55, fake.VolumeRequests[0].Volume);
    Assert.Near(0.65, fake.VolumeRequests[1].Volume);
    Assert.True(!fake.VolumeRequests.Any(request => VolumesNear(request.Volume, 0.6)),
        "An intermediate slider repeat escaped latest-wins coalescing.");
    await Background(widget);
}

static async Task OlderFailurePreservesNewerTarget()
{
    var firstSessionVolume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var sessionVolumeFake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)] };
    sessionVolumeFake.PlanSessionVolume(firstSessionVolume.Task, new InvalidOperationException("old failure"));
    sessionVolumeFake.PlanSessionVolume();
    var sessionVolumeWidget = Create(sessionVolumeFake);
    await ActivateReady(sessionVolumeWidget);
    var game = SessionPrefix(Snapshot(sessionVolumeWidget, 0).Root, "Game");
    await sessionVolumeWidget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.55));
    await WaitUntil(() => sessionVolumeFake.VolumeRequests.Count == 1);
    await sessionVolumeWidget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.7));
    firstSessionVolume.SetResult();
    await WaitUntil(() => sessionVolumeFake.VolumeRequests.Count == 2);
    Assert.Near(0.7, sessionVolumeFake.VolumeRequests[1].Volume);
    Assert.Near(0.7, sessionVolumeWidget.Sessions.Single().Volume);
    Assert.True(!Text(Snapshot(sessionVolumeWidget, 1).Root, "audio.status").StyleClasses.Contains("is-error"),
        "An older session-volume failure surfaced after a newer target replaced it.");
    sessionVolumeFake.Emit([Session("game", "Game", 0.7)]);
    await Background(sessionVolumeWidget);

    var firstSessionMute = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var sessionMuteFake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)] };
    sessionMuteFake.PlanSessionMute(firstSessionMute.Task, new InvalidOperationException("old failure"));
    sessionMuteFake.PlanSessionMute();
    var sessionMuteWidget = Create(sessionMuteFake);
    await ActivateReady(sessionMuteWidget);
    game = SessionPrefix(Snapshot(sessionMuteWidget, 0).Root, "Game");
    await sessionMuteWidget.OnActionAsync(new($"{game}.mute", $"{game}.volume.slider"));
    await WaitUntil(() => sessionMuteFake.MuteRequests.Count == 1);
    await sessionMuteWidget.OnActionAsync(new($"{game}.mute", $"{game}.volume.slider"));
    firstSessionMute.SetResult();
    await WaitUntil(() => sessionMuteFake.MuteRequests.Count == 2);
    Assert.Equal(false, sessionMuteFake.MuteRequests[1].IsMuted);
    Assert.Equal(false, sessionMuteWidget.Sessions.Single().IsMuted);
    sessionMuteFake.Emit([Session("game", "Game", 0.5, muted: false)]);
    await Background(sessionMuteWidget);

    var firstOutputVolume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var outputVolumeFake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)] };
    outputVolumeFake.PlanOutputVolume(firstOutputVolume.Task, new InvalidOperationException("old failure"));
    outputVolumeFake.PlanOutputVolume();
    var outputVolumeWidget = Create(outputVolumeFake);
    await ActivateReady(outputVolumeWidget);
    await outputVolumeWidget.OnActionAsync(new("output.volume.set", "audio.master.volume.slider", RequestedValue: 0.65));
    await WaitUntil(() => outputVolumeFake.OutputVolumeRequests.Count == 1);
    await outputVolumeWidget.OnActionAsync(new("output.volume.set", "audio.master.volume.slider", RequestedValue: 0.8));
    firstOutputVolume.SetResult();
    await WaitUntil(() => outputVolumeFake.OutputVolumeRequests.Count == 2);
    Assert.Near(0.8, outputVolumeFake.OutputVolumeRequests[1].Volume);
    Assert.Near(0.8, outputVolumeWidget.Output!.Volume);
    outputVolumeFake.EmitOutput(new WidgetAudioOutput(0.8, false));
    await Background(outputVolumeWidget);

    var firstOutputMute = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var outputMuteFake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)] };
    outputMuteFake.PlanOutputMute(firstOutputMute.Task, new InvalidOperationException("old failure"));
    outputMuteFake.PlanOutputMute();
    var outputMuteWidget = Create(outputMuteFake);
    await ActivateReady(outputMuteWidget);
    await outputMuteWidget.OnActionAsync(new("output.mute.toggle", "audio.master.volume.slider"));
    await WaitUntil(() => outputMuteFake.OutputMuteRequests.Count == 1);
    await outputMuteWidget.OnActionAsync(new("output.mute.toggle", "audio.master.volume.slider"));
    firstOutputMute.SetResult();
    await WaitUntil(() => outputMuteFake.OutputMuteRequests.Count == 2);
    Assert.Equal(false, outputMuteFake.OutputMuteRequests[1].IsMuted);
    Assert.Equal(false, outputMuteWidget.Output!.IsMuted);
    outputMuteFake.EmitOutput(new WidgetAudioOutput(0.6, false));
    await Background(outputMuteWidget);
}

static async Task ConfirmationKeepsWorkerOwnership()
{
    var setterGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)] };
    fake.PlanSessionVolume(setterGate.Task);
    fake.PlanSessionVolume();
    var widget = Create(fake);
    await ActivateReady(widget);
    var game = SessionPrefix(Snapshot(widget, 0).Root, "Game");
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.55));
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    fake.Emit([Session("game", "Game", 0.55)]);
    await WaitUntil(() => VolumesNear(widget.Sessions.Single().Volume, 0.55));
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.7));
    await Task.Delay(80);
    Assert.Equal(1, fake.VolumeRequests.Count);
    setterGate.SetResult();
    await WaitUntil(() => fake.VolumeRequests.Count == 2);
    Assert.Near(0.7, fake.VolumeRequests[1].Volume);
    await Task.Delay(80);
    Assert.Equal(2, fake.VolumeRequests.Count);
    fake.Emit([Session("game", "Game", 0.7)]);
    await Background(widget);
}

static async Task VolumeDuringPendingMute()
{
    var muteGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)] };
    fake.PlanSessionMute(muteGate.Task);
    var widget = Create(fake);
    await ActivateReady(widget);
    var snapshot = widget.RenderSnapshot("audio.test", 70);
    var game = SessionPrefix(snapshot.Root, "Game");
    var sliderId = $"{game}.volume.slider";
    Assert.True(await Route(widget, snapshot, ControllerButton.A, sliderId),
        "Mute activation did not route through the focused slider.");
    await WaitUntil(() => fake.MuteRequests.Count == 1);
    var mutePending = widget.RenderSnapshot("audio.test", 71);
    Assert.True(Node(snapshot.Root, game + ".row").StyleClasses.SequenceEqual(Node(mutePending.Root, game + ".row").StyleClasses),
        "A pending mute changed the session row style.");
    Assert.True(Node(mutePending.Root, sliderId).IsBusy is not true,
        "Pending mute generically blocked the entire slider.");
    Assert.True(await Route(widget, mutePending, ControllerButton.DPadRight, sliderId, 0.55),
        "Volume input did not route while mute was pending.");
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    Assert.Near(0.55, fake.VolumeRequests.Single().Volume);
    Assert.Near(0.55, widget.Sessions.Single().Volume);
    muteGate.SetResult();
    fake.Emit([Session("game", "Game", 0.55, muted: true)]);
    await Background(widget);
}

static async Task MuteRetainsFocusTarget()
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5), Session("chat", "Chat", 0.4)],
        ControlGate = gate.Task,
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    var before = widget.RenderSnapshot("audio.test", 50);
    var chat = SessionPrefix(before.Root, "Chat");
    var focusId = $"{chat}.volume.slider";
    Assert.True(await Route(widget, before, ControllerButton.A, focusId),
        "A did not route through the session slider activation action.");
    await WaitUntil(() => fake.MuteRequests.Count == 1);
    var pending = Snapshot(widget, 51);
    var pendingTarget = Node(pending.Root, focusId);
    Assert.Equal(ViewNodeKind.Slider, pendingTarget.Kind);
    Assert.True(pendingTarget.IsBusy is not true,
        "Generic Busy blocked the slider while mute was pending.");
    Assert.True(pendingTarget.IsDisabled is not true,
        "Ordinary async mute work removed the focused row from navigation.");
    Assert.Equal(focusId, Sliders(pending.Root).Single(slider => slider.Id == focusId).Id);
    gate.SetResult();
    fake.Emit([Session("game", "Game", 0.5), Session("chat", "Chat", 0.4, muted: true)]);
    await WaitUntil(() => Node(Snapshot(widget, 52).Root, focusId).IsBusy is not true);
    var reconciled = Snapshot(widget, 53);
    Assert.Equal(focusId, Sliders(reconciled.Root).Single(slider => slider.Id == focusId).Id);
    Assert.Equal(WidgetGlyph.Muted, Node(reconciled.Root, $"{chat}.mute.icon").Glyph);
    Assert.Valid(reconciled);
    await Background(widget);
}

static async Task PostAckStaleEvent()
{
    var fake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)] };
    var widget = Create(fake);
    await ActivateReady(widget);
    var game = SessionPrefix(Snapshot(widget, 0).Root, "Game");
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.7));
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    await Task.Delay(30);
    fake.Emit([Session("game", "Game", 0.5)]);
    await Task.Delay(30);
    Assert.Near(0.7D, Node(Snapshot(widget, 1).Root, $"{game}.volume.slider").Value ?? -1);
    fake.Emit([Session("game", "Game", 0.7)]);
    await WaitUntil(() => VolumesNear(widget.Sessions.Single().Volume, 0.7));
    await Background(widget);
}

static async Task ExternalAuthoritativeUpdate()
{
    var fake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)] };
    var widget = Create(fake);
    await ActivateReady(widget);
    var game = SessionPrefix(Snapshot(widget, 0).Root, "Game");
    fake.Emit([Session("game", "Game", 0.82, muted: true)]);
    await WaitUntil(() => VolumesNear(widget.Sessions.Single().Volume, 0.82));
    var updated = Snapshot(widget, 1);
    Assert.Equal(0.82D, Node(updated.Root, $"{game}.volume.slider").Value);
    Assert.Equal(WidgetGlyph.Muted, Node(updated.Root, $"{game}.mute.icon").Glyph);
    await Background(widget);
}

static async Task OptimisticRollback()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        ControlException = new WidgetCapabilityException("permission_denied", "denied"),
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    var game = SessionPrefix(Snapshot(widget, 0).Root, "Game");
    await widget.OnActionAsync(new($"{game}.mute", $"{game}.mute"));
    await WaitUntil(() => fake.MuteRequests.Count == 1);
    await WaitUntil(() => widget.Sessions.Single().IsMuted == false);
    Assert.Equal(false, widget.Sessions.Single().IsMuted);
    Assert.Contains("permission denied", Text(Snapshot(widget, 1).Root, "audio.status").Text!);
    Assert.True(Text(Snapshot(widget, 2).Root, "audio.status").StyleClasses.Contains("is-error"),
        "Control denial did not expose error feedback.");

    fake.ControlException = new InvalidOperationException("provider details must not leak");
    await widget.OnActionAsync(new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.55));
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    await WaitUntil(() => VolumesNear(widget.Sessions.Single().Volume, 0.5));
    Assert.Equal(0.5D, widget.Sessions.Single().Volume);
    var status = Text(Snapshot(widget, 3).Root, "audio.status").Text!;
    Assert.Contains("previous value restored", status);
    Assert.True(!status.Contains("provider details", StringComparison.Ordinal),
        "Provider exception details leaked into the UI.");
    await Background(widget);
}

static async Task TimeoutRollbackIsAuthoritative()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Output = new WidgetAudioOutput(0.6, false),
    };
    fake.PlanOutputVolume(failure: new TimeoutException("private provider deadline"));
    var widget = Create(fake);
    await ActivateReady(widget);
    await widget.OnActionAsync(
        new("output.volume.set", "audio.master.volume.slider", RequestedValue: 0.85));
    await WaitUntil(() => fake.OutputVolumeRequests.Count == 1);
    await WaitUntil(() => VolumesNear(widget.Output!.Volume, 0.6));
    Assert.Near(0.6, widget.Output!.Volume);
    var status = Text(Snapshot(widget, 1).Root, "audio.status");
    Assert.True(status.StyleClasses.Contains("is-error"),
        "A timed-out output command did not expose bounded rollback feedback.");
    Assert.True(!status.Text!.Contains("private provider", StringComparison.Ordinal),
        "A timed-out output command leaked provider details.");
    await Background(widget);
}

static async Task MasterOutputControls()
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Output = new WidgetAudioOutput(0.6, false),
        ControlGate = gate.Task,
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    await widget.OnActionAsync(
        new("output.volume.set", "audio.master.volume.slider", RequestedValue: 0.65));
    await WaitUntil(() => fake.OutputVolumeRequests.Count == 1);
    Assert.Equal(0.65D, Node(Snapshot(widget, 1).Root, "audio.master.volume.slider").Value);
    Assert.True(Node(Snapshot(widget, 2).Root, "audio.master.volume.slider").IsBusy is not true,
        "Master volume pending state blocked rapid slider adjustment.");

    fake.EmitOutput(new WidgetAudioOutput(0.6, false));
    await Task.Delay(30);
    Assert.Equal(0.65D, Node(Snapshot(widget, 3).Root, "audio.master.volume.slider").Value);
    gate.SetResult();
    await Task.Delay(30);
    Assert.Equal(0.65D, Node(Snapshot(widget, 4).Root, "audio.master.volume.slider").Value);

    fake.ControlGate = null;
    fake.ControlException = new WidgetCapabilityException("permission_denied", "private");
    await widget.OnActionAsync(new("output.mute.toggle", "audio.master.volume.slider"));
    await WaitUntil(() => fake.OutputMuteRequests.Count == 1);
    await WaitUntil(() => widget.Output!.IsMuted == false);
    Assert.Equal(false, widget.Output!.IsMuted);
    Assert.Contains("permission denied", Text(Snapshot(widget, 5).Root, "audio.status").Text!);
    await Background(widget);
}

static async Task SpatialToastLifetime()
{
    var clock = new ManualTimerTimeProvider();
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Devices = [new("output", "Speakers", WidgetAudioDeviceDirection.Output, true)],
        Spatial = new("output", true, "off", "off", [new("off", "Off"), new("atmos", "Dolby Atmos")]),
        SpatialSetFailure = new WidgetCapabilityException("spatial_license_required", "private"),
    };
    var widget = WidgetTestHost.Attach(new AudioMixerWidget(clock), fake.BuildServices());
    bool HasToast() => Nodes(Snapshot(widget, 1).Root).Any(node => node.Id == "audio.spatial.toast");
    async Task FailSelection() =>
        await widget.OnActionAsync(new("spatial.set.output.atmos", "audio.spatial.select"));
    await ActivateReady(widget);
    await WaitUntil(() => Nodes(Snapshot(widget, 1).Root).Any(node => node.Id == "audio.spatial.select"));
    try
    {
        await FailSelection();
        var failed = Snapshot(widget, 2);
        Assert.True(!await Route(widget, failed, ControllerButton.B, "audio.spatial.select"),
            "An error toast must not consume the root B exit.");
        var toast = Node(failed.Root, "audio.spatial.toast");
        Assert.Equal(toast, failed.Root.Children.Last());
        Assert.True(toast.StyleClasses.Contains("wrail-toast--danger"), "Error must use the themed danger tone.");
        Assert.Equal(WidgetGlyph.Warning, Node(toast, "audio.spatial.toast.icon").Glyph);
        Assert.True(!Nodes(toast).Any(node => node.Kind is ViewNodeKind.Button or ViewNodeKind.Slider or ViewNodeKind.Select || node.InputScopeId is not null),
            "Toast must never take controller focus.");
        Assert.Equal("audio.spatial.select", failed.InitialFocusId);
        clock.Advance(TimeSpan.FromSeconds(4));
        fake.Emit([Session("game", "Game", 0.7)]);
        await WaitUntil(() => widget.Sessions[0].Volume == 0.7);
        Assert.True(HasToast(), "Provider update removed feedback early.");
        clock.Advance(TimeSpan.FromSeconds(1));
        await widget.SpatialToastExpiryTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(!HasToast(), "Snapshot update renewed the toast deadline.");
        Assert.Equal(failed.InitialFocusId, Snapshot(widget, 3).InitialFocusId);

        await FailSelection();
        clock.Advance(TimeSpan.FromSeconds(4));
        await FailSelection();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(HasToast(), "Old deadline removed replacement feedback.");
        clock.Advance(TimeSpan.FromSeconds(4));
        await widget.SpatialToastExpiryTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(!HasToast(), "Replacement feedback did not expire.");

        await FailSelection();
        fake.SpatialSetFailure = null;
        await widget.OnActionAsync(new("spatial.set.output.off", "audio.spatial.select"));
        Assert.True(!HasToast(), "Successful selection left an old error.");

        fake.SpatialSetFailure = new InvalidOperationException("private");
        await FailSelection();
        await Background(widget);
        clock.Advance(TimeSpan.FromSeconds(10));
        await widget.SpatialToastExpiryTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(!HasToast(), "Deactivated widget retained feedback.");
        await ActivateReady(widget);
        Assert.True(!HasToast(), "Reopening resurrected old feedback.");
    }
    finally { await Background(widget); }
}

static async Task SpatialSelectionFailures()
{
    var fake = new FakeCapabilityClient { Sessions = [Session("game", "Game", 0.5)],
        Devices = [new("output", "Speakers", WidgetAudioDeviceDirection.Output, true)],
        Spatial = new("output", true, "off", "off", [new("off", "Off"), new("sonic", "Windows Sonic"), new("atmos", "Dolby Atmos")]) };
    var widget = Create(fake);
    await ActivateReady(widget);
    await WaitUntil(() => Nodes(Snapshot(widget, 1).Root).Any(node => node.Id == "audio.spatial.select"));
    var initial = Snapshot(widget, 2);
    Assert.True(!Nodes(initial.Root).Any(node => node.Id is "audio.spatial.license.help" or "audio.devices.help"), "Static setup notes remain.");
    Assert.Equal("audio.spatial.select", Node(initial.Root, "audio.devices.output.select").Focus!.Down);
    foreach (var error in new Exception[] {
        new WidgetCapabilityException("spatial_license_required", "private-license-details"),
        new WidgetCapabilityException("spatial_access_denied", "private HRESULT"),
        new WidgetCapabilityException("spatial_timeout", "private timeout"),
        new InvalidOperationException("unexpected native private exception"),
    })
    {
        fake.SpatialSetFailure = error;
        await widget.OnActionAsync(new("spatial.set.output.atmos", "audio.spatial.select"));
        var failed = Snapshot(widget, 3);
        Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
        Assert.Equal("Off", Node(failed.Root, "audio.spatial.select").AccessibilityValue);
        Assert.True(Node(failed.Root, "audio.spatial.select").SelectOptions.All(option => !option.IsBusy), "Failure left spatial control busy.");
        Assert.True(!Nodes(failed.Root).Any(node => node.Text?.Contains("private", StringComparison.Ordinal) == true), "Private details leaked.");
        Assert.Valid(failed);
        await widget.OnActionAsync(new("output.volume.set", "audio.master.volume.slider", RequestedValue: 0.6));
        await widget.DrainCommandWorkersAsync();
        Assert.Equal(0.6, widget.Output!.Volume);
    }
    fake.SpatialSetFailure = null;
    await widget.OnActionAsync(new("spatial.set.output.sonic", "audio.spatial.select"));
    Assert.Equal("Windows Sonic", Node(Snapshot(widget, 4).Root, "audio.spatial.select").AccessibilityValue);
    // A provider/programming error during an optional read stays in that section.
    fake.SpatialReadFailure = new InvalidOperationException("malformed private response");
    await widget.OnActionAsync(new("spatial.retry", "audio.spatial.retry"));
    await WaitUntil(() => Nodes(Snapshot(widget, 5).Root).Any(node => node.Id == "audio.spatial.retry"));
    Assert.Equal("Check spatial sound", Node(Snapshot(widget, 5).Root, "audio.spatial.retry").Text);
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    fake.SpatialReadFailure = new WidgetCapabilityException("capability_revoked", "private");
    await widget.OnActionAsync(new("spatial.retry", "audio.spatial.retry"));
    await WaitUntil(() => Nodes(Snapshot(widget, 5).Root).Any(node =>
        node.Id == "audio.spatial.retry" && node.Text == "Review spatial access"));
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    fake.SpatialReadFailure = null;
    fake.Spatial = fake.Spatial! with { Formats = [new("bad id", "Bad")] };
    await widget.OnActionAsync(new("spatial.retry", "audio.spatial.retry"));
    await Task.Delay(30);
    Assert.Valid(Snapshot(widget, 6));
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    fake.Spatial = new("output", true, "off", "off", [new("off", "Off"), new("sonic", "Windows Sonic")]);
    await widget.OnActionAsync(new("spatial.retry", "audio.spatial.retry"));
    await WaitUntil(() => Nodes(Snapshot(widget, 7).Root).Any(node => node.Id == "audio.spatial.select"));
    Assert.Valid(Snapshot(widget, 8));
    await Background(widget);
}

static async Task DeviceSelection()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Devices = [new("out", "Speakers", WidgetAudioDeviceDirection.Output, true),
            new("headset", "Headphones", WidgetAudioDeviceDirection.Output, false),
            new("mic", "Microphone", WidgetAudioDeviceDirection.Input, true),
            new("usb", "USB microphone", WidgetAudioDeviceDirection.Input, false)],
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    fake.ControlGate = gate.Task;
    var switching = widget.OnActionAsync(new("device.output.headset", "audio.devices.output.select")).AsTask();
    await WaitUntil(() => fake.DeviceRequests.Count == 1);
    var busy = Snapshot(widget, 1);
    Assert.Equal("Speakers", Node(busy.Root, "audio.devices.output.select").AccessibilityValue);
    Assert.Equal("audio.devices.output.select", busy.InitialFocusId);
    Assert.True(Node(busy.Root, "audio.devices.output.select").SelectOptions.All(option => option.IsBusy), "Pending device options must reject another commit.");
    Assert.Valid(busy);
    gate.SetResult();
    await switching;
    var switched = Snapshot(widget, 2);
    Assert.Equal("Headphones", Node(switched.Root, "audio.devices.output.select").AccessibilityValue);
    Assert.Equal("audio.devices.output.select", switched.InitialFocusId);
    Assert.Equal("Microphone", Node(switched.Root, "audio.devices.input.select").AccessibilityValue);
    fake.ControlGate = null;
    fake.InputGetException = new WidgetCapabilityException("permission_denied", "private details");
    await widget.OnActionAsync(new("device.input.usb", "audio.devices.input.select"));
    Assert.Equal("USB microphone", Node(Snapshot(widget, 3).Root, "audio.devices.input.select").AccessibilityValue);
    Assert.Contains("Using USB microphone", Text(Snapshot(widget, 4).Root, "audio.status").Text!);
    fake.ControlException = new WidgetCapabilityException("permission_denied", "private details");
    await widget.OnActionAsync(new("device.output.out", "audio.devices.output.select"));
    var denied = Snapshot(widget, 5);
    Assert.Equal("Headphones", Node(denied.Root, "audio.devices.output.select").AccessibilityValue);
    Assert.Contains("widget permissions", Text(denied.Root, "audio.status").Text!);
    Assert.Valid(denied);
    fake.EmitDevices([new("out", "Speakers", WidgetAudioDeviceDirection.Output, true)]);
    await WaitUntil(() => widget.Devices.Count == 1);
    var removed = Snapshot(widget, 6);
    Assert.Equal("Speakers", Node(removed.Root, "audio.devices.output.select").AccessibilityValue);
    Assert.True(Node(removed.Root, "audio.devices.input.select").IsDisabled is true, "Disconnected microphone picker must be unavailable.");
    Assert.Valid(removed);
    await Background(widget);
}

static async Task DeviceAndInputControls()
{
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Devices =
        [
            new("safe-output", "Living room speakers", WidgetAudioDeviceDirection.Output, true),
            new("safe-input", "USB microphone", WidgetAudioDeviceDirection.Input, true),
        ],
        Input = new WidgetAudioInput(0.45, false),
        ControlGate = gate.Task,
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    // The core mixer publishes Ready before the independent optional reads settle.
    await WaitUntil(() => widget.Devices.Count == 2 && widget.Input is not null);
    var ready = Snapshot(widget, 0);
    Assert.Equal("Living room speakers", Node(ready.Root, "audio.devices.output.select").AccessibilityValue);
    Assert.Equal("USB microphone", Node(ready.Root, "audio.devices.input.select").AccessibilityValue);
    Assert.Equal("audio.devices.output.select",
        Node(ready.Root, "audio.master.volume.slider").Focus!.Down);
    var game = SessionPrefix(ready.Root, "Game");
    Assert.Equal($"{game}.volume.slider", Node(ready.Root, "audio.input.volume.slider").Focus!.Down);
    Assert.Equal("audio.input.volume.slider", Node(ready.Root, $"{game}.volume.slider").Focus!.Up);

    await widget.OnActionAsync(
        new("input.volume.set", "audio.input.volume.slider", RequestedValue: 0.6));
    await WaitUntil(() => fake.InputVolumeRequests.Count == 1);
    Assert.Near(0.6D, Node(Snapshot(widget, 1).Root, "audio.input.volume.slider").Value!.Value);
    fake.EmitInput(new WidgetAudioInput(0.45, false));
    await Task.Delay(30);
    Assert.Near(0.6D, widget.Input!.Volume);
    gate.SetResult();
    await Task.Delay(30);

    fake.ControlGate = null;
    await widget.OnActionAsync(new("input.mute.toggle", "audio.input.volume.slider"));
    await WaitUntil(() => fake.InputMuteRequests.Count == 1);
    Assert.Equal(true, widget.Input!.IsMuted);
    fake.EmitInput(new WidgetAudioInput(0.6, true));
    await WaitUntil(() => Node(Snapshot(widget, 2).Root, "audio.input.mute.icon").PackageIcon?.AssetId == "audio-mixer.microphone-off");

    fake.EmitDevices([
        new("safe-output", "Headphones", WidgetAudioDeviceDirection.Output, true),
        new("safe-input", "USB microphone", WidgetAudioDeviceDirection.Input, true),
    ]);
    await WaitUntil(() => Node(Snapshot(widget, 3).Root, "audio.devices.output.select").AccessibilityValue == "Headphones");
    Assert.Equal("audio.input.volume.slider", Node(Snapshot(widget, 4).Root,
        "audio.input.volume.slider").Id);
    await Background(widget);
}

static async Task OptionalStreamTerminationIsIsolated()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
        Devices =
        [
            new("safe-output", "Speakers", WidgetAudioDeviceDirection.Output, true),
            new("safe-input", "Microphone", WidgetAudioDeviceDirection.Input, true),
        ],
        Input = new WidgetAudioInput(0.5, false),
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    await WaitUntil(() => widget.Devices.Count == 2 && widget.Input is not null);

    fake.EndDevices(new WidgetCapabilityException(
        "capability_revoked", "Device permission was revoked."));
    await WaitUntil(() => widget.Devices.Count == 0);
    Assert.True(widget.Input is not null,
        "Device-list revocation incorrectly cleared independent microphone state.");
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    Assert.Equal("game", widget.Sessions.Single().SessionId);

    fake.EndInput();
    await WaitUntil(() => widget.Input is null);
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    Assert.Equal("game", widget.Sessions.Single().SessionId);
    Assert.Equal(2, fake.CanceledSubscriptions);

    // A non-capability stream failure is still consumed and reconciled rather
    // than becoming an unobserved task fault or terminating required audio.
    await Background(widget);
    await ActivateReady(widget);
    await WaitUntil(() => widget.Devices.Count == 2 && widget.Input is not null);
    fake.EndDevices(new WidgetCapabilityException(
        "permission_denied", "Device permission is denied."));
    await WaitUntil(() => widget.Devices.Count == 0);
    Assert.True(widget.Input is not null,
        "Device permission denial incorrectly cleared independent microphone state.");
    fake.EndInput(new InvalidOperationException("provider details must not leak"));
    await WaitUntil(() => widget.Input is null);
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    Assert.Equal("game", widget.Sessions.Single().SessionId);
    Assert.True(!Text(Snapshot(widget, 1).Root, "audio.status").Text!
            .Contains("provider details", StringComparison.Ordinal),
        "Unexpected auxiliary provider details leaked into widget status.");
    await Background(widget);
}

static async Task OptionalStartupFailureIsIsolated()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Working game audio", 0.55)],
        DeviceSubscriptionException = new IOException("private device transport detail"),
        InputGetException = new InvalidOperationException("private microphone provider detail"),
    };
    var widget = Create(fake);

    await ActivateReady(widget);
    var snapshot = Snapshot(widget, 1);
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    Assert.Equal("Working game audio", widget.Sessions.Single().DisplayName);
    Assert.Equal(0, widget.Devices.Count);
    Assert.True(widget.Input is null,
        "Optional microphone startup failure leaked a stale input control.");
    Assert.True(!Text(snapshot.Root, "audio.status").Text!.Contains(
            "unexpected", StringComparison.OrdinalIgnoreCase),
        "Optional enrichment failure replaced the working mixer with a whole-widget error.");
    Assert.True(!Nodes(snapshot.Root).Any(node =>
            node.Text?.Contains("private", StringComparison.OrdinalIgnoreCase) == true),
        "Optional provider details leaked into widget UI.");
    Assert.Valid(snapshot);
    await Background(widget);
}

static async Task OptionalPermissionRecoveryIsIndependent()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Working game", 0.55)],
        Output = new WidgetAudioOutput(0.72, false),
        Input = new WidgetAudioInput(0.4, false),
        DeviceSubscriptionException = new WidgetCapabilityException(
            "permission_denied", "private device permission detail"),
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    await WaitUntil(() => widget.DeviceState == AudioOptionalSectionState.PermissionDenied &&
                          widget.InputState == AudioOptionalSectionState.Healthy);

    var denied = Snapshot(widget, 1);
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    Assert.Equal(0.72D, Node(denied.Root, "audio.master.volume.slider").Value);
    Assert.Equal("Working game", widget.Sessions.Single().DisplayName);
    Assert.Equal("Review mixer access", Node(denied.Root, "audio.devices.retry").Text);
    Assert.Equal("audio.devices.retry",
        Node(denied.Root, "audio.master.volume.slider").Focus!.Down);
    Assert.Equal("audio.input.volume.slider",
        Node(denied.Root, "audio.devices.retry").Focus!.Down);
    Assert.True(!Nodes(denied.Root).Any(node =>
            node.Text?.Contains("private device", StringComparison.OrdinalIgnoreCase) == true),
        "Optional permission detail leaked into a healthy mixer.");

    fake.DeviceSubscriptionException = null;
    await widget.OnActionAsync(new("devices.retry", "audio.devices.retry"));
    await WaitUntil(() => widget.DeviceState == AudioOptionalSectionState.Healthy);
    var recovered = Snapshot(widget, 2);
    Assert.Equal("Speakers", Node(recovered.Root, "audio.devices.output.select").AccessibilityValue);
    Assert.Equal("audio.devices.output.select",
        Node(recovered.Root, "audio.master.volume.slider").Focus!.Down);
    Assert.Equal("game", widget.Sessions.Single().SessionId);
    Assert.Valid(recovered);
    await Background(widget);
}

static async Task OptionalRevocationPreservesSemanticFocus()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.55), Session("chat", "Chat", 0.35)],
        Input = new WidgetAudioInput(0.45, false),
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.Healthy);
    var ready = Snapshot(widget, 10);
    Assert.True(!await Route(widget, ready, ControllerButton.B, "audio.input.volume.slider"),
        "B should remain host-owned while the microphone focus target is remembered.");

    fake.EndInput(new WidgetCapabilityException(
        "capability_revoked", "private revoked capability detail"));
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.Revoked);
    var revoked = Snapshot(widget, 11);
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    Assert.Equal("audio.input.retry", revoked.InitialFocusId);
    Assert.Equal("Review mixer access", Node(revoked.Root, "audio.input.retry").Text);
    Assert.Equal("audio.devices.input.select",
        Node(revoked.Root, "audio.input.retry").Focus!.Up);
    Assert.True(Nodes(revoked.Root).Any(node => node.Id.EndsWith(".volume.slider") &&
                                               node.Id.StartsWith("audio.session.", StringComparison.Ordinal)),
        "Microphone revocation removed independent application controls.");
    Assert.True(!Nodes(revoked.Root).Any(node =>
            node.Text?.Contains("private revoked", StringComparison.OrdinalIgnoreCase) == true),
        "Revocation detail leaked into the section recovery state.");

    fake.Input = new WidgetAudioInput(0.62, true);
    await widget.OnActionAsync(new("input.retry", "audio.input.retry"));
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.Healthy &&
                          VolumesNear(widget.Input!.Volume, 0.62));
    var recovered = Snapshot(widget, 12);
    Assert.Equal("audio.input.volume.slider", recovered.InitialFocusId);
    Assert.Equal("audio-mixer.microphone-off", Node(recovered.Root, "audio.input.mute.icon").PackageIcon?.AssetId);
    Assert.Equal(2, widget.Sessions.Count);
    Assert.Valid(recovered);

    Assert.True(!await Route(widget, recovered, ControllerButton.B, "audio.input.volume.slider"),
        "B should remain host-owned while the recovered microphone is focused.");
    fake.EmitInput(null, isAvailable: true);
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.Empty);
    var empty = Snapshot(widget, 13);
    var game = SessionPrefix(empty.Root, "Game");
    Assert.Equal($"{game}.volume.slider", empty.InitialFocusId);
    Assert.Contains("No default microphone", Text(empty.Root, "audio.input.state.help").Text!);
    Assert.Equal(AudioMixerViewState.Ready, widget.ViewState);
    Assert.Valid(empty);
    await Background(widget);
}

static async Task OptionalAvailabilityChurnIsGenerationSafe()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("a", "Game", 0.3), Session("b", "Chat", 0.4)],
        Input = new WidgetAudioInput(0.5, false),
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.Healthy &&
                          widget.DeviceState == AudioOptionalSectionState.Healthy);
    var first = Snapshot(widget, 20);
    var chat = SessionPrefix(first.Root, "Chat");
    Assert.True(!await Route(widget, first, ControllerButton.B, $"{chat}.volume.slider"),
        "B should remain host-owned while session focus is remembered.");

    fake.EmitInput(null, isAvailable: false);
    fake.EmitDevices([], isAvailable: false);
    fake.Emit([Session("b", "Chat renamed", 0.44), Session("c", "Browser", 0.2)]);
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.Unavailable &&
                          widget.DeviceState == AudioOptionalSectionState.Unavailable &&
                          widget.Sessions.Count == 2 && widget.Sessions[0].SessionId == "b");
    var unavailable = Snapshot(widget, 21);
    Assert.Equal("b", widget.SelectedSessionId);
    Assert.Equal($"{chat}.volume.slider", unavailable.InitialFocusId);

    fake.Input = new WidgetAudioInput(0.65, false);
    await widget.OnActionAsync(new("input.retry", "audio.input.retry"));
    fake.EmitDevices([
        new("generation-2-output", "Headset", WidgetAudioDeviceDirection.Output, true),
        new("generation-2-input", "Headset microphone", WidgetAudioDeviceDirection.Input, true),
    ]);
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.Healthy &&
                          widget.DeviceState == AudioOptionalSectionState.Healthy);
    Assert.Equal("b", widget.SelectedSessionId);
    Assert.Equal($"{chat}.volume.slider", Snapshot(widget, 22).InitialFocusId);

    await Background(widget);
    fake.InputSubscriptionException = new WidgetCapabilityException(
        "permission_denied", "old generation denial");
    await ActivateReady(widget);
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.PermissionDenied);
    fake.InputSubscriptionException = null;
    fake.Input = new WidgetAudioInput(0.7, true);
    await widget.OnActionAsync(new("input.retry", "audio.input.retry"));
    await WaitUntil(() => widget.InputState == AudioOptionalSectionState.Healthy &&
                          VolumesNear(widget.Input!.Volume, 0.7));
    var final = Snapshot(widget, 23);
    Assert.Equal("b", widget.SelectedSessionId);
    Assert.Equal($"{chat}.volume.slider", final.InitialFocusId);
    Assert.True(!Nodes(final.Root).Any(node =>
            node.Text?.Contains("old generation", StringComparison.OrdinalIgnoreCase) == true),
        "A prior lifecycle generation leaked provider detail into the recovered view.");
    Assert.Valid(final);
    await Background(widget);
}

static async Task StableSelectionDuringChurn()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("a", "Game", 0.3), Session("b", "Chat", 0.4), Session("c", "Music", 0.5)],
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    var original = Snapshot(widget, 0);
    var stableB = SessionPrefix(original.Root, "Chat");
    await widget.OnActionAsync(new($"{stableB}.mute", $"{stableB}.mute"));
    Assert.Equal("b", widget.SelectedSessionId);

    fake.Emit([Session("c", "Music", 0.5), Session("b", "Chat renamed", 0.6), Session("d", "Browser", 0.2)]);
    await WaitUntil(() => widget.Sessions.First().SessionId == "c");
    Assert.Equal("b", widget.SelectedSessionId);
    var retained = Snapshot(widget, 1);
    Assert.Equal("Chat renamed", Text(retained.Root, $"{stableB}.name").Text);
    Assert.True(Nodes(retained.Root).Any(node => node.Id == $"{stableB}.volume.slider"),
        "The stable focus target changed after display-name/order churn.");
    Assert.Equal($"{stableB}.volume.slider", retained.InitialFocusId);

    fake.Emit([Session("c", "Music", 0.5), Session("d", "Browser", 0.2)]);
    await WaitUntil(() => widget.Sessions.Count == 2);
    Assert.Equal("d", widget.SelectedSessionId);
    var replacement = SessionPrefix(Snapshot(widget, 2).Root, "Browser");
    Assert.Equal($"{replacement}.volume.slider", Snapshot(widget, 3).InitialFocusId);
    await Background(widget);
}

static async Task ManySessionsRemainBounded()
{
    var sessions = Enumerable.Range(0, 128)
        .Select(index => Session(
            $"opaque/session:{index}:\u2603",
            index == 73 ? new string('W', 4_096) : $"Application {index:000}",
            (index % 21) / 20D,
            muted: index % 7 == 0,
            active: index % 3 == 0))
        .ToArray();
    var fake = new FakeCapabilityClient { Sessions = sessions };
    var widget = Create(fake);
    await ActivateReady(widget);
    var snapshot = Snapshot(widget, 1);
    var list = Node(snapshot.Root, "audio.sessions.list");
    Assert.Equal(128, list.Children.Count);
    Assert.Equal(128, Sliders(list).Count());
    Assert.Equal(128, Sliders(list).Select(node => node.Id).Distinct(StringComparer.Ordinal).Count());
    Assert.True(Nodes(list).All(node => node.Id.Length <= 128),
        "A long or unsafe provider identifier escaped into a protocol node ID.");
    Assert.True(Nodes(list).All(node => node.Id.All(ch =>
            char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.')),
        "An unsafe provider identifier escaped into a protocol node ID.");
    Assert.Valid(snapshot);

    var target = SessionPrefix(snapshot.Root, "Application 101");
    await widget.OnActionAsync(new($"{target}.volume.set", $"{target}.volume.slider", RequestedValue: 0));
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    Assert.Equal("opaque/session:101:☃", fake.VolumeRequests.Single().SessionId);
    await Background(widget);
}

static async Task CapabilityFailureStates()
{
    var cases = new[]
    {
        ("permission_denied", AudioMixerViewState.PermissionDenied, "Audio access is off"),
        ("capability_revoked", AudioMixerViewState.PermissionDenied, "Audio access is off"),
        ("lifecycle_denied", AudioMixerViewState.LifecycleDenied, "paused by lifecycle"),
        ("channel_closed", AudioMixerViewState.ChannelClosed, "disconnected"),
        ("platform_unavailable", AudioMixerViewState.ServiceUnavailable, "service unavailable"),
    };
    foreach (var (code, state, expectedTitle) in cases)
    {
        var fake = new FakeCapabilityClient
        {
            GetException = new WidgetCapabilityException(code, "private broker detail"),
        };
        var widget = Create(fake);
        await Activate(widget);
        await WaitUntil(() => widget.ViewState == state);
        var snapshot = Snapshot(widget, 1);
        Assert.Contains(expectedTitle, Text(snapshot.Root, "audio.state.title").Text!);
        if (code == "permission_denied" && Environment.GetEnvironmentVariable("WRAIL_PERMISSION_FIXTURES") is { Length: > 0 } fixtureOutput)
            File.WriteAllBytes(Path.Combine(fixtureOutput, "mixer.json"), SnapshotJson.Serialize(snapshot));
        if (state == AudioMixerViewState.PermissionDenied)
            Assert.Equal("Review mixer access", Node(snapshot.Root, "audio.retry").Text);
        Assert.True(!Nodes(snapshot.Root).Any(node =>
                node.Text?.Contains("private broker detail", StringComparison.Ordinal) == true),
            "Broker details leaked into a recovery state.");
        Assert.Valid(snapshot);
        await Background(widget);
    }
}

static async Task LiveProviderAvailability()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("game", "Game", 0.5)],
    };
    var widget = Create(fake);
    await ActivateReady(widget);

    fake.Emit([], isAvailable: false);
    await WaitUntil(() => widget.ViewState == AudioMixerViewState.ServiceUnavailable);
    Assert.Contains("service unavailable",
        Text(Snapshot(widget, 1).Root, "audio.state.title").Text!);

    fake.Emit([Session("game", "Game", 0.6)], isAvailable: true);
    fake.EmitOutput(new WidgetAudioOutput(0.6, false), isAvailable: true);
    await WaitUntil(() => widget.ViewState == AudioMixerViewState.Ready);
    var recovered = Snapshot(widget, 2);
    var game = SessionPrefix(recovered.Root, "Game");
    Assert.Equal(0.6D, Node(recovered.Root, $"{game}.volume.slider").Value);
    await Background(widget);
}

static async Task UnavailableService()
{
    var widget = new AudioMixerWidget();
    await Activate(widget);
    await WaitUntil(() => widget.ViewState == AudioMixerViewState.ServiceUnavailable);
    var snapshot = Snapshot(widget, 1);
    Assert.Contains("service unavailable", Text(snapshot.Root, "audio.state.title").Text!);
    Assert.Valid(snapshot);
    await Background(widget);
}

static async Task LifecycleAndNoPolling()
{
    var requiredGate = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("a", "Game", 0.5)],
        SessionsGetGate = requiredGate.Task,
    };
    var widget = Create(fake);
    await WidgetTestHost.InitializeAsync(widget);
    Assert.Equal(0, fake.GetCalls);
    Assert.Equal(0, fake.SubscriptionCount);

    var firstActivation = WidgetTestHost.SetLifecycleStateAsync(
        widget, WidgetLifecycleState.Visible).AsTask();
    await fake.SessionsGetStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
    Assert.True(!firstActivation.IsCompleted,
        "First activation completed before the required provider snapshot.");
    Assert.Equal(AudioMixerViewState.Loading, widget.ViewState);
    Assert.Valid(Snapshot(widget, 1));

    requiredGate.TrySetResult();
    await firstActivation.WaitAsync(TimeSpan.FromSeconds(2));
    await WaitUntil(() => widget.ViewState == AudioMixerViewState.Ready && fake.SubscriptionCount == 4);
    Assert.Equal(1, widget.ActivationCount);
    Assert.Equal(1, widget.FetchCount);
    Assert.Equal(1, fake.GetCalls);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    Assert.Valid(Snapshot(widget, 2));
    Assert.Valid(Snapshot(widget, 3));
    Assert.Equal(1, fake.GetCalls);
    Assert.Equal(4, fake.SubscriptionCount);

    await Background(widget);
    await WaitUntil(() => fake.CanceledSubscriptions == 4);
    Assert.Equal(1, fake.GetCalls);

    var failureGate = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var failureFake = new FakeCapabilityClient
    {
        SessionsGetGate = failureGate.Task,
        SessionsGetException = new WidgetCapabilityException(
            "permission_denied", "private provider detail"),
    };
    var failureWidget = Create(failureFake);
    await WidgetTestHost.InitializeAsync(failureWidget);
    var failedActivation = WidgetTestHost.SetLifecycleStateAsync(
        failureWidget, WidgetLifecycleState.Visible).AsTask();
    await failureFake.SessionsGetStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
    Assert.True(!failedActivation.IsCompleted,
        "First activation completed before the required typed failure.");
    Assert.Equal(AudioMixerViewState.Loading, failureWidget.ViewState);

    failureGate.TrySetResult();
    await failedActivation.WaitAsync(TimeSpan.FromSeconds(2));
    Assert.Equal(AudioMixerViewState.PermissionDenied, failureWidget.ViewState);
    Assert.Equal(1, failureWidget.ActivationCount);
    Assert.Equal(1, failureWidget.FetchCount);
    Assert.Equal(1, failureFake.GetCalls);
    await Background(failureWidget);
}

static async Task SubscriptionPrecedesSnapshot()
{
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("old", "Old snapshot", 0.2)],
    };
    fake.OnGet = () => fake.Emit([Session("new", "Gap event", 0.8, active: true)]);
    var widget = Create(fake);
    await Activate(widget);
    await WaitUntil(() => widget.ViewState == AudioMixerViewState.Ready &&
                          widget.SelectedSessionId == "new");
    Assert.Equal(4, fake.SubscriptionCount);
    Assert.Equal(1, fake.GetCalls);
    Assert.Equal("Gap event", widget.Sessions.Single().DisplayName);
    Assert.Equal(0.8D, widget.Sessions.Single().Volume);
    await Background(widget);
}

static async Task CancellationIsNotFailure()
{
    var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("a", "Game", 0.5)],
        ControlGate = never.Task,
    };
    var widget = Create(fake);
    await ActivateReady(widget);
    var game = SessionPrefix(Snapshot(widget, 0).Root, "Game");
    await widget.OnActionAsync(
        new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.55));
    await WaitUntil(() => fake.VolumeRequests.Count == 1);
    await Background(widget);
    await WaitUntil(() => VolumesNear(widget.Sessions.Single().Volume, 0.5));
    Assert.Equal(0.5D, widget.Sessions.Single().Volume);
    Assert.True(!Text(Snapshot(widget, 1).Root, "audio.status").StyleClasses.Contains("is-error"),
        "Normal lifecycle cancellation rendered as an error.");
}

static async Task CancellationIgnoringCompletionIsStale()
{
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var fake = new FakeCapabilityClient
    {
        Sessions = [Session("a", "Game", 0.5)],
    };
    fake.PlanSessionVolume(release.Task, ignoreCancellation: true);
    var widget = Create(fake);
    await ActivateReady(widget);
    var game = SessionPrefix(Snapshot(widget, 0).Root, "Game");
    await widget.OnActionAsync(
        new($"{game}.volume.set", $"{game}.volume.slider", RequestedValue: 0.8));
    await WaitUntil(() => fake.VolumeRequests.Count == 1);

    await Background(widget);
    Assert.Near(0.5, widget.Sessions.Single().Volume);
    release.TrySetResult();
    await widget.DrainCommandWorkersAsync().WaitAsync(TimeSpan.FromSeconds(2));
    Assert.Near(0.5, widget.Sessions.Single().Volume);
    Assert.True(!Text(Snapshot(widget, 1).Root, "audio.status").StyleClasses.Contains("is-error"),
        "A cancellation-ignoring late completion published an error after deactivation.");
}

static async Task ShippedAssetsValidate()
{
    var project = ProjectDirectory();
    var manifest = ManifestJson.Deserialize(await File.ReadAllBytesAsync(Path.Combine(project, "manifest.json")));
    var errors = WidgetManifestValidator.Validate(manifest);
    Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    var panels = manifest.Presentation!.DockPanels!;
    Assert.True(panels.Single(x => x.LayoutId == "mixer.levels").DefaultVisibility == DockPanelVisibility.Always &&
        panels.Single(x => x.LayoutId == "mixer.output").DefaultVisibility == DockPanelVisibility.Off,
        "Only the main mixer should have a dock shortcut by default.");
    var activity = panels[0] with { DefaultVisibility = DockPanelVisibility.DuringActivity };
    var invalid = manifest with { Presentation = manifest.Presentation with { DockPanels = [activity] } };
    Assert.True(WidgetManifestValidator.Validate(invalid).Count > 0, "A permanent panel cannot declare activity.");
    var valid = manifest with { Presentation = manifest.Presentation with { DockPanels = [activity with { Contextual = true }] } };
    Assert.True(WidgetManifestValidator.Validate(valid).Count == 0, "Contextual defaults should be valid.");
    Assert.SequenceEqual([
        "system.audio.sessions.read.v1",
        "system.audio.output.read.v1",
    ], manifest.Permissions);
    Assert.SequenceEqual([
        "system.audio.sessions.control.v1",
        "system.audio.output.control.v1",
        "system.audio.devices.read.v1",
        "system.audio.devices.control.v1",
        "system.audio.spatial.read.v1",
        "system.audio.spatial.control.v1",
        "system.audio.input.read.v1",
        "system.audio.input.control.v1",
    ], manifest.OptionalPermissions);
    var residency = WidgetResidencyPolicies.Resolve(manifest);
    Assert.Equal(WidgetResidencyMode.SuspendWhenHidden, residency.Mode);
    Assert.True(residency.IdleDuration is null, "Suspended Audio Mixer must not have an idle-unload timeout.");
    Assert.Equal(64, manifest.ResourceRequest.MemoryMb);
    Assert.SequenceEqual(["x64"], manifest.Architectures);
    var package = WrssPackageLoader.LoadFile(
        Path.Combine(project, "styles", "default.wrss"),
        Path.Combine(project, "styles"));
    var compiled = WrssThemeCompiler.Compile(package);
    Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
    AssertResponsiveLayoutBudget(compiled.Theme!);
    var style = await File.ReadAllTextAsync(Path.Combine(project, "styles", "default.wrss"));
    Assert.Contains("width: 100%", style);
    Assert.Contains(".audio-session-list", style);
    Assert.True(!style.Contains("max-height: 340px", StringComparison.Ordinal),
        "The application rows retained a second fixed-height scroll viewport.");
    Assert.Contains(".audio-volume-slider", style);
    Assert.Contains(".audio-mute-icon", style);
    Assert.Contains(".audio-device-card", style);
    Assert.True(!style.Contains(".audio-session-count", StringComparison.Ordinal),
        "Session cards still reserve a third line for ordinal app metadata.");
    Assert.True(!style.Contains(".audio-volume-action", StringComparison.Ordinal) &&
                !style.Contains(".audio-mute-action", StringComparison.Ordinal),
        "Legacy plus/minus or text-pill mute styles remain in the shipped theme.");
    Assert.True(!style.Contains("min-width: 440px", StringComparison.Ordinal),
        "The widget retained a desktop-only hard width floor.");

    var catalogPath = Path.Combine(project, "..", "..", "..", "eng", "widget-catalog.json");
    using var catalog = JsonDocument.Parse(await File.ReadAllBytesAsync(catalogPath));
    var bundled = catalog.RootElement.GetProperty("bundledWidgets").EnumerateArray().Single(item =>
        item.GetProperty("packageId").GetString() == manifest.Id);
    Assert.Equal("runtime/AudioMixer", bundled.GetProperty("packageRoot").GetString());
    Assert.Equal(0, bundled.GetProperty("quickActions").GetArrayLength());
    Assert.True(!bundled.TryGetProperty("workerExecutable", out _) &&
                !bundled.TryGetProperty("declaredCapabilities", out _) &&
                !bundled.TryGetProperty("residencyPolicy", out _),
        "Bundled runtime authority must be derived from manifest.json, not duplicated in shell metadata.");
}

static void AssertResponsiveLayoutBudget(WrssTheme theme)
{
    var root = Resolve(theme, "scroll", "audio.root", "audio-mixer-widget");
    var card = Resolve(theme, "stack", "audio.session.test.row", "audio-session-card");
    var controls = Resolve(theme, "row", "audio.session.test.controls", "audio-volume-control-row");
    var slider = Resolve(theme, "slider", "audio.session.test.volume.slider", "audio-volume-slider");
    var muteIcon = Resolve(theme, "icon", "audio.session.test.mute.icon", "audio-mute-icon");
    var value = Resolve(theme, "text", "audio.session.test.volume.value", "audio-volume-value");
    var list = Resolve(theme, "stack", "audio.sessions.list", "audio-session-list");
    var sessionState = Resolve(theme, "text", "audio.session.test.state", "audio-session-state");

    Assert.True(Pixels(slider.Get("height")!, 280) >= 44,
        "The slider focus target fell below the compact 44px controller budget.");
    Assert.Equal(28D, Pixels(muteIcon.Get("width")!, 280));
    Assert.Equal(28D, Pixels(muteIcon.Get("height")!, 280));
    Assert.True(Pixels(sessionState.Get("width")!, 280) >= 44,
        "The trailing session state can collapse into clipped character fragments.");
    Assert.Equal("100%", root.Get("width")!.Text);
    Assert.Equal("100%", card.Get("width")!.Text);
    Assert.Equal("100%", controls.Get("width")!.Text);
    Assert.Equal("100%", list.Get("width")!.Text);
    Assert.Equal("0px", slider.Get("min-width")!.Text);
    Assert.Equal("1", slider.Get("flex-grow")!.Text);

    foreach (var viewport in new[] { 280D, 320D, 520D, 572D, 650D, 1280D, 3840D })
    {
        var preferred = Pixels(root.Get("width")!, viewport);
        var rootWidth = Math.Min(viewport, Math.Clamp(
            preferred,
            Pixels(root.Get("min-width")!, viewport),
            root.Get("max-width") is { } maximum ? Pixels(maximum, viewport) : double.PositiveInfinity));
        var rootInner = rootWidth - HorizontalSpacing(root.Get("padding")!, viewport);
        var cardInner = rootInner - HorizontalSpacing(card.Get("padding")!, viewport);

        var controlMinimum =
            Pixels(muteIcon.Get("width")!, viewport) +
            Pixels(slider.Get("min-width")!, viewport) +
            Pixels(value.Get("width")!, viewport) +
            2 * Pixels(controls.Get("gap")!, viewport);
        Assert.True(controlMinimum <= cardInner,
            $"Audio controls need {controlMinimum}px but only {cardInner}px is available at {viewport}px.");

        Assert.Equal(viewport, rootWidth);
    }
}

static WrssResolvedStyle Resolve(WrssTheme theme, string role, string id, string styleClass) =>
    theme.Resolve(new WrssElement(role, id,
        new HashSet<string>([styleClass], StringComparer.Ordinal)));

static double Pixels(WrssComputedValue value, double viewport)
{
    var unit = value.Unit;
    var number = value.Number;
    if (unit is null)
    {
        unit = value.Text.EndsWith("px", StringComparison.Ordinal) ? "px" :
            value.Text.EndsWith("vw", StringComparison.Ordinal) ? "vw" :
            value.Text.EndsWith('%') ? "%" : null;
        if (unit is not null && double.TryParse(value.Text[..^unit.Length], out var parsed))
            number = parsed;
    }
    return unit switch
    {
        "px" => number ?? throw new InvalidOperationException("Length has no numeric value."),
        "vw" or "%" => (number ?? 0) * viewport / 100,
        _ => throw new InvalidOperationException($"Unsupported test length '{value.Text}'."),
    };
}

static double HorizontalSpacing(WrssComputedValue value, double viewport)
{
    var parts = value.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    static WrssComputedValue Part(string text)
    {
        var unit = text.EndsWith("px", StringComparison.Ordinal) ? "px" :
            text.EndsWith("vw", StringComparison.Ordinal) ? "vw" : null;
        if (unit is null || !double.TryParse(text[..^unit.Length], out var number))
            throw new InvalidOperationException($"Unsupported spacing '{text}'.");
        return new WrssComputedValue(WrssValueKind.Length, text, number, unit);
    }
    return parts.Length switch
    {
        1 => 2 * Pixels(Part(parts[0]), viewport),
        2 or 3 => 2 * Pixels(Part(parts[1]), viewport),
        4 => Pixels(Part(parts[1]), viewport) + Pixels(Part(parts[3]), viewport),
        _ => throw new InvalidOperationException($"Unsupported spacing list '{value.Text}'."),
    };
}

static async Task ExportRendererFixture(string outputPath, bool shared)
{
    WidgetAudioSession[] sessions = shared
        ? [Session("shared", "WidgetRail WebView", .72, active: true) with { IsSharedWebView = true },
            Session("one", "YouTube Music · Player", .36, active: true),
            Session("two", "Spotify · Player", .48, muted: true),
            Session("external", "msedgewebview2", .9)]
        : [Session("game", "Space Game", .72, active: true), Session("chat", "Voice Chat", .48)];
    var rows = sessions.Select(s => new AudioMixerSessionPresentation(s, AudioMixerSessionControlIds.For(s))).ToArray();
    var state = new AudioMixerPresentationState(
        AudioMixerViewState.Ready,
        rows,
        new WidgetAudioOutput(0.6, false),
        [
            new("output", "Speakers", WidgetAudioDeviceDirection.Output, true),
            new("input", "Microphone", WidgetAudioDeviceDirection.Input, true),
        ],
        new WidgetAudioInput(0.5, false),
        AudioOptionalSectionState.Healthy,
        AudioOptionalSectionState.Healthy,
        AudioMixerPreferredFocusTarget.MasterOutput,
        null,
        $"Master output · {sessions.Length} audio sessions · live updates",
        false);
    var snapshot = AudioMixerPresentation.Render(state)
        .CreateSnapshot("audio.renderer", 1);
    Assert.Valid(snapshot);
    var project = ProjectDirectory();
    var package = WrssPackageLoader.LoadFile(
        Path.Combine(project, "styles", "default.wrss"),
        Path.Combine(project, "styles"));
    var compiled = WrssThemeCompiler.Compile(package);
    Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
    var renderStyles = BridgeRenderStyleResolver.Resolve(snapshot, compiled.Theme);
    using var snapshotDocument = JsonDocument.Parse(SnapshotJson.Serialize(snapshot));
    var options = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    var payload = JsonSerializer.Serialize(new
    {
        snapshot = snapshotDocument.RootElement.Clone(),
        sessionSliders = shared ? rows.Select(r => r.Controls.VolumeSlider).ToArray() : null,
        renderStyles,
    }, options);
    var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
    await File.WriteAllTextAsync(outputPath, payload);
    Console.WriteLine($"Exported Audio Mixer renderer fixture to {outputPath}.");
}

static AudioMixerWidget Create(FakeCapabilityClient fake)
{
    return WidgetTestHost.Attach(new AudioMixerWidget(), fake.BuildServices());
}

static async Task Activate(AudioMixerWidget widget) =>
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);

static async Task ActivateReady(AudioMixerWidget widget)
{
    await Activate(widget);
    await WaitUntil(() => widget.ViewState == AudioMixerViewState.Ready);
}

static async Task Background(AudioMixerWidget widget) =>
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);

static async ValueTask<bool> Route(
    AudioMixerWidget widget,
    ViewSnapshot snapshot,
    ControllerButton button,
    string focusedElementId,
    double? requestedValue = null) =>
    await widget.OnControllerInputAsync(new ControllerInputEvent(
        button,
        ControllerEventPhase.Pressed,
        ControllerInputContext.OpenWidget,
        FocusedElementId: focusedElementId,
        Sequence: 7,
        ActiveInputScopeId: snapshot.ActiveInputScopeId,
        SnapshotSequence: snapshot.Sequence,
        RequestedValue: requestedValue));

static async ValueTask<bool> DashboardRoute(
    AudioMixerWidget widget,
    ViewSnapshot snapshot,
    ControllerButton button,
    long inputSequence,
    long? snapshotSequence = null) =>
    await widget.OnControllerInputAsync(new ControllerInputEvent(
        button,
        ControllerEventPhase.Pressed,
        ControllerInputContext.DashboardQuickAction,
        Sequence: inputSequence,
        SnapshotSequence: snapshotSequence ?? snapshot.Sequence));

static WidgetAudioSession Session(
    string id,
    string name,
    double volume,
    bool muted = false,
    bool active = false) => new(id, name, volume, muted, active);

static bool VolumesNear(double left, double right) => Math.Abs(left - right) <= 0.001;

static ViewSnapshot Snapshot(AudioMixerWidget widget, long sequence)
{
    var snapshot = widget.Render().CreateSnapshot("audio.test", sequence);
    Assert.Equal(snapshot.Root.InputScopeId, snapshot.ActiveInputScopeId);
    Assert.Equal("audio-mixer", snapshot.Root.InputScopeId);
    Assert.True(Nodes(snapshot.Root).Skip(1).All(node => node.InputScopeId is null),
        "Audio controls must share the root scope so unhandled B can return to the tray.");
    return snapshot;
}

static IEnumerable<ViewNode> Nodes(ViewNode node)
{
    yield return node;
    foreach (var child in node.Children)
    foreach (var descendant in Nodes(child))
        yield return descendant;
}

static IEnumerable<ViewNode> Buttons(ViewNode root) =>
    Nodes(root).Where(node => node.Kind == ViewNodeKind.Button);

static IEnumerable<ViewNode> Sliders(ViewNode root) =>
    Nodes(root).Where(node => node.Kind == ViewNodeKind.Slider);

static ViewNode Node(ViewNode root, string id) =>
    Nodes(root).Single(node => node.Id == id);

static ViewNode Text(ViewNode root, string id) =>
    Nodes(root).Single(node => node.Id == id && node.Kind == ViewNodeKind.Text);

static string SessionPrefix(ViewNode root, string displayName)
{
    var name = Nodes(root).Single(node =>
        node.Kind == ViewNodeKind.Text &&
        string.Equals(node.Text, displayName, StringComparison.Ordinal) &&
        node.Id.EndsWith(".name", StringComparison.Ordinal));
    return name.Id[..^".name".Length];
}

static async Task WaitUntil(Func<bool> condition, int timeoutMilliseconds = 2_000)
{
    var deadline = Environment.TickCount64 + timeoutMilliseconds;
    while (!condition())
    {
        if (Environment.TickCount64 >= deadline)
            throw new TimeoutException("Timed out waiting for asynchronous widget state.");
        await Task.Delay(10);
    }
}

static string ProjectDirectory()
{
    var current = new DirectoryInfo(AppContext.BaseDirectory);
    while (current is not null)
    {
        var candidate = Path.Combine(current.FullName, "src", "FirstPartyWidgets", "AudioMixerWidget");
        if (Directory.Exists(candidate)) return candidate;
        current = current.Parent;
    }
    throw new DirectoryNotFoundException("Could not locate AudioMixerWidget project directory.");
}

file sealed class FakeCapabilityClient
{
    private readonly object _gate = new();
    private readonly List<Channel<WidgetAudioSessionsChanged>> _subscribers = [];
    private readonly List<Channel<WidgetAudioOutputChanged>> _outputSubscribers = [];
    private readonly List<Channel<WidgetAudioDevicesChanged>> _deviceSubscribers = [];
    private readonly List<Channel<WidgetAudioInputChanged>> _inputSubscribers = [];
    private readonly Queue<ControlPlan> _sessionVolumePlans = [];
    private readonly Queue<ControlPlan> _sessionMutePlans = [];
    private readonly Queue<ControlPlan> _outputVolumePlans = [];
    private readonly Queue<ControlPlan> _outputMutePlans = [];
    private readonly Queue<ControlPlan> _inputVolumePlans = [];
    private readonly Queue<ControlPlan> _inputMutePlans = [];
    private int _getCalls;
    private int _subscriptionCount;
    private int _canceledSubscriptions;

    public bool IsAvailable => true;
    public IReadOnlyList<WidgetAudioSession> Sessions { get; set; } = [];
    public WidgetAudioOutput Output { get; set; } = new(0.6, false);
    public IReadOnlyList<WidgetAudioDevice> Devices { get; set; } =
    [
        new("device-output", "Speakers", WidgetAudioDeviceDirection.Output, true),
        new("device-input", "Microphone", WidgetAudioDeviceDirection.Input, true),
    ];
    public WidgetAudioInput Input { get; set; } = new(0.5, false);
    public Exception? GetException { get; set; }
    public Exception? SessionsGetException { get; set; }
    public Exception? DeviceGetException { get; set; }
    public Exception? InputGetException { get; set; }
    public Exception? DeviceSubscriptionException { get; set; }
    public Exception? InputSubscriptionException { get; set; }
    public Exception? ControlException { get; set; }
    public Task? ControlGate { get; set; }
    public Task? SessionsGetGate { get; set; }
    public TaskCompletionSource SessionsGetStarted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Action? OnGet { get; set; }
    public List<SetWidgetAudioSessionVolumeRequest> VolumeRequests { get; } = [];
    public List<SetWidgetAudioSessionMutedRequest> MuteRequests { get; } = [];
    public List<SetWidgetAudioOutputVolumeRequest> OutputVolumeRequests { get; } = [];
    public List<SetWidgetAudioOutputMutedRequest> OutputMuteRequests { get; } = [];
    public List<SetWidgetAudioInputVolumeRequest> InputVolumeRequests { get; } = [];
    public List<SetWidgetAudioInputMutedRequest> InputMuteRequests { get; } = [];
    public int GetCalls => Volatile.Read(ref _getCalls);
    public int SubscriptionCount => Volatile.Read(ref _subscriptionCount);
    public int CanceledSubscriptions => Volatile.Read(ref _canceledSubscriptions);

    public void PlanSessionVolume(
        Task? gate = null,
        Exception? failure = null,
        bool ignoreCancellation = false)
    {
        lock (_gate) _sessionVolumePlans.Enqueue(
            new ControlPlan(gate, failure, ignoreCancellation));
    }

    public void PlanSessionMute(Task? gate = null, Exception? failure = null)
    {
        lock (_gate) _sessionMutePlans.Enqueue(new ControlPlan(gate, failure));
    }

    public void PlanOutputVolume(Task? gate = null, Exception? failure = null)
    {
        lock (_gate) _outputVolumePlans.Enqueue(new ControlPlan(gate, failure));
    }

    public void PlanOutputMute(Task? gate = null, Exception? failure = null)
    {
        lock (_gate) _outputMutePlans.Enqueue(new ControlPlan(gate, failure));
    }

    public void PlanInputVolume(Task? gate = null, Exception? failure = null)
    {
        lock (_gate) _inputVolumePlans.Enqueue(new ControlPlan(gate, failure));
    }

    public void PlanInputMute(Task? gate = null, Exception? failure = null)
    {
        lock (_gate) _inputMutePlans.Enqueue(new ControlPlan(gate, failure));
    }

    public WidgetTestPrivateState PrivateState { get; set; } = new();
    public bool CheckPermissionGrants { get; set; }
    public HashSet<string> GrantedPermissions { get; } = new(StringComparer.Ordinal);
    public List<string[]> PermissionRequests { get; } = [];
    public WidgetHostServices BuildServices() => new WidgetTestHostServicesBuilder()
        .WithPrivateState(PrivateState)
        .WithHandler(WidgetPermissionCapabilities.Check, (query, _) => ValueTask.FromResult(new WidgetPermissionStatuses(
            query.CapabilityIds.Select(id => new WidgetPermissionStatus(id, !CheckPermissionGrants || GrantedPermissions.Contains(id)
                ? WidgetPermissionState.Granted : WidgetPermissionState.NotDecided)).ToArray())))
        .WithHandler(WidgetPermissionCapabilities.Request, (query, _) =>
        {
            GrantedPermissions.UnionWith(query.CapabilityIds);
            PermissionRequests.Add(query.CapabilityIds.ToArray());
            return ValueTask.FromResult(new WidgetPermissionRequestState(WidgetPermissionOutcome.Granted));
        })
        .WithHandler(WidgetAudioCapabilities.GetSpatial, (request, token) =>
        {
            if (SpatialReadFailure is not null) throw SpatialReadFailure;
            return ValueTask.FromResult(Spatial ?? throw new WidgetCapabilityException("spatial_unavailable", "No fixture"));
        })
        .WithHandler(WidgetAudioCapabilities.SetSpatialFormat, (request, token) =>
        {
            if (SpatialSetFailure is not null) throw SpatialSetFailure;
            Spatial = Spatial! with { SelectedFormatId = request.FormatId, ActiveFormatId = request.FormatId };
            return ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));
        })
        .WithEventStream(WidgetAudioCapabilities.SpatialChanged, OpenSpatialStream)
        .WithHandler(WidgetAudioCapabilities.SetDefaultOutputDevice,
            (request, cancellationToken) => InvokeAsync(WidgetAudioCapabilities.SetDefaultOutputDevice, request, cancellationToken))
        .WithHandler(WidgetAudioCapabilities.SetDefaultInputDevice,
            (request, cancellationToken) => InvokeAsync(WidgetAudioCapabilities.SetDefaultInputDevice, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.GetSessions,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.GetSessions, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.GetOutput,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.GetOutput, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.SetSessionVolume,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.SetSessionVolume, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.SetSessionMuted,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.SetSessionMuted, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.SetOutputVolume,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.SetOutputVolume, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.SetOutputMuted,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.SetOutputMuted, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.GetDevices,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.GetDevices, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.GetInput,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.GetInput, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.SetInputVolume,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.SetInputVolume, request, cancellationToken))
        .WithHandler(
            WidgetAudioCapabilities.SetInputMuted,
            (request, cancellationToken) => InvokeAsync(
                WidgetAudioCapabilities.SetInputMuted, request, cancellationToken))
        .WithEventStream(
            WidgetAudioCapabilities.SessionsChanged,
            OpenEventStream)
        .WithEventStream(
            WidgetAudioCapabilities.OutputChanged,
            OpenOutputEventStream)
        .WithEventStream(
            WidgetAudioCapabilities.DevicesChanged,
            OpenDeviceEventStream)
        .WithEventStream(
            WidgetAudioCapabilities.InputChanged,
            OpenInputEventStream)
        .Build();

    public WidgetAudioSpatial? Spatial { get; set; }
    public Exception? SpatialReadFailure { get; set; }
    public Exception? SpatialSetFailure { get; set; }
    private IAsyncEnumerable<WidgetAudioSpatialChanged> OpenSpatialStream(CancellationToken cancellationToken)
    {
        if (Spatial is null) throw new WidgetCapabilityException("permission_denied", "spatial disabled in fixture");
        return Channel.CreateUnbounded<WidgetAudioSpatialChanged>().Reader.ReadAllAsync(cancellationToken);
    }

    public List<string> DeviceRequests { get; } = [];

    public async ValueTask<TResponse> InvokeAsync<TRequest, TResponse>(
        WidgetCapabilityOperation<TRequest, TResponse> operation,
        TRequest request,
        CancellationToken cancellationToken = default)
    {
        if (operation.OperationId == WidgetAudioCapabilities.GetSessions.OperationId)
        {
            Interlocked.Increment(ref _getCalls);
            if (GetException is not null) throw GetException;
            var snapshot = Sessions.ToArray();
            SessionsGetStarted.TrySetResult();
            if (SessionsGetGate is not null)
                await SessionsGetGate.WaitAsync(cancellationToken);
            if (SessionsGetException is not null) throw SessionsGetException;
            OnGet?.Invoke();
            return (TResponse)(object)snapshot;
        }
        if (operation.OperationId == WidgetAudioCapabilities.GetOutput.OperationId)
        {
            if (GetException is not null) throw GetException;
            return (TResponse)(object)Output;
        }
        if (operation.OperationId == WidgetAudioCapabilities.GetDevices.OperationId)
        {
            if (DeviceGetException is not null) throw DeviceGetException;
            return (TResponse)(object)Devices.ToArray();
        }
        if (operation.OperationId == WidgetAudioCapabilities.SetDefaultOutputDevice.OperationId ||
            operation.OperationId == WidgetAudioCapabilities.SetDefaultInputDevice.OperationId)
        {
            var id = ((SetDefaultWidgetAudioDeviceRequest)(object)request!).DeviceId;
            DeviceRequests.Add(id);
            if (ControlGate is not null) await ControlGate.WaitAsync(cancellationToken);
            if (ControlException is not null) throw ControlException;
            var direction = operation.OperationId == WidgetAudioCapabilities.SetDefaultOutputDevice.OperationId
                ? WidgetAudioDeviceDirection.Output : WidgetAudioDeviceDirection.Input;
            if (!Devices.Any(device => device.DeviceId == id && device.Direction == direction))
                throw new WidgetCapabilityException("resource_not_found", "private native id");
            EmitDevices(Devices.Select(device => device.Direction == direction
                ? device with { IsDefault = device.DeviceId == id } : device).ToArray());
            return (TResponse)(object)new WidgetCapabilityAcknowledgement(true);
        }
        if (operation.OperationId == WidgetAudioCapabilities.GetInput.OperationId)
        {
            if (InputGetException is not null) throw InputGetException;
            return (TResponse)(object)Input;
        }
        if (operation.OperationId == WidgetAudioCapabilities.SetSessionVolume.OperationId)
        {
            ControlPlan plan;
            lock (_gate)
            {
                VolumeRequests.Add((SetWidgetAudioSessionVolumeRequest)(object)request!);
                plan = NextPlan(_sessionVolumePlans);
            }
            if (plan.Gate is not null)
            {
                if (plan.IgnoreCancellation) await plan.Gate;
                else await plan.Gate.WaitAsync(cancellationToken);
            }
            if (plan.Failure is not null) throw plan.Failure;
            return (TResponse)(object)new WidgetCapabilityAcknowledgement(true);
        }
        if (operation.OperationId == WidgetAudioCapabilities.SetSessionMuted.OperationId)
        {
            ControlPlan plan;
            lock (_gate)
            {
                MuteRequests.Add((SetWidgetAudioSessionMutedRequest)(object)request!);
                plan = NextPlan(_sessionMutePlans);
            }
            if (plan.Gate is not null) await plan.Gate.WaitAsync(cancellationToken);
            if (plan.Failure is not null) throw plan.Failure;
            return (TResponse)(object)new WidgetCapabilityAcknowledgement(true);
        }
        if (operation.OperationId == WidgetAudioCapabilities.SetOutputVolume.OperationId)
        {
            var control = (SetWidgetAudioOutputVolumeRequest)(object)request!;
            ControlPlan plan;
            lock (_gate)
            {
                OutputVolumeRequests.Add(control);
                plan = NextPlan(_outputVolumePlans);
            }
            if (plan.Gate is not null) await plan.Gate.WaitAsync(cancellationToken);
            if (plan.Failure is not null) throw plan.Failure;
            Output = Output with { Volume = control.Volume };
            return (TResponse)(object)new WidgetCapabilityAcknowledgement(true);
        }
        if (operation.OperationId == WidgetAudioCapabilities.SetOutputMuted.OperationId)
        {
            var control = (SetWidgetAudioOutputMutedRequest)(object)request!;
            ControlPlan plan;
            lock (_gate)
            {
                OutputMuteRequests.Add(control);
                plan = NextPlan(_outputMutePlans);
            }
            if (plan.Gate is not null) await plan.Gate.WaitAsync(cancellationToken);
            if (plan.Failure is not null) throw plan.Failure;
            Output = Output with { IsMuted = control.IsMuted };
            return (TResponse)(object)new WidgetCapabilityAcknowledgement(true);
        }
        if (operation.OperationId == WidgetAudioCapabilities.SetInputVolume.OperationId)
        {
            var control = (SetWidgetAudioInputVolumeRequest)(object)request!;
            ControlPlan plan;
            lock (_gate)
            {
                InputVolumeRequests.Add(control);
                plan = NextPlan(_inputVolumePlans);
            }
            if (plan.Gate is not null) await plan.Gate.WaitAsync(cancellationToken);
            if (plan.Failure is not null) throw plan.Failure;
            Input = Input with { Volume = control.Volume };
            return (TResponse)(object)new WidgetCapabilityAcknowledgement(true);
        }
        if (operation.OperationId == WidgetAudioCapabilities.SetInputMuted.OperationId)
        {
            var control = (SetWidgetAudioInputMutedRequest)(object)request!;
            ControlPlan plan;
            lock (_gate)
            {
                InputMuteRequests.Add(control);
                plan = NextPlan(_inputMutePlans);
            }
            if (plan.Gate is not null) await plan.Gate.WaitAsync(cancellationToken);
            if (plan.Failure is not null) throw plan.Failure;
            Input = Input with { IsMuted = control.IsMuted };
            return (TResponse)(object)new WidgetCapabilityAcknowledgement(true);
        }
        throw new WidgetCapabilityException("unsupported_operation", operation.OperationId);
    }

    private ControlPlan NextPlan(Queue<ControlPlan> plans) =>
        plans.Count == 0 ? new ControlPlan(ControlGate, ControlException) : plans.Dequeue();

    private IAsyncEnumerable<WidgetAudioSessionsChanged> OpenEventStream(
        CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<WidgetAudioSessionsChanged>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        lock (_gate) _subscribers.Add(channel);
        Interlocked.Increment(ref _subscriptionCount);
        return ReadEvents(channel, cancellationToken);
    }

    private IAsyncEnumerable<WidgetAudioOutputChanged> OpenOutputEventStream(
        CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<WidgetAudioOutputChanged>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        lock (_gate) _outputSubscribers.Add(channel);
        Interlocked.Increment(ref _subscriptionCount);
        return ReadOutputEvents(channel, cancellationToken);
    }

    private IAsyncEnumerable<WidgetAudioDevicesChanged> OpenDeviceEventStream(
        CancellationToken cancellationToken)
    {
        if (DeviceSubscriptionException is not null) throw DeviceSubscriptionException;
        var channel = Channel.CreateBounded<WidgetAudioDevicesChanged>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        lock (_gate) _deviceSubscribers.Add(channel);
        Interlocked.Increment(ref _subscriptionCount);
        return ReadDeviceEvents(channel, cancellationToken);
    }

    private IAsyncEnumerable<WidgetAudioInputChanged> OpenInputEventStream(
        CancellationToken cancellationToken)
    {
        if (InputSubscriptionException is not null) throw InputSubscriptionException;
        var channel = Channel.CreateBounded<WidgetAudioInputChanged>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        lock (_gate) _inputSubscribers.Add(channel);
        Interlocked.Increment(ref _subscriptionCount);
        return ReadInputEvents(channel, cancellationToken);
    }

    private async IAsyncEnumerable<WidgetAudioSessionsChanged> ReadEvents(
        Channel<WidgetAudioSessionsChanged> channel,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
                yield return item;
        }
        finally
        {
            lock (_gate) _subscribers.Remove(channel);
            Interlocked.Increment(ref _canceledSubscriptions);
        }
    }

    private async IAsyncEnumerable<WidgetAudioOutputChanged> ReadOutputEvents(
        Channel<WidgetAudioOutputChanged> channel,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
                yield return item;
        }
        finally
        {
            lock (_gate) _outputSubscribers.Remove(channel);
            Interlocked.Increment(ref _canceledSubscriptions);
        }
    }

    private async IAsyncEnumerable<WidgetAudioDevicesChanged> ReadDeviceEvents(
        Channel<WidgetAudioDevicesChanged> channel,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
                yield return item;
        }
        finally
        {
            lock (_gate) _deviceSubscribers.Remove(channel);
            Interlocked.Increment(ref _canceledSubscriptions);
        }
    }

    private async IAsyncEnumerable<WidgetAudioInputChanged> ReadInputEvents(
        Channel<WidgetAudioInputChanged> channel,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
                yield return item;
        }
        finally
        {
            lock (_gate) _inputSubscribers.Remove(channel);
            Interlocked.Increment(ref _canceledSubscriptions);
        }
    }

    public void Emit(IReadOnlyList<WidgetAudioSession> sessions, bool isAvailable = true)
    {
        Sessions = sessions;
        Channel<WidgetAudioSessionsChanged>[] subscribers;
        lock (_gate) subscribers = _subscribers.ToArray();
        foreach (var subscriber in subscribers)
            subscriber.Writer.TryWrite(new WidgetAudioSessionsChanged(sessions, isAvailable));
    }

    public void EmitOutput(WidgetAudioOutput? output, bool isAvailable = true)
    {
        if (output is not null) Output = output;
        Channel<WidgetAudioOutputChanged>[] subscribers;
        lock (_gate) subscribers = _outputSubscribers.ToArray();
        foreach (var subscriber in subscribers)
            subscriber.Writer.TryWrite(new WidgetAudioOutputChanged(output, isAvailable));
    }

    public void EmitDevices(IReadOnlyList<WidgetAudioDevice> devices, bool isAvailable = true)
    {
        Devices = devices;
        Channel<WidgetAudioDevicesChanged>[] subscribers;
        lock (_gate) subscribers = _deviceSubscribers.ToArray();
        foreach (var subscriber in subscribers)
            subscriber.Writer.TryWrite(new WidgetAudioDevicesChanged(devices, isAvailable));
    }

    public void EmitInput(WidgetAudioInput? input, bool isAvailable = true)
    {
        if (input is not null) Input = input;
        Channel<WidgetAudioInputChanged>[] subscribers;
        lock (_gate) subscribers = _inputSubscribers.ToArray();
        foreach (var subscriber in subscribers)
            subscriber.Writer.TryWrite(new WidgetAudioInputChanged(input, isAvailable));
    }

    public void EndDevices(Exception? error = null)
    {
        Channel<WidgetAudioDevicesChanged>[] subscribers;
        lock (_gate) subscribers = _deviceSubscribers.ToArray();
        foreach (var subscriber in subscribers) subscriber.Writer.TryComplete(error);
    }

    public void EndInput(Exception? error = null)
    {
        Channel<WidgetAudioInputChanged>[] subscribers;
        lock (_gate) subscribers = _inputSubscribers.ToArray();
        foreach (var subscriber in subscribers) subscriber.Writer.TryComplete(error);
    }
}

file sealed record ControlPlan(
    Task? Gate,
    Exception? Failure,
    bool IgnoreCancellation = false);

internal static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    public static void Contains(string expected, string actual)
    {
        if (!actual.Contains(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected '{actual}' to contain '{expected}'.");
    }

    public static void Near(double expected, double actual, double tolerance = 0.000001)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException(
                $"Expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}].");
    }

    public static async Task ThrowsCanceled(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        throw new InvalidOperationException("Expected an OperationCanceledException.");
    }

    public static void Valid(ViewSnapshot snapshot)
    {
        var errors = ViewSnapshotValidator.Validate(snapshot);
        if (errors.Count != 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
    }
}
