using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using Windows.Foundation;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    internal Func<bool>? ReturnToDesktop { get; set; }
    private bool transferringDock, parkDockMaterial;

    internal void PrepareDesktopEntrance(bool fromDock)
    {
        // SystemBackdropElement can paint even while the shell composition
        // root is transparent. Do not blur the outgoing desktop icons.
        if (parkDockMaterial == fromDock) return;
        parkDockMaterial = fromDock;
        PaintDock();
    }

    internal DesktopDockTransfer? PrepareDockTransfer(Canvas layer, DesktopDockPreview peer, bool opening,
        int screenX, int screenY)
    {
        var duration = DockMotion.Duration(230);
        if (duration <= TimeSpan.Zero || !Appearance.AnimateOverlayVisibility || retired ||
            !Tray.IsLoaded || IsMediaFullscreen || RadialOpen || layer.XamlRoot == null) return null;
        var dpi = layer.XamlRoot.RasterizationScale;
        var b = peer.Bounds;
        var scale = b.Height / peer.Strip.Height / dpi;
        var desk = new Rect((b.X - screenX) / dpi, (b.Y - screenY) / dpi, b.Width / dpi, b.Height / dpi);
        if (desk.Left < -1 || desk.Right > layer.ActualWidth + 1 || desk.Top < -1 || desk.Bottom > layer.ActualHeight + 1)
            return null;
        StopDockMotion();
        if (opening && RailRepresentative(requestedWidget) is { } selected && trayScroll != null &&
            dockLayout != null && RailItems.IndexOf(selected) is >= 0 and var i && i < dockLayout.Count)
        {
            dockReveal = null;
            trayScroll.ChangeView(dockLayout.Reveal(i, trayScroll.HorizontalOffset, dock.CenterSelection), null, null, true);
        }
        ProductionRoot.UpdateLayout();
        Rect Bounds(FrameworkElement el) => el.TransformToVisual(layer).TransformBounds(new(0, 0, el.ActualWidth, el.ActualHeight));
        var rail = Bounds(DockSurface);
        if (rail.Width <= 0 || rail.Height <= 0) return null;
#if ENABLE_WIDGET_VALIDATION
        if (opening) transferRailAtTop = rail.Top + rail.Height / 2 < layer.ActualHeight / 2;
#endif
        var source = peer.Strip;
        var slots = new Dictionary<string,int>(StringComparer.Ordinal);
        for (int n = 0; n < source.Tiles.Count; n++)
        {
            var slot = source.Layout.Slots[n];
            double start = slot.X - source.Offset;
            if (start < -1 || start + slot.Width > source.Layout.Viewport + 1) continue;
            slots[slot.Id] = n;
        }
        Rect? SourceBounds(WidgetCatalogItemContent tile)
        {
            if (!slots.TryGetValue(tile.Descriptor!.Id, out var index)) return null;
            // The second row of buttons is not part of the artwork. A wide
            // desktop card can map to just its leading icon on the overlay.
            var sourceTile = source.Tiles[index];
            var anchor = source.Layout.Slots[index].Artwork(source.Buttons[index].Height,
                sourceTile.IconSize, tile.ActualWidth);
            return new Rect(desk.Left + (12 + anchor.X - source.Offset) * scale, desk.Top + (6 + anchor.Y) * scale,
                anchor.Width * scale, anchor.Height * scale);
        }
        var transfer = new DesktopDockTransfer(layer, DockSurface, DockContents);
        try
        {
            transfer.Background(desk, rail, ShellChromePalette.Resolve(ShellPalette, Appearance), opening, duration);
            var viewport = Bounds(Tray);
            foreach (var tile in statusTiles)
            {
                if (!tile.IsLoaded || tile.Descriptor == null || tile.ActualWidth <= 0 || tile.ActualHeight <= 0) continue;
                var target = Bounds(tile);
                if (target.Left < viewport.Left - 1 || target.Right > viewport.Right + 1) continue;
                transfer.Copy(tile, SourceBounds(tile), target, opening, duration);
            }
            foreach (var chrome in new FrameworkElement[] { RailStatusGroup, TrayPrevious, TrayNext })
                if (chrome.Visibility == Visibility.Visible && chrome.ActualWidth > 0 && chrome.ActualHeight > 0)
                    transfer.Copy(chrome, null, Bounds(chrome), opening, duration);
            if (!opening)
            {
                source.PrepareReturn();
                transfer.BlendDestination(source, desk, duration);
            }
            transferringDock = true;
            return transfer;
        }
        catch { transfer.Dispose(); throw; }
    }

    internal void FinishDockTransfer()
    {
        PrepareDesktopEntrance(false);
        transferringDock = false;
        QueueWidgetStatusRefresh();
    }
}
