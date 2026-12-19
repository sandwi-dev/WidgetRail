using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MediaPlayer;

public sealed class PlayerWidget : Widget
{
    private sealed record Item(MediaPlayerSource Source, string Title, string Origin);
    private sealed record State(Item? Current, long Revision, string? Error = null);

    private static readonly Item Video = new(MediaPlayerSource.PackageAsset("payload/demo.mp4"), "Motion study", "Video sample");
    private static readonly Item Audio = new(MediaPlayerSource.PackageAsset("payload/demo.wav"), "Morning light", "Audio sample");
    private readonly WidgetModel<State> model;

    public PlayerWidget() => model = CreateModel(new State(Video, 1));

    public override WidgetView Render()
    {
        var state = model.Value;
        var item = state.Current;
        var audio = item != null && (item == Audio || Path.GetExtension(item.Source.Location)?.ToLowerInvariant() is
            ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac" or ".ogg" or ".opus" or ".wma");
        var main = new List<WidgetElement>
        {
            UI.Row("heading",
                UI.Stack("identity",
                    UI.Text("Media Player", "title").Classes("name"),
                    UI.Text(item?.Origin ?? "Choose a source", "origin").Classes("subtle")).Classes("identity"),
                UI.Button("Audio", "demo.audio", "audio").Classes("chip"),
                UI.Button("Video", "demo.video", "video").Classes("chip"),
                UI.Button("Stop", "stop", "stop").Classes("chip")).Classes("heading")
        };
        if (item != null)
        {
            if (audio)
                main.Add(UI.Row("album", Disc(), UI.Stack("info",
                    UI.Text("Now loaded", "label").Classes("subtle"),
                    UI.Text(item.Title, "track").Classes("track")).Classes("identity")).Classes("album"));
            else main.Add(UI.Text(item.Title, "track").Classes("track"));
            var mainPlayer = Player("main.player", audio ? MediaControlLayout.None : MediaControlLayout.Overlay);
            main.Add(mainPlayer.Classes(audio ? "audio-status" : "player"));
            if (audio)
            {
                main.Add(UI.Row("scrubber", mainPlayer.Position("elapsed").Classes("clock"),
                    mainPlayer.Timeline("seek").Classes("progress"), mainPlayer.Duration("length").Classes("clock")).Classes("scrubber"));
                main.Add(UI.Row("transport",
                    mainPlayer.PlayPause("play").FocusUp("seek").FocusRight("mute").Classes("play"),
                    mainPlayer.Mute("mute").FocusLeft("play").FocusRight("volume").Classes("mute"),
                    mainPlayer.Volume("volume").RequireControllerActivation().FocusLeft("mute").Classes("volume")).Classes("transport"));
            }
        }
        main.Add(UI.TextEntry("", "Paste a local file path or public HTTPS media link", "open", "location", 2048).Classes("location"));
        main.Add(UI.Text(state.Error ?? "Play continues when you close the overlay. Pin the mini player for desktop controls.",
            "help").Classes(state.Error == null ? "subtle" : "warning"));

        return new WidgetView(UI.Stack("main", main.ToArray()).Classes("surface"),
            item == null ? "audio" : audio ? "play" : "main.player",
            Surface: new WidgetSurfaceHints
            {
                PreferredWidth = 748, PreferredHeight = item == null ? 244 : audio ? 450 : 610,
                MinimumWidth = 480, MinimumHeight = item == null ? 210 : 420,
                WidthMode = WidgetSurfaceAxisMode.Preferred, HeightMode = WidgetSurfaceAxisMode.Preferred,
                Appearance = WidgetSurfaceAppearance.DesktopAcrylic
            })
        {
            PinnedLayouts = item == null ? [] : [WidgetView.PinnedLayout("mini", "Mini player", new()
            {
                Mode = WidgetSurfaceMode.Compact, Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
                PreferredWidth = 480, PreferredHeight = audio ? 180 : 322, MinimumWidth = 360, MinimumHeight = audio ? 180 : 244
            }, UI.Stack("pin",
                audio ? UI.Row("mini.album", Disc("mini.disc").Classes("mini-disc"),
                    UI.Text(item.Title, "mini.title").Classes("mini-title")).Classes("mini-album")
                    : UI.Text(item.Title, "mini.title").Classes("mini-title"),
                Player("mini.player", MediaControlLayout.Compact).Classes(audio ? "mini-audio" : "player"))
                .Classes(audio ? "mini-music" : "mini"), initialFocusId: "mini.player")]
        };

        MediaPlayerElement Player(string id, MediaControlLayout layout) =>
            UI.PersistentMediaPlayer(item!.Source, id, item.Title,
                new(Loop: item == Audio || item == Video, Volume: .35), state.Revision)
                .WithSystemControls(item == Audio || item == Video ? item.Title : "Media Player")
                .WithControls(new(layout));
    }

    private static WidgetElement Disc(string id = "disc") => UI.Drawing(new(96, 96, [
        new("sleeve", DrawingShape.Rectangle, DrawingPaint.Foreground, Width: 96, Height: 96, Radius: 12),
        new("vinyl", DrawingShape.Ellipse, DrawingPaint.Surface, X: 8, Y: 8, Width: 80, Height: 80),
        new("outer", DrawingShape.Ellipse, Stroke: DrawingPaint.Muted, Opacity: .38, X: 14, Y: 14, Width: 68, Height: 68),
        new("inner", DrawingShape.Ellipse, Stroke: DrawingPaint.Muted, Opacity: .38, X: 21, Y: 21, Width: 54, Height: 54),
        new("label", DrawingShape.Ellipse, DrawingPaint.Foreground, X: 32, Y: 32, Width: 32, Height: 32),
        new("hole", DrawingShape.Ellipse, DrawingPaint.Surface, X: 44, Y: 44, Width: 8, Height: 8)
    ]), id).Classes("disc");

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsActive) return ValueTask.CompletedTask;
        switch (action.ActionId)
        {
            case "demo.audio": Select(Audio); break;
            case "demo.video": Select(Video); break;
            case "stop": Select(null); break;
            case "open" when action.CommittedText is { } input:
                var text = input.Trim().Trim('"');
                if (text.Length == 0) break;
                if (MediaPlayerSource.IsLocalPath(text) && File.Exists(text))
                    Select(new(MediaPlayerSource.LocalFile(text), Label(Path.GetFileName(text)), "Local file"));
                else if (MediaPlayerSource.IsPublicMediaLocation(text) && Uri.TryCreate(text, UriKind.Absolute, out var uri)
                         && !uri.IsLoopback && uri.Query.Length == 0)
                    Select(new(uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)
                        ? MediaPlayerSource.PublicDash(text) : MediaPlayerSource.PublicFile(text),
                        Label(Path.GetFileName(uri.AbsolutePath)), uri.IdnHost));
                else model.Update(s => s with { Error = "Use an existing local file or a direct public HTTPS link without credentials or query parameters." });
                break;
        }
        return ValueTask.CompletedTask;
    }

    private void Select(Item? item) => model.Update(s => new State(item, s.Revision + 1));
    private static string Label(string name) => WidgetPlayerTimeline.Label(name, "Media");
}
