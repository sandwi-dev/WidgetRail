using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MediaPlayer;

public sealed partial class PlayerWidget
{
    public override WidgetView Render()
    {
        var state = model.Value;
        if (state.Current is not { } item)
        {
            var home = new WidgetView(Home(state), "file", Surface: Surface(612, 340, 464, 316));
            return state.Panel == Panel.Samples
                ? home.WithModal(new("examples", "Try a sample", Samples(), "audio", "dismiss") { FadeOnly = true, StyleClass = "samples-panel" })
                : home;
        }

        var player = UI.PersistentMediaPlayer(item.Source, "main.player", item.Title,
            new(Loop: item == Audio || item == Video, Volume: .35), state.Revision)
            .WithSystemControls(item == Audio || item == Video ? item.Title : "Media Player");
        var pin = player with { Id = "mini.player" };
        var mainView = item.Audio ? Music(player, item, state.Revision, false) : Film(player, item);
        var pinView = item.Audio ? Music(pin, item, state.Revision, true)
            : pin.WithControls(new(MediaControlLayout.Compact) { ShowSkipButtons = true }).Classes("player", "pin-picture");
        var view = new WidgetView(mainView, item.Audio ? "play" : "main.player",
            Surface: item.Audio ? Surface(744, 420, 512, 372) : VideoSurface(848, 496, 298))
        {
            FocusGroupEntryRequest = state.Focus,
            PinnedLayouts = [WidgetView.PinnedLayout("mini", "Mini player",
                item.Audio ? Surface(396, 208, 336, 196, compact: true) : VideoSurface(464, 352, 198, compact: true),
                pinView, initialFocusId: item.Audio ? "mini.play" : "mini.player")]
        };
        if (state.Panel != Panel.Sources) return view;

        var choices = new List<WidgetElement> { SourceButtons() };
        if (state.Error != null) choices.Add(Error(state.Error));
        choices.Add(UI.Text("Try a sample", "sample.label").Classes("section"));
        choices.Add(Samples());
        choices.Add(UI.Button("Stop playback", "stop", "stop").Icon(WidgetGlyph.Close).Classes("action", "quiet"));
        return view.WithModal(new("sources.menu", "Open media", UI.Stack("sources.content", choices.ToArray())
            .Classes("sources"), "file", "dismiss") { FadeOnly = true, StyleClass = "sources-panel" });
    }

    private static WidgetSurfaceHints Surface(double width, double height, double minimumWidth, double minimumHeight,
        bool compact = false) => new()
    {
        Mode = compact ? WidgetSurfaceMode.Compact : WidgetSurfaceMode.Standard,
        PreferredWidth = width, PreferredHeight = height, MinimumWidth = minimumWidth, MinimumHeight = minimumHeight,
        WidthMode = WidgetSurfaceAxisMode.Preferred, HeightMode = WidgetSurfaceAxisMode.Preferred,
        Appearance = WidgetSurfaceAppearance.DesktopAcrylic
    };

    private WidgetElement Home(State state)
    {
        var body = new List<WidgetElement>
        {
            UI.Icon(WidgetIcon.PackageSvg("player.sleeve", WidgetPackageIconColorMode.OriginalColor, WidgetGlyph.Music),
                "home.sleeve", "Morning light").Classes("home-sleeve"),
            UI.Text("Media Player", "title").Classes("home-title"),
            SourceButtons(),
            UI.Button("Try a sample", "samples", "samples").Classes("action", "quiet")
        };
        if (state.Error != null) body.Add(Error(state.Error));
        return UI.Stack("main", body.ToArray()).Classes("home");
    }

    private WidgetElement SourceButtons() =>
        UI.Grid("choices", [], [GridTrack.Star(), GridTrack.Star()],
            UI.Button("Open file", "file", "file").Icon(WidgetGlyph.Folder)
                .Busy(Operations.IsBusy(Picker)).FocusRight("location").Classes("action", "primary"),
            (UI.TextEntry("", "Open link", "open", "location", 2048) with
            {
                InputKind = TextEntryInputKind.Ordinary, AccessibilityLabel = "Open a direct HTTPS media link or local path"
            }).FocusLeft("file").Classes("action", "link").InGrid(column: 1))
            .Spacing(0, 10).Classes("choices");

    private static WidgetElement Samples() =>
        UI.Stack("sample.list",
            UI.Button("Morning light · Audio", "demo.audio", "audio").Icon(WidgetGlyph.Music)
                .FocusDown("video").Classes("action"),
            UI.Button("Motion study · Video", "demo.video", "video").Icon(WidgetGlyph.Play)
                .FocusUp("audio").Classes("action")).Classes("sample-list");

    private static WidgetElement Error(string message) => UI.Text(message, "error").Classes("warning");

    private static ButtonElement OpenButton(string down) => UI.Button("Open", "sources", "open")
        .Icon(WidgetGlyph.Folder, "Open media or stop playback").FocusDown(down).Classes("action", "open");

    // Match the inset on both sides of .cinema and .pin-picture.
    private static WidgetSurfaceHints VideoSurface(int pictureWidth, int minWidth, int minHeight, bool compact = false) =>
        Surface(pictureWidth + 12, pictureWidth * 9 / 16 + 12, minWidth, minHeight, compact);

    private static WidgetElement Film(MediaPlayerElement player, Item item) =>
        UI.Grid("main", [], [],
            player.WithControls(new(MediaControlLayout.Overlay) { ShowSkipButtons = true }).Classes("player", "picture"),
            player.VideoOverlay(UI.Grid("heading", [], [GridTrack.Star(), GridTrack.Auto()],
                UI.Text(item.Title, "track").Classes("video-title").AlignInGrid(vertical: GridCellAlignment.Center),
                OpenButton(player.Id).InGrid(column: 1))
                .Spacing(0, 14)).Classes("video-bar").AlignInGrid(vertical: GridCellAlignment.Start))
            .RememberChildFocus("main.player")
            .Shortcut(ControllerButton.LeftStick, "jump.header", "Open button")
            .Shortcut(ControllerButton.RightStick, "jump.transport", "Player")
            .Shortcut(ControllerButton.Y, "sources", "Open media").Classes("cinema");
}
