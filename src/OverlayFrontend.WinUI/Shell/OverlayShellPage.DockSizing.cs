using Microsoft.UI.Dispatching;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private sealed class DockMeasure
    {
        internal readonly ProductionShellGeometry.StableDockWidth Stable = new();
        internal bool Changed;
#if ENABLE_WIDGET_VALIDATION
        internal int Measurements;
#endif
        internal (string? Title, string? Detail) Caption;
        internal (AppearanceSettings Appearance, double Scale, int Size, int Ceiling) Context;
        internal int Requested;
    }

    private readonly Dictionary<string, DockMeasure> dockMeasures = new(StringComparer.Ordinal);
    private DispatcherQueueTimer? dockShrinkTimer;
    private long dockShrinkDue;

    private void ScheduleDockShrink(long due)
    {
        if (due == 0 || dockShrinkDue != 0 && due >= dockShrinkDue) return;
        if (dockShrinkTimer == null)
        {
            dockShrinkTimer = DispatcherQueue.CreateTimer();
            dockShrinkTimer.IsRepeating = false;
            dockShrinkTimer.Tick += OnDockShrink;
        }
        dockShrinkTimer.Stop();
        dockShrinkDue = due;
        dockShrinkTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, due - Environment.TickCount64));
        dockShrinkTimer.Start();
    }

    private void OnDockShrink(DispatcherQueueTimer sender, object args)
    {
        dockShrinkDue = 0;
        // Re-evaluate current reports only. Pointer, drag and menu ownership
        // defer the reflow through the normal status refresh on exit.
        if (visible && !retired && !HoldDockTargets) QueueWidgetStatusRefresh();
    }

    private void ClearDockMeasures()
    {
        dockMeasures.Clear();
        dockShrinkDue = 0;
        if (dockShrinkTimer == null) return;
        dockShrinkTimer.Stop();
        dockShrinkTimer.Tick -= OnDockShrink;
        dockShrinkTimer = null;
    }

    // Compare at publication while the previous report is still available.
    // Retain only size state, never an old report or its artwork.
    private void InvalidateDockMeasure(WidgetPresentationActivity next)
    {
        var id = next.Authority.WidgetId;
        if (!dockMeasures.TryGetValue(id, out var entry) || hostDockDetails.ContainsKey(id)) return;
        var previous = reportedActivities.GetValueOrDefault(id);
        if (next.Activity.Icon?.WideRoot == null || previous?.Authority != next.Authority ||
            previous.WorkerRun != next.WorkerRun)
            dockMeasures.Remove(id);
        else if (!entry.Changed && !SameDockLayout(previous, next))
            entry.Changed = true;
    }

    private int DockContentWidth(BridgeWidgetDescriptor item, WidgetPresentationActivity? report,
        (string? Title, string? Detail) caption, int ceiling)
    {
        if (caption.Title == null && (report?.IconStyles == null || report.Activity.Icon?.WideRoot == null))
            return ceiling;
        if (caption.Title != null) report = null;
        if (!dockMeasures.TryGetValue(item.Id, out var entry)) dockMeasures[item.Id] = entry = new();
        var context = (Appearance, XamlRoot?.RasterizationScale ?? 1, dock.Size, ceiling);
        var reset = entry.Requested == 0 || entry.Context != context;
        if (reset || entry.Changed || entry.Caption != caption)
        {
            entry.Changed = false;
            entry.Context = context;
            entry.Caption = caption;
            entry.Requested = ceiling;
            try
            {
                double natural = 0;
                if (caption.Title != null)
                {
                    var title = WidgetCatalogItemContent.DockCaption(true);
                    var subtitle = WidgetCatalogItemContent.DockCaption(false);
                    title.Text = caption.Title;
                    subtitle.Text = caption.Detail ?? "";
                    title.Measure(new(double.PositiveInfinity, 42));
                    subtitle.Measure(new(double.PositiveInfinity, 42));
                    natural = Math.Max(title.DesiredSize.Width, subtitle.DesiredSize.Width) +
                        WidgetCatalogItemContent.DockDetailInset(true, dock.Size) + 6;
                }
                else if (report?.Activity.Icon is { WideRoot: { } root } icon && FitsText(root, report.IconStyles!))
                {
#if ENABLE_WIDGET_VALIDATION
                    ++entry.Measurements;
#endif
                    var width = WidgetViewPresenter.MeasureDockFragment(item, report, Appearance);
                    if (width > 0) natural = width + WidgetCatalogItemContent.DockDetailInset(icon.ImageNode() != null, dock.Size) + 9;
                }
                entry.Requested = ProductionShellGeometry.FitDockWidth(natural, ceiling);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Diagnostics.FrontendFailureLog.Current.Write("dock-measure", error);
            }
        }
        var widthNow = entry.Stable.Update(entry.Requested, Environment.TickCount64, reset);
        ScheduleDockShrink(entry.Stable.ShrinkAt);
        return widthNow;
    }

    // Charts need a stable plotting area as values change. A periodic curve
    // has no axes or labels and tiles into whatever width the text requests.
    private static bool FitsText(ViewNode root, IReadOnlyDictionary<string, BridgeNodeRenderStyles> styles)
    {
        var hasText = false;
        bool CanFit(ViewNode node)
        {
            if (node.Kind == ViewNodeKind.LineGraph &&
                styles.GetValueOrDefault(node.Id)?.Base.GetValueOrDefault("graph-curve")?.Text != "periodic") return false;
            if (node.Kind == ViewNodeKind.Text) hasText = true;
            foreach (var child in node.Children) if (!CanFit(child)) return false;
            return true;
        }
        return CanFit(root) && hasText;
    }

    // Playback updates can change the clock, progress and artwork identity
    // without changing any measured element. Compare only the bounded wide tree.
    private static bool SameDockLayout(WidgetPresentationActivity? prior, WidgetPresentationActivity? next)
    {
        if (ReferenceEquals(prior, next)) return true;
        if (prior?.Activity.Icon is not { WideRoot: { } before } oldIcon ||
            next?.Activity.Icon is not { WideRoot: { } after } newIcon ||
            (oldIcon.ImageNode() == null) != (newIcon.ImageNode() == null)) return false;
        return Same(before, after);

        bool Same(ViewNode a, ViewNode b)
        {
            if (a.Kind != b.Kind || a.Id != b.Id || a.Text != b.Text || a.GridCell != b.GridCell ||
                a.Glyph != b.Glyph || a.PackageIcon != b.PackageIcon || a.Children.Count != b.Children.Count) return false;
            if (a.GridLayout is { } grid)
            {
                if (b.GridLayout is not { } other || grid.ColumnSpacing != other.ColumnSpacing || grid.RowSpacing != other.RowSpacing ||
                    !grid.Columns.SequenceEqual(other.Columns) || !grid.Rows.SequenceEqual(other.Rows)) return false;
            }
            else if (b.GridLayout != null) return false;
            var left = prior.IconStyles?.GetValueOrDefault(a.Id)?.Base;
            var right = next.IconStyles?.GetValueOrDefault(b.Id)?.Base;
            if (left?.Count != right?.Count) return false;
            if (left != null)
                foreach (var pair in left)
                    if (right!.GetValueOrDefault(pair.Key) != pair.Value) return false;
            for (var i = 0; i < a.Children.Count; ++i)
                if (!Same(a.Children[i], b.Children[i])) return false;
            return true;
        }
    }
}
