using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetLineGraph
{
    internal void ValidateGraphModes()
    {
        var chart = this;
        var data = new LineGraphDefinition((GraphPoint[])[new(0, 2), new(1, 6), new(2, null), new(3, 1), new(4, 2)], 0, 4, 0, 6);
        void Render(string mode)
        {
            chart.Apply(data, mode, .2);
            chart.UpdateLayout();
        }
        void Check(int count, bool curved)
        {
            if (chart.line.Data is not PathGeometry path || path.Figures.Count != count ||
                path.Figures.Any(f => f.Segments.Count != 1 || (f.Segments[0] is BezierSegment) != curved))
                throw new InvalidOperationException("Graph missing a gap or using the wrong interpolation");
        }
        Render("linear");
        Check(2, false);
        Render("smooth");
        Check(2, true);
        Render("periodic");
        Check(6, true);
        var trace = chart.line.Data;
        if (chart.glow?.Data == null || ReferenceEquals(trace, chart.glow.Data) || chart.MotionLayer == null ||
            chart.latest.Visibility != Visibility.Collapsed || chart.plot.Clip == null)
            throw new InvalidOperationException("Invalid periodic viewport or shared glow geometry");
        chart.Apply(data with { Points = data.Points.ToArray() }, "periodic", .2);
        if (!ReferenceEquals(trace, chart.line.Data)) throw new InvalidOperationException("Repeated plot rebuilt");
        chart.Apply(data with { Points = Array.Empty<GraphPoint>() }, "periodic");
        if (chart.MotionLayer != null || chart.empty.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Empty graph retained active motion");
        Render("linear");
        Check(2, false);
        if (chart.MotionLayer != null || chart.plot.Clip != null || chart.latest.Visibility != Visibility.Visible ||
            chart.upper.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Leaving periodic mode lost history labels or the latest point");
    }

    internal string? ValidationEmptyText => empty.Visibility == Microsoft.UI.Xaml.Visibility.Visible ? empty.Text : null;
    internal int ValidationFigureCount => (line.Data as PathGeometry)?.Figures.Count ?? 0;
    internal bool ValidationBrushMatches => ReferenceEquals(line.Stroke, Foreground) && ReferenceEquals(upper.Foreground, Foreground);
    internal bool ValidationGeometryFits => line.Data is PathGeometry geometry && geometry.Figures.All(f =>
        f.StartPoint.X >= 0 && f.StartPoint.X <= plot.ActualWidth && f.Segments.OfType<LineSegment>().All(s =>
            s.Point.X >= 0 && s.Point.X <= plot.ActualWidth && s.Point.Y >= 0 && s.Point.Y <= plot.ActualHeight));
}
