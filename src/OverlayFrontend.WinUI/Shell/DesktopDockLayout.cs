namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// Flatten by column in saved order. Each slot retains its own identity even
// if its partner disappears or the compact overlay has no second row.
internal sealed class DesktopDockLayout
{
    // Values from the Windows QUERY_USER_NOTIFICATION_STATE enumeration.
    internal enum NotificationState { Busy = 2, FullscreenD3D = 3, AcceptsNotifications = 5, QuietTime = 6 }
    internal enum CardLimit { None, TextSize, Space }

    internal static (double Width, double Height, double Scale) Available(PinnedMonitor monitor, double interfaceScale)
    {
        var scale = monitor.Scale * interfaceScale;
        return (monitor.WorkArea.Width / scale - 48, monitor.WorkArea.Height / scale, scale);
    }

    internal static CardLimit Limit(double width, double height, double textScale) =>
        !double.IsFinite(textScale) || textScale > 1.35 ? CardLimit.TextSize :
        width >= 300 && height >= 116 ? CardLimit.None : CardLimit.Space;

    internal static bool FitsTall(double width, double height, double textScale) =>
        Limit(width, height, textScale) == CardLimit.None;

    // Use physical pixels for display seams, including portrait and negative
    // monitor origins. Shared spans require a more deliberate dwell.
    internal readonly record struct Screen(int X, int Y, int Width, int Height)
    {
        // Busy and exclusive D3D describe the whole desktop. Only suppress the
        // covered display, even if a fullscreen browser still reports maximized.
        internal bool AllowsDock(NotificationState state, Screen foreground, bool maximized, bool desktop)
        {
            bool fullscreen = state is NotificationState.Busy or NotificationState.FullscreenD3D;
            if (!fullscreen && state is not (NotificationState.AcceptsNotifications or NotificationState.QuietTime)) return false;
            if (desktop || (maximized && !fullscreen)) return true;
            return foreground.Width > 0 && foreground.Height > 0 &&
                (foreground.X > X || foreground.Y > Y ||
                 foreground.X + foreground.Width < X + Width || foreground.Y + foreground.Height < Y + Height);
        }

        // A restored desktop window can retain borders from a different scale.
        // Require a caption and resize frame with equal overhang on all four
        // edges. A screen-sized window or a borderless popup does not qualify.
        internal bool MatchesMaximizedFrame(Screen window, uint style)
        {
            const uint caption = 0x00C00000, thickFrame = 0x00040000, popup = 0x80000000;
            var border = X - window.X;
            return (style & (popup | caption | thickFrame)) == (caption | thickFrame) &&
                border > 0 && Y - window.Y == border &&
                window.Width - Width == 2 * border && window.Height - Height == 2 * border;
        }

        // The work area already accounts for every permanent reservation.
        // A hidden Explorer bar can straddle the edge by only a few pixels.
        // Use its full thickness, never add it twice or borrow another screen's bar.
        internal int TaskbarDepth(Screen bar, bool top)
        {
            if (bar.Height <= 0 || bar.Height >= Height || bar.Width <= bar.Height ||
                bar.X >= X + Width || bar.X + bar.Width <= X) return 0;
            int edge = top ? Y : Y + Height - 1;
            return edge >= bar.Y && edge < bar.Y + bar.Height ? bar.Height : 0;
        }

        internal Screen WithClearance(Screen work, bool top, int taskbarDepth)
        {
            int start = top ? Math.Max(work.Y, Y + taskbarDepth) : work.Y;
            int end = top ? work.Y + work.Height : Math.Min(work.Y + work.Height, Y + Height - taskbarDepth);
            return new(work.X, start, work.Width, Math.Max(0, end - start));
        }

        internal bool Contains(int x, int y) => x >= X && x < X + Width && y >= Y && y < Y + Height;
        internal bool SharesEdge(Screen other, bool top, int left, int width) =>
            (top ? other.Y + other.Height == Y : other.Y == Y + Height) &&
            other.X < left + width && other.X + other.Width > left;
    }

    internal readonly record struct Trigger(int Start, int Width)
    {
        internal bool Contains(int x) => x >= Start && x < Start + Width;
    }

    // Work in physical screen coordinates. Split only where the pointer
    // could cross to a neighbor. The rendered strip may be much narrower.
    internal static Trigger[] ExposedEdges(Screen display, Screen[] others, bool top, int left, int width)
    {
        var spans = new List<Trigger>();
        int cursor = left;
        foreach (var other in others.Where(r => display.SharesEdge(r, top, left, width)).OrderBy(r => r.X))
        {
            if (other.X > cursor) spans.Add(new(cursor, other.X - cursor));
            cursor = Math.Max(cursor, other.X + other.Width);
        }
        if (cursor < left + width) spans.Add(new(cursor, left + width - cursor));
        return spans.ToArray();
    }

    internal static int PositionAtPointer(int left, int available, int width, int pointer)
    {
        int centered = left + (available - width) / 2;
        if (pointer >= centered && pointer < centered + width) return centered;
        return Math.Clamp(pointer - width / 2, left, left + Math.Max(0, available - width));
    }

    internal readonly record struct Item(string Id, int Width = 0, bool Fixed = false,
        bool Priority = false, bool Divider = false, bool Actions = false, int Panels = 0,
        int MinimumHeight = 0, int PreferredHeight = 0, int FallbackWidth = 0)
    {
        internal int Footer => Actions || Panels > 0 ? 42 : 0;
        internal int Minimum => Math.Max(Footer > 0 ? 104 : 64, MinimumHeight > 0 ? MinimumHeight + Footer + 16 : 0);
        internal int Preferred => Math.Max(Minimum, PreferredHeight > 0 ? PreferredHeight + Footer + 16 : 0);
    }
    internal readonly record struct Slot(string Id, double X, double Y, double Width, double Height, int Column,
        bool Actions, int Panels)
    {
        internal bool Split => Panels > 0 && Height <= 64;
        internal double BodyWidth => Split ? Width - 38 : Width;
        internal double PanelWidth => Panels == 0 ? 0 : Split ? 38 : Actions ? 48 : (Width - 8) / Panels;
        internal double TransportWidth => Actions ? Width - 8 - (Panels > 0 ? Panels * PanelWidth + 5 : 0) : 0;
        internal double MidX => X + Width / 2;
        internal double MidY => Y + Height / 2;
        internal Slot Artwork(double buttonHeight, double iconSize, double destinationWidth)
        {
            var body = Math.Min(Height, buttonHeight);
            if (BodyWidth <= 64) return this with { Width = BodyWidth, Y = Y + (Height - body) / 2, Height = body };
            if (destinationWidth > 64) return this with { Height = body };
            var side = Math.Min(body, iconSize + 18);
            return this with { Width = side, Y = Y + (body - side) / 2, Height = side };
        }
    }
    internal Slot[] Slots { get; }
    internal double Height { get; }
    internal double Width { get; }
    internal double Viewport { get; }

    internal double[] Dividers { get; }
    // Measure paired candidates first. They can fit even when the same
    // cards would overflow with unpaired icons. Width fallback can drop
    // the last rich candidate, in which case recompute a true single row.
    internal static DesktopDockLayout Fit(Item[] requested, double width, double height, double gap, int size,
        double textScale, bool highContrast = false)
    {
        // Even without a live card, a panel footer can request a second row.
        // Use the same split icon as the large-text layout in high contrast.
        int limit = !highContrast && FitsTall(width, height, textScale) ? (int)Math.Min(148, height - 12) : 64;
        static Item Short(Item item) => item.Preferred <= 64 ? item :
            item with { Actions = false, MinimumHeight = 0, PreferredHeight = 0,
                Width = item.Panels > 0 ? 0 : item.FallbackWidth, Fixed = item.Panels == 0 && item.Fixed && item.FallbackWidth > 64 };
        var eligible = requested.Select(item => item.Minimum <= limit ? item : Short(item)).ToArray();
        if (eligible.Any(item => item.Preferred > 64))
        {
            var candidate = new DesktopDockLayout(eligible, width, gap, true, true, size, limit);
            if (candidate.Height > 64 && candidate.Height <= limit) return candidate;
        }
        return new DesktopDockLayout(requested.Select(Short).ToArray(), width, gap, false, false, size);
    }

    internal DesktopDockLayout(IReadOnlyList<Item> items, double available, double gap, bool tall, bool stack,
        int iconSize = 40, int? heightLimit = null)
    {
        // Leave the overlay's focus and badge insets intact even on a stacked
        // tile. Grow the row to the requested icon size instead of capping at 34.
        var paired = tall && stack;
        var target = paired ? Math.Clamp(iconSize + 16, 50, 64) : 64;
        Height = paired ? 2 * target + 4 : tall ? 104 : 64;
        available = double.IsFinite(available) ? Math.Max(1, available) : 1;
        var side = Math.Min(target, available);
        double space = Math.Min(gap, Math.Max(0, available - side));
        var widths = new double[items.Count];
        Slots = new Slot[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            var request = items[i];
            // Reserve one compact split target even when the card cannot fit.
            // Overlay groups and their companion tiles have distinct slot IDs.
            double fallback = request.Panels > 0 ? 102 : side;
            widths[i] = request.Fixed && request.Width > 64 && request.Panels == 0
                ? Math.Min(available - space, request.Width) : fallback;
        }

        // A collapsed tile is an ordinary icon and can pair again. Measure
        // the resulting columns so optional details never force overflow.
        double Measure()
        {
            double used = 0;
            bool pair = false;
            for (int i = 0; i < items.Count; i++)
            {
                bool compact = paired && widths[i] <= 64;
                bool share = compact && pair && !items[i].Divider;
                if (!share) used += widths[i] + space;
                pair = compact && !share;
            }
            return used;
        }
        for (int priority = 1; priority >= 0; --priority)
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Width <= 64 || item.Fixed && item.Panels == 0 || (item.Priority || item.Panels > 0) != (priority == 1)) continue;
            var fallback = widths[i];
            widths[i] = item.Width;
            if (Measure() > available) widths[i] = fallback;
        }

        if (heightLimit is int limit)
        {
            var desired = 64;
            var pairFits = false;
            for (int i = 0; i < items.Count; i++)
            {
                if (widths[i] >= 148) desired = Math.Max(desired, items[i].Preferred);
                if (i > 0 && widths[i] <= 64 && widths[i-1] <= 64 && !items[i].Divider) pairFits = true;
            }
            Height = desired == 64 ? 64 : Math.Max(pairFits ? 2 * target + 4 : 64, Math.Min(limit, desired));
            if (Height >= 2 * target + 4) target = (int)((Height - 4) / 2);
        }

        // The shared widget order is authoritative. Every pixel between
        // columns is a user-selected gap, never leftover monitor width.
        var dividers = new List<double>();
        double x = space / 2;
        int column = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (i > 0 && item.Divider) dividers.Add(x - space / 2);
            bool pair = paired && widths[i] <= 64 && i + 1 < items.Count &&
                widths[i + 1] <= 64 && !items[i + 1].Divider;
            var slotWidth = widths[i];
            // A neighboring tall card can grow the column, not its siblings'
            // content. Keep a short summary's background, focus and hit area
            // together at its natural height, including during handoff.
            var shortWide = slotWidth > 64 && (item.Preferred <= 64 || slotWidth < 148);
            var slotHeight = pair ? target : shortWide ? Math.Min(64, Height) : Height;
            Slots[i] = new(item.Id, x, shortWide ? (Height - slotHeight) / 2 : 0, slotWidth, slotHeight, column,
                tall && slotWidth >= 148 && item.Actions, item.Panels);
            if (pair)
            {
                ++i;
                Slots[i] = new(items[i].Id, x, Height - target, slotWidth, target, column, false, 0);
            }
            x += slotWidth + space;
            column++;
        }
        Dividers = dividers.ToArray();
        Width = Math.Max(1, x - space / 2);
        Viewport = Math.Min(Width, available);
    }

    internal double Reveal(int index, double current, bool center)
    {
        var slot = Slots[index];
        var offset = center ? slot.MidX - Viewport / 2 :
            Math.Clamp(current, Math.Min(slot.X, slot.X + slot.Width - Viewport), slot.X);
        return Math.Clamp(offset, 0, Width - Viewport);
    }

    internal int Neighbor(int index, int dx, int dy)
    {
        var source = Slots[index];
        int best = index;
        double distance = double.MaxValue;
        for (int i = 0; i < Slots.Length; ++i)
        {
            var candidate = Slots[i];
            if (candidate.Column != source.Column + dx ||
                dy != 0 && Math.Sign(candidate.MidY - source.MidY) != dy) continue;
            var delta = Math.Abs(source.MidY - candidate.MidY);
            if (delta < distance) { best = i; distance = delta; }
        }
        return best;
    }
}
