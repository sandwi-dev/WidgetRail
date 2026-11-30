using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>
/// One logical destination rendered as a compact tab and an expanded rail item.
/// <paramref name="Id"/> identifies the destination, not either presentation.
/// </summary>
public sealed record NavigationShellDestination(
    string Id,
    string Label,
    string ActionId,
    WidgetGlyph Glyph,
    string? AccessibilityLabel = null,
    bool IsDisabled = false)
{
    public WidgetIcon? Icon { get; init; }
    /// <summary>Draw an input-inert separator before this horizontal tab when another destination precedes it.</summary>
    public bool CompactSeparatorBefore { get; init; }
    /// <summary>Optional compact-tab neighbors; unspecified directions retain shell defaults.</summary>
    public FocusNeighbors? CompactFocus { get; init; }
    /// <summary>Optional expanded-rail neighbors; unspecified directions retain shell defaults.</summary>
    public FocusNeighbors? RailFocus { get; init; }
}

/// <summary>
/// Declares whether a navigation shell's content currently has a direct focus
/// entry target. The default value is <see cref="Unavailable"/>.
/// </summary>
public readonly struct NavigationShellContentEntry
{
    private readonly string? _focusId;

    private NavigationShellContentEntry(string focusId) => _focusId = focusId;

    /// <summary>Content has no direct focus entry target in this render.</summary>
    public static NavigationShellContentEntry Unavailable => default;

    /// <summary>Content has the specified direct focus entry target.</summary>
    public static NavigationShellContentEntry Available(string focusId)
    {
        StableIdentifier.Validate(focusId, nameof(focusId));
        return new NavigationShellContentEntry(focusId);
    }

    internal string? FocusId => _focusId;
}

/// <summary>
/// The two immutable layout parts of a navigation shell. Authors may place the
/// compact navigation in a custom header while keeping the shell-owned body
/// directly below it.
/// </summary>
public sealed record NavigationShellParts(
    WidgetElement CompactNavigation,
    WidgetElement Body)
{
    internal WidgetTransition? SectionTransition { get; init; }
    internal IReadOnlyDictionary<string, string> CompactFocusTargets { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Returns the compact control's focus ID without relying on generated ID formatting.</summary>
    public string CompactFocusId(string destinationId) =>
        CompactFocusTargets.TryGetValue(destinationId, out var id) ? id :
            throw new ArgumentException("Unknown navigation destination.", nameof(destinationId));

    /// <summary>Composes these parts into the standard themed navigation shell.</summary>
    public StackElement Compose()
    {
        var transition = SectionTransition ?? throw new InvalidOperationException(
            "Create navigation parts using UI.NavigationShellParts before composing them.");
        return new StackElement(transition.GroupId, [CompactNavigation, Body])
        {
            RequiredStyleClasses = ["wrail-navigation-shell"],
        };
    }

    /// <summary>
    /// Enables coordinated section and navigation motion. Existing overloads
    /// remain unchanged; custom arrangements can opt in without changing scopes.
    /// Use the shell ID as the group for separately placed content.
    /// </summary>
    public NavigationShellParts WithTransitions() => WithTransitions(null, null);

    public NavigationShellParts WithTransitions(WidgetTransitionMotion? contentMotion, WidgetTransitionMotion? indicatorMotion)
    {
        var transition = SectionTransition ?? throw new InvalidOperationException(
            "Create navigation parts using UI.NavigationShellParts before enabling transitions.");
        return this with
        {
            CompactNavigation = new AnimatedPart(CompactNavigation, transition, contentMotion, indicatorMotion),
            Body = new AnimatedPart(Body, transition, contentMotion, indicatorMotion),
        };
    }

    /// <summary>Coordinates a separately placed content region with this shell's selected destination.</summary>
    public WidgetElement TransitionContent(WidgetElement content, WidgetTransitionMotion? motion = null)
    {
        var selected = SectionTransition ?? throw new InvalidOperationException("Create the navigation shell before binding its content.");
        return content.TransitionContent(selected.GroupId, selected.Key, selected.Order, motion);
    }

    private sealed record AnimatedPart : WidgetElement
    {
        private WidgetElement Child { get; }
        private WidgetTransition Transition { get; }
        private WidgetTransition Selection { get; }
        internal AnimatedPart(WidgetElement child, WidgetTransition transition, WidgetTransitionMotion? contentMotion, WidgetTransitionMotion? indicatorMotion) : base(child.Id)
        {
            Child = child;
            Transition = transition with { Motion = contentMotion };
            Selection = transition with { Kind = WidgetTransitionKind.Selection, Motion = indicatorMotion };
            RequiredStyleClasses = child.RequiredStyleClasses;
            AuthorStyleClasses = child.AuthorStyleClasses;
        }
        internal override ViewNode ToProtocolNode() => Annotate(Child.ToProtocolNode()) with { StyleClasses = StyleClasses };

        private ViewNode Annotate(ViewNode node) => node with
        {
            Transition = node.StyleClasses.Contains("wrail-navigation-shell__content") ? Transition :
                node.StyleClasses.Contains("wrail-navigation-shell__compact-item") ||
                node.StyleClasses.Contains("wrail-navigation-shell__rail-item")
                    ? Selection : node.Transition,
            Children = node.Children.Select(Annotate).ToArray(),
        };
    }
}

public static partial class UI
{
    public const int MaximumNavigationShellDestinations = 8;

    /// <summary>
    /// Composes one controller-first destination set as compact horizontal tabs
    /// and an expanded vertical rail around one shared content subtree. The host
    /// selects the active presentation from logical-DIP surface dimensions.
    /// </summary>
    /// <param name="id">Stable ID for the complete shell.</param>
    /// <param name="selectedDestinationId">ID of the selected destination.</param>
    /// <param name="contentEntryFocusId">
    /// Stable focusable descendant used when navigating down from compact tabs
    /// or right from the expanded rail.
    /// </param>
    /// <param name="content">The single content subtree shared by both modes.</param>
    /// <param name="destinations">Two to eight stable destinations.</param>
    /// <param name="expandedPane">
    /// Optional persistent pane shown between the rail and content only in
    /// expanded mode. Its subtree is authored once.
    /// </param>
    /// <param name="expandedPaneEntryFocusId">
    /// Optional focusable descendant of <paramref name="expandedPane"/> used
    /// when navigating right from the rail. The content entry is the fallback.
    /// </param>
    public static StackElement NavigationShell(
        string id,
        string selectedDestinationId,
        string contentEntryFocusId,
        WidgetElement content,
        IReadOnlyList<NavigationShellDestination> destinations,
        WidgetElement? expandedPane = null,
        string? expandedPaneEntryFocusId = null) => NavigationShell(
            id,
            selectedDestinationId,
            contentEntryFocusId,
            content,
            destinations,
            expandedPane,
            expandedPaneEntryFocusId,
            compactLeadingAdornment: null,
            compactTrailingAdornment: null);

    /// <summary>
    /// Composes a navigation shell whose content entry may be unavailable in
    /// the current render, such as while the destination is loading.
    /// </summary>
    public static StackElement NavigationShell(
        string id,
        string selectedDestinationId,
        NavigationShellContentEntry contentEntry,
        WidgetElement content,
        IReadOnlyList<NavigationShellDestination> destinations,
        WidgetElement? expandedPane = null,
        string? expandedPaneEntryFocusId = null) => NavigationShell(
            id,
            selectedDestinationId,
            contentEntry,
            content,
            destinations,
            expandedPane,
            expandedPaneEntryFocusId,
            compactLeadingAdornment: null,
            compactTrailingAdornment: null);

    /// <summary>
    /// Composes the same navigation shell with optional input-inert adornments
    /// placed directly before and after the compact destination items. Expanded
    /// rail and body composition are unchanged.
    /// </summary>
    public static StackElement NavigationShell(
        string id,
        string selectedDestinationId,
        string contentEntryFocusId,
        WidgetElement content,
        IReadOnlyList<NavigationShellDestination> destinations,
        WidgetElement? expandedPane,
        string? expandedPaneEntryFocusId,
        WidgetElement? compactLeadingAdornment,
        WidgetElement? compactTrailingAdornment)
    {
        StableIdentifier.Validate(contentEntryFocusId, nameof(contentEntryFocusId));
        return NavigationShell(
            id,
            selectedDestinationId,
            NavigationShellContentEntry.Available(contentEntryFocusId),
            content,
            destinations,
            expandedPane,
            expandedPaneEntryFocusId,
            compactLeadingAdornment,
            compactTrailingAdornment);
    }

    /// <summary>
    /// Composes the same navigation shell with an explicitly available or
    /// unavailable content entry and optional input-inert adornments.
    /// </summary>
    public static StackElement NavigationShell(
        string id,
        string selectedDestinationId,
        NavigationShellContentEntry contentEntry,
        WidgetElement content,
        IReadOnlyList<NavigationShellDestination> destinations,
        WidgetElement? expandedPane,
        string? expandedPaneEntryFocusId,
        WidgetElement? compactLeadingAdornment,
        WidgetElement? compactTrailingAdornment)
    {
        var parts = NavigationShellParts(
            id,
            selectedDestinationId,
            contentEntry,
            content,
            destinations,
            expandedPane,
            expandedPaneEntryFocusId,
            compactLeadingAdornment,
            compactTrailingAdornment);
        return parts.Compose();
    }

    /// <summary>
    /// Builds the existing compact navigation and body as named immutable parts
    /// for layouts that provide their own outer header arrangement.
    /// </summary>
    public static NavigationShellParts NavigationShellParts(
        string id,
        string selectedDestinationId,
        string contentEntryFocusId,
        WidgetElement content,
        IReadOnlyList<NavigationShellDestination> destinations,
        WidgetElement? expandedPane = null,
        string? expandedPaneEntryFocusId = null,
        WidgetElement? compactLeadingAdornment = null,
        WidgetElement? compactTrailingAdornment = null)
    {
        StableIdentifier.Validate(contentEntryFocusId, nameof(contentEntryFocusId));
        return NavigationShellParts(
            id,
            selectedDestinationId,
            NavigationShellContentEntry.Available(contentEntryFocusId),
            content,
            destinations,
            expandedPane,
            expandedPaneEntryFocusId,
            compactLeadingAdornment,
            compactTrailingAdornment);
    }

    /// <summary>
    /// Builds named shell parts whose content entry may be unavailable in the
    /// current render.
    /// </summary>
    public static NavigationShellParts NavigationShellParts(
        string id,
        string selectedDestinationId,
        NavigationShellContentEntry contentEntry,
        WidgetElement content,
        IReadOnlyList<NavigationShellDestination> destinations,
        WidgetElement? expandedPane = null,
        string? expandedPaneEntryFocusId = null,
        WidgetElement? compactLeadingAdornment = null,
        WidgetElement? compactTrailingAdornment = null)
    {
        StableIdentifier.Validate(id, nameof(id));
        StableIdentifier.Validate(selectedDestinationId, nameof(selectedDestinationId));
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(destinations);
        if (destinations.Count is < 2 or > MaximumNavigationShellDestinations)
            throw new ArgumentOutOfRangeException(nameof(destinations),
                $"A navigation shell requires 2-{MaximumNavigationShellDestinations} destinations.");
        if (destinations.Any(destination => destination is null))
            throw new ArgumentException("Destinations cannot contain null values.",
                nameof(destinations));
        if (expandedPaneEntryFocusId is not null)
        {
            if (expandedPane is null)
                throw new ArgumentException(
                    "An expanded-pane focus target requires an expanded pane.",
                    nameof(expandedPaneEntryFocusId));
            StableIdentifier.Validate(expandedPaneEntryFocusId,
                nameof(expandedPaneEntryFocusId));
        }
        ValidateCompactAdornment(
            compactLeadingAdornment, nameof(compactLeadingAdornment));
        ValidateCompactAdornment(
            compactTrailingAdornment, nameof(compactTrailingAdornment));

        var destinationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var destination in destinations)
        {
            StableIdentifier.Validate(destination.Id, nameof(destinations));
            ArgumentException.ThrowIfNullOrWhiteSpace(destination.Label);
            StableIdentifier.Validate(destination.ActionId, nameof(destinations));
            if (!Enum.IsDefined(destination.Glyph))
                throw new ArgumentOutOfRangeException(nameof(destinations),
                    "A navigation destination uses an unsupported glyph.");
            if (destination.AccessibilityLabel is not null &&
                string.IsNullOrWhiteSpace(destination.AccessibilityLabel))
                throw new ArgumentException(
                    "A navigation accessibility label cannot be empty.",
                    nameof(destinations));
            if (!destinationIds.Add(destination.Id))
                throw new ArgumentException("Destination IDs must be unique.",
                    nameof(destinations));
        }
        if (!destinationIds.Contains(selectedDestinationId))
            throw new ArgumentException(
                "The selected destination ID must identify a destination.",
                nameof(selectedDestinationId));

        var ids = WidgetIds.Scope(id);
        var compactIds = destinations
            .Select(destination => ids.KeyedId("compact", destination.Id))
            .ToArray();
        var railIds = destinations
            .Select(destination => ids.KeyedId("rail", destination.Id))
            .ToArray();
        var focusPersistenceIds = destinations
            .Select(destination => ids.KeyedId("focus", destination.Id))
            .ToArray();
        if (compactIds.Concat(railIds).Distinct(StringComparer.Ordinal).Count() !=
            destinations.Count * 2)
            throw new InvalidOperationException(
                "Navigation destination IDs did not produce unique controls.");

        var compactButtons = new ButtonElement[destinations.Count];
        var railButtons = new ButtonElement[destinations.Count];
        var contentEntryFocusId = contentEntry.FocusId;
        var expandedEntry = expandedPaneEntryFocusId ?? contentEntryFocusId;
        for (var index = 0; index < destinations.Count; index++)
        {
            var destination = destinations[index];
            var selected = string.Equals(destination.Id, selectedDestinationId,
                StringComparison.Ordinal);
            var state = selected ? "Selected" : "Not selected";
            var accessibility = string.IsNullOrWhiteSpace(destination.AccessibilityLabel)
                ? destination.Label
                : destination.AccessibilityLabel;

            compactButtons[index] = new ButtonElement(
                compactIds[index], destination.Label, destination.ActionId)
            {
                AccessibilityLabel = $"{accessibility}, {state}",
                Glyph = destination.Icon?.FallbackGlyph ?? destination.Glyph,
                PackageIcon = destination.Icon is null
                    ? null
                    : WidgetIconMaterializer.PackageIcon(destination.Icon),
                IsSelected = selected ? true : null,
                IsDisabled = destination.IsDisabled ? true : null,
                FocusPersistenceId = focusPersistenceIds[index],
                FocusNeighbors = new FocusNeighbors(
                    Up: destination.CompactFocus?.Up,
                    Down: destination.CompactFocus?.Down ?? contentEntryFocusId,
                    Left: destination.CompactFocus?.Left ?? compactIds[(index - 1 + destinations.Count) % destinations.Count],
                    Right: destination.CompactFocus?.Right ?? compactIds[(index + 1) % destinations.Count]),
                RequiredStyleClasses =
                [
                    "wrail-navigation-shell__compact-item",
                    selected
                        ? "wrail-navigation-shell__item--selected"
                        : "wrail-navigation-shell__item--idle",
                ],
            };
            railButtons[index] = new ButtonElement(
                railIds[index], destination.Label, destination.ActionId)
            {
                AccessibilityLabel = $"{accessibility}, {state}",
                Glyph = destination.Icon?.FallbackGlyph ?? destination.Glyph,
                PackageIcon = destination.Icon is null
                    ? null
                    : WidgetIconMaterializer.PackageIcon(destination.Icon),
                IsSelected = selected ? true : null,
                IsDisabled = destination.IsDisabled ? true : null,
                FocusPersistenceId = focusPersistenceIds[index],
                FocusNeighbors = new FocusNeighbors(
                    Up: destination.RailFocus?.Up ?? railIds[(index - 1 + destinations.Count) % destinations.Count],
                    Down: destination.RailFocus?.Down ?? railIds[(index + 1) % destinations.Count],
                    Left: destination.RailFocus?.Left,
                    Right: destination.RailFocus?.Right ?? expandedEntry),
                RequiredStyleClasses =
                [
                    "wrail-navigation-shell__rail-item",
                    selected
                        ? "wrail-navigation-shell__item--selected"
                        : "wrail-navigation-shell__item--idle",
                ],
            };
        }

        var compactChildren = new List<WidgetElement>(destinations.Count + 2);
        if (compactLeadingAdornment is not null)
            compactChildren.Add(compactLeadingAdornment);
        var selectedOrder = destinations.ToList().FindIndex(destination => destination.Id == selectedDestinationId);
        for (var index = 0; index < compactButtons.Length; index++)
        {
            if (index > 0 && destinations[index].CompactSeparatorBefore)
                compactChildren.Add(UI.Spacer(ids.Id("separator-" + index)).Classes("wrail-navigation-shell__separator"));
            compactChildren.Add(compactButtons[index]);
        }
        if (compactTrailingAdornment is not null)
            compactChildren.Add(compactTrailingAdornment);

        var compact = new RowElement(ids.Id("compact"), compactChildren)
        {
            RequiredStyleClasses = ["wrail-navigation-shell__compact"],
        }.VisibleWhen(ResponsiveVisibility.CompactOnly);
        var rail = new StackElement(ids.Id("rail"), railButtons)
        {
            RequiredStyleClasses = ["wrail-navigation-shell__rail"],
        }.VisibleWhen(ResponsiveVisibility.ExpandedOnly);

        var bodyChildren = new List<WidgetElement> { rail };
        if (expandedPane is not null)
        {
            bodyChildren.Add(new StackElement(ids.Id("persistent"), [expandedPane])
            {
                RequiredStyleClasses = ["wrail-navigation-shell__persistent"],
            }.VisibleWhen(ResponsiveVisibility.ExpandedOnly));
        }
        bodyChildren.Add(new StackElement(ids.Id("content"), [content])
        {
            RequiredStyleClasses = ["wrail-navigation-shell__content"],
        });

        var body = new RowElement(ids.Id("body"), bodyChildren)
        {
            RequiredStyleClasses = ["wrail-navigation-shell__body"],
        };
        return new NavigationShellParts(compact, body)
        {
            SectionTransition = new(id, selectedDestinationId, selectedOrder),
            CompactFocusTargets = destinations.Select((destination, index) => (destination.Id, Focus: compactIds[index]))
                .ToDictionary(item => item.Id, item => item.Focus, StringComparer.Ordinal),
        };
    }

    private static void ValidateCompactAdornment(
        WidgetElement? adornment,
        string parameterName)
    {
        if (adornment is null) return;
        var pending = new Stack<ViewNode>();
        pending.Push(adornment.ToProtocolNode());
        while (pending.TryPop(out var node))
        {
            if (node.Kind is not (ViewNodeKind.Stack or ViewNodeKind.Row or
                ViewNodeKind.Text or ViewNodeKind.Progress or ViewNodeKind.Spacer or
                ViewNodeKind.Image or ViewNodeKind.Icon or ViewNodeKind.LoadingIndicator or ViewNodeKind.ControllerGlyph) ||
                node.ActionId is not null || node.ValueChangedActionId is not null ||
                node.ContextMenuButton is not null || (node.ContextActions?.Count ?? 0) != 0 ||
                (node.SelectOptions?.Count ?? 0) != 0 || node.IsCommandMenu is not null || node.Focus is not null ||
                node.FocusPersistenceId is not null || node.Transition is not null || node.InputScopeId is not null ||
                node.InitialChildFocusId is not null ||
                (node.Shortcuts?.Count ?? 0) != 0 || node.ScrollAxis is not null || node.ShowScrollbar is not null ||
                node.ScrollNearStartActionId is not null ||
                node.ScrollNearEndActionId is not null ||
                node.CollectionResetGeneration is not null || node.CollectionGeneration is not null || node.CollectionLoading is not null || node.CollectionNavigation is not null || node.CollectionStartIndex is not null || node.CollectionAnchorKey is not null ||
                node.CollectionItemKey is not null)
                throw new ArgumentException(
                    "Compact navigation adornments must be input-inert presentational content.",
                    parameterName);
            foreach (var child in node.Children)
                pending.Push(child);
        }
    }
}
