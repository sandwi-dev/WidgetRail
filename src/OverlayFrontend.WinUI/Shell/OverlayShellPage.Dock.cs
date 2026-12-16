using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private RailPreferences dock = new();
    private double? lensPointer;
    private bool dockMouse;
    private void KeyboardDock()
    {
        if (!dockMouse && lensPointer is null) return;
        lensPointer = null;
        dockMouse = false;
        UpdateDockLens();
    }
    private Windows.Foundation.Point? lastDockPoint;
    private string? pressedTile;
    private string? dismissedGroupTile;
    private bool SwitchingDockGroups => dismissedGroupTile is not null && pressedTile is { } id &&
        id != dismissedGroupTile && dock.FolderFor(id) is not null;
    private bool draggingTile;
    private bool dragInvalidated;
    private BridgeWidgetDescriptor[]? dragOrder;
    private int dockStart, dockEnd;
    private void UpdateDockRange()
    {
        if (trayScroll is not { ViewportWidth: > 0 } scroll) return;
        var pitch = Math.Max(1, railGeometry.TileSize + dock.Gap);
        var first = (int)Math.Floor(scroll.HorizontalOffset / pitch);
        var last = (int)Math.Ceiling((scroll.HorizontalOffset + scroll.ViewportWidth) / pitch);
        if (first == dockStart && last == dockEnd) return;
        (dockStart, dockEnd) = (first, last);
        if (dock.LiveIcons && (reportedActivities.Count != 0 || dockRecorder != null)) QueueWidgetStatusRefresh();
    }
    private bool DockSlotVisible(BridgeWidgetDescriptor descriptor)
    {
        var index = Tray.Items.IndexOf(descriptor);
        return index >= dockStart && (dockEnd == 0 || index < dockEnd);
    }
    private double? wheelDestination;
    private long wheelTime;
    private int wheelSign;
    private WidgetMotionOptions DockMotion => WidgetMotionOptions.From(Appearance, systemUi.AnimationsEnabled);

    private async Task LoadDockAsync()
    {
        try { dock = await new RailPreferencesStore(new(options.SettingsRoot)).LoadAsync(lifetime.Token); }
        catch (Exception error) when (error is PlatformSettingsException or IOException or UnauthorizedAccessException)
        { Diagnostics.FrontendFailureLog.Current.Write("rail-preferences", error); }
    }

    private void PaintDock()
    {
        var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
        DockSystemDivider.Background = ShellChromePalette.Brush(palette.Text with { A = palette.HighContrast ? (byte)255 : (byte)70 });
        var minimal = dock.Style == "Minimal" && !palette.HighContrast;
        var material = Appearance.AcrylicEffects && !minimal && dock.Style != "Solid" && !palette.HighContrast &&
            Appearance.Transparency == TransparencyPreference.Full;
        DockSurface.Paint.CornerRadius = new(24);
        var color = palette.Surface with { A = 255 };
        var glass = DockSurface.ApplyMaterial(material, color);
        // Desktop acrylic already supplies the theme tint and opaque OS fallback.
        // A second surface fill over it obscures the blurred desktop.
        DockSurface.Paint.Background = ShellChromePalette.Brush(minimal || glass ? Microsoft.UI.Colors.Transparent : color);
        DockSurface.Paint.BorderBrush = ShellChromePalette.Brush(palette.Text with { A = palette.HighContrast ? (byte)255 : (byte)48 });
        DockSurface.Paint.BorderThickness = new(minimal ? 0 : 1);
    }

    // All measurements use the original ListView slots. Only the decorative inner
    // layer moves, so changing scale cannot generate a new pointer target.
    private void UpdateDockLens()
    {
        var enabled = visible && !retired && !RadialOpen && !IsMediaFullscreen && !draggingTile && !reordering;
        var focused = visible && !retired && !RadialOpen && !IsMediaFullscreen && !draggingTile &&
            !dockMouse && lensPointer is null ? FocusedTrayWidget() : null;
        var pitch = railGeometry.TileSize + dock.Gap;
        var items = RailItems;
        var center = focused is null ? -1 : items.IndexOf(focused);
        var position = lensPointer is { } x ? (x + (trayScroll?.HorizontalOffset ?? 0)) / pitch - .5 : center;
        // Position already interpolates between slots. A transition on each
        // mouse sample would trail the pointer. Keep discrete focus changes animated.
        var duration = !enabled || lensPointer.HasValue ? TimeSpan.Zero : DockMotion.Duration(165);
        var size = RailIconSize;
        foreach (var tile in statusTiles)
        {
            var index = tile.Descriptor is { } item ? items.IndexOf(item) : -1;
            var d = index - position;
            var weight = !enabled || index < 0 || center < 0 && lensPointer is null ? 0 :
                ProductionShellGeometry.Lens(d, size, pitch, dock.Magnification);
            tile.SetLens(weight, Math.Clamp(d, -1, 1) * weight * 14, duration,
                enabled && pressedTile is not null && tile.Descriptor?.Id == pressedTile,
                focused is not null && tile.Descriptor == focused);
        }
    }

    // Scroll the visible representative without taking keyboard focus away
    // from an entered widget. Never use the flat radial index for a group.
    private void RevealDockSlot(BridgeWidgetDescriptor widget)
    {
        wheelDestination = null;
        if (trayScroll is { } scroll && railGeometry.ViewportWidth > 0 && RailItems.IndexOf(widget) is >= 0 and var index)
        {
            // Widget commit has assigned Tray.Width but the ScrollViewer may
            // still report the previous viewport until the next arrange.
            var pitch = railGeometry.TileSize + dock.Gap;
            var width = railGeometry.ViewportWidth;
            var left = index * pitch;
            // Both preferences use native scrolling. Without centering, move
            // only far enough to bring the entire slot into view.
            var target = dock.CenterSelection
                ? left + (pitch - width) / 2
                : Math.Clamp(scroll.HorizontalOffset, Math.Min(left, left + pitch - width), left);
            var destination = Math.Clamp(target, 0, Math.Max(0, RailItems.Count * pitch - width));
            if (Math.Abs(scroll.HorizontalOffset - destination) > .5)
                scroll.ChangeView(destination, null, null, DockMotion.Reduced);
        }
        else Tray.ScrollIntoView(widget);
    }

    private void InitializeDock()
    {
        Tray.PreviewKeyDown += (_, _) => KeyboardDock();
        Tray.AddHandler(PointerMovedEvent, new PointerEventHandler((_, args) =>
        {
            if (pressedTile is not null || draggingTile || args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
            var point = args.GetCurrentPoint(Tray).Position;
            if (lastDockPoint is { } prior && prior.Equals(point)) return;
            lastDockPoint = point;
            dockMouse = true;
            if (lensPointer == point.X) return;
            lensPointer = point.X;
            UpdateDockLens();
        }), true);
        Tray.PointerExited += (_, _) => { lensPointer = null; lastDockPoint = null; UpdateDockLens(); };
        Tray.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            if (args.GetCurrentPoint(Tray).Properties.IsLeftButtonPressed)
            {
                dockMouse = true;
                lensPointer = args.GetCurrentPoint(Tray).Position.X;
                pressedTile = FindTrayWidget(args.OriginalSource as DependencyObject)?.Id;
                // WinUI dismisses on press and raises ItemClick on release.
                // Clicking the same group must not reopen it on that release.
                dismissedGroupTile = trayMenu is { GroupPicker: true } menu ? menu.Owner.Id : null;
                UpdateDockLens();
            }
        }), true);
        void EndPress()
        {
            var restoreGuide = SwitchingDockGroups && trayMenu is null;
            pressedTile = dismissedGroupTile = null;
            UpdateDockLens();
            if (restoreGuide) UpdateTrayHelp();
        }
        void Release(object sender, PointerRoutedEventArgs args)
        {
            if (pressedTile is not null) EndPress();
        }
        Tray.AddHandler(PointerReleasedEvent, new PointerEventHandler(Release), true);
        Tray.AddHandler(PointerCanceledEvent, new PointerEventHandler(Release), true);
        Tray.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Release), true);
        Tray.LostFocus += (_, _) => UpdateDockLens();
        Tray.GotFocus += (_, _) =>
        {
            if (trayMenu is { GroupPicker: true }) return;
            if (FocusManager.GetFocusedElement(XamlRoot) is Control { FocusState: not FocusState.Pointer } && pressedTile is null)
            {
                lensPointer = null;
                dockMouse = false;
            }
            wheelDestination = null;
            UpdateDockLens();
            if (dock.CenterSelection && lensPointer is null && FocusedTrayWidget() is { } widget)
                RevealDockSlot(widget);
        };
        Tray.CanReorderItems = Tray.CanDragItems = Tray.AllowDrop = true;
        Tray.DragItemsStarting += (_, args) =>
        {
            args.Cancel = reordering || RadialOpen || !visible || retired || args.Items.Count != 1 ||
                args.Items[0] is not BridgeWidgetDescriptor;
            draggingTile = !args.Cancel;
            dragInvalidated = false;
            dragOrder = draggingTile ? RailItems.ToArray() : null;
            EndPress();
        };
        Tray.DragItemsCompleted += (sender, args) =>
        {
            var apply = draggingTile && !dragInvalidated && !retired && visible && !RadialOpen &&
                args.DropResult == Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            draggingTile = false;
            lensPointer = null;
            UpdateDockLens();
            FinishDockDrag(apply);
        };
    }

    private void FinishDockDrag(bool commit)
    {
        var before = dragOrder;
        dragOrder = null;
        var items = RailItems;
        // Native reordering may already have moved an item when the overlay
        // closes. Never commit that move or overwrite a newer catalogue.
        if (before is null || items.SequenceEqual(before)) return;
        if (items.Count != before.Length || !items.ToHashSet().SetEquals(before))
        {
            if (!retired) ProjectDock();
            return;
        }
        if (commit)
        {
            CommitRailOrder();
            _ = SavePreferencesAsync();
            return;
        }
        for (var i = 0; i < before.Length; ++i)
            if (items[i] != before[i]) items.Move(items.IndexOf(before[i]), i);
    }

    private void RememberRailOrder()
    {
        preferences = preferences with { Order = catalogItems.Select(item => item.Id).Concat(preferences.Order)
            .Distinct(StringComparer.Ordinal).Take(ShellPreferences.MaximumWidgets).ToArray() };
    }

    private bool ScrollDock(int delta, bool horizontal)
    {
        if (delta == 0 || retired || !visible || RadialOpen || draggingTile ||
            trayScroll is not { ScrollableWidth: > .5 } scroll) return false;
        var now = Environment.TickCount64;
        var change = horizontal ? delta : -delta;
        var sign = Math.Sign(change);
        // Reverse from the visible position, never from a queued destination
        // still moving in the opposite direction.
        var from = wheelDestination.HasValue && now - wheelTime < 240 && wheelSign == sign ?
            wheelDestination.Value : scroll.HorizontalOffset;
        wheelSign = sign;
        wheelTime = now;
        var destination = Math.Clamp(from + change / 120d * (railGeometry.TileSize + dock.Gap), 0, scroll.ScrollableWidth);
        wheelDestination = destination;
        return scroll.ChangeView(destination, null, null, DockMotion.Reduced || Math.Abs(delta) < 120);
    }
}
