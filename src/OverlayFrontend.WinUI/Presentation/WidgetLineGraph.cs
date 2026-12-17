using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;
using Windows.Foundation;
using PlotPath = Microsoft.UI.Xaml.Shapes.Path;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

/// <summary>Bounded native geometry. Updating samples never replaces the focus tree.</summary>
internal sealed partial class WidgetLineGraph : UserControl
{
    private readonly Grid root = new() { RowSpacing = 4 };
    private readonly TextBlock upper = new() { FontSize = 12 };
    private readonly TextBlock lower = new() { FontSize = 12 };
    private readonly TextBlock empty = new() { Text = "No samples", HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new(12, 0, 12, 0) };
    private readonly Grid plot = new();
    private readonly PlotPath line = new() { StrokeThickness = 2 };
    private readonly PlotPath grid = new() { StrokeThickness = 1, Opacity = .25 };
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse latest = new() { Width = 5, Height = 5,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private LineGraphDefinition? graph;
    private readonly bool compact;
    private string? curve;
    private Canvas? period;
    private PlotPath? glow;
    private double glowOpacity;
    internal FrameworkElement? MotionLayer => empty.Visibility == Visibility.Collapsed ? period : null;

    internal WidgetLineGraph(bool compact = false)
    {
        this.compact = compact;
        IsTabStop = false; IsHitTestVisible = false; Height = 150; MinHeight = 80;
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetRow(plot, 1); Grid.SetRow(lower, 2);
        plot.Children.Add(grid); plot.Children.Add(line); plot.Children.Add(latest); plot.Children.Add(empty);
        root.Children.Add(upper); root.Children.Add(plot); root.Children.Add(lower);
        if (compact)
        {
            Height = double.NaN; MinHeight = 0; root.RowSpacing = 0;
            upper.Visibility = lower.Visibility = grid.Visibility = Visibility.Collapsed;
            line.StrokeThickness = 1.5;
        }
        Content = root;
        plot.SizeChanged += (_, _) => Draw();
        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => ApplyBrush());
        Loaded += (_, _) => { ApplyBrush(); Draw(); };
    }

    internal void Apply(LineGraphDefinition definition, string? interpolation = null, double halo = 0)
    {
        // Status refreshes can reissue an identical plot with a new points list.
        if (curve == interpolation && glowOpacity == halo && graph is { } prior &&
            (prior == definition || (prior with { Points = definition.Points }) == definition &&
                prior.Points.SequenceEqual(definition.Points))) return;
        curve = interpolation;
        glowOpacity = Math.Clamp(halo, 0, 1);
        graph = definition;
        var repeating = curve == "periodic";
        if (repeating != (period != null))
        {
            if (repeating)
            {
                // Canvas keeps the repeated geometry out of intrinsic sizing.
                plot.Children.Remove(line);
                period = new Canvas();
                plot.Children.Insert(1, period);
                period.Children.Add(line);
            }
            else
            {
                period!.Children.Clear();
                plot.Children.Remove(period);
                period = null;
                glow = null;
                plot.Clip = null;
                Canvas.SetLeft(line, 0);
                plot.Children.Insert(1, line);
            }
            upper.Visibility = lower.Visibility = grid.Visibility = compact || repeating ? Visibility.Collapsed : Visibility.Visible;
            root.RowSpacing = compact || repeating ? 0 : 4;
        }
        if (period != null && glowOpacity > 0)
        {
            if (glow == null)
            {
                glow = new PlotPath { StrokeThickness = line.StrokeThickness + 3, Stroke = Foreground };
                period.Children.Insert(0, glow);
            }
            glow.Opacity = glowOpacity;
        }
        else if (glow != null)
        {
            period!.Children.Remove(glow);
            glow = null;
        }
        var maximum = definition.EffectiveMaximum;
        upper.Text = Label(maximum, definition.Unit);
        lower.Text = Label(definition.Minimum, definition.Unit);
        var values = definition.Points.Where(p => p.Value.HasValue).Select(p => p.Value!.Value).ToArray();
        empty.Text = definition.EmptyText ?? "No samples";
        empty.Visibility = values.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetFullDescription(this, values.Length == 0 ? empty.Text :
            $"Latest {Label(values[^1], definition.Unit)}; minimum {Label(values.Min(), definition.Unit)}; maximum {Label(values.Max(), definition.Unit)}.");
        Draw();
    }

    private void ApplyBrush()
    {
        if (glow != null) glow.Stroke = Foreground;
        line.Stroke = Foreground; grid.Stroke = Foreground; latest.Fill = Foreground;
        upper.Foreground = Foreground; lower.Foreground = Foreground; empty.Foreground = Foreground;
    }

    private void Draw()
    {
        if (graph is null || plot.ActualWidth <= 0 || plot.ActualHeight <= 0) return;
        var repeating = period != null;
        var width = repeating ? plot.ActualWidth : Math.Max(1, plot.ActualWidth - 6);
        var height = Math.Max(1, plot.ActualHeight - 6);
        line.Data = Trace(graph, width, height, repeating, out var last);
        latest.Visibility = !repeating && last.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (repeating)
        {
            plot.Clip = new RectangleGeometry { Rect = new(0, 0, width, plot.ActualHeight) };
            Canvas.SetLeft(line, -width);
            if (glow != null)
            {
                // Each WinUI Path requires its own Geometry instance.
                glow.Data = Trace(graph, width, height, true, out _);
                Canvas.SetLeft(glow, -width);
            }
            return;
        }
        if (last is { } end) latest.Margin = new(end.X - 2.5, end.Y - 2.5, 0, 0);
        var guides = new PathGeometry();
        foreach (var fraction in new[] { 0d, .5, 1 })
        {
            var figure = new PathFigure { StartPoint = new(3, 3 + height * fraction), IsFilled = false };
            figure.Segments.Add(new LineSegment { Point = new(3 + width, 3 + height * fraction) });
            guides.Figures.Add(figure);
        }
        grid.Data = guides;
    }

    private PathGeometry Trace(LineGraphDefinition graph, double width, double height, bool repeating, out Point? last)
    {
        var geometry = new PathGeometry();
        PathFigure? segment = null;
        last = null;
        var maximum = graph.EffectiveMaximum;
        // A copy on either side supports both shift directions up to one
        // viewport. Composition moves the layer without rebuilding paths.
        for (int copy = 0; copy < (repeating ? 3 : 1); ++copy)
        {
            segment = null;
            foreach (var sample in graph.Points)
            {
                if (sample.Value is not { } value) { segment = null; last = null; continue; }
                var x = (sample.X - graph.XMinimum) / (graph.XMaximum - graph.XMinimum);
                var point = new Point((repeating ? 0 : 3) + width * (copy + x),
                    3 + height * (1 - (value - graph.Minimum) / (maximum - graph.Minimum)));
                if (segment is null) { segment = new() { StartPoint = point, IsFilled = false }; geometry.Figures.Add(segment); }
                else if (curve is "smooth" or "periodic" && last is { } start)
                {
                    // Horizontal tangents stay inside both sample bounds.
                    var mid = (start.X + point.X) * .5;
                    segment.Segments.Add(new BezierSegment
                        { Point1 = new(mid, start.Y), Point2 = new(mid, point.Y), Point3 = point });
                }
                else segment.Segments.Add(new LineSegment { Point = point });
                last = point;
            }
        }
        return geometry;
    }

    private static string Label(double value, string unit) => value.ToString("0.#", CultureInfo.CurrentCulture) +
        (string.IsNullOrEmpty(unit) ? "" : " " + unit);
}
