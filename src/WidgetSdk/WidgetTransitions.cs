using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

public static class WidgetTransitionExtensions
{
    public static WidgetElement TransitionPage(this WidgetElement element, string groupId, string pageKey,
        WidgetNavigationOperation operation, WidgetTransitionMotion motion) =>
        new TransitionElement(element, new(groupId, pageKey, 0, WidgetTransitionKind.Page, operation) { Motion = motion });

    public static WidgetElement TransitionContent(this WidgetElement element, string groupId, string sectionKey,
        int sectionOrder, WidgetTransitionMotion? motion) =>
        new TransitionElement(element, new(groupId, sectionKey, sectionOrder) { Motion = motion });

    public static WidgetElement TransitionLayout(this WidgetElement element, string groupId, string sectionKey,
        int sectionOrder, WidgetTransitionMotion motion) =>
        new TransitionElement(element, new(groupId, sectionKey, sectionOrder, WidgetTransitionKind.Layout) { Motion = motion });

    public static WidgetElement TransitionSelection(this WidgetElement element, string groupId, string sectionKey,
        int sectionOrder, WidgetTransitionMotion motion) =>
        new TransitionElement(element, new(groupId, sectionKey, sectionOrder, WidgetTransitionKind.Selection) { Motion = motion });
    /// <summary>Animates navigation within a stable page region. Keep the destination key
    /// unchanged during loading and content updates. Back reverses forward motion; Replace
    /// uses a neutral transition. The host owns rendering, focus memory and reduced motion.</summary>
    public static WidgetElement TransitionPage(this WidgetElement element,
        string groupId, string pageKey, WidgetNavigationOperation operation)
    {
        if (!Enum.IsDefined(operation)) throw new ArgumentOutOfRangeException(nameof(operation));
        return new TransitionElement(element, new(groupId, pageKey, 0, WidgetTransitionKind.Page, operation));
    }

    /// <summary>
    /// Slides between sections inside this element's clipped bounds. Keep the
    /// element ID and group ID stable; change the section key only on navigation.
    /// The host owns timing, interrupted transitions and reduced-motion behavior.
    /// </summary>
    public static WidgetElement TransitionContent(this WidgetElement element,
        string groupId, string sectionKey, int sectionOrder) =>
        new TransitionElement(element, new(groupId, sectionKey, sectionOrder));

    /// <summary>
    /// Animates this element's position after a section change, synchronized with
    /// content in the same group. It does not animate scrolling or ordinary updates.
    /// </summary>
    public static WidgetElement TransitionLayout(this WidgetElement element,
        string groupId, string sectionKey, int sectionOrder) =>
        new TransitionElement(element, new(groupId, sectionKey, sectionOrder, WidgetTransitionKind.Layout));

    /// <summary>Moves a selected control's surface behind stationary labels in a custom tab row.</summary>
    public static WidgetElement TransitionSelection(this WidgetElement element,
        string groupId, string sectionKey, int sectionOrder) =>
        new TransitionElement(element, new(groupId, sectionKey, sectionOrder, WidgetTransitionKind.Selection));

    private sealed record TransitionElement : WidgetElement
    {
        private readonly WidgetElement _child;
        private readonly WidgetTransition _transition;

        internal TransitionElement(WidgetElement child, WidgetTransition transition)
            : base((child ?? throw new ArgumentNullException(nameof(child))).Id)
        {
            StableIdentifier.Validate(transition.GroupId, nameof(transition.GroupId));
            StableIdentifier.Validate(transition.Key, nameof(transition.Key));
            if (transition.Kind == WidgetTransitionKind.Page && (transition.Navigation == null || !Enum.IsDefined(transition.Navigation.Value)) ||
                transition.Motion is { } named && (!named.IsWellFormed() || named.ReverseOnBack && transition.Kind != WidgetTransitionKind.Page ||
                named.Outgoing != null && transition.Kind is WidgetTransitionKind.Layout or WidgetTransitionKind.Selection))
                throw new ArgumentException("Invalid transition motion.", nameof(transition));
            if (transition.Order is < -ProtocolConstants.MaximumWidgetTransitionOrder or > ProtocolConstants.MaximumWidgetTransitionOrder)
                throw new ArgumentOutOfRangeException(nameof(transition.Order));
            _child = child;
            _transition = transition;
            RequiredStyleClasses = child.RequiredStyleClasses;
            AuthorStyleClasses = child.AuthorStyleClasses;
        }

        internal override ViewNode ToProtocolNode() => _child.ToProtocolNode() with
        {
            Transition = _transition,
            StyleClasses = StyleClasses,
        };
    }
}
