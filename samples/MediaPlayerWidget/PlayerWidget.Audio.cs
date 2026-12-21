using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MediaPlayer;

public sealed partial class PlayerWidget
{
    private static WidgetElement Music(MediaPlayerElement player, Item item, long revision, bool mini)
    {
        var prefix = mini ? "mini." : "";
        var seekId = prefix + "seek";
        var playId = prefix + "play";
        var muteId = prefix + "mute";
        var volumeId = prefix + "volume";
        var scrub = player.Timeline(seekId).FocusDown(playId);
        if (!mini) scrub = scrub.FocusUp("open");
        var elapsed = player.Position(prefix + "elapsed").Classes("clock");
        var length = player.Duration(prefix + "length").Classes("clock");
        var timeline = Timeline(player, scrub, mini, item == Audio);

        var metadata = UI.Stack(prefix + "metadata",
            UI.Text(item.Title, mini ? "mini.title" : "track").Classes(mini ? "mini-title" : "track"),
            UI.Text(item.Origin, prefix + "artist").Classes(mini ? "mini-artist" : "artist"))
            .Classes("metadata").TransitionContent(prefix + "identity", "item." + revision, 0);
        var sleeve = Sleeve(player, item, mini, prefix).TransitionContent(prefix + "artwork", "item." + revision, 0);
        var back = prefix + "back10";
        var next = prefix + "forward10";
        var play = player.PlayPause(playId, Icon("play", WidgetGlyph.Play), Icon("pause", WidgetGlyph.Pause))
            .FocusUp(seekId).FocusLeft(back).FocusRight(next).Classes("action", "primary", mini ? "mini-play" : "play");
        var mute = player.Mute(muteId, Icon("volume", WidgetGlyph.Volume), Icon("muted", WidgetGlyph.Muted))
            .FocusRight(volumeId).FocusUp(seekId).Classes("action", "mute");
        var volume = player.Volume(volumeId).RequireControllerActivation().FocusLeft(muteId).FocusRight(back)
            .FocusUp(seekId).Classes("volume");
        var sound = UI.Row(prefix + "sound", mute, volume).Classes("sound").AlignInGrid(vertical: GridCellAlignment.Center);
        var previous = player.Back10(back).FocusUp(seekId).FocusLeft(volumeId).FocusRight(playId)
            .Classes("action","skip").InGrid(column: 1).AlignInGrid(vertical: GridCellAlignment.Center);
        var forward = player.Forward10(next).FocusUp(seekId).FocusLeft(playId)
            .Classes("action","skip").InGrid(column: 3).AlignInGrid(vertical: GridCellAlignment.Center);
        var status = player.WithControls(new(MediaControlLayout.None)).Classes("audio-status");
        if (mini)
        {
            // The two native sliders each need their own row. Let volume use
            // the remaining width instead of mirroring the main player's spacer.
            var identity = UI.Grid("mini.album", [], [GridTrack.Auto(), GridTrack.Star()],
                sleeve.AlignInGrid(vertical: GridCellAlignment.Center),
                metadata.InGrid(column: 1).AlignInGrid(vertical: GridCellAlignment.Center))
                .Spacing(0, 14).Classes("album");
            var progress = UI.Grid("mini.times", [GridTrack.Auto()], [GridTrack.Auto(), GridTrack.Star(), GridTrack.Auto()],
                elapsed.AlignInGrid(vertical: GridCellAlignment.Center),
                timeline.InGrid(column: 1),
                length.InGrid(column: 2).AlignInGrid(vertical: GridCellAlignment.Center)).Spacing(0, 6);
            var transport = UI.Grid("mini.transport", [], [GridTrack.Star(), GridTrack.Auto(), GridTrack.Auto(), GridTrack.Auto()],
                sound, previous, play.InGrid(column: 2), forward).Spacing(0, 6).Classes("controls");
            return UI.Grid("pin", [GridTrack.Star(), GridTrack.Auto(), GridTrack.Auto()], [],
                identity, progress.InGrid(1), transport.InGrid(2),
                status.InGrid(rowSpan: 2)).Spacing(4, 0).Classes("mini-music");
        }

        var info = UI.Stack("info", metadata, timeline,
            UI.Grid("times", [], [GridTrack.Star(), GridTrack.Auto()], elapsed, length.InGrid(column: 1))).Classes("info");
        var body = UI.Grid("album", [], [GridTrack.Star(4), GridTrack.Star(6)],
            sleeve, info.InGrid(column: 1).AlignInGrid(vertical: GridCellAlignment.Center)).Spacing(0, 26).Classes("album");
        var controls = UI.Grid("transport", [],
            [GridTrack.Star(), GridTrack.Auto(), GridTrack.Auto(), GridTrack.Auto(), GridTrack.Star()],
            sound, previous, play.InGrid(column: 2), forward).Spacing(0, 16).Classes("controls");

        var header = UI.Grid("heading", [], [GridTrack.Auto(), GridTrack.Star(), GridTrack.Auto()],
            UI.Icon(WidgetGlyph.Headphones, "heading.icon", "Audio").Classes("heading-icon")
                .AlignInGrid(vertical: GridCellAlignment.Center),
            UI.Text("Media Player", "title").Classes("name").InGrid(column: 1).AlignInGrid(vertical: GridCellAlignment.Center),
            OpenButton(seekId).InGrid(column: 2)).Spacing(0, 10);
        return UI.Grid("main", [GridTrack.Auto(), GridTrack.Star(), GridTrack.Auto()], [],
            header, body.InGrid(1), controls.InGrid(2), status.InGrid(1)).Spacing(16, 0)
            .RememberChildFocus("play")
            .Shortcut(ControllerButton.LeftStick, "jump.header", "Open button")
            .Shortcut(ControllerButton.RightStick, "jump.transport", "Player")
            .Shortcut(ControllerButton.Y, "sources", "Open media").Classes("music");
    }

    private static WidgetIcon Icon(string name, WidgetGlyph fallback) =>
        WidgetIcon.PackageSvg("player." + name, WidgetPackageIconColorMode.ThemeTint, fallback);

    private static WidgetElement Sleeve(MediaPlayerElement player, Item item, bool mini, string prefix)
    {
        var cover = item.Artwork is { } key
            ? UI.Artwork(new(key), prefix + "cover", "Album artwork")
            : item == Audio
            ? (WidgetElement)UI.Icon(WidgetIcon.PackageSvg("player.sleeve", WidgetPackageIconColorMode.OriginalColor,
                WidgetGlyph.Music), prefix + "cover", "Morning light")
            : UI.Drawing(new(100, 100, [
                new("sky", DrawingShape.Rectangle, DrawingPaint.Foreground, Width: 100, Height: 100, Radius: 8, Opacity: .32),
                new("sun", DrawingShape.Ellipse, DrawingPaint.Text, X: 26, Y: 19, Width: 48, Height: 48, Opacity: .9),
                new("hills", DrawingShape.Path, DrawingPaint.Foreground, Commands: [
                    new(DrawingVerb.Move, 0, 52), new(DrawingVerb.Cubic, 100, 60, 30, 18, 65, 94),
                    new(DrawingVerb.Line, 100, 84), new(DrawingVerb.Cubic, 0, 70, 70, 100, 40, 45), new(DrawingVerb.Close)])
            ]), prefix + "cover").Classes("tint");
        if (mini) return UI.Grid("mini.sleeve", [], [], cover).Classes("mini-sleeve");

        var vinyl = new List<DrawingLayer>
        {
            new("record", DrawingShape.Ellipse, DrawingPaint.Surface, DrawingPaint.Muted, Width: 196, Height: 196, X: 2, Y: 2)
        };
        for (int i = 0; i < 18; i++)
        {
            var inset = 7 + i * 3;
            vinyl.Add(new("groove." + i, DrawingShape.Ellipse, Stroke: DrawingPaint.Text, StrokeWidth: .8,
                Opacity: i % 4 == 0 ? .22 : .10, X: inset, Y: inset, Width: 200 - 2 * inset, Height: 200 - 2 * inset));
        }
        vinyl.Add(new("label", DrawingShape.Ellipse, DrawingPaint.Foreground, X: 65, Y: 65, Width: 70, Height: 70));
        vinyl.Add(new("spindle", DrawingShape.Ellipse, DrawingPaint.Surface, X: 96, Y: 96, Width: 8, Height: 8));
        vinyl.Add(new("light", DrawingShape.Path, DrawingPaint.Text, Opacity: .12, Commands: [
            new(DrawingVerb.Move, 138, 84), new(DrawingVerb.Line, 170, 42),
            new(DrawingVerb.Cubic, 192, 103, 184, 60, 192, 80), new(DrawingVerb.Close)]));
        return UI.Grid("sleeve", [], [GridTrack.Star(), GridTrack.Star(3), GridTrack.Star()],
            UI.Drawing(new(200, 200, vinyl), "disc").WhilePlaying(player).Classes("tint", "vinyl").InGrid(column: 1, columnSpan: 2),
            cover.InGrid(columnSpan: 2)).Classes("sleeve");
    }

    private static readonly Lazy<DrawingDefinition?> SamplePeaks = new(LoadPeaks);

    // Hold the same layout while the host measures an authorized recording.
    // An unmeasured selection gets a simple progress line, never fake peaks.
    private static readonly DrawingDefinition Line = new(100, 32,
        [new("line", DrawingShape.Rectangle, DrawingPaint.Foreground, X: 0, Y: 14, Width: 100, Height: 4)])
        { Stretch = DrawingStretch.Fill };

    private static WidgetElement Timeline(MediaPlayerElement player, SliderElement slider, bool mini, bool sample)
    {
        bool measure = player.Media.Source.Kind is MediaPlayerSourceKind.PickedFile or MediaPlayerSourceKind.LocalFile;
        var peaks = sample ? SamplePeaks.Value : measure ? Line : null;
        if (peaks == null) return slider.Classes("progress");
        return UI.Grid(slider.Id + ".band", [GridTrack.Auto()], [GridTrack.Star()],
            Ink(false), Ink(true), slider.Classes("progress")).Classes("wave");

        WidgetElement Ink(bool remaining)
        {
            var band = UI.Drawing(peaks, slider.Id + (remaining ? ".remaining" : ".played"))
                .AsSliderTrack(slider.Id, remaining);
            return (measure ? band.WithAudioEnvelope(player) : band)
                .Classes(remaining ? "remaining" : "played", mini ? "mini-ink" : "ink")
                .AlignInGrid(vertical: GridCellAlignment.Center);
        }
    }

    // Build.ps1 measures the exact package PCM. There is no worker-side playback clock.
    private static DrawingDefinition? LoadPeaks()
    {
        try
        {
            using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "demo.peaks"));
            Span<byte> peaks = stackalloc byte[WidgetRail.Shared.AudioEnvelope.WindowCount];
            if (input.Length != peaks.Length) return null;
            input.ReadExactly(peaks);
            return WidgetRail.Shared.AudioEnvelope.Create(peaks);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
