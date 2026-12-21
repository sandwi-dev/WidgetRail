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

    // Decorative track for a host-owned stream with no decoded amplitude data.
    internal static DrawingDefinition StreamRibbon => CompactBass.Drawing;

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
