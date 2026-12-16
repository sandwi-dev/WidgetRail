using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.Shared;

internal static class PlaybackRailIcon
{
    // The album remains square. Overlay a short inset track on its bottom edge.
    internal static WidgetElement Create(string url, double seconds, double duration)
    {
        var image = UI.Image(url, "cover", "Album cover");
        if (!(duration > 0) || !double.IsFinite(duration) || !double.IsFinite(seconds)) return image;
        return UI.Grid("playing",
            [GridTrack.Star(), GridTrack.Pixel(6)],
            [GridTrack.Pixel(5), GridTrack.Star(), GridTrack.Pixel(5)],
            image.InGrid(rowSpan: 2, columnSpan: 3),
            UI.Progress(Math.Clamp(seconds, 0, duration), duration, "elapsed", "Elapsed")
                .Classes("playback-rail-progress").InGrid(1, 1));
    }
}
