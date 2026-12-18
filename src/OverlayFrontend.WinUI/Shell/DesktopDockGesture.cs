namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// Physical pixels, monotonic milliseconds. A dwell starts on a fresh approach,
// never on startup, resuming a suppressed session or closing under a parked mouse.
internal sealed class DesktopDockGesture
{
    internal const int DwellMs = 240, LeaveMs = 300;
    private bool armed;
    private long? since;
    private int anchor;
    internal bool Revealed { get; private set; }
    internal bool Pending => since.HasValue;

    // A fast move to the outer edge can precede creation of the new monitor's
    // window. Preserve that approach only, never a parked cursor on startup.
    internal void EnteredDisplay() => armed = true;

    internal void Resume()
    {
        since = null;
        Revealed = true;
    }

    internal void Reset()
    {
        armed = Revealed = false;
        since = null;
    }

    internal bool Sample(long now, int x, int inward, int width, int depth, int tolerance, bool permitted)
    {
        if (!permitted) { Reset(); return false; }
        bool inside = x >= 0 && x < width && inward >= 0 && inward < depth;
        if (Revealed)
        {
            if (inside) since = null;
            else if (now - (since ??= now) >= LeaveMs) Reset();
        }
        else if (!inside || inward >= 2)
        {
            since = null;
            armed = true;
        }
        else if (armed)
        {
            if (!since.HasValue || Math.Abs(x - anchor) > tolerance)
            {
                anchor = x;
                since = now;
            }
            if (now - since.Value >= DwellMs)
            {
                since = null;
                Revealed = true;
            }
        }
        return Revealed;
    }
}
