using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using Button = WidgetRail.WidgetProtocol.ControllerButton;

namespace WidgetRail.FirstPartyWidgets.ControllerMapper;

public sealed partial class ControllerMapperWidget
{
    private static readonly WidgetSurfaceHints Size = new()
    {
        Mode = WidgetSurfaceMode.Standard, Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
        PreferredWidth = 1180, PreferredHeight = 690, MinimumWidth = 840, MinimumHeight = 510
    };

    private static string Name(Button? value, ControllerMappingSnapshot data) => value switch
    {
        Button.LeftStick => data.PlayStation ? "L3" : "Left stick click",
        Button.RightStick => data.PlayStation ? "R3" : "Right stick click",
        Button.LeftBumper => data.PlayStation ? "L1" : "Left bumper",
        Button.RightBumper => data.PlayStation ? "R1" : "Right bumper",
        Button.DPadDown => "D-pad down", Button.DPadUp => "D-pad up",
        Button.DPadLeft => "D-pad left", Button.DPadRight => "D-pad right",
        Button.A => data.PlayStation ? "Cross" : "A",
        Button.B => data.PlayStation ? "Circle" : "B",
        Button.X => data.PlayStation ? "Square" : "X",
        Button.Y => data.PlayStation ? "Triangle" : "Y",
        _ => "Disabled"
    };

    private static WidgetElement Key(string id, Button? button, ControllerMappingSnapshot data, bool faceLabel = true)
    {
        if (button is not { } key) return UI.Text("Disabled", id).Classes("mapper-muted", "map-column");
        var face = key is Button.A or Button.B or Button.X or Button.Y;
        var glyph = UI.ControllerGlyph(key, id + ".glyph", Name(key, data)).Classes(
            key is Button.LeftBumper or Button.RightBumper ? "map-bumper" : "map-symbol");
        if (face && !faceLabel) return glyph;
        return UI.Row(id, glyph, UI.Text(face ? "Button" : Name(key, data), id + ".name").Classes("map-key-name"))
            .Classes("map-column", "map-inline");
    }

    // Marker positions in the 600 x 360 view boxes. Only this layer follows focus.
    private static WidgetElement Marker(string id, Button source, bool sony)
    {
        int face = sony ? 464 : 453, x = sony ? 136 : 224, y = sony ? 122 : 197;
        var (cx, cy, width, height) = source switch
        {
            Button.A => (face, 163, 54, 54), Button.B => (face + 41, 122, 54, 54),
            Button.X => (face - 41, 122, 54, 54), Button.Y => (face, 81, 54, 54),
            Button.LeftStick => sony ? (224, 197, 100, 100) : (147, 126, 100, 100),
            Button.RightStick => (376, 197, 100, 100),
            Button.LeftBumper => (148, 35, 110, 48), Button.RightBumper => (452, 35, 110, 48),
            Button.DPadUp => (x, y - 26, 38, 38), Button.DPadDown => (x, y + 26, 38, 38),
            Button.DPadLeft => (x - 26, y, 38, 38), Button.DPadRight => (x + 26, y, 38, 38),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
        static GridTrackDefinition[] Tracks(int extent, int center, int size) =>
            [GridTrack.Star(center - size / 2), GridTrack.Star(size), GridTrack.Star(extent - center - size / 2)];
        return UI.Grid(id + ".plane", Tracks(360, cy, height), Tracks(600, cx, width),
            UI.Grid(id + ".marker", [GridTrack.Star()], [GridTrack.Star()], UI.Spacer(id + ".fill"))
                .Classes("map-highlight").InGrid(1, 1)).Classes("map-controller");
    }

    private static WidgetElement Diagram(string id, Button source, ControllerMappingSnapshot data, Draft draft)
    {
        var target = draft.Layout.Bindings[source];
        var input = data.PlayStation ? "PlayStation layout" : "Xbox layout";
        var output = data.DualSenseOutput ? "DualSense output" : "Xbox 360 output";
        return UI.Grid(id, [GridTrack.Star(), GridTrack.Pixel(264), GridTrack.Star()], [GridTrack.Star()],
            UI.Text(data.Exclusive ? $"{input}  ·  {output}" : input, id + ".device").Classes("mapper-muted")
                .AlignInGrid(GridCellAlignment.Center, GridCellAlignment.Center),
            Marker(id, source, data.PlayStation).InGrid(1).AlignInGrid(GridCellAlignment.Center, GridCellAlignment.Center),
            UI.Row(id + ".caption", Key(id + ".input", source, data, false),
                UI.Icon(WidgetGlyph.Forward, id + ".arrow", "sends").Classes("map-arrow"),
                Key(id + ".output", target, data, false)).Classes("map-inline", "map-caption")
                .InGrid(2).AlignInGrid(GridCellAlignment.Center, GridCellAlignment.Center)).Classes("map-diagram");
    }

    private static WidgetElement MappingRow(Button key, ControllerMappingSnapshot data, Draft draft, bool test)
    {
        var id = "row." + key;
        var output = draft.Layout.Bindings[key];
        var changed = output != draft.Base.Bindings[key];
        var row = UI.ActionSurface("edit." + key, id,
            $"{Name(key, data)} sends {Name(output, data)}" + (changed ? ", unsaved" : ""),
            ActionSurfaceOrientation.Horizontal, Key(id + ".in", key, data),
            UI.Icon(WidgetGlyph.Forward, id + ".arrow", "sends").Classes("map-arrow"),
            Key(id + ".out", output, data),
            UI.Icon(changed ? WidgetGlyph.Edit : WidgetGlyph.ChevronRight, id + ".status", changed ? "Unsaved" : "Edit")
                .Classes("map-trailing"));
        if (!test && output != key)
        {
            var pair = output is { } partner && draft.Layout.Bindings[partner] == key;
            row = row.Shortcut(Button.X, pair ? "Reset pair" : "Reset", actionId: "reset." + key);
        }
        return row.Classes("map-row", changed ? "map-pending" : output != key ? "map-custom" : "map-plain")
            .PresentOnFocus(Diagram(id + ".figure", key, data, draft));
    }

    public override WidgetView Render()
    {
        var s = model.Value;
        if (s.Data is not { } data || s.Editor is not { } draft)
            return new(UI.Stack("mapper.start",
                UI.Text("Controller mapper", "title").Classes("mapper-title"),
                UI.Text(s.Message ?? "Loading profiles…", "start.message"),
                UI.Button("Retry", "refresh", "start.retry").Busy(s.Busy))
                .Classes("mapper"), "start.retry", Surface: Size);
        var dirty = draft.Dirty(data);
        var current = data.Profiles.FirstOrDefault(p => p.Id == data.SelectedProfile);
        var target = data.DetectionFailed ? "App not identified" : data.TargetName ?? "No app selected";
        var needsSetup = !data.Exclusive && !data.Waiting;
        var status = data.Waiting ? "Waiting for controller" :
            current is null ? "Default controls" : $"On return · {current.Name}";
        var top = UI.Row("mapper.head",
            UI.Stack("mapper.titles", UI.Text("Controller mapper", "mapper.title").Classes("mapper-title"),
                UI.Text(needsSetup ? target : $"{target}  ·  {status}", "mapper.target").Classes("mapper-muted")).Classes("map-grow"),
            UI.Button(draft.Name + "  ▾", "profiles", "profiles").Classes("map-profile"),
            UI.Button(s.Testing ? "Try button" : "Remap button", "identify", "identify").Classes("map-primary"),
            UI.Button("Options", "options", "options"),
            UI.Button(s.Testing ? "Finish test" : "Test layout", "test", "test")).Classes("map-inline");
        var rows = ControllerLayout.Buttons.Select(b => MappingRow(b, data, draft, s.Testing)).ToArray();
        var body = UI.Stack("mapper.list",
            UI.Row("mapper.legend", UI.Text("On controller", "legend.in").Classes("map-column", "mapper-muted"),
                UI.Text("In game", "legend.out").Classes("map-column", "mapper-muted")).Classes("map-legend"),
            UI.VerticalScroll("mapper.scroll", rows).Classes("map-list")).Classes("map-column-body");
        var editor = UI.FocusPresentationSurface(body, Diagram("mapper.idle", s.Source, data, draft), "mapper.editor") with
            { RetainLastPresentation = true };
        var actions = new List<WidgetElement>();
        if (s.Previous is not null && !s.Testing) actions.Add(UI.Button("Undo", "undo", "undo"));
        if (data.DetectionFailed) actions.Add(UI.Button("Open task switcher", "controller-mapper.task-view", "mapper.tasks"));
        var count = draft.Layout.ChangesFrom(draft.Base).Length;
        var summary = s.Testing ? "Test mode · Select a button" : s.Stale ? "Profile changed" :
            count > 0 ? $"{count} unsaved " + (count == 1 ? "change" : "changes") :
            dirty ? "Unsaved profile" : draft.IsDefault ? "Edit a button to create a copy" :
            draft.Automatic && data.Profiles.Any(p => p.Id == draft.Id && p.AppName is not null)
                ? "Automatic activation on" : "Manual activation";
        actions.Add(UI.Text(s.Busy ? "Working…" : s.Message ?? summary, "mapper.status").Classes("map-grow", "mapper-muted"));
        if (s.Stale) actions.Add(UI.Button("Save a copy", "copy", "mapper.copy"));
        else if (!s.Testing && dirty) actions.Add(UI.Button("Review changes", "review", "mapper.review").Classes("map-primary"));
        else if (!s.Testing && data.Exclusive && data.TargetTicket.HasValue && (data.SelectedProfile ?? Guid.Empty) != draft.Id)
            actions.Add(UI.Button("Apply for this session", "apply", "mapper.apply").Classes("map-primary"));
        else actions.Add(UI.Button("Refresh", "refresh", "mapper.refresh"));
        var bodyImage = UI.Grid("mapper.body", [GridTrack.Star()], [GridTrack.Star()],
            UI.Icon(WidgetIcon.PackageSvg(data.PlayStation ? "sony-body" : "xbox-body",
                WidgetPackageIconColorMode.OriginalColor, WidgetGlyph.Connection), "mapper.art", "Controller")
                .Classes("map-controller").AlignInGrid(GridCellAlignment.Center, GridCellAlignment.Center))
            .Classes("map-base");
        var stage = UI.Grid("mapper.stage", [GridTrack.Star()], [GridTrack.Pixel(494), GridTrack.Star()],
            bodyImage, editor.Classes("map-editor").InGrid(columnSpan: 2)).Classes("map-grow");
        var sections = new List<WidgetElement> { top };
        if (needsSetup)
        {
            sections.Add(UI.Row("mapper.setup",
                UI.Icon(WidgetGlyph.Warning, "mapper.setup.icon", "Warning").Classes("map-warning-icon"),
                UI.Stack("mapper.setup.copy",
                    UI.Text("Exclusive control is off", "mapper.setup.title").Classes("map-key-name"),
                    UI.Text("You can save layouts, but they won’t apply in games.", "mapper.setup.hint").Classes("mapper-muted"))
                    .Classes("map-grow", "map-warning-copy"),
                UI.Button("Set up Exclusive control", "setup.exclusive", "mapper.setup.open")
                    .OpenIntent(WidgetIntentContracts.ExclusiveControl, System.Text.Json.JsonSerializer.SerializeToElement(new { }),
                        WidgetIntentPresentation.OpenWidget)
                    .Classes("map-primary")).Classes("map-inline", "map-warning"));
        }
        sections.Add(stage);
        sections.Add(UI.Row("mapper.foot", actions.ToArray()).Classes("map-inline", "map-footer"));
        var root = UI.Stack("mapper.root", sections.ToArray())
            .InputScope("mapper.scope").Shortcut(Button.Y, "test", s.Testing ? "Finish test" : "Test layout")
            .Shortcut(Button.Menu, "profiles", "Profiles").Classes("mapper");
        var view = new WidgetView(root, "row." + s.Source, Surface: Size);
        return s.Panel is Panel.None ? view : view.WithModal(Dialog(s, data, draft));
    }

    private static WidgetModal Dialog(State s, ControllerMappingSnapshot data, Draft draft)
    {
        var id = "dialog." + s.Panel.ToString().ToLowerInvariant();
        var rows = new List<WidgetElement>();
        string title, first;
        var existing = data.Profiles.FirstOrDefault(p => p.Id == draft.Id);
        ButtonElement Option(string text, string action) => UI.Button(text, action, id + "." + action);
        switch (s.Panel)
        {
            case Panel.Profiles:
                title = "Profiles"; first = "new";
                rows.Add(UI.Row("profiles.actions", Option("New", "new"), Option("Duplicate", "copy"),
                    Option("Import PadForge", "import")).Classes("map-inline"));
                rows.Add(Option("Default", "load." + Guid.Empty.ToString("N")));
                foreach (var item in data.Profiles)
                    rows.Add(Option(item.Name + (item.AppName is null ? "" : "  ·  " + item.AppName),
                        "load." + item.Id.ToString("N")));
                break;
            case Panel.Edit:
                title = "Profile options";
                if (draft.IsDefault)
                {
                    first = "copy";
                    rows.Add(UI.Text("Default always sends the original buttons.", "options.help"));
                    rows.Add(Option("Duplicate Default", "copy"));
                }
                else
                {
                    first = "name";
                    rows.Add(UI.TextEntry(draft.Name, "Profile name", "rename", id + ".name", 64));
                    rows.Add(UI.Switch("Activate automatically", draft.Automatic, "automatic", id + ".automatic"));
                    rows.Add(UI.Text("Use this layout when the linked app is in front.", "options.automaticHint").Classes("mapper-muted"));
                    var app = draft.Link.HasValue ? data.TargetName : draft.Unlink ? null : existing?.AppName;
                    rows.Add(UI.Text("Linked app · " + (app ?? "None"), "options.linked"));
                    if (data.TargetTicket.HasValue && !draft.Link.HasValue && (existing?.MatchesTarget != true || draft.Unlink))
                        rows.Add(Option("Use for " + data.TargetName, "link"));
                    if (app is not null) rows.Add(Option("Remove link", "unlink"));
                    if (draft.Id != Guid.Empty) rows.Add(Option("Delete profile", "delete").Classes("mapper-danger"));
                }
                rows.Add(Option("Done", "dismiss"));
                break;
            case Panel.Choose:
                title = "Choose what " + Name(s.Source, data) + " sends";
                first = draft.Layout.Bindings[s.Source]?.ToString() ?? "disable";
                rows.Add(UI.ResponsiveGrid("picker.grid", 125, 4, ControllerLayout.Buttons.Select(b =>
                    (WidgetElement)UI.ActionSurface("send." + b, id + "." + b, Name(b, data),
                        ActionSurfaceOrientation.Vertical, UI.ControllerGlyph(b, id + ".key." + b, Name(b, data))
                            .Classes(b is Button.LeftBumper or Button.RightBumper ? "map-bumper" : "map-symbol"),
                            UI.Text(Name(b, data), id + ".label." + b).Classes("map-choice-name"))
                        .Classes("map-choice", draft.Layout.Bindings[s.Source] == b ? "map-current" : "map-other"))
                    .ToArray()).Classes("map-options"));
                rows.Add(Option("Disable button", "send.disable"));
                if (first == "disable") first = "send.disable";
                break;
            case Panel.Conflict:
                title = "Swap or use both?";
                var output = s.Destination!.Value;
                var others = draft.Layout.SourcesFor(output);
                first = others.Length == 1 ? "swap" : "both";
                if (others.Length == 1)
                {
                    rows.Add(UI.Text($"{Name(s.Source, data)}  →  {Name(output, data)}      {Name(others[0], data)}  →  {Name(draft.Layout.Bindings[s.Source], data)}", "swap.summary"));
                    rows.Add(Option("Swap", "swap").Classes("map-primary"));
                }
                rows.Add(UI.Text((others.Length == 1 ? "Both buttons" : "All assigned buttons") +
                    " will send " + Name(output, data) + ".", "both.summary"));
                rows.Add(Option(others.Length == 1 ? "Use both" : "Share assignment", "both"));
                break;
            case Panel.Review:
                first = "save"; title = "Review " + draft.Name;
                var changes = draft.Layout.ChangesFrom(draft.Base);
                if (!changes.IsEmpty)
                {
                    first = "change." + changes[0];
                    foreach (var button in changes)
                    {
                        var priorOutput = draft.Base.Bindings[button];
                        var change = priorOutput == button ? Name(button, data) :
                            $"{Name(button, data)} (was {Name(priorOutput, data)})";
                        rows.Add(UI.Button($"{change}  →  {Name(draft.Layout.Bindings[button], data)}",
                            "review.edit." + button, id + ".change." + button));
                    }
                }
                var missing = draft.Layout.MissingOutputs();
                if (!missing.IsEmpty) rows.Add(UI.Text("No button sends " + string.Join(", ", missing.Select(b => Name(b, data))) + ".", "review.missing").Classes("mapper-danger"));
                if (data.TargetTicket.HasValue && !draft.Link.HasValue && (draft.Unlink || existing?.AppName is null))
                    rows.Add(Option("Use for " + data.TargetName, "link"));
                rows.Add(UI.Text("Linked app · " + (draft.Link.HasValue ? data.TargetName : draft.Unlink ? "None" : existing?.AppName ?? "None") +
                    (draft.Automatic ? "  ·  Automatic" : "  ·  Manual"), "review.app"));
                rows.Add(UI.Text("WidgetRail controls stay the same.", "review.host").Classes("mapper-muted"));
                rows.Add(Option("Save layout", "save").Classes("map-primary"));
                rows.Add(Option("Keep editing", "dismiss"));
                break;
            case Panel.Replace:
                first = "dismiss"; title = "Change automatic profile?";
                var prior = data.Profiles.FirstOrDefault(p => p.Id == s.Replacement);
                rows.Add(UI.Text($"{prior?.Name} will switch to manual activation for {data.TargetName}.", "replace.help"));
                rows.Add(Option("Keep editing", "dismiss"));
                rows.Add(Option("Replace", "replace"));
                break;
            case Panel.Delete:
                first = "dismiss"; title = "Delete " + draft.Name + "?";
                rows.Add(Option("Cancel", "dismiss"));
                rows.Add(Option("Delete", "delete.confirm").Classes("mapper-danger"));
                break;
            case Panel.Discard:
                first = "dismiss"; title = "Discard unsaved changes?";
                rows.Add(Option("Keep editing", "dismiss"));
                rows.Add(Option("Discard", "discard").Classes("mapper-danger"));
                break;
            default: return ImportDialog(s, data);
        }
        if (s.Message is { } message) rows.Add(UI.Text(message, id + ".message").Classes("mapper-muted"));
        return new(id, title, UI.Stack(id + ".body", rows.ToArray()).Classes("map-options"), id + "." + first,
            "dismiss") { StyleClass = s.Panel switch
            {
                Panel.Choose => "map-picker",
                Panel.Conflict => "map-conflict",
                Panel.Delete or Panel.Discard or Panel.Replace => "map-confirm",
                _ => "map-dialog"
            } };
    }
}
