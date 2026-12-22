using System.Security.Cryptography;
using WidgetRail.WidgetCatalog;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;
using WidgetRail.WindowsCommunityProvider;

internal static class ReplayUiFixture
{
    internal static async Task SeedBatchGalleryAsync(string directory, string png)
    {
        var root = Path.GetFullPath(directory);
        if (Directory.Exists(root)) throw new IOException("Batch tests require a fresh profile.");
        Directory.CreateDirectory(root);
        using var library = new CaptureLibraryStore(Path.Combine(root, "library"), Path.Combine(root, "captures"),
            WindowsCaptureImageCodec.CreateContextAsync, WindowsCaptureImageCodec.CreateThumbnailAsync, WindowsCaptureImageCodec.InspectAsync);
        var image = new FileInfo(png);
        var linked = Directory.CreateDirectory(Path.Combine(root, "linked"));
        File.Copy(image.FullName, Path.Combine(linked.FullName, "Linked.png"));
        BrokerWidgetIdentity owner = new("example.capture-replay-fixture", "example.fixture", "capture-replay.instance");
        var source = await library.AddSourceAsync(linked.FullName, "Linked fixture", owner, default);
        await library.LinkAsync(new(source.Id, "Linked.png"), owner, default);
        for (var index = 0; index < 90; index++)
        {
            var attachment = new CaptureAttachment(Guid.NewGuid().ToString("N"), "image/png", 160, 90, image.Length,
                0, DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds()) { SourceApplication = new("Fixture", $"Scene {index}") };
            await library.SaveAsync(new HostCaptureAttachment(attachment, image.FullName), default);
        }
    }

    private static readonly bool ContextPanel = File.Exists(Path.Combine(AppContext.BaseDirectory, "context-panel.marker"));

    internal static async Task ServeAsync(string pipe, string settingsRoot)
    {
        var paths = new PlatformSettingsPaths(Path.GetFullPath(settingsRoot));
        var settings = new PlatformSettingsStore(paths);
        await using var appearance = new PlatformAppearanceService(paths, new ThemeManager(settings, new ThemeCatalog(paths)));
        await appearance.StartAsync();
        string[] permissions = [PlatformCapabilities.WindowCaptureV1, PlatformCapabilities.CaptureLibraryReadV1,
            PlatformCapabilities.CaptureLibrarySaveV1, PlatformCapabilities.CaptureLibraryManageV1];
        var style = WrssPackageLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "fixture", "capture-replay.wrss"));
        var root = Path.Combine(AppContext.BaseDirectory, "fixture", "capture");
        var manifestBytes = await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json"));
        var manifest = ManifestJson.Deserialize(manifestBytes);
        var files = manifest.IconAssets.Values.ToDictionary(asset => asset.Path, asset =>
        {
            var bytes = File.ReadAllBytes(Path.Combine(root, asset.Path));
            return new VerifiedPackageFile(asset.Path, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }, StringComparer.Ordinal);
        var capture = Widget("capture-replay-fixture", "capture-replay.instance", "Capture Library") with
        {
            PackageRoot = root, VerifiedPackageFiles = files,
            PackageContentDigest = Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant(),
            PackageIconAssets = PackageIconAssetResolver.LoadMetadata(root, manifest, files),
            DeclaredPackageIconAssetIds = manifest.IconAssets.Keys.ToHashSet(StringComparer.Ordinal),
            Intents = manifest.Intents, TrayActions = manifest.TrayActions
        };
        var widgets = new[] { capture, Widget("replay-approval", "replay-approval.instance", "Replay approval fixture") with
            { PinningSupported = ContextPanel,
                DockPanels = ContextPanel ? [
                    new("fixture.level", "Test level", WidgetGlyph.Volume) { Contextual = true },
                    new("fixture.people", "Test participants", WidgetGlyph.Connection) { Contextual = true }
                ] : null,
                TrayActions = [new("reject", "Fixture action") { Dock = new(WidgetGlyph.Previous, 0) },
                new("warm", "Warm fixture") { Dock = new(WidgetGlyph.Play, 2) },
                new("mark", "Mark fixture") { WakeOnInvoke = true, Dock = new(WidgetGlyph.Next, 1) }] } };
        ConfiguredWidget Widget(string id, string instance, string name) => new()
        {
            Id = id, InstanceId = instance, PackageId = "example." + id, PublisherId = "example.fixture", Name = name,
            WorkerExecutable = Environment.ProcessPath!, WorkerFingerprint = new string('a', 64), CatalogFingerprint = new string('b', 64),
            DeclaredCapabilities = permissions, StylePackage = style,
        };
        var consent = new ConsentStore(Path.Combine(settingsRoot, "consent"));
        foreach (var widget in widgets)
            await consent.SetDecisionsAsync(new(widget.PackageId, widget.PublisherId, widget.InstanceId), permissions, ConsentDecision.Grant);
        using var library = new CaptureLibraryStore(Path.Combine(settingsRoot, "library"), Path.Combine(settingsRoot, "captures"),
            WindowsCaptureImageCodec.CreateContextAsync, WindowsCaptureImageCodec.CreateThumbnailAsync, WindowsCaptureImageCodec.InspectAsync);
        WidgetBridgeServer? authority = null;
        await using var replay = new CaptureReplayService(library, CaptureReplayPreferencesAdapter.Read((await settings.LoadAsync()).ReplayCapture),
            (next, expected, token) => CaptureReplayPreferencesAdapter.SaveAsync(settings, next, expected, token),
            (actor, capability, token) => authority!.AuthorizeReplayFeatureAsync(actor, capability, token));
        var simulator = new SimulatedPlatformBrokerBackend();
        var privateState = new WindowsCommunityPlatformBackend(Path.Combine(settingsRoot, "widget-state"));
        await using var backend = new CompositePlatformBrokerBackend(simulator, simulator, appLibrary: simulator,
            privateState: privateState, captureLibrary: library) { CaptureReplay = replay };
        await using var server = new WidgetBridgeServer(pipe, new(widgets),
            maximumMessageBytes: BridgeProtocol.DefaultMaximumMessageBytes,
            appearance: appearance, consentStore: consent, platformBackend: backend,
            catalogMonitor: null, residencyBudget: null, capabilityDiagnosticSink: (widget, entry) =>
            {
                if (entry.Code is not null)
                    File.AppendAllText(Path.Combine(settingsRoot, "fixture-capability-errors.log"),
                        $"{widget} {entry.CapabilityId} {entry.OperationId} {entry.Stage} {entry.Code}{Environment.NewLine}");
            },
            workerDiagnosticRoot: Path.Combine(settingsRoot, "worker-diagnostics"));
        authority = server;
        if (File.Exists(Path.Combine(settingsRoot, "month-spacing-recording.marker")))
            await SimulateRecordingAsync(replay, new(capture.PackageId, capture.PublisherId, capture.InstanceId));
        await server.RunAsync(TimeSpan.FromSeconds(30), default);
    }

    // Complete the entire start handshake before the UI can connect. Only synthetic
    // status reaches the gallery. There is no backend, native window or recording.
    private static async Task SimulateRecordingAsync(CaptureReplayService replay, BrokerWidgetIdentity actor)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var initial = await replay.PollHostAsync(token: token);
        if (initial.Command != null || replay.Owner != actor || !initial.Status.Settings.Enabled || initial.Status.Settings.AutoStart)
            throw new InvalidOperationException("Unexpected synthetic replay settings.");
        var starting = replay.StartAsync(replay, actor, token);
        var command = (await replay.PollHostAsync(token: token)).Command;
        if (command is not { Kind: HostReplayCommandKind.Start, Automatic: false, SessionId: { } sessionId } ||
            command.Approvals.Applications.Count != 0 ||
            !await replay.CompleteHostAsync(new(command.Id, CaptureReplayOutcome.Accepted)
            {
                SessionId = sessionId, ApplicationName = "Fixture game", ApplicationIdentity = new string('a', 64),
                Target = new("123", 456, "789", "FixtureWindow"),
                Resolved = new(command.Settings.Recording with
                {
                    Selection = null,
                    Encoding = new(CaptureVideoCodec.H264, CaptureVideoPixelFormat.Yuv4208, CaptureVideoRateControl.ConstantBitrate)
                }, new(new string('a', 32), "Fixture GPU", new string('b', 32)), 1280, 720)
            }, token) || (await starting).Outcome != CaptureReplayOutcome.Accepted)
            throw new InvalidOperationException("Could not seed a synthetic replay session.");
        var work = await replay.PollHostAsync(new(sessionId, CaptureReplayPhase.Recording, 30, 1024, 0), token);
        if (work.Command != null || work.Status.Phase != CaptureReplayPhase.Recording)
            throw new InvalidOperationException("Synthetic recording must not issue work to the frontend.");
    }

    internal sealed class ApprovalProbe : Widget
    {
        private string result = "Ready";
        private int marks;
        private long entered;
        private int levelWrites;
        private double level = 20;
        public override WidgetView Render() => new(UI.Stack("approval.root",
            UI.Button("Enable replay", "approval.enable", "approval.enable"),
            UI.Button("Disable replay", "approval.disable", "approval.disable"),
            UI.Text(entered.ToString(), "approval.timing"), UI.Text(result, "approval.result")), ActiveInputScopeId: "approval.root",
            QuickActions: [WidgetQuickAction.ForTray("Warm fixture", new("warm", "fixture")), WidgetQuickAction.ForTray("Fixture action", new("reject", "fixture")), WidgetQuickAction.ForTray("Mark fixture", new("mark", "fixture"))])
        {
            PinnedLayouts = ContextPanel && level != 60 ? [
                WidgetView.PinnedLayout("fixture.people", "Participants",
                    new() { PreferredWidth = 330, PreferredHeight = 180, MinimumWidth = 260, MinimumHeight = 180 },
                    UI.Stack("fixture.people.root", UI.Text("Call active", "fixture.people.text")).InputScope("fixture.people"),
                    null, "fixture.people") with { IndependentSelection = true, Interaction = PinnedInteractionMode.Passive },
                WidgetView.PinnedLayout("fixture.level", "Test level",
                new() { PreferredWidth = 760, PreferredHeight = 420, MinimumWidth = 640, MinimumHeight = 340 },
                UI.Stack("fixture.root", UI.Text("Test volume", "fixture.title"),
                    UI.Slider(level, 0, 100, 5, "fixture.volume", "fixture.slider", "Volume")).InputScope("fixture.level"),
                "fixture.slider", "fixture.level") with { IndependentSelection = true }] : []
        };
        protected override async ValueTask<TrayActionResult> OnTrayActionAsync(TrayActionOffer offer, CancellationToken token)
        {
            entered = System.Diagnostics.Stopwatch.GetTimestamp();
            if (offer.Id == "warm")
            {
                Invalidate();
                return TrayActionResult.Success;
            }
            if (offer.Id != "mark") return TrayActionResult.Unavailable("The fixture player disconnected.");
            await Task.Delay(350, token);
            result = "Marked " + ++marks;
            Invalidate();
            return TrayActionResult.Success;
        }
        public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken token = default)
        {
            if (ContextPanel && action is { ActionId: "fixture.volume", SourceElementId: "fixture.slider",
                InputScopeId: "fixture.level", RequestedValue: { } requested })
            {
                level = requested;
                result = $"Level {level} writes {++levelWrites}";
                Invalidate();
                return ValueTask.CompletedTask;
            }
            if (action.ActionId is not ("approval.enable" or "approval.disable")) return ValueTask.CompletedTask;
            Operations.RunLatest("approval", async context =>
            {
                var current = await HostServices.Capture.Replay.GetAsync(context.CancellationToken);
                var changed = await HostServices.Capture.Replay.ConfigureAsync(current.Settings with
                    { Enabled = action.ActionId == "approval.enable", AutoStart = false, ReplayDurationSeconds = 15, MemoryBudgetBytes = 32L * 1024 * 1024 }, current.SettingsRevision, context.CancellationToken);
                if (context.IsCurrent) { result = changed.Outcome.ToString(); Invalidate(); }
            });
            return ValueTask.CompletedTask;
        }
    }
}
