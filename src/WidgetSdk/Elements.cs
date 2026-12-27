using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

public abstract record WidgetElement(string Id)
{
    private IReadOnlyList<string> _authorStyleClasses = StyleClassOwnership.EmptyClasses;
    private IReadOnlyList<string> _requiredStyleClasses = StyleClassOwnership.EmptyClasses;

    /// <summary>
    /// The deterministic union of SDK-owned semantic classes and author-owned
    /// classes. SDK semantic classes are intrinsic and cannot be replaced.
    /// </summary>
    public IReadOnlyList<string> StyleClasses
    {
        get => StyleClassOwnership.Combine(RequiredStyleClasses, _authorStyleClasses);
        init => _authorStyleClasses = StyleClassOwnership.Freeze(value, nameof(value));
    }

    internal IReadOnlyList<string> RequiredStyleClasses
    {
        get => _requiredStyleClasses;
        init => _requiredStyleClasses = StyleClassOwnership.Freeze(value, nameof(value));
    }
    internal IReadOnlyList<string> AuthorStyleClasses
    {
        get => _authorStyleClasses;
        init => _authorStyleClasses = value ??
            throw new ArgumentNullException(nameof(value));
    }
    internal NativeMediaBinding? NativeBinding { get; init; }
    internal Delegate? Command { get; init; }
    internal abstract ViewNode ToProtocolNode();

    /// <summary>Places this element in its direct explicit Grid parent without adding a visual node.</summary>
    public WidgetElement InGrid(int row = 0, int column = 0, int rowSpan = 1, int columnSpan = 1)
    {
        if (row < 0 || row >= ProtocolConstants.MaximumGridLayoutTracks) throw new ArgumentOutOfRangeException(nameof(row));
        if (column < 0 || column >= ProtocolConstants.MaximumGridLayoutTracks) throw new ArgumentOutOfRangeException(nameof(column));
        if (rowSpan < 1 || rowSpan > ProtocolConstants.MaximumGridLayoutTracks - row) throw new ArgumentOutOfRangeException(nameof(rowSpan));
        if (columnSpan < 1 || columnSpan > ProtocolConstants.MaximumGridLayoutTracks - column) throw new ArgumentOutOfRangeException(nameof(columnSpan));
        var placement = (this is GridCellElement existing ? existing.Placement : new GridCellPlacement()) with
            { Row = row, Column = column, RowSpan = rowSpan, ColumnSpan = columnSpan };
        return this is GridCellElement cell ? cell with { Placement = placement } : new GridCellElement(this, placement);
    }

    /// <summary>Align this direct Grid child's content inside its cell. Null restores the existing Stretch default; adds no visual wrapper.</summary>
    public WidgetElement AlignInGrid(GridCellAlignment? horizontal=null,GridCellAlignment? vertical=null)
    {
        if(horizontal is {} x && !Enum.IsDefined(x))throw new ArgumentOutOfRangeException(nameof(horizontal));
        if(vertical is {} y && !Enum.IsDefined(y))throw new ArgumentOutOfRangeException(nameof(vertical));
        return new GridCellAlignmentElement(this,horizontal,vertical);
    }

    protected static string RequireId(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return id;
    }

    /// <summary>
    /// Makes this element and its complete subtree active only in the selected
    /// host-resolved responsive mode. Inactive branches own no geometry,
    /// paint, pointer input, controller focus, shortcuts, or accessibility.
    /// </summary>
    public WidgetElement VisibleWhen(ResponsiveVisibility visibility)
    {
        if (!Enum.IsDefined(visibility))
            throw new ArgumentOutOfRangeException(nameof(visibility));
        return this is ResponsiveBranchElement branch
            ? branch with { Visibility = visibility }
            : new ResponsiveBranchElement(this, visibility);
    }

    /// <summary>Marks one stable item in a protocol-v14 cursor collection.</summary>
    public WidgetElement CollectionItem(WidgetCollectionItemKey key) =>
        new CollectionItemElement(this, key);

    /// <summary>
    /// Associates one trusted artwork resource with this exact focusable node.
    /// The nearest opted-in BackgroundSurface may select it while the host owns
    /// focus and retain that valid selection according to its surface policy.
    /// The declaration grants no input, URL, path, or provider authority.
    /// </summary>
    public WidgetElement FocusBackground(WidgetArtworkHandle artwork) =>
        new FocusBackgroundElement(this, artwork);

    public WidgetElement RevealForegroundOnFocus(string processInstanceKey) =>
        new ForegroundBackgroundElement(this, processInstanceKey);

    /// <summary>
    /// Associates one bounded presentation fragment with this exact
    /// focusable element. Its nearest enclosing FocusPresentationSurface may
    /// project the fragment while native host focus is on this element. Anchored
    /// consumers may opt into host-managed interaction through Preview.EnterButton.
    /// </summary>
    /// <summary>Associates a lightweight key with the enclosing deferred preview source.</summary>
    public WidgetElement PresentOnFocus(string previewKey) => new DeferredFocusPresentationElement(this, previewKey);

    public WidgetElement PresentOnFocus(WidgetElement presentation) =>
        new FocusPresentationElement(this, presentation);

}

/// <summary>
/// Shared contract for non-focusable layout elements that own declarative
/// children, an optional input scope, controller shortcuts, and opt-in
/// remembered-child focus entry.
/// </summary>
public abstract record ContainerElement : WidgetElement
{
    protected ContainerElement(string id, IReadOnlyList<WidgetElement> children)
        : base(RequireId(id))
    {
        ArgumentNullException.ThrowIfNull(children);
        if (children.Any(child => child is null))
            throw new ArgumentException("Container children cannot contain null values.", nameof(children));
        Children = children.ToArray();
    }

    public IReadOnlyList<WidgetElement> Children { get; init; }
    public string? InputScopeId { get; init; }
    public string? InitialChildFocusId { get; init; }
    public IReadOnlyList<ControllerShortcut> Shortcuts { get; init; } = [];
    public IReadOnlyList<WidgetContextAction> ContextActions { get; init; } = [];
    public ControllerButton? ContextMenuButton { get; init; }

    /// <summary>Opens a native contextual dropdown from a non-focusable visible container.</summary>
    public ContainerElement ContextMenu(ControllerButton button, params WidgetContextAction[] actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if (button is not (ControllerButton.Menu or ControllerButton.X or ControllerButton.Y))
            throw new ArgumentOutOfRangeException(nameof(button));
        if (actions.Length is < 1 or > ProtocolConstants.MaximumContextActionCount || actions.Any(action => action is null))
            throw new ArgumentException("A context menu requires a bounded nonempty action list.", nameof(actions));
        return this with { ContextMenuButton = button, ContextActions = Array.AsReadOnly(actions.ToArray()) };
    }


    public ContainerElement InputScope(string scopeId) => this with
    {
        InputScopeId = RequireId(scopeId),
    };

    /// <summary>
    /// Makes this container an explicit focus-entry group. When groups are
    /// nested, focusing a descendant updates every opted-in ancestor group.
    /// Each group still resolves its own remembered child independently.
    /// </summary>
    public ContainerElement RememberChildFocus(string initialChildFocusId) => this with
    {
        InitialChildFocusId = RequireInitialChildFocusId(initialChildFocusId),
    };

    public ContainerElement Shortcut(
        ControllerButton button,
        string actionId,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts =
            [
                .. Shortcuts,
                new ControllerShortcut(button, RequireId(actionId), phase, repeatPolicy),
            ],
        };

    public ContainerElement Shortcut(
        ControllerButton button,
        string actionId,
        string label,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts =
            [
                .. Shortcuts,
                new ControllerShortcut(button, RequireId(actionId), phase, repeatPolicy, label),
            ],
        };

    protected ViewNode ToContainerProtocolNode(ViewNodeKind kind) => new()
    {
        Id = Id,
        Kind = kind,
        StyleClasses = StyleClasses,
        InputScopeId = InputScopeId,
        InitialChildFocusId = InitialChildFocusId,
        ContextMenuButton = ContextMenuButton,
        ContextActions = ContextActions,
        Shortcuts = Shortcuts,
        Children = Children.Select(child => child.ToProtocolNode()).ToArray(),
    };

    protected static string RequireInitialChildFocusId(string id)
    {
        StableIdentifier.Validate(id, nameof(id));
        return id;
    }
}

/// <summary>A serialization-only keyed collection-item modifier.</summary>
public sealed record CollectionItemElement : WidgetElement
{
    internal CollectionItemElement(WidgetElement child, WidgetCollectionItemKey key)
        : base((child ?? throw new ArgumentNullException(nameof(child))).Id)
    {
        StableIdentifier.Validate(key.Value, nameof(key));
        Child = child;
        Key = key;
        RequiredStyleClasses = child.RequiredStyleClasses;
        AuthorStyleClasses = child.AuthorStyleClasses;
    }

    public WidgetElement Child { get; init; }
    public WidgetCollectionItemKey Key { get; init; }

    internal override ViewNode ToProtocolNode() => Child.ToProtocolNode() with
    {
        CollectionItemKey = Key.Value,
        StyleClasses = StyleClasses,
    };
}

/// <summary>
/// A serialization-only focused-background modifier. It does not add a layout,
/// focus, input, or accessibility node.
/// </summary>
public sealed record FocusBackgroundElement : WidgetElement
{
    internal FocusBackgroundElement(WidgetElement child, WidgetArtworkHandle artwork)
        : base((child ?? throw new ArgumentNullException(nameof(child))).Id)
    {
        StableIdentifier.Validate(artwork.Value, nameof(artwork));
        Child = child;
        Artwork = artwork;
        RequiredStyleClasses = child.RequiredStyleClasses;
        AuthorStyleClasses = child.AuthorStyleClasses;
    }

    public WidgetElement Child { get; init; }
    public WidgetArtworkHandle Artwork { get; init; }

    internal override ViewNode ToProtocolNode() => Child.ToProtocolNode() with
    {
        FocusBackgroundArtworkHandle = Artwork.Value,
        StyleClasses = StyleClasses,
    };
}

/// <summary>
/// A serialization-only focus-presentation modifier. It does not add layout,
/// focus, input, action, or accessibility authority of its own.
/// </summary>
public sealed record FocusPresentationElement : WidgetElement
{
    internal FocusPresentationElement(WidgetElement child, WidgetElement presentation)
        : base((child ?? throw new ArgumentNullException(nameof(child))).Id)
    {
        Child = child;
        Presentation = presentation ?? throw new ArgumentNullException(nameof(presentation));
        RequiredStyleClasses = child.RequiredStyleClasses;
        AuthorStyleClasses = child.AuthorStyleClasses;
    }

    public WidgetElement Child { get; init; }
    public WidgetElement Presentation { get; init; }

    internal override ViewNode ToProtocolNode() => Child.ToProtocolNode() with
    {
        FocusPresentation = Presentation.ToProtocolNode(),
        StyleClasses = StyleClasses,
    };
}

/// <summary>
/// A serialization-only responsive modifier. It does not introduce a layout
/// node or change the wrapped element's stable ID.
/// </summary>
public sealed record ResponsiveBranchElement : WidgetElement
{
    internal ResponsiveBranchElement(WidgetElement child, ResponsiveVisibility visibility)
        : base((child ?? throw new ArgumentNullException(nameof(child))).Id)
    {
        if (!Enum.IsDefined(visibility))
            throw new ArgumentOutOfRangeException(nameof(visibility));
        Child = child;
        Visibility = visibility;
        RequiredStyleClasses = child.RequiredStyleClasses;
        AuthorStyleClasses = child.AuthorStyleClasses;
    }

    public WidgetElement Child { get; init; }
    public ResponsiveVisibility Visibility { get; init; }

    internal override ViewNode ToProtocolNode() => Child.ToProtocolNode() with
    {
        VisibleWhen = Visibility,
        StyleClasses = StyleClasses,
    };
}

public sealed record StackElement : ContainerElement
{
    internal StackElement(string id, IReadOnlyList<WidgetElement> children)
        : base(RequireId(id), children) { }
    public new StackElement InputScope(string scopeId) => this with { InputScopeId = RequireId(scopeId) };
    public new StackElement RememberChildFocus(string initialChildFocusId) => this with
        { InitialChildFocusId = RequireInitialChildFocusId(initialChildFocusId) };
    public new StackElement Shortcut(
        ControllerButton button,
        string actionId,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts = [.. Shortcuts, new ControllerShortcut(button, RequireId(actionId), phase, repeatPolicy)],
        };
    public new StackElement Shortcut(
        ControllerButton button,
        string actionId,
        string label,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts = [.. Shortcuts, new ControllerShortcut(button, RequireId(actionId), phase, repeatPolicy, label)],
        };

    internal override ViewNode ToProtocolNode() => ToContainerProtocolNode(ViewNodeKind.Stack);
}

public sealed record RowElement : ContainerElement
{
    internal RowElement(string id, IReadOnlyList<WidgetElement> children)
        : base(RequireId(id), children) { }
    public new RowElement InputScope(string scopeId) => this with { InputScopeId = RequireId(scopeId) };
    public new RowElement RememberChildFocus(string initialChildFocusId) => this with
        { InitialChildFocusId = RequireInitialChildFocusId(initialChildFocusId) };
    public new RowElement Shortcut(
        ControllerButton button,
        string actionId,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts = [.. Shortcuts, new ControllerShortcut(button, RequireId(actionId), phase, repeatPolicy)],
        };
    public new RowElement Shortcut(
        ControllerButton button,
        string actionId,
        string label,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts = [.. Shortcuts, new ControllerShortcut(button, RequireId(actionId), phase, repeatPolicy, label)],
        };

    internal override ViewNode ToProtocolNode() => ToContainerProtocolNode(ViewNodeKind.Row);
}

/// <summary>
/// A bounded host-owned scroll viewport. Controller focus is automatically
/// revealed and the host restores the offset while this stable ID remains in
/// the same widget instance.
/// </summary>
public sealed record ScrollElement : ContainerElement
{
    internal ScrollElement(string id, ScrollAxis axis, IReadOnlyList<WidgetElement> children)
        : base(RequireId(id), children)
    {
        if (!Enum.IsDefined(axis)) throw new ArgumentOutOfRangeException(nameof(axis));
        Axis = axis;
    }

    public ScrollAxis Axis { get; init; }
    public DirectionalScrollAnchor? DirectionalAnchor { get; private init; }
    /// <summary>Aligns the focused descendant during directional navigation along this viewport's axis.</summary>
    public ScrollElement WithDirectionalAnchor(FocusAnchorPoint itemPoint, int viewportPercent)
    {
        var anchor = new DirectionalScrollAnchor(itemPoint, viewportPercent);
        if (!anchor.IsValid()) throw new ArgumentException("Specify a defined anchor point and a percentage from 0 to 100.");
        return this with { DirectionalAnchor = anchor };
    }
    /// <summary>Reserves a thin gutter and shows a non-interactive indicator when vertical content overflows. Defaults to true.</summary>
    public bool ShowScrollbar { get; init; } = true;
    public string? NearStartActionId { get; init; }
    public string? NearEndActionId { get; init; }
    public int? PaginationThreshold { get; init; }
    public string? CollectionAnchorKey { get; init; }
    /// <summary>Stable relative position of the first retained collection item.</summary>
    public long? CollectionStartIndex { get; init; }
    public long? CollectionGeneration { get; init; }
    /// <summary>Cursor-provided fresh collection identity; applied automatically by Capture().Present().</summary>
    public long? CollectionResetGeneration { get; init; }
    public CollectionNavigationRequest? CollectionNavigation { get; init; }
    public CollectionLoadingState? CollectionLoading { get; init; }
    internal VirtualCollectionWindow? VirtualCollectionWindow { get; init; }
    /// <summary>Explicit collection layout; use UI.CollectionList or UI.CollectionGrid.</summary>
    public CollectionLayout? CollectionLayout { get; init; }
    public new ScrollElement InputScope(string scopeId) => this with { InputScopeId = RequireId(scopeId) };
    public new ScrollElement RememberChildFocus(string initialChildFocusId) => this with
        { InitialChildFocusId = RequireInitialChildFocusId(initialChildFocusId) };
    public new ScrollElement Shortcut(
        ControllerButton button,
        string actionId,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts = [.. Shortcuts, new ControllerShortcut(button, RequireId(actionId), phase, repeatPolicy)],
        };
    public new ScrollElement Shortcut(
        ControllerButton button,
        string actionId,
        string label,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts = [.. Shortcuts, new ControllerShortcut(button, RequireId(actionId), phase, repeatPolicy, label)],
        };

    /// <summary>
    /// Requests host-owned focus-edge pagination. When focus enters the first
    /// or last <paramref name="threshold"/> direct items, the corresponding
    /// action is emitted without adding a visible Load more control.
    /// </summary>
    public ScrollElement Paginate(
        string? nearStartActionId,
        string? nearEndActionId,
        int threshold = 2)
    {
        if (nearStartActionId is null && nearEndActionId is null)
            throw new ArgumentException("At least one pagination action is required.");
        if (nearStartActionId is not null) RequireId(nearStartActionId);
        if (nearEndActionId is not null) RequireId(nearEndActionId);
        if (threshold is < 1 or > ProtocolConstants.MaximumScrollPaginationThreshold)
            throw new ArgumentOutOfRangeException(nameof(threshold));
        return this with
        {
            NearStartActionId = nearStartActionId,
            NearEndActionId = nearEndActionId,
            PaginationThreshold = threshold,
        };
    }

    internal override ViewNode ToProtocolNode() => ToContainerProtocolNode(ViewNodeKind.Scroll) with
    {
        ScrollAxis = Axis,
        DirectionalAnchor = DirectionalAnchor,
        ShowScrollbar = ShowScrollbar ? null : false,
        ScrollNearStartActionId = NearStartActionId,
        ScrollNearEndActionId = NearEndActionId,
        ScrollPaginationThreshold = PaginationThreshold,
        VirtualCollectionWindow = VirtualCollectionWindow,
        CollectionLayout = CollectionLayout,
        CollectionAnchorKey = CollectionAnchorKey,
        CollectionStartIndex = CollectionStartIndex,
        CollectionGeneration = CollectionGeneration,
        CollectionResetGeneration = CollectionResetGeneration,
        CollectionNavigation = CollectionNavigation,
        CollectionLoading = CollectionLoading,
    };
}

public sealed record TextElement : WidgetElement
{
    internal TextElement(string id, string text, string? accessibilityLabel) : base(RequireId(id))
    {
        Text = text ?? throw new ArgumentNullException(nameof(text));
        AccessibilityLabel = accessibilityLabel;
    }

    public bool AnnounceChanges { get; init; }
    public string Text { get; init; }
    public string? AccessibilityLabel { get; init; }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        AnnounceChanges = AnnounceChanges,
        Kind = ViewNodeKind.Text,
        PlaybackBinding = NativeBinding,
        Text = Text,
        AccessibilityLabel = AccessibilityLabel,
        StyleClasses = StyleClasses,
    };
}

public sealed record ButtonElement : WidgetElement
{
    internal ButtonElement(string id, string label, string actionId) : base(RequireId(id))
    {
        Label = label ?? throw new ArgumentNullException(nameof(label));
        ActionId = RequireId(actionId);
    }

    /// <summary>Controlled disclosure semantics; prefer UI.DisclosureHeader for explicit transition actions.</summary>
    public WidgetDisclosure? Disclosure { get; init; }
    public string Label { get; init; }
    public WidgetIntentRequest? Intent { get; init; }
    /// <summary>Ask the widget to calculate this intent's payload after invocation, before host routing.</summary>
    public ButtonElement PrepareIntent(string key)
    {
        if (Intent is null) throw new InvalidOperationException("Declare an intent first.");
        var intent = Intent with { PreparationKey = key };
        if (!intent.IsWellFormed()) throw new ArgumentException("Invalid intent preparation key or fallback.", nameof(key));
        return this with { Intent = intent };
    }
    /// <summary>Observe terminal routing feedback and optionally declare one sender-selected alternative.</summary>
    public ButtonElement WithIntentFeedback(WidgetIntentRequest? fallback = null)
    {
        if (Intent is null) throw new InvalidOperationException("Declare an intent first.");
        var intent = Intent with { ReportsResult = true, Fallback = fallback };
        if (!intent.IsWellFormed()) throw new ArgumentException("Invalid intent fallback.", nameof(fallback));
        return this with { Intent = intent };
    }

    public ButtonElement OpenIntent(WidgetIntentContract contract, System.Text.Json.JsonElement payload,
        WidgetIntentPresentation presentation = WidgetIntentPresentation.PreferExistingSurface) =>
        this with { Intent = WidgetIntentRequest.Create(contract, payload, presentation) };
    /// <summary>Explicit routing override. Windows routing never falls back to a widget handler.</summary>
    public ButtonElement OpenIntent(WidgetIntentContract contract, System.Text.Json.JsonElement payload,
        WidgetIntentRouting routing, WidgetIntentPresentation presentation = WidgetIntentPresentation.PreferExistingSurface) =>
        this with { Intent = WidgetIntentRequest.Create(contract, payload, routing, presentation) };
    public string ActionId { get; init; }
    public string? AccessibilityLabel { get; init; }
    public WidgetGlyph? Glyph { get; init; }
    public WidgetPackageIcon? PackageIcon { get; init; }
    public string? LeadingImageSource { get; init; }
    public string? LeadingArtworkHandle { get; init; }
    public ImageFit? LeadingImageFit { get; init; }
    public bool? IsDisabled { get; init; }
    public bool? IsSelected { get; init; }
    public bool? IsBusy { get; init; }
    /// <summary>
    /// Optional identity shared by mutually exclusive presentations of this
    /// same logical focus destination. It is never used for action dispatch.
    /// </summary>
    public string? FocusPersistenceId { get; init; }
    public FocusNeighbors? FocusNeighbors { get; init; }
    public IReadOnlyList<ControllerShortcut> Shortcuts { get; init; } = [];

    public ButtonElement FocusUp(string id) => this with { FocusNeighbors = (FocusNeighbors ?? new()) with { Up = RequireId(id) } };
    public ButtonElement FocusDown(string id) => this with { FocusNeighbors = (FocusNeighbors ?? new()) with { Down = RequireId(id) } };
    public ButtonElement FocusLeft(string id) => this with { FocusNeighbors = (FocusNeighbors ?? new()) with { Left = RequireId(id) } };
    public ButtonElement FocusRight(string id) => this with { FocusNeighbors = (FocusNeighbors ?? new()) with { Right = RequireId(id) } };
    public ButtonElement Disabled(bool disabled = true) => this with { IsDisabled = disabled ? true : null };
    public ButtonElement Selected(bool selected = true) => this with { IsSelected = selected ? true : null };
    public ButtonElement Busy(bool busy = true) => this with { IsBusy = busy ? true : null };
    public ButtonElement PersistFocusAs(string id)
    {
        StableIdentifier.Validate(id, nameof(id));
        return this with { FocusPersistenceId = id };
    }
    /// <summary>
    /// Selects a host-rendered semantic icon. Widgets cannot provide arbitrary
    /// vector paths, fonts, or executable drawing code.
    /// </summary>
    public ButtonElement Icon(WidgetGlyph glyph, string? accessibilityLabel = null) =>
        Icon(WidgetIcon.Glyph(glyph), accessibilityLabel);

    /// <summary>Uses a semantic glyph or one manifest-declared package SVG.</summary>
    public ButtonElement Icon(WidgetIcon icon, string? accessibilityLabel = null) => this with
    {
        Glyph = WidgetIconMaterializer.Glyph(icon),
        PackageIcon = WidgetIconMaterializer.PackageIcon(icon),
        LeadingImageSource = null,
        LeadingArtworkHandle = null,
        LeadingImageFit = null,
        AccessibilityLabel = accessibilityLabel ?? AccessibilityLabel,
    };

    /// <summary>Uses a lazy host-resolved artwork handle without fetch authority.</summary>
    public ButtonElement LeadingArtwork(
        WidgetArtworkHandle handle,
        ImageFit fit = ImageFit.Contain,
        string? accessibilityLabel = null)
    {
        StableIdentifier.Validate(handle.Value, nameof(handle));
        return this with
        {
            Glyph = null,
            PackageIcon = null,
            LeadingImageSource = null,
            LeadingArtworkHandle = handle.Value,
            LeadingImageFit = fit,
            AccessibilityLabel = accessibilityLabel ?? AccessibilityLabel,
        };
    }

    /// <summary>
    /// Uses a bounded trusted PNG as leading artwork inside this complete
    /// focus target. Paths and arbitrary image formats remain unavailable.
    /// </summary>
    public ButtonElement LeadingInlinePng(
        string pngBase64,
        ImageFit fit = ImageFit.Contain,
        string? accessibilityLabel = null) => this with
        {
            Glyph = null,
            PackageIcon = null,
            LeadingImageSource = UI.CanonicalInlinePngSource(pngBase64, nameof(pngBase64)),
            LeadingArtworkHandle = null,
            LeadingImageFit = fit,
            AccessibilityLabel = accessibilityLabel ?? AccessibilityLabel,
        };

    public ButtonElement Shortcut(
        ControllerButton button,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        string? actionId = null,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts = [.. Shortcuts, new ControllerShortcut(button, actionId ?? ActionId, phase, repeatPolicy)],
        };

    public ButtonElement Shortcut(
        ControllerButton button,
        string label,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        string? actionId = null,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts = [.. Shortcuts, new ControllerShortcut(button, actionId ?? ActionId, phase, repeatPolicy, label)],
        };

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.Button,
        LocalCommand = Command,
        PlaybackBinding = NativeBinding,
        Disclosure = Disclosure,
        Intent = Intent,
        Text = Label,
        AccessibilityLabel = AccessibilityLabel,
        Glyph = Glyph,
        PackageIcon = PackageIcon,
        ImageSource = LeadingImageSource,
        ArtworkHandle = LeadingArtworkHandle,
        ImageFit = LeadingImageFit,
        ActionId = ActionId,
        IsDisabled = IsDisabled,
        IsSelected = IsSelected,
        IsBusy = IsBusy,
        FocusPersistenceId = FocusPersistenceId,
        Focus = FocusNeighbors,
        Shortcuts = Shortcuts,
        StyleClasses = StyleClasses,
    };
}

/// <summary>
/// A semantic value select or command dropdown whose popup, focus capture, and dismissal
/// are owned by the host. The immutable option list remains widget authority.
/// </summary>
public sealed record SelectElement : WidgetElement
{
    internal SelectElement(
        string id,
        string label,
        IReadOnlyList<SelectOption> options,
        string? accessibilityLabel,
        bool isCommandMenu = false) : base(RequireId(id))
    {
        ValidateSelectText(label, nameof(label));
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count is < 1 or > ProtocolConstants.MaximumSelectOptionCount)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (options.Any(option => option is null))
            throw new ArgumentException("Select options cannot contain null values.", nameof(options));
        if (options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != options.Count)
            throw new ArgumentException("Select option IDs must be unique.", nameof(options));
        if (options.Select(option => option.ActionId).Distinct(StringComparer.Ordinal).Count() != options.Count)
            throw new ArgumentException("Select option action IDs must be unique.", nameof(options));
        if (options.Count(option => option.IsSelected) != (isCommandMenu ? 0 : 1))
            throw new ArgumentException(isCommandMenu ? "A command menu cannot have selected commands." : "A Select requires exactly one selected option.", nameof(options));
        foreach (var option in options)
        {
            StableIdentifier.Validate(option.Id, nameof(options));
            StableIdentifier.Validate(option.ActionId, nameof(options));
            ValidateSelectText(option.Label, nameof(options));
            if (option.AccessibilityLabel is not null)
                ValidateSelectText(option.AccessibilityLabel, nameof(options));
            if (option.Glyph is { } glyph && !Enum.IsDefined(glyph))
                throw new ArgumentOutOfRangeException(nameof(options));
        }
        if (!isCommandMenu)
            ValidateSelectText($"{label}: {options.Single(option => option.IsSelected).Label}", nameof(options));
        this.isCommandMenu = isCommandMenu;
        Label = label;
        Options = options.ToArray();
        if (accessibilityLabel is not null)
            ValidateSelectText(accessibilityLabel, nameof(accessibilityLabel));
        AccessibilityLabel = accessibilityLabel;
        RequiredStyleClasses = ["wrail-select"];
    }

    private readonly bool isCommandMenu;
    public string Label { get; init; }
    public IReadOnlyList<SelectOption> Options { get; init; }
    public string? AccessibilityLabel { get; init; }
    public bool? IsDisabled { get; init; }
    public bool? IsBusy { get; init; }
    public FocusNeighbors? FocusNeighbors { get; init; }

    public SelectElement Disabled(bool disabled = true) => this with
        { IsDisabled = disabled ? true : null };
    public SelectElement Busy(bool busy = true) => this with
        { IsBusy = busy ? true : null };
    public SelectElement FocusUp(string id) => this with
        { FocusNeighbors = (FocusNeighbors ?? new()) with { Up = RequireId(id) } };
    public SelectElement FocusDown(string id) => this with
        { FocusNeighbors = (FocusNeighbors ?? new()) with { Down = RequireId(id) } };
    public SelectElement FocusLeft(string id) => this with
        { FocusNeighbors = (FocusNeighbors ?? new()) with { Left = RequireId(id) } };
    public SelectElement FocusRight(string id) => this with
        { FocusNeighbors = (FocusNeighbors ?? new()) with { Right = RequireId(id) } };

    /// <summary>Hide a value select's repeated label when a setting row supplies it externally. Command menus always show their label.</summary>
    public bool ShowLabel { get; init; } = true;
    /// <summary>Open this command menu with Menu/Options throughout its active input scope.</summary>
    public bool UseMenuShortcut { get; init; }

    internal override ViewNode ToProtocolNode()
    {
        if (isCommandMenu && Options.Any(option => option.IsSelected))
            throw new ArgumentException("A command menu cannot have selected commands.", nameof(Options));
        if (UseMenuShortcut && !isCommandMenu)
            throw new InvalidOperationException("A scoped Menu shortcut requires a command menu.");
        var selected = isCommandMenu ? null : Options.Single(option => option.IsSelected);
        return new()
        {
            Id = Id,
            Kind = ViewNodeKind.Select,
            LocalCommand = Command,
            // The native Select owns its dropdown indicator, including in externally labelled rows.
            Text = isCommandMenu ? Label : ShowLabel ? $"{Label}: {selected!.Label}" : selected!.Label,
            AccessibilityLabel = AccessibilityLabel ?? Label,
            AccessibilityValue = selected?.Label,
            IsCommandMenu = isCommandMenu ? true : null,
            ContextMenuButton = UseMenuShortcut ? ControllerButton.Menu : null,
            SelectOptions = Options.Select(option => new WidgetSelectOption(
                option.Id,
                option.Label,
                option.ActionId,
                option.IsSelected,
                option.Icon?.FallbackGlyph ?? option.Glyph,
                option.AccessibilityLabel,
                option.IsDisabled,
                option.IsBusy)
            {
                PackageIcon = option.Icon is null
                    ? null
                    : WidgetIconMaterializer.PackageIcon(option.Icon),
            }).ToArray(),
            IsDisabled = IsDisabled,
            IsBusy = IsBusy,
            Focus = FocusNeighbors,
            StyleClasses = StyleClasses,
        };
    }

    private static void ValidateSelectText(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > ProtocolConstants.MaximumStringLength ||
            value.Any(char.IsControl))
            throw new ArgumentException(
                "Select text must be bounded, non-whitespace, and control-free.",
                parameterName);
    }
}

/// <summary>
/// Opens a host-owned bounded text-entry modal. Widgets receive only the final
/// committed value in <see cref="WidgetActionEvent.CommittedText"/>; raw keys,
/// native handles, and intermediate edits never cross the host boundary.
/// </summary>
public sealed record TextEntryElement : WidgetElement
{
    private TextEntryInputKind? inputKind;

    internal TextEntryElement(
        string id, string value, string placeholder, int maximumLength, string actionId,
        TextEntryInputKind? inputKind)
        : base(RequireId(id))
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(placeholder);
        if (maximumLength is < 1 or > ProtocolConstants.MaximumExtendedTextEntryLength)
            throw new ArgumentOutOfRangeException(nameof(maximumLength));
        if (value.Length > maximumLength)
            throw new ArgumentException("The text-entry value exceeds its maximum length.", nameof(value));
        if (inputKind is { } purpose && !Enum.IsDefined(purpose))
            throw new ArgumentOutOfRangeException(nameof(inputKind));
        if (inputKind == TextEntryInputKind.Sensitive && value.Length != 0)
            throw new ArgumentException(
                "Sensitive text entry cannot publish an authored value.", nameof(value));
        Value = value;
        Placeholder = placeholder;
        MaximumLength = maximumLength;
        ActionId = RequireId(actionId);
        this.inputKind = inputKind;
    }

    public string Value { get; init; }
    public string Placeholder { get; init; }
    public int MaximumLength { get; init; }
    public string ActionId { get; init; }
    /// <summary>Omitting the kind permits host word completion. Explicit Ordinary opts out.</summary>
    public TextEntryInputKind InputKind { get => inputKind ?? TextEntryInputKind.Ordinary; init => inputKind = value; }
    public TextSuggestionSource? SuggestionSource { get; init; }

    public TextEntryElement Suggest(string sourceKey, int minimumLength = 1, int maximumResults = 6)
        => Suggest(new TextSuggestionSource(sourceKey, minimumLength, maximumResults));

    public TextEntryElement Suggest(TextSuggestionSource source)
    {
        if (InputKind == TextEntryInputKind.Sensitive || !TextSuggestionContract.IsValid(source))
            throw new ArgumentException("Suggestions require an ordinary text entry and valid options.", nameof(source));
        return this with { SuggestionSource = source };
    }
    public string? AccessibilityLabel { get; init; }
    public bool IsDisabled { get; init; }
    public FocusNeighbors? FocusNeighbors { get; init; }

    public TextEntryElement Disabled(bool disabled = true) => this with
        { IsDisabled = disabled };

    public TextEntryElement FocusUp(string id) => this with
        { FocusNeighbors = (FocusNeighbors ?? new()) with { Up = RequireId(id) } };
    public TextEntryElement FocusDown(string id) => this with
        { FocusNeighbors = (FocusNeighbors ?? new()) with { Down = RequireId(id) } };
    public TextEntryElement FocusLeft(string id) => this with
        { FocusNeighbors = (FocusNeighbors ?? new()) with { Left = RequireId(id) } };
    public TextEntryElement FocusRight(string id) => this with
        { FocusNeighbors = (FocusNeighbors ?? new()) with { Right = RequireId(id) } };

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.TextEntry,
        LocalCommand = Command,
        Text = Value.Length == 0 ? Placeholder : Value,
        AccessibilityLabel = AccessibilityLabel ?? Placeholder,
        AccessibilityValue = InputKind == TextEntryInputKind.Sensitive ? null : Value,
        ActionId = ActionId,
        TextEntryValue = Value,
        TextEntryPlaceholder = Placeholder,
        TextEntryMaximumLength = MaximumLength,
        TextEntryInputKind = inputKind,
        TextEntrySuggestions = SuggestionSource,
        IsDisabled = IsDisabled,
        Focus = FocusNeighbors,
        StyleClasses = StyleClasses,
    };
}

public sealed record ProgressElement : WidgetElement
{
    internal ProgressElement(string id, double value, double maximum, string? accessibilityLabel) : base(RequireId(id))
    {
        Value = value;
        Maximum = maximum;
        AccessibilityLabel = accessibilityLabel;
    }

    public double Value { get; init; }
    public double Maximum { get; init; }
    public string? AccessibilityLabel { get; init; }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.Progress,
        Value = Value,
        Maximum = Maximum,
        AccessibilityLabel = AccessibilityLabel,
        StyleClasses = StyleClasses,
    };
}

/// <summary>
/// A host-rendered controller value control. By default, focused Left and
/// Right emit quantized absolute value-change actions. Widgets may opt into
/// activation-first adjustment so all directions remain focus navigation
/// until A enters the host-owned adjustment mode.
/// </summary>
public sealed record SliderElement : WidgetElement
{
    internal SliderElement(
        string id,
        double value,
        double minimum,
        double maximum,
        double step,
        string valueChangedActionId,
        string accessibilityLabel,
        string accessibilityValue,
        string? activationActionId) : base(RequireId(id))
    {
        Value = value;
        Minimum = minimum;
        Maximum = maximum;
        Step = step;
        ValueChangedActionId = RequireId(valueChangedActionId);
        AccessibilityLabel = accessibilityLabel ?? throw new ArgumentNullException(nameof(accessibilityLabel));
        AccessibilityValue = accessibilityValue ?? throw new ArgumentNullException(nameof(accessibilityValue));
        ActivationActionId = activationActionId is null ? null : RequireId(activationActionId);
    }

    public double Value { get; init; }
    public double Minimum { get; init; }
    public double Maximum { get; init; }
    public double Step { get; init; }
    public string ValueChangedActionId { get; init; }
    public string AccessibilityLabel { get; init; }
    public string AccessibilityValue { get; init; }
    /// <summary>Optional A-button action while this slider has focus.</summary>
    public string? ActivationActionId { get; init; }
    public SliderInteractionMode? ControllerInteractionMode { get; init; }
    public bool? IsDisabled { get; init; }
    public bool? IsBusy { get; init; }
    /// <inheritdoc cref="ButtonElement.FocusPersistenceId"/>
    public string? FocusPersistenceId { get; init; }
    public FocusNeighbors? FocusNeighbors { get; init; }

    public SliderElement FocusUp(string id) => this with
    {
        FocusNeighbors = (FocusNeighbors ?? new()) with { Up = RequireId(id) },
    };
    public SliderElement FocusDown(string id) => this with
    {
        FocusNeighbors = (FocusNeighbors ?? new()) with { Down = RequireId(id) },
    };
    public SliderElement FocusLeft(string id) => this with
    {
        FocusNeighbors = (FocusNeighbors ?? new()) with { Left = RequireId(id) },
    };
    public SliderElement FocusRight(string id) => this with
    {
        FocusNeighbors = (FocusNeighbors ?? new()) with { Right = RequireId(id) },
    };
    public SliderElement Disabled(bool disabled = true) => this with
    {
        IsDisabled = disabled ? true : null,
    };
    public SliderElement Busy(bool busy = true) => this with
    {
        IsBusy = busy ? true : null,
    };
    public SliderElement PersistFocusAs(string id)
    {
        StableIdentifier.Validate(id, nameof(id));
        return this with { FocusPersistenceId = id };
    }
    public SliderElement Activate(string actionId) => this with
    {
        ActivationActionId = RequireId(actionId),
    };
    /// <summary>
    /// Requires A to enter controller adjustment mode. While inactive, D-pad
    /// directions navigate normally; while active, Left/Right adjust and A or
    /// B exits without emitting a separate activation action.
    /// </summary>
    public SliderElement RequireControllerActivation(bool required = true) => this with
    {
        ControllerInteractionMode = required
            ? SliderInteractionMode.ActivateToAdjust
            : null,
    };

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.Slider,
        LocalCommand = Command,
        PlaybackBinding = NativeBinding,
        Value = Value,
        Minimum = Minimum,
        Maximum = Maximum,
        Step = Step,
        ValueChangedActionId = ValueChangedActionId,
        SliderInteractionMode = ControllerInteractionMode,
        ActionId = ActivationActionId,
        AccessibilityLabel = AccessibilityLabel,
        AccessibilityValue = AccessibilityValue,
        IsDisabled = IsDisabled,
        IsBusy = IsBusy,
        FocusPersistenceId = FocusPersistenceId,
        Focus = FocusNeighbors,
        StyleClasses = StyleClasses,
    };
}

public sealed record SpacerElement : WidgetElement
{
    internal SpacerElement(string id) : base(RequireId(id)) { }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.Spacer,
        StyleClasses = StyleClasses,
    };
}

/// <summary>
/// One native layout-owned viewport for the host-owned embedded-media plane.
/// The browser supplies pixels only; WidgetRail retains layout, clipping,
/// focus, accessibility, input, and teardown authority.
/// </summary>
public sealed record MediaViewportElement : WidgetElement
{
    internal MediaViewportElement(string id, EmbeddedMediaSession session)
        : base(RequireId(id))
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        StableIdentifier.Validate(session.Id, nameof(session));
        if (string.IsNullOrWhiteSpace(session.AccessibleName))
            throw new ArgumentException(
                "An embedded media viewport requires an accessible session name.",
                nameof(session));
    }

    public EmbeddedMediaSession Session { get; init; }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.MediaViewport,
        MediaSessionId = Session.Id,
        AccessibilityLabel = Session.AccessibleName,
        StyleClasses = StyleClasses,
    };
}

public sealed record ImageElement : WidgetElement
{
    internal ImageElement(string id, string source, string accessibilityLabel, ImageFit fit) : base(RequireId(id))
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        AccessibilityLabel = accessibilityLabel ?? throw new ArgumentNullException(nameof(accessibilityLabel));
        Fit = fit;
    }

    public string Source { get; init; }
    public string AccessibilityLabel { get; init; }
    public ImageFit Fit { get; init; }
    public string? ArtworkHandle { get; init; }
    public bool IsPublicMedia { get; init; }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.Image,
        ImageSource = Source.Length == 0 ? null : Source,
        ImageIsPublicMedia = IsPublicMedia,
        ArtworkHandle = ArtworkHandle,
        ImageFit = Fit,
        AccessibilityLabel = AccessibilityLabel,
        StyleClasses = StyleClasses,
    };
}

public sealed record IconElement : WidgetElement
{
    internal IconElement(string id, WidgetGlyph glyph, string accessibilityLabel)
        : this(id, WidgetIcon.Glyph(glyph), accessibilityLabel) { }

    internal IconElement(string id, WidgetIcon icon, string accessibilityLabel) : base(RequireId(id))
    {
        Glyph = WidgetIconMaterializer.Glyph(icon);
        PackageIcon = WidgetIconMaterializer.PackageIcon(icon);
        AccessibilityLabel = accessibilityLabel ?? throw new ArgumentNullException(nameof(accessibilityLabel));
    }

    public WidgetGlyph Glyph { get; init; }
    public WidgetPackageIcon? PackageIcon { get; init; }
    public string AccessibilityLabel { get; init; }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.Icon,
        Glyph = Glyph,
        PackageIcon = PackageIcon,
        AccessibilityLabel = AccessibilityLabel,
        StyleClasses = StyleClasses,
    };
}

/// <summary>
/// A non-interactive, host-rendered indeterminate activity indicator. It never
/// enters controller focus or emits actions. The host animates it only while
/// visible and presents an honest static indicator when reduced motion is on.
/// </summary>
public sealed record LoadingIndicatorElement : WidgetElement
{
    private LoadingIndicatorSize _size;

    internal LoadingIndicatorElement(
        string id,
        string accessibilityLabel,
        LoadingIndicatorSize size) : base(RequireId(id))
    {
        AccessibilityLabel = string.IsNullOrWhiteSpace(accessibilityLabel)
            ? throw new ArgumentException("A loading indicator requires an accessibility label.", nameof(accessibilityLabel))
            : accessibilityLabel;
        Size = size;
    }

    public string AccessibilityLabel { get; init; }
    public LoadingIndicatorSize Size
    {
        get => _size;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            _size = value;
            RequiredStyleClasses =
            [
                "loading-indicator",
                value switch
                {
                    LoadingIndicatorSize.Compact => "loading-indicator-compact",
                    LoadingIndicatorSize.Large => "loading-indicator-large",
                    _ => "loading-indicator-standard",
                },
            ];
        }
    }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.LoadingIndicator,
        AccessibilityLabel = AccessibilityLabel,
        IndicatorSize = Size,
        StyleClasses = StyleClasses,
    };
}
