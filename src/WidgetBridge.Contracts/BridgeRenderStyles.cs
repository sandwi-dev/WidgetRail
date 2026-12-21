using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;

namespace WidgetRail.WidgetBridge;

public static class BridgeRenderStyleLimits
{
    public const int MaximumNodes = ProtocolConstants.MaximumNodeCount;
    public const int MaximumPropertiesPerState = 64;
    public const int MaximumTotalProperties = 32_768;
    public const int MaximumPropertyNameLength = 128;
    public const int MaximumValueTextLength = ProtocolConstants.MaximumStringLength;
}

public sealed record BridgeComputedStyleValue
{
    public required WrssValueKind Kind { get; init; }
    public required string Text { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? Number { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Unit { get; init; }
}

public sealed record BridgeNodeRenderStyles
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WidgetRail.WidgetStyling.WrssMotionRecipe? IncomingMotion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WidgetRail.WidgetStyling.WrssMotionRecipe? OutgoingMotion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WrssMotionRecipe? FocusSelectionMotion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WrssMotionRecipe? Animation { get; init; }
    public required IReadOnlyDictionary<string, BridgeComputedStyleValue> Base { get; init; }
    public required IReadOnlyDictionary<string, BridgeComputedStyleValue> Focused { get; init; }
    public required IReadOnlyDictionary<string, BridgeComputedStyleValue> Pressed { get; init; }
    /// <summary>Custom playback controls can lose decoder availability without another snapshot.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, BridgeComputedStyleValue>? PlaybackDisabled { get; init; }
    /// <summary>Shared section-title typography for a grouped collection's host-generated headers.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, BridgeComputedStyleValue>? GroupHeader { get; init; }
    /// <summary>Normal cascade for the anchored owner's explicitly qualified preview part.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, BridgeComputedStyleValue>? PreviewFrame { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, BridgeComputedStyleValue>? MediaTransport { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, BridgeComputedStyleValue>? MediaPlay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, BridgeComputedStyleValue>? MediaTimeline { get; init; }
    /// <summary>Normal cascade for the same owner's preview-footer box.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, BridgeComputedStyleValue>? PreviewFooter { get; init; }
}
