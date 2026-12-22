using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.Shared;

/// <summary>A waveform clipped to the live native value. The SDK scrubber owns the actual position,
/// pointer capture, controller adjustment, time labels and accessibility.</summary>
internal static class PlaybackScrubber
{
    private static readonly DrawingElement Bass = Ribbon("bass",
        [4, 8, 5, 13, 6, 10, 4, 16, 7, 13, 4, 9, 8, 14, 5, 11, 6, 9, 4, 12, 6, 16, 8, 11, 4], .78);
    private static readonly DrawingElement Lead = Ribbon("lead",
        [5, 10, 4, 7, 14, 4, 10, 5, 12, 6, 8, 4, 10, 5, 11, 5, 8, 5], .46);

    // Both Spotify pins travel in every snapshot. Shorter repeating paths
    // retain the two moving bands without tripling the main player's payload.
    private static readonly DrawingElement CompactBass = Ribbon("bass",
        [3, 9, 4, 16, 5, 10, 3, 13, 6, 9, 4, 15, 3, 7, 5, 12, 3], .78);
    private static readonly DrawingElement CompactLead = Ribbon("lead",
        [4, 7, 3, 10, 5, 13, 3, 6, 9, 3, 11, 7, 4], .46);

    // Two unfilled, periodic curves provide immediate motion while the native
    // timeline awaits local analysis. Each cycle joins with a flat tangent.
    internal static readonly DrawingDefinition StreamRibbon = new(160, 32,
        [Curve("bass", [0, -5, 11, -12, 8, -3, 0, 9, -8, 4, 0], 1.8, .94),
         Curve("lead", [0, 7, -6, 4, -10, 6, -5, 8, -7, 0], 1.25, .68)])
        { Stretch = DrawingStretch.Fill, FixedStroke = true };

    internal static DrawingDefinition LiveCurves(long revision) => StreamRibbon with
    {
        Layers = [StreamRibbon.Layers[0] with { Audio = new(AudioSignal.Bass, AudioProperty.ScaleY, .35, 1.12) },
                  StreamRibbon.Layers[1] with { Audio = new(AudioSignal.Treble, AudioProperty.ScaleY, .48, 1.25) }],
        RailPlaybackRevision = revision,
        AudioSmoothingMilliseconds = 75, AudioFallbackOpacity = .68
    };

    private static DrawingLayer Curve(string id, int[] values, double weight, double opacity)
    {
        var steps = values.Length - 1;
        var path = new List<DrawingCommand> { new(DrawingVerb.Move, 0, 16) };
        for (int i = 1; i <= 2 * steps; i++)
        {
            double control = 160d * (i - .5) / steps;
            var y = 16 + values[i % steps];
            path.Add(new(DrawingVerb.Cubic, 160d * i / steps, y, control, 16 + values[(i - 1) % steps], control, y));
        }
        return new(id, DrawingShape.Path, Stroke: DrawingPaint.Foreground, StrokeWidth: weight, Opacity: opacity, Commands: path);
    }

    internal static WidgetElement Decorate(ScrubberElement scrubber, bool playing, bool compact = false)
    {
        // Both sides share the same silhouette and amplitude envelope. WinUI
        // clips at the actual thumb, including between playback snapshots.
        var id = scrubber.Id + ".wave";
        return UI.Grid(id, [GridTrack.Auto()], [GridTrack.Star()],
            Band(compact ? CompactBass : Bass), Band(compact ? CompactLead : Lead), scrubber).Classes("playback-seek");

        WidgetElement Band(DrawingElement ribbon)
        {
            var name = ribbon.Id;
            var bandId = id + "." + name;
            var band = UI.Grid(bandId, [GridTrack.Star()], [GridTrack.Star()],
                Ink(false), Ink(true)).Classes("seek-band");
            if (playing) band = band.AddClasses("seek-envelope-" + name);
            return band.AlignInGrid(vertical: GridCellAlignment.Start);

            DrawingElement Ink(bool remaining)
            {
                var ink = (ribbon with { Id = bandId + (remaining ? ".remaining" : ".played") })
                    .AsSliderTrack(scrubber.SliderId, remaining).Classes("seek-" + name);
                if (remaining) ink = ink.AddClasses("remaining");
                return playing ? ink.AddClasses("moving") : ink;
            }
        }
    }

    // The second cycle scrolls in as the first leaves the clipped drawing.
    // Horizontal tangents and identical end heights keep the join continuous.
    private static DrawingElement Ribbon(string name, int[] peaks, double opacity)
    {
        int steps = peaks.Length - 1;
        const int mid = 22, period = 192;
        var path = new List<DrawingCommand> { new(DrawingVerb.Move, 0, mid) };
        for (int i = 0; i < 2 * steps; i++) Curve(i, i + 1, -1);
        for (int i = 2 * steps; i > 0; i--) Curve(i, i - 1, 1);
        path.Add(new(DrawingVerb.Close));
        return UI.Drawing(new(period, mid * 2, [
            new(name, DrawingShape.Path, DrawingPaint.Foreground, DrawingPaint.Foreground,
                StrokeWidth: 1, Opacity: opacity, Commands: path)
        ]) { Stretch = DrawingStretch.Fill, FixedStroke = true }, name);

        void Curve(int a, int b, int sign)
        {
            var middle = period * (a + b) / (steps * 2);
            var end = mid + sign * peaks[b % steps];
            path.Add(new(DrawingVerb.Cubic, period * b / steps, end,
                middle, mid + sign * peaks[a % steps], middle, end));
        }
    }
}
