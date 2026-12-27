using WidgetRail.WidgetSdk;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.Shared;

internal static class PlaybackRailIcon
{
    internal static string Line(string? value, string fallback, int limit = 96)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var clean = string.Concat(value.Where(c => !char.IsControl(c))).Trim();
        if (clean.Length == 0) return fallback;
        if (clean.Length <= limit) return clean;
        return clean[..(char.IsHighSurrogate(clean[limit - 2]) ? limit - 2 : limit - 1)] + "…";
    }

    internal static ValueTask<WidgetActivityReceipt> PublishAsync(WidgetRailService rail, string url, string? title,
        string? artist, CancellationToken token, bool buffering = false)
    {
        // Keep the spoken and hover copy independent of the short visual
        // lines. Leave room for the separator and optional buffering state.
        var name = Line(title, "Unknown track", 246);
        var performer = Line(artist, "", 246);
        var spoken = performer.Length == 0 ? name : $"{name} by {performer}";
        var hint = performer.Length == 0 ? name : $"{name} — {performer}";
        if (buffering) spoken = "Buffering. " + spoken;
        var children = new List<WidgetElement>
        {
            UI.Text(Line(name, "Unknown track"), "track.title").Classes("rail-title")
        };
        if (buffering) children.Add(UI.Text("Buffering…", "track.status").Classes("rail-status").InGrid(1));
        else AddWaves(children, "track");

        var wide = UI.Grid("track.info", [GridTrack.Pixel(19), GridTrack.Star()],
            [GridTrack.Star()], children.ToArray()).Classes("rail-info");
        var rows = new List<WidgetElement> { UI.Text(Line(name, "Unknown track"), "desk.title").Classes("rail-title") };
        if (performer.Length > 0)
            rows.Add(UI.Text(Line(performer, ""), "desk.artist").Classes("rail-artist").InGrid(1));
        if (buffering) rows.Add(UI.Text("Buffering…", "desk.status").Classes("rail-status").InGrid(2));
        else AddWaves(rows, "desk", 2);
        var tall = UI.Grid("desk.info", [GridTrack.Pixel(20), GridTrack.Pixel(performer.Length > 0 ? 17 : 2), GridTrack.Star()],
            [GridTrack.Star()], rows.ToArray()).Classes("rail-info");
        return rail.SetIconAsync(Create(url, buffering), spoken, token,
            layout: new(wide, 172) { Tall = tall, MinimumHeight = 58, PreferredHeight = 66, ToolTip = hint });
    }

    // One cycle per curve, with matching end heights for continuous travel.
    // The two paths drift independently of the amplitude envelopes.
    private static readonly LineGraphDefinition Bass = new([
        new(0, .34), new(15, -.44), new(37, .96), new(58, -.86), new(80, .5), new(91, -.19), new(100, .34)
    ], 0, 100, -1, 1);
    private static readonly LineGraphDefinition Lead = new([
        new(0, -.52), new(12, .3), new(26, -.35), new(42, .91), new(57, -.98),
        new(71, .54), new(80, -.16), new(89, .32), new(100, -.52)
    ], 0, 100, -1, 1);

    internal static void AddWaves(List<WidgetElement> children, string prefix, int row = 1)
    {
        children.Add(Layer("bass", Bass));
        children.Add(Layer("lead", Lead));

        WidgetElement Layer(string name, LineGraphDefinition shape)
        {
            var id = prefix + "." + name;
            return UI.Grid(id, [GridTrack.Star()], [GridTrack.Star()],
                UI.LineGraph("Playback", shape, id + ".curve").Classes("rail-curve", "rail-curve-" + name))
                .Classes("rail-envelope", "rail-envelope-" + name).InGrid(row);
        }
    }

    private static WidgetElement Create(string url, bool buffering)
    {
        var image = MediaPlayerSource.IsPublicMediaLocation(url)
            ? UI.PublicImage(url, "cover", "Album cover")
            : UI.Image(url, "cover", "Album cover");
        if (buffering) return image;
        var children = new List<WidgetElement>
        {
            image.InGrid(rowSpan: 2),
            UI.Spacer("cover.shade").Classes("rail-wave-shade").InGrid(1)
        };
        AddWaves(children, "cover");
        return UI.Grid("playing", [GridTrack.Star(), GridTrack.Pixel(15)],
            [GridTrack.Star()], children.ToArray()).Classes("rail-info");
    }
}
