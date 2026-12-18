using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private SurfaceExtent shellViewport;
#if ENABLE_WIDGET_VALIDATION
    internal SurfaceExtent? ValidationViewport { get; set; }
#endif
    private (SurfaceExtent Viewport, double InterfaceScale, double TextScale, OverlayPosition Position, bool Top, bool Fullscreen)? sizingContext;
    private RailGeometry railGeometry;
    private ScrollViewer? trayScroll;
    private ProductionShellGeometry.DockLayout? dockLayout;
    private double railAvailable;
    private Style? railItemStyle;

    private bool dockContrast;
    private ProductionShellGeometry.SlotRequest SlotFor(WidgetRail.WidgetBridge.BridgeWidgetDescriptor item)
        => SlotFor(item, desktopMode: null);

    private ProductionShellGeometry.SlotRequest SlotFor(WidgetRail.WidgetBridge.BridgeWidgetDescriptor item, string? desktopMode, bool individual = false)
    {
        var desktop = desktopMode != null;
        desktopMode ??= "Inherit";
        var mode = desktopMode == "Inherit" ? dock.IconWidth(item.Id) : desktopMode;
        if (mode is "Compact" or "App icon" || !dock.LiveIcons || desktopMode == "Inherit" && dock.StaticIcons.Contains(item.Id) ||
            !individual && dock.FolderFor(item.Id) != null || item.IsStopped || dockContrast)
            return new(item.Id, 0, false, false);
        var replay = ReplayFill(item.Id).HasValue;
        var report = reportedActivities.GetValueOrDefault(item.Id);
        var activity = report?.Activity;
        // Wide gives live content priority over fitting every tile. An idle
        // widget has no details to reserve space for, even in Wide mode.
        var forced = mode == "Wide";
        var detail = HostCaptionFor(item.Id, desktop);
        var preferred = detail.Title != null ? 164 : activity?.Icon?.WideWidth ?? 0;
        var width = replay ? 128 : preferred > 0 ? DockContentWidth(item, report, detail, preferred) : 0;
        if (forced && width == 0 && activity?.Icon != null) width = 152;
        return new(item.Id, width, forced, replay || activity?.LocalAudio == true ||
            activity?.RemotePlayback == true || activity?.Icon?.ImageNode() != null);
    }

    private bool HoldDockTargets => transferringDock || draggingTile || reordering || RadialOpen || pressedTile != null ||
        lensPointer != null || trayMenu != null;
    private RailPreferences? measuredDock;
    private void RefreshSlotLayout()
    {
        if (railAvailable <= 0 || !visible || retainingExitPresentation || HoldDockTargets) return;
        var slots = dockLayout?.Requests;
        if (slots != null && slots.Length == RailItems.Count)
        {
            int i = 0;
            while (i < slots.Length && slots[i] == SlotFor(RailItems[i])) ++i;
            if (i == slots.Length) return;
        }
        ConfigureRail(railAvailable);
    }

    private double SlotWidth(WidgetRail.WidgetBridge.BridgeWidgetDescriptor? item)
    {
        if (dockLayout != null && item != null)
        {
            var index = RailItems.IndexOf(item);
            if (index >= 0 && index < dockLayout.Count && dockLayout.Requests[index].Id == item.Id)
                return dockLayout.Width(index);
            for (var n = 0; n < dockLayout.Count; ++n)
                if (dockLayout.Requests[n].Id == item.Id) return dockLayout.Width(n);
        }
        return railGeometry.TileSize > 0 ? railGeometry.TileSize : 64;
    }

    private void SizeTrayContent(WidgetCatalogItemContent content)
    {
        var slot = SlotWidth(content.Descriptor);
        content.IconSize = RailIconSize;
        content.TileSize = railGeometry.TileSize > 0 ? railGeometry.TileSize : 64;
        content.SetSlotWidth(slot);
    }

    // Replacing the item style recycles the subtree, losing live content and
    // its width. Use the same metrics for existing and newly realized rows.
    private void PositionRailTip(FrameworkElement item)
    {
        var placement = Appearance.RailAtTop ? Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom
            : Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Top;
        if (ToolTipService.GetPlacement(item) != placement) ToolTipService.SetPlacement(item, placement);
    }

    private void SizeDockContainer(ListViewItem row, double width)
    {
        PositionRailTip(row);
        var half = (dockLayout?.Gap ?? dock.Gap) / 2;
        var height = railGeometry.TileSize > 0 ? railGeometry.TileSize : 64;
        if (row.Margin.Left != half || row.Margin.Top != 4) row.Margin = new Thickness(half, 4, half, 4);
        if (row.Height != height) row.Height = height;
        if (row.Width != width) row.Width = width;
    }
    private double RailIconSize => railGeometry.TileSize > 0
        ? ProductionShellGeometry.DockIconSize(railGeometry.TileSize, dock.Size) : 40;

    private VerticalAlignment ContentAnchor => Appearance.RailAtTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
    private FocusNavigationDirection IntoContent => Appearance.RailAtTop ? FocusNavigationDirection.Down : FocusNavigationDirection.Up;
    private Windows.System.VirtualKey IntoContentKey => Appearance.RailAtTop ? Windows.System.VirtualKey.Down : Windows.System.VirtualKey.Up;
    private Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode RailFlyoutPlacement => Appearance.RailAtTop
        ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top;

    internal void ConfigureProductionViewport(SurfaceExtent viewport)
    {
#if ENABLE_WIDGET_VALIDATION
        viewport = ValidationViewport ?? viewport;
#endif
        var context = (viewport, Appearance.InterfaceScale, Appearance.TextScale, Appearance.OverlayPosition, Appearance.RailAtTop, IsMediaFullscreen);
        var sameContext = sizingContext == context;
        sizingContext = context;
        // Sample before measuring/mutating native dimensions. Only content changes
        // animate here; widget publication owns its separate switch transaction.
        var previousSize = surface?.PresentedWidgetSize;
        shellViewport = viewport;
        var zoom = Appearance.InterfaceScale;
        var top = Appearance.RailAtTop;
        ProductionLayout.Margin = new(24 / zoom, (top ? 14 : 24) / zoom, 24 / zoom, (top ? 24 : 14) / zoom);
        var available = new SurfaceExtent(Math.Max(1, viewport.Width - 48 / zoom), Math.Max(1, viewport.Height - 38 / zoom));
        var bands = ProductionShellGeometry.Bands(available.Height);
        ShellOverlayLayer.Margin = ProductionLayout.Margin;
        ShellOverlayLayer.Height = bands.ContentHeight;
        // Keep all native controls and presenters parented while moving the bands.
        var contentRow = top ? 4 : 0;
        var railRow = 4 - contentRow;
        if (Grid.GetRow(RailRegion) != railRow)
        {
            Grid.SetRow(RailRegion, railRow);
            Grid.SetRow(WidgetHost, contentRow);
            Grid.SetRow(WidgetSurface, contentRow);
            Grid.SetRow(StatusChrome, contentRow);
            WidgetSurface.VerticalAlignment = StatusChrome.VerticalAlignment = ContentAnchor;
            ShellOverlayLayer.VerticalAlignment = top ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            if (radialView is { } wheel)
            {
                wheel.VerticalAlignment = ContentAnchor;
                wheel.Margin = top ? new(0, 12, 0, 0) : new(0, 0, 0, 12);
            }
            lensPointer = null;
            utilityPlacement = null;
            PositionRailTip(ManagePinsButton);
            PositionRailTip(FavoriteMenuButton);
            PositionRailTip(ReturnFromPinButton);
        }
        ProductionLayout.RowDefinitions[contentRow].Height = new(1, GridUnitType.Star);
        ProductionLayout.RowDefinitions[top ? 3 : 1].Height = new(bands.ContentGap);
        ProductionLayout.RowDefinitions[2].Height = new(bands.GuideHeight);
        ProductionLayout.RowDefinitions[top ? 1 : 3].Height = new(bands.GuideGap);
        ProductionLayout.RowDefinitions[railRow].Height = new(bands.RailHeight);
        var content = new SurfaceExtent(available.Width, bands.ContentHeight);
        var resolved = OverlaySurfaceSizing.Resolve(SurfaceHints, content, new(0, 0), Appearance.TextScale, MeasureContent);
        var extentChanged = WidgetSurface.Width != resolved.Width || WidgetSurface.Height != resolved.Height;
        var animateContentResize = extentChanged && sameContext && visible && !switching && !IsMediaFullscreen &&
            surface is { IsLoaded: true, Visibility: Visibility.Visible } && previousSize is { X: > 0, Y: > 0 };
        // Unchanged placement notifications must not interrupt an active resize.
        if (extentChanged || !sameContext) surface?.SettleWidgetResize();
        WidgetSurface.Width = resolved.Width; WidgetSurface.Height = resolved.Height;
        if (surface is not null) ConfigurePresenterExtent(surface, resolved);
        if (preparingSurface is { } incoming && !ReferenceEquals(incoming.Presenter, surface))
            SizePreparingSurface(incoming);
        StatusChrome.Width = Math.Min(560, content.Width);
        StatusChrome.MaxHeight = content.Height;
        var alignment = Appearance.OverlayPosition switch
        { OverlayPosition.BottomLeft => HorizontalAlignment.Left, OverlayPosition.BottomRight => HorizontalAlignment.Right, _ => HorizontalAlignment.Center };
        WidgetSurface.HorizontalAlignment = StatusChrome.HorizontalAlignment = GuideRegion.HorizontalAlignment = RailRegion.HorizontalAlignment = alignment;
        ConfigureRail(available.Width);
        RefreshRadialChooser();
        PositionOpeningIndicator();
        if (animateContentResize)
            surface!.ResizeWidgetContent(previousSize!.Value, WidgetSurface, Motion.WidgetResizeReason.ContentSizeChanged);
        RecordSizing(viewport, new(48 / zoom, ProductionShellGeometry.ReservedHeight + 38 / zoom), resolved);
    }

    private void ConfigureRail(double width)
    {
        PinManagementCommands.Measure(new(double.PositiveInfinity, ProductionShellGeometry.RailHeight));
        reservedPinCommandWidth = PinManagementCommands.DesiredSize.Width is > 0 and var commandsWidth ? commandsWidth + 8 : 0;
        var padding = Math.Min(16, Math.Max(0, (width - reservedPinCommandWidth - 164) / 2));
        // The acrylic fills the outer grid. Inset the controls, including the last
        // utility button, inside it rather than padding the acrylic itself.
        DockContents.Margin = new(padding, 0, padding, 0);
        var sameWidth = railAvailable == width;
        railAvailable = width;
        var prior = dockLayout;
        var priorSettings = measuredDock;
        // WinUI rounds each ListViewItem margin to a physical pixel. At
        // 225% an unrounded seven-DIP margin drifts by 7 DIP after 31 slots.
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var halfGap = Math.Round(dock.Gap * scale / 2, MidpointRounding.AwayFromZero) / scale;
        // A widget resize or background update can re-enter ConfigureRail while
        // the pointer is resting on the dock. Keep targets stable until exit.
        var requests = prior != null && HoldDockTargets && ReferenceEquals(measuredDock, dock) &&
            RailItems.Select(item => item.Id).SequenceEqual(prior.Requests.Select(slot => slot.Id))
            ? prior.Requests : RailItems.Select(SlotFor).ToArray();
        measuredDock = dock;
        dockLayout = ProductionShellGeometry.ArrangeDock(width - reservedPinCommandWidth - 2 * padding,
            requests, halfGap * 2);
        var next = dockLayout.Geometry;
        if (railItemStyle is null)
        {
            railItemStyle = new(typeof(ListViewItem));

            railItemStyle.Setters.Add(new Setter(MinWidthProperty, 0d));
            railItemStyle.Setters.Add(new Setter(MinHeightProperty, 0d));
            railItemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            railItemStyle.Setters.Add(new Setter(Control.UseSystemFocusVisualsProperty, false));
            railItemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
            railItemStyle.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            Tray.ItemContainerStyle = railItemStyle;
        }
        railGeometry = next;
        foreach (var tile in statusTiles.ToArray()) SizeTrayContent(tile);
        for (int i = 0; i < dockLayout.Count; i++)
            if (Tray.ContainerFromIndex(i) is ListViewItem row) SizeDockContainer(row, dockLayout.Width(i));
        QueueWidgetStatusRefresh();
        Tray.Width = next.ViewportWidth;
        GuideRegion.Width = Math.Min(width, Math.Max(880, next.GuideWidth));
        TrayPrevious.Visibility = TrayNext.Visibility = next.Overflow ? Visibility.Visible : Visibility.Collapsed;
        RailControls.ColumnSpacing = next.Overflow ? 6 : 0;
        var statusLeft = Appearance.OverlayPosition == OverlayPosition.BottomLeft;
        // Center the whole dock. The fixed status allocation stays put when a
        // badge, clock digit or connectivity indicator changes.
        var commandWidth = Math.Max(0, reservedPinCommandWidth - 8);
        var statusGroupWidth = next.StatusWidth + commandWidth + (next.StatusWidth > 0 && commandWidth > 0 ? 8 : 0);
        var separation = next.StatusWidth > 0 ? 14 : commandWidth > 0 ? 4 : 0;
        LeadingStatusColumn.Width = new(statusLeft ? statusGroupWidth + separation : 0);
        TrailingStatusColumn.Width = new(!statusLeft ? statusGroupWidth + separation : 0);
        RailStatusGroup.Margin = statusLeft ? new(0, 0, separation, 0) : new(separation, 0, 0, 0);
        Grid.SetColumn(RailStatusGroup, statusLeft ? 0 : 2);
        DockSystemDivider.HorizontalAlignment = statusLeft ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        DockSystemDivider.Translation = new(statusLeft ? 7 : -7, 0, 0);
        DockSystemDivider.Visibility = next.StatusWidth > 0 ? Visibility.Visible : Visibility.Collapsed;
        RailStatusHost.Width = next.StatusWidth;
        RailStatusHost.Visibility = next.StatusWidth > 0 ? Visibility.Visible : Visibility.Collapsed;
        RailStatusGroup.ColumnSpacing = next.StatusWidth > 0 && commandWidth > 0 ? 8 : 0;

        PaintDock();
        UpdateDockMotion(prior, priorSettings, dockLayout, sameWidth, padding, commandWidth);
        UpdateRailOverflow();
        UpdateDockRange();
        if (prior != null && (!prior.Edges.SequenceEqual(dockLayout.Edges) || prior.Geometry != next ||
            priorSettings?.CenterSelection != dock.CenterSelection))
        {
            wheelDestination = null;
            if (visible && !RadialOpen && lensPointer == null && !draggingTile && !reordering &&
                (FocusedTrayWidget() ?? Tray.SelectedItem as WidgetRail.WidgetBridge.BridgeWidgetDescriptor) is { } current)
                RevealDockSlot(current);
        }
    }

    private void AttachRailScroll()
    {
        if (trayScroll is not null) return;
        trayScroll = FindScroll(Tray);
        if (trayScroll is not null)
        {
            trayScroll.ViewChanged += (sender, args) =>
            {
                UpdateRailOverflow();
                UpdateDockLens();
                UpdateDockRange();
                if (!args.IsIntermediate && sender is ScrollViewer scroll) FinishDockReveal(scroll);
            };
            trayScroll.DirectManipulationStarted += (_, _) => dockReveal = null;
            trayScroll.SizeChanged += (_, _) => UpdateDockRange();
            UpdateDockRange();
            if (trayScroll.Content is UIElement content)
                content.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
                {
                    if (args.Handled) return;
                    var props = args.GetCurrentPoint(Tray).Properties;
                    args.Handled = ScrollDock(props.MouseWheelDelta, props.IsHorizontalMouseWheel);
                }), false);
        }
        UpdateRailOverflow();
        static ScrollViewer? FindScroll(DependencyObject root)
        {
            if (root is ScrollViewer scroll) return scroll;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
                if (FindScroll(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
            return null;
        }
    }

    private void UpdateRailOverflow()
    {
        TrayPrevious.IsEnabled = !RadialOpen && trayScroll?.HorizontalOffset > .5;
        TrayNext.IsEnabled = !RadialOpen && trayScroll is { } scroll && scroll.HorizontalOffset < scroll.ScrollableWidth - .5;
    }

    private void TrayPreviousClicked(object sender, RoutedEventArgs args) => PageTray(-1);
    private void TrayNextClicked(object sender, RoutedEventArgs args) => PageTray(1);
    private void PageTray(int direction)
    {
        if (retired || !visible || RadialOpen || catalogItems.Count == 0) return;
        var index = Math.Max(0, Tray.SelectedIndex);
        if (dockLayout is not { Count: > 0 } layout || index >= layout.Count) return;
        var page = layout.At(layout.Mid(index) + direction * railGeometry.ViewportWidth);
        var next = Math.Clamp(page == index ? index + direction : page, 0, RailItems.Count - 1);
        SetInteractive(false);
        RequestTrayFocus(RailItems[next]);
    }

    private void ProductionGapPressed(object sender, PointerRoutedEventArgs args)
    {
        if (IsMediaFullscreen || args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse &&
            !args.GetCurrentPoint(ProductionRoot).Properties.IsLeftButtonPressed&&!args.GetCurrentPoint(ProductionRoot).Properties.IsRightButtonPressed) return;
        if(TryReturnFromAdjustment(args))return;
#if ENABLE_WIDGET_VALIDATION
        if(pinReturnGapTraceForValidation is {Count:<16} trace)
            trace.Add("source="+args.OriginalSource?.GetType().Name+"#"+(args.OriginalSource as FrameworkElement)?.Name);
#endif
        for (var node = args.OriginalSource as DependencyObject; node is not null; node = Presentation.PresentationLayers.LogicalParent(node))
            // Popup routed input can reach this root even though its visual
            // ancestry lives outside WidgetSurface. It is still UI content.
            if (ReferenceEquals(node, introductionCard) || ReferenceEquals(node, utilityPanel) || ReferenceEquals(node, WidgetSurface) || node is Presentation.WidgetViewPresenter or MenuFlyoutPresenter or MenuFlyoutItemBase or ContentDialog || ReferenceEquals(node, RailRegion) || ReferenceEquals(node, GuideRegion) || ReferenceEquals(node, StatusChrome) || ReferenceEquals(node, radialView))
            {
#if ENABLE_WIDGET_VALIDATION
                if(pinReturnGapTraceForValidation is {Count:<16} kept)kept.Add("kept="+(node as FrameworkElement)?.Name);
#endif
                return;
            }
#if ENABLE_WIDGET_VALIDATION
        if(pinReturnGapTraceForValidation is {Count:<16} hidden)hidden.Add("hide requested");
#endif
        args.Handled = true;
        if(!TryBeginPinPointer(args)&&args.GetCurrentPoint(ProductionRoot).Properties.IsLeftButtonPressed)HideRequested?.Invoke();
    }
}
