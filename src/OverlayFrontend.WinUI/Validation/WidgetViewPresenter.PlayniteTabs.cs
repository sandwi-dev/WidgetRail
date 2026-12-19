
namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    internal string TabTargetState(string id)
    {
        var b = bindings[id];
        return $"loaded={b.Element.IsLoaded} size={b.Element.ActualWidth}x{b.Element.ActualHeight} nav={Navigable(b)} target={NavigationTarget(b)} visible={VisibleNavigationTarget(b)} entering={activeTransition?.ReplacedIds.Contains(id)}";
    }
    internal WidgetIndexedCollectionView? MeasurementList(string id) =>
        bindings.GetValueOrDefault(id)?.Element as WidgetIndexedCollectionView;
}
