using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal readonly record struct RailGeometry(double TileSize, int VisibleCount, double ViewportWidth,
    double StatusWidth, double GuideWidth, bool Overflow);
internal readonly record struct ShellBands(double ContentHeight, double ContentGap, double GuideHeight, double GuideGap, double RailHeight);

/// <summary>Host shell capacity only; native Grid/ListView still measure and arrange all content.</summary>
internal static class ProductionShellGeometry
{
    // Decorative content stays inside its original native hit target. Leave
    // one DIP at the top and seven at the bottom for the selection mark.
    internal const double FocusPadding = 4;
    internal const double MarkSpace = 7;
    internal const double Edge = 1;
    internal static double DockIconSize(double tile, double requested) =>
        Math.Max(1, Math.Min(requested, tile - MarkSpace - Edge - 2 * FocusPadding));

    internal readonly record struct DockPose(float Scale, float X, float Y, float BadgeX, float BadgeTop, float BadgeBottom, float DotX, float DotY)
    {
        // The badges stay upright in their own corners. Mirror the free
        // space around the icon and keep the recording dot at its lower edge.
        internal DockPose ForTopRail() => this with
        {
            Y = -Y, BadgeTop = -BadgeBottom, BadgeBottom = -BadgeTop,
            DotY = Math.Min(-(float)Edge, DotY - 2 * Y)
        };
    }
    internal static DockPose ArrangeIcon(double tile, double icon, double weight, double shift, bool pressed, bool framed)
    {
        var available = Math.Max(1, tile - Edge - MarkSpace);
        var source = Math.Min(available, icon + (framed ? 2 * FocusPadding : 0));
        var scale = Math.Min(1 + weight, available / source) * (pressed ? .93 : 1);
        var radius = source * scale / 2;
        var gap = Math.Max(0, tile / 2 - radius - Edge);
        var x = Math.Clamp(shift, -gap, gap);
        var y = Math.Clamp(-13 * weight, -gap, Math.Max(-gap, tile / 2 - MarkSpace - radius));
        // Fixed-size badge bounds follow the artwork corners. Their own
        // dimensions do not participate in the artwork transform.
        var half = tile / 2;
        var badgeExtent = Math.Max(19, icon * scale / 2 + 4);
        var bottom = Math.Min(-MarkSpace, y + badgeExtent - half);
        // Allow two 18-DIP badges and a 2-DIP gap even on a 50-DIP tile.
        var top = Math.Max(Edge, Math.Min(half + y - badgeExtent, tile + bottom - 38));
        var diagonal = (icon - 2) * scale / (2 * Math.Sqrt(2));
        return new((float)scale, (float)x, (float)y,
            (float)Math.Min(-Edge, x + badgeExtent - half),
            (float)top, (float)bottom,
            (float)Math.Min(-Edge, x + diagonal + 6 - half),
            (float)Math.Min(-MarkSpace, y + diagonal + 6 - half));
    }

    // Spend at most half the inter-tile gap on each edge, with breathing
    // room for the focus stroke. The 56-DIP plate also clears the mark.
    internal static double WideZoom(double width, double gap, double weight) =>
        Math.Max(0, Math.Min(weight * .2, Math.Min(.07, (gap - 3) / Math.Max(1, width))));

    internal static double Lens(double distance, double icon, double pitch, int percent)
    {
        if (!double.IsFinite(distance) || icon <= 0 || pitch <= 0 || percent <= 0 || Math.Abs(distance) >= 2) return 0;
        var peak = Math.Min(Math.Min(percent / 100d, 60 / icon - 1), (pitch - icon - 2) / (icon * .75));
        return Math.Max(0, peak) * (.5 + .5 * Math.Cos(distance * Math.PI / 2));
    }

    // Measure in logical pixels. A little spare room absorbs glyph rounding and
    // groups similar lengths into stable widths. Never exceed the author's cap.
    internal static int FitDockWidth(double natural, int ceiling)
    {
        if (!double.IsFinite(natural) || natural <= 0) return ceiling;
        return (int)Math.Clamp(Math.Ceiling((natural + 3) / 8) * 8, 128, ceiling);
    }

    internal sealed class StableDockWidth
    {
        internal int Width { get; private set; }
        internal long ShrinkAt { get; private set; }
        private int pending;

        internal int Update(int requested, long now, bool reset)
        {
            if (reset || requested >= Width) Width = requested;
            if (Width - requested < 16) ShrinkAt = 0;
            else if (ShrinkAt == 0 || pending != requested)
            {
                pending = requested;
                ShrinkAt = now + 1000;
            }
            else if (now >= ShrinkAt)
            {
                Width = requested;
                ShrinkAt = 0;
            }
            return Width;
        }
    }

    internal readonly record struct SlotRequest(string Id, int Width, bool Fixed, bool Priority);
    internal sealed record DockLayout(RailGeometry Geometry, SlotRequest[] Requests, double[] Edges, double Gap)
    {
        internal int Count => Edges.Length - 1;
        internal double Width(int i) => Math.Round(Edges[i + 1] - Edges[i] - Gap, 6);
        internal double Mid(int i) => (Edges[i] + Edges[i + 1]) / 2;
        internal int At(double offset)
        {
            int i = Array.BinarySearch(Edges, offset);
            return Math.Clamp(i >= 0 ? i : ~i - 1, 0, Math.Max(0, Count - 1));
        }
        internal double Reveal(int index, double current, bool center)
        {
            var viewport = Geometry.ViewportWidth;
            var left = Edges[index];
            var target = center ? Mid(index) - viewport / 2 :
                Math.Clamp(current, Math.Min(left, Edges[index + 1] - viewport), left);
            return Math.Clamp(target, 0, Math.Max(0, Edges[^1] - viewport));
        }
        internal double Wheel(double offset, double notches)
        {
            if (Count == 0) return 0;
            var i = At(offset);
            var step = Math.Clamp(i + (offset - Edges[i]) / (Edges[i + 1] - Edges[i]) + notches, 0, Count);
            var j = (int)step;
            return step >= Count ? Edges[^1] : Edges[j] + (step - j) * (Edges[j + 1] - Edges[j]);
        }
    }

    // width already excludes shell insets and the pin/quick-action controls.
    // Manual widths can scroll. Automatic expansions only consume spare room.
    internal static DockLayout ArrangeDock(double available, SlotRequest[] slots, double gap)
    {
        var width = Math.Max(1, double.IsFinite(available) ? available : 1);
        var count = slots.Length;
        var widths = new double[count];
        var edges = new double[count + 1];
        // Keep the bell and switcher accessible. Never leave a single wide
        // target wider than the scrollable viewport, even on a narrow window.
        var reserved = width >= 132 + 84 + 64 + gap ? 132 : 0;
        var limit = width - reserved;
        var total = 0d;
        for (var i = 0; i < count; i++)
        {
            widths[i] = slots[i].Fixed && slots[i].Width > 64 && slots[i].Width + gap <= limit ? slots[i].Width : 64;
            total += widths[i] + gap;
        }
        var tile = 64d;
        if (total > limit)
        {
            var narrow = widths.Count(w => w == 64);
            var shrink = narrow == 0 ? double.PositiveInfinity : (total - limit) / narrow;
            if (shrink <= 20)
            {
                tile -= shrink;
                for (int i = 0; i < count; ++i) if (widths[i] == 64) widths[i] = tile;
                total = limit;
            }
        }
        var overflow = total > limit && limit >= 132;
        var viewport = Math.Max(1, limit - (overflow ? 84 : 0));
        if (overflow || total > limit)
        {
            tile = Math.Clamp(viewport - gap, 1, 64);
            for (int i = 0; i < count; ++i)
                if (widths[i] + gap > viewport) widths[i] = tile;
        }
        else
        {
            var statusReserve = width - total >= 316 ? 316 : width - total >= 236 ? 236 : reserved;
            // Replay and playback take precedence over ambient graphs.
            for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < count; i++)
            {
                var candidate = slots[i];
                if (candidate.Fixed || candidate.Width <= 64 || candidate.Priority != (pass == 0)) continue;
                var extra = candidate.Width - widths[i];
                if (total + extra > width - statusReserve) continue;
                widths[i] = candidate.Width;
                total += extra;
            }
        }
        for (int i = 0; i < count; ++i) edges[i + 1] = edges[i] + widths[i] + gap;
        overflow = overflow && edges[^1] > viewport;
        viewport = Math.Min(edges[^1], overflow ? viewport : limit);
        var used = viewport + (overflow ? 84 : 0);
        var spare = width - used - 28;
        var status = spare >= 288 ? 288 : spare >= 208 ? 208 : spare >= 104 ? 104 : 0;
        var guide = Math.Min(width, Math.Max(880, used + (status == 0 ? 0 : status + 28)));
        return new(new(tile, edges.Count(x => x <= viewport) - 1, viewport, status, guide, overflow), slots, edges, gap);
    }

    internal const double GuideHeight = 58;
    internal const double GuideRailGap = 8;
    internal const double RailHeight = 76;
    internal const double ContentGuideGap = 8;
    internal const double ReservedHeight = GuideHeight + GuideRailGap + RailHeight + ContentGuideGap;
    internal static ShellBands Bands(double availableHeight)
    {
        var height = double.IsFinite(availableHeight) ? Math.Max(0, availableHeight) : 0;
        var rail = Math.Min(RailHeight, height);
        var guide = Math.Min(GuideHeight, height - rail);
        var guideGap = Math.Min(GuideRailGap, height - rail - guide);
        var contentGap = Math.Min(ContentGuideGap, height - rail - guide - guideGap);
        return new(Math.Max(0, height - rail - guide - guideGap - contentGap), contentGap, guide, guideGap, rail);
    }
}
