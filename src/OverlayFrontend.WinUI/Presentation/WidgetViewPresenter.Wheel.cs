using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    private void TrackWheel(PointerRoutedEventArgs args)
    {
        if (disposed || applying || presentationOnly || !presentationActive || !presentationInputEnabled ||
            presentation?.IsCurrent != true || HasTransientControl ||
            args.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control) ||
            args.OriginalSource is not DependencyObject origin) return;
        var scroll = origin as ScrollViewer ?? NearestScroll(origin);
        if (scroll is null || FindBinding(scroll) is not { } owner || owner.Identity.Scope != activeScope) return;
        var wheel = args.GetCurrentPoint(scroll).Properties;
        if (wheel.MouseWheelDelta == 0) return;
        CancelPassiveScrollFocus();
        CancelGroupEntry();
        CancelScrollReveal();
        if (scrollGesture is { } prior) prior.Animated = false;
        scrollGesture = null;
        directionalScroll = null;
        // Respect embedded viewers, sliders and nested editing surfaces.
        var viewport = owner.Element switch
        {
            WidgetIndexedCollectionView collection => collection.NativeViewport,
            WidgetFocusRevealGrid grid => grid.Viewport,
            ScrollViewer viewer => viewer,
            _ => null,
        };
        if (!ReferenceEquals(scroll, viewport)) return;
        if (!wheel.IsHorizontalMouseWheel && WidgetFocusRevealGrid.Containing(scroll) is { } sections &&
            FindBinding(sections) is { } section && section.Identity.Scope == activeScope &&
            sections.TryStepWheel(-Math.Sign(wheel.MouseWheelDelta), scroll))
        {
            scrollGesture = new(sections.Viewport, section, activeScope) { NativeWheel = true };
            return;
        }

        // WinUI owns the inner offset. Rejoin the same visible-item recovery
        // used by right-stick scrolling only when directional input resumes.
        if (owner.Element is WidgetIndexedCollectionView ||
            owner.Element is ScrollViewer && declarations[owner.Identity.Id].Node.DirectionalAnchor is not null)
            scrollGesture = new(scroll, owner, activeScope) { NativeWheel = true };
    }
}
