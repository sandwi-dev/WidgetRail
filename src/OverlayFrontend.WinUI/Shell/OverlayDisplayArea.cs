using Microsoft.UI;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal static class OverlayDisplayArea
{
    internal static bool Matches(AppWindow window, RectInt32 bounds) =>
        window.Position.X == bounds.X && window.Position.Y == bounds.Y &&
        window.Size.Width == bounds.Width && window.Size.Height == bounds.Height;

    internal static void Place(AppWindow window, RectInt32 bounds)
    {
        // A cross-DPI move can synchronously replace the requested physical size
        // with Windows' suggested scaled size. Correct once at destination DPI,
        // before showing the overlay or letting a transparent area capture input.
        window.MoveAndResize(bounds);
        if (!Matches(window, bounds)) window.MoveAndResize(bounds);
    }

    internal static DisplayArea? Resolve(WindowId preferred, WindowId owner)
    {
        // A remembered foreground window can be destroyed between overlay shows.
        // Nearest chooses a monitor for a valid window; it does not guarantee a
        // result for a retired WindowId or during display topology changes.
        var display = preferred.Value != 0 ? DisplayArea.GetFromWindowId(preferred, DisplayAreaFallback.Nearest) : null;
        if (display is null && owner.Value != 0 && owner.Value != preferred.Value)
            display = DisplayArea.GetFromWindowId(owner, DisplayAreaFallback.Nearest);
        return display ?? DisplayArea.Primary;
    }
}
