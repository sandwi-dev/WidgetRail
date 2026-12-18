using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>
/// Owns one package-authored pinned-layout identity and its current
/// widget-instance selection demand. The handle grants no host or window authority.
/// </summary>
public sealed class PinnedLayoutHandle
{
    private static readonly CancellationToken InactiveToken = new(canceled: true);
    private readonly object _gate = new();
    private CancellationToken _selectionToken = InactiveToken;
    private bool _isSelected;
    private bool _dockSelected;
    private WidgetPinCloseRequest? _selection;

    internal PinnedLayoutHandle(
        string id,
        string name,
        WidgetSurfaceHints surface,
        string? initialFocusId,
        string? activeInputScopeId,
        PinnedInteractionMode interaction)
    {
        Id = id;
        Name = name;
        Surface = surface;
        InitialFocusId = initialFocusId;
        ActiveInputScopeId = activeInputScopeId;
        Interaction = interaction;
    }

    /// <summary>The stable package-authored layout identifier.</summary>
    public string Id { get; }

    /// <summary>The stable visible layout name.</summary>
    public string Name { get; }

    /// <summary>The immutable bounded surface hints registered for this layout.</summary>
    public WidgetSurfaceHints Surface { get; }
    /// <summary>The registered content interaction policy. Host placement remains available for passive pins.</summary>
    public PinnedInteractionMode Interaction { get; }

    /// <summary>The stable initial focus identity, when the layout has one.</summary>
    public string? InitialFocusId { get; }

    /// <summary>The stable input-scope identity, when the layout has one.</summary>
    public string? ActiveInputScopeId { get; }

    /// <summary>Whether this layout is the current effective package selection.</summary>
    public bool IsSelected
    {
        get { lock (_gate) return _isSelected; }
    }

    /// <summary>
    /// Canceled when this selection is revoked, replaced, or the widget is destroyed.
    /// A later selection receives a distinct token.
    /// </summary>
    public CancellationToken SelectionCancellationToken
    {
        get { lock (_gate) return _selectionToken; }
    }

    /// <summary>
    /// Presents this handle's current immutable root with its registered metadata.
    /// Call this from <see cref="Widget.Render"/> and include the result in
    /// <see cref="WidgetView.PinnedLayouts"/>.
    /// </summary>
    public PinnedPresentationLayout Present(WidgetElement? root) =>
        WidgetView.PinnedLayout(
            Id, Name, Surface, Interaction, root, InitialFocusId, ActiveInputScopeId);

    /// <summary>
    /// Presents this handle's current immutable root with a focus target chosen
    /// for this exact presentation. Stable identity, name, surface, and input
    /// scope remain those registered by the handle.
    /// </summary>
    public PinnedPresentationLayout Present(
        WidgetElement? root,
        string? initialFocusId) =>
        WidgetView.PinnedLayout(
            Id, Name, Surface, Interaction, root, initialFocusId, ActiveInputScopeId);

    /// <summary>The current close target, or null when this host has supplied no selection identity.</summary>
    public WidgetPinCloseRequest? Selection { get { lock (_gate) return _selection; } }

    /// <summary>Publish only the requested body. Both variants use this layout's
    /// selection lifetime and interaction policy. The dock measures its own height.</summary>
    public PinnedPresentationLayout PresentWithDock(Func<WidgetElement> pinnedBody,
        Func<WidgetElement> dockBody, DockPresentation dock, string? initialFocusId = null)
    {
        ArgumentNullException.ThrowIfNull(pinnedBody);
        ArgumentNullException.ThrowIfNull(dockBody);
        ArgumentNullException.ThrowIfNull(dock);
        bool active;
        lock (_gate) active = _dockSelected;
        var body = active ? dockBody() : pinnedBody();
        return Present(body, initialFocusId ?? InitialFocusId) with { Dock = dock with { Active = active } };
    }

    internal void SetSelection(bool selected, CancellationToken token,string? selectionId=null, bool dock=false)
    {
        lock (_gate)
        {
            _isSelected = selected;
            _dockSelected = selected && dock;
            _selection = selected && selectionId is not null ? new(Id,selectionId) : null;
            _selectionToken = selected ? token : InactiveToken;
        }
    }
}
