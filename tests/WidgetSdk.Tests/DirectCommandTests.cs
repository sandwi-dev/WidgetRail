using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class DirectCommandTests
{
    private sealed class Probe : Widget
    {
        public int Number, Legacy, Slid;
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Outcomes = new();
        public bool Leaked;
        protected override void OnActionDiagnostic(WidgetActionEvent action, string stage, string code)
        {
            if (action.CommittedText is not null) Leaked = true;
            if (stage == "terminal") Outcomes.Enqueue(code);
        }
        public double Volume;
        public string Current = "a", Played = "", Text = "", Choice = "";
        public bool Offline, Disabled, Hidden, Modal, UnmanagedLayout, DockBody;
        public CancellationToken Owner;
        public readonly TaskCompletionSource Began = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly PinnedLayoutHandle _pin;

        public Probe() => _pin = CreatePinnedLayoutHandle("compact", "Compact", new WidgetSurfaceHints());
        private void Play(string id) => Played = id;
        public long? Gesture;
        private void Raise()
        {
            Number++;
            Gesture = WidgetCapabilityInvocationContext.Current?.InputSequence;
        }
        private void VolumeChanged(double value) { Slid++; Volume = value; }
        private async Task RejectAsync(string value)
        {
            await Task.Yield();
            throw new InvalidOperationException("Test failed commit");
        }
        private async ValueTask WaitAsync(CancellationToken token)
        {
            Began.TrySetResult();
            await Release.Task.WaitAsync(token);
        }

        public override WidgetView Render()
        {
            var view = new WidgetView(UI.Stack("root",
                UI.Button("Hold", WaitAsync, "hold"),
                UI.Button("Bound", Bind(Current, async id => { await Task.Yield(); Play(id); }), "bound"),
                UI.SensitiveTextEntry("Private", RejectAsync, "private", 16),
                UI.ActionSurface(Raise, "rich", "Increase", ActionSurfaceOrientation.Horizontal,
                    UI.Text("Rich", "rich.label")),
                UI.Button("Busy", Raise, "busy").Busy(true),
                UI.IconButton(WidgetGlyph.Play, Raise, "raise", "Raise").Shortcut(ControllerButton.X),
                UI.Switch("Offline", Offline, value => Offline = value, "offline"),
                UI.TextEntry(Text, "Search", value => Text = value, "text", 8),
                UI.Select("Quality", [("low", "Low"), ("high", "High")], "low", value => Choice = value, "quality"),
                UI.Slider(Volume, 0, 100, 5, VolumeChanged, "level", "Volume"),
                Hidden ? UI.Text("Empty", "empty") : UI.Button("Play", Bind(Current, Play, Owner), "play").Disabled(Disabled),
                UI.Button("Legacy", "wire", "other")), "hold")
            {
                PinnedLayouts = UnmanagedLayout
                    ? [WidgetView.PinnedLayout("simple", "Simple", new WidgetSurfaceHints(),
                        UI.Stack("shared", UI.Button("Increase", Raise, "inc")), "inc") with
                        { Dock = new DockPresentation(300) { Active = DockBody } }]
                    : [_pin.PresentWithDock(
                    () => UI.Stack("pin", UI.Button("Increase", Raise, "inc")),
                    () => UI.Stack("dock", UI.Button("Increase", Raise, "inc")), new(300), "inc")]
            };
            return Modal ? view.WithModal(new WidgetModal("confirm", "Confirm", UI.Button("OK", Raise, "ok"),
                "ok", "close")) : view;
        }

        public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken token = default)
        {
            Legacy++;
            return ValueTask.CompletedTask;
        }
    }

    private static void Check(bool value, string error)
    {
        if (!value) throw new InvalidOperationException(error);
    }

    public static async Task Run()
    {
        await CheckRetentionAsync();
        await CheckRoutingAsync();
        await CheckQueueAsync();
        foreach (string scenario in new[] { "unchanged", "retarget", "disabled", "removed", "owner", "modal", "dock", "instance", "reopen" })
        {
            var widget = new Probe();
            using var owner = new CancellationTokenSource();
            widget.Owner = owner.Token;
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            var sequence = 0;
            ViewSnapshot Publish() => widget.RenderSnapshot("probe", ++sequence);
            var frame = Publish();
            var errors = ViewSnapshotValidator.Validate(frame);
            Check(errors.Count == 0, string.Join(", ", errors));
            var roundTrip = SnapshotJson.Deserialize(SnapshotJson.Serialize(frame));
            Check(roundTrip.Root.Children.All(n => n.LocalCommand is null), "Callback escaped into serialized protocol");
            async Task Press(string id, ControllerButton button = ControllerButton.A)
            {
                Check(await widget.OnControllerInputAsync(new(button, ControllerEventPhase.Pressed,
                    ControllerInputContext.OpenWidget, id, SnapshotSequence: frame.Sequence,
                    ActiveInputScopeId: frame.ActiveInputScopeId)), "Rejected press " + id);
            }
            async Task Pin(bool dock)
            {
                Check(await widget.OnControllerInputAsync(new(ControllerButton.View, ControllerEventPhase.Pressed,
                    ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: frame.Sequence)
                    { PinnedLayoutId = "compact", IsPinnedLayoutSelected = true, IsDockPanel = dock }), "Pin selection");
                frame = Publish();
            }
            try
            {
                if (scenario == "dock") await Pin(false);
                await Press("hold");
                await widget.Began.Task.WaitAsync(TimeSpan.FromSeconds(3));
                if (scenario == "dock")
                {
                    var pin = frame.PinnedLayouts.Single();
                    Check(await widget.OnControllerInputAsync(new(ControllerButton.A, ControllerEventPhase.Pressed,
                        ControllerInputContext.PinnedSurface, "inc", SnapshotSequence: frame.Sequence,
                        ActiveInputScopeId: pin.ActiveInputScopeId) { PinnedLayoutId = pin.Id }), "Pin button");
                    await Pin(true);
                }
                else await Press("play");
                switch (scenario)
                {
                    case "instance": widget.RenderSnapshot("other", ++sequence); break;
                    case "reopen": widget.Modal = true; Publish(); widget.Modal = false; break;
                    case "retarget": widget.Current = "b"; break;
                    case "disabled": widget.Disabled = true; break;
                    case "removed": widget.Hidden = true; Publish(); widget.Hidden = false; break;
                    case "owner": owner.Cancel(); break;
                    case "modal": widget.Modal = true; frame = Publish(); await Press("ok"); break;
                }
                frame = Publish();
                widget.Release.TrySetResult();
                await WidgetTestHost.WaitForActionsAsync(widget);
                var expected = scenario switch
                {
                    "unchanged" => "executed",
                    "disabled" => "control-unavailable",
                    "owner" or "modal" or "dock" => "scope-expired",
                    _ => "target-changed"
                };
                Check(widget.Outcomes.ElementAt(1) == expected, $"Wrong disposition {scenario}: {string.Join(",", widget.Outcomes)}");
                Check(widget.Played == (scenario == "unchanged" ? "a" : ""), "Unexpected target in " + scenario);
                Check(widget.Number == (scenario == "modal" ? 1 : 0) && widget.Legacy == 0,
                    "Leaked click or wrong scope in " + scenario);
                if (scenario != "unchanged") continue;
                await Press("raise", ControllerButton.X);
                await Press("offline");
                await Press("other");
                WidgetOperationAdmission Send(string id, string action, double? value = null, string? text = null) =>
                    widget.AdmitAction(new(action, id, RequestedValue: value, InputScopeId: frame.ActiveInputScopeId)
                        { CommittedText = text });
                Check(Send("level", "level", 3) == WidgetOperationAdmission.RejectedInactive, "Invalid slider step");
                Check(Send("text", "text", text: "too long!") == WidgetOperationAdmission.RejectedInactive, "Unchecked text");
                Send("level", "level", 35);
                Send("text", "text", text: "lake");
                Send("quality", "high");
                await WidgetTestHost.WaitForActionsAsync(widget);
                Check(widget.Number == 1 && widget.Offline && widget.Legacy == 1 &&
                    widget.Volume == 35 && widget.Text == "lake" && widget.Choice == "high", "Typed dispatch");
            }
            finally
            {
                widget.Release.TrySetResult();
                await WidgetTestHost.DestroyAsync(widget);
            }
        }
    }

    private static async Task CheckRoutingAsync()
    {
        var widget = new Probe { UnmanagedLayout = true };
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        try
        {
            var frame = widget.RenderSnapshot("routing", 1);
            widget.AdmitAction(new("raise", "raise"), new WidgetCapabilityGestureContext(12, frame.Sequence));
            await WidgetTestHost.WaitForActionsAsync(widget);
            Check(widget.Number == 1 && widget.Legacy == 0, "Direct press reached fallback handler");
            Check(widget.Gesture == 12, "Direct command lost supplied gesture context");
            WidgetTestHost.AdmitAction(widget, new("hold", "hold"));
            await widget.Began.Task.WaitAsync(TimeSpan.FromSeconds(3));
            var input = new WidgetActionEvent("inc", "inc", InputScopeId: frame.PinnedLayouts.Single().ActiveInputScopeId);
            WidgetTestHost.AdmitAction(widget, input);
            widget.DockBody = true;
            widget.RenderSnapshot("routing", 2);
            widget.Release.TrySetResult();
            await WidgetTestHost.WaitForActionsAsync(widget);
            Check(widget.Number == 1 && widget.Legacy == 0, "Pin action crossed into dock body");
            WidgetTestHost.AdmitAction(widget, input);
            await WidgetTestHost.WaitForActionsAsync(widget);
            Check(widget.Number == 2, "Current dock action was lost");
            Check(widget.Gesture is null, "Prior gesture leaked to a later command");
        }
        finally
        {
            widget.Release.TrySetResult();
            await WidgetTestHost.DestroyAsync(widget);
        }
    }

    private static async Task CheckQueueAsync()
    {
        var widget = new Probe();
        var failed = new TaskCompletionSource<WidgetActionFailedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        widget.ActionFailed += (_, e) => failed.TrySetResult(e);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        try
        {
            var snapshot = widget.RenderSnapshot("queue", 1);
            WidgetOperationAdmission Send(string id, double? value = null, string? text = null) =>
                WidgetTestHost.AdmitAction(widget, new(id, id, InputScopeId: snapshot.ActiveInputScopeId, RequestedValue: value)
                    { CommittedText = text });
            Check(!await widget.OnControllerInputAsync(new(ControllerButton.A, ControllerEventPhase.Pressed,
                ControllerInputContext.OpenWidget, "busy", SnapshotSequence: snapshot.Sequence,
                ActiveInputScopeId: snapshot.ActiveInputScopeId)), "Busy button accepted");
            Check(Send("busy") == WidgetOperationAdmission.RejectedInactive, "Busy callback reached fallback");
            Send("hold");
            await widget.Began.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Send("offline");
            Send("level", 15);
            widget.Offline = true;
            widget.RenderSnapshot("queue", 2);
            Check(Send("level", 25) == WidgetOperationAdmission.Replaced, "Lost slider coalescing across redraw");
            Send("private", text: "private text");
            Send("rich");
            Send("bound");
            widget.Release.TrySetResult();
            await WidgetTestHost.WaitForActionsAsync(widget);
            var failure = await failed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Check(failure.Action.SourceElementId == "private" && failure.Action.CommittedText is null &&
                failure.Exception.Message == "Test failed commit", "Failed commit must report no private text");
            Check(widget.Offline, "Stale switch inverted the new state");
            Check(!widget.Leaked, "Command diagnostics leaked a committed value");
            Check(widget.Outcomes.Contains("superseded"), "Stale switch did not report superseded");
            Check(widget.Outcomes.Contains("replaced"), "Coalesced slider did not report replaced");
            Check(widget.Outcomes.Contains("failed"), "Throwing command did not report failed");
            Check(widget.Played == "a" && widget.Number == 1 && widget.Slid == 1 && widget.Volume == 25 && widget.Legacy == 0,
                "Callback failure halted queue or input duplicated");
            var node = UI.Button("Test", () => { }, "test").ToProtocolNode();
            var count = 0;
            Check(WidgetDeclarationSnapshot.Freeze(node, 1, ref count).LocalCommand is Action, "Finite row lost binding");
            try
            {
                WidgetDeclarationSnapshot.Freeze(node, 1, ref count, indexed: true);
                throw new InvalidOperationException("Silent ignored indexed callback");
            }
            catch (ArgumentException e) when (e.Message.Contains("OnAction", StringComparison.Ordinal)) { }
        }
        finally
        {
            widget.Release.TrySetResult();
            await WidgetTestHost.DestroyAsync(widget);
        }

        var retiring = new Probe();
        await WidgetTestHost.SetLifecycleStateAsync(retiring, WidgetLifecycleState.Interactive);
        retiring.RenderSnapshot("close", 1);
        WidgetTestHost.AdmitAction(retiring, new("hold", "hold"));
        await retiring.Began.Task.WaitAsync(TimeSpan.FromSeconds(3));
        WidgetTestHost.AdmitAction(retiring, new("raise", "raise"));
        await WidgetTestHost.DestroyAsync(retiring).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Check(retiring.Number == 0 && WidgetTestHost.AdmitAction(retiring, new("raise", "raise")) ==
            WidgetOperationAdmission.RejectedInactive, "Input survived teardown");
    }

    private sealed class Retention : Widget
    {
        public WeakReference? Latest;
        public override WidgetView Render()
        {
            var target = new object();
            Latest = new(target);
            return new WidgetView(UI.Button("Test", Bind(target, GC.KeepAlive), "button"), "button");
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference[] PublishMany(Retention widget)
    {
        var refs = new WeakReference[1000];
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < refs.Length; i++)
        {
            widget.RenderSnapshot("retain", i + 1);
            refs[i] = widget.Latest!;
        }
        Console.WriteLine($"Direct button, full snapshot with new target: {(GC.GetAllocatedBytesForCurrentThread() - before) / refs.Length} bytes/render");
        return refs;
    }

    private static async Task CheckRetentionAsync()
    {
        var widget = new Retention();
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        var refs = PublishMany(widget);
        GC.Collect();
        Check(refs.Count(r => r.IsAlive) == 1 && refs[^1].IsAlive, "Old target retained after redraw");
        await WidgetTestHost.DestroyAsync(widget);
        GC.Collect();
        Check(refs.All(r => !r.IsAlive), "Target retained after teardown");
        GC.KeepAlive(widget);
    }
}
