using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.WidgetPresentationSession.Tests;

[TestClass]
public sealed class DisplayedOrdinaryInputTests
{
    [TestMethod]
    public async Task MalformedInputIsNotReportedAsRecoverableSnapshotRetirement()
    {
        await Run(_ => Task.CompletedTask, async (session, displayed) =>
        {
            foreach (var input in new[] { Input with { Sequence = -1 }, Input with { Button = (ControllerButton)999 },
                         Input with { RequestedValue = double.NaN }, Input with { Origin = (ControllerInputOrigin)999 } })
                await Assert.ThrowsAsync<BridgeProtocolException>(() => session.SendControllerInputAsync(displayed, input));
            foreach (var action in new[] { Action with { Sequence = -1 }, Action with { RequestedValue = double.PositiveInfinity },
                         Action with { Phase = (ControllerEventPhase)999 }, Action with { CommittedText = "invalid\ntext" } })
                await Assert.ThrowsAsync<BridgeProtocolException>(() => session.SendActionAsync(displayed, action));
            await Assert.ThrowsAsync<BridgeProtocolException>(() => session.SendDashboardInputAsync(displayed,
                Input with { Context = ControllerInputContext.DashboardQuickAction, Sequence = -1 }));
        });
    }

    [TestMethod]
    [DataRow(false)][DataRow(true)]
    public async Task DashboardBindingAllowsCosmeticPublicationButRejectsChangedCommand(bool changed)
    {
        var quick = new WidgetQuickAction(ControllerButton.X, "play", "Play");
        var initial = Snapshot(1) with { QuickActions = [quick] };
        await Run(async channel =>
        {
            var refresh = await Read(channel);
            await ReplySnapshot(channel, refresh.RequestId, Snapshot(2) with
                { QuickActions = [quick with { Label = "New label", ActionId = changed ? "different" : "play" }] });
            if (changed) return;
            var request = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.ControllerInput, request.Type);
            Assert.AreEqual(1L, request.Payload.GetProperty("input").GetProperty("snapshotSequence").GetInt64());
            await Reply(channel, request.RequestId, BridgeMessageTypes.ControllerInputResult, new { handled = true });
        }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            var input = Input with { Button = ControllerButton.X, Context = ControllerInputContext.DashboardQuickAction, FocusedElementId = null };
            if (changed) await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendDashboardInputAsync(displayed, input));
            else Assert.IsTrue(await session.SendDashboardInputAsync(displayed, input));
        }, initial);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OnlyTheMatchingTrayInvocationClearsProgress(bool pendingWorker)
    {
        var command = WidgetQuickAction.ForTray("Save", new TrayActionOffer("save", "current"));
        var checkedPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRun = new BridgeWorkerRun(1, 1);
        var wrongEventDelivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Run(async channel =>
        {
            var request = await Read(channel);
            var wire = BridgeJson.FromElement<BridgeControllerInputRequest>(request.Payload);
            Assert.IsTrue(wire.ObserveTrayCompletion);
            Assert.AreEqual(firstRun, wire.WorkerRun);
            await Reply(channel, request.RequestId, BridgeMessageTypes.ControllerInputResult, new { handled = pendingWorker });
            await Reply(channel, 0, BridgeMessageTypes.TrayActionFinished, new BridgeTrayActionFinished("ordinary", 12, firstRun, TrayActionResult.Success));
            await Reply(channel, 0, BridgeMessageTypes.TrayActionFinished, new BridgeTrayActionFinished("ordinary", 11, new(1, 2), TrayActionResult.Success));
            await Reply(channel, 0, BridgeMessageTypes.Invalidation, new { widgetId = "different", revision = 1L });
            await checkedPending.Task.WaitAsync(Limit);
            await Reply(channel, 0, BridgeMessageTypes.TrayActionFinished, new BridgeTrayActionFinished("ordinary", 11, firstRun, TrayActionResult.Unavailable("The player disconnected.")));
        }, async (session, displayed) =>
        {
            session.Invalidated += (_, _) => wrongEventDelivered.TrySetResult();
            var running = session.RunTrayActionAsync(displayed, command, 11, ControllerInputOrigin.AccessibilityAutomation, default, null);
            await wrongEventDelivered.Task.WaitAsync(Limit);
            Assert.IsFalse(running.IsCompleted);
            checkedPending.SetResult();
            Assert.AreEqual(TrayActionResult.Unavailable("The player disconnected."), await running.WaitAsync(Limit));
        }, Snapshot(1) with { QuickActions = [command] }, firstRun);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    public async Task ResidentRefreshFollowsCompletionAcrossCachedReads(bool success, bool replaced)
    {
        var command = WidgetQuickAction.ForTray("Toggle", new TrayActionOffer("toggle", "lamp"));
        var worker = new BridgeWorkerRun(1, 1);
        var initial = Snapshot(1) with { QuickActions = [command] };
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Run(async channel =>
        {
            var request = await Read(channel);
            await Reply(channel, request.RequestId, BridgeMessageTypes.ControllerInputResult,
                new { handled = true, refreshTray = true });
            admitted.SetResult();
            var during = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.GetSnapshot, during.Type);
            await ReplySnapshot(channel, during.RequestId, replaced ? Snapshot(2) : initial, worker);
            await cached.Task.WaitAsync(Limit);
            await Reply(channel, 0, BridgeMessageTypes.TrayActionFinished,
                new BridgeTrayActionFinished("ordinary", 11, worker, new TrayActionResult(success)));
            if (!success || replaced) return;
            var refresh = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.GetSnapshot, refresh.Type);
            await ReplySnapshot(channel, refresh.RequestId, Snapshot(2), worker);
        }, async (session, displayed) =>
        {
            var task = session.RunTrayActionAsync(displayed, command, 11, ControllerInputOrigin.AccessibilityAutomation, default, null);
            await admitted.Task.WaitAsync(Limit);
            await session.RefreshAsync(displayed.Authority);
            Assert.IsFalse(task.IsCompleted);
            cached.SetResult();
            Assert.AreEqual(success, (await task.WaitAsync(Limit)).Handled);
            if (success && !replaced)
                while (session.GetState("ordinary")?.LastGood?.Authority.SnapshotSequence != 2) await Task.Delay(5);
        }, initial, worker);
    }

    [TestMethod]
    public async Task StaleInputRecoveryCoalescesAndNeverReplaysAction()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Run(async channel =>
        {
            var request = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.GetSnapshot, request.Type);
            entered.SetResult();
            await release.Task.WaitAsync(Limit);
            await ReplySnapshot(channel, request.RequestId, Snapshot(2));
            await published.Task.WaitAsync(Limit);
            // Run's next read expects Stop. Any repeated refresh or action fails it.
        }, async (session, displayed) =>
        {
            session.RequestInputRefresh(displayed);
            await entered.Task.WaitAsync(Limit);
            for (var i = 0; i < 20; ++i) session.RequestInputRefresh(displayed);
            release.SetResult();
            while (session.GetState("ordinary")?.LastGood?.Authority.SnapshotSequence != 2) await Task.Delay(5);
            session.RequestInputRefresh(displayed);
            published.SetResult();
        });
    }

    [TestMethod]
    public async Task ForgedAndReplacedFramesCannotRequestRecovery()
    {
        await Run(async channel =>
        {
            var request = await Read(channel);
            await ReplySnapshot(channel, request.RequestId, Snapshot(2));
        }, async (session, displayed) =>
        {
            var current = await session.RefreshAsync(displayed.Authority);
            session.RequestInputRefresh(current with { }); // Not a session-published frame.
            session.RequestInputRefresh(displayed with { Authority = displayed.Authority with { SessionGeneration = 999 } });
        });
    }

    [TestMethod]
    public void OnlyTypedStaleInputOutcomesAreRecoverable()
    {
        foreach (var code in new[] { "stale_indexed_input_authority", "stale_controller_input_authority", "ordinary_input_stale", "pinned_input_stale" })
            Assert.IsTrue(WidgetInputFailure.IsStale(new WidgetPresentationSessionException(code, "retired")));
        foreach (var code in new[] { "request_failed", "worker-runtime-failed", "invalid_request" })
            Assert.IsFalse(WidgetInputFailure.IsStale(new WidgetPresentationSessionException(code, "failure")));
        Assert.IsFalse(WidgetInputFailure.IsStale(new InvalidOperationException("widget failure")));
    }

    [TestMethod]
    [DataRow("interface.increase@7ffe58769dd8718a11b38b7219df68a4011b4df8ac723b68545c3ce0e70b228a")]
    [DataRow("interface.decrease@test-monitor")]
    [DataRow("text.increase@test-monitor")]
    [DataRow("play:provider/item")]
    public async Task QualifiedActionNameMatchesDeclaredCommandWithoutIdentifierFiltering(string command)
    {
        var node = Button with { ActionId = command };
        var action = Action with { ActionId = command };
        await Run(async channel =>
        {
            var refresh = await Read(channel); await ReplySnapshot(channel, refresh.RequestId, Snapshot(2, node));
            var request = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.Action, request.Type);
            Assert.AreEqual(command, request.Payload.GetProperty("action").GetProperty("actionId").GetString());
            await Reply(channel, request.RequestId, BridgeMessageTypes.Acknowledged, new { admission = WidgetOperationAdmission.Enqueued });
        }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed,
                action with { ActionId = command + "-other" }));
            Assert.AreEqual(WidgetOperationAdmission.Enqueued, await session.SendActionAsync(displayed, action));
        }, Snapshot(1, node));
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private static BridgeWidgetDescriptor Descriptor => new() { Id = "ordinary", Name = "Ordinary", InstanceId = "ordinary.instance",
        RuntimeGeneration = new('a', 32), PresentationGeneration = new('b', 32), PackageContentDigest = new('c', 64), Icon = WidgetGlyph.Music };
    private static ViewNode Button => new() { Id = "open", Kind = ViewNodeKind.Button, Text = "Open", ActionId = "open-details" };
    private static ViewSnapshot Snapshot(long sequence, ViewNode? control = null, string scope = "root") => new()
    {
        Sequence = sequence, WidgetInstanceId = Descriptor.InstanceId, ActiveInputScopeId = scope,
        Root = new() { Id = scope, Kind = ViewNodeKind.Stack, Children = [control ?? Button,
            new() { Id = "status", Kind = ViewNodeKind.Text, Text = "Publication " + sequence }] },
    };
    private static WidgetActionEvent Action => new("open-details", "open", Sequence: 7, MonotonicTimestampMicroseconds: 1234, InputScopeId: "root") { FocusedElementId = "open" };
    private static ControllerInputEvent Input => new(ControllerButton.A, ControllerEventPhase.Pressed, ControllerInputContext.OpenWidget,
        "open", 7, 1234, "root", 1);

    [TestMethod]
    public async Task AuthorityOnlyInputRejectsUnchangedControlAfterSnapshotDuringLifecycleAcknowledgment()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Run(async channel =>
        {
            var lifecycle = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.SetWidgetLifecycle, lifecycle.Type);
            var refresh = await Read(channel);
            await ReplySnapshot(channel, refresh.RequestId, Snapshot(2));
            await ready.Task.WaitAsync(Limit);
            await Reply(channel, lifecycle.RequestId, BridgeMessageTypes.Acknowledged, new { });
        }, async (session, displayed) =>
        {
            var acknowledgment = session.SetLifecycleAsync(session.GetTarget("ordinary"), WidgetLifecycleState.Interactive);
            await session.RefreshAsync(displayed.Authority); ready.SetResult(); await acknowledgment;
            var actionError = await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed.Authority, Action));
            var inputError = await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendControllerInputAsync(displayed.Authority, Input));
            Assert.AreEqual("presentation_stale", actionError.Code);
            Assert.AreEqual("presentation_stale", inputError.Code);
        });
    }

    [TestMethod]
    public async Task DashboardInputPreservesItsContextOriginAndRuntimeAuthority()
    {
        var dashboard = Input with { Button = ControllerButton.X, Context = ControllerInputContext.DashboardQuickAction,
            FocusedElementId = null, Origin = ControllerInputOrigin.AccessibilityAutomation };
        await Run(async channel =>
        {
            var request = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.ControllerInput, request.Type);
            Assert.AreEqual(dashboard, request.Payload.GetProperty("input").Deserialize<ControllerInputEvent>(BridgeJson.Options));
            Assert.AreEqual(Descriptor.RuntimeGeneration, request.Payload.GetProperty("runtimeGeneration").GetString());
            await Reply(channel, request.RequestId, BridgeMessageTypes.ControllerInputResult, new { handled = true });
        }, async (session, displayed) => Assert.IsTrue(await session.SendControllerInputAsync(displayed.Authority, dashboard)));
    }


    [TestMethod]
    public async Task DisplayedInputsSurviveLifecyclePublicationWithoutRewritingCapturedPayload()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Run(async channel =>
        {
            var lifecycle = await Read(channel);
            var refresh = await Read(channel); await ReplySnapshot(channel, refresh.RequestId, Snapshot(2));
            await ready.Task.WaitAsync(Limit);
            await Reply(channel, lifecycle.RequestId, BridgeMessageTypes.Acknowledged, new { });
            var action = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.Action, action.Type);
            Assert.AreEqual(Action, action.Payload.GetProperty("action").Deserialize<WidgetActionEvent>(BridgeJson.Options));
            await Reply(channel, action.RequestId, BridgeMessageTypes.Acknowledged, new { admission = WidgetOperationAdmission.Enqueued });
            var input = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.ControllerInput, input.Type);
            Assert.AreEqual(Input, input.Payload.GetProperty("input").Deserialize<ControllerInputEvent>(BridgeJson.Options));
            Assert.AreEqual(Descriptor.RuntimeGeneration, input.Payload.GetProperty("runtimeGeneration").GetString());
            await Reply(channel, input.RequestId, BridgeMessageTypes.ControllerInputResult, new { handled = true });
        }, async (session, displayed) =>
        {
            var acknowledgment = session.SetLifecycleAsync(session.GetTarget("ordinary"), WidgetLifecycleState.Interactive);
            await session.RefreshAsync(displayed.Authority); ready.SetResult(); await acknowledgment;
            Assert.AreEqual(WidgetOperationAdmission.Enqueued, await session.SendActionAsync(displayed, Action));
            Assert.IsTrue(await session.SendControllerInputAsync(displayed, Input));
        });
    }

    [TestMethod]
    [DataRow("action")][DataRow("disabled")][DataRow("busy")][DataRow("kind")][DataRow("missing")][DataRow("scope")][DataRow("occurrence")]
    public async Task ChangedOriginTargetCannotAcquireNewAction(string change)
    {
        var next = change switch
        {
            "action" => Button with { ActionId = "install-instead" },
            "disabled" => Button with { IsDisabled = true }, "busy" => Button with { IsBusy = true },
            "kind" => Button with { Kind = ViewNodeKind.Text, ActionId = null },
            "missing" => Button with { Id = "different" }, "occurrence" => Button with { CollectionItemKey = "game-2" },
            _ => Button,
        };
        await Run(async channel =>
        {
            var request = await Read(channel); await ReplySnapshot(channel, request.RequestId, Snapshot(2, next, change == "scope" ? "other" : "root"));
        }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed, Action));
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendControllerInputAsync(displayed, Input));
        });
    }

    [TestMethod]
    public async Task FabricatedFrameAndMismatchedSequenceOrContextAreRejectedBeforeIpc()
    {
        await Run(_ => Task.CompletedTask, async (session, displayed) =>
        {
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed with { }, Action));
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendControllerInputAsync(displayed with { }, Input));
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendControllerInputAsync(displayed, Input with { SnapshotSequence = 2 }));
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendControllerInputAsync(displayed, Input with { Context = ControllerInputContext.DashboardQuickAction }));
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed, Action with { ActionId = "undeclared" }));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => session.SendActionAsync(displayed, Action, cancellation.Token));
        });
    }

    [TestMethod]
    [DataRow(false)][DataRow(true)]
    public async Task RetiredWorkerCannotUseOldDisplayedFrame(bool remove)
    {
        await Run(async channel =>
        {
            var request = await Read(channel);
            if (remove) await Reply(channel, request.RequestId, BridgeMessageTypes.Widgets, new { revision = 2, isComplete = true, widgets = Array.Empty<BridgeWidgetDescriptor>() });
            else await Reply(channel, request.RequestId, BridgeMessageTypes.Acknowledged, new { widgetId = "ordinary", state = WidgetLifecycleState.Interactive });
        }, async (session, displayed) =>
        {
            if (remove) await session.ListWidgetsAsync(); else await session.RestartAsync(session.GetTarget("ordinary"));
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed, Action));
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendControllerInputAsync(displayed, Input));
        });
    }

    [TestMethod]
    [DataRow("changed")][DataRow("added")][DataRow("disabled")]
    public async Task ShortcutAndRawOwnershipChangesAreRejected(string change)
    {
        var initial = Snapshot(1);
        if (change != "added") initial = Snapshot(1, Button with { Shortcuts = [new(ControllerButton.Y, "refresh")] });
        var next = Snapshot(2, Button with { Shortcuts = [new(ControllerButton.Y, change == "changed" ? "other-action" : "refresh")], IsDisabled = change == "disabled" });
        await Run(async channel => { var request = await Read(channel); await ReplySnapshot(channel, request.RequestId, next); }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendControllerInputAsync(displayed, Input with { Button = ControllerButton.Y }));
        }, initial);
    }

    [TestMethod]
    public async Task UnchangedAncestorShortcutAndRawFallbackKeepOriginalFocusAndSequence()
    {
        var initial = Snapshot(1) with { Root = Snapshot(1).Root with { Shortcuts = [new(ControllerButton.Y, "refresh")] } };
        await Run(async channel =>
        {
            var request = await Read(channel); await ReplySnapshot(channel, request.RequestId, initial with { Sequence = 2 });
            for (int i = 0; i < 2; ++i)
            {
                request = await Read(channel);
                var input = request.Payload.GetProperty("input").Deserialize<ControllerInputEvent>(BridgeJson.Options)!;
                Assert.AreEqual(1L, input.SnapshotSequence); Assert.AreEqual("open", input.FocusedElementId);
                await Reply(channel, request.RequestId, BridgeMessageTypes.ControllerInputResult, new { handled = true });
            }
        }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            Assert.IsTrue(await session.SendControllerInputAsync(displayed, Input with { Button = ControllerButton.Y }));
            Assert.IsTrue(await session.SendControllerInputAsync(displayed, Input with { Button = ControllerButton.Menu, Sequence = 8 }));
        }, initial);
    }

    [TestMethod]
    [DataRow("slider")][DataRow("text")][DataRow("select")][DataRow("context")]
    public async Task CommittedValuesAndPopupActionsRequireUnchangedSemanticContract(string kind)
    {
        var (node, action) = ComplexControl(kind);
        var changed = kind switch
        {
            "slider" => node with { Step = 2 },
            "text" => node with { TextEntryMaximumLength = 5 },
            "select" => node with { SelectOptions = [new("option", "Option", "choose", IsSelected: true, IsDisabled: true)] },
            _ => node with { ContextMenuButton = ControllerButton.Menu },
        };
        await Run(async channel => { var request = await Read(channel); await ReplySnapshot(channel, request.RequestId, Snapshot(2, changed)); }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed, action));
        }, Snapshot(1, node));
    }

    [TestMethod]
    [DataRow("slider")][DataRow("text")][DataRow("select")][DataRow("context")]
    public async Task UnchangedComplexControlSendsOriginalCommit(string kind)
    {
        var (node, action) = ComplexControl(kind);
        await Run(async channel =>
        {
            var request = await Read(channel); await ReplySnapshot(channel, request.RequestId, Snapshot(2, node));
            request = await Read(channel);
            Assert.AreEqual(action, request.Payload.GetProperty("action").Deserialize<WidgetActionEvent>(BridgeJson.Options));
            await Reply(channel, request.RequestId, BridgeMessageTypes.Acknowledged, new { admission = WidgetOperationAdmission.Enqueued });
        }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            Assert.AreEqual(WidgetOperationAdmission.Enqueued, await session.SendActionAsync(displayed, action));
        }, Snapshot(1, node));
    }

    [TestMethod]
    [DataRow(false)][DataRow(true)]
    public async Task DelayedSelectActionRejectsChangedCommandMenuModeBeforeIpc(bool initiallyCommandMenu)
    {
        ViewNode Control(bool command) => new()
        {
            Id = "open", Kind = ViewNodeKind.Select, Text = "Options",
            IsCommandMenu = command ? true : null, AccessibilityValue = command ? null : "Option",
            SelectOptions = [new("option", "Option", "choose", IsSelected: !command)],
        };
        var initial = Snapshot(1, Control(initiallyCommandMenu)) with { ProtocolVersion = ProtocolConstants.CommandMenuVersion };
        var next = Snapshot(2, Control(!initiallyCommandMenu)) with { ProtocolVersion = ProtocolConstants.CommandMenuVersion };
        await Run(async channel =>
        {
            var refresh = await Read(channel);
            await ReplySnapshot(channel, refresh.RequestId, next);
            // Run expects Stop next: a stale action reaching the bridge fails the test.
        }, async (session, displayed) =>
        {
            var captured = Action with { ActionId = "choose", ControllerButton = ControllerButton.A };
            await session.RefreshAsync(displayed.Authority);
            var error = await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed, captured));
            Assert.AreEqual("ordinary_input_stale", error.Code);
        }, initial);
    }

    [TestMethod]
    public async Task DelayedSelectActionSurvivesSelectedValueChangeWithoutRewritingPayload()
    {
        ViewNode Control(bool secondSelected) => new()
        {
            Id = "open", Kind = ViewNodeKind.Select, Text = "Options",
            AccessibilityValue = secondSelected ? "Second" : "First",
            SelectOptions = [new("first", "First", "choose-first", IsSelected: !secondSelected),
                new("second", "Second", "choose-second", IsSelected: secondSelected)],
        };
        var captured = Action with { ActionId = "choose-second", ControllerButton = ControllerButton.A };
        await Run(async channel =>
        {
            var refresh = await Read(channel);
            await ReplySnapshot(channel, refresh.RequestId, Snapshot(2, Control(true)));
            var request = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.Action, request.Type);
            Assert.AreEqual(captured, request.Payload.GetProperty("action").Deserialize<WidgetActionEvent>(BridgeJson.Options));
            await Reply(channel, request.RequestId, BridgeMessageTypes.Acknowledged, new { admission = WidgetOperationAdmission.Enqueued });
        }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            Assert.AreEqual(WidgetOperationAdmission.Enqueued, await session.SendActionAsync(displayed, captured));
        }, Snapshot(1, Control(false)));
    }

    [TestMethod]
    [DataRow("select")][DataRow("button")][DataRow("slider")]
    public async Task InlinePreviewActionsUseBoundedPrivateWireAndKeepCapturedPayload(string kind)
    {
        var action = InlineAction(kind);
        await Run(async channel =>
        {
            var refresh = await Read(channel); await ReplySnapshot(channel, refresh.RequestId, InlineSnapshot(2, kind));
            var request = await Read(channel);
            Assert.AreEqual(BridgeMessageTypes.Action, request.Type);
            Assert.AreEqual(action, request.Payload.GetProperty("action").Deserialize<WidgetActionEvent>(BridgeJson.Options));
            var origin = request.Payload.GetProperty("inlinePreview");
            Assert.AreEqual(1L, origin.GetProperty("snapshotSequence").GetInt64());
            Assert.AreEqual(2, origin.EnumerateObject().Count());
            await Reply(channel, request.RequestId, BridgeMessageTypes.Acknowledged, new { admission = WidgetOperationAdmission.Enqueued });
        }, async (session, displayed) =>
        {
            await session.RefreshAsync(displayed.Authority);
            Assert.AreEqual(WidgetOperationAdmission.Enqueued, await session.SendActionAsync(displayed, action));
        }, InlineSnapshot(1, kind));
    }

    [TestMethod]
    [DataRow("disabled")][DataRow("busy")][DataRow("passive")][DataRow("source")][DataRow("fragment")][DataRow("moved")][DataRow("removed")]
    public async Task InlinePreviewActionRejectsRetiredSourceBeforeIpc(string change)
    {
        await Run(async channel => { var refresh = await Read(channel); await ReplySnapshot(channel, refresh.RequestId, InlineSnapshot(2, "select", change)); },
            async (session, displayed) =>
            {
                await session.RefreshAsync(displayed.Authority);
                var error = await Assert.ThrowsAsync<WidgetPresentationSessionException>(() => session.SendActionAsync(displayed, InlineAction("select")));
                Assert.AreEqual("ordinary_input_stale", error.Code);
            }, InlineSnapshot(1, "select"));
    }

    private static WidgetActionEvent InlineAction(string kind) => new("commit", "preview-control", InputScopeId: "root")
        { FocusedElementId = "preview-control", ControllerButton = kind == "select" ? ControllerButton.A : null,
            RequestedValue = kind == "slider" ? 40 : null };

    private static ViewSnapshot InlineSnapshot(long sequence, string kind, string change = "")
    {
        WidgetElement control = kind switch
        {
            "button" => UI.Button("Commit", "commit", "preview-control"),
            "slider" => UI.Slider(30, 0, 100, 1, "commit", "preview-control", "Volume"),
            _ => UI.Select("Type", [new("first", "First", "first", true), new("second", "Second", "commit")], "preview-control"),
        };
        if (change == "passive") control = UI.Text("Read only", "preview-control");
        var source = UI.Button("Source", "open-source", change == "source" ? "other-source" : "source")
            .Disabled(change == "disabled").Busy(change == "busy");
        WidgetElement content = change == "removed" ? source : source.PresentOnFocus(UI.Stack(change == "fragment" ? "other-fragment" : "fragment", control));
        var preview = UI.FocusPresentationSurface(UI.Stack(change == "moved" ? "other-parent" : "parent", content), UI.Text("Empty", "empty"), "preview-surface") with
            { Preview = new() { EnterButton = change == "passive" ? null : ControllerButton.A } };
        return new WidgetView(UI.Stack("root", preview)).CreateSnapshot(Descriptor.InstanceId, sequence);
    }

    private static (ViewNode, WidgetActionEvent) ComplexControl(string kind) => kind switch
    {
        "slider" => (new() { Id = "open", Kind = ViewNodeKind.Slider, Minimum = 0, Maximum = 10, Step = 1, Value = 2, ValueChangedActionId = "adjust", AccessibilityLabel = "Volume", AccessibilityValue = "2" }, Action with { ActionId = "adjust", RequestedValue = 3 }),
        "text" => (new() { Id = "open", Kind = ViewNodeKind.TextEntry, Text = "Value", TextEntryValue = "", TextEntryPlaceholder = "", ActionId = "commit", TextEntryMaximumLength = 20 }, Action with { ActionId = "commit", CommittedText = "captured" }),
        "select" => (new() { Id = "open", Kind = ViewNodeKind.Select, Text = "Options", AccessibilityValue = "Option", SelectOptions = [new("option", "Option", "choose", IsSelected: true)] }, Action with { ActionId = "choose", ControllerButton = ControllerButton.A }),
        _ => (new() { Id = "open", Kind = ViewNodeKind.Stack, ContextMenuButton = ControllerButton.X, ContextActions = [new("options", "Options")] }, Action with { ActionId = "options", ControllerButton = ControllerButton.X, FocusedElementId = null }),
    };

    private static async Task Run(Func<BridgeFrameChannel, Task> script,
        Func<WidgetPresentationSession, WidgetPresentationFrame, Task> exercise, ViewSnapshot? initial = null, BridgeWorkerRun? run = null)
    {
        await using var server = new ScriptedBridgeServer();
        var serving = server.RunAuthenticatedAsync(async channel =>
        {
            var catalog = await Read(channel);
            await Reply(channel, catalog.RequestId, BridgeMessageTypes.Widgets, new { revision = 1, isComplete = true, widgets = new[] { Descriptor } });
            var establish = await Read(channel); await ReplySnapshot(channel, establish.RequestId, initial ?? Snapshot(1), run);
            await script(channel);
            var stop = await Read(channel); Assert.AreEqual(BridgeMessageTypes.Stop, stop.Type);
            await Reply(channel, stop.RequestId, BridgeMessageTypes.Acknowledged, new { });
        });
        await using (var session = await WidgetPresentationSession.ConnectAsync(server.PipeName))
        {
            await session.ListWidgetsAsync();
            var establish = session.EstablishPresentationAsync(session.GetTarget("ordinary"), WidgetLifecycleState.Visible);
            if (await Task.WhenAny(establish, serving) == serving) await serving;
            var displayed = await establish.WaitAsync(Limit);
            var exercising = exercise(session, displayed);
            if (await Task.WhenAny(exercising, serving) == serving) await serving;
            await exercising.WaitAsync(Limit);
        }
        await serving.WaitAsync(Limit);
    }
    private static async Task ReplySnapshot(BridgeFrameChannel channel, long id, ViewSnapshot snapshot, BridgeWorkerRun? run = null)
    {
        var errors = ViewSnapshotValidator.Validate(snapshot);
        Assert.AreEqual(0, errors.Count, string.Join("; ", errors.Select(error => error.Message)));
        using var json = JsonDocument.Parse(SnapshotJson.Serialize(snapshot));
        await Reply(channel, id, BridgeMessageTypes.Snapshot, new { widgetId = Descriptor.Id, transactionKind = "ordinaryCheckpoint",
            baseSequence = 0, recoveryOriginSequence = 0, workerRun = run, snapshot = json.RootElement, renderStyles = new Dictionary<string, BridgeNodeRenderStyles>() });
    }
    private static Task<BridgeEnvelope> Read(BridgeFrameChannel channel) => channel.ReadAsync(CancellationToken.None).AsTask().WaitAsync(Limit);
    private static async Task Reply(BridgeFrameChannel channel, long id, string type, object value) =>
        await channel.WriteAsync(new() { Type = type, RequestId = id, Payload = BridgeJson.ToElement(value) }, CancellationToken.None);
}
