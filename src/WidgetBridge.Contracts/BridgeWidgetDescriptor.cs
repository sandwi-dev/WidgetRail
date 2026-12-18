using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetBridge;

public sealed record BridgeQuickActionDescriptor
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required string ActionId { get; init; }
    public required string SourceElementId { get; init; }
    public ControllerButton? ControllerButton { get; init; }
}

public sealed record BridgePackageIconAssetDescriptor(
    [property: JsonPropertyName("id")] string AssetId,
    string SourceSha256,
    string NormalizedSha256,
    int SourceBytes,
    int NormalizedBytes);

public sealed record BridgeCatalogRequest(bool IncludeIntentHandlers);
public sealed record BridgeIntentSignature(string Id, int Version, string Digest, string? PackageId = null);

public sealed record BridgeWidgetDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string InstanceId { get; init; }
    /// <summary>Host-verified package authority for saved user preferences. Unsigned replacement bytes have distinct authority.</summary>
    public string? PackageId { get; init; }
    public string? PublisherId { get; init; }
    public required string RuntimeGeneration { get; init; }
    public required string PresentationGeneration { get; init; }
    public required WidgetGlyph Icon { get; init; }
    public IReadOnlyList<WidgetNotificationCategory> NotificationCategories { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TrayActionDefinition>? TrayActions { get; init; }
    [JsonIgnore]
    public IReadOnlyList<TrayActionDefinition> AvailableTrayActions => TrayActions ?? [];
    public bool CanManage { get; init; }
    /// <summary>Host-created local website entry; never declared by a widget package.</summary>
    public bool IsUserWebApp { get; init; }
    public bool IsStopped { get; init; }
    public bool CanStop { get; init; } = true;
    public WidgetPackageIcon? PackageIcon { get; init; }
    public required string PackageContentDigest { get; init; }
    public IReadOnlyList<BridgePackageIconAssetDescriptor> IconAssets { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WidgetDockPanel>? DockPanels { get; init; }
    public bool PinningSupported { get; init; }
    public bool FullWidgetPinningSupported { get; init; }
    /// <summary>
    /// Trusted host policy for the bundled Network Controls credential prompt.
    /// This is derived by the bridge and cannot be declared by a widget package.
    /// </summary>
    public bool ProtectedWifiPromptSupported { get; init; }
    public IReadOnlyList<BridgeQuickActionDescriptor> QuickActions { get; init; } = [];
}
