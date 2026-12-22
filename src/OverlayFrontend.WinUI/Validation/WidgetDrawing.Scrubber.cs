using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.Shared;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class LineGraphValidationPage
{
    // Same data and track clipping, excluding audio analysis, layout and GPU work.
    private static async Task CheckScrubberAsync(StackPanel stack, ShellChromePalette palette, List<string> checks)
    {
        var samples = Enumerable.Range(0, AudioEnvelope.WindowCount)
            .Select(i => (byte)(196 + (i * 13 % 44))).ToArray();
        var original = AudioEnvelope.Create(samples)!;
        var contours = AudioEnvelope.Contours(samples)!;
        var played = new WidgetDrawing { Height = 28 };
        var rest = new WidgetDrawing { Height = 28 };
        var slider = new WidgetSlider { Minimum = 0, Maximum = 100, Value = 25 };
        var row = new Grid { Width = 256, Height = 52, Children = { played, rest, slider } };
        stack.Children.Insert(0, row);
        try
        {
            played.BindTrack(slider, false);
            rest.BindTrack(slider, true);
            foreach (var width in new[] { 256, 152 })
            {
                row.Width = width;
                foreach (var shape in new[] { original, contours })
                {
                    played.BenchmarkApply(shape, palette);
                    rest.BenchmarkApply(shape, palette);
                    await Task.Delay(130);
                    string name = shape.Layers[0].Id;
                    var paths = played.GeometryOf(name);
                    var costs = new double[500];
                    for (int i = -20; i < costs.Length; ++i)
                    {
                        long t = Stopwatch.GetTimestamp();
                        slider.Value = 5 + (i + 20) % 90;
                        if (i >= 0) costs[i] = Stopwatch.GetElapsedTime(t).TotalMicroseconds;
                    }
                    Array.Sort(costs);
                    if (played.Bounds.Width <= 1 || rest.Bounds.Width <= 1 ||
                        Math.Abs(played.Bounds.Right - rest.Bounds.Left) > .01 ||
                        !ReferenceEquals(paths, played.GeometryOf(name)))
                        throw new InvalidOperationException($"Clip continuity or geometry reuse failed for {name} at {width}");
                    var before = played.Bounds.Width;
                    slider.Value = 85;
                    if (played.Bounds.Width <= before || Math.Abs(played.Bounds.Right - rest.Bounds.Left) > .01)
                        throw new InvalidOperationException("Seek clips did not follow slider movement");
                    checks.Add(FormattableString.Invariant(
                        $"Seek {name} width={width} n=500 UI value and clips median={costs[250]:0.00}us p95={costs[474]:0.00}us"));
                }
            }
        }
        finally
        {
            played.Retire();
            rest.Retire();
            stack.Children.Remove(row);
        }
    }
}
