using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Widgets;

// The activity service coalesces reports and fences worker retirement. Only
// construct the common two-line presentation here. Never open a data source.
internal static class LiveRailTile
{
    internal static string Line(string value, int limit = 96)
    {
        var text = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (text.Length <= limit) return text;
        return text[..(char.IsHighSurrogate(text[limit - 2]) ? limit - 2 : limit - 1)] + "…";
    }

    internal static async ValueTask UpdateAsync(WidgetHostServices host, WidgetElement? compact = null,
        string title = "", string detail = "", WidgetElement? symbol = null,
        double elapsed = 0, double duration = 0, bool advance = false, WidgetElement? coverCaption = null)
    {
        if (!host.Capabilities.IsAvailable) return;
        try
        {
            if (compact == null)
            {
                await host.Rail.ClearIconAsync().ConfigureAwait(false);
                return;
            }
            var timed = duration > 0 && double.IsFinite(duration) && double.IsFinite(elapsed);
            int col = symbol == null ? 0 : 1;
            var children = new List<WidgetElement>
            {
                UI.Text(Line(title), "rail.title").Classes("live-title").InGrid(0, col),
                UI.Text(Line(detail), "rail.detail").Classes("live-detail").InGrid(1, col)
            };
            if (symbol != null) children.Add(symbol.Classes("live-symbol").InGrid(rowSpan: 2)
                .AlignInGrid(GridCellAlignment.Start, GridCellAlignment.Center));
            if (timed) children.Add(UI.Progress(Math.Clamp(elapsed, 0, duration), duration, "rail.progress", "Elapsed")
                .Classes("live-progress").InGrid(2, col));
            var wide = UI.Grid("rail.details",
                timed ? [GridTrack.Star(), GridTrack.Star(), GridTrack.Pixel(5)] : [GridTrack.Star(), GridTrack.Star()],
                symbol == null ? [GridTrack.Star()] : [GridTrack.Pixel(32), GridTrack.Star()],
                children.ToArray()).Classes("live-details");
            if (coverCaption != null)
            {
                await host.Rail.SetIconAsync(compact, Line(title + " · " + detail),
                    layout: new(wide, 182) { Tall = coverCaption, UseArtworkBackground = true,
                        MinimumHeight = 92, PreferredHeight = 112 }).ConfigureAwait(false);
                return;
            }
            await host.Rail.SetIconAsync(compact, Line(title + " · " + detail),
                advanceProgressInSeconds: timed && advance, layout: new(wide, 182)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException
            or OperationCanceledException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            // Optional presentation cannot interrupt playback, calls or a game.
            // A late rejection must never clear a newer report.
        }
    }
}
