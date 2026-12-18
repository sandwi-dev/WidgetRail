using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Xaml;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.PlatformSettings;
using Layout = WidgetRail.OverlayFrontend.WinUI.Shell.ProductionShellGeometry.DockLayout;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class WidgetCatalogItemContent
{
    internal FrameworkElement DockStage => stage;
    internal FrameworkElement DockFace => face;
    internal WidgetCompositionTarget RevealTarget(Vector2 size) =>
        WidgetCompositionTarget.ForElement(face, revealViewport!, size);
}

internal sealed partial class OverlayShellPage
{
    // Layout commits once. Move the painted content independently of the
    // pointer lens, and never animate a ListView margin or width per frame.
    private sealed record DockFrame(double Width, double TrayWidth, double IconSize, double[] Centers, double[] Widths)
    {
        internal DockFrame Interpolate(DockFrame end, double t)
        {
            double Mix(double x, double y) => x + (y - x) * t;
            return new(Mix(Width, end.Width), Mix(TrayWidth, end.TrayWidth), Mix(IconSize, end.IconSize),
                Centers.Zip(end.Centers, Mix).ToArray(), Widths.Zip(end.Widths, Mix).ToArray());
        }
    }

    private sealed record DockRun(WidgetCompositionMotion Motion, List<WidgetMotionPlayback> Parts,
        DockFrame From, DockFrame To, long Started, TimeSpan Duration)
    {
        internal DockFrame Current()
        {
            var t = Math.Clamp(Stopwatch.GetElapsedTime(Started).TotalMilliseconds / Duration.TotalMilliseconds, 0, 1);
            return From.Interpolate(To, t * t * (3 - 2 * t));
        }
    }

    private DockRun? dockRun;
    private void StopDockMotion()
    {
        if (dockRun is not { } run) return;
        dockRun = null;
        run.Motion.Dispose();
        foreach (var part in run.Parts) part.Target.Dispose();
    }

    private async Task FinishDockMotionAsync(DockRun run)
    {
        try { await run.Motion.PlayAsync(run.Parts); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Diagnostics.FrontendFailureLog.Current.Write("dock-motion", error); }
        finally { if (ReferenceEquals(dockRun, run)) StopDockMotion(); }
    }

    private void UpdateDockMotion(Layout? prior, RailPreferences? settings, Layout next, bool sameWidth,
        double padding, double commands)
    {
        var duration = DockMotion.Duration(210);
        if (transferringDock || prior == null || settings == null || !sameWidth || !visible || retired || retainingExitPresentation ||
            !Tray.IsLoaded || Tray.ActualWidth < 1 || RadialOpen || draggingTile || reordering || dockContrast ||
            duration == TimeSpan.Zero || prior.Count != next.Count || next.Count == 0 ||
            !prior.Requests.Select(x => x.Id).SequenceEqual(next.Requests.Select(x => x.Id)))
        {
            StopDockMotion();
            return;
        }
        if (settings.Size == dock.Size && prior.Geometry == next.Geometry && prior.Edges.SequenceEqual(next.Edges)) return;

        DockFrame Frame(Layout layout, int size)
        {
            var g = layout.Geometry;
            var width = g.ViewportWidth + (g.Overflow ? 84 : 0);
            var status = g.StatusWidth + commands + (g.StatusWidth > 0 ? 14 + (commands > 0 ? 8 : 0) : commands > 0 ? 4 : 0);
            return new(width + status + 2 * padding, width, ProductionShellGeometry.DockIconSize(g.TileSize, size),
                Enumerable.Range(0, layout.Count).Select(i => layout.Mid(i) + (g.Overflow ? 42 : 0)).ToArray(),
                Enumerable.Range(0, layout.Count).Select(layout.Width).ToArray());
        }

        var from = dockRun?.Current() ?? Frame(prior, settings.Size);
        StopDockMotion();
        var to = Frame(next, dock.Size);
        if (from.TrayWidth <= 0 || to.TrayWidth <= 0) return;
        var parts = new List<WidgetMotionPlayback>();
        void Move(FrameworkElement layer, double width, double x, double sx = 1, double sy = 1, float opacity = 1)
        {
            if (width <= 0 || Math.Abs(x) < .1 && Math.Abs(sx - 1) < .001 && Math.Abs(sy - 1) < .001 && opacity == 1) return;
            var target = WidgetCompositionTarget.ForClippedDialog(layer, new((float)width, (float)ProductionShellGeometry.RailHeight));
            var pose = WidgetMotionPose.Identity with { Translation = new((float)x, 0, 0),
                Scale = new((float)sx, (float)sy, 1), Opacity = opacity };
            parts.Add(new(target, new(pose, WidgetMotionPose.Identity, duration)));
        }

        try
        {
            var left = Appearance.OverlayPosition == OverlayPosition.BottomLeft;
            var anchor = left ? 0 : Appearance.OverlayPosition == OverlayPosition.BottomRight ? 1 : .5;
            var shift = from.Width - to.Width;
            var origin = -anchor * shift;
            var trayDelta = from.TrayWidth - to.TrayWidth;
            Move(DockSurface, to.Width, origin + shift / 2, from.Width / to.Width);
            Move(RailStatusGroup, to.Width - to.TrayWidth, origin + (left ? 0 : shift));
            // Let the scroll viewer own offset changes during overflow.
            var zoom = next.Geometry.Overflow || prior.Geometry.Overflow ? 1 : from.TrayWidth / to.TrayWidth;
            Move(RailControls, to.TrayWidth, origin + (left ? shift - trayDelta : 0) + trayDelta / 2, zoom);
            foreach (var tile in statusTiles)
            {
                if (!tile.IsLoaded || tile.Descriptor is not { } item) continue;
                var i = RailItems.IndexOf(item);
                if (i < 0 || i >= next.Count || !DockSlotVisible(item)) continue;
                var width = to.Widths[i];
                var delta = (from.Centers[i] - from.TrayWidth / 2) / zoom - (to.Centers[i] - to.TrayWidth / 2);
                var ratio = width <= 64 ? from.IconSize / to.IconSize : 1;
                Move(tile.DockStage, width, delta, ratio / zoom, ratio);
                // Keep the icon at the leading edge as the slot opens. On collapse
                // bring the compact face back from there without retaining old data.
                var inset = (float)(width - from.Widths[i]) / 2;
                if (inset < -.5 && from.Widths[i] > 64)
                    Move(tile.DockFace, width, inset, opacity: .75f);
                else if (inset > .5 && width > 64)
                {
                    var reveal = tile.RevealTarget(new((float)width, (float)next.Geometry.TileSize));
                    parts.Add(new(reveal, new(WidgetMotionPose.Identity with
                        { Translation = new(inset, 0, 0), Insets = new(inset, 0, inset, 0), Opacity = .75f },
                        WidgetMotionPose.Identity, duration)));
                }
            }
            if (parts.Count == 0) return;
            if (parts.Count > WidgetCompositionMotion.MaximumTargets)
            {
                foreach (var part in parts) part.Target.Dispose();
                return;
            }
            dockRun = new(new(parts[0].Target.Compositor, DispatcherQueue), parts, from, to, Stopwatch.GetTimestamp(), duration);
            _ = FinishDockMotionAsync(dockRun);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            foreach (var part in parts) part.Target.Dispose();
            Diagnostics.FrontendFailureLog.Current.Write("dock-motion", error);
        }
    }
}
