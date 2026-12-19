using System.Text.Json;
using WidgetRail.FirstPartyWidgets.PerformanceMonitor;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

var tests = new (string Name, Func<Task> Run)[]
{
    ("Production manifest admits the implemented compact pin", ManifestPin),
    ("Monitor and compact pin are valid controller surfaces with unavailable distinct from zero", Presentation),
    ("FPS enablement is explicit and button focus survives its busy state", Enablement),
    ("Missing FPS access asks on action, and only approval starts the collector", PermissionContinuation),
    ("Missing monitoring access is explained at the top and denial never samples", MissingMonitoringAccess),
    ("Enable monitoring resumes only after approval without enabling FPS", MonitoringAccessApproval),
    ("Errors and collector failures appear beside the top refresh control", TopStatus),
    ("An older periodic read cannot undo a newly admitted FPS action", StaleRead),
    ("Correction uses opaque target IDs and automatic selection can be restored", Selection),
    ("Manual application selection survives reopening before fresh readings", ReopenSelection),
    ("Manual application selection survives read failures and reconciles a closed target", FailedReadSelection),
    ("Hidden monitor stops polling and stale lifecycle results are cancelled", Lifecycle),
    ("Tall card aligns timed plots without bridging missing samples", CardPlot),
    ("Live tile publishes CPU and GPU only during active sampling", RailPresentation),
    ("SDK rejects malformed and nonfinite metrics", Malformed),
    ("Broker scopes targets and gates FPS control behind interactive consent", BrokerAuthority),
    ("Graphs preserve gaps, reject malformed data and require native protocol support", GraphContract),
    ("Graph empty states reflect FPS availability independently of system usage", EmptyStates),
    ("Stopping FPS clears frame history and statistics without clearing system samples", StopHistory),
    ("Frame statistics reach the main view and compact read-only pin", StatisticsPresentation),
};
var failed = 0;
foreach (var test in tests)
{
    try { await test.Run(); Console.WriteLine("PASS " + test.Name); }
    catch (Exception error)
    {
        failed++; Console.Error.WriteLine("FAIL " + test.Name + ": " + error);
        if (error is ProtocolValidationException validation) Console.Error.WriteLine(JsonSerializer.Serialize(validation.Errors));
    }
}
Console.WriteLine($"{tests.Length - failed}/{tests.Length} tests passed.");
return failed == 0 ? 0 : 1;

static Task ManifestPin()
{
    var root = new DirectoryInfo(AppContext.BaseDirectory);
    while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "FirstPartyWidgets", "PerformanceMonitorWidget", "manifest.json"))) root = root.Parent;
    if (root is null) throw new Exception("Repository manifest was not found");
    using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "src", "FirstPartyWidgets", "PerformanceMonitorWidget", "manifest.json")));
    Check(json.RootElement.TryGetProperty("pinningSupported", out var pinning) && pinning.GetBoolean(), "The host would reject the compact pin");
    return Task.CompletedTask;
}
static ViewSnapshot Snapshot(PerformanceMonitorWidget widget) => widget.Render().CreateSnapshot("performance-test", 1);
static IEnumerable<ViewNode> Walk(ViewNode node) => new[] { node }.Concat(node.Children.SelectMany(Walk));
static ViewNode Node(PerformanceMonitorWidget widget, string id) => Walk(Snapshot(widget).Root).Single(n => n.Id == id);
static async Task Activate(PerformanceMonitorWidget widget)
{
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    await Until(() => Node(widget, "performance.app").Text == "Game");
}
static Task Hide(PerformanceMonitorWidget widget) => WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background).AsTask();
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task Until(Func<bool> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    while (!condition()) await Task.Delay(10, timeout.Token);
}
static async Task Presentation()
{
    var fake = new Fake(); var widget = fake.Create(); await Activate(widget);
    try
    {
        var snapshot = Snapshot(widget);
        Check(WinUiPresentationContract.Validate(snapshot).Count == 0 && ViewSnapshotValidator.Validate(snapshot).Count == 0,
            string.Join("; ", ViewSnapshotValidator.Validate(snapshot)));
        Check(snapshot.PinnedLayouts.Count == 1, "Missing compact pin");
        Check(snapshot.Surface?.Appearance == WidgetSurfaceAppearance.DesktopAcrylic, "Dashboard must request desktop acrylic");
        Check(snapshot.ProtocolVersion == ProtocolConstants.LineGraphEmptyTextVersion, "Dashboard must declare authored graph empty-state protocol support");
        Check(snapshot.PinnedLayouts[0].Surface?.Appearance == WidgetSurfaceAppearance.Theme, "Compact pin must retain its plain surface");
        Check(snapshot.Root.StyleClasses.Contains("performance-dashboard") &&
            !snapshot.PinnedLayouts[0].Root!.StyleClasses.Contains("performance-dashboard"), "Transparent dashboard styling must not reach the pin");
        Check(!Walk(snapshot.PinnedLayouts[0].Root!).Any(n => n.IsFocusable), "Pinned display still contains actions");
        Check(Walk(snapshot.Root).Count(n => n.Kind == ViewNodeKind.LineGraph) == 6, "Missing live graphs");
        Check(Node(widget, "performance.fps.metric.value").Text == "—", "Unknown FPS shown as zero");
        Check(Node(widget, "performance.gpu.value").Text == "0%", "Measured zero shown as unavailable");
        Check(fake.Enables == 0, "Read requested UAC");
    }
    finally { await Hide(widget); }
}
static async Task Enablement()
{
    var fake = new Fake { EnableGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
    var widget = fake.Create(); await Activate(widget);
    try
    {
        var operation = widget.OnActionAsync(new("performance.fps", "performance.fps.control")).AsTask();
        await Until(() => fake.Enables == 1);
        Check(Node(widget, "performance.fps.control").IsBusy == true && Node(widget, "performance.fps.control").IsDisabled != true,
            "Enablement removed controller focus");
        fake.EnableGate.TrySetResult(); await operation;
        Check(Node(widget, "performance.fps.control").Id == "performance.fps.control", "FPS control replaced its identity");
    }
    finally { fake.EnableGate.TrySetResult(); await Hide(widget); }
}
static async Task Selection()
{
    var fake = new Fake(); var widget = fake.Create(); await Activate(widget);
    try
    {
        await widget.OnActionAsync(new("performance.target.target-b", "performance.target"));
        Check(fake.Requested == "target-b", "Selected target not forwarded");
        await widget.OnActionAsync(new("performance.auto", "performance.target"));
        Check(fake.Requested is null, "Automatic mode not restored");
    }
    finally { await Hide(widget); }
}
static void SelectedApplication(PerformanceMonitorWidget widget, string expected)
{
    var snapshot = Snapshot(widget);
    Check(ViewSnapshotValidator.Validate(snapshot).Count == 0 && WinUiPresentationContract.Validate(snapshot).Count == 0,
        "Application selection produced an invalid presentation");
    var options = Walk(snapshot.Root).Single(node => node.Id == "performance.target").SelectOptions;
    Check(options.Single(option => option.IsSelected).Id == expected, "Application selection changed unexpectedly");
}
static async Task ReopenSelection()
{
    var fake = new Fake(); var widget = fake.Create(); await Activate(widget);
    try
    {
        await widget.OnActionAsync(new("performance.target.target-b", "performance.target"));
        await Hide(widget);
        fake.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        SelectedApplication(widget, "target-b");
        Check(Node(widget, "performance.cpu.value").Text == "—", "Reopening displayed stale readings as current");
        fake.ReadGate.TrySetResult();
        await Until(() => Node(widget, "performance.cpu.value").Text != "—");
        SelectedApplication(widget, "target-b");
    }
    finally { fake.ReadGate?.TrySetResult(); await Hide(widget); }
}
static async Task FailedReadSelection()
{
    var fake = new Fake(); var widget = fake.Create(); await Activate(widget);
    try
    {
        await widget.OnActionAsync(new("performance.target.target-b", "performance.target"));
        fake.FailRead = true;
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        SelectedApplication(widget, "target-b");
        Check(Node(widget, "performance.cpu.value").Text == "—", "Read failure retained stale readings");
        fake.FailRead = false;
        fake.Sample = fake.Sample with { Targets = [fake.Sample.Targets[0]] };
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        SelectedApplication(widget, "auto");
        Check(Node(widget, "performance.target").SelectOptions.All(option => option.Id != "target-b"),
            "Closed application remained in the refreshed picker");
    }
    finally { await Hide(widget); }
}
static Task GraphContract()
{
    var graph = new LineGraphDefinition([new(-60, 10), new(-30, null), new(0, 20)], -60, 0, 0, 100, "%");
    var snapshot = new WidgetView(UI.LineGraph("CPU usage", graph, "test.graph")).CreateSnapshot("graph-test", 1);
    Check(snapshot.ProtocolVersion == ProtocolConstants.LineGraphVersion && !snapshot.Root.IsFocusable, "Graph focus or version is wrong");
    Check(WinUiPresentationContract.Validate(snapshot).Count == 0 && snapshot.Root.Graph!.Points[1].Value is null, "Gap lost in protocol");
    Check(ViewSnapshotValidator.Validate(snapshot with { ProtocolVersion = 77 }).Any(e => e.Code == "feature_requires_version"), "Old host admitted graph");
    foreach (var invalid in new[] {
        graph with { EmptyText = " " }, graph with { EmptyText = new string('x', 161) }, graph with { EmptyText = "off\nnow" },
        graph with { Points = [new(0, double.NaN)] }, graph with { Points = [new(0, double.PositiveInfinity)] },
        graph with { Points = [new(-1, 1), new(-2, 2)] }, graph with { Points = [new(0, 101)] },
        graph with { Points = [new(0, 1), new(0, 2)] }, graph with { XMaximum = -60 },
        graph with { Points = Enumerable.Range(0, 121).Select(i => new GraphPoint(-60 + i / 2d, 1)).ToArray() } })
        Check(!invalid.IsWellFormed(), "Invalid graph accepted");
    var labeled = new WidgetView(UI.LineGraph("FPS", graph with { EmptyText = "FPS collection is off" }, "test.graph")).CreateSnapshot("graph-test", 2);
    Check(labeled.ProtocolVersion == ProtocolConstants.LineGraphEmptyTextVersion &&
        ViewSnapshotValidator.Validate(labeled).Count == 0, "Authored empty text did not upgrade its protocol");
    Check(ViewSnapshotValidator.Validate(labeled with { ProtocolVersion = ProtocolConstants.LineGraphEmptyTextVersion - 1 })
        .Any(e => e.Code == "feature_requires_version"), "Old host admitted authored graph empty text");
    Check(SnapshotJson.Deserialize(SnapshotJson.Serialize(labeled)).Root.Graph!.EmptyText == "FPS collection is off", "Empty text did not round-trip");
    var forged = snapshot with { Root = snapshot.Root with { Kind = ViewNodeKind.Text } };
    Check(ViewSnapshotValidator.Validate(forged).Any(e => e.Code == "invalid_graph_owner"), "Graph attached to another element");
    Check(PresentationPropertyMetadata.Impact(PresentationProperty.Graph) ==
        (PresentationPropertyImpact.Paint | PresentationPropertyImpact.Accessibility), "Graph sample update unnecessarily changes input/layout authority");
    return Task.CompletedTask;
}
static async Task EmptyStates()
{
    var fake = new Fake(); var widget = fake.Create(); await Activate(widget);
    try
    {
        foreach (var (state, text) in new[] {
            ("not-enabled", "FPS collection is off"), ("declined", "FPS collection is off"),
            ("enabling", "Starting FPS collection…"), ("warming", "Starting FPS collection…"),
            ("no-target", "Select an application"), ("no-frames", "Waiting for frames…"),
            ("collecting", "Waiting for frames…"), ("failed", "FPS unavailable"), ("permission-required", "FPS unavailable") })
        {
            fake.Sample = fake.Sample with { FpsState = state };
            await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
            Check(Node(widget, "performance.fps.graph").Graph!.EmptyText == text &&
                Node(widget, "performance.frame.graph").Graph!.EmptyText == text, "Incorrect empty text for " + state);
            Check(Node(widget, "performance.cpu.graph").Graph!.Points.Any(p => p.Value == 10), "FPS state discarded system samples");
            Check(Node(widget, "performance.gpu.graph").Graph!.Points.Any(p => p.Value == 0), "Zero usage must remain a measured value");
        }
        fake.FailRead = true;
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        Check(Node(widget, "performance.fps.graph").Graph!.EmptyText == "FPS unavailable", "Read failure incorrectly says collecting");
    }
    finally { await Hide(widget); }
}
static async Task StopHistory()
{
    var fake = new Fake();
    fake.Sample = fake.Sample with { FpsState = "collecting", FramesPerSecond = 120, FrameStatistics = new(100, 50, 10, 20, 5000, 50) };
    var widget = fake.Create(); await Activate(widget);
    try
    {
        Check(Node(widget, "performance.fps.graph").Graph!.Points.Any(p => p.Value == 120), "Fixture must start with frame history");
        await widget.OnActionAsync(new("performance.fps", "performance.fps.control"));
        Check(Node(widget, "performance.fps.graph").Graph!.Points.Count == 0 &&
            Node(widget, "performance.frame.graph").Graph!.Points.Count == 0, "Stopped FPS retained active-looking graphs");
        Check(Node(widget, "performance.average.value").Text == "—" && Node(widget, "performance.low.value").Text == "—", "Stopped FPS retained statistics");
        Check(Node(widget, "performance.cpu.graph").Graph!.Points.Any(p => p.Value == 10), "Stop cleared independent system history");
        fake.Sample = fake.Sample with { FpsState = "not-enabled", FramesPerSecond = null, FrameStatistics = null };
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        await widget.OnActionAsync(new("performance.fps", "performance.fps.control"));
        Check(Node(widget, "performance.fps.graph").Graph!.Points.All(p => p.Value is null), "Reenable revived previous capture history");
        // A fresh enabled epoch can publish values even inside the normal sampling throttle.
        fake.Sample = fake.Sample with { FpsState = "collecting", FramesPerSecond = 60 };
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        Check(Node(widget, "performance.fps.graph").Graph!.Points.Last().Value == 60 &&
            !Node(widget, "performance.fps.graph").Graph!.Points.Any(p => p.Value == 120), "New capture joined old frame history");
        // A collector stopped outside this widget must also invalidate its application history.
        fake.Sample = fake.Sample with { FpsState = "not-enabled", FramesPerSecond = null };
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        fake.Sample = fake.Sample with { FpsState = "collecting", FramesPerSecond = 45 };
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        Check(Node(widget, "performance.fps.graph").Graph!.Points.Last().Value == 45 &&
            !Node(widget, "performance.fps.graph").Graph!.Points.Any(p => p.Value == 60), "External collector restart joined old frame history");
    }
    finally { await Hide(widget); }
}
static async Task StatisticsPresentation()
{
    var fake = new Fake();
    fake.Sample = fake.Sample with { FpsState = "collecting", FramesPerSecond = 120,
        FrameStatistics = new(100, 50, 10, 20, 5000, 50) };
    var widget = fake.Create(); await Activate(widget);
    try
    {
        Check(Node(widget, "performance.average.value").Text == "100", "Average missing");
        Check(Node(widget, "performance.low.value").Text == "50", "Low missing");
        Check(Node(widget, "performance.frame.graph").Graph!.Points.Last().Value == 20, "Frame spike missing");
        fake.Sample = fake.Sample with { SelectedTargetId = "target-b", FramesPerSecond = 60, FrameStatistics = null };
        await Task.Delay(1000);
        await widget.OnActionAsync(new("performance.target.target-b", "performance.target"));
        var points = Node(widget, "performance.fps.graph").Graph!.Points;
        Check(points.Last().Value == 60 && points.Take(points.Count - 1).All(p => p.Value is null), "Another application's history remained visible");
    }
    finally { await Hide(widget); }
}
static async Task StaleRead()
{
    var fake = new Fake(); var widget = fake.Create(); await Activate(widget);
    try
    {
        fake.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var before = fake.Reads;
        await Until(() => fake.Reads > before);
        await widget.OnActionAsync(new("performance.fps", "performance.fps.control"));
        Check(Node(widget, "performance.fps.control").IsBusy == true, "Enable state was not published");
        fake.ReadGate.TrySetResult();
        await Task.Delay(100);
        Check(Node(widget, "performance.fps.control").IsBusy == true, "Stale read reverted the enable state");
    }
    finally { fake.ReadGate?.TrySetResult(); await Hide(widget); }
}
static async Task Lifecycle()
{
    var fake = new Fake(); var widget = fake.Create(); await Activate(widget); await Hide(widget);
    var reads = fake.Reads; await Task.Delay(1200); Check(fake.Reads == reads, "Hidden widget kept sampling");
    fake.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    await Until(() => fake.Reads > reads);
    await Hide(widget).WaitAsync(TimeSpan.FromSeconds(2));
    fake.ReadGate.TrySetResult();
}
static Task CardPlot()
{
    var samples = new GraphPoint[] { new(-16, 0), new(-15, 50), new(-13, null), new(-8, 100), new(0, 0) };
    ViewNode Data(GraphPoint[] points) => new WidgetView(PerformanceMonitorWidget.HistoryPlot("CPU",
        new(points, -16, 0, 0, 100, "%"), "history")).CreateSnapshot("history.test", 1).Root;
    var card = Data(samples).Drawing!;
    var trace = card.Layers.Single(l => l.Id == "trace").Commands!;
    var area = card.Layers.Single(l => l.Id == "area").Commands!;
    Check(trace.Count == 4 && trace[2] == new DrawingCommand(DrawingVerb.Move, 76, 3) &&
        trace[0].Y == trace[^1].Y && area.Count(c => c.Verb == DrawingVerb.Close) == 2,
        "CPU/GPU traces must retain sample positions, zeroes and missing intervals");
    Check(card.Layers.Last() is { Id: "latest", X: 146.5, Y: 20.5 } &&
        Data([.. samples[..^1], new(0, null)]).Drawing!.Layers.All(l => l.Id != "latest"),
        "Missing latest sample retained its marker");
    Check(Data([]).Kind == ViewNodeKind.LineGraph && Data([new(0, 0)]).Drawing!.Layers.Single().Id == "latest",
        "Empty history or lone sample lost");
    return Task.CompletedTask;
}

static async Task RailPresentation()
{
    var fake = new Fake();
    var widget = fake.Create();
    await Activate(widget);
    try
    {
        await Until(() => fake.Reports.Any(a => a.Icon?.WideWidth == 152));
        var icon = fake.Reports.Last(a => a.Icon?.WideWidth == 152).Icon!;
        if (Environment.GetEnvironmentVariable("WRAIL_PERFORMANCE_ICON_OUTPUT") is { Length: > 0 } path)
        {
            // Exercise real history collection and updates without reading the machine.
            foreach (var load in new[] { 34, 29, 57, 69, 62, 44, 25, 39, 57, 54, 65, 80, 74, 52, 60, 68 })
            {
                var before = fake.Samples;
                fake.Sample = fake.Sample with { GpuPercent = load, CpuPercent = 12 + (load * 7 % 29) };
                await Until(() => fake.Samples > before);
            }
            await Until(() => fake.Reports.Last().Icon?.AccessibleName.Contains("GPU 68%") == true);
            icon = fake.Reports.Last().Icon!;
            WidgetRail.Tests.RendererFixtureExporter.Write(path, icon.ToSnapshot(),
                WidgetRail.Tests.RendererFixtureExporter.CompileTheme(Path.Combine(AppContext.BaseDirectory, "styles"), "default.wrss"));
        }
        Check(icon.TallRoot?.Children.Count(n => n.Drawing?.Layers.Last().Id == "latest") == 2 && icon.PreferredHeight == 116, "Missing desktop history");
        Check(icon.IsValid() && icon.WideRoot?.Children.Count(n => n.Graph != null) == 2, "Missing history");
        Check(icon.WideRoot!.Children.Any(n => n.Text?.StartsWith("CPU ") == true), "CPU absent");
        Check(icon.WideRoot!.Children.Any(n => n.Text?.StartsWith("GPU ") == true), "GPU absent");
        fake.Sample = fake.Sample with { GpuPercent = null, CpuPercent = 31 };
        await Until(() => fake.Reports.Last().Icon is { AccessibleName: "CPU 31%", TallRoot.Children.Count: 2 });
        fake.Sample = fake.Sample with { GpuPercent = 72, CpuPercent = null };
        await Until(() => fake.Reports.Last().Icon is { AccessibleName: "GPU 72%", TallRoot.Children.Count: 2 });
        fake.Sample = fake.Sample with { GpuPercent = null, CpuPercent = null };
        await Until(() => fake.Reports.Last().Icon == null);
    }
    finally { await Hide(widget); }
    Check(fake.Reports.Last().Icon == null, "Hidden widget left a stale sample");
}
static async Task Malformed()
{
    var fake = new Fake();
    var services = fake.Client();
    fake.Sample = fake.Sample with { CpuPercent = double.NaN };
    try { await services.Performance.GetAsync(); throw new Exception("Malformed metric accepted"); }
    catch (WidgetCapabilityException error) { Check(error.ErrorCode == "malformed_response", "Unexpected validation result"); }
}
static async Task BrokerAuthority()
{
    var root = Path.Combine(Path.GetTempPath(), "performance-broker-" + Guid.NewGuid().ToString("N"));
    try
    {
        var identity = new BrokerWidgetIdentity("dev.test.performance", "dev.test", "one");
        var consent = new ConsentStore(root);
        var caps = new[] { PlatformCapabilities.PerformanceReadV1, PlatformCapabilities.PerformanceFpsControlV1 };
        var backend = new SimulatedPlatformBrokerBackend
        {
            Performance = new(DateTimeOffset.UtcNow, 10, 0, 100, 1000, 0, 60, "collecting", "private-native-id", [new("private-native-id", "Game", "Game")]),
        };
        await using var broker = new PlatformCapabilityBroker(identity, caps, consent, backend);
        broker.SetLifecycle(BrokerLifecycleState.Visible);
        long sequence = 0;
        Task<JsonElement> Send(string cap, string operation, object value) => broker.ExecuteAsync(new(BrokerJson.ProtocolVersion,
            ++sequence, identity, cap, operation, JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web))));
        try { await Send(caps[0], PlatformCapabilities.PerformanceGet, new PerformanceRequest()); throw new Exception("Missing consent accepted"); }
        catch (BrokerException) { }
        await consent.SetDecisionAsync(identity, caps[0], ConsentDecision.Grant);
        var response = await Send(caps[0], PlatformCapabilities.PerformanceGet, new PerformanceRequest());
        Check(!response.GetRawText().Contains("private-native-id"), "Native target identity leaked");
        var snapshot = response.Deserialize<PerformanceSnapshot>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        await Send(caps[0], PlatformCapabilities.PerformanceGet, new PerformanceRequest(snapshot.SelectedTargetId));
        Check(backend.PerformanceTargetRequested == "private-native-id", "Opaque target was not resolved");
        await consent.SetDecisionAsync(identity, caps[1], ConsentDecision.Grant);
        try { await Send(caps[1], PlatformCapabilities.PerformanceEnableFps, new { }); throw new Exception("Background-like control accepted"); }
        catch (BrokerException) { }
        Check(backend.PerformanceEnableRequests == 0, "UAC requested from noninteractive lifecycle");
        broker.SetLifecycle(BrokerLifecycleState.Interactive);
        await Send(caps[1], PlatformCapabilities.PerformanceEnableFps, new { });
        Check(backend.PerformanceEnableRequests == 1, "Interactive request did not reach provider");
    }
    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
}

static async Task PermissionContinuation()
{
    var fake = new Fake { Granted = false }; var widget = fake.Create(); await Activate(widget);
    try
    {
        Check(fake.PermissionRequests == 0, "Activation requested permission");
        await widget.OnActionAsync(new("performance.fps", "performance.fps"));
        await Until(() => fake.PermissionRequests == 1);
        Check(fake.Enables == 0, "Denied action started the collector");
        await Until(() => Walk(Snapshot(widget).Root).Any(node => node.Text?.Contains("Access was not allowed") == true));
        fake.PermissionOutcome = WidgetPermissionOutcome.Granted;
        await widget.OnActionAsync(new("performance.fps", "performance.fps"));
        await Until(() => fake.Enables == 1);
        Check(fake.PermissionRequests == 2, "Approved action did not resume exactly once");
    }
    finally { await Hide(widget); }
}

static async Task MissingMonitoringAccess()
{
    var fake = new Fake { ReadGranted = false }; var widget = fake.Create();
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    try
    {
        await Until(() => Walk(Snapshot(widget).Root).Any(n => n.Id == "performance.access"));
        var snapshot = Snapshot(widget); var notice = snapshot.Root.Children[1];
        if (Environment.GetEnvironmentVariable("WRAIL_PERMISSION_FIXTURES") is { Length: > 0 } fixtureOutput)
            File.WriteAllBytes(Path.Combine(fixtureOutput, "monitor.json"), SnapshotJson.Serialize(snapshot));
        Check(snapshot.InitialFocusId == "performance.access" && notice.Id == "performance.access.notice" &&
            Walk(notice).Any(n => n.Id == "performance.status") && Walk(notice).Any(n => n.ActionId == "performance.access"),
            "Permission explanation and action are not adjacent above monitoring controls");
        Check(Node(widget, "performance.access").Text == "Enable monitoring" &&
            Node(widget, "performance.access").StyleClasses.Contains("performance-enable"), "Missing themed permission action");
        Check(fake.PermissionRequests == 0 && fake.Samples == 0, "Activation prompted or sampled without access");
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        Check(fake.PermissionRequests == 0 && fake.Samples == 0, "Refresh secretly requested access");
        await widget.OnActionAsync(new("performance.access", "performance.access"));
        await Until(() => Node(widget, "performance.status").Text!.Contains("Access was not allowed"));
        await Task.Delay(1100);
        Check(Node(widget, "performance.status").Text!.Contains("Access was not allowed") && fake.Samples == 0 && fake.Enables == 0,
            "Denied access sampled data or lost its visible explanation");
        Check(fake.LastPermissionIds.SequenceEqual(new[] { "system.performance.read.v1" }), "Monitoring asks for unrelated FPS control");
    }
    finally { await Hide(widget); }
}
static async Task MonitoringAccessApproval()
{
    var fake = new Fake { ReadGranted = false, PermissionOutcome = WidgetPermissionOutcome.Granted,
        PermissionGate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
    var widget = fake.Create(); await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    try
    {
        await Until(() => Walk(Snapshot(widget).Root).Any(n => n.Id == "performance.access"));
        await widget.OnActionAsync(new("performance.access", "performance.access"));
        await Until(() => fake.PermissionRequests == 1);
        Check(Node(widget, "performance.access").IsBusy == true && Node(widget, "performance.access").IsDisabled != true,
            "Pending consent removed the action or its focus");
        Check(fake.Samples == 0 && fake.Enables == 0, "Read or FPS started before consent completed");
        fake.PermissionGate.TrySetResult();
        await Until(() => fake.Samples > 0 && !Walk(Snapshot(widget).Root).Any(n => n.Id == "performance.access"));
        Check(fake.Enables == 0 && Node(widget, "performance.fps.graph").Graph!.EmptyText == "FPS collection is off",
            "Monitoring approval silently enabled FPS or changed its disabled state");
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        Check(fake.PermissionRequests == 1, "Granted refresh prompted again");
        var normal = Walk(Snapshot(widget).Root).Select(n => n.Id).ToArray();
        fake.ReadDenial = "capability_revoked";
        fake.ReadGranted = false;
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        Check(Snapshot(widget).InitialFocusId == "performance.access" && fake.PermissionRequests == 1,
            "Revoked monitoring didn't offer recovery or prompted on refresh");
        await widget.OnActionAsync(new("performance.access", "performance.access"));
        await Until(() => Walk(Snapshot(widget).Root).Select(n => n.Id).SequenceEqual(normal));
        Check(fake.PermissionRequests == 2 && fake.Enables == 0 && fake.LastPermissionIds.SequenceEqual(["system.performance.read.v1"]),
            "Regrant didn't restore the read-only view");
    }
    finally { fake.PermissionGate.TrySetResult(); await Hide(widget); }
}
static async Task TopStatus()
{
    var fake = new Fake(); var widget = fake.Create(); await Activate(widget);
    try
    {
        Check(!Walk(Snapshot(widget).Root).Any(n => n.Id == "performance.access"), "Granted access still shows a permission prompt");
        fake.FailRead = true; await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        var snapshot = Snapshot(widget);
        Check(snapshot.Root.Children[0].Id == "performance.header" &&
            Walk(snapshot.Root.Children[0]).Any(n => n.Id == "performance.refresh") &&
            snapshot.Root.Children[1].Id == "performance.status" &&
            Node(widget, "performance.status").StyleClasses.Contains("performance-error"), "Read failure or retry is below the graphs");
        fake.FailRead = false; fake.Sample = fake.Sample with { FpsState = "missing" };
        await widget.OnActionAsync(new("performance.refresh", "performance.refresh"));
        Check(Node(widget, "performance.status").Text!.Contains("failed its integrity check") &&
            Snapshot(widget).Root.Children[1].Id == "performance.status" &&
            Node(widget, "performance.status").StyleClasses.Contains("performance-error"), "Collector failure was hidden or reworded");
    }
    finally { await Hide(widget); }
}

file sealed class Fake
{
    public int Reads, Enables, Samples;
    public bool Granted = true;
    public bool ReadGranted = true;
    public string ReadDenial = "permission_denied";
    public bool FailRead;
    public int PermissionRequests;
    public WidgetPermissionOutcome PermissionOutcome = WidgetPermissionOutcome.Denied;
    public string? Requested;
    public string[] LastPermissionIds = [];
    public TaskCompletionSource? EnableGate, ReadGate, PermissionGate;
    public WidgetPerformanceSnapshot Sample = new(DateTimeOffset.UtcNow, 10, 0, 2L << 30, 8L << 30, 0, null,
        "not-enabled", "target-a", [new("target-a", "Game", "Game window"), new("target-b", "Editor", "Document")]);
    public readonly System.Collections.Concurrent.ConcurrentQueue<WidgetActivity> Reports = new();
    public WidgetHostServices Client() => new WidgetTestHostServicesBuilder()
        .WithHandler(WidgetActivityCapabilities.Report, (activity, _) =>
        {
            Reports.Enqueue(activity);
            return ValueTask.FromResult(new WidgetActivityReceipt(true));
        })
            .WithHandler(WidgetPermissionCapabilities.Check, (query, _) => ValueTask.FromResult(
                new WidgetPermissionStatuses(query.CapabilityIds.Select(id => new WidgetPermissionStatus(id, (id == "system.performance.read.v1" ? ReadGranted : Granted) ? WidgetPermissionState.Granted : WidgetPermissionState.NotDecided)).ToArray())))
        .WithHandler(WidgetPermissionCapabilities.Request, async (query, token) =>
        {
            PermissionRequests++; LastPermissionIds = query.CapabilityIds.ToArray();
            if (PermissionGate is { } permission) await permission.Task.WaitAsync(token);
            if (PermissionOutcome == WidgetPermissionOutcome.Granted)
            {
                if (query.CapabilityIds.Contains("system.performance.read.v1")) ReadGranted = true;
                if (query.CapabilityIds.Contains("system.performance.fps.control.v1")) Granted = true;
            }
            return new WidgetPermissionRequestState(PermissionOutcome);
        })
        .WithHandler(WidgetPerformanceCapabilities.Get, async (request, token) =>
        {
            Requested = request.TargetId; Interlocked.Increment(ref Reads);
            if (!ReadGranted) throw new WidgetCapabilityException(ReadDenial, "Fixture access denied.");
            if (ReadGate is { } read) await read.Task.WaitAsync(token);
            if (FailRead) throw new WidgetCapabilityException("unavailable", "Fixture read failed.");
            Interlocked.Increment(ref Samples); return Sample;
        })
        .WithHandler(WidgetPerformanceCapabilities.EnableFps, async (_, token) =>
        {
            Interlocked.Increment(ref Enables);
            if (EnableGate is { } gate) await gate.Task.WaitAsync(token);
            return new WidgetPerformanceEnableResult("enabling");
        })
        .WithHandler(WidgetPerformanceCapabilities.DisableFps, (_, _) => ValueTask.FromResult(new WidgetPerformanceEnableResult("not-enabled")))
        .Build();
    public PerformanceMonitorWidget Create() => WidgetTestHost.Attach(new PerformanceMonitorWidget(), Client());
}
