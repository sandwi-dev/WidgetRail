using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    private void DirectionalKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Handled || presentationOnly || XamlRoot is null || Input.GamepadKeyBoundary.Owns(this, args) || HasTransientControl ||
            FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or RichEditBox ||
            FocusedBrowser?.Surface?.HasNativeKeyboardFocus == true) return;
        var collection = FindIndexedCollection();
        if (collection?.HandleSelectionKey(args) == true) return;
        if (collection?.HandleEndpointKey(args) == true) { args.Handled = true; return; }
        if (HandleReadingGroupKey(args)) return;
        var direction = args.Key switch
        {
            Windows.System.VirtualKey.Up => FocusNavigationDirection.Up, Windows.System.VirtualKey.Down => FocusNavigationDirection.Down,
            Windows.System.VirtualKey.Left => FocusNavigationDirection.Left, Windows.System.VirtualKey.Right => FocusNavigationDirection.Right,
            _ => FocusNavigationDirection.None,
        };
        if (direction == FocusNavigationDirection.None) return;
        // Always consume arrow travel, including a fresh press at the first or
        // last control. Letting WinUI continue outside the widget here would
        // accidentally focus the rail. This matches the controller policy.
        args.Handled = true;
        if (!MoveKeyboardSlider(direction)) MoveFocus(direction, args.KeyStatus.WasKeyDown);
    }

    // Controller engagement is not a keyboard requirement. Preserve native
    // left/right slider behavior, including sliders inside a preview portal.
    private bool MoveKeyboardSlider(FocusNavigationDirection direction)
    {
        if (previewEntered && previewSurface?.Fragment is { } preview)
            return preview.MoveKeyboardSlider(direction);
        if (!presentationActive || !presentationInputEnabled || applying || disposed || presentationOnly ||
            direction is not (FocusNavigationDirection.Left or FocusNavigationDirection.Right) ||
            FocusedBinding() is not { Element: Slider slider } binding || !Navigable(binding)) return false;
        if (declarations[binding.Identity.Id].Node.IsBusy != true) StepSlider(binding, slider, direction);
        return true;
    }

    private FocusNavigationDirection routingDirection;
    private bool MoveDirectionalFocus(FocusNavigationDirection direction, bool isRepeat)
    {
        routingDirection = direction;
        try { return RouteDirectionalFocus(direction, isRepeat); }
        finally { routingDirection = FocusNavigationDirection.None; }
    }

    private bool RouteDirectionalFocus(FocusNavigationDirection direction, bool isRepeat)
    {
        CancelScrollReveal();
        var media = FocusedMediaPlayer;
        // Horizontal neighbors are exits only at the ends of the inline strip.
        // Controls, fullscreen and galleries without authored exits keep native navigation.
        var thumbnail = media?.FocusedInlineThumbnail;
        var mediaExit = media is not null && thumbnail is not null && FocusedBinding() is { } mediaOrigin &&
            declarations[mediaOrigin.Identity.Id].Node.Focus is { } exits && direction switch
            {
                FocusNavigationDirection.Down => exits.Down is not null,
                FocusNavigationDirection.Left => exits.Left is not null && media.AtThumbnailEdge(thumbnail, direction),
                FocusNavigationDirection.Right => exits.Right is not null && media.AtThumbnailEdge(thumbnail, direction),
                _ => false,
            };
        if (!mediaExit && media?.MoveFocus(direction, isRepeat) == true) return true;
        if (FocusedBinding() is not { } origin || !NavigationTarget(origin) ||
            presentation?.IsCurrent != true) return true; // No current geometry is not a root exit.
        if (ReverseDirectionalScroll(origin, direction, isRepeat)) return true;
        var scrollOwners = DirectionalScrollOwners(origin, direction).ToArray();
        var indexed = FindIndexedCollection();
        var rowNeighbors = indexed?.FocusedRowNavigation;
        var neighbors = declarations[origin.Identity.Id].Node.Focus;
        var rowExplicitId = direction switch
        {
            FocusNavigationDirection.Up => rowNeighbors?.Up, FocusNavigationDirection.Down => rowNeighbors?.Down,
            FocusNavigationDirection.Left => rowNeighbors?.Left, FocusNavigationDirection.Right => rowNeighbors?.Right, _ => null,
        };
        // Collection-level neighbors are boundary exits. Let its native indexed
        // navigation move between rows (including delayed ranges) first. A row's
        // own authored neighbor retains its existing explicit priority.
        if (rowExplicitId is null && indexed?.MoveFocus(direction) == true) return true;
        var explicitId = rowExplicitId ?? (direction switch
        {
            FocusNavigationDirection.Up => neighbors?.Up, FocusNavigationDirection.Down => neighbors?.Down,
            FocusNavigationDirection.Left => neighbors?.Left, FocusNavigationDirection.Right => neighbors?.Right, _ => null,
        });
        Binding? deferredExit = null;
        if (explicitId is not null && bindings.TryGetValue(explicitId, out var authored) && !ReferenceEquals(authored, origin))
        {
            // A tab can already name the incoming list before its first Loaded
            // event. Indexed entry retains one intent until layout and data are
            // ready. Never infer a geometric target or skip viewport boundaries.
            if (!isRepeat && indexed is null && scrollOwners.Length == 0 &&
                authored.Element is WidgetIndexedCollectionView { IsLoaded: false } &&
                activeTransition?.ReplacedIds.Contains(explicitId) == true && Navigable(authored) &&
                declarations[explicitId].Node.IndexedDirectionalEntry != IndexedDirectionalEntryMode.VisibleEdge &&
                ReferenceEquals(ViewportEntryTarget(authored, origin), authored) &&
                FocusBinding(authored, direction, origin.Element)) return true;
            var target = NavigationTarget(authored) ? authored : GroupTarget(authored);
            if(target is not null)target=ViewportEntryTarget(target,origin);
            if(target is null&&!NavigationTarget(authored))target=bindings.Values.FirstOrDefault(candidate=>
                IsDescendant(candidate.Identity.Id,authored.Identity.Id)&&NavigationTarget(candidate)&&VisibleNavigationTarget(candidate));
            if (target is not null && NavigationTarget(target))
            {
                // Cross-container links are exits. Reveal remaining content first;
                // links within the current container keep their authored priority.
                if (scrollOwners.Any(pair => !IsDescendant(target.Identity.Id, pair.Owner.Identity.Id) &&
                    (HasScrollRoom(pair.Viewport, direction) || directionalScroll is { } gesture &&
                        ReferenceEquals(gesture.Viewport, pair.Viewport) && gesture.Direction == direction))) deferredExit = target;
                else { Commit(target); return true; }
            }
        }
        if (rowExplicitId is not null && indexed?.MoveFocus(direction) == true) return true;
        FrameworkElement? exitedViewport = null;
        string? exitedScrollOwner = null;
        if (indexed is not null)
            foreach (var (owner, viewport) in scrollOwners.Where(pair => ReferenceEquals(pair.Owner, origin)))
            {
                var wasScrolling = ReferenceEquals(directionalScroll?.Viewport, viewport);
                if (TryDirectionalScroll(owner, viewport, origin, direction, isRepeat)) return true;
                if (wasScrolling) { exitedViewport = viewport; exitedScrollOwner = owner.Identity.Id; }
            }

        // The player centre can be well above the strip. Rank Down from the
        // focused thumbnail so buttons beside the image aren't mistaken for content below.
        var nativeOrigin = indexed?.FocusedNavigationElement ??
            (direction == FocusNavigationDirection.Down ? thumbnail : null) ?? origin.Element;
        if (NavigationBounds(nativeOrigin) is not { } originBounds) return true;
        if (exitedViewport is not null && NavigationBounds(exitedViewport) is { } exitedBounds)
            originBounds = ExitBounds(exitedBounds);
        var policyDirection = direction switch
        {
            FocusNavigationDirection.Up => FocusDirection.Up, FocusNavigationDirection.Down => FocusDirection.Down,
            FocusNavigationDirection.Left => FocusDirection.Left, FocusNavigationDirection.Right => FocusDirection.Right,
            _ => (FocusDirection?)null,
        };
        if (policyDirection is null) return false;
        var candidates = new Dictionary<string, (Binding Target, FocusRectangle Bounds)>(StringComparer.Ordinal);
        foreach (var candidate in bindings.Values)
        {
            if (ReferenceEquals(candidate, origin) || !NavigationTarget(candidate) ||
                !(VisibleNavigationTarget(candidate)||SameScrollControlNavigation(origin,candidate))) continue;
            // Scrolling may reveal the viewport as a fallback focus stop, but
            // an ongoing directional gesture keeps its existing child anchor.
            if(candidate.Element is ScrollViewer&&IsDescendant(origin.Identity.Id,candidate.Identity.Id))continue;
            var owner = candidate;
            // Enter an external remembered group as one region, then resolve its
            // current child. Internal moves still compare individual controls.
            for (var ancestor = declarations[candidate.Identity.Id]; ancestor is not null;
                 ancestor = ancestor.ParentId is { } parent ? declarations.GetValueOrDefault(parent) : null)
            {
                if (ancestor.Identity.Scope != activeScope) break;
                if (ancestor.Node.InitialChildFocusId is not null && !IsDescendant(origin.Identity.Id, ancestor.Node.Id))
                    owner = bindings[ancestor.Node.Id];
            }
            var target = ReferenceEquals(owner, candidate) ? candidate : GroupTarget(owner);
            if(target is not null)target=ViewportEntryTarget(target,origin);
            if(target is null&&!ReferenceEquals(owner,candidate)&&VisibleNavigationTarget(candidate))target=candidate;
            if (target is not null && NavigationTarget(target) && NavigationBounds(owner.Element) is { } bounds)
                candidates.TryAdd(owner.Identity.Id, (target, bounds));
        }
        // Match the original ownership order without retaining a parallel layout
        // tree: nearest native responsive Grid, then matching-axis Scroll, then scope.
        for (var ancestor = declarations[origin.Identity.Id]; ancestor is not null;
             ancestor = ancestor.ParentId is { } parent ? declarations.GetValueOrDefault(parent) : null)
        {
            if (ancestor.Identity.Scope != activeScope) break;
            var node = ancestor.Node;
            var horizontal = direction is FocusNavigationDirection.Left or FocusNavigationDirection.Right;
            if (!(node.Kind == ViewNodeKind.Grid && node.GridMinimumColumnWidth is not null) &&
                !(node.Kind == ViewNodeKind.Scroll && (node.ScrollAxis == ScrollAxis.Horizontal) == horizontal)) continue;
            if (Choose(ancestor.Node.Id) is { } target) { Commit(target); return true; }
            foreach (var (owner, viewport) in scrollOwners.Where(pair => pair.Owner.Identity.Id == node.Id))
            {
                var wasScrolling = ReferenceEquals(directionalScroll?.Viewport, viewport);
                if (TryDirectionalScroll(owner, viewport, origin, direction, isRepeat)) return true;
                // The retained control may now be far outside the viewport. At
                // this boundary rank outer targets from the container, otherwise
                // a fixed header can incorrectly appear below an offscreen anchor.
                if (wasScrolling && NavigationBounds(viewport) is { } boundary)
                {
                    originBounds = ExitBounds(boundary);
                    exitedScrollOwner = owner.Identity.Id;
                }
            }
        }
        if (deferredExit is not null) { Commit(deferredExit); return true; }
        if (Choose(null) is { } outside) { Commit(outside); return true; }
        if (AdjacentScrollPanelTarget(origin, originBounds, policyDirection.Value,
            candidates.Values.Select(candidate => candidate.Target)) is { } panelEntry)
        { Commit(panelEntry); return true; }
        return false;

        FocusRectangle ExitBounds(FocusRectangle viewport) => direction is FocusNavigationDirection.Up or FocusNavigationDirection.Down
            ? new(originBounds.X, viewport.Y, originBounds.Width, viewport.Height)
            : new(viewport.X, originBounds.Y, viewport.Width, originBounds.Height);

        Binding? Choose(string? owner)
        {
            var selected = DirectionalFocusPolicy.Choose(originBounds, policyDirection.Value, candidates
                .Where(pair => owner is null || IsDescendant(pair.Key, owner))
                // Once ranking from an exhausted viewport, only its exits are
                // eligible. Its own earlier controls can lie beyond the viewport
                // centre even though they are behind the actual focused control.
                .Where(pair => exitedScrollOwner is null || !IsDescendant(pair.Value.Target.Identity.Id, exitedScrollOwner))
                .Select(pair => new FocusCandidate(pair.Key, pair.Value.Bounds)));
            return selected is null ? null : candidates[selected].Target;
        }
        void Commit(Binding target)
        {
            if (!bindings.TryGetValue(target.Identity.Id, out var current) || !ReferenceEquals(current, target) ||
                !NavigationTarget(target)) return;
            indexed?.CancelHostNavigation();
            directionalScroll = null;
            var focusOrigin = indexed?.FocusedNavigationElement ?? origin.Element;
            foreach (var (owner, viewport) in scrollOwners)
            {
                if (!IsDescendant(target.Identity.Id, owner.Identity.Id)) continue;
                // The nearest same-axis viewport owns this move. Its preferred offset
                // applies only to navigation between descendants, never pointer or entry.
                if (declarations[owner.Identity.Id].Node is { Kind: ViewNodeKind.Scroll, DirectionalAnchor: { } anchor })
                {
                    FocusAnchoredTarget(viewport, target, anchor, direction, focusOrigin);
                    return;
                }
                break;
            }
            if (!FocusBinding(target, direction, focusOrigin)) return;
            RevealDirectionalTarget(target, direction);
        }
    }

    private void RevealDirectionalTarget(Binding target, FocusNavigationDirection direction)
    {
        // A compact responsive row (including a SettingsField) has one outer
        // border. Keep the native control focused, but reveal the entire row,
        // including its caption when narrow layouts stack the columns.
        if (!Horizontal(direction) && target.Element is Control and not WidgetIndexedCollectionView &&
            declarations.TryGetValue(target.Identity.Id, out var node))
        {
            FrameworkElement? row = null;
            while (node.ParentId is { } parent && declarations.TryGetValue(parent, out node) &&
                node.Identity.Scope == activeScope)
            {
                var element = bindings[parent].Element;
                if (element is ScrollViewer viewport)
                {
                    if (row is null || !viewport.IsLoaded || viewport.VerticalScrollMode == ScrollMode.Disabled ||
                        node.Node.DirectionalAnchor is not null) break;
                    var extent = WidgetScrollViewport.ContentBounds(viewport).Height;
                    if (row.ActualHeight <= 0 || row.ActualHeight > extent) break;
                    var gap = Math.Min(6, (extent - row.ActualHeight) / 2);
                    row.StartBringIntoView(new BringIntoViewOptions
                    {
                        AnimationDesired = false,
                        TargetRect = new Windows.Foundation.Rect(0, -gap, row.ActualWidth, row.ActualHeight + 2 * gap)
                    });
                    return;
                }
                if (element is WidgetIndexedCollectionView or WidgetFocusRevealGrid) break;
                if (element is WidgetResponsiveGrid grid)
                {
                    if (node.Node.GridMaximumColumns is not { } columns || node.Node.Children.Count > columns) break;
                    row ??= grid;
                }
            }
        }
        target.Element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void FocusAnchoredTarget(ScrollViewer viewport, Binding target, DirectionalScrollAnchor anchor,
        FocusNavigationDirection direction, FrameworkElement? origin)
    {
        // A delayed native focus reveal must not fight the authored alignment.
        if (target.Element is Control control && control is not WidgetIndexedCollectionView)
        {
            CancelPassiveScrollFocus();
            passiveScrollFocus = new(viewport, control, RetirePassiveScrollFocus);
        }
        if (!FocusBinding(target, direction, origin)) { CancelPassiveScrollFocus(); return; }
        if (!AnchorScrollTarget(viewport, target.Element, anchor, Horizontal(direction)))
            target.Element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private bool AnchorScrollTarget(ScrollViewer viewport, FrameworkElement target, DirectionalScrollAnchor anchor, bool horizontal)
    {
        var bounds = target.TransformToVisual(viewport).TransformBounds(new(0, 0, target.ActualWidth, target.ActualHeight));
        var visible = WidgetScrollViewport.ContentBounds(viewport);
        var extent = horizontal ? visible.Width : visible.Height;
        var size = horizontal ? bounds.Width : bounds.Height;
        if (extent <= 0 || size <= 0) return false;
        var offset = horizontal ? viewport.HorizontalOffset : viewport.VerticalOffset;
        var leading = horizontal ? bounds.Left - visible.Left : bounds.Top - visible.Top;
        var destination = Math.Clamp(offset + leading - WidgetScrollViewport.AnchoredLeading(anchor, extent, size),
            0, horizontal ? viewport.ScrollableWidth : viewport.ScrollableHeight);
        return viewport.ChangeView(horizontal ? destination : null, horizontal ? null : destination, null,
            disableAnimation: Motion.WidgetMotionOptions.From(appearance, systemAnimationsEnabled).Reduced);
    }

    private bool NavigationTarget(Binding binding) => Navigable(binding) && binding.Element.IsLoaded &&
        binding.Element.XamlRoot == XamlRoot && (binding.Element is WidgetIndexedCollectionView ||
            binding.Element is Control { IsEnabled: true, IsTabStop: true });

    private FocusRectangle? NavigationBounds(FrameworkElement element)
    {
        if (element.XamlRoot != XamlRoot || Bounds(element) is not { } bounds) return null;
        var rect = new FocusRectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        return rect.IsUsable ? rect : null;
    }
}
