using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetStyling;
using CatalogService = WidgetRail.WidgetCatalog.WidgetCatalog;

namespace WidgetRail.WidgetBridge;

internal sealed record ConfiguredWidget
{
    public required string Id { get; init; }
    public required string PackageId { get; init; }
    public required string PublisherId { get; init; }
    public required string Name { get; init; }
    public required string InstanceId { get; init; }
    public WidgetGlyph Icon { get; init; } = WidgetGlyph.Connection;
    public WidgetPackageIcon? PackageIcon { get; init; }
    [JsonIgnore]
    public bool IsStopped { get; init; }
    [JsonIgnore]
    public bool CanStop => !BridgeCatalog.IsEssentialSettings(this);
    /// <summary>Immutable declaration; native-window authority remains host-only.</summary>
    public bool PinningSupported { get; init; }
    public bool FullWidgetPinningSupported { get; init; }
    public required string WorkerExecutable { get; init; }
    [JsonIgnore]
    public WidgetRail.PlatformSettings.UserWebApp? UserWebApp { get; init; }
    public string? StyleFile { get; init; }
    /// <summary>Optional sealed package supplying icons and intent declarations for a host-configured dedicated worker.</summary>
    public string? IconPackageRoot { get; init; }
    public IReadOnlyList<string> WorkerArguments { get; init; } = [];
    public IReadOnlyList<string> DeclaredCapabilities { get; init; } = [];
    /// <summary>Copied only from a validated package manifest; never provided by worker IPC.</summary>
    [JsonIgnore]
    public WidgetIntentDeclarations? Intents { get; init; }
    [JsonIgnore]
    public IReadOnlyList<WidgetNotificationCategory> NotificationCategories { get; init; } = [];
    [JsonIgnore]
    public IReadOnlyList<WidgetDockPanel>? DockPanels { get; init; }
    [JsonIgnore]
    public IReadOnlyList<TrayActionDefinition> TrayActions { get; init; } = [];
    /// <summary>Set only after sealed bundled admission; never accepted from JSON.</summary>
    [JsonIgnore]
    public bool GrantsBundledPermissionDefaults { get; init; }
    [JsonIgnore]
    internal bool MatchesControllerMapperRelease { get; init; }
    /// <summary>
    /// Trusted host policy. This member is never read from catalog JSON or a
    /// widget manifest; installed community packages are marked during merge.
    /// </summary>
    [JsonIgnore]
    public bool RequiresAppContainer { get; init; }
    /// <summary>
    /// Trusted host execution policy derived from an installed manifest's
    /// validated runtime. It is never accepted from trusted catalog JSON.
    /// </summary>
    [JsonIgnore]
    public WidgetExecutionTrust ExecutionTrust { get; init; } =
        WidgetExecutionTrust.Sandboxed;
    [JsonIgnore]
    public string? IsolationKey { get; init; }
    [JsonIgnore]
    public string? AuthorityGeneration { get; init; }
    [JsonIgnore]
    public IReadOnlyList<string> ReadOnlyPaths { get; init; } = [];
    [JsonIgnore]
    public Func<CancellationToken, IWidgetProcessContentLease>?
        ContentLeaseFactory { get; init; }
    /// <summary>
    /// Trusted catalog provenance. Only the packaged generic loader receives
    /// its closed startup-exit diagnostic vocabulary.
    /// </summary>
    [JsonIgnore]
    public bool UsesGenericWorkerHost { get; init; }
    internal bool UsesNativeWorker { get; init; }
    /// <summary>
    /// Optional author guidance used only for bounded diagnostics. It never
    /// configures Job containment or host admission.
    /// </summary>
    [JsonPropertyName("memoryLimitMb")]
    public int? MemoryRequestMb { get; init; }
    /// <summary>
    /// Validated residency policy. For installed packages this is copied from
    /// the immutable manifest; a worker cannot alter it through IPC.
    /// </summary>
    public WidgetResidencyPolicy ResidencyPolicy { get; init; } = new();
    public IReadOnlyList<BridgeQuickActionDescriptor> QuickActions { get; init; } = [];
    [JsonIgnore]
    public WrssTheme? CompiledTheme { get; init; }
    [JsonIgnore]
    public WrssPackageResult StylePackage { get; init; } = new([], []);
    [JsonIgnore]
    public string WorkerFingerprint { get; init; } = string.Empty;
    [JsonIgnore]
    public string CatalogFingerprint { get; init; } = string.Empty;
    /// <summary>
    /// Host-validated package root used only to resolve protocol-v22 media
    /// adapter assets. Workers never receive or choose this authority.
    /// </summary>
    [JsonIgnore]
    public string? PackageRoot { get; init; }
    [JsonIgnore]
    public IReadOnlyDictionary<string, VerifiedPackageFile> VerifiedPackageFiles { get; init; } =
        new Dictionary<string, VerifiedPackageFile>(StringComparer.Ordinal);
    [JsonIgnore]
    public string PackageContentDigest { get; init; } = string.Empty;
    [JsonIgnore]
    public string PackageVersion { get; init; } = string.Empty;
    [JsonIgnore]
    public IReadOnlyDictionary<string, ResolvedPackageIconMetadata> PackageIconAssets { get; init; } =
        new Dictionary<string, ResolvedPackageIconMetadata>(StringComparer.Ordinal);
    [JsonIgnore]
    public IReadOnlySet<string> DeclaredPackageIconAssetIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);
    [JsonIgnore]
    public string? PackageIconAdmissionFailure { get; init; }

    public BridgeWidgetDescriptor PublicDescriptor() => new()
    {
        PackageId = PackageId,
        PublisherId = PublisherId,
        Id = Id,
        Name = Name,
        InstanceId = InstanceId,
        RuntimeGeneration = WorkerFingerprint[..32].ToLowerInvariant(),
        PresentationGeneration = CatalogFingerprint[..32].ToLowerInvariant(),
        Icon = Icon,
        PackageIcon = PackageIcon,
        IsStopped = IsStopped,
        CanStop = CanStop,
        NotificationCategories = NotificationCategories,
        DockPanels = DockPanels,
        TrayActions = TrayActions.Count > 0 ? TrayActions : null,
        CanManage = Id != "settings" && (PackageRoot is not null || UserWebApp is not null),
        IsUserWebApp = UserWebApp is not null,
        PackageContentDigest = PackageIconAssets.Count == 0
            ? string.Empty
            : PackageContentDigest,
        IconAssets = PackageIconAssets.Values
            .OrderBy(asset => asset.AssetId, StringComparer.Ordinal)
            .Select(asset => new BridgePackageIconAssetDescriptor(
                asset.AssetId, asset.SourceSha256, asset.NormalizedSha256,
                asset.SourceBytes, asset.NormalizedBytes))
            .ToArray(),
        PinningSupported = PinningSupported,
        FullWidgetPinningSupported = FullWidgetPinningSupported,
        // Availability is a declared feature, never trust in a claimed publisher.
        // The protected host operation rechecks content-scoped consent before
        // reading scan results or passing a secret to Windows.
        ProtectedWifiPromptSupported =
            DeclaredCapabilities.Contains(PlatformCapabilities.NetworkWifiReadV1, StringComparer.Ordinal) &&
            DeclaredCapabilities.Contains(PlatformCapabilities.NetworkWifiConnectV1, StringComparer.Ordinal),
        QuickActions = QuickActions,
    };
}

internal sealed record BridgeCatalogDocument
{
    public int CatalogVersion { get; init; } = 1;
    public string? ControllerMapperContentDigest { get; init; }
    public IReadOnlyList<ConfiguredWidget> Widgets { get; init; } = [];
    /// <summary>
    /// Platform-owned packages that intentionally use the same generic worker,
    /// capability-free AppContainer, and broker path as installed packages.
    /// Only shell presentation metadata lives here; executable identity,
    /// capabilities, resource limits, and residency come from manifest.json.
    /// </summary>
    public IReadOnlyList<BundledWidgetDefinition> BundledWidgets { get; init; } = [];
    public string GenericWorkerExecutable { get; init; } =
        "runtime/WidgetWorkerHost/WidgetWorkerHost.exe";
}

internal sealed record BundledWidgetDefinition
{
    public required string Id { get; init; }
    /// <summary>Host-pinned package identity; must exactly match manifest.json.</summary>
    public required string PackageId { get; init; }
    public required string InstanceId { get; init; }
    public required string PackageRoot { get; init; }
    public WidgetGlyph Icon { get; init; } = WidgetGlyph.Connection;
    public IReadOnlyList<BridgeQuickActionDescriptor> QuickActions { get; init; } = [];
}

internal sealed record BridgeCatalogWidgetRejection(
    string WidgetId,
    string Code);

public sealed class BridgeCatalog
{
    private const int MaximumWidgetDeclarations = 256;
    private readonly IReadOnlyDictionary<string, ConfiguredWidget> _configured;
    private readonly IReadOnlyList<ConfiguredWidget> _ordered;
    private readonly string _fingerprint;

    internal BridgeCatalog(IEnumerable<ConfiguredWidget> configured, bool isComplete = true)
    {
        IsComplete = isComplete;
        _ordered = configured.ToArray();
        _configured = _ordered.ToDictionary(widget => widget.Id, StringComparer.Ordinal);
        _fingerprint = Fingerprint(_ordered.Select(widget => widget.CatalogFingerprint));
        RegisteredIntentHandlers = _ordered.SelectMany(widget => (widget.Intents?.Handles ?? [])
            .Where(handler => !widget.IsStopped || handler.Id == WidgetIntentContracts.OpenSummaryProvider)
            .Select(handler => new BridgeIntentSignature(handler.Id, handler.Version, CompiledWidgetIntentContract.Create(handler).SchemaDigest,
                handler.Id == WidgetIntentContracts.OpenSummaryProvider ? widget.PackageId : null)))
            .Distinct().ToArray();
    }

    public IReadOnlyList<BridgeWidgetDescriptor> Widgets =>
        _ordered.Select(widget => widget.PublicDescriptor()).ToArray();
    internal IReadOnlyList<BridgeIntentSignature> RegisteredIntentHandlers { get; }
    internal IReadOnlyList<ConfiguredWidget> IntentWidgets => _ordered;
    // Incomplete catalogs admit available widgets, but cannot prove that absent
    // installed widgets were removed. This metadata travels with the revision.
    internal bool IsComplete { get; }

    internal BridgeCatalog WithCompleteness(bool isComplete) =>
        isComplete == IsComplete ? this : new(_ordered, isComplete);

    internal BridgeCatalog WithWidgetSettings(WidgetRail.PlatformSettings.BuiltInWidgetSettings settings) =>
        new(_ordered.Where(widget => widget.Id == "settings" || settings.IsEnabled(widget.PackageId)), IsComplete);

    internal BridgeCatalog WithUserWebApps(IReadOnlyList<WidgetRail.PlatformSettings.UserWebApp> apps)
    {
        var combined=_ordered.Where(w=>w.UserWebApp is null).ToList();
        foreach(var app in apps.Where(a=>a.Enabled))
        {
            if(!WidgetRail.PlatformSettings.UserWebAppStore.IsId(app.Id) || combined.Any(w=>w.Id==app.Id))
                throw new BridgeCatalogException("A local webapp identity is invalid or conflicts with another widget.");
            combined.Add(WithFingerprints(new ConfiguredWidget
            {
                Id=app.Id,PackageId=app.Id,PublisherId="widgetrail.local",Name=app.Name,InstanceId=app.Id+".default",
                Icon=WidgetGlyph.Connection,UserWebApp=app,WorkerExecutable="host-managed-webapp-v1",
                PinningSupported=true,FullWidgetPinningSupported=true,
                ResidencyPolicy=new(){Mode=WidgetResidencyPolicies.UnloadAfterIdle,IdleSeconds=300},
            }));
        }
        if(combined.Count>MaximumWidgetDeclarations)throw new BridgeCatalogException("The widget catalog is full.");
        return new(combined,IsComplete);
    }

    internal BridgeCatalog WithStoppedWidgets(IReadOnlyList<string> stoppedIds)
    {
        var stopped = stoppedIds.ToHashSet(StringComparer.Ordinal);
        return new(_ordered.Select(widget => WithFingerprints(widget with { IsStopped = widget.CanStop && stopped.Contains(widget.PackageId) })), IsComplete);
    }

    internal async Task EnsureBundledPermissionDefaultsAsync(
        ConsentStore consentStore, CancellationToken cancellationToken = default)
    {
        foreach (var widget in _ordered.Where(widget =>
                     widget.GrantsBundledPermissionDefaults && widget.DeclaredCapabilities.Count != 0))
            await consentStore.EnsureDefaultGrantsAsync(
                new(widget.PackageId, widget.PublisherId, widget.InstanceId),
                widget.DeclaredCapabilities, cancellationToken).ConfigureAwait(false);
    }

    internal ConfiguredWidget GetConfigured(string widgetId)
    {
        if (!_configured.TryGetValue(widgetId, out var widget))
            throw new BridgeProtocolException($"Unknown widget '{widgetId}'.");
        return widget;
    }

    internal ConfiguredWidget GetConfiguredPackage(string packageId) =>
        _ordered.SingleOrDefault(widget => widget.PackageId == packageId) ??
        throw new BridgeProtocolException($"Unknown package '{packageId}'.");

    internal ResolvedPackageIconPayload ResolvePackageIcon(
        string widgetId,
        string presentationGeneration,
        string assetId,
        string normalizedSha256)
    {
        var configured = GetConfigured(widgetId);
        if (!string.Equals(
                configured.CatalogFingerprint[..32], presentationGeneration,
                StringComparison.OrdinalIgnoreCase) ||
            !configured.PackageIconAssets.TryGetValue(assetId, out var metadata) ||
            !string.Equals(
                metadata.NormalizedSha256, normalizedSha256,
                StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(configured.PackageRoot))
            throw new BridgeStalePackageIconAuthorityException(
                "Package icon authority is stale or unavailable.");
        return PackageIconAssetResolver.Resolve(
            configured.PackageRoot, metadata, configured.VerifiedPackageFiles);
    }

    internal bool IsEquivalentTo(BridgeCatalog other) =>
        IsComplete == other.IsComplete &&
        string.Equals(_fingerprint, other._fingerprint, StringComparison.Ordinal);

    public static BridgeCatalog Load(string path) => LoadCore(
        path, isolateOptionalWidgets: false).Catalog;

    private static BridgeCatalogLoadResult LoadCore(
        string path,
        bool isolateOptionalWidgets)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory;
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        BridgeCatalogDocument document;
        try
        {
            document = JsonSerializer.Deserialize<BridgeCatalogDocument>(File.ReadAllBytes(fullPath), options)
                ?? throw new BridgeCatalogException("Catalog document was null.");
        }
        catch (JsonException exception)
        {
            throw new BridgeCatalogException("Catalog JSON is invalid or contains unknown properties.", exception);
        }
        if (document.CatalogVersion != 1)
            throw new BridgeCatalogException("Only catalog version 1 is supported.");
        if (document.Widgets is null || document.BundledWidgets is null ||
            document.Widgets.Count + document.BundledWidgets.Count > MaximumWidgetDeclarations)
            throw new BridgeCatalogException(
                $"Catalog must contain at most {MaximumWidgetDeclarations} widgets.");
        if (!IsSafePackageRelativePath(document.GenericWorkerExecutable, allowDirectory: false))
            throw new BridgeCatalogException("The generic worker executable path is invalid.");

        var declaredWidgetIds = new HashSet<string>(StringComparer.Ordinal);
        var declaredPackageIds = new HashSet<string>(StringComparer.Ordinal);
        var configuredSources = new List<ConfiguredWidget>();
        var bundledSources = new List<BundledWidgetDefinition>();
        var rejections = new List<BridgeCatalogWidgetRejection>();

        for (var index = 0; index < document.Widgets.Count; index++)
        {
            var source = document.Widgets[index];
            ValidateIdentifier(source.Id, "widget ID");
            ValidatePackageIdentity(source.PackageId, "package ID");
            if (!declaredWidgetIds.Add(source.Id))
                throw new BridgeCatalogException($"Widget ID '{source.Id}' is duplicated.");
            if (!declaredPackageIds.Add(source.PackageId))
                throw new BridgeCatalogException($"Package ID '{source.PackageId}' is duplicated.");
            configuredSources.Add(source);
        }
        for (var index = 0; index < document.BundledWidgets.Count; index++)
        {
            var source = document.BundledWidgets[index];
            ValidateIdentifier(source.Id, "bundled widget ID");
            ValidatePackageIdentity(source.PackageId, "bundled package ID");
            if (!declaredWidgetIds.Add(source.Id))
                throw new BridgeCatalogException($"Widget ID '{source.Id}' is duplicated.");
            if (!declaredPackageIds.Add(source.PackageId))
                throw new BridgeCatalogException($"Package ID '{source.PackageId}' is duplicated.");
            bundledSources.Add(source);
        }

        var workerHost = Path.GetFullPath(
            document.GenericWorkerExecutable.Replace('/', Path.DirectorySeparatorChar),
            directory);
        if (document.BundledWidgets.Count != 0)
            ValidateSharedWorker(directory, workerHost);

        var widgets = new Dictionary<string, ConfiguredWidget>(StringComparer.Ordinal);
        foreach (var source in configuredSources)
        {
            try
            {
                ValidatePackageIdentity(source.PublisherId, "publisher ID");
                ValidateIdentifier(source.InstanceId, "instance ID");
                ValidateLabel(source.Name, "widget name");
                if (source.WorkerArguments is null || source.WorkerArguments.Count > 64 ||
                    source.WorkerArguments.Any(argument => argument is null || argument.Length > 4096))
                    throw new BridgeCatalogException($"Widget '{source.Id}' has invalid worker arguments.");
                if (source.DeclaredCapabilities is null || source.DeclaredCapabilities.Count > 32 ||
                    source.DeclaredCapabilities.Any(capability =>
                        string.IsNullOrWhiteSpace(capability) || capability.Length > 128 ||
                        !PlatformCapabilities.IsManifestDeclarable(capability)) ||
                    source.DeclaredCapabilities.Distinct(StringComparer.Ordinal).Count() !=
                        source.DeclaredCapabilities.Count)
                    throw new BridgeCatalogException(
                        $"Widget '{source.Id}' has invalid declared capabilities.");
                if (source.MemoryRequestMb is <= 0)
                    throw new BridgeCatalogException(
                        $"Widget '{source.Id}' memoryLimitMb must be a positive advisory value.");
                if (source.ResidencyPolicy is null)
                    throw new BridgeCatalogException(
                        $"Widget '{source.Id}' residencyPolicy cannot be null.");
                var residencyErrors = new List<ManifestValidationError>();
                WidgetResidencyPolicies.Validate(
                    source.ResidencyPolicy,
                    "$.residencyPolicy",
                    (path, code, message) => residencyErrors.Add(new(path, code, message)));
                if (residencyErrors.Count != 0)
                    throw new BridgeCatalogException(
                        $"Widget '{source.Id}' has an invalid residency policy ({residencyErrors[0].Code}).");
                if (source.QuickActions is null || source.QuickActions.Count > 16)
                    throw new BridgeCatalogException($"Widget '{source.Id}' has too many quick actions.");
                ValidateQuickActions(source.Id, source.QuickActions);

                string executable;
                try
                {
                    executable = Path.GetFullPath(source.WorkerExecutable, directory);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or NotSupportedException)
                {
                    throw new BridgeCatalogException(
                        "invalid_path",
                        $"Worker executable path for '{source.Id}' is invalid.",
                        exception);
                }
                if (!File.Exists(executable))
                    throw new BridgeCatalogException($"Worker executable for '{source.Id}' does not exist.");
                var style = CompileTheme(source, directory);
                widgets.Add(source.Id, WithFingerprints(LoadConfiguredPackageMetadata(source with
                {
                    WorkerExecutable = executable,
                    CompiledTheme = style.Theme,
                    StylePackage = style.Package,
                }, directory)));
            }
            catch (Exception exception) when (
                isolateOptionalWidgets && !IsEssentialSettings(source) &&
                IsWidgetLocalAdmissionException(exception))
            {
                AddRejection(rejections, source.Id, "configured-widget", exception);
            }
        }
        foreach (var source in bundledSources)
        {
            try
            {
                var configured = LoadBundledWidget(source, directory, workerHost);
                widgets.Add(configured.Id, configured);
            }
            catch (Exception exception) when (
                isolateOptionalWidgets && IsWidgetLocalAdmissionException(exception))
            {
                AddRejection(rejections, source.Id, "bundled-widget", exception);
            }
        }
        var warnings = rejections.Take(64).Select(rejection =>
            $"Widget '{rejection.WidgetId}' was rejected ({rejection.Code}).").ToList();
        if (rejections.Count > warnings.Count)
            warnings.Add(
                $"{rejections.Count - warnings.Count} additional widget rejections were omitted from detailed logs.");
        warnings.AddRange(widgets.Values
            .Where(widget => widget.PackageIconAdmissionFailure is not null)
            .OrderBy(widget => widget.Id, StringComparer.Ordinal)
            .Select(widget =>
                $"Widget '{SafeDiagnostic(widget.Id)}' package icon was rejected; semantic fallback remains active."));
        return new BridgeCatalogLoadResult(new BridgeCatalog(widgets.Values), warnings)
        {
            WidgetRejections = rejections,
            ControllerMapperContentDigest = document.ControllerMapperContentDigest,
        };
    }

    public static Task<BridgeCatalogLoadResult> LoadWithInstalledAsync(
        string trustedCatalogPath,
        string installedCatalogRoot,
        string workerHostExecutable,
        CancellationToken cancellationToken = default) =>
        LoadWithInstalledObservedAsync(
            trustedCatalogPath,
            installedCatalogRoot,
            workerHostExecutable,
            cancellationToken);

    internal static async Task<BridgeCatalogLoadResult> LoadWithInstalledObservedAsync(
        string trustedCatalogPath,
        string installedCatalogRoot,
        string workerHostExecutable,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? priorityWidgetIds = null,
        Func<BridgeCatalogLoadResult, CancellationToken, Task>? publish = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installedCatalogRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerHostExecutable);
        var installedRoot = Path.GetFullPath(installedCatalogRoot);
        var trustedLoad = LoadTrustedObserved(trustedCatalogPath, installedRoot);
        var workerHost = Path.GetFullPath(workerHostExecutable);
        var warnings = trustedLoad.Warnings.ToList();
        var combined = trustedLoad.Catalog._ordered.ToList();
        var installed = new List<CatalogWidget>();
        var discoveryStarted = Stopwatch.GetTimestamp();
        try
        {
            await foreach (var widget in new CatalogService(installedRoot)
                .DiscoverEnabledAsync(priorityWidgetIds, cancellationToken).ConfigureAwait(false))
            {
                installed.Add(widget);
                AppendInstalledWidgets([widget], combined, warnings, installedRoot, workerHost,
                    trustedLoad.ControllerMapperContentDigest);
                if (publish is not null)
                    await publish(Result(false), cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return Result(true);
        }
        catch (WidgetPackageException exception) when (exception.Code == "catalog_changed")
        {
            // A concurrent enable/version/order edit supersedes this scan. It
            // is not evidence that already-admitted package bytes are corrupt.
            throw new BridgeCatalogSelectionChangedException();
        }
        catch (Exception exception) when (exception is WidgetPackageException or IOException or UnauthorizedAccessException)
        {
            var code = exception is WidgetPackageException package ? package.Code : "catalog_unavailable";
            warnings.Add($"Installed widget catalog was ignored ({SafeDiagnostic(code)}).");
            return new BridgeCatalogLoadResult(trustedLoad.Catalog, warnings.ToArray(), InstalledCatalogValid: false)
            {
                WidgetRejections = trustedLoad.WidgetRejections,
                InstalledCatalogObservation = new(false, installed.Count, installed.Count,
                    installed.Sum(widget => widget.ActiveVersion.VerifiedEntryCount),
                    installed.Sum(widget => widget.ActiveVersion.VerifiedTotalBytes), BoundedElapsedMilliseconds(discoveryStarted)),
            };
        }

        BridgeCatalogLoadResult Result(bool complete) => new(new BridgeCatalog(combined).WithCompleteness(complete), warnings.ToArray())
        {
            WidgetRejections = trustedLoad.WidgetRejections,
            InstalledCatalogObservation = complete ? new(true, installed.Count, installed.Count,
                installed.Sum(widget => widget.ActiveVersion.VerifiedEntryCount),
                installed.Sum(widget => widget.ActiveVersion.VerifiedTotalBytes), BoundedElapsedMilliseconds(discoveryStarted)) : null,
        };
    }

    private static void AppendInstalledWidgets(IEnumerable<CatalogWidget> widgets, List<ConfiguredWidget> combined,
        List<string> warnings, string installedRoot, string workerHost, string? controllerMapperContentDigest)
    {
        var known = combined.Select(widget => widget.Id).ToHashSet(StringComparer.Ordinal);
        var knownPackages = combined.Select(widget => widget.PackageId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var widget in widgets.Where(item => item.Enabled && !HostUtilityPackages.IsRetired(item.Id)))
        {
            if (combined.Count == 256)
            {
                warnings.Add("Enabled installed widgets exceeded the 256-widget host limit; remaining entries were ignored.");
                break;
            }
            var manifest = widget.ActiveVersion.Manifest;
            var authorityPublisherId = InstalledWidgetAuthority.PublisherId(
                widget.ActiveVersion);
            if (!IsBridgeIdentifier(manifest.Id) || !IsBridgeLabel(manifest.Name))
            {
                warnings.Add("An enabled installed widget had an ID or name outside bridge bounds and was ignored.");
                continue;
            }
            // The host reserves this route for its mapping commands. A Catalogue
            // install keeps its verified identity, sandbox and launch lease.
            // Only the exact content tree pinned by this host gets the route.
            var mapper = manifest.Id == "widgetrail.firstparty.controller-mapper";
            if (manifest.Id == "controller-mapper" || mapper &&
                (manifest.Publisher != "widgetrail.firstparty" || controllerMapperContentDigest is not { Length: 64 } ||
                 widget.ActiveVersion.ContentDigest != controllerMapperContentDigest))
            {
                warnings.Add("Controller Mapper requires the matching WidgetRail release package.");
                continue;
            }
            var route = mapper ? "controller-mapper" : manifest.Id;
            if (!known.Add(route) || !knownPackages.Add(manifest.Id))
            {
                warnings.Add($"Installed widget '{SafeDiagnostic(manifest.Id)}' conflicts with a trusted widget and was ignored.");
                continue;
            }
            if (!WidgetHostCompatibility.Evaluate(manifest).IsSupported)
            {
                warnings.Add($"Installed widget '{SafeDiagnostic(manifest.Id)}' is incompatible with this host and was ignored.");
                continue;
            }
            var declaredCapabilities = manifest.Permissions
                .Concat(manifest.OptionalPermissions)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (declaredCapabilities.Any(capability =>
                    !PlatformCapabilities.IsManifestDeclarable(capability)))
            {
                warnings.Add($"Installed widget '{SafeDiagnostic(manifest.Id)}' declares an unsupported capability and was ignored.");
                continue;
            }
            var executionTrust = WidgetManifestTrust.Resolve(manifest);
            var generic = manifest.Entrypoint.Runtime == WidgetEntrypointRuntimes.DotNetWorker;
            if (generic && !File.Exists(workerHost))
            {
                warnings.Add("Installed widgets are enabled, but the generic worker host is not packaged.");
                continue;
            }
            var packageRoot = widget.ActiveVersion.InstallPath;
            var entrypoint = Path.GetFullPath(
                WidgetEntrypointRuntimes.ResolvePackagePath(manifest.Entrypoint)
                    .Replace('/', Path.DirectorySeparatorChar),
                packageRoot);
            var styleFile = widget.ActiveVersion.VerifiedWrssDigests.ContainsKey(
                "styles/default.wrss")
                ? "styles/default.wrss"
                : null;
            CompiledWidgetStyle style;
            IReadOnlyDictionary<string, ResolvedPackageIconMetadata> iconAssets;
            var declaredIconAssetIds = (manifest.IconAssets ??
                    new Dictionary<string, WidgetPackageIconAsset>(StringComparer.Ordinal))
                .Keys.ToHashSet(StringComparer.Ordinal);
            var packageIcon = manifest.Presentation.PackageIcon;
            try
            {
                style = CompileTheme(new ConfiguredWidget
                {
                    Id = manifest.Id,
                    PackageId = manifest.Id,
                    PublisherId = manifest.Publisher,
                    Name = manifest.Name,
                    InstanceId = InstalledWidgetAuthority.InstanceId(widget.ActiveVersion),
                    WorkerExecutable = workerHost,
                    WorkerArguments = [],
                    StyleFile = styleFile,
                }, packageRoot, widget.ActiveVersion.VerifiedWrssDigests);
            }
            catch (Exception exception) when (exception is BridgeCatalogException or IOException or
                                               UnauthorizedAccessException)
            {
                warnings.Add($"Installed widget '{SafeDiagnostic(manifest.Id)}' has invalid styles and was ignored.");
                continue;
            }
            var iconMetadata = PackageIconAssetResolver.LoadAvailableMetadata(
                packageRoot, manifest, widget.ActiveVersion.VerifiedFiles);
            iconAssets = iconMetadata.Available;
            var packageIconFailure = iconMetadata.Unavailable.Values.FirstOrDefault();
            if (packageIcon is not null && !iconAssets.ContainsKey(packageIcon.AssetId))
                packageIcon = null;
            if (iconMetadata.Unavailable.Count != 0)
                warnings.Add(
                    $"Installed widget '{SafeDiagnostic(manifest.Id)}' has {iconMetadata.Unavailable.Count} unavailable package icon asset(s); semantic fallback remains active.");
            combined.Add(WithFingerprints(new ConfiguredWidget
            {
                Id = route,
                PackageId = manifest.Id,
                MatchesControllerMapperRelease = mapper,
                PublisherId = authorityPublisherId,
                Name = manifest.Name,
                InstanceId = InstalledWidgetAuthority.InstanceId(widget.ActiveVersion),
                Icon = manifest.Presentation.Icon,
                PackageIcon = packageIcon,
                PinningSupported = manifest.PinningSupported,
                FullWidgetPinningSupported = manifest.FullWidgetPinningSupported,
                WorkerExecutable = generic
                    ? workerHost
                    : entrypoint,
                WorkerArguments = generic
                    ?
                    [
                        "--package-root", packageRoot,
                        "--widget-assembly", entrypoint,
                        "--widget-type", manifest.Entrypoint.Type!,
                    ]
                    : [],
                DeclaredCapabilities = declaredCapabilities,
                Intents = manifest.Intents,
                NotificationCategories = manifest.NotificationCategories,
                TrayActions = manifest.TrayActions,
                DockPanels = manifest.Presentation.DockPanels,
                RequiresAppContainer = executionTrust == WidgetExecutionTrust.Sandboxed,
                ExecutionTrust = executionTrust,
                IsolationKey = executionTrust == WidgetExecutionTrust.Sandboxed
                    ? CommunityIsolationKey(authorityPublisherId, manifest.Id)
                    : null,
                AuthorityGeneration = manifest.Version,
                ReadOnlyPaths = [],
                ContentLeaseFactory = cancellationToken => AcquireInstalledContentLease(
                    installedRoot,
                    widget.ActiveVersion,
                    cancellationToken),
                UsesGenericWorkerHost = generic,
                UsesNativeWorker = manifest.Entrypoint.Runtime == WidgetEntrypointRuntimes.NativeWorkerV1,
                StyleFile = styleFile,
                MemoryRequestMb = manifest.ResourceRequest.MemoryMb,
                ResidencyPolicy = manifest.ResidencyPolicy ??
                    (manifest.BackgroundPolicy == "suspend"
                        ? new WidgetResidencyPolicy
                        {
                            Mode = WidgetResidencyPolicies.SuspendWhenHidden,
                        }
                        : new WidgetResidencyPolicy()),
                QuickActions = [],
                CompiledTheme = style.Theme,
                StylePackage = style.Package,
                PackageRoot = packageRoot,
                VerifiedPackageFiles = widget.ActiveVersion.VerifiedFiles,
                PackageContentDigest = widget.ActiveVersion.ContentDigest,
                PackageVersion = widget.ActiveVersion.Manifest.Version,
                PackageIconAssets = iconAssets,
                DeclaredPackageIconAssetIds = declaredIconAssetIds,
                PackageIconAdmissionFailure = packageIconFailure,
            }));
        }
    }

    internal static BridgeCatalog LoadTrusted(
        string trustedCatalogPath,
        string installedCatalogRoot)
        => LoadTrustedObserved(trustedCatalogPath, installedCatalogRoot).Catalog;

    internal static BridgeCatalogLoadResult LoadTrustedObserved(
        string trustedCatalogPath,
        string installedCatalogRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installedCatalogRoot);
        var loaded = LoadCore(trustedCatalogPath, isolateOptionalWidgets: true);
        return loaded with
        {
            Catalog = loaded.Catalog.WithSettingsCatalogRoot(
                Path.GetFullPath(installedCatalogRoot)),
        };
    }

    private BridgeCatalog WithSettingsCatalogRoot(string installedCatalogRoot)
    {
        var updated = _ordered.Select(widget =>
        {
            if (widget.RequiresAppContainer ||
                !string.Equals(widget.Id, "settings", StringComparison.Ordinal) ||
                !string.Equals(widget.PackageId, "widgetrail.firstparty.settings", StringComparison.Ordinal) ||
                !string.Equals(widget.PublisherId, "widgetrail.firstparty", StringComparison.Ordinal))
                return widget;
            return WithFingerprints(widget with
            {
                WorkerArguments =
                [
                    .. widget.WorkerArguments,
                    "--installed-widget-catalog-root",
                    installedCatalogRoot,
                ],
            });
        });
        return new BridgeCatalog(updated, IsComplete);
    }

    private static ConfiguredWidget WithFingerprints(ConfiguredWidget source)
    {
        var workerFingerprint = Fingerprint(
        [
            source.Id,
            source.PackageId,
            source.PublisherId,
            source.InstanceId,
            source.WorkerExecutable,
            source.UserWebApp?.Url ?? string.Empty,
            source.IsStopped ? "stopped" : "available",
            .. source.WorkerArguments,
            .. source.DeclaredCapabilities,
            .. (source.Intents is null ? Array.Empty<string>() : new[] { JsonSerializer.Serialize(source.Intents) }),
            JsonSerializer.Serialize(source.NotificationCategories),
            JsonSerializer.Serialize(source.TrayActions),
            .. (source.DockPanels is null ? Array.Empty<string>() : new[] { JsonSerializer.Serialize(source.DockPanels) }),
            source.ExecutionTrust.ToString(),
            source.RequiresAppContainer ? "appcontainer-required" : "job-only",
            source.IsolationKey ?? string.Empty,
            source.AuthorityGeneration ?? string.Empty,
            // Signed owner and instance IDs survive an update. An executable
            // generation must still change if the same version is reissued.
            .. (source.ContentLeaseFactory == null ? Array.Empty<string>() : new[] { source.PackageContentDigest }),
            source.ContentLeaseFactory is null
                ? "broad-read-authority"
                : "verified-content-lease-v1",
            .. source.ReadOnlyPaths,
            source.MemoryRequestMb?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            source.ResidencyPolicy.SchemaVersion.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            source.ResidencyPolicy.Mode,
            source.ResidencyPolicy.IdleSeconds?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        ]);
        var catalogFingerprint = Fingerprint(
        [
            workerFingerprint,
            source.Name,
            source.Icon.ToString(),
            source.PackageIcon?.AssetId ?? string.Empty,
            source.PackageIcon?.ColorMode.ToString() ?? string.Empty,
            source.PackageContentDigest,
            .. source.QuickActions.SelectMany(action => new[]
            {
                action.Id,
                action.Label,
                action.ActionId,
                action.SourceElementId,
                action.ControllerButton?.ToString() ?? string.Empty,
            }),
            .. source.VerifiedPackageFiles
                .OrderBy(file => file.Key, StringComparer.Ordinal)
                .SelectMany(file => new[]
                {
                    file.Key,
                    file.Value.Length.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    file.Value.Sha256,
                }),
            .. source.PackageIconAssets.Values
                .OrderBy(asset => asset.AssetId, StringComparer.Ordinal)
                .SelectMany(asset => new[]
                {
                    asset.AssetId,
                    asset.RelativePath,
                    asset.SourceSha256,
                    asset.NormalizedSha256,
                    asset.SourceBytes.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    asset.NormalizedBytes.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                }),
            .. source.DeclaredPackageIconAssetIds
                .Order(StringComparer.Ordinal)
                .Select(assetId => $"declared-icon:{assetId}"),
            .. CanonicalStyle(source.StylePackage),
        ]);
        return source with
        {
            WorkerFingerprint = workerFingerprint,
            CatalogFingerprint = catalogFingerprint,
        };
    }

    private static IEnumerable<string> CanonicalStyle(WrssPackageResult package)
    {
        foreach (var document in package.Documents)
        {
            yield return document.Source;
            foreach (var statement in document.Statements)
            {
                switch (statement)
                {
                case WrssImport import:
                    yield return "import";
                    yield return import.Path;
                    break;
                case WrssRule rule:
                    yield return "rule";
                    foreach (var selector in rule.Selectors) yield return selector.Text;
                    foreach (var declaration in rule.Declarations)
                    {
                        yield return declaration.Property;
                        yield return declaration.Value;
                    }
                    break;
                }
            }
        }
    }

    private static string Fingerprint(IEnumerable<string> values)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (var value in values)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string CommunityIsolationKey(string publisherId, string packageId) =>
        $"community-v2\n{publisherId}\n{packageId}";

    private static string BundledIsolationKey(string publisherId, string packageId) =>
        $"bundled-v1\n{publisherId}\n{packageId}";

    internal static bool IsEssentialSettings(ConfiguredWidget source) =>
        string.Equals(source.Id, "settings", StringComparison.Ordinal) &&
        string.Equals(source.PackageId, "widgetrail.firstparty.settings", StringComparison.Ordinal) &&
        string.Equals(source.PublisherId, "widgetrail.firstparty", StringComparison.Ordinal);

    private static bool IsWidgetLocalAdmissionException(Exception exception) =>
        exception is BridgeCatalogException { Code: not "invalid_shared_worker" } or
            IOException or UnauthorizedAccessException;

    private static void AddRejection(
        ICollection<BridgeCatalogWidgetRejection> rejections,
        string? requestedWidgetId,
        string fallbackWidgetId,
        Exception exception)
    {
        if (rejections.Count >= MaximumWidgetDeclarations) return;
        var widgetId = requestedWidgetId is not null && IsBridgeIdentifier(requestedWidgetId)
            ? requestedWidgetId!
            : fallbackWidgetId;
        var code = exception switch
        {
            BridgeCatalogException catalog => catalog.Code,
            UnauthorizedAccessException => "access_denied",
            IOException => "io_error",
            _ => "invalid_widget",
        };
        rejections.Add(new(widgetId, SafeDiagnostic(code)));
    }

    private static void ValidateSharedWorker(string catalogDirectory, string workerHost)
    {
        try
        {
            if (!File.Exists(workerHost))
                throw new BridgeCatalogException(
                    "invalid_shared_worker",
                    "The shared generic worker host for bundled widgets does not exist.");
            EnsureNoReparsePoints(catalogDirectory, workerHost, "generic worker host");
        }
        catch (Exception exception) when (
            exception is BridgeCatalogException or IOException or UnauthorizedAccessException)
        {
            if (exception is BridgeCatalogException { Code: "invalid_shared_worker" })
                throw;
            throw new BridgeCatalogException(
                "invalid_shared_worker",
                "The shared generic worker host for bundled widgets is invalid.",
                exception);
        }
    }

    private static ConfiguredWidget LoadConfiguredPackageMetadata(ConfiguredWidget source, string catalogDirectory)
    {
        if (source.IconPackageRoot is null) return source;
        if (!IsSafePackageRelativePath(source.IconPackageRoot, allowDirectory: true))
            throw new BridgeCatalogException("invalid_package_root", "Configured icon package path is invalid.");
        var packageRoot = Path.GetFullPath(
            source.IconPackageRoot.Replace('/', Path.DirectorySeparatorChar), catalogDirectory);
        EnsureNoReparsePoints(catalogDirectory, packageRoot, "configured icon package");
        InstalledPackageVerification verification;
        try
        {
            verification = InstalledPackageIntegrity.Verify(
                catalogDirectory, packageRoot, new WidgetCatalogOptions());
        }
        catch (Exception exception) when (exception is WidgetPackageException or IOException or UnauthorizedAccessException)
        {
            throw new BridgeCatalogException("invalid_integrity", "Configured icon package inventory is invalid.", exception);
        }
        var manifest = verification.Manifest;
        if (!string.Equals(manifest.Id, source.PackageId, StringComparison.Ordinal) ||
            !string.Equals(manifest.Publisher, source.PublisherId, StringComparison.Ordinal))
            throw new BridgeCatalogException("manifest_identity_mismatch", "Configured icon package identity does not match its worker.");
        var metadata = PackageIconAssetResolver.LoadAvailableMetadata(packageRoot, manifest, verification.VerifiedFiles);
        return source with
        {
            PackageRoot = packageRoot,
            VerifiedPackageFiles = verification.VerifiedFiles,
            PackageContentDigest = verification.ContentDigest,
            PackageVersion = manifest.Version,
            PackageIconAssets = metadata.Available,
            Intents = manifest.Intents,
            NotificationCategories = manifest.NotificationCategories,
            TrayActions = manifest.TrayActions,
            DockPanels = manifest.Presentation.DockPanels,
            DeclaredPackageIconAssetIds = manifest.IconAssets.Keys.ToHashSet(StringComparer.Ordinal),
            PackageIconAdmissionFailure = metadata.Unavailable.Values.FirstOrDefault(),
        };
    }

    private static ConfiguredWidget LoadBundledWidget(
        BundledWidgetDefinition source,
        string catalogDirectory,
        string workerHost)
    {
        ValidateIdentifier(source.Id, "bundled widget ID");
        ValidatePackageIdentity(source.PackageId, "bundled package ID");
        ValidateIdentifier(source.InstanceId, "bundled widget instance ID");
        if (!IsSafePackageRelativePath(source.PackageRoot, allowDirectory: true))
            throw new BridgeCatalogException(
                "invalid_package_root",
                $"Bundled widget '{source.Id}' has an invalid packageRoot.");
        if (source.QuickActions is null || source.QuickActions.Count > 16)
            throw new BridgeCatalogException(
                "invalid_declaration",
                $"Bundled widget '{source.Id}' has too many quick actions.");
        ValidateQuickActions(source.Id, source.QuickActions);
        ValidateSharedWorker(catalogDirectory, workerHost);

        var packageRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
            source.PackageRoot.Replace('/', Path.DirectorySeparatorChar),
            catalogDirectory));
        if (!Directory.Exists(packageRoot))
            throw new BridgeCatalogException(
                "package_missing",
                $"Package root for bundled widget '{source.Id}' does not exist.");
        EnsureNoReparsePoints(catalogDirectory, packageRoot, "bundled package root");
        var manifestPath = Path.Combine(packageRoot, "manifest.json");
        if (!File.Exists(manifestPath) || new FileInfo(manifestPath).Length > 1024 * 1024)
            throw new BridgeCatalogException(
                "invalid_manifest",
                $"Bundled widget '{source.Id}' is missing a bounded manifest.json.");
        EnsureNoReparsePoints(packageRoot, manifestPath, "bundled manifest");

        InstalledPackageVerification verification;
        try
        {
            verification = InstalledPackageIntegrity.Verify(
                catalogDirectory, packageRoot, new WidgetCatalogOptions());
        }
        catch (Exception exception) when (
            exception is WidgetPackageException or IOException or UnauthorizedAccessException)
        {
            throw new BridgeCatalogException(
                "invalid_integrity",
                $"Bundled widget '{source.Id}' sealed package inventory is invalid.", exception);
        }
        var manifest = verification.Manifest;
        var errors = WidgetManifestValidator.Validate(manifest);
        if (errors.Count != 0)
            throw new BridgeCatalogException(
                "invalid_manifest",
                $"Bundled widget '{source.Id}' manifest is invalid ({errors[0].Code}).");
        if (!manifest.Id.Equals(manifest.Publisher, StringComparison.Ordinal) &&
            !manifest.Id.StartsWith(manifest.Publisher + ".", StringComparison.Ordinal))
            throw new BridgeCatalogException(
                "manifest_identity_mismatch",
                $"Bundled widget '{source.Id}' manifest identity is outside its publisher namespace.");
        if (!string.Equals(manifest.Id, source.PackageId, StringComparison.Ordinal))
            throw new BridgeCatalogException(
                "manifest_identity_mismatch",
                $"Bundled widget '{source.Id}' manifest does not match its pinned package ID.");
        if (!Version.TryParse(manifest.Version, out var version) ||
            !string.Equals(version.ToString(), manifest.Version, StringComparison.Ordinal))
            throw new BridgeCatalogException(
                "invalid_manifest_version",
                $"Bundled widget '{source.Id}' manifest version is not canonical.");
        if (!WidgetHostCompatibility.Evaluate(manifest).IsSupported)
            throw new BridgeCatalogException(
                "incompatible_host",
                $"Bundled widget '{source.Id}' is incompatible with this host.");
        var executionTrust = WidgetManifestTrust.Resolve(manifest);
        var sandboxed = executionTrust == WidgetExecutionTrust.Sandboxed;
        var generic = manifest.Entrypoint.Runtime == WidgetEntrypointRuntimes.DotNetWorker;

        var declaredCapabilities = manifest.Permissions
            .Concat(manifest.OptionalPermissions)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (declaredCapabilities.Any(capability =>
                !PlatformCapabilities.IsManifestDeclarable(capability)))
            throw new BridgeCatalogException(
                "unsupported_capability",
                $"Bundled widget '{source.Id}' declares an unsupported capability.");
        var assembly = Path.GetFullPath(
            WidgetEntrypointRuntimes.ResolvePackagePath(manifest.Entrypoint).Replace('/', Path.DirectorySeparatorChar),
            packageRoot);
        if (!IsWithin(packageRoot, assembly) || !File.Exists(assembly))
            throw new BridgeCatalogException(
                "entrypoint_missing",
                $"Bundled widget '{source.Id}' entrypoint is missing.");
        EnsureNoReparsePoints(packageRoot, assembly, "bundled entrypoint");
        try { NativeWorkerImage.Validate(manifest, assembly); }
        catch (WidgetPackageException error)
        {
            throw new BridgeCatalogException("invalid_native_worker", "Invalid bundled native worker.", error);
        }

        var styleFile = File.Exists(Path.Combine(packageRoot, "styles", "default.wrss"))
            ? "styles/default.wrss"
            : null;
        var style = CompileTheme(new ConfiguredWidget
        {
            Id = source.Id,
            PackageId = manifest.Id,
            PublisherId = manifest.Publisher,
            Name = manifest.Name,
            InstanceId = source.InstanceId,
            WorkerExecutable = generic ? workerHost : assembly,
            StyleFile = styleFile,
        }, packageRoot, verification.WrssDigests);
        IReadOnlyDictionary<string, ResolvedPackageIconMetadata> iconAssets;
        var declaredIconAssetIds = (manifest.IconAssets ??
                new Dictionary<string, WidgetPackageIconAsset>(StringComparer.Ordinal))
            .Keys.ToHashSet(StringComparer.Ordinal);
        var packageIcon = manifest.Presentation.PackageIcon;
        string? packageIconFailure = null;
        var iconMetadata = PackageIconAssetResolver.LoadAvailableMetadata(
            packageRoot, manifest, verification.VerifiedFiles);
        iconAssets = iconMetadata.Available;
        if (packageIcon is not null && !iconAssets.ContainsKey(packageIcon.AssetId))
            packageIcon = null;
        packageIconFailure = iconMetadata.Unavailable.Values.FirstOrDefault();
        var residency = manifest.ResidencyPolicy ??
            (manifest.BackgroundPolicy == "suspend"
                ? new WidgetResidencyPolicy { Mode = WidgetResidencyPolicies.SuspendWhenHidden }
                : new WidgetResidencyPolicy());
        return WithFingerprints(new ConfiguredWidget
        {
            Id = source.Id,
            PackageId = manifest.Id,
            PublisherId = manifest.Publisher,
            Name = manifest.Name,
            InstanceId = source.InstanceId,
            Icon = manifest.Presentation.Icon,
            PackageIcon = packageIcon,
            PinningSupported = manifest.PinningSupported,
            FullWidgetPinningSupported = manifest.FullWidgetPinningSupported,
            WorkerExecutable = generic ? workerHost : assembly,
            WorkerArguments = generic ?
            [
                "--package-root", packageRoot,
                "--widget-assembly", assembly,
                "--widget-type", manifest.Entrypoint.Type!,
            ] : [],
            DeclaredCapabilities = declaredCapabilities,
            Intents = manifest.Intents,
            NotificationCategories = manifest.NotificationCategories,
            TrayActions = manifest.TrayActions,
            DockPanels = manifest.Presentation.DockPanels,
            ExecutionTrust = executionTrust,
            RequiresAppContainer = sandboxed,
            IsolationKey = sandboxed ? BundledIsolationKey(manifest.Publisher, manifest.Id) : null,
            GrantsBundledPermissionDefaults = manifest.Publisher == "widgetrail.firstparty",
            ReadOnlyPaths = sandboxed ? [packageRoot] : [],
            UsesGenericWorkerHost = generic,
            UsesNativeWorker = manifest.Entrypoint.Runtime == WidgetEntrypointRuntimes.NativeWorkerV1,
            StyleFile = styleFile,
            MemoryRequestMb = manifest.ResourceRequest.MemoryMb,
            ResidencyPolicy = residency,
            QuickActions = source.QuickActions,
            CompiledTheme = style.Theme,
            StylePackage = style.Package,
            PackageRoot = packageRoot,
            VerifiedPackageFiles = verification.VerifiedFiles,
            PackageContentDigest = verification.ContentDigest,
            PackageVersion = manifest.Version,
            PackageIconAssets = iconAssets,
            DeclaredPackageIconAssetIds = declaredIconAssetIds,
            PackageIconAdmissionFailure = packageIconFailure,
        });
    }

    private static void ValidateQuickActions(
        string widgetId,
        IReadOnlyList<BridgeQuickActionDescriptor> quickActions)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in quickActions)
        {
            ValidateIdentifier(action.Id, "quick action ID");
            ValidateIdentifier(action.ActionId, "action ID");
            ValidateIdentifier(action.SourceElementId, "source element ID");
            ValidateLabel(action.Label, "quick action label");
            if (action.ControllerButton == ControllerButton.View)
                throw new BridgeCatalogException(
                    $"Widget '{widgetId}' quick action '{action.Id}' cannot use View because View is reserved for host pinned-surface navigation.");
            if (!ids.Add(action.Id))
                throw new BridgeCatalogException(
                    $"Widget '{widgetId}' repeats quick action '{action.Id}'.");
        }
    }

    private static bool IsSafePackageRelativePath(string? path, bool allowDirectory)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ||
            path.Contains('\\') || path.Any(char.IsControl))
            return false;
        var segments = path.Split('/');
        if (segments.Any(segment => segment is "" or "." or "..")) return false;
        return allowDirectory || Path.HasExtension(path);
    }

    private static IWidgetProcessContentLease AcquireInstalledContentLease(
        string installedCatalogRoot,
        InstalledWidgetVersion version,
        CancellationToken cancellationToken)
    {
        try
        {
            return new BridgeContentLease(InstalledPackageLaunchLease.Acquire(
                installedCatalogRoot,
                version,
                cancellationToken.ThrowIfCancellationRequested));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is WidgetPackageException or IOException or UnauthorizedAccessException)
        {
            throw new WidgetProcessAdmissionException(
                "Installed widget content changed before its worker could start.");
        }
    }

    private static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative is not "." and not ".." &&
            !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
            !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static void EnsureNoReparsePoints(string root, string path, string label)
    {
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var target = Path.GetFullPath(path);
        if (!IsWithinOrEqual(current, target))
            throw new BridgeCatalogException($"The {label} escaped its trusted root.");
        RejectReparse(current, label);
        var relative = Path.GetRelativePath(current, target);
        if (relative == ".") return;
        foreach (var segment in relative.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (File.Exists(current) || Directory.Exists(current)) RejectReparse(current, label);
        }
    }

    private static bool IsWithinOrEqual(string root, string path) =>
        string.Equals(root, path, StringComparison.OrdinalIgnoreCase) || IsWithin(root, path);

    private static void RejectReparse(string path, string label)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new BridgeCatalogException($"The {label} cannot contain reparse points.");
    }

    private static CompiledWidgetStyle CompileTheme(
        ConfiguredWidget source,
        string packageRoot,
        IReadOnlyDictionary<string, string>? expectedContentDigests = null)
    {
        if (source.StyleFile is null) return new(new WrssPackageResult([], []), null);
        if (!WrssPackageLoader.IsSafePackagePath(source.StyleFile))
            throw new BridgeCatalogException(
                $"Widget '{source.Id}' styleFile must be a normalized package-relative .wrss path.");
        var package = WrssPackageLoader.Load(
            source.StyleFile,
            new WrssFileSourceProvider(packageRoot, expectedContentDigests));
        var compiled = WrssThemeCompiler.Compile(package, new() { MotionScope = WrssMotionScope.Widget });
        if (compiled.IsValid) return new(package, compiled.Theme!);

        var diagnostics = compiled.Diagnostics
            .Where(item => item.Severity == WrssDiagnosticSeverity.Error)
            .Take(8)
            .Select(item =>
                $"{SafeDiagnostic(item.Source)}({item.Line},{item.Column}) {item.Code}: {SafeDiagnostic(item.Message)}")
            .ToArray();
        var summary = diagnostics.Length == 0
            ? "unknown WRSS compilation error"
            : string.Join("; ", diagnostics);
        throw new BridgeCatalogException(
            "invalid_styles", $"Widget '{source.Id}' style is invalid: {summary}");
    }

    private sealed record CompiledWidgetStyle(WrssPackageResult Package, WrssTheme? Theme);

    private sealed class BridgeContentLease(InstalledPackageLaunchLease lease)
        : IWidgetProcessContentLease
    {
        public IReadOnlyList<AppContainerAuthorityExpectedTarget> Targets { get; } =
            lease.Targets.Select(MapTarget)
                .ToArray();

        public void Dispose() => lease.Dispose();

        private static AppContainerAuthorityExpectedTarget MapTarget(
            InstalledPackageContentTarget target)
        {
            var identity = target.ObjectIdentity ??
                throw new PlatformNotSupportedException(
                    "Installed content object identity requires Windows.");
            return new AppContainerAuthorityExpectedTarget(
                new AppContainerAuthorityTarget(
                    target.Path,
                    target.Kind switch
                    {
                        InstalledPackageContentTargetKind.AuthorityRootDirectory =>
                            AppContainerAuthorityTargetKind.AuthorityRootDirectory,
                        InstalledPackageContentTargetKind.ReadOnlyDirectory =>
                            AppContainerAuthorityTargetKind.VerifiedDirectory,
                        InstalledPackageContentTargetKind.ReadOnlyFile =>
                            AppContainerAuthorityTargetKind.VerifiedFile,
                        _ => throw new InvalidOperationException(
                            "Installed content target kind is unsupported."),
                    }),
                new AppContainerAuthorityObjectIdentity(
                    identity.VolumeSerialNumber,
                    identity.FileId));
        }
    }

    private static string SafeDiagnostic(string value)
    {
        var singleLine = value.Replace('\r', ' ').Replace('\n', ' ');
        return singleLine.Length <= 256 ? singleLine : singleLine[..256];
    }

    private static void ValidateIdentifier(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 ||
            !value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'))
            throw new BridgeCatalogException($"The {label} is invalid.");
    }

    private static void ValidateLabel(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256)
            throw new BridgeCatalogException($"The {label} is invalid.");
    }

    private static void ValidatePackageIdentity(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128 ||
            value.Split('.').Length < 2 ||
            !value.Split('.').All(segment => segment.Length > 0 &&
                char.IsAsciiLetterOrDigit(segment[0]) &&
                segment.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')))
            throw new BridgeCatalogException($"The {label} is invalid.");
    }

    private static bool IsBridgeIdentifier(string value) =>
        value.Length is > 0 and <= 128 &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');

    private static bool IsBridgeLabel(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 256;

    private static long BoundedElapsedMilliseconds(long started) =>
        Math.Clamp(
            (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            0,
            300_000);

}

internal readonly record struct BridgeInstalledCatalogObservation(
    bool Succeeded,
    int PackageCount,
    int VersionCount,
    int FileCount,
    long ByteCount,
    long ElapsedMilliseconds);

internal sealed class BridgeCatalogSelectionChangedException : IOException
{
    internal BridgeCatalogSelectionChangedException() : base("Installed selections changed during catalog validation.") { }
}

public sealed record BridgeCatalogLoadResult(
    BridgeCatalog Catalog,
    IReadOnlyList<string> Warnings,
    bool InstalledCatalogValid = true)
{
    internal IReadOnlyList<BridgeCatalogWidgetRejection> WidgetRejections { get; init; } = [];
    internal string? ControllerMapperContentDigest { get; init; }
    internal BridgeInstalledCatalogObservation? InstalledCatalogObservation { get; init; }
}

public sealed class BridgeCatalogException : Exception
{
    public BridgeCatalogException(string message, Exception? innerException = null)
        : this("invalid_widget", message, innerException)
    {
    }

    internal BridgeCatalogException(
        string code,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    internal string Code { get; }
}
