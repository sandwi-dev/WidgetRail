using System.Globalization;
using System.Diagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.PlatformBroker;
using WidgetRail.WindowsAudioProvider;
using WidgetRail.WindowsNetworkProvider;
using WidgetRail.WindowsActivityProvider;
using WidgetRail.WindowsBluetoothProvider;
using WidgetRail.WindowsMediaProvider;
using WidgetRail.WindowsCommunityProvider;

namespace WidgetRail.WidgetBridge;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var entered = DateTime.UtcNow;
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (args is ["--display-profile-guard"])
                return await WidgetRail.WindowsDisplayProvider.DisplayRestoreGuard.RunAsync().ConfigureAwait(false);
            if (args is ["--display-profile-guard", var guardPipe] &&
                guardPipe.StartsWith("WidgetRail.DisplayGuard.", StringComparison.Ordinal) &&
                Guid.TryParseExact(guardPipe["WidgetRail.DisplayGuard.".Length..], "N", out _))
                return await WidgetRail.WindowsDisplayProvider.DisplayRestoreGuard.RunAsync(guardPipe).ConfigureAwait(false);
            var pipeName = RequiredValue(args, "--host-pipe");
            var startupWidget = OptionalValue(args, "--startup-widget");
            if (startupWidget is not null && (startupWidget.Length is < 1 or > 128 ||
                startupWidget.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_'))))
                throw new ArgumentException("Invalid startup widget identifier.");
            var catalogPath = RequiredValue(args, "--catalog");
            var acceptTimeout = OptionalInt(args, "--accept-timeout-ms", 10_000, 100, 60_000);
            var maximumBytes = OptionalInt(args, "--max-message-bytes",
                BridgeProtocol.DefaultMaximumMessageBytes, 256, BridgeProtocol.AbsoluteMaximumMessageBytes);
            var bridgeSessionGeneration = OptionalLong(
                args, "--bridge-session-generation", 1, 1, long.MaxValue);
            var residencyBudget = ResolveWorkerResidencyBudget(args);
            using var shutdown = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                shutdown.Cancel();
            };
            var settingsPaths = OptionalValue(args, "--settings-root") is { } settingsRoot
                ? new PlatformSettingsPaths(settingsRoot)
                : PlatformSettingsPaths.CreateDefault();
            var installationRoot = Path.GetDirectoryName(Path.GetFullPath(catalogPath))
                ?? Environment.CurrentDirectory;
            var installedCatalogRoot = ResolveInstalledCatalogRoot(args, settingsPaths.RootDirectory);
            var workerHostExecutable = Path.Combine(
                installationRoot, "runtime", "WidgetWorkerHost", "WidgetWorkerHost.exe");
            await using var mediaDiagnostics = new MediaSessionsDiagnosticLog(
                Path.Combine(settingsPaths.RootDirectory, "overlay.log"),
                bridgeSessionGeneration);
            try
            {
                using var process = Process.GetCurrentProcess();
                mediaDiagnostics.RecordBridgeStartupPhase("pre-main",
                    (long)(entered - process.StartTime.ToUniversalTime()).TotalMilliseconds);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            { /* Startup timing is best effort. */ }
            var trustedCatalogStarted = Stopwatch.GetTimestamp();
            var settingsStore = new PlatformSettingsStore(settingsPaths);
            PlatformSettingsDocument initialSettings;
            try { initialSettings = await settingsStore.LoadAsync(shutdown.Token).ConfigureAwait(false); }
            catch (PlatformSettingsException) { initialSettings = PlatformSettingsDocument.Default; }
            var trustedCatalog = BridgeCatalog.LoadTrustedObserved(
                catalogPath, installedCatalogRoot);
            var consentStore = new ConsentStore(
                Path.Combine(settingsPaths.RootDirectory, "consent"));
            await PrepareBundledPermissionsAsync(trustedCatalog.Catalog, consentStore, shutdown.Token)
                .ConfigureAwait(false);
            var stopState = new WidgetStopStateStore(settingsPaths);
            var userWebApps = new UserWebAppStore(settingsPaths);
            var catalog = trustedCatalog.Catalog.WithWidgetSettings(initialSettings.BuiltInWidgets)
                .WithStoppedWidgets(await stopState.LoadAsync(shutdown.Token).ConfigureAwait(false));
            mediaDiagnostics.RecordBridgeStartupPhase(
                "trusted-catalog-ready",
                (long)Stopwatch.GetElapsedTime(trustedCatalogStarted).TotalMilliseconds);
            Task? initialWidgetSeeding = null;
            await using var catalogMonitor = new BridgeCatalogMonitor(
                catalogPath, installedCatalogRoot, workerHostExecutable, catalog,
                initialDiagnostics: trustedCatalog.Warnings,
                installedCatalogPending: true,
                loadCatalog: null,
                catalogLoadObserved: mediaDiagnostics.RecordInstalledCatalogLoad,
                initialWidgetRejections: trustedCatalog.WidgetRejections,
                settingsFilePath: settingsPaths.SettingsFile,
                loadProgressively: async (cancellationToken, publish) =>
                {
                    // Settings is already published. Seed once in the deferred
                    // catalog lane; watch-triggered reload cancellation must not
                    // abandon an in-progress package publication.
                    initialWidgetSeeding ??= BridgeInitialWidgetSeeder.SeedAsync(
                        installationRoot, installedCatalogRoot, Console.Error.WriteLine, shutdown.Token, settingsPaths.RootDirectory);
                    await initialWidgetSeeding.WaitAsync(cancellationToken).ConfigureAwait(false);
                    var settings = await settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
                    var apps = await userWebApps.ReadAsync(cancellationToken).ConfigureAwait(false);
                    var stopped = await stopState.LoadAsync(cancellationToken).ConfigureAwait(false);
                    BridgeCatalogLoadResult Configure(BridgeCatalogLoadResult value) => value with {
                        Catalog = value.Catalog.WithWidgetSettings(settings.BuiltInWidgets).WithUserWebApps(apps).WithStoppedWidgets(stopped) };
                    var loaded = await BridgeCatalog.LoadWithInstalledObservedAsync(catalogPath,
                        installedCatalogRoot, workerHostExecutable, cancellationToken,
                        startupWidget is null ? [] : [startupWidget],
                        (progress, token) => publish(Configure(progress), token)).ConfigureAwait(false);
                    await PrepareBundledPermissionsAsync(loaded.Catalog, consentStore, cancellationToken).ConfigureAwait(false);
                    await CaptureReplayPreferencesAdapter.RecoverReviewedUpdateAsync(settingsPaths.RootDirectory,
                        consentStore, loaded.Catalog, Console.Error.WriteLine, cancellationToken).ConfigureAwait(false);
                    return Configure(loaded);
                });
            catalogMonitor.Diagnostics += (_, warnings) =>
            {
                foreach (var warning in warnings)
                    Console.Error.WriteLine($"Widget catalog warning: {warning}");
            };
            foreach (var warning in trustedCatalog.Warnings)
                Console.Error.WriteLine($"Widget catalog warning: {warning}");
            mediaDiagnostics.RecordBridgeSessionStarted(Environment.ProcessId);
            var appearanceStarted = Stopwatch.GetTimestamp();
            await using var appearance = new PlatformAppearanceService(
                settingsPaths,
                new ThemeManager(settingsStore, new ThemeCatalog(settingsPaths)));
            await appearance.StartAsync(shutdown.Token).ConfigureAwait(false);
            mediaDiagnostics.RecordBridgeStartupPhase("appearance-ready",
                (long)Stopwatch.GetElapsedTime(appearanceStarted).TotalMilliseconds);
            var backendStarted = Stopwatch.GetTimestamp();
            await using var communityBackend = new WindowsCommunityPlatformBackend(
                Path.Combine(settingsPaths.RootDirectory, "widget-state"));
            var applicationBackend = new WidgetRail.WindowsAppLibraryProvider.WindowsAppLibraryProvider(installedCatalogRoot);
            var captureLibrary = new CaptureLibraryStore(Path.Combine(settingsPaths.RootDirectory, "capture-library-v2"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "WidgetRail", "Captures"),
                WindowsCaptureImageCodec.CreateContextAsync, WindowsCaptureImageCodec.CreateThumbnailAsync, WindowsCaptureImageCodec.InspectAsync, WindowsFileOperations.RecycleAsync)
            {
                CaptureManagers = () => catalogMonitor.Current.IntentWidgets
                    .Where(w => w.DeclaredCapabilities.Contains(PlatformCapabilities.CaptureLibraryManageV1))
                    .Select(w => (new BrokerWidgetIdentity(w.PackageId, w.PublisherId, w.InstanceId), w.Name)).ToArray(),
                LinkedOriginalRecycler = WindowsFileOperations.RecycleLinkedAsync,
                StartupPhase = mediaDiagnostics.RecordBridgeStartupPhase
            };
            CaptureEditPreviewFiles.CleanupExpired();
            CaptureLibraryEditRequests.Configure(WindowsCaptureEditCodec.EncodeAsync,
                WindowsCaptureEditCodec.ValidateSourceAsync, CaptureEditPreviewFiles.CreateAsync);
            WidgetBridgeServer? replayAuthority = null;
            var replaySettings = CaptureReplayPreferencesAdapter.Read((await settingsStore.LoadAsync(shutdown.Token).ConfigureAwait(false)).ReplayCapture);
            var replay = new CaptureReplayService(captureLibrary, replaySettings,
                (next, expected, token) => CaptureReplayPreferencesAdapter.SaveAsync(settingsStore, next, expected, token),
                (actor, capability, token) => replayAuthority?.AuthorizeReplayFeatureAsync(actor, capability, token) ??
                    Task.FromResult(WidgetRail.WidgetProtocol.CaptureReplayIssue.HostUnavailable), TimeProvider.System,
                async token => CaptureReplayPreferencesAdapter.Read((await settingsStore.LoadAsync(token).ConfigureAwait(false)).ReplayCapture),
                Path.Combine(settingsPaths.RootDirectory, "diagnostics", "replay-history.json"));
            await using var platformBackend = new CompositePlatformBrokerBackend(
                new WindowsAudioPlatformBackend(),
                new WindowsNetworkPlatformBackend(),
                new WindowsActivityPlatformBackend(),
                new WindowsBluetoothPlatformBackend(pairingDiagnostic: mediaDiagnostics.RecordBluetoothPairing),
                new WindowsMediaPlatformBackend(),
                applicationBackend,
                communityBackend,
                communityBackend,
                communityBackend,
                power: new WidgetRail.WindowsPowerProvider.WindowsPowerPlatformBackend(),
                displays: new WidgetRail.WindowsDisplayProvider.WindowsDisplayProfilesBackend(
                    settingsPaths.RootDirectory, Path.Combine(AppContext.BaseDirectory, "WidgetBridge.exe")),
                performance: new WidgetRail.WindowsPerformanceProvider.WindowsPerformanceBackend(applicationBackend,
                    Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Performance", "PerformanceCollector.exe")),
                    new WidgetRail.PerformanceTelemetry.FpsDiagnosticLog(Path.Combine(settingsPaths.RootDirectory, "diagnostics", "fps-collector.log")).Write),
                captureLibrary: captureLibrary) { CaptureReplay = replay };
            mediaDiagnostics.RecordBridgeStartupPhase("platform-backends-ready",
                (long)Stopwatch.GetElapsedTime(backendStarted).TotalMilliseconds);
            var serverStarted = Stopwatch.GetTimestamp();
            captureLibrary.StartSources();
            await using var server = new WidgetBridgeServer(
                pipeName, catalog, maximumBytes, appearance, consentStore, platformBackend,
                catalogMonitor, residencyBudget,
                mediaDiagnostics.Record,
                mediaDiagnostics.RecordLifetime,
                mediaDiagnostics.RecordRequestFailure,
                Path.Combine(settingsPaths.RootDirectory, "worker-diagnostics"), settingsStore)
            {
                PipeReady = () => mediaDiagnostics.RecordBridgeStartupPhase("main-to-pipe",
                    (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds),
            };
            replayAuthority = server;
            mediaDiagnostics.RecordBridgeStartupPhase("control-plane-created",
                (long)Stopwatch.GetElapsedTime(serverStarted).TotalMilliseconds);
            catalogMonitor.Start();
            mediaDiagnostics.RecordBridgeStartupPhase("installed-catalog-pending",
                (long)Stopwatch.GetElapsedTime(trustedCatalogStarted).TotalMilliseconds);
            try
            {
                await server.RunAsync(TimeSpan.FromMilliseconds(acceptTimeout), shutdown.Token)
                    .ConfigureAwait(false);
            }
            finally
            {
                shutdown.Cancel();
                if (initialWidgetSeeding is { } seeding)
                {
                    try { await seeding.ConfigureAwait(false); }
                    catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
                }
            }
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Widget bridge failed: {exception.Message}");
            return 1;
        }
    }

    private static async Task PrepareBundledPermissionsAsync(
        BridgeCatalog catalog, ConsentStore consentStore, CancellationToken cancellationToken)
    {
        try
        {
            await catalog.EnsureBundledPermissionDefaultsAsync(consentStore, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is BrokerException or IOException or UnauthorizedAccessException)
        {
            // Preserve Settings and ordinary Bridge startup when consent is
            // unavailable. Existing broker checks continue to fail closed.
            Console.Error.WriteLine("Bundled widget permissions could not be initialized; review permission diagnostics in Settings.");
        }
    }

    private static string RequiredValue(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        if (index < 0 || index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
            throw new ArgumentException($"Missing required argument {name}.");
        return args[index + 1];
    }

    private static int OptionalInt(string[] args, string name, int fallback, int minimum, int maximum)
    {
        var index = Array.IndexOf(args, name);
        if (index < 0) return fallback;
        if (index + 1 >= args.Length ||
            !int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value < minimum || value > maximum)
            throw new ArgumentException($"Invalid value for {name}.");
        return value;
    }

    private static long OptionalLong(
        string[] args,
        string name,
        long fallback,
        long minimum,
        long maximum)
    {
        var index = Array.IndexOf(args, name);
        if (index < 0) return fallback;
        if (index + 1 >= args.Length ||
            !long.TryParse(
                args[index + 1],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value) ||
            value < minimum || value > maximum)
            throw new ArgumentException($"Invalid value for {name}.");
        return value;
    }

    private static string? OptionalValue(string[] args, string name)
    {
        var matches = Enumerable.Range(0, args.Length)
            .Where(index => string.Equals(args[index], name, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0) return null;
        if (matches.Length != 1 || matches[0] + 1 >= args.Length ||
            string.IsNullOrWhiteSpace(args[matches[0] + 1]) ||
            args[matches[0] + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Invalid value for {name}.");
        return args[matches[0] + 1];
    }

    internal static string ResolveInstalledCatalogRoot(string[] args, string settingsRoot)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsRoot);
        return OptionalValue(args, "--installed-catalog-root") is { } requestedCatalog
            ? Path.GetFullPath(requestedCatalog)
            : Path.Combine(Path.GetFullPath(settingsRoot), global::WidgetRail.WidgetProtocol.WidgetPackagePolicy.CatalogFolder);
    }

    internal static WorkerResidencyBudgetOptions ResolveWorkerResidencyBudget(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Contains("--max-resident-memory-mb", StringComparer.Ordinal))
            throw new ArgumentException(
                "--max-resident-memory-mb is no longer supported; worker memory is reported, not capped.");
        var requestedMaximum = OptionalValue(args, "--max-resident-workers");
        int? maximumApplicationWorkers = null;
        if (requestedMaximum is not null)
        {
            if (!int.TryParse(
                    requestedMaximum,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsedMaximum) || parsedMaximum < 1)
                throw new ArgumentException("Invalid value for --max-resident-workers.");
            maximumApplicationWorkers = parsedMaximum;
        }
        return new WorkerResidencyBudgetOptions
        {
            MaximumApplicationWorkers = maximumApplicationWorkers,
        };
    }
}
