using System.Text.Json;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<PresentationPropertyImpact>))]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public enum PresentationPropertyImpact
{
    None = 0,
    Authority = 1,
    Paint = 2,
    MeasureLayout = 4,
    Accessibility = 8,
    Interaction = 16,
    Resource = 32,
    SurfacePlacement = 64,
}

[JsonConverter(typeof(JsonStringEnumConverter<PresentationProperty>))]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public enum PresentationProperty
{
    ActiveInputScopeId,
    InitialFocusId,
    QuickActions,
    Surface,
    VisibleWhen,
    Text,
    AccessibilityLabel,
    AccessibilityValue,
    ActionId,
    ContextActions,
    TextEntryValue,
    TextEntryPlaceholder,
    TextEntryMaximumLength,
    TextEntryInputKind,
    TextEntrySuggestions,
    Value,
    Minimum,
    Maximum,
    Step,
    ValueChangedActionId,
    SliderInteractionMode,
    ImageSource,
    ArtworkHandle,
    FocusBackgroundArtworkHandle,
    MediaSessionId,
    ImageFit,
    Glyph,
    PackageIcon,
    IndicatorSize,
    ControllerPrompt,
    ActionSurfaceOrientation,
    ActionSurfacePresentation,
    GridMinimumColumnWidth,
    GridMaximumColumns,
    IsDisabled,
    IsSelected,
    IsBusy,
    FocusPersistenceId,
    Focus,
    InputScopeId,
    InitialChildFocusId,
    UsesFocusedDescendantArtwork,
    FocusPresentation,
    DefaultFocusPresentation,
    ScrollAxis,
    ScrollNearStartActionId,
    ScrollNearEndActionId,
    ScrollPaginationThreshold,
    VirtualCollectionWindow,
    CollectionAnchorKey,
    CollectionStartIndex,
    CollectionGeneration,
    CollectionNavigation,
    CollectionLoading,
    CollectionItemKey,
    StyleClasses,
    Shortcuts,
    SelectOptions,
    CollectionResetGeneration,
    ContextMenuButton,
    WindowId,
    PreviewAspectRatio,
    ShowScrollbar,
    RetainLastPresentation,
    Transition,
    CollectionLayout,
    GridLayout,
    GridCell,
    Intent,
    WebBrowser,
    CapturedMedia,
    MediaPlayer,
    Graph,
    AnchoredPresentation,
    FocusPreview,
    FocusPreviewSource,
    FocusPreviewKey,
    Disclosure,
    ModalDismissal,
    IsCommandMenu,
    ImageIsPublicMedia,
    OverlayModal,
    UnavailableTrayActions,
    NativeContextMenuOnly,
    ForegroundBackgroundProcessKey,
    FocusSelectionMotion,
    ModalFadeOnly = 87,
    Drawing = 88,
}

[JsonConverter(typeof(JsonStringEnumConverter<PresentationUpdateOperationKind>))]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public enum PresentationUpdateOperationKind
{
    SetProperties,
    InsertChild,
    RemoveChild,
    MoveChild,
    ReplaceSubtree,
}

[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record PresentationUpdateCapabilities
{
    public int MaximumProtocolVersion { get; init; }
    public int MaximumOperationsPerBatch { get; init; }
    public int MaximumBatchBytes { get; init; }

    [JsonIgnore]
    public bool SupportsAtomicUpdates =>
        MaximumProtocolVersion >= ProtocolConstants.AtomicPresentationUpdateVersion &&
        MaximumOperationsPerBatch > 0 && MaximumBatchBytes > 0;

    public static PresentationUpdateCapabilities None { get; } = new();
    public static PresentationUpdateCapabilities Current { get; } = new()
    {
        MaximumProtocolVersion = ProtocolConstants.AtomicPresentationUpdateVersion,
        MaximumOperationsPerBatch = ProtocolConstants.MaximumPresentationUpdateOperations,
        MaximumBatchBytes = ProtocolConstants.MaximumPresentationUpdateBytes,
    };
}

[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record PresentationPropertyChange(
    PresentationProperty Property,
    JsonElement Value);

[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record PresentationUpdateOperation
{
    public required PresentationUpdateOperationKind Kind { get; init; }
    public string? TargetId { get; init; }
    public string? ParentId { get; init; }
    public string? ChildId { get; init; }
    public int? Index { get; init; }
    public IReadOnlyList<PresentationPropertyChange>? Properties { get; init; }
    public ViewNode? Subtree { get; init; }
}

[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed record PresentationUpdateBatch
{
    public int ProtocolVersion { get; init; } =
        ProtocolConstants.AtomicPresentationUpdateVersion;
    public required string WidgetInstanceId { get; init; }
    public required string PresentationGeneration { get; init; }
    public required long BaseSequence { get; init; }
    public required long Sequence { get; init; }
    public IReadOnlyList<PresentationUpdateOperation> Operations { get; init; } = [];
}

[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class PresentationPropertyMetadata
{
    public static PresentationPropertyImpact Impact(PresentationProperty property) => property switch
    {
        PresentationProperty.Drawing => PresentationPropertyImpact.Paint,
        PresentationProperty.Graph => PresentationPropertyImpact.Paint | PresentationPropertyImpact.Accessibility,
        PresentationProperty.MediaPlayer or PresentationProperty.CapturedMedia => PresentationPropertyImpact.Authority | PresentationPropertyImpact.Resource |
            PresentationPropertyImpact.Interaction | PresentationPropertyImpact.Accessibility | PresentationPropertyImpact.MeasureLayout,
        PresentationProperty.WebBrowser => PresentationPropertyImpact.Authority | PresentationPropertyImpact.Resource |
            PresentationPropertyImpact.Interaction | PresentationPropertyImpact.Accessibility,
        PresentationProperty.Transition => PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Interaction | PresentationPropertyImpact.Accessibility,
        PresentationProperty.ShowScrollbar => PresentationPropertyImpact.MeasureLayout |
            PresentationPropertyImpact.Paint | PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.CollectionResetGeneration => PresentationPropertyImpact.MeasureLayout | PresentationPropertyImpact.Paint | PresentationPropertyImpact.Interaction,
        PresentationProperty.Intent or PresentationProperty.NativeContextMenuOnly or PresentationProperty.ContextMenuButton or PresentationProperty.ContextActions =>
            PresentationPropertyImpact.Authority | PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Interaction | PresentationPropertyImpact.Accessibility,
        PresentationProperty.CollectionLoading => PresentationPropertyImpact.Paint,
        PresentationProperty.CollectionGeneration => PresentationPropertyImpact.Paint | PresentationPropertyImpact.Interaction,
        PresentationProperty.ActiveInputScopeId or
        PresentationProperty.InitialFocusId or
        PresentationProperty.QuickActions =>
            PresentationPropertyImpact.Authority |
            PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.UnavailableTrayActions => PresentationPropertyImpact.Accessibility,
        PresentationProperty.Surface =>
            PresentationPropertyImpact.SurfacePlacement |
            PresentationPropertyImpact.MeasureLayout |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.VisibleWhen =>
            PresentationPropertyImpact.MeasureLayout |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.Text or
        PresentationProperty.TextEntryValue or
        PresentationProperty.TextEntryPlaceholder =>
            PresentationPropertyImpact.MeasureLayout |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.AccessibilityLabel or
        PresentationProperty.AccessibilityValue =>
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.IsCommandMenu =>
            PresentationPropertyImpact.Authority |
            PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.MeasureLayout |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.SelectOptions =>
            PresentationPropertyImpact.Authority |
            PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.Value =>
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.ImageSource or PresentationProperty.ArtworkHandle or PresentationProperty.ImageIsPublicMedia =>
            PresentationPropertyImpact.Resource |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.PackageIcon =>
            PresentationPropertyImpact.Resource |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.FocusBackgroundArtworkHandle or
        PresentationProperty.ForegroundBackgroundProcessKey or
        PresentationProperty.UsesFocusedDescendantArtwork =>
            PresentationPropertyImpact.Resource |
            PresentationPropertyImpact.Paint,
        PresentationProperty.FocusPresentation or
        PresentationProperty.RetainLastPresentation or
        PresentationProperty.FocusSelectionMotion or
        PresentationProperty.DefaultFocusPresentation =>
            PresentationPropertyImpact.Resource |
            PresentationPropertyImpact.MeasureLayout |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.MediaSessionId or PresentationProperty.WindowId or
        PresentationProperty.PreviewAspectRatio =>
            PresentationPropertyImpact.Authority |
            PresentationPropertyImpact.SurfacePlacement |
            PresentationPropertyImpact.MeasureLayout |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.IsDisabled or
        PresentationProperty.IsSelected or
        PresentationProperty.IsBusy =>
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.Disclosure =>
            PresentationPropertyImpact.Authority | PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Accessibility | PresentationPropertyImpact.MeasureLayout,
        PresentationProperty.ModalFadeOnly or PresentationProperty.OverlayModal => PresentationPropertyImpact.MeasureLayout | PresentationPropertyImpact.Interaction,
        PresentationProperty.ActionId or
        PresentationProperty.ModalDismissal or
        PresentationProperty.ValueChangedActionId or
        PresentationProperty.Shortcuts or
        PresentationProperty.InputScopeId or
        PresentationProperty.InitialChildFocusId or
        PresentationProperty.Focus or
        PresentationProperty.FocusPersistenceId or
        PresentationProperty.ScrollNearStartActionId or
        PresentationProperty.ScrollNearEndActionId =>
            PresentationPropertyImpact.Authority |
            PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.StyleClasses or
        PresentationProperty.GridMinimumColumnWidth or
        PresentationProperty.GridMaximumColumns or
        PresentationProperty.GridLayout or
        PresentationProperty.GridCell or
        PresentationProperty.AnchoredPresentation or
        PresentationProperty.FocusPreview or
        PresentationProperty.FocusPreviewSource or
        PresentationProperty.FocusPreviewKey or
        PresentationProperty.Minimum or
        PresentationProperty.Maximum or
        PresentationProperty.Step or
        PresentationProperty.SliderInteractionMode or
        PresentationProperty.ImageFit or
        PresentationProperty.Glyph or
        PresentationProperty.IndicatorSize or
        PresentationProperty.ControllerPrompt or
        PresentationProperty.ActionSurfaceOrientation or
        PresentationProperty.ActionSurfacePresentation or
        PresentationProperty.ScrollAxis or
        PresentationProperty.ScrollPaginationThreshold or
        PresentationProperty.VirtualCollectionWindow or
        PresentationProperty.CollectionLayout or
        PresentationProperty.CollectionNavigation or
        PresentationProperty.CollectionStartIndex or
        PresentationProperty.CollectionAnchorKey or
        PresentationProperty.CollectionItemKey or
        PresentationProperty.TextEntryMaximumLength =>
            PresentationPropertyImpact.MeasureLayout |
            PresentationPropertyImpact.Paint |
            PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Accessibility,
        PresentationProperty.TextEntryInputKind or PresentationProperty.TextEntrySuggestions =>
            PresentationPropertyImpact.Authority |
            PresentationPropertyImpact.Interaction |
            PresentationPropertyImpact.Accessibility,
        _ => throw new ArgumentOutOfRangeException(nameof(property), property, null),
    };

    internal static bool IsDocument(PresentationProperty property) => property is
        PresentationProperty.ActiveInputScopeId or
        PresentationProperty.InitialFocusId or
        PresentationProperty.QuickActions or
        PresentationProperty.UnavailableTrayActions or
        PresentationProperty.Surface;
}

[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class PresentationUpdateJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static byte[] Serialize(PresentationUpdateBatch batch)
    {
        var errors = PresentationUpdateValidator.Validate(batch);
        if (errors.Count != 0) throw new ProtocolValidationException(errors);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(batch, TypeInfo<PresentationUpdateBatch>());
        if (bytes.Length > ProtocolConstants.MaximumPresentationUpdateBytes)
            throw new ProtocolValidationException([
                new("$", "update_too_large",
                    $"Update payload may not exceed {ProtocolConstants.MaximumPresentationUpdateBytes} bytes."),
            ]);
        return bytes;
    }

    public static PresentationUpdateBatch Deserialize(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > ProtocolConstants.MaximumPresentationUpdateBytes)
            throw new ProtocolValidationException([
                new("$", "update_too_large",
                    $"Update payload may not exceed {ProtocolConstants.MaximumPresentationUpdateBytes} bytes."),
            ]);
        PresentationUtf8.Validate(payload);
        var batch = JsonSerializer.Deserialize(payload, TypeInfo<PresentationUpdateBatch>())
            ?? throw new JsonException("The update payload was null.");
        var errors = PresentationUpdateValidator.Validate(batch);
        if (errors.Count != 0) throw new ProtocolValidationException(errors);
        return batch;
    }

    internal static System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> TypeInfo<T>() =>
        (System.Text.Json.Serialization.Metadata.JsonTypeInfo<T>)Options.GetTypeInfo(typeof(T));

    internal static JsonElement Value<T>(T value) =>
        JsonSerializer.SerializeToElement(value, TypeInfo<T>());

    internal static T? Read<T>(JsonElement value) =>
        value.Deserialize(TypeInfo<T>());

    internal static JsonSerializerOptions SerializerOptions => Options;

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = false,
        };
        if (JsonSerializer.IsReflectionEnabledByDefault)
        {
            options.TypeInfoResolver = JsonSerializerOptions.Default.TypeInfoResolver;
            options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true));
        }
        else
        {
            options.TypeInfoResolver = ProtocolJsonContext.Default;
            ProtocolEnumConverters.Add(options, allowIntegers: true);
        }
        options.MakeReadOnly();
        return options;
    }
}
