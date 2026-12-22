using Microsoft.UI.Xaml.Controls;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    internal WidgetIndexedCollectionView? PlayerRowsForValidation(string id) =>
        bindings.TryGetValue(id, out var binding) && binding.Identity.Scope == activeScope
            ? binding.Element as WidgetIndexedCollectionView : null;
    internal bool HasCoverForValidation => bindings.Values.Any(b => b.Element is WidgetArtworkView {Source:not null});
    internal object? ArtworkForValidation(string id) =>
        bindings.GetValueOrDefault(id)?.Element is WidgetArtworkView view ? view.Source : null;
    internal bool ReadyActionForValidation(string id) =>
        bindings.TryGetValue(id, out var binding) && binding.Identity.Scope == activeScope && Eligible(binding);

    internal Microsoft.UI.Xaml.FrameworkElement? PlayerElementForValidation(string id) =>
        bindings.TryGetValue(id, out var binding) && binding.Identity.Scope == activeScope &&
        binding.Element is { IsLoaded: true, ActualWidth: > 0 } element ? element : null;

    internal Control? PlayerControlForValidation(string id) => PlayerElementForValidation(id) as Control;
}
