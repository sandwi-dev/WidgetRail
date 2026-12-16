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

    internal readonly record struct DockPose(float Scale, float X, float Y, float BadgeX, float BadgeTop, float BadgeBottom, float DotX, float DotY);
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

    internal static double Lens(double distance, double icon, double pitch, int percent)
    {
        if (!double.IsFinite(distance) || icon <= 0 || pitch <= 0 || percent <= 0 || Math.Abs(distance) >= 2) return 0;
        var peak = Math.Min(Math.Min(percent / 100d, 60 / icon - 1), (pitch - icon - 2) / (icon * .75));
        return Math.Max(0, peak) * (.5 + .5 * Math.Cos(distance * Math.PI / 2));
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
    internal static RailGeometry Rail(double availableWidth, int count, bool centered = true, int gap = 14, double fraction = .6)
    {
        var width = double.IsFinite(availableWidth) ? Math.Max(1, availableWidth) : 1;
        count = Math.Max(0, count);
        var capacity = Math.Min(width, Math.Max(width * fraction, 192));
        var allTile = count > 0 ? (capacity - count * gap) / count : 64;
        var tile = allTile >= 44 ? Math.Min(64, allTile) : 64;
        var overflow = count * (tile + gap) > capacity && capacity >= 132;
        var inner = Math.Max(1, capacity - (overflow ? 84 : 0));
        var visible = Math.Min(count, Math.Max(1, (int)Math.Floor(inner / (tile + gap))));
        if (inner < tile + gap) tile = Math.Max(1, inner - gap);
        var viewport = Math.Min(inner, visible * (tile + gap));
        var spare = width - viewport - (overflow ? 84 : 0);
        var statusSpace = Math.Max(0, spare - 28) / (centered ? 2 : 1);
        // Two 48-DIP utility buttons plus their gap remain together. Only the
        // clock/connectivity content disappears at compact widths.
        var status = statusSpace >= 288 ? 288d : statusSpace >= 208 ? 208d : statusSpace >= 104 ? 104d : 0;
        var railEnvelope = viewport + (overflow ? 84 : 0) + (status > 0 ? status * (centered ? 2 : 1) + 28 : 0);
        return new(tile, visible, viewport, status, Math.Min(width, Math.Max(880, railEnvelope)), overflow);
    }
}
