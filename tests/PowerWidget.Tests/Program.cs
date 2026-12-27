using System.ComponentModel;
using System.Text.Json;
using WidgetRail.FirstPartyWidgets.Power;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;
using WidgetRail.WindowsPowerProvider;

var tests = new (string, Func<Task>)[]
{
    ("Confirmation, cancel, matching action and return to tray", Confirm),
    ("Confirmation cannot survive hiding or switch to another command", Lifecycle),
    ("Sleep acts immediately; duplicate requests do not queue", Sleep),
    ("Unavailable options and failed reads remain usable", Availability),
    ("Read approval can be retried, revoked and restored without any power command", ReadApproval),
    ("A delayed permission result cannot refresh a later activation", LateRead),
    ("Power failures are themed and clear the busy state", Failure),
    ("Broker requires consent, interactive state and an empty payload", Authority),
    ("Native commands are non-forcing, scoped and cancellation aware", Native),
    ("Shipped manifest, icons and style validate", Assets),
};
foreach (var (name, run) in tests) { await run(); Console.WriteLine("PASS " + name); }
Console.WriteLine($"Passed: {tests.Length}, Failed: 0, Skipped: 0");
return;

static async Task Confirm()
{
    var fake = new Fake(); var widget = fake.Create(); await Open(widget);
    Check(Snapshot(widget).InitialFocusId == "power.sleep");
    Check(Snapshot(widget).Surface?.Appearance == WidgetSurfaceAppearance.DesktopAcrylic);
    Check(Snapshot(widget).ProtocolVersion == ProtocolConstants.DesktopAcrylicVersion);
    foreach (var command in new[] { "shutdown", "restart" })
    {
        await Action(widget, "confirm." + command); Check(fake.Commands.Count == 0);
        await Action(widget, command);
        Check(fake.Commands.Count == 0 && Snapshot(widget).InitialFocusId == "power.cancel");
        Check(Snapshot(widget).Root.Shortcuts.Single().ActionId == "cancel");
        Check(Snapshot(widget).Surface?.Appearance == WidgetSurfaceAppearance.DesktopAcrylic);
        await Action(widget, "cancel"); Check(Snapshot(widget).ActiveInputScopeId == "power");
    }
    await Action(widget, "shutdown"); await Action(widget, "confirm.restart"); Check(fake.Commands.Count == 0);
    await Action(widget, "confirm.shutdown"); Check(fake.Commands.SequenceEqual(["shutdown"]));
    await Action(widget, "confirm.shutdown"); Check(fake.Commands.Count == 1);
    await Action(widget, "restart"); await Action(widget, "confirm.restart");
    Check(fake.Commands.SequenceEqual(["shutdown", "restart"]));
    Check(!await widget.OnControllerInputAsync(new(ControllerButton.B, ControllerEventPhase.Pressed, ControllerInputContext.OpenWidget)));
    await Close(widget);
}

static async Task Lifecycle()
{
    var fake = new Fake(); var widget = fake.Create(); await Open(widget);
    await Action(widget, "shutdown"); await Action(widget, "restart"); await Action(widget, "sleep");
    Check(fake.Commands.Count == 0 && Snapshot(widget).ActiveInputScopeId == "power.confirm.shutdown");
    await Close(widget); await Open(widget); await Action(widget, "confirm.shutdown");
    Check(fake.Commands.Count == 0 && Snapshot(widget).ActiveInputScopeId == "power");
    await Close(widget);
}

static async Task Sleep()
{
    var fake = new Fake { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
    var widget = fake.Create(); await Open(widget);
    var first = Action(widget, "sleep");
    await Action(widget, "sleep"); await Action(widget, "shutdown");
    Check(fake.Commands.SequenceEqual(["sleep"]));
    await Close(widget); await Open(widget);
    await Action(widget, "sleep");
    Check(fake.Commands.SequenceEqual(["sleep"]), "A pending command was repeated on reopen");
    fake.Pending.SetResult(new(true)); await first; await Close(widget);
}

static async Task Availability()
{
    var fake = new Fake { Availability = new(false, true, false) }; var widget = fake.Create(); await Open(widget);
    Check(Snapshot(widget).InitialFocusId == "power.restart");
    await Action(widget, "sleep"); await Action(widget, "shutdown"); Check(fake.Commands.Count == 0);
    Check(Nodes(Snapshot(widget).Root).Single(x => x.Id == "power.sleep").IsDisabled == true);
    foreach (var error in new[] { "platform_unavailable", "capability_not_declared", "unsupported_capability" })
    {
        fake.ReadError = error; await Action(widget, "check");
        CheckRecovery(widget, "Try again");
        if (error == "platform_unavailable" && Environment.GetEnvironmentVariable("WRAIL_PERMISSION_FIXTURES") is { Length: > 0 } output)
            File.WriteAllBytes(Path.Combine(output, "power-retry.json"), SnapshotJson.Serialize(Snapshot(widget)));
    }
    fake.ReadError = null; fake.Availability = new(false, false, false); await Action(widget, "check");
    Check(Snapshot(widget).InitialFocusId is null);
    Check(Nodes(Snapshot(widget).Root).Single(n => n.Id == "power.help").Text!.Contains("Windows power options are unavailable"));
    fake.Availability = new(true, true, true); await Action(widget, "check");
    Check(Snapshot(widget).InitialFocusId == "power.sleep");
    Check(Snapshot(widget).Root.Shortcuts.Single().Label == "Refresh" && fake.Commands.Count == 0);
    await Close(widget);
}

static void CheckRecovery(PowerWidget widget, string label)
{
    var view = Snapshot(widget);
    Check(WidgetTestHost.ValidateWinUiPresentation(view).Count == 0);
    var button = Nodes(view.Root).Single(node => node.Id == "power.check");
    Check(view.InitialFocusId == button.Id && button.ActionId == "check" && button.Text == label && button.IsDisabled != true);
    var shortcut = view.Root.Shortcuts.Single();
    Check(shortcut.Button == ControllerButton.Y && shortcut.ActionId == button.ActionId && shortcut.Label == label);
    Check(!Nodes(view.Root).Any(n => n.ActionId is "sleep" or "restart" or "shutdown"));
}

static async Task Until(Func<bool> ready)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (!ready()) await Task.Delay(10, timeout.Token);
}

static async Task ReadApproval()
{
    var fake = new Fake { Availability = new(false, true, true) };
    var widget = fake.Create(); await Open(widget);
    var normal = JsonSerializer.Serialize(Snapshot(widget));
    var output = Environment.GetEnvironmentVariable("WRAIL_PERMISSION_FIXTURES");
    if (output is { Length: > 0 }) File.WriteAllBytes(Path.Combine(output, "power-ready.json"), SnapshotJson.Serialize(Snapshot(widget)));
    await Close(widget);
    fake.ReadError = "permission_denied"; await Open(widget);
    CheckRecovery(widget, "Allow access");
    if (output is { Length: > 0 }) File.WriteAllBytes(Path.Combine(output, "power.json"), SnapshotJson.Serialize(Snapshot(widget)));
    Check(fake.Requests.Count == 0);
    foreach (var outcome in new[] { WidgetPermissionOutcome.Cancelled, WidgetPermissionOutcome.Denied,
        WidgetPermissionOutcome.Unavailable, WidgetPermissionOutcome.Granted })
    {
        var count = fake.Requests.Count;
        fake.Prompt = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await widget.OnActionAsync(new("check", "power.check"));
        await Until(() => fake.Requests.Count == count + 1);
        await Action(widget, Snapshot(widget).Root.Shortcuts.Single().ActionId);
        Check(fake.Requests.Count == count + 1 && fake.Reads == 2);
        fake.Prompt.SetResult(outcome);
        await Until(() => !Nodes(Snapshot(widget).Root).Any(n => n.Id == "power.check" && n.IsBusy == true));
        if (outcome != WidgetPermissionOutcome.Granted) CheckRecovery(widget, "Allow access");
    }
    await Until(() => JsonSerializer.Serialize(Snapshot(widget)) == normal);
    if (output is { Length: > 0 }) File.WriteAllBytes(Path.Combine(output, "power-granted.json"), SnapshotJson.Serialize(Snapshot(widget)));
    Check(fake.Reads == 3 && fake.Requests.All(ids => ids.SequenceEqual(["system.power.read.v1"])));
    fake.ReadError = "capability_revoked"; await Action(widget, "check");
    CheckRecovery(widget, "Allow access");
    fake.ReadError = null; // External grant
    await Action(widget, "check");
    Check(JsonSerializer.Serialize(Snapshot(widget)) == normal);
    await Close(widget); await Open(widget);
    Check(JsonSerializer.Serialize(Snapshot(widget)) == normal && fake.Commands.Count == 0 && fake.Requests.Count == 4);
    await Close(widget);
}

static async Task LateRead()
{
    var fake = new Fake { ReadError = "permission_denied", CheckGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
    var widget = fake.Create(); await Open(widget);
    var check = Action(widget, "check");
    await Close(widget); fake.ReadError = null; await Open(widget);
    fake.CheckGate.SetResult(); await check;
    Check(fake.Reads == 2 && fake.Requests.Count == 0 && fake.Commands.Count == 0);
    await Close(widget);
    fake.ReadError = "permission_denied";
    fake.Prompt = new(TaskCreationOptions.RunContinuationsAsynchronously);
    await Open(widget); await Action(widget, "check");
    await Until(() => fake.Requests.Count == 1);
    await Close(widget);
    fake.Prompt.SetResult(WidgetPermissionOutcome.Granted);
    fake.ReadError = null;
    await Open(widget);
    Check(fake.Reads == 4 && fake.Commands.Count == 0 && Snapshot(widget).InitialFocusId == "power.sleep");
    await Close(widget);
}

static async Task Failure()
{
    var fake = new Fake { Error = new WidgetCapabilityException("power_denied", "Sensitive native failure") };
    var widget = fake.Create(); await Open(widget); await Action(widget, "restart"); await Action(widget, "confirm.restart");
    var nodes = Nodes(Snapshot(widget).Root).ToArray();
    Check(nodes.Single(x => x.Id == "power.toast").StyleClasses.Contains("wrail-toast--danger"));
    Check(!nodes.Any(x => x.Text?.Contains("Sensitive") == true));
    fake.Error = null; await Action(widget, "sleep"); Check(fake.Commands.SequenceEqual(["sleep"])); await Close(widget);
}

static async Task Authority()
{
    var directory = Path.Combine(Path.GetTempPath(), "wrail-power-test-" + Guid.NewGuid().ToString("N"));
    try
    {
        var native = new FakeNative();
        var provider = new WindowsPowerPlatformBackend(native);
        var simulator = new SimulatedPlatformBrokerBackend();
        await using var backend = new CompositePlatformBrokerBackend(simulator, simulator, power: provider);
        var identity = new BrokerWidgetIdentity("dev.test.power", "dev.test", "default");
        var consent = new ConsentStore(directory);
        await using var broker = new PlatformCapabilityBroker(identity,
            [PlatformCapabilities.PowerReadV1, PlatformCapabilities.PowerControlV1], consent, backend);
        broker.SetLifecycle(BrokerLifecycleState.Interactive);
        long sequence = 0;
        Task Send(string operation, object payload) => broker.ExecuteAsync(new(BrokerJson.ProtocolVersion,
            ++sequence, identity, PlatformCapabilities.PowerControlV1, operation,
            JsonSerializer.SerializeToElement(payload)));
        await Throws<BrokerException>(() => Send(PlatformCapabilities.PowerShutDown, new {}));
        Check(native.Writes == 0);
        await consent.SetDecisionAsync(identity, PlatformCapabilities.PowerControlV1, ConsentDecision.Grant);
        broker.SetLifecycle(BrokerLifecycleState.Visible);
        await Throws<BrokerException>(() => Send(PlatformCapabilities.PowerShutDown, new {}));
        broker.SetLifecycle(BrokerLifecycleState.Interactive);
        await Throws<BrokerException>(() => Send(PlatformCapabilities.PowerShutDown, new { force = true }));
        await Throws<BrokerException>(() => Send("power.invalid", new {})); Check(native.Writes == 0);
        await Send(PlatformCapabilities.PowerRestart, new {}); Check(native.Writes == 1 && native.Flags == 2);
        await consent.SetDecisionAsync(identity, PlatformCapabilities.PowerControlV1, ConsentDecision.Deny);
        await Throws<BrokerException>(() => Send(PlatformCapabilities.PowerSleep, new {})); Check(native.Writes == 1);
    }
    finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
}

static async Task Native()
{
    var fake = new FakeNative(); var provider = new WindowsPowerPlatformBackend(fake);
    Check((await provider.GetPowerAvailabilityAsync(default)).CanSleep && fake.Writes == 0 && !fake.Privileged);
    await provider.ExecutePowerAsync(PowerCommand.ShutDown, default); Check(fake.Flags == 8 && !fake.Privileged);
    await provider.ExecutePowerAsync(PowerCommand.Restart, default); Check(fake.Flags == 2 && !fake.Privileged);
    await provider.ExecutePowerAsync(PowerCommand.Sleep, default); Check(fake.Slept && !fake.Privileged);
    var count = fake.Writes;
    using var canceled = new CancellationTokenSource(); canceled.Cancel();
    await Throws<OperationCanceledException>(() => provider.ExecutePowerAsync(PowerCommand.ShutDown, canceled.Token));
    await Throws<BrokerException>(() => provider.ExecutePowerAsync((PowerCommand)99, default));
    fake.CanSleep = false;
    await Throws<BrokerException>(() => provider.ExecutePowerAsync(PowerCommand.Sleep, default));
    Check(fake.Writes == count);
    fake.Error = new Win32Exception(1314);
    var error = await Throws<BrokerException>(() => provider.ExecutePowerAsync(PowerCommand.Restart, default));
    Check(error.Code == "power_denied" && !fake.Privileged);
    Check(!(await provider.GetPowerAvailabilityAsync(default)).CanShutDown);
    fake.Error = null; await provider.ExecutePowerAsync(PowerCommand.Restart, default);
    // Read-only native probe: tests never invoke real ExitWindowsEx or SetSuspendState.
    var actual = await new WindowsPowerPlatformBackend().GetPowerAvailabilityAsync(default);
    Console.WriteLine($"Windows availability: shutdown={actual.CanShutDown}, restart={actual.CanRestart}, sleep={actual.CanSleep}");
}

static async Task Assets()
{
    var root = Path.Combine(Environment.CurrentDirectory, "src/FirstPartyWidgets/PowerWidget");
    var manifest = ManifestJson.Deserialize(await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json")));
    Check(WidgetManifestValidator.Validate(manifest).Count == 0);
    Check(manifest.Presentation.PackageIcon?.AssetId == "power.shutdown");
    var widget = new Fake().Create();
    await Open(widget);
    Check(Nodes(Snapshot(widget).Root).Single(node => node.Id == "power.shutdown.icon").PackageIcon?.AssetId == "power.shutdown");
    await Close(widget);
    foreach (var asset in manifest.IconAssets.Values)
    {
        var normalized = SvgIconNormalizer.Normalize(await File.ReadAllBytesAsync(Path.Combine(root, asset.Path)));
        Check(normalized.Bytes.Length > 0);
    }
    Check(manifest.Permissions.SequenceEqual(["system.power.read.v1"]));
    Check(manifest.OptionalPermissions.SequenceEqual(["system.power.control.v1"]));
    var compiled = WrssThemeCompiler.Compile(WrssPackageLoader.LoadFile(Path.Combine(root, "styles/default.wrss"),
        Path.Combine(root, "styles")));
    Check(compiled.IsValid, string.Join("\n", compiled.Diagnostics));
    Check(compiled.Theme!.Resolve(new WrssElement("stack", StyleClasses: new HashSet<string> { "power-widget" })).Get("background")?.Text == "transparent");
    Check(compiled.Theme.Resolve(new WrssElement("action-surface", StyleClasses: new HashSet<string> { "power-option" })).Get("background")?.Text != "transparent");
}

static async ValueTask Action(PowerWidget widget, string action)
{
    if (action is "shutdown" or "restart")
    {
        var view = widget.RenderSnapshot("power.test", widget.Revision + 1);
        await widget.OnControllerInputAsync(new(ControllerButton.A, ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget, "power." + action, SnapshotSequence: view.Sequence,
            ActiveInputScopeId: view.ActiveInputScopeId));
        await WidgetTestHost.WaitForActionsAsync(widget);
    }
    else await widget.OnActionAsync(new(action, "power.test"));
}
static Task Open(PowerWidget widget) => WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible).AsTask();
static Task Close(PowerWidget widget) => WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background).AsTask();
static ViewSnapshot Snapshot(PowerWidget widget) => widget.Render().CreateSnapshot("power.test", 1);
static IEnumerable<ViewNode> Nodes(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(Nodes));
static void Check(bool condition, string message = "Power assertion failed") { if (!condition) throw new Exception(message); }
static async Task<T> Throws<T>(Func<Task> run) where T : Exception
{
    try { await run(); } catch (T error) { return error; }
    throw new Exception("Expected " + typeof(T).Name);
}

file sealed class Fake
{
    public WidgetPowerAvailability Availability = new(true, true, true);
    public string? ReadError;
    public int Reads;
    public TaskCompletionSource? CheckGate;
    public TaskCompletionSource<WidgetPermissionOutcome>? Prompt;
    public System.Collections.Concurrent.ConcurrentQueue<string[]> Requests = new();
    public Exception? Error;
    public TaskCompletionSource<WidgetCapabilityAcknowledgement>? Pending;
    public List<string> Commands = [];
    private ValueTask<WidgetCapabilityAcknowledgement> Send(string command)
    {
        if (Error is not null) throw Error;
        Commands.Add(command);
        return Pending is null ? ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true)) : new(Pending.Task);
    }
    public PowerWidget Create() => WidgetTestHost.Attach(new PowerWidget(), new WidgetTestHostServicesBuilder()
        .WithHandler(WidgetPermissionCapabilities.Check, async (query, _) =>
        {
            if (CheckGate is not null) await CheckGate.Task;
            return new WidgetPermissionStatuses(query.CapabilityIds.Select(id => new WidgetPermissionStatus(id,
                id == "system.power.read.v1" && ReadError == "permission_denied"
                    ? WidgetPermissionState.Denied : WidgetPermissionState.Granted)).ToArray());
        })
        .WithHandler(WidgetPermissionCapabilities.Request, async (query, token) =>
        {
            Requests.Enqueue(query.CapabilityIds.ToArray());
            var outcome = await Prompt!.Task.WaitAsync(token);
            if (outcome == WidgetPermissionOutcome.Granted) ReadError = null;
            return new WidgetPermissionRequestState(outcome);
        })
        .WithHandler(WidgetPowerCapabilities.Get, (_, _) =>
        {
            Interlocked.Increment(ref Reads);
            if (ReadError is not null) throw new WidgetCapabilityException(ReadError, "untrusted");
            return ValueTask.FromResult(Availability);
        })
        .WithHandler(WidgetPowerCapabilities.ShutDown, (_, _) => Send("shutdown"))
        .WithHandler(WidgetPowerCapabilities.Restart, (_, _) => Send("restart"))
        .WithHandler(WidgetPowerCapabilities.Sleep, (_, _) => Send("sleep")).Build());
}

file sealed class FakeNative : IPowerNative
{
    public bool CanSleep { get; set; } = true;
    public bool Privileged;
    public bool Slept;
    public uint Flags;
    public int Writes;
    public Exception? Error;
    public void WithShutdownPrivilege(Action action)
    {
        Privileged = true;
        try { if (Error is not null) throw Error; action(); }
        finally { Privileged = false; }
    }
    public void ExitWindows(uint flags, uint reason)
    {
        if (!Privileged || (flags != 2 && flags != 8) || reason != 0x80040000) throw new Exception("Unsafe native call");
        Flags = flags; Writes++;
    }
    public void Sleep() { if (!Privileged) throw new Exception("No privilege"); Slept = true; Writes++; }
}
