namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// Physical pixels, monotonic milliseconds. A dwell starts on a fresh approach,
// never on startup, resuming a suppressed session or closing under a parked mouse.
internal sealed class DesktopDockGesture
{
    internal const int DwellMs = 240, LeaveMs = 300;
    private bool armed;
    private long? since;
    private int anchor, anchorY;

    // Size the target in display DIPs so changing tile size or UI zoom does
    // not change how precisely the user has to stop at a monitor boundary.
    internal static int SharedEdgeDepth(double displayScale) => (int)Math.Round(24 * displayScale);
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

    internal bool Sample(long now, int x, int inward, int width, int depth, int tolerance, bool permitted,
        int clearance = 0, int seamBand = 0)
    {
        if (!permitted) { Reset(); return false; }
        // Inward is measured from the physical edge. The empty interval before
        // the dock is a pointer transit corridor, never an input-catching HWND.
        bool inside = x >= 0 && x < width && inward >= 0 && inward < clearance + depth;
        if (Revealed)
        {
            if (inside) since = null;
            else if (now - (since ??= now) >= LeaveMs) Reset();
        }
        else if (!inside || inward >= Math.Max(2, seamBand))
        {
            since = null;
            armed = true;
        }
        else if (armed)
        {
            // Crossing the wider band slowly is still movement. Allow a little
            // pointer jitter, but start the dwell where the pointer settles.
            if (!since.HasValue || Math.Abs(x - anchor) > tolerance ||
                (seamBand > 0 && Math.Abs(inward - anchorY) > seamBand / 4))
            {
                anchor = x;
                anchorY = inward;
                since = now;
            }
            if (now - since.Value >= (seamBand > 0 ? 400 : DwellMs))
            {
                since = null;
                Revealed = true;
            }
        }
        return Revealed;
    }
}
