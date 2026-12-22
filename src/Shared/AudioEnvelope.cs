using WidgetRail.WidgetProtocol;

namespace WidgetRail.Shared;

/// <summary>Time-aligned contours or a filled outline, clipped by the existing native slider.
/// A constant or silent recording is better represented by the stock seek bar.</summary>
internal static class AudioEnvelope
{
    // An odd number avoids sampling the same phase of every half-second
    // note in the reference clip. Keep both surfaces within the wire budget.
    internal const int WindowCount = 173;

    internal static DrawingDefinition? Create(ReadOnlySpan<byte> levels)
    {
        return levels.Length == WindowCount ? Outline(levels) : null;
    }

    // An unfilled track should remain legible on dense recordings. Draw
    // upper and lower contours at the sample times, preserving local dynamics.
    internal static DrawingDefinition? Contours(ReadOnlySpan<byte> levels)
    {
        if (levels.Length != WindowCount) return null;
        int low = 255, high = 0;
        foreach (byte sample in levels) { low = Math.Min(low, sample); high = Math.Max(high, sample); }
        if (high < 4 || high - low < Math.Max(3, high / 10)) return null;
        var upper = new List<DrawingCommand>(WindowCount);
        var lower = new List<DrawingCommand>(WindowCount);
        double previous = 0;
        for (int i = 0; i < WindowCount; i++)
        {
            double radius = 1 + 12d * (levels[i] - low) / (high - low);
            var x = i * 2;
            upper.Add(i == 0 ? new(DrawingVerb.Move, 0, 16 - radius) :
                new(DrawingVerb.Cubic, x, 16 - radius, x-1, 16 - previous, x-1, 16 - radius));
            lower.Add(i == 0 ? new(DrawingVerb.Move, 0, 16 + radius) :
                new(DrawingVerb.Cubic, x, 16 + radius, x-1, 16 + previous, x-1, 16 + radius));
            previous = radius;
        }
        return new((WindowCount - 1) * 2, 32,
            (DrawingLayer[])[new("upper", DrawingShape.Path, Stroke: DrawingPaint.Foreground, StrokeWidth: 1.45, Commands: upper),
             new("lower", DrawingShape.Path, Stroke: DrawingPaint.Foreground, StrokeWidth: 1.45, Commands: lower)])
            { Stretch = DrawingStretch.Fill, FixedStroke = true };
    }

    // Pin-sized views share the same analysis. Pool into equally spaced time
    // bins, retaining a short transient even when it falls between bin centers.
    internal static DrawingDefinition? Compact(ReadOnlySpan<byte> levels)
    {
        if (levels.Length != WindowCount) return null;
        Span<byte> bins = stackalloc byte[45];
        bins.Clear();
        for (int i = 0; i < levels.Length; i++)
        {
            int bin = (i * (bins.Length - 1) + (levels.Length - 1) / 2) / (levels.Length - 1);
            bins[bin] = Math.Max(bins[bin], levels[i]);
        }
        return Outline(bins);
    }

    private static DrawingDefinition? Outline(ReadOnlySpan<byte> levels)
    {
        int low = 255, high = 0;
        foreach (var sample in levels)
        {
            low = Math.Min(low, sample);
            high = Math.Max(high, sample);
        }
        if (high < 4 || high - low < Math.Max(3, high / 10)) return null;

        // Smooth adjacent windows in time rather than drawing an independent
        // vertical stroke per sample. Cubic handles stay inside both samples'
        // bounds. The narrow waist keeps progress legible through rests.
        Span<double> radius = stackalloc double[levels.Length];
        for (int i = 0; i < levels.Length; i++)
        {
            var sum = levels[Math.Max(0, i - 1)] + 2 * levels[i] + levels[Math.Min(levels.Length - 1, i + 1)];
            radius[i] = Math.Round(.9 + 12.6 * sum / (4 * high), 2);
        }

        const int middle = 16;
        var path = new List<DrawingCommand>(levels.Length * 2 + 1)
        {
            new(DrawingVerb.Move, 0, middle - radius[0])
        };
        for (int i = 1; i < levels.Length; ++i)
            Curve(i - 1, i, middle - radius[i - 1], middle - radius[i]);
        path.Add(new(DrawingVerb.Line, (levels.Length - 1) * 2, middle + radius[^1]));
        for (int i = levels.Length - 2; i >= 0; --i)
            Curve(i + 1, i, middle + radius[i + 1], middle + radius[i]);
        path.Add(new(DrawingVerb.Close));
        return new((levels.Length - 1) * 2, 32,
            (DrawingLayer[])[new("envelope", DrawingShape.Path, Fill: DrawingPaint.Foreground, Commands: path)])
            { Stretch = DrawingStretch.Fill };

        void Curve(int from, int to, double a, double b)
        {
            int half = from + to;
            path.Add(new(DrawingVerb.Cubic, to * 2, b, half, a, half, b));
        }
    }
}
