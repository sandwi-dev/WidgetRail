using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetBridge;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private (object Item, long Selection)? pendingTrayFocus;
    private long nativeTrayFocusSelection;
    private bool nativeTrayFocusTransferAllowed;

    private void RequestTrayFocus(object item)
    {
        if (FocusRadialWidget(item)) { ClearTrayFocus(); return; }
        if (item is BridgeWidgetDescriptor descriptor && RailRepresentative(descriptor.Id) is { } slot) item = slot;
        pendingTrayFocus = (item, selectionVersion);
        Tray.LayoutUpdated -= RestoreTrayFocus;
        Tray.LayoutUpdated += RestoreTrayFocus;
        Tray.ScrollIntoView(item);
        DispatcherQueue.TryEnqueue(() => RestoreTrayFocus(null, null!));
    }

    private void RestoreTrayFocus(object? sender, object args)
    {
        if (pendingTrayFocus is not { } pending) return;
        if (retired || !visible || interactive || PinnedInputActive || pending.Selection != selectionVersion || !Tray.Items.Contains(pending.Item))
        { ClearTrayFocus(); return; }
        if (Tray.ContainerFromItem(pending.Item) is Control { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 } target &&
            target.Focus(FocusState.Keyboard)) ClearTrayFocus();
    }

    private void ClearTrayFocus()
    {
        pendingTrayFocus = null;
        Tray.LayoutUpdated -= RestoreTrayFocus;
    }

    private BridgeWidgetDescriptor? FocusedTrayWidget()
    {
        if (RadialSelectedWidget() is { } radialItem) return radialItem;
        for (var element = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
             element is not null && !ReferenceEquals(element, Tray); element = VisualTreeHelper.GetParent(element))
            if (element is ListViewItem item && Tray.ItemFromContainer(item) is BridgeWidgetDescriptor descriptor) return descriptor;
        return null;
    }

    private void TrayGotFocus(object sender, RoutedEventArgs args)
    {
        // Collapsing the retained widget during hide makes XAML choose another
        // focusable control. That fallback is not a user transfer to the tray.
        if (retired || !visible || fullscreenLayer.IsOpen || fullscreenLayer.IsRestoringFocus || FocusedTrayWidget() is not { } descriptor) return;
        // During light dismiss WinUI briefly focuses the old group before
        // routing the pointer to the clicked tile. It isn't a new selection.
        if (trayMenu?.ContextCurrent != null || secondaryTrayPress != null) return;
        if (trayMenu is { GroupPicker: true } menu && menu.Owner.Id == descriptor.Id) return;
        if (utilityPanel is { } panel && !nativeTrayFocusTransferAllowed)
        {
            if (utilityEntered) panel.RestoreEntryFocus();
            else UtilityIcon.Focus(FocusState.Keyboard);
            return;
        }
        // ItemClick can precede the native focus event from that same click.
        // Keep its explicit enter intent rather than converting it to a preview.
        // Native fallback during a widget publication is not a domain transfer,
        // even if Windows could not cancel the focused-element-removal move.
        if (interactive && (!nativeTrayFocusTransferAllowed || switching || surface?.IsApplyingPresentation == true)) return;
        // GettingFocus and GotFocus can straddle an asynchronous selection. A
        // completion of the previous entry is not a fresh tray selection intent.
        if (switching && nativeTrayFocusSelection != selectionVersion) return;
        // A move can briefly focus the neighbor occupying the old slot. Only
        // the explicitly moved widget owns the rearrangement transaction.
        if (reordering && !RadialOpen && Tray.SelectedItem is BridgeWidgetDescriptor selected &&
            selected.Id != descriptor.Id) return;
        RecordFocusTransfer("tray");
        CloseUtilityPanel();
        SetInteractive(false);
        if (descriptor.Id != requestedWidget) { trayHold.Cancel(); FinishTrayReorder(); CloseTrayMenu(false); }
        Tray.SelectedItem = descriptor;
        if (!RadialOpen && dock.FolderFor(descriptor.Id) is not null) { UpdateTrayHelp(); return; }
        if (descriptor.Id != requestedWidget) _ = SelectAsync(descriptor.Id, enterWidget: false);
        else UpdateTrayHelp();
    }

    private void TrayGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        nativeTrayFocusSelection = selectionVersion;
        // Widget/tray ownership is a logical user choice, not XAML's fallback
        // when a control unloads, a window activates, or a view is preparing.
        // Explicit host transfers set interactive=false first; pointer and
        // keyboard traversal remain valid user transfers.
        nativeTrayFocusTransferAllowed = secondaryTrayPress == null && AllowsNativeShellFocusTransfer(args) &&
            (utilityPanel is null || !switching && surface?.IsApplyingPresentation != true &&
                (args.Direction != FocusNavigationDirection.None || args.FocusState == FocusState.Pointer));
        if (!retired && !nativeTrayFocusTransferAllowed) args.TryCancel();
    }

    // Removing a pointer-focused control can retain FocusState.Pointer on WinUI's
    // fallback target. It is only user navigation outside a presentation commit.
    private bool AllowsNativeShellFocusTransfer(GettingFocusEventArgs args) =>
        !fullscreenLayer.IsOpen && !fullscreenLayer.IsRestoringFocus &&
        (!interactive || (!switching && surface?.IsApplyingPresentation != true &&
            (args.FocusState == FocusState.Pointer || args.Direction != FocusNavigationDirection.None)));
}
