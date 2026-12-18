using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private static (RailIcon Icon, Dictionary<string, BridgeNodeRenderStyles> Styles) ReadDockFixture(string fixture, bool music)
    {
        using var file = JsonDocument.Parse(File.ReadAllText(fixture));
        var snapshot = SnapshotJson.Deserialize(System.Text.Encoding.UTF8.GetBytes(file.RootElement.GetProperty("snapshot").GetRawText()));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        var resolved = file.RootElement.GetProperty("renderStyles").Deserialize<Dictionary<string, BridgeNodeRenderStyles>>(options)!;
        var variants = snapshot.Root.DefaultFocusPresentation!.Children;
        var icon = new RailIcon(variants[0], music ? "Music" : "Performance")
        {
            WideRoot = variants[1], WideWidth = music ? 172 : 152,
            TallRoot = variants.Count > 2 ? variants[2] : null,
            MinimumHeight = variants.Count > 2 ? music ? 58 : 96 : 0,
            PreferredHeight = variants.Count > 2 ? music ? 66 : 116 : 0
        };
        if (!icon.IsValid()) throw new InvalidDataException("Invalid adaptive dock fixture");
        return (icon, resolved);
    }

    private static (RailIcon Icon, Dictionary<string, BridgeNodeRenderStyles> Styles) MusicMotionForValidation()
    {
        if (FrontendArguments.Value(Environment.GetCommandLineArgs(), "--music-motion-fixture") is { } fixture)
        {
            var (icon, resolved) = ReadDockFixture(fixture, true);
            if (!icon.IsValid()) throw new InvalidDataException("Invalid music icon fixture");
            return (icon, resolved);
        }
        var source = WrssParser.Parse("""
            @motion bars {
                duration: 860ms;
                easing: ease-in-out;
                0% { scale-y: .16; }
                40% { scale-y: 1; }
                100% { scale-y: .16; }
            }
            """);
        var timeline = WrssThemeCompiler.Compile(new[] { source.Document }).Theme!.Motions["bars"];
        var empty = new Dictionary<string, BridgeComputedStyleValue>();
        var styles = new Dictionary<string, BridgeNodeRenderStyles>();
        var children = new List<ViewNode>();
        var tracks = new List<GridTrackDefinition> { new() };
        for (var i = 0; i < 3; ++i)
        {
            var id = "bar" + i;
            tracks.Add(new(GridTrackSizing.Pixel, 5));
            children.Add(new() { Id = id, Kind = ViewNodeKind.Spacer, GridCell = new(0, i + 1, 2)
                { HorizontalAlignment = GridCellAlignment.Center, VerticalAlignment = GridCellAlignment.Center } });
            var props = new Dictionary<string, BridgeComputedStyleValue>
            {
                ["animation"] = new() { Kind = WrssValueKind.Keyword, Text = "bars infinite" },
                ["animation-delay"] = new() { Kind = WrssValueKind.Duration, Text = (i * 240) + "ms", Number = i * 240, Unit = "ms" },
                ["transform-origin"] = new() { Kind = WrssValueKind.Keyword, Text = "50% 100%" },
                ["background"] = new() { Kind = WrssValueKind.Color, Text = "#1ED760FF" },
                ["width"] = new() { Kind = WrssValueKind.Length, Number = 3, Unit = "px", Text = "3px" },
                ["height"] = new() { Kind = WrssValueKind.Length, Number = 18, Unit = "px", Text = "18px" }
            };
            styles[id] = new() { Animation = timeline, Base = props, Focused = props, Pressed = props };
        }
        children.Add(new() { Id = "song", Kind = ViewNodeKind.Text, Text = "Midnight" });
        children.Add(new() { Id = "artist", Kind = ViewNodeKind.Text, Text = "Night Drive", GridCell = new(1) });
        children.Add(new() { Id = "time", Kind = ViewNodeKind.Progress, AccessibilityLabel = "Progress",
            GridCell = new(2, 0, 1, 4), Value = 2, Maximum = 180 });
        foreach (var id in new[] { "compact", "wide", "song", "artist", "time" })
            styles[id] = new() { Base = empty, Focused = empty, Pressed = empty };
        var wide = new ViewNode { Id = "wide", Kind = ViewNodeKind.Grid, Children = children,
            GridLayout = new() { Columns = tracks, Rows = (GridTrackDefinition[])[new(), new(), new(GridTrackSizing.Pixel, 5)] } };
        return (new RailIcon(new ViewNode { Id = "compact", Kind = ViewNodeKind.Text, Text = "Music" }, "Midnight")
            { WideRoot = wide, WideWidth = 172, ProgressTimestamp = Environment.TickCount64 }, styles);
    }
}
