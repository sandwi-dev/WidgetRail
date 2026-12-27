using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WidgetRail.WidgetProtocol;

public sealed record WidgetManifest
{
    public int ManifestVersion { get; init; } = ProtocolConstants.CurrentManifestVersion;
    public required string Id { get; init; }
    public required string Publisher { get; init; }

    // The packer sets this marker so older strict manifest readers reject
    // signed packages. It never establishes trust without the signed envelope.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SignatureFormat { get; init; }
    public const string SignatureV1 = "ecdsa-p256-sha256-v1";
    public const string SignatureV2 = "ecdsa-p256-sha256-delegated-v2";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SigningDelegation { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public required HostApiRange HostApi { get; init; }
    public required WidgetEntrypoint Entrypoint { get; init; }
    /// <summary>
    /// Declares support for platform-owned pinned surfaces. Authored pinned
    /// layouts remain available without opting in the ordinary full view.
    /// This grants no HWND, z-order, placement, input, or compositor authority
    /// and defaults closed.
    /// </summary>
    public bool PinningSupported { get; init; }
    /// <summary>
    /// Adds the ordinary full widget to the pinned layout choices. Defaults
    /// false and requires <see cref="PinningSupported"/> to be true.
    /// </summary>
    public bool FullWidgetPinningSupported { get; init; }
    /// <summary>
    /// Safe shell presentation metadata. A semantic glyph is always retained
    /// as fallback; an optional package icon references the declared inventory.
    /// </summary>
    public WidgetPresentation Presentation { get; init; } = new();
    public IReadOnlyDictionary<string, WidgetPackageIconAsset> IconAssets { get; init; } =
        new Dictionary<string, WidgetPackageIconAsset>(StringComparer.Ordinal);
    public IReadOnlyList<WidgetNotificationCategory> NotificationCategories { get; init; } = [];
    [JsonIgnore]
    public IReadOnlyList<TrayActionDefinition> TrayActions { get; init; } = [];
    [JsonPropertyName("trayActions"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TrayActionDefinition>? SerializedTrayActions
    {
        get => TrayActions.Count > 0 ? TrayActions : null;
        init => TrayActions = value ?? [];
    }
    public IReadOnlyList<string> Permissions { get; init; } = [];
    public IReadOnlyList<string> OptionalPermissions { get; init; } = [];
    /// <summary>Optional intent contracts. Declarations never grant platform permissions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WidgetIntentDeclarations? Intents { get; init; }
    /// <summary>
    /// Legacy manifest-v1 spelling. <c>none</c> migrates to keep-alive and
    /// <c>suspend</c> migrates to suspend-when-hidden. New packages should use
    /// <see cref="ResidencyPolicy"/>; declaring both is invalid.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackgroundPolicy { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WidgetResidencyPolicy? ResidencyPolicy { get; init; }
    public WidgetResourceRequest ResourceRequest { get; init; } = new();
    public IReadOnlyList<string> Architectures { get; init; } = ["x64"];
}

public sealed record HostApiRange(string Minimum, int MaximumMajor)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinimumProtocolVersion { get; init; }

    /// <summary>Major.minor of the SDK shared by a managed package and the generic loader.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ManagedSdk { get; init; }
}
public sealed record WidgetEntrypoint(
    string Runtime,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Assembly = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Type = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Executable = null);

public static class WidgetEntrypointRuntimes
{
    public const string DotNetWorker = "dotnet-worker";
    // Preview managed workers bind to the SDK in the host process. This is
    // independent of presentation protocol negotiation and self-contained apps.
    public const string ManagedSdkLine = "0.6";
    public const string NativeWorkerV1 = "native-worker-v1";
    public const string FullTrustApplicationV1 = "full-trust-application-v1";

    public static bool IsFullTrust(string? runtime) =>
        string.Equals(runtime, FullTrustApplicationV1, StringComparison.Ordinal);

    public static string ResolvePackagePath(WidgetEntrypoint entrypoint)
    {
        ArgumentNullException.ThrowIfNull(entrypoint);
        return entrypoint.Runtime switch
        {
            DotNetWorker => entrypoint.Assembly ?? string.Empty,
            NativeWorkerV1 or FullTrustApplicationV1 => entrypoint.Executable ?? string.Empty,
            _ => string.Empty,
        };
    }
}

public enum WidgetExecutionTrust
{
    Sandboxed,
    FullTrustCurrentUser,
}

public static class WidgetManifestTrust
{
    public static WidgetExecutionTrust Resolve(WidgetManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return WidgetEntrypointRuntimes.IsFullTrust(manifest.Entrypoint?.Runtime)
            ? WidgetExecutionTrust.FullTrustCurrentUser
            : WidgetExecutionTrust.Sandboxed;
    }
}
public enum DockPanelVisibility { Off, Always, DuringActivity }

/// <summary>A desktop entry point to an authored, interactive layout. The
/// host must obtain a current projection and selection before admitting input.</summary>
public sealed record WidgetDockPanel(string LayoutId, string Name, WidgetGlyph Icon)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WidgetPackageIcon? PackageIcon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Contextual { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DockPanelVisibility DefaultVisibility { get; init; }
}

public sealed record WidgetPresentation(WidgetGlyph Icon = WidgetGlyph.Connection)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WidgetDockPanel>? DockPanels { get; init; }
    public WidgetPackageIcon? PackageIcon { get; init; }
}
public sealed record WidgetPackageIconAsset(string Path);
public sealed record WidgetResourceRequest(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MemoryMb = null,
    int UpdateHz = 1);
public sealed record ManifestValidationError(string Path, string Code, string Message);

/// <summary>
/// Versioned, declarative worker-process residency request. Lifecycle remains
/// host authoritative and is independent from whether the process is resident.
/// </summary>
public sealed record WidgetResidencyPolicy
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string Mode { get; init; } = WidgetResidencyPolicies.KeepAlive;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? IdleSeconds { get; init; }
}

public enum WidgetResidencyMode
{
    KeepAlive,
    SuspendWhenHidden,
    UnloadAfterIdle,
}

public sealed record ResolvedWidgetResidencyPolicy(
    WidgetResidencyMode Mode,
    TimeSpan? IdleDuration = null)
{
    public static readonly ResolvedWidgetResidencyPolicy KeepAlive =
        new(WidgetResidencyMode.KeepAlive);
}

public static class WidgetResidencyPolicies
{
    public const string KeepAlive = "keep-alive";
    public const string SuspendWhenHidden = "suspend-when-hidden";
    public const string UnloadAfterIdle = "unload-after-idle";
    public const int MinimumIdleSeconds = 5;
    public const int MaximumIdleSeconds = 86_400;

    public static ResolvedWidgetResidencyPolicy Resolve(WidgetManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.ResidencyPolicy is { } policy) return Resolve(policy);
        return manifest.BackgroundPolicy switch
        {
            null or "none" => ResolvedWidgetResidencyPolicy.KeepAlive,
            "suspend" => new(WidgetResidencyMode.SuspendWhenHidden),
            _ => throw new ArgumentException("The legacy background policy is invalid.", nameof(manifest)),
        };
    }

    public static ResolvedWidgetResidencyPolicy Resolve(WidgetResidencyPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy.Mode switch
        {
            KeepAlive => ResolvedWidgetResidencyPolicy.KeepAlive,
            SuspendWhenHidden => new(WidgetResidencyMode.SuspendWhenHidden),
            UnloadAfterIdle when policy.IdleSeconds is { } seconds =>
                new(WidgetResidencyMode.UnloadAfterIdle, TimeSpan.FromSeconds(seconds)),
            _ => throw new ArgumentException("The residency policy is invalid.", nameof(policy)),
        };
    }

    public static void Validate(
        WidgetResidencyPolicy? policy,
        string path,
        Action<string, string, string> add)
    {
        if (policy is null) return;
        if (policy.SchemaVersion != WidgetResidencyPolicy.CurrentSchemaVersion)
            add($"{path}.schemaVersion", "unsupported_version",
                $"Expected residency policy schema {WidgetResidencyPolicy.CurrentSchemaVersion}.");
        if (policy.Mode is not (KeepAlive or SuspendWhenHidden or UnloadAfterIdle))
            add($"{path}.mode", "unsupported_policy",
                $"Supported residency policies are '{KeepAlive}', '{SuspendWhenHidden}', and '{UnloadAfterIdle}'.");
        if (policy.Mode == UnloadAfterIdle)
        {
            if (policy.IdleSeconds is not (>= MinimumIdleSeconds and <= MaximumIdleSeconds))
                add($"{path}.idleSeconds", "out_of_range",
                    $"Idle unload must be between {MinimumIdleSeconds} and {MaximumIdleSeconds} seconds.");
        }
        else if (policy.IdleSeconds is not null)
        {
            add($"{path}.idleSeconds", "not_applicable",
                "idleSeconds is valid only for unload-after-idle.");
        }
    }
}

public static partial class WidgetManifestValidator
{
    private static readonly HashSet<string> SupportedRuntimes = new(StringComparer.Ordinal)
    {
        WidgetEntrypointRuntimes.DotNetWorker,
        WidgetEntrypointRuntimes.NativeWorkerV1,
        WidgetEntrypointRuntimes.FullTrustApplicationV1,
    };
    private static readonly HashSet<string> SupportedArchitectures = new(StringComparer.Ordinal) { "x64", "arm64" };
    private static readonly HashSet<string> SupportedBackgroundPolicies = new(StringComparer.Ordinal) { "none", "suspend" };

    public static bool IsValidPackageIdentity(string? value) => IsPackageIdentity(value);

    public static IReadOnlyList<ManifestValidationError> Validate(WidgetManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var errors = new List<ManifestValidationError>();
        WidgetIntentContracts.ValidateDeclarations(manifest.Intents, Add);
        if (manifest.Presentation?.DockPanels is { } panels && (!manifest.PinningSupported ||
            panels.Count is 0 or > 4 || panels.Any(panel => panel is null || !TrayActionContract.ValidId(panel.LayoutId) ||
                !Enum.IsDefined(panel.DefaultVisibility) ||
                panel.DefaultVisibility == DockPanelVisibility.DuringActivity && !panel.Contextual ||
                !Enum.IsDefined(panel.Icon) || string.IsNullOrWhiteSpace(panel.Name) || panel.Name.Length > 48 ||
                panel.Name.Any(char.IsControl)) || panels.Select(panel => panel.LayoutId).Distinct(StringComparer.Ordinal).Count() != panels.Count))
            Add("$.presentation.dockPanels", "invalid_dock_panels", "Use up to four named, unique pinned layouts. During activity requires a contextual panel.");
        if (!TrayActionContract.ValidDefinitions(manifest.TrayActions))
            Add("$.trayActions", "invalid_tray_actions", "Tray actions need unique, bounded IDs and labels and a valid local fallback.");
        if (!WidgetNotificationContract.ValidCategories(manifest.NotificationCategories))
            Add("$.notificationCategories", "invalid_notification_categories", "Declare up to eight unique named notification categories with bounded labels and defaults; general is reserved.");

        if (manifest.FullWidgetPinningSupported && !manifest.PinningSupported)
            Add("$.fullWidgetPinningSupported", "pinning_required",
                "Full-widget pinning requires pinningSupported to be true.");
        if (manifest.SignatureFormat is not (null or WidgetManifest.SignatureV1 or WidgetManifest.SignatureV2) ||
            (manifest.SignatureFormat == WidgetManifest.SignatureV2
                ? manifest.SigningDelegation is not { Length: 340 }
                : manifest.SigningDelegation != null))
            Add("$.signatureFormat", "unsupported_signature", "The widget signature format is unsupported.");
        if (manifest.ManifestVersion != ProtocolConstants.CurrentManifestVersion)
            Add("$.manifestVersion", "unsupported_version", $"Expected manifest version {ProtocolConstants.CurrentManifestVersion}.");
        if (!IsValidPackageIdentity(manifest.Id))
            Add("$.id", "invalid_id", "ID must be a reverse-DNS identifier using lowercase letters, digits, underscores and hyphens.");
        if (!IsValidPackageIdentity(manifest.Publisher))
            Add("$.publisher", "invalid_publisher", "Publisher must be a reverse-DNS identifier.");
        if (string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Length > 80 ||
            ContainsUnsafeText(manifest.Name))
            Add("$.name", "invalid_name",
                "Name must contain 1 to 80 characters without control, formatting, or bidi-override characters.");
        if (!System.Version.TryParse(manifest.Version, out _))
            Add("$.version", "invalid_version", "Version must be a valid dotted numeric version.");
        System.Version? minimum = null;
        if (manifest.HostApi is null || !System.Version.TryParse(manifest.HostApi.Minimum, out minimum) || minimum.Major < 1)
            Add("$.hostApi.minimum", "invalid_version", "Minimum host API must be a valid version with major >= 1.");
        if (manifest.HostApi is null || manifest.HostApi.MaximumMajor < 1 ||
            (minimum is not null && manifest.HostApi.MaximumMajor < minimum.Major))
            Add("$.hostApi.maximumMajor", "invalid_range", "Maximum major must include the minimum host API.");

        if (manifest.HostApi?.MinimumProtocolVersion is < ProtocolConstants.MinimumSupportedVersion or > ProtocolConstants.CurrentVersion)
            Add("$.hostApi.minimumProtocolVersion", "unsupported_version", "The requested presentation protocol is unsupported.");

        if (manifest.Entrypoint is null)
            Add("$.entrypoint", "required", "Entrypoint is required.");
        else
        {
            var runtime = manifest.Entrypoint.Runtime ?? string.Empty;
            if (manifest.HostApi?.ManagedSdk is { } sdk &&
                (runtime != WidgetEntrypointRuntimes.DotNetWorker || sdk.Length > 21 ||
                 !Version.TryParse(sdk, out var line) || line.ToString(2) != sdk))
                Add("$.hostApi.managedSdk", "invalid_managed_sdk", "Only a managed worker can declare a major.minor SDK version.");
            if (!SupportedRuntimes.Contains(runtime))
            {
                Add("$.entrypoint.runtime", "unsupported_runtime",
                    $"Supported runtimes are '{WidgetEntrypointRuntimes.DotNetWorker}', '{WidgetEntrypointRuntimes.NativeWorkerV1}' and " +
                    $"'{WidgetEntrypointRuntimes.FullTrustApplicationV1}'.");
                if (!IsRelativePackagePath(manifest.Entrypoint.Assembly))
                    Add("$.entrypoint.assembly", "invalid_path",
                        "Assembly must be a normalized package-relative path without traversal segments.");
            }
            else if (runtime == WidgetEntrypointRuntimes.DotNetWorker)
            {
                if (!IsRelativePackagePath(manifest.Entrypoint.Assembly))
                    Add("$.entrypoint.assembly", "invalid_path",
                        "Assembly must be a normalized package-relative path without traversal segments.");
                if (string.IsNullOrWhiteSpace(manifest.Entrypoint.Type) ||
                    !manifest.Entrypoint.Type.Contains('.', StringComparison.Ordinal))
                    Add("$.entrypoint.type", "invalid_type",
                        "Entrypoint type must be namespace-qualified.");
                if (manifest.Entrypoint.Executable is not null)
                    Add("$.entrypoint.executable", "not_applicable",
                        "Sandboxed dotnet workers cannot declare an executable.");
            }
            else
            {
                if (runtime == WidgetEntrypointRuntimes.NativeWorkerV1)
                {
                    if (manifest.Architectures is not ["x64"])
                        Add("$.architectures", "unsupported_architecture", "Native workers require exactly x64.");
                    if (manifest.Entrypoint.Executable?.StartsWith("payload/", StringComparison.Ordinal) != true)
                        Add("$.entrypoint.executable", "invalid_path", "Native worker executables must be under payload/.");
                }
                if (!IsRelativePackagePath(manifest.Entrypoint.Executable) ||
                    !string.Equals(Path.GetExtension(manifest.Entrypoint.Executable),
                        ".exe", StringComparison.OrdinalIgnoreCase))
                    Add("$.entrypoint.executable", "invalid_path",
                        "An executable entrypoint must be a normalized package-relative .exe path.");
                if (manifest.Entrypoint.Assembly is not null || manifest.Entrypoint.Type is not null)
                    Add("$.entrypoint", "conflicting_entrypoint",
                        "An executable entrypoint declares only its executable, not an assembly or type.");
            }
        }

        if (manifest.Presentation is null)
            Add("$.presentation", "required", "Presentation cannot be null.");
        else
        {
            if (!Enum.IsDefined(manifest.Presentation.Icon))
                Add("$.presentation.icon", "unsupported_icon",
                    "Presentation icon must use a host-defined semantic glyph.");
            ValidatePackageIcon(
                manifest.Presentation.PackageIcon,
                "$.presentation.packageIcon", manifest.IconAssets, Add);
        }

        if (manifest.Presentation?.DockPanels is { Count: <= 4 } declaredPanels)
            for (var i = 0; i < declaredPanels.Count; ++i)
                ValidatePackageIcon(declaredPanels[i]?.PackageIcon,
                    $"$.presentation.dockPanels[{i}].packageIcon", manifest.IconAssets, Add);
        if (manifest.TrayActions is { Count: <= TrayActionContract.MaximumDefinitions } actions)
            for (var i = 0; i < actions.Count; ++i)
                if (actions[i]?.Dock is { } dock)
                {
                    ValidatePackageIcon(dock.PackageIcon, $"$.trayActions[{i}].dock.packageIcon", manifest.IconAssets, Add);
                    ValidatePackageIcon(dock.SelectedPackageIcon, $"$.trayActions[{i}].dock.selectedPackageIcon", manifest.IconAssets, Add);
                    ValidatePackageIcon(dock.PlayingPackageIcon, $"$.trayActions[{i}].dock.playingPackageIcon", manifest.IconAssets, Add);
                }

        var iconAssets = manifest.IconAssets ??
            new Dictionary<string, WidgetPackageIconAsset>(StringComparer.Ordinal);
        if (manifest.IconAssets is null)
            Add("$.iconAssets", "required", "Icon assets cannot be null.");
        if (iconAssets.Count > ProtocolConstants.MaximumPackageIconAssetCount)
            Add("$.iconAssets", "too_many_icon_assets",
                $"A package may declare at most {ProtocolConstants.MaximumPackageIconAssetCount} SVG icons.");
        var iconPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in iconAssets.Take(ProtocolConstants.MaximumPackageIconAssetCount + 1))
        {
            var path = $"$.iconAssets.{pair.Key}";
            if (!IsPackageIconAssetId(pair.Key))
                Add(path, "invalid_icon_asset_id",
                    "Icon asset IDs must be bounded lowercase identifiers.");
            if (pair.Value is null || !IsRelativePackagePath(pair.Value.Path) ||
                pair.Value.Path.Length > ProtocolConstants.MaximumPackageIconPathLength ||
                !string.Equals(Path.GetExtension(pair.Value.Path), ".svg",
                    StringComparison.Ordinal))
                Add($"{path}.path", "invalid_icon_asset_path",
                    "Icon assets require an exact-case normalized package-relative .svg path.");
            else if (!iconPaths.Add(pair.Value.Path))
                Add($"{path}.path", "duplicate_icon_asset_path",
                    "Each icon asset path must be declared once.");
        }

        if (manifest.BackgroundPolicy is not null &&
            !SupportedBackgroundPolicies.Contains(manifest.BackgroundPolicy))
            Add("$.backgroundPolicy", "unsupported_policy",
                "Legacy backgroundPolicy supports only 'none' and 'suspend'. Use residencyPolicy for new packages.");
        if (manifest.BackgroundPolicy is not null && manifest.ResidencyPolicy is not null)
            Add("$.residencyPolicy", "conflicting_policy",
                "Declare residencyPolicy or legacy backgroundPolicy, not both.");
        WidgetResidencyPolicies.Validate(manifest.ResidencyPolicy, "$.residencyPolicy", Add);
        if (manifest.ResourceRequest is null)
            Add("$.resourceRequest", "required", "Resource request is required.");
        else
        {
            if (manifest.ResourceRequest.MemoryMb is <= 0)
                Add("$.resourceRequest.memoryMb", "out_of_range",
                    "Optional memory guidance must be a positive advisory value in MB.");
            if (manifest.ResourceRequest.UpdateHz is < 1 or > 60)
                Add("$.resourceRequest.updateHz", "out_of_range", "Update rate must be between 1 and 60 Hz.");
        }

        var permissions = manifest.Permissions ?? [];
        var optionalPermissions = manifest.OptionalPermissions ?? [];
        if (manifest.Permissions is null) Add("$.permissions", "required", "Permissions cannot be null.");
        if (manifest.OptionalPermissions is null) Add("$.optionalPermissions", "required", "Optional permissions cannot be null.");
        if ((long)permissions.Count + optionalPermissions.Count >
            ProtocolConstants.MaximumManifestPermissionCount)
            Add("$.permissions", "too_many_permissions",
                $"A manifest may declare at most {ProtocolConstants.MaximumManifestPermissionCount} required and optional permissions in total.");
        CheckPermissions(permissions, "$.permissions");
        CheckPermissions(optionalPermissions, "$.optionalPermissions");
        var validationLimit = ProtocolConstants.MaximumManifestPermissionCount + 1;
        var required = permissions.Take(validationLimit)
            .Where(permission => permission is not null)
            .ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < Math.Min(optionalPermissions.Count, validationLimit); i++)
            if (optionalPermissions[i] is { } permission && required.Contains(permission))
                Add($"$.optionalPermissions[{i}]", "duplicate_permission", "A permission cannot be both required and optional.");

        var architectures = manifest.Architectures ?? [];
        if (architectures.Count == 0)
            Add("$.architectures", "required", "At least one architecture is required.");
        for (var i = 0; i < architectures.Count; i++)
            if (!SupportedArchitectures.Contains(architectures[i]))
                Add($"$.architectures[{i}]", "unsupported_architecture", "Supported architectures are x64 and arm64.");

        return errors;

        void CheckPermissions(IReadOnlyList<string> permissions, string path)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var count = Math.Min(
                permissions.Count,
                ProtocolConstants.MaximumManifestPermissionCount + 1);
            for (var i = 0; i < count; i++)
            {
                var permission = permissions[i];
                if (string.IsNullOrWhiteSpace(permission) ||
                    ContainsUnsafeText(permission) ||
                    (permission.Length <= ProtocolConstants.MaximumCapabilityIdLength &&
                     !PermissionRegex().IsMatch(permission)))
                    Add($"{path}[{i}]", "invalid_permission", "Permission syntax is invalid.");
                if (permission?.Length > ProtocolConstants.MaximumCapabilityIdLength)
                    Add($"{path}[{i}]", "too_long",
                        $"Permission IDs may not exceed {ProtocolConstants.MaximumCapabilityIdLength} characters.");
                if (permission is not null && !seen.Add(permission))
                    Add($"{path}[{i}]", "duplicate_permission", "Permission is declared more than once.");
            }
        }

        void Add(string path, string code, string message) => errors.Add(new(path, code, message));
    }

    public static bool IsPackageIconAssetId(string? value) =>
        value is { Length: >= 1 and <= ProtocolConstants.MaximumPackageIconAssetIdLength } &&
        PackageIconAssetIdRegex().IsMatch(value);

    internal static void ValidatePackageIcon(
        WidgetPackageIcon? icon,
        string path,
        IReadOnlyDictionary<string, WidgetPackageIconAsset>? assets,
        Action<string, string, string> add)
    {
        if (icon is null) return;
        if (icon.Catalog is not null)
            add(path, "catalog_icon_not_allowed", "Manifest icons must belong to their own package.");
        if (!IsPackageIconAssetId(icon.AssetId))
            add($"{path}.assetId", "invalid_icon_asset_id",
                "Package icon asset ID is invalid.");
        else if (assets is null || !assets.ContainsKey(icon.AssetId))
            add($"{path}.assetId", "undeclared_icon_asset",
                "Package icon asset ID is not declared by this manifest.");
        if (!Enum.IsDefined(icon.ColorMode))
            add($"{path}.colorMode", "invalid_icon_color_mode",
                "Package icon color mode is unsupported.");
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(?:[._-][a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageIconAssetIdRegex();

    private static bool IsRelativePackagePath(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !Path.IsPathRooted(value) &&
        !value.Contains('\\') &&
        !value.Split('/').Any(segment => segment is ".." or "." or "");

    public static bool IsPackageIdentity(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= ProtocolConstants.MaximumCapabilityIdLength &&
        !ContainsUnsafeText(value) &&
        PackageIdRegex().IsMatch(value);

    private static bool ContainsUnsafeText(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            var category = char.GetUnicodeCategory(character);
            if (char.IsControl(character) || category is UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return true;
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                    return true;
                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                return true;
            }
        }
        return false;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]*(\\.[a-z0-9][a-z0-9_-]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageIdRegex();

    [GeneratedRegex("^[a-z](?:[a-z0-9-]*[a-z0-9])?(?:\\.[a-z](?:[a-z0-9-]*[a-z0-9])?)*(?::[A-Za-z0-9._-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex PermissionRegex();
}

public static class ManifestJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static WidgetManifest Deserialize(ReadOnlySpan<byte> payload) =>
        JsonSerializer.Deserialize<WidgetManifest>(payload, Options)
        ?? throw new JsonException("The manifest payload was null.");

    public static byte[] Serialize(WidgetManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, Options);
}
