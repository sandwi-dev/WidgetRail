using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>
/// One safe leading visual for a rich tile. A tile can use either a closed
/// semantic glyph, one absolute credential-free HTTPS image, one bounded
/// inline PNG, or one host-resolved opaque artwork handle; it cannot combine
/// visual sources.
/// </summary>
public sealed class TileArtwork
{
    private TileArtwork(
        WidgetGlyph? glyph,
        string? imageSource,
        WidgetArtworkHandle? artworkHandle,
        ImageFit imageFit,
        string accessibilityLabel,
        WidgetIcon? packageIcon = null)
    {
        Glyph = glyph;
        ImageSource = imageSource;
        ArtworkHandle = artworkHandle;
        ImageFit = imageFit;
        AccessibilityLabel = ValidateLabel(accessibilityLabel, nameof(accessibilityLabel));
        PackageIcon = packageIcon;
    }

    internal WidgetGlyph? Glyph { get; }
    internal string? ImageSource { get; }
    internal WidgetArtworkHandle? ArtworkHandle { get; }
    internal ImageFit ImageFit { get; }
    internal string AccessibilityLabel { get; }
    internal WidgetIcon? PackageIcon { get; }

    public static TileArtwork FromGlyph(WidgetGlyph glyph, string accessibilityLabel)
    {
        if (!Enum.IsDefined(glyph)) throw new ArgumentOutOfRangeException(nameof(glyph));
        return new TileArtwork(glyph, null, null, ImageFit.Contain, accessibilityLabel);
    }

    public static TileArtwork FromPackageSvg(
        string assetId,
        WidgetPackageIconColorMode colorMode,
        WidgetGlyph fallbackGlyph,
        string accessibilityLabel)
    {
        var icon = WidgetIcon.PackageSvg(assetId, colorMode, fallbackGlyph);
        return new TileArtwork(
            fallbackGlyph, null, null, ImageFit.Contain, accessibilityLabel, icon);
    }

    public static TileArtwork FromHttps(
        string source,
        string accessibilityLabel,
        ImageFit fit = ImageFit.Cover)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (!Enum.IsDefined(fit)) throw new ArgumentOutOfRangeException(nameof(fit));
        if (source.Length > ProtocolConstants.MaximumStringLength ||
            !Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException(
                "Tile artwork must be an absolute HTTPS URL without embedded credentials.",
                nameof(source));
        return new TileArtwork(null, source, null, fit, accessibilityLabel);
    }

    public static TileArtwork FromInlinePng(
        string pngBase64,
        string accessibilityLabel,
        ImageFit fit = ImageFit.Cover)
    {
        if (!Enum.IsDefined(fit)) throw new ArgumentOutOfRangeException(nameof(fit));
        return new TileArtwork(
            null,
            UI.CanonicalInlinePngSource(pngBase64, nameof(pngBase64)),
            null,
            fit,
            accessibilityLabel);
    }

    public static TileArtwork FromHandle(
        WidgetArtworkHandle handle,
        string accessibilityLabel,
        ImageFit fit = ImageFit.Cover)
    {
        if (!Enum.IsDefined(fit)) throw new ArgumentOutOfRangeException(nameof(fit));
        return new TileArtwork(null, null, handle, fit, accessibilityLabel);
    }

    private static string ValidateLabel(string? value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length > ProtocolConstants.MaximumStringLength)
            throw new ArgumentException(
                $"Artwork accessibility text may not exceed {ProtocolConstants.MaximumStringLength} characters.",
                parameterName);
        return value;
    }
}

/// <summary>
/// A rich content container that is itself the only focus, pointer, pressed,
/// and action target. Descendants are strictly presentational, preventing the
/// split focus geometry produced by a card containing a separate small button.
/// </summary>
public sealed record ActionSurfaceElement : WidgetElement
{
    internal ActionSurfaceElement(
        string id,
        string? actionId,
        string accessibilityLabel,
        ActionSurfaceOrientation orientation,
        IReadOnlyList<WidgetElement> children, bool readingGroup = false) : base(RequireId(id))
    {
        StableIdentifier.Validate(id, nameof(id));
        if (actionId is not null) StableIdentifier.Validate(actionId, nameof(actionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(accessibilityLabel);
        if (accessibilityLabel.Length > ProtocolConstants.MaximumStringLength)
            throw new ArgumentException(
                $"Accessibility text may not exceed {ProtocolConstants.MaximumStringLength} characters.",
                nameof(accessibilityLabel));
        if (!Enum.IsDefined(orientation))
            throw new ArgumentOutOfRangeException(nameof(orientation));
        ArgumentNullException.ThrowIfNull(children);
        if (children.Count is < 1 or > ProtocolConstants.MaximumActionSurfaceDirectChildren)
            throw new ArgumentException(
                $"An action surface requires 1-{ProtocolConstants.MaximumActionSurfaceDirectChildren} direct children.",
                nameof(children));
        if (children.Any(child => child is null))
            throw new ArgumentException("Action-surface children cannot contain null values.", nameof(children));
        var contentBudget = new ActionSurfaceContentBudget();
        foreach (var child in children)
            ValidatePresentationalNode(
                child.ToProtocolNode(), nameof(children), 1, null, ref contentBudget, readingGroup, readingGroup);
        if (readingGroup && (actionId is not null || contentBudget.InlineActions > ProtocolConstants.MaximumReadingGroupActions))
            throw new ArgumentException("A reading group has no primary action and contains at most 32 inline actions.", nameof(children));
        if (readingGroup && contentBudget.SavedPreviews > 1)
            throw new ArgumentException("A reading group can expand one saved capture at a time.", nameof(children));

        ActionId = actionId;
        IsReadingGroup = readingGroup;
        AccessibilityLabel = accessibilityLabel;
        Orientation = orientation;
        Children = children.ToArray();
        RequiredStyleClasses = ["wrail-action-surface"];
    }

    public string? ActionId { get; init; }
    /// <summary>Whether this is an opt-in reading group with bounded inline actions.</summary>
    public bool IsReadingGroup { get; init; }
    public WidgetIntentRequest? Intent { get; init; }
    public string? SummaryProviderPackage { get; init; }
    /// <summary>Binds a host-routed intent to the surface's primary activation.</summary>
    public ActionSurfaceElement OpenIntent(WidgetIntentContract contract, System.Text.Json.JsonElement payload,
        WidgetIntentPresentation presentation = WidgetIntentPresentation.PreferExistingSurface) =>
        ActionId is null ? throw new InvalidOperationException("Reading surfaces cannot activate intents.") :
            this with { Intent = WidgetIntentRequest.Create(contract, payload, presentation) };
    public string AccessibilityLabel { get; init; }
    public ActionSurfaceOrientation Orientation { get; init; }
    public ActionSurfacePresentation? Presentation { get; init; }
    public string? FocusVisualTargetId { get; init; }
    /// <summary>Uses one presentational descendant's bounds for the shared focus outline without creating another input target.</summary>
    public ActionSurfaceElement FocusVisualTarget(string childId) => this with { FocusVisualTargetId = RequireId(childId) };
    public IReadOnlyList<WidgetElement> Children { get; init; }
    public bool? IsDisabled { get; init; }
    public bool? IsSelected { get; init; }
    public bool? IsBusy { get; init; }
    /// <inheritdoc cref="ButtonElement.FocusPersistenceId"/>
    public string? FocusPersistenceId { get; init; }
    public FocusNeighbors? FocusNeighbors { get; init; }
    public IReadOnlyList<ControllerShortcut> Shortcuts { get; init; } = [];
    public IReadOnlyList<WidgetContextAction> ContextActions { get; init; } = [];
    public ControllerButton? ContextMenuButton { get; init; }
    public bool NativeContextMenuOnly { get; init; }

    public ActionSurfaceElement ContextMenuShortcut(ControllerButton button)
    {
        if (button is not (ControllerButton.Menu or ControllerButton.X or ControllerButton.Y))
            throw new ArgumentOutOfRangeException(nameof(button));
        return this with { ContextMenuButton = button };
    }

    public ActionSurfaceElement FocusUp(string id) => this with
    {
        FocusNeighbors = (FocusNeighbors ?? new()) with { Up = RequireId(id) },
    };
    public ActionSurfaceElement FocusDown(string id) => this with
    {
        FocusNeighbors = (FocusNeighbors ?? new()) with { Down = RequireId(id) },
    };
    public ActionSurfaceElement FocusLeft(string id) => this with
    {
        FocusNeighbors = (FocusNeighbors ?? new()) with { Left = RequireId(id) },
    };
    public ActionSurfaceElement FocusRight(string id) => this with
    {
        FocusNeighbors = (FocusNeighbors ?? new()) with { Right = RequireId(id) },
    };
    public ActionSurfaceElement Disabled(bool disabled = true) => this with
    {
        IsDisabled = disabled ? true : null,
    };
    public ActionSurfaceElement Selected(bool selected = true) => this with
    {
        IsSelected = selected ? true : null,
    };
    public ActionSurfaceElement Busy(bool busy = true) => this with
    {
        IsBusy = busy ? true : null,
    };
    public ActionSurfaceElement PersistFocusAs(string id)
    {
        StableIdentifier.Validate(id, nameof(id));
        return this with { FocusPersistenceId = id };
    }
    public ActionSurfaceElement Shortcut(
        ControllerButton button,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        string? actionId = null,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts =
            [
                .. Shortcuts,
                new ControllerShortcut(button, actionId ?? ActionId ?? throw new ArgumentException("Reading-surface shortcuts require an explicit action.", nameof(actionId)), phase, repeatPolicy),
            ],
        };
    public ActionSurfaceElement Shortcut(
        ControllerButton button,
        string label,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        string? actionId = null,
        ControllerActionRepeatPolicy repeatPolicy = ControllerActionRepeatPolicy.None) => this with
        {
            Shortcuts =
            [
                .. Shortcuts,
                new ControllerShortcut(button, actionId ?? ActionId ?? throw new ArgumentException("Reading-surface shortcuts require an explicit action.", nameof(actionId)), phase, repeatPolicy, label),
            ],
        };
    /// <summary>Display the existing labeled press shortcut at the lower-left of the focused surface.</summary>
    public ActionSurfaceElement WithFocusBadge(ControllerButton button)
    {
        if (!Shortcuts.Any(shortcut => shortcut.Button == button && shortcut.Phase == ControllerEventPhase.Pressed && !string.IsNullOrWhiteSpace(shortcut.Label)))
            throw new ArgumentException("A focus badge needs a labeled press shortcut.", nameof(button));
        return this with { Shortcuts = Shortcuts.Select(shortcut => shortcut with
            { ShowOnFocus = shortcut.Button == button && shortcut.Phase == ControllerEventPhase.Pressed }).ToArray() };
    }

    public ActionSurfaceElement ContextAction(
        string actionId,
        string label,
        WidgetContextActionStyle style = WidgetContextActionStyle.Default,
        bool disabled = false,
        bool busy = false)
    {
        StableIdentifier.Validate(actionId, nameof(actionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (label.Length > ProtocolConstants.MaximumStringLength)
            throw new ArgumentException(
                $"Context-action labels may not exceed {ProtocolConstants.MaximumStringLength} characters.",
                nameof(label));
        if (!Enum.IsDefined(style))
            throw new ArgumentOutOfRangeException(nameof(style));
        if (ContextActions.Count >= ProtocolConstants.MaximumContextActionCount)
            throw new InvalidOperationException(
                $"An action surface may expose at most {ProtocolConstants.MaximumContextActionCount} context actions.");
        return this with
        {
            ContextActions =
            [
                .. ContextActions,
                new WidgetContextAction(actionId, label, style, disabled, busy),
            ],
        };
    }

    internal override ViewNode ToProtocolNode() => new()
    {
        Id = Id,
        Kind = ViewNodeKind.ActionSurface,
        LocalCommand = Command,
        AccessibilityLabel = AccessibilityLabel,
        ActionId = ActionId,
        Intent = Intent,
        SummaryProviderPackage = SummaryProviderPackage,
        ContextActions = ContextActions,
        ContextMenuButton = ContextMenuButton,
        NativeContextMenuOnly = NativeContextMenuOnly ? true : null,
        ActionSurfaceOrientation = Orientation,
        IsReadingGroup = IsReadingGroup,
        ActionSurfacePresentation = Presentation,
        FocusVisualTargetId = FocusVisualTargetId,
        IsDisabled = IsDisabled,
        IsSelected = IsSelected,
        IsBusy = IsBusy,
        FocusPersistenceId = FocusPersistenceId,
        Focus = FocusNeighbors,
        Shortcuts = Shortcuts,
        StyleClasses = StyleClasses,
        Children = Children.Select(child => child.ToProtocolNode()).ToArray(),
    };

    private static void ValidatePresentationalNode(
        ViewNode node,
        string parameterName,
        int relativeDepth,
        ViewNodeKind? parentKind,
        ref ActionSurfaceContentBudget contentBudget, bool inlineActions = false, bool readingContent = false)
    {
        contentBudget.Add(node, parentKind);
        if (readingContent && !ReadingGroupContentContract.IsContent(node))
            throw new ArgumentException("Reading-group content cannot contain nested scopes, services, previews, menus or interactive media.", parameterName);
        var maximumNodes = readingContent ? ProtocolConstants.MaximumReadingGroupDescendants : ProtocolConstants.MaximumActionSurfaceDescendants;
        if (contentBudget.LayoutNodes > maximumNodes)
            throw new ArgumentException(
                $"This surface may contain at most {maximumNodes} layout descendants.",
                parameterName);
        if (contentBudget.RichTextSpans > ProtocolConstants.MaximumActionSurfaceRichTextSpans)
            throw new ArgumentException(
                $"An action surface may contain at most {ProtocolConstants.MaximumActionSurfaceRichTextSpans} rich-text spans.",
                parameterName);
        if (relativeDepth > ProtocolConstants.MaximumActionSurfaceRelativeDepth)
            throw new ArgumentException(
                $"Action-surface content may be at most {ProtocolConstants.MaximumActionSurfaceRelativeDepth} levels deep relative to its surface.",
                parameterName);
        var inlineAction = inlineActions && ReadingGroupContentContract.IsInlineControl(node);
        if (!inlineAction && (node.Kind is ViewNodeKind.Button or ViewNodeKind.Slider or
            ViewNodeKind.ActionSurface ||
            node.Kind == ViewNodeKind.Scroll && !(inlineActions && relativeDepth == 1 && ReadingGroupContentContract.IsHorizontalViewport(node)) ||
            node.Kind == ViewNodeKind.MediaPlayer && (node.MediaPlayer?.Presentation == MediaPlayerPresentation.Inline ||
                readingContent && ReadingGroupContentContract.IsSavedPreview(node.MediaPlayer)) ||
            node.ActionId is not null || node.ValueChangedActionId is not null ||
            node.Focus is not null || node.InputScopeId is not null ||
            node.Shortcuts.Count != 0 || node.IsDisabled is not null ||
            node.IsSelected is not null || node.IsBusy is not null || node.IsReadingGroup))
            throw new ArgumentException(
                "Action-surface descendants must be presentational and cannot own focus, actions, scopes, scrolling, shortcuts, or interaction state.",
                parameterName);
        foreach (var child in node.Children)
            ValidatePresentationalNode(
                child, parameterName, ActionSurfaceContentBudget.ChildDepth(child, node, relativeDepth, inlineAction), node.Kind, ref contentBudget,
                inlineActions && !inlineAction, readingContent);
    }
}

public static partial class UI
{
    public const int MaximumTileTitleCharacters = 160;
    public const int MaximumTileMetadataCharacters = 512;
    public const int MaximumTileStateCharacters = 120;

    /// <summary>
    /// Creates one rich focus/action surface from presentational children.
    /// This is the low-level escape hatch for custom rich controls; nested
    /// buttons, sliders, action surfaces, scroll regions, and input scopes are
    /// rejected eagerly.
    /// </summary>
    public static ActionSurfaceElement ActionSurface(
        string action,
        string id,
        string accessibilityLabel,
        ActionSurfaceOrientation orientation,
        params WidgetElement[] children)
    {
        StableIdentifier.Validate(action, nameof(action));
        ArgumentNullException.ThrowIfNull(children);
        return new ActionSurfaceElement(
            id, action, accessibilityLabel, orientation, children.ToArray());
    }

    /// <summary>Creates a focusable rich reading surface with no primary activation or Select hint.</summary>
    public static ActionSurfaceElement ReadingSurface(string id, string accessibilityLabel,
        ActionSurfaceOrientation orientation, params WidgetElement[] children) =>
        new(id, null, accessibilityLabel, orientation, children);

    /// <summary>Creates a reading group whose bounded inline buttons are independently actionable. Requires protocol 132.</summary>
    public static ActionSurfaceElement ReadingGroup(string id, string accessibilityLabel,
        ActionSurfaceOrientation orientation, params WidgetElement[] children) =>
        new(id, null, accessibilityLabel, orientation, children, readingGroup: true);

    /// <summary>
    /// Creates a controller-first tile with separate title, subtitle, metadata,
    /// and visible state lines inside one full-tile focus target.
    /// </summary>
    public static ActionSurfaceElement Tile(
        string title,
        string stateLabel,
        string action,
        string id,
        string? subtitle = null,
        string? metadata = null,
        TileArtwork? artwork = null,
        string? accessibilityLabel = null,
        ActionSurfaceOrientation orientation = ActionSurfaceOrientation.Horizontal) =>
        BuildTile(
            title, stateLabel, action, id, subtitle, metadata,
            artwork, accessibilityLabel, orientation);

    /// <summary>
    /// Creates one fixed-aspect poster action surface. Optional bounded Cover
    /// artwork fills the complete surface behind a bottom scrim/content region;
    /// all generated descendants remain presentational and the complete poster
    /// remains the sole focus, pointer, pressed, action, and accessibility target.
    /// Outer geometry is owned by the authored grid and poster theme rather than
    /// the length of any visible copy.
    /// </summary>
    public static ActionSurfaceElement PosterTile(
        string title,
        string stateLabel,
        string action,
        string id,
        string? subtitle = null,
        string? metadata = null,
        TileArtwork? artwork = null,
        string? accessibilityLabel = null) =>
        BuildPosterTile(
            title, stateLabel, action, id, subtitle, metadata,
            artwork, accessibilityLabel);

    private static ActionSurfaceElement BuildTile(
        string title,
        string stateLabel,
        string action,
        string id,
        string? subtitle,
        string? metadata,
        TileArtwork? artwork,
        string? accessibilityLabel,
        ActionSurfaceOrientation orientation)
    {
        ValidateTileText(title, nameof(title), MaximumTileTitleCharacters);
        ValidateTileText(stateLabel, nameof(stateLabel), MaximumTileStateCharacters);
        ValidateOptionalTileText(subtitle, nameof(subtitle));
        ValidateOptionalTileText(metadata, nameof(metadata));
        StableIdentifier.Validate(id, nameof(id));
        foreach (var suffix in new[] { "artwork", "content", "title", "subtitle", "metadata", "state" })
            _ = StableIdentifier.Child(id, suffix);

        var copy = new List<WidgetElement>
        {
            new TextElement(StableIdentifier.Child(id, "title"), title, title)
            {
                RequiredStyleClasses = ["wrail-tile__title"],
            },
        };
        if (subtitle is not null)
            copy.Add(new TextElement(StableIdentifier.Child(id, "subtitle"), subtitle, subtitle)
            {
                RequiredStyleClasses = ["wrail-tile__subtitle"],
            });
        if (metadata is not null)
            copy.Add(new TextElement(StableIdentifier.Child(id, "metadata"), metadata, metadata)
            {
                RequiredStyleClasses = ["wrail-tile__metadata"],
            });
        copy.Add(new TextElement(
            StableIdentifier.Child(id, "state"), stateLabel, $"State: {stateLabel}")
        {
            RequiredStyleClasses = ["wrail-tile__state"],
        });

        var children = new List<WidgetElement>();
        if (artwork is not null)
        {
            WidgetElement leading = BuildTileArtworkElement(id, artwork);
            children.Add(leading with
            {
                RequiredStyleClasses = ["wrail-tile__artwork"],
            });
        }
        children.Add(new StackElement(StableIdentifier.Child(id, "content"), copy)
        {
            RequiredStyleClasses = ["wrail-tile__content"],
        });

        var spoken = accessibilityLabel ?? string.Join(", ",
            new[] { title, subtitle, metadata, stateLabel }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        ValidateTileText(spoken, nameof(accessibilityLabel), ProtocolConstants.MaximumStringLength);
        return new ActionSurfaceElement(id, action, spoken, orientation, children)
        {
            RequiredStyleClasses = ["wrail-action-surface", "wrail-tile"],
        };
    }

    private static ActionSurfaceElement BuildPosterTile(
        string title,
        string stateLabel,
        string action,
        string id,
        string? subtitle,
        string? metadata,
        TileArtwork? artwork,
        string? accessibilityLabel)
    {
        ValidateTileText(title, nameof(title), MaximumTileTitleCharacters);
        ValidateTileText(stateLabel, nameof(stateLabel), MaximumTileStateCharacters);
        ValidateOptionalTileText(subtitle, nameof(subtitle));
        ValidateOptionalTileText(metadata, nameof(metadata));
        StableIdentifier.Validate(id, nameof(id));
        foreach (var suffix in new[]
                 {
                     "artwork", "scrim", "content", "title", "subtitle",
                     "details", "metadata", "state",
                 })
            _ = StableIdentifier.Child(id, suffix);

        if (artwork is { Glyph: not null })
            throw new ArgumentException(
                "Poster artwork must be an HTTPS, inline PNG, or trusted encoded artwork image.",
                nameof(artwork));
        if (artwork is not null && artwork.ImageFit != ImageFit.Cover)
            throw new ArgumentException("Poster artwork must use Cover fit.", nameof(artwork));

        var copy = new List<WidgetElement>();
        if (subtitle is not null)
            copy.Add(new TextElement(
                StableIdentifier.Child(id, "subtitle"), subtitle, subtitle)
            {
                RequiredStyleClasses = ["wrail-poster-tile__subtitle"],
            });
        copy.Add(new TextElement(StableIdentifier.Child(id, "title"), title, title)
        {
            RequiredStyleClasses = ["wrail-poster-tile__title"],
        });

        var details = new List<WidgetElement>();
        if (metadata is not null)
            details.Add(new TextElement(
                StableIdentifier.Child(id, "metadata"), metadata, metadata)
            {
                RequiredStyleClasses = ["wrail-poster-tile__metadata"],
            });
        details.Add(new TextElement(
            StableIdentifier.Child(id, "state"), stateLabel, $"State: {stateLabel}")
        {
            RequiredStyleClasses = ["wrail-poster-tile__state"],
        });
        copy.Add(new RowElement(StableIdentifier.Child(id, "details"), details)
        {
            RequiredStyleClasses = ["wrail-poster-tile__details"],
        });

        var content = new StackElement(StableIdentifier.Child(id, "content"), copy)
        {
            RequiredStyleClasses = ["wrail-poster-tile__content"],
        };
        var scrim = new StackElement(
            StableIdentifier.Child(id, "scrim"), [content])
        {
            RequiredStyleClasses = ["wrail-poster-tile__scrim"],
        };
        var children = new List<WidgetElement>();
        if (artwork is not null)
            children.Add(BuildTileArtworkElement(id, artwork) with
            {
                RequiredStyleClasses = ["wrail-poster-tile__artwork"],
            });
        children.Add(scrim);

        var spoken = accessibilityLabel ?? string.Join(", ",
            new[] { subtitle, title, metadata, stateLabel }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        ValidateTileText(spoken, nameof(accessibilityLabel), ProtocolConstants.MaximumStringLength);
        return new ActionSurfaceElement(
            id, action, spoken, ActionSurfaceOrientation.Vertical, children)
        {
            Presentation = ActionSurfacePresentation.Poster,
            RequiredStyleClasses = ["wrail-action-surface", "wrail-poster-tile"],
        };
    }

    private static WidgetElement BuildTileArtworkElement(string id, TileArtwork artwork) =>
        artwork.Glyph is { } glyph
            ? new IconElement(
                StableIdentifier.Child(id, "artwork"),
                artwork.PackageIcon ?? WidgetIcon.Glyph(glyph),
                artwork.AccessibilityLabel)
            : artwork.ArtworkHandle is { } handle
                ? UI.Artwork(
                    handle, StableIdentifier.Child(id, "artwork"),
                    artwork.AccessibilityLabel, artwork.ImageFit)
                : new ImageElement(
                    StableIdentifier.Child(id, "artwork"), artwork.ImageSource!,
                    artwork.AccessibilityLabel, artwork.ImageFit);

    private static void ValidateTileText(string? value, string parameterName, int maximumCharacters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length > maximumCharacters)
            throw new ArgumentException(
                $"Tile text may not exceed {maximumCharacters} characters.", parameterName);
    }

    private static void ValidateOptionalTileText(string? value, string parameterName)
    {
        if (value is null) return;
        ValidateTileText(value, parameterName, MaximumTileMetadataCharacters);
    }
}
