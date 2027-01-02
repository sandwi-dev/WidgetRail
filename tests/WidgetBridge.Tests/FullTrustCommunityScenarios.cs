using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;
using CatalogService = WidgetRail.WidgetCatalog.WidgetCatalog;

internal static partial class FullTrustCommunityScenarios
{
    private const string SpotifyConfigurationRootEnvironmentVariable =
        "WRAIL_SPOTIFY_CONFIGURATION_ROOT";

    internal static async Task TwoApplicationsUseTheOrdinaryRuntime()
    {
        var root = RepositoryRoot();
        var alphaOutput = FixtureOutput(root, "FullTrustAlphaFixture");
        var betaOutput = FixtureOutput(root, "FullTrustBetaFixture");
        using var temporary = new ScenarioDirectory();
        var catalog = new CatalogService(Path.Combine(temporary.Path, "installed"));
        var alphaPackage = CreatePackage(
            temporary.Path, alphaOutput, "FullTrustAlphaFixture.exe",
            "dev.unrelated.alpha-application", "1.0.0");
        var betaPackage = CreatePackage(
            temporary.Path, betaOutput, "FullTrustBetaFixture.exe",
            "org.independent.beta-utility", "3.2.1");

        await ThrowsCodeAsync("full_trust_approval_required",
            () => catalog.InstallAsync(alphaPackage));
        var alpha = await catalog.InstallAsync(
            alphaPackage, WidgetPackageTrustApproval.FullTrustCurrentUser);
        var beta = await catalog.InstallAsync(
            betaPackage, WidgetPackageTrustApproval.FullTrustCurrentUser);
        await ThrowsCodeAsync("full_trust_approval_required",
            () => catalog.SetEnabledAsync(alpha.Id, true));
        await catalog.SetEnabledAsync(
            alpha.Id, true, WidgetPackageTrustApproval.FullTrustCurrentUser);
        await catalog.SetEnabledAsync(
            beta.Id, true, WidgetPackageTrustApproval.FullTrustCurrentUser);

        var trustedCatalog = CreateTrustedCatalog(temporary.Path);
        var load = await BridgeCatalog.LoadWithInstalledAsync(
            trustedCatalog.CatalogPath,
            Path.Combine(temporary.Path, "installed"),
            trustedCatalog.WorkerHostPath);
        Check(load.InstalledCatalogValid, "The installed full-trust catalog failed discovery.");
        Check(load.Warnings.Count == 0, "The full-trust catalog emitted warnings.");
        var alphaConfigured = load.Catalog.GetConfigured(alpha.Id);
        var betaConfigured = load.Catalog.GetConfigured(beta.Id);
        AssertFullTrust(alphaConfigured, "FullTrustAlphaFixture.exe");
        AssertFullTrust(betaConfigured, "FullTrustBetaFixture.exe");

        await using var alphaClient = Client(alphaConfigured);
        await alphaClient.SetLifecycleStateAsync(WidgetLifecycleState.Interactive);
        var first = await alphaClient.GetSnapshotAsync();
        var firstResult = Find(first.Root, "alpha-result").Text ?? string.Empty;
        var firstRun = ParseRun(firstResult);
        Check(firstResult.Contains("child=True", StringComparison.Ordinal) &&
              firstResult.Contains("file=True", StringComparison.Ordinal) &&
              firstResult.Contains("database=True", StringComparison.Ordinal) &&
              firstResult.Contains("https=True", StringComparison.Ordinal),
            "The external application did not complete child/file/database/fake-HTTPS work.");

        var failed = new TaskCompletionSource<WidgetFailure>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        alphaClient.Failed += (_, failure) => failed.TrySetResult(failure);
        // Admission replies and the queued action run independently. Release
        // this fixture only after the client has received the admission reply.
        using var crash = new EventWaitHandle(false, EventResetMode.ManualReset,
            $@"Local\WidgetRail.AlphaCrash.{alphaClient.WorkerProcessId!.Value}", out var created);
        Check(created, "Crash gate must be unique to the test worker.");
        await alphaClient.SendActionAsync(new WidgetActionEvent("crash", "alpha-crash"));
        crash.Set();
        var failure = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(failure.CanRestart && failure.Reason is
                WidgetFailureReason.ProcessExited or WidgetFailureReason.TransportFailure,
            "The full-trust crash did not retain ordinary restart authority.");
        var restarted = await alphaClient.GetSnapshotAsync();
        Check(alphaClient.Starts == 2, "The full-trust application did not restart once.");
        Check(ParseRun(Find(restarted.Root, "alpha-result").Text ?? string.Empty) ==
              firstRun + 1,
            "The restarted application did not retain its package-owned database state.");

        await using var betaClient = Client(betaConfigured);
        await betaClient.SetLifecycleStateAsync(WidgetLifecycleState.Visible);
        var betaSnapshot = await betaClient.GetSnapshotAsync();
        Check(Find(betaSnapshot.Root, "beta-title").Text ==
              "Independent beta application",
            "The unrelated beta application did not use the same runtime path.");

        await catalog.SetEnabledAsync(alpha.Id, false);
        await alphaClient.StopAsync();
        var alphaV2Package = CreatePackage(
            temporary.Path, alphaOutput, "FullTrustAlphaFixture.exe",
            alpha.Id, "2.0.0");
        var alphaV2 = await catalog.InstallAsync(
            alphaV2Package, WidgetPackageTrustApproval.FullTrustCurrentUser);
        await catalog.SetActiveVersionAsync(alpha.Id, alphaV2.Version);
        await catalog.SetEnabledAsync(
            alpha.Id, true, WidgetPackageTrustApproval.FullTrustCurrentUser);
        var replacement = await BridgeCatalog.LoadWithInstalledAsync(
            trustedCatalog.CatalogPath,
            Path.Combine(temporary.Path, "installed"),
            trustedCatalog.WorkerHostPath);
        Check(replacement.Catalog.GetConfigured(alpha.Id).WorkerFingerprint !=
              alphaConfigured.WorkerFingerprint,
            "Selecting a replacement package reused the retired generation.");

        await catalog.SetEnabledAsync(alpha.Id, false);
        await catalog.SetEnabledAsync(beta.Id, false);
        await betaClient.StopAsync();
        var removedAlpha = await catalog.UninstallAsync(alpha.Id);
        var removedBeta = await catalog.UninstallAsync(beta.Id);
        Check(removedAlpha.RemovedVersions.Count == 2 &&
              removedBeta.RemovedVersions.Count == 1,
            "Disable/drain/removal did not retire the exact installed versions.");
    }

    internal static async Task MissingEntrypointAndManifestPromotionFailClosed()
    {
        using var temporary = new ScenarioDirectory();
        var package = Path.Combine(temporary.Path, "missing.wrwidget");
        var manifest = Manifest(
            "net.example.missing-application", "1.0.0", "payload/missing.exe");
        await using (var stream = new FileStream(
            package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            Write(archive, "manifest.json", ManifestJson.Serialize(manifest));
        var catalog = new CatalogService(Path.Combine(temporary.Path, "installed"));
        await ThrowsCodeAsync("missing_entrypoint", () => catalog.InstallAsync(
            package, WidgetPackageTrustApproval.FullTrustCurrentUser));

        var sandbox = manifest with
        {
            Entrypoint = new WidgetEntrypoint(
                WidgetEntrypointRuntimes.DotNetWorker,
                "payload/worker.dll", "Fixture.Worker"),
        };
        Check(WidgetManifestTrust.Resolve(sandbox) == WidgetExecutionTrust.Sandboxed,
            "A sandboxed manifest was silently promoted to full trust.");
    }

    internal static async Task SpotifyUsesTheOrdinaryRuntime()
    {
        var root = RepositoryRoot();
        var applicationOutput = Path.Combine(
            root, "samples", "SpotifyWidget", "Application", "bin", VerificationInstallation.Configuration,
            "net10.0", "win-x64");
        var hostOutput = VerificationInstallation.Root;
        AssertHostRuntimeArtifacts(hostOutput);
        Check(File.Exists(Path.Combine(applicationOutput, "SpotifyApplication.exe")),
            "The package-owned Spotify application was not built.");
        using var temporary = new ScenarioDirectory();
        var package = CreateSpotifyPackage(
            root, applicationOutput, temporary.Path);
        var betaOutput = FixtureOutput(root, "FullTrustBetaFixture");
        var betaPackage = CreatePackage(
            temporary.Path, betaOutput, "FullTrustBetaFixture.exe",
            "org.independent.beta-utility", "3.2.1");
        var installedRoot = Path.Combine(temporary.Path, "installed");
        var catalog = new CatalogService(installedRoot);
        var installed = await catalog.InstallAsync(
            package, WidgetPackageTrustApproval.FullTrustCurrentUser);
        var beta = await catalog.InstallAsync(
            betaPackage, WidgetPackageTrustApproval.FullTrustCurrentUser);
        await catalog.SetEnabledAsync(
            installed.Id, true, WidgetPackageTrustApproval.FullTrustCurrentUser);
        await catalog.SetEnabledAsync(
            beta.Id, true, WidgetPackageTrustApproval.FullTrustCurrentUser);

        var load = await BridgeCatalog.LoadWithInstalledAsync(
            Path.Combine(hostOutput, "widget-catalog.json"),
            installedRoot,
            Path.Combine(hostOutput, "runtime", "WidgetWorkerHost", "WidgetWorkerHost.exe"));
        Check(load.InstalledCatalogValid && load.Warnings.Count == 0,
            "The packaged Spotify application failed ordinary catalog admission: " + string.Join("; ", load.Warnings));
        var configured = load.Catalog.GetConfigured(installed.Id);
        var betaConfigured = load.Catalog.GetConfigured(beta.Id);
        AssertFullTrust(configured, "SpotifyApplication.exe");
        Check(configured.PinningSupported && !configured.FullWidgetPinningSupported &&
              !configured.PublicDescriptor().FullWidgetPinningSupported,
            "Spotify must keep custom pinning without the full-widget option.");
        AssertFullTrust(betaConfigured, "FullTrustBetaFixture.exe");
        Check(configured.DeclaredCapabilities.Count == 0 &&
              configured.WorkerArguments.Count == 0,
            "Spotify retained a product capability or special host argument.");

        foreach (var widgetId in new[]
                 {
                     "settings", "audio-mixer", "network-controls", "games-apps",
                     "media-sessions",
                 })
        {
            var hostRuntime = load.Catalog.GetConfigured(widgetId);
            Check(hostRuntime.FullWidgetPinningSupported == (widgetId == "media-sessions") &&
                  hostRuntime.PublicDescriptor().FullWidgetPinningSupported == (widgetId == "media-sessions"),
                "Only Now Playing should declare full-widget pinning among bundled widgets.");
            await using var hostClient = HostRuntimeClient(hostRuntime);
            await hostClient.SetLifecycleStateAsync(WidgetLifecycleState.Visible);
            var firstSnapshot = await hostClient.GetSnapshotAsync();
            Check(firstSnapshot.Sequence > 0 &&
                  !string.IsNullOrWhiteSpace(firstSnapshot.Root.Id),
                $"Host runtime '{widgetId}' did not publish its first snapshot.");
            await hostClient.StopAsync();
        }

        var previousRoot = Environment.GetEnvironmentVariable(
            SpotifyConfigurationRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(
            SpotifyConfigurationRootEnvironmentVariable,
            Path.Combine(temporary.Path, "isolated-configuration"));
        try
        {
            using var invalidated = new SemaphoreSlim(0);
            await using var client = Client(configured);
            client.Invalidated += (_, _) => invalidated.Release();
            await client.SetLifecycleStateAsync(WidgetLifecycleState.Visible);
            var snapshot = await client.GetSnapshotAsync();
            Check(snapshot.Sequence > 0,
                "Spotify's first ordinary snapshot did not carry positive authority.");
            for (var attempt = 0; attempt != 4; attempt++)
            {
                if (TryFind(snapshot.Root, "spotify.setup.open") is not null) break;
                await invalidated.WaitAsync(TimeSpan.FromSeconds(5));
                snapshot = await client.GetSnapshotAsync();
            }
            Check(TryFind(snapshot.Root, "spotify.setup.open") is not null &&
                  snapshot.InitialFocusId == "spotify.setup.open",
                "The ordinary full-trust route did not return Spotify's credential-free setup snapshot.");

            await client.StopAsync();
            await client.SetLifecycleStateAsync(WidgetLifecycleState.Visible);
            var reopened = await client.GetSnapshotAsync();
            Check(client.Starts == 2 && reopened.Sequence > 0,
                "Spotify did not complete one bounded ordinary-runtime reopen.");

            await using var betaClient = Client(betaConfigured);
            await betaClient.SetLifecycleStateAsync(WidgetLifecycleState.Visible);
            var betaSnapshot = await betaClient.GetSnapshotAsync();
            Check(Find(betaSnapshot.Root, "beta-title").Text ==
                  "Independent beta application",
                "A neighboring generic full-trust worker was not usable after Spotify reopened.");
            await betaClient.StopAsync();
            await client.StopAsync();
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                SpotifyConfigurationRootEnvironmentVariable, previousRoot);
        }

        await catalog.SetEnabledAsync(installed.Id, false);
        await catalog.SetEnabledAsync(beta.Id, false);
        var removed = await catalog.UninstallAsync(installed.Id);
        var removedBeta = await catalog.UninstallAsync(beta.Id);
        Check(removed.RemovedVersions.Count == 1 &&
              removedBeta.RemovedVersions.Count == 1,
            "The ordinary Spotify package did not disable and remove cleanly.");
    }

    internal static async Task PlayniteLibraryUsesTheOrdinaryRuntime()
    {
        var root = RepositoryRoot();
        var applicationOutput = Path.Combine(
            root, "samples", "PlayniteLibraryWidget", "Application",
            "bin", VerificationInstallation.Configuration, "net10.0-windows10.0.19041.0", "win-x64");
        Check(File.Exists(Path.Combine(applicationOutput, "PlayniteLibraryApplication.exe")),
            "The package-owned Playnite Library application was not built.");
        Check(File.Exists(Path.Combine(applicationOutput, "Microsoft.Windows.SDK.NET.dll")) &&
              File.Exists(Path.Combine(applicationOutput, "PlayniteLibraryWidget.dll")),
            "The Playnite Library package graph did not contain the Windows runtime and " +
            "capability-free widget core exclusively.");
        using var temporary = new ScenarioDirectory();
        var package = CreatePlayniteLibraryPackage(root, applicationOutput, temporary.Path);
        var installedRoot = Path.Combine(temporary.Path, "installed");
        var catalog = new CatalogService(installedRoot);
        var installed = await catalog.InstallAsync(
            package, WidgetPackageTrustApproval.FullTrustCurrentUser);
        await catalog.SetEnabledAsync(
            installed.Id, true, WidgetPackageTrustApproval.FullTrustCurrentUser);

        var trustedCatalog = CreateTrustedCatalog(temporary.Path);
        var load = await BridgeCatalog.LoadWithInstalledAsync(
            trustedCatalog.CatalogPath, installedRoot, trustedCatalog.WorkerHostPath);
        Check(load.InstalledCatalogValid && load.Warnings.Count == 0,
            "The packaged Playnite Library application failed ordinary catalog admission.");
        var configured = load.Catalog.GetConfigured(installed.Id);
        AssertFullTrust(configured, "PlayniteLibraryApplication.exe",
            WidgetSummaryScope.ForProvider("widgetrail.samples.discord-controls"), WidgetTaskSwitcherCapabilities.Switch.CapabilityId,
            WidgetCaptureLibraryCapabilities.ReadPermission, WidgetCaptureLibraryCapabilities.ManagePermission);

        var variable = "WRAIL_PLAYNITE_LIBRARY_DATA_ROOT";
        var previousRoot = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, Path.Combine(temporary.Path, "data"));
        try
        {
            using var invalidated = new SemaphoreSlim(0);
            await using var client = Client(configured);
            client.Invalidated += (_, _) => invalidated.Release();
            await client.SetLifecycleStateAsync(WidgetLifecycleState.Visible);
            var snapshot = await client.GetSnapshotAsync();
            for (var attempt = 0; attempt != 12; attempt++)
            {
                if (UsablePlayniteHome(snapshot)) break;
                await invalidated.WaitAsync(TimeSpan.FromSeconds(5));
                snapshot = await client.GetSnapshotAsync();
            }
            Check(UsablePlayniteHome(snapshot),
                $"The ordinary full-trust route did not reach a settled, navigable Home " +
                $"snapshot. Root '{snapshot.Root.Id}', focus " +
                $"'{snapshot.InitialFocusId ?? "<null>"}'.");
            if (TryFind(snapshot.Root, snapshot.InitialFocusId!) is { IndexedCollection: { Count: > 0 } source } collection)
            {
                var range = await client.ReadIndexedRangeAsync(new(collection.Id, source, 0, 1, Guid.NewGuid().ToString("N")));
                Check(range.Items.Count == 1 && Descendants(range.Items[0].Root).Any(node =>
                    node.Kind == ViewNodeKind.ActionSurface && node.ActionId == "playnite-library.details.open"),
                    "The native Home collection did not provide its first semantic game row.");
            }
            await client.StopAsync();
            await CheckPlayniteCompanionTransitionsAsync(configured, temporary.Path);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previousRoot);
        }

        await catalog.SetEnabledAsync(installed.Id, false);
        var removed = await catalog.UninstallAsync(installed.Id);
        Check(removed.RemovedVersions.Count == 1,
            "The ordinary Playnite Library package did not disable and remove cleanly.");
    }

    private static bool UsablePlayniteHome(ViewSnapshot snapshot)
    {
        if (snapshot.InitialFocusId is null ||
            ViewSnapshotValidator.Validate(snapshot).Count != 0)
            return false;
        var focused = TryFind(snapshot.Root, snapshot.InitialFocusId);
        // The ordinary application must be usable on a fresh CI account without
        // Playnite credentials or installed games. Do not require a live library
        // (or obsolete Browse tile IDs) to prove generic worker startup.
        return focused is { IndexedCollection: { Count: > 0 } } ||
            focused is { Kind: ViewNodeKind.ActionSurface, ActionId: "playnite-library.launch" } ||
            focused is { Kind: ViewNodeKind.Button, Id: "playnite-library.empty.action",
                ActionId: "playnite-library.refresh" } ||
            focused is { Kind: ViewNodeKind.Button, Id: "playnite-library.connection-required.action",
                ActionId: "playnite-library.playnite.open" } ||
            focused is { Kind: ViewNodeKind.Button, Id: "playnite-library.error.action",
                ActionId: "playnite-library.retry" };
    }

    private static IEnumerable<ViewNode> Descendants(ViewNode root)
    {
        yield return root;
        foreach (var child in root.Children)
        foreach (var descendant in Descendants(child))
            yield return descendant;
    }

    private static async Task CheckPlayniteCompanionTransitionsAsync(ConfiguredWidget configured, string root)
    {
        var consent = new ConsentStore(Path.Combine(root, "isolated-consent"));
        var backend = new SimulatedPlatformBrokerBackend();
        BrokerWidgetProcessCompanion? companion = null;
        await using var client = Client(configured, context => companion = new BrokerWidgetProcessCompanion(
            configured.PackageId, configured.PublisherId, configured.InstanceId, configured.DeclaredCapabilities,
            consent, backend, context));
        var failure = new TaskCompletionSource<WidgetProcessLifetimeDiagnostic>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exit = new TaskCompletionSource<WidgetProcessLifetimeDiagnostic>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.LifetimeChanged += (_, diagnostic) =>
        {
            if (diagnostic.Kind == WidgetProcessLifetimeEventKind.CompanionLifecycleFailed) failure.TrySetResult(diagnostic);
            if (diagnostic.Kind == WidgetProcessLifetimeEventKind.ProcessExited) exit.TrySetResult(diagnostic);
        };
        var accepted = 0;
        for (var i = 0; i < 20; ++i)
        {
            await client.SetLifecycleStateAsync(WidgetLifecycleState.Interactive);
            var frame = await client.GetSnapshotAsync();
            // A disconnected Playnite can present its startup dialog above
            // Home. Only Back belongs to that scope. Never start the game
            // client or invoke a setup command to make the test pass.
            var button = frame.Root.Id == "playnite-start-dialog.layer" ? ControllerButton.B :
                i % 2 == 0 ? ControllerButton.RightBumper : ControllerButton.LeftBumper;
            var input = new ControllerInputEvent(button,
                ControllerEventPhase.Pressed, ControllerInputContext.OpenWidget,
                FocusedElementId: frame.InitialFocusId, Sequence: i + 1, ActiveInputScopeId: frame.ActiveInputScopeId,
                SnapshotSequence: frame.Sequence);
            if (await client.SendControllerInputAsync(input)) ++accepted;
            await client.SetLifecycleStateAsync(WidgetLifecycleState.Visible);
            if (i % 2 == 1) await client.SetLifecycleStateAsync(WidgetLifecycleState.Background);
            Check(client.IsRunning && client.Starts == 1, "Playnite restarted when the rail took focus.");
        }
        Check(accepted > 0, "The Playnite lifecycle fixture did not exercise an accepted input.");
        // Disconnect only the service channel while the Playnite worker is
        // still running. The old process must lose authority on rail return.
        await client.SetLifecycleStateAsync(WidgetLifecycleState.Interactive);
        var old = companion!;
        var pid = client.WorkerProcessId;
        await old.DisposeAsync();
        try
        {
            await client.SetLifecycleStateAsync(WidgetLifecycleState.Visible);
            throw new InvalidOperationException("The worker kept running with a disconnected companion.");
        }
        catch (WidgetProcessException error) when (error.InnerException is ObjectDisposedException) { }
        var rejected = await failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stopped = await exit.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Check(rejected is { StartOrdinal: 1, LifecycleState: WidgetLifecycleState.Visible,
                FailureCode: nameof(ObjectDisposedException), CompanionStatus: not null } && rejected.ProcessId == pid &&
            stopped is { StartOrdinal: 1, FailureCode: "host-companion-failure" } && stopped.ProcessId == pid,
            "The rejection and worker exit did not identify the failed companion.");
        Check(!client.IsRunning && client.Starts == 1, "The failed transition relaunched Playnite.");
        await client.SetLifecycleStateAsync(WidgetLifecycleState.Interactive);
        _ = await client.GetSnapshotAsync();
        Check(client.Starts == 2 && client.IsRunning && !ReferenceEquals(old, companion),
            "An explicit reopen did not restore Playnite with a new companion.");
        await client.StopAsync();
    }

    private static WidgetProcessClient Client(ConfiguredWidget configured,
        Func<WidgetProcessCompanionContext, IWidgetProcessCompanionSession>? companion = null) => new(new WidgetProcessOptions
    {
        CompanionSessionFactory = companion,
        ExecutablePath = configured.WorkerExecutable,
        Arguments = configured.WorkerArguments,
        WidgetInstanceId = configured.InstanceId,
        ConnectTimeout = TimeSpan.FromSeconds(5),
        RequestTimeout = TimeSpan.FromSeconds(5),
        MaximumMessageBytes = WidgetRuntimeProtocol.DefaultMaximumMessageBytes,
        MaximumRestartAttempts = 2,
        ContentLeaseFactory = configured.ContentLeaseFactory,
        IsolationPolicy = WidgetWorkerIsolationPolicy.FullTrustCommunity,
    });

    private static WidgetProcessClient HostRuntimeClient(ConfiguredWidget configured) =>
        new(new WidgetProcessOptions
        {
            ExecutablePath = configured.WorkerExecutable,
            Arguments = configured.WorkerArguments,
            WidgetInstanceId = configured.InstanceId,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            RequestTimeout = TimeSpan.FromSeconds(5),
            MaximumMessageBytes = WidgetRuntimeProtocol.DefaultMaximumMessageBytes,
            MaximumRestartAttempts = 0,
            ContentLeaseFactory = configured.ContentLeaseFactory,
            IsolationPolicy = configured.RequiresAppContainer
                ? WidgetWorkerIsolationPolicy.RequireAppContainer
                : WidgetWorkerIsolationPolicy.HostTrustedJobOnly,
            IsolationKey = configured.IsolationKey,
            ReadOnlyPaths = configured.ReadOnlyPaths,
        });

    private static void AssertHostRuntimeArtifacts(string hostOutput)
    {
        // Compare the staged files with this run's actual compiler outputs.
        // Another configuration can overwrite the checkout's bin during a test.
        var bin = Path.Combine(Path.GetDirectoryName(hostOutput)!, "graph", "bin");
        var configuration = VerificationInstallation.Configuration.ToLowerInvariant();
        string Built(string project, bool platformSpecific = false) =>
            Path.Combine(bin, project, platformSpecific ? configuration + "_win-x64" : configuration, project + ".dll");
        var runtimeRoot = Path.Combine(hostOutput, "runtime");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(hostOutput, "widget-catalog.json")));
        var expectedDirectories = catalog.RootElement.GetProperty("bundledWidgets").EnumerateArray()
            .Select(widget => widget.GetProperty("packageRoot").GetString()!.Split('/')[1])
            .Concat(new[] { "Bridge", "Settings", "WidgetWorkerHost" }).Distinct(StringComparer.Ordinal).ToArray();
        var actualDirectories = Directory.EnumerateDirectories(runtimeRoot).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        Check(expectedDirectories.All(actualDirectories.Contains), "The installation is missing a declared host runtime.");
        Check(!actualDirectories.Contains("SpotifyPlaybackHost"), "The host retained a provider-specific playback process.");

        foreach (var assembly in new[] { "WidgetProtocol.dll", "WidgetRuntime.dll", "WidgetSdk.dll" })
        {
            var source = Built(Path.GetFileNameWithoutExtension(assembly));
            foreach (var runtime in new[] { "Bridge", "WidgetWorkerHost", "Settings" })
                CheckFilesEqual(source, Path.Combine(runtimeRoot, runtime, assembly));
        }

        foreach (var (runtime, project, assembly) in new[]
                 {
                     ("AudioMixer", "AudioMixerWidget", "AudioMixerWidget.dll"),
                     ("NetworkControls", "NetworkControlsWidget", "NetworkControlsWidget.dll"),
                     ("GamesApps", "GamesAppsWidget", "GamesAppsWidget.dll"),
                     ("MediaSessions", "MediaSessionsWidget", "MediaSessionsWidget.dll"),
                 })
        {
            var payload = Path.Combine(runtimeRoot, runtime, "payload");
            CheckFilesEqual(
                Built(project, platformSpecific: true),
                Path.Combine(payload, assembly));
            Check(!File.Exists(Path.Combine(payload, "WidgetProtocol.dll")) &&
                  !File.Exists(Path.Combine(payload, "WidgetSdk.dll")),
                $"Bundled runtime '{runtime}' shadowed the generic host contracts.");
        }

        CheckFilesEqual(
            Built("SettingsWidget.Worker", platformSpecific: true),
            Path.Combine(runtimeRoot, "Settings", "SettingsWidget.Worker.dll"));
        CheckFilesEqual(
            Built("SettingsWidget"),
            Path.Combine(runtimeRoot, "Settings", "payload", "SettingsWidget.dll"));
    }

    private static void CheckFilesEqual(string expected, string actual)
    {
        Check(File.Exists(expected), $"Expected current build artifact was missing: {expected}.");
        Check(File.Exists(actual), $"Host runtime artifact was missing: {actual}.");
        var expectedHash = SHA256.HashData(File.ReadAllBytes(expected));
        var actualHash = SHA256.HashData(File.ReadAllBytes(actual));
        Check(expectedHash.AsSpan().SequenceEqual(actualHash),
            $"Host runtime artifact was stale: {actual}.");
    }

    private static void AssertFullTrust(ConfiguredWidget configured, string executableName, params string[] expectedCapabilities)
    {
        Check(configured.ExecutionTrust == WidgetExecutionTrust.FullTrustCurrentUser,
            "The manifest runtime did not become host-owned full-trust policy.");
        Check(!configured.RequiresAppContainer && configured.IsolationKey is null,
            "The full-trust application retained AppContainer identity.");
        Check(configured.DeclaredCapabilities.Order(StringComparer.Ordinal).SequenceEqual(expectedCapabilities.Order(StringComparer.Ordinal)) &&
              configured.ReadOnlyPaths.Count == 0 && !configured.GrantsBundledPermissionDefaults,
            "The community application has unexpected capability declarations, filesystem grants, or bundled permission defaults.");
        Check(configured.ContentLeaseFactory is not null,
            "The exact immutable package generation lost its launch lease.");
        Check(Path.GetFileName(configured.WorkerExecutable) == executableName &&
              configured.WorkerArguments.Count == 0 &&
              !configured.UsesGenericWorkerHost,
            "The supervisor did not start the exact validated package executable.");
    }

    private static string CreatePackage(
        string destination,
        string output,
        string executable,
        string id,
        string version)
    {
        var package = Path.Combine(destination, $"{id}-{version}.wrwidget");
        var manifest = Manifest(id, version, $"payload/{executable}");
        using var stream = new FileStream(
            package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        Write(archive, "manifest.json", ManifestJson.Serialize(manifest));
        foreach (var file in Directory.EnumerateFiles(output)
                     .Where(path => !path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                     .Order(StringComparer.Ordinal))
            Write(archive, "payload/" + Path.GetFileName(file), File.ReadAllBytes(file));
        return package;
    }

    private static string CreateSpotifyPackage(
        string repositoryRoot,
        string applicationOutput,
        string destination)
    {
        var package = Path.Combine(destination, "widgetrail.samples.spotify-0.3.0.wrwidget");
        using var stream = new FileStream(
            package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        Write(archive, "manifest.json", File.ReadAllBytes(Path.Combine(
            repositoryRoot, "samples", "SpotifyWidget", "manifest.json")));
        Write(archive, "styles/default.wrss", File.ReadAllBytes(Path.Combine(
            repositoryRoot, "samples", "SpotifyWidget", "styles", "default.wrss")));
        foreach (var icon in Directory.EnumerateFiles(Path.Combine(
                     repositoryRoot, "samples", "SpotifyWidget", "assets", "icons"), "*.svg"))
            Write(archive, "assets/icons/" + Path.GetFileName(icon), File.ReadAllBytes(icon));
        var payload = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        AddGraph(applicationOutput);
        Write(archive, "web/player.html", File.ReadAllBytes(Path.Combine(repositoryRoot, "samples", "SpotifyWidget", "web", "player.html")));
        Write(archive, "web/web-session.js", File.ReadAllBytes(Path.Combine(repositoryRoot, "src", "WidgetSdk", "WebSessionRuntime.js")));
        foreach (var (path, bytes) in payload) Write(archive, "payload/" + path, bytes);
        return package;

        void AddGraph(string graph)
        {
            var prefix = Path.TrimEndingDirectorySeparator(graph) +
                         Path.DirectorySeparatorChar;
            foreach (var file in Directory.EnumerateFiles(graph, "*", SearchOption.AllDirectories)
                         .Where(path => !path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) &&
                                        !path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                                        !Path.GetFileName(path).Equals(
                                            "Microsoft.Windows.SDK.NET.dll",
                                            StringComparison.Ordinal)))
            {
                var relative = file[prefix.Length..].Replace('\\', '/');
                var bytes = File.ReadAllBytes(file);
                if (payload.TryGetValue(relative, out var current))
                {
                    Check(current.AsSpan().SequenceEqual(bytes),
                        $"The Spotify application graphs disagree on {relative}.");
                    continue;
                }
                payload.Add(relative, bytes);
            }
        }
    }

    private static string CreatePlayniteLibraryPackage(
        string repositoryRoot,
        string applicationOutput,
        string destination)
    {
        var package = Path.Combine(
            destination, "widgetrail.samples.playnite-library-0.2.2.wrwidget");
        using var stream = new FileStream(
            package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var widgetRoot = Path.Combine(
            repositoryRoot, "samples", "PlayniteLibraryWidget");
        Write(archive, "manifest.json", File.ReadAllBytes(Path.Combine(
            widgetRoot, "manifest.json")));
        Write(archive, "styles/default.wrss", File.ReadAllBytes(Path.Combine(
            widgetRoot, "styles", "default.wrss")));
        foreach (var icon in Directory.EnumerateFiles(Path.Combine(widgetRoot, "assets", "icons"), "*.svg"))
            Write(archive, "assets/icons/" + Path.GetFileName(icon), File.ReadAllBytes(icon));
        foreach (var file in Directory.EnumerateFiles(
                     applicationOutput, "*", SearchOption.AllDirectories)
                 .Where(path => !path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) &&
                                !path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                 .Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(applicationOutput, file).Replace('\\', '/');
            Write(archive, "payload/" + relative, File.ReadAllBytes(file));
        }
        return package;
    }

    private static WidgetManifest Manifest(string id, string version, string executable) => new()
    {
        Id = id,
        Publisher = id[..id.LastIndexOf('.')],
        Name = id,
        Version = version,
        HostApi = new HostApiRange("1.0", 1),
        Entrypoint = new WidgetEntrypoint(
            WidgetEntrypointRuntimes.FullTrustApplicationV1,
            Executable: executable),
        Permissions = [],
        OptionalPermissions = [],
        Architectures = ["x64"],
    };

    private static (string CatalogPath, string WorkerHostPath) CreateTrustedCatalog(
        string directory)
    {
        var worker = Path.Combine(directory, "trusted-worker.exe");
        File.Copy(Environment.ProcessPath!, worker);
        var catalog = Path.Combine(directory, "trusted-catalog.json");
        File.WriteAllText(catalog, """
            {
              "catalogVersion": 1,
              "widgets": [],
              "bundledWidgets": [],
              "genericWorkerExecutable": "trusted-worker.exe"
            }
            """);
        return (catalog, worker);
    }

    private static string FixtureOutput(string root, string name) => Path.Combine(
        root, "tests", name, "bin", VerificationInstallation.Configuration,
        "net10.0", "win-x64");

    private static string RepositoryRoot()
    {
        for (var current = new DirectoryInfo(AppContext.BaseDirectory);
             current is not null;
             current = current.Parent)
            if (Directory.Exists(Path.Combine(current.FullName, "src", "WidgetBridge")))
                return current.FullName;
        throw new InvalidOperationException("Repository root was not found.");
    }

    private static ViewNode Find(ViewNode node, string id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
        {
            try { return Find(child, id); }
            catch (KeyNotFoundException) { }
        }
        throw new KeyNotFoundException(id);
    }

    private static ViewNode? TryFind(ViewNode node, string id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
            if (TryFind(child, id) is { } found) return found;
        return null;
    }

    private static int ParseRun(string evidence)
    {
        var token = evidence.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Single(part => part.StartsWith("run=", StringComparison.Ordinal));
        return int.Parse(token.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Write(ZipArchive archive, string path, ReadOnlySpan<byte> bytes)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.NoCompression);
        using var output = entry.Open();
        output.Write(bytes);
    }

    private static async Task ThrowsCodeAsync(string code, Func<Task> action)
    {
        try { await action(); }
        catch (WidgetPackageException exception) when (exception.Code == code) { return; }
        throw new InvalidOperationException($"Expected package failure '{code}'.");
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private sealed class ScenarioDirectory : IDisposable
    {
        internal ScenarioDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"wrail-full-trust-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
