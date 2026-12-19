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
        Button.LeftTrigger => data.PlayStation ? "L2" : "Left trigger",
        Button.RightTrigger => data.PlayStation ? "R2" : "Right trigger",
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

    private static string Destination(ControllerLayout layout, Button key, ControllerMappingSnapshot data) =>
        layout.Controls.Buttons.TryGetValue(key, out var desktop) ? desktop.Label : Name(layout.ControllerOutput(key), data);

    private static WidgetElement Output(string id, ControllerLayout layout, Button key, ControllerMappingSnapshot data, bool faceLabel = true) =>
        layout.Controls.Buttons.TryGetValue(key, out var desktop)
            ? UI.Text(desktop.Label, id).Classes("map-key-name", "map-column")
            : Key(id, layout.ControllerOutput(key), data, faceLabel);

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
            Button.LeftTrigger => (148, 15, 92, 26), Button.RightTrigger => (452, 15, 92, 26),
            Button.LeftStick => sony ? (224, 197, 100, 100) : (147, 126, 100, 100),
            Button.RightStick => (376, 197, 100, 100),
            Button.LeftBumper => (148, 35, 110, 48), Button.RightBumper => (452, 35, 110, 48),
            Button.DPadUp => (x, y - 26, 38, 38), Button.DPadDown => (x, y + 26, 38, 38),
            Button.DPadLeft => (x - 26, y, 38, 38), Button.DPadRight => (x + 26, y, 38, 38),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
        var radius = source switch
        {
            Button.LeftBumper or Button.RightBumper => 15,
            Button.LeftTrigger or Button.RightTrigger => 10,
            Button.DPadUp or Button.DPadDown or Button.DPadLeft or Button.DPadRight => 7,
            _ => 0,
        };
        var outline = new DrawingLayer("outline", radius == 0 ? DrawingShape.Ellipse : DrawingShape.Rectangle,
            Stroke: DrawingPaint.Focus, StrokeWidth: 4, X: cx - width / 2, Y: cy - height / 2,
            Width: width, Height: height, Radius: radius);
        return UI.Drawing(new(600, 360, [
            outline with { Id = "tint", Fill = DrawingPaint.Foreground, Stroke = null, Opacity = .24 },
            outline
        ]), id + ".marker").Classes("map-controller", "map-highlight");
    }

    private static WidgetElement Diagram(string id, Button source, ControllerMappingSnapshot data, Draft draft, WidgetElement? movement = null)
    {
        var input = data.PlayStation ? "PlayStation layout" : "Xbox layout";
        var output = data.DualSenseOutput ? "DualSense output" : "Xbox 360 output";
        return UI.Grid(id, [GridTrack.Star(), GridTrack.Pixel(264), GridTrack.Star()], [GridTrack.Star()],
            UI.Text(data.Exclusive ? $"{input}  ·  {output}" : input, id + ".device").Classes("mapper-muted")
                .AlignInGrid(GridCellAlignment.Center, GridCellAlignment.Center),
            Marker(id, source, data.PlayStation).InGrid(1).AlignInGrid(GridCellAlignment.Center, GridCellAlignment.Center),
            (movement ?? UI.Row(id + ".caption", Key(id + ".input", source, data, false),
                UI.Icon(WidgetGlyph.Forward, id + ".arrow", "sends").Classes("map-arrow"),
                Output(id + ".output", draft.Layout, source, data, false)).Classes("map-inline", "map-caption"))
                .InGrid(2).AlignInGrid(GridCellAlignment.Center, GridCellAlignment.Center)).Classes("map-diagram");
    }

    private static WidgetElement StickRow(bool left, StickAction mode, string action, ControllerMappingSnapshot data, Draft draft)
    {
        var id = left ? "mapper.stick.left" : "mapper.stick.right";
        var label = left ? "Left stick" : "Right stick";
        var key = left ? Button.LeftStick : Button.RightStick;
        var options = Enum.GetValues<StickAction>().Select(value => new SelectOption(
            id + "." + value, value switch
            {
                StickAction.Controller => "Controller", StickAction.Pointer => "Mouse pointer", _ => "Scroll"
            }, id + "." + value, value == mode)).ToArray();
        var selector = UI.Select(label, options, id, label + " movement").FocusLeft(action) with { ShowLabel = false };
        var caption = UI.Row(id + ".movement",
            UI.ControllerGlyph(left ? ControllerPrompt.LeftStickMove : ControllerPrompt.RightStickMove, id + ".move", label)
                .Classes("map-symbol"),
            UI.Text(label + "  ·  " + mode, id + ".mode").Classes("map-key-name")).Classes("map-inline", "map-caption");
        return UI.Grid(id + ".row", [GridTrack.Auto()], [GridTrack.Star(), GridTrack.Star()],
            UI.Text(label, id + ".label").Classes("map-key-name").AlignInGrid(GridCellAlignment.Start, GridCellAlignment.Center),
            selector.PresentOnFocus(Diagram(id + ".figure", key, data, draft, caption)).InGrid(column: 1)).Classes("stick-row");
    }

    private static WidgetElement MappingRow(Button key, ControllerMappingSnapshot data, Draft draft, bool test, string actionId)
    {
        var id = "row." + key;
        var output = draft.Layout.ControllerOutput(key);
        var changed = draft.Layout.ChangesFrom(draft.Base).Contains(key);
        // Reserve the unsaved marker so editing doesn't shift the output column.
        WidgetElement status = changed ? UI.Icon(WidgetGlyph.Edit, id + ".status", "Unsaved")
            : UI.Spacer(id + ".status");
        var row = UI.ActionSurface("edit." + key, id,
            $"{Name(key, data)} sends {Destination(draft.Layout, key, data)}" + (changed ? ", unsaved" : ""),
            ActionSurfaceOrientation.Horizontal, Key(id + ".in", key, data),
            UI.Icon(WidgetGlyph.Forward, id + ".arrow", "sends").Classes("map-arrow"),
            Output(id + ".out", draft.Layout, key, data),
            status.Classes("map-trailing"));
        if (!test && output != key)
        {
            var pair = output is { } partner && draft.Layout.ControllerOutput(partner) == key;
            row = row.Shortcut(Button.X, pair ? "Reset pair" : "Reset", actionId: "reset." + key);
        }
        if (data.DetectionFailed && key == ControllerLayout.Inputs[0]) row = row.FocusUp("mapper.tasks");
        return row.FocusLeft(actionId).Classes("map-row")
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
        var target = data.DetectionFailed ? "Not identified" : data.TargetName ?? "None";
        var app = UI.Stack("mapper.current-app",
            UI.Text("Current app", "mapper.target.label").Classes("map-profile-label"),
            UI.Text(target, "mapper.target").Classes("map-target")).Classes("map-status-field");
        var needsSetup = !data.Exclusive && !data.Waiting;
        var primary = PrimaryAction(s, draft, data, dirty).FocusRight("mapper.scroll").FocusDown("mapper.scroll");
        var toolbar = new List<WidgetElement>
        {
            UI.Text("Controller mapper", "mapper.title").Classes("mapper-title", "map-grow"),
            UI.Text("Editing", "mapper.editing").Classes("mapper-muted"),
            UI.Button(draft.Name + "  ▾", "profiles", "profiles").Classes("map-profile"),
            UI.Button(s.Testing ? "Try button" : "Remap button", "identify", "identify"),
            UI.Button("Options", "options", "options"),
            UI.Button(s.Testing ? "Finish test" : "Test layout", "test", "test")
        };
        if (s.Previous is not null && !s.Testing) toolbar.Add(UI.Button("Undo", "undo", "undo"));
        if (primary.Id == "mapper.activate")
            toolbar.Add(UI.IconButton(WidgetGlyph.Refresh, "refresh", "mapper.refresh", "Refresh profiles"));
        toolbar.Add(primary);
        var top = UI.Row("mapper.head", toolbar.ToArray()).Classes("map-inline");
        var rows = ControllerLayout.Inputs.Select(b => MappingRow(b, data, draft, s.Testing, primary.Id)).ToList();
        if (!s.Testing)
        {
            rows.Add(UI.Divider("mapper.sticks.rule"));
            rows.Add(UI.Text("Stick movement", "mapper.sticks.heading").Classes("map-key-name"));
            rows.Add(StickRow(true, draft.Layout.Controls.Left, primary.Id, data, draft));
            rows.Add(StickRow(false, draft.Layout.Controls.Right, primary.Id, data, draft));
            // Leave the last selector's focus outline clear of the scroll cue.
            rows.Add(UI.Spacer("mapper.scroll.inset").Classes("map-scroll-inset"));
        }
        var count = draft.Layout.ChangesFrom(draft.Base).Length +
            (draft.Layout.Controls.Left != draft.Base.Controls.Left ? 1 : 0) +
            (draft.Layout.Controls.Right != draft.Base.Controls.Right ? 1 : 0);
        var summary = s.Testing ? "Test mode · Select a button" : s.Stale ? "Profile changed" :
            count > 0 ? $"{count} unsaved " + (count == 1 ? "change" : "changes") :
            dirty ? "Unsaved profile" : draft.IsDefault ? "Edit a button to create a copy" :
            data.Exclusive && draft.Id != data.SelectedProfile ? "Editing an inactive profile" : "Saved layout";
        var legend = new List<WidgetElement>
        {
            UI.Text("Mappings", "mapper.buttons").Classes("map-key-name"),
            UI.Text(s.Busy ? "Working…" : s.Message ?? summary, "mapper.status").Classes("map-grow", "mapper-muted")
        };
        if (data.DetectionFailed)
            legend.Add(UI.Button("Task switcher", "controller-mapper.task-view", "mapper.tasks").FocusDown(rows[0].Id));
        legend.Add(UI.ControllerHint(ControllerPrompt.DPadLeft, "Actions", "mapper.hint"));
        var body = UI.Stack("mapper.list",
            UI.Row("mapper.legend", legend.ToArray()).Classes("map-legend"),
            // Remember only mappings. Including Task switcher in this group
            // would let it become its own Down target after receiving focus.
            UI.VerticalScroll("mapper.scroll", rows.ToArray()).WithDirectionalAnchor(FocusAnchorPoint.Leading, 25)
                .RememberChildFocus("row." + s.Source).Classes("map-list"))
            .Classes("map-column-body");
        var editor = UI.FocusPresentationSurface(body, Diagram("mapper.idle", s.Source, data, draft), "mapper.editor") with
            { RetainLastPresentation = true };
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
                    UI.Text("You can save layouts, but they won’t apply outside WidgetRail.", "mapper.setup.hint").Classes("mapper-muted"))
                    .Classes("map-grow", "map-warning-copy"),
                UI.Button("Set up Exclusive control", "setup.exclusive", "mapper.setup.open")
                    .OpenIntent(WidgetIntentContracts.ExclusiveControl, System.Text.Json.JsonElement.Parse("{}"),
                        WidgetIntentPresentation.OpenWidget)
                    .Classes("map-primary")).Classes("map-inline", "map-warning"));
        }
        else if (data.Waiting)
        {
            sections.Add(UI.Row("mapper.waiting",
                UI.Stack("mapper.waiting.copy",
                    UI.Text("Waiting for controller", "mapper.waiting.label").Classes("map-key-name"),
                    UI.Text("Reconnect it or use the overlay shortcut on another controller to switch.", "mapper.waiting.help")
                        .Classes("mapper-muted")).Classes("map-grow"),
                app).Classes("map-inline", "map-profile-status"));
        }
        else
        {
            var allApps = data.DesktopSession.HasValue;
            var manual = allApps || data.ManualForTarget;
            var status = new List<WidgetElement>
            {
                UI.Icon(WidgetGlyph.Check, "mapper.active.check", "Active").Classes("map-active-icon"),
                UI.Stack("mapper.profile",
                    UI.Text("Active profile", "mapper.active.label").Classes("map-profile-label"),
                    UI.Text(current?.Name ?? "Default", "mapper.active.name").Classes("map-active-name"))
                    .Classes("map-status-field"),
                app,
                UI.Text(ActivationReason(data, current), "mapper.active.reason").Classes("map-reason", "map-grow")
            };
            if (manual && !s.Testing && !s.Stale)
                status.Add(UI.Button("Return to automatic", "automatic.resume", "mapper.resume"));
            sections.Add(UI.Row("mapper.active", status.ToArray()).Classes("map-inline", "map-profile-status"));
        }
        sections.Add(stage);
        var root = UI.Stack("mapper.root", sections.ToArray())
            .InputScope("mapper.scope").Shortcut(Button.Y, "test", s.Testing ? "Finish test" : "Test layout")
            .Shortcut(Button.Menu, "profiles", "Profiles").Classes("mapper");
        var view = new WidgetView(root, "row." + s.Source, Surface: Size);
        return s.Panel is Panel.None ? view : view.WithModal(Dialog(s, data, draft));
    }

    private static string ActivationReason(ControllerMappingSnapshot data, ControllerMappingItem? current)
    {
        if (data.DesktopSession.HasValue) return "Manually activated for all apps";
        if (data.ManualForTarget) return "Manually activated for this app";
        if (data.DetectionFailed) return "Use Task switcher to identify the app";
        if (!data.TargetTicket.HasValue) return "No app detected";
        if (current is { Automatic: true, MatchesTarget: true }) return "Activated automatically for this app";
        var linked = data.Profiles.Where(item => item.MatchesTarget && !item.Automatic).Take(2).ToArray();
        return linked.Length switch
        {
            0 => "No automatic profile for this app",
            1 => $"{linked[0].Name} is linked but requires manual activation",
            _ => "Linked profiles require manual activation"
        };
    }

    private static ButtonElement PrimaryAction(State state, Draft draft, ControllerMappingSnapshot data, bool dirty)
    {
        if (state.Stale) return UI.Button("Save a copy", "copy", "mapper.copy");
        if (!state.Testing && dirty) return UI.Button("Review changes", "review", "mapper.review").Classes("map-primary", "map-review");
        if (!state.Testing && data.Exclusive && (!draft.IsDefault ||
            data.TargetTicket.HasValue && data.SelectedProfile is { } selected && selected != Guid.Empty))
            return UI.Button("Activate", "activate", "mapper.activate").Classes("map-primary");
        return UI.IconButton(WidgetGlyph.Refresh, "refresh", "mapper.refresh", "Refresh profiles");
    }

    private static WidgetModal ProfileDialog(State state, ControllerMappingSnapshot data, Draft draft)
    {
        const string prefix = "dialog.profiles.";
        static string Load(Guid id) => "load." + id.ToString("N");
        var current = draft.IsDefault || data.Profiles.Any(p => p.Id == draft.Id) ? draft.Id : Guid.Empty;
        var initial = prefix + Load(current);
        ActionSurfaceElement Choice(string action, string label, string detail) =>
            UI.ActionSurface(action, prefix + action, label + ", " + detail, ActionSurfaceOrientation.Vertical,
                UI.Text(label, prefix + action + ".label").Classes("map-key-name"),
                UI.Text(detail, prefix + action + ".detail").Classes("profile-detail")).Classes("profile-choice");

        WidgetElement Saved(Guid id, string label, string detail)
        {
            var editing = id == draft.Id && (id != Guid.Empty || draft.IsDefault);
            var active = data.Exclusive && (data.SelectedProfile ?? Guid.Empty) == id;
            var status = (editing, active) switch
            {
                (true, true) => "Editing · Active", (true, false) => "Editing", (false, true) => "Active", _ => ""
            };
            var edit = Choice(Load(id), label, status.Length == 0 ? detail : status + " · " + detail);
            if (id == Guid.Empty || !data.Exclusive || state.Stale || state.Testing)
                return edit.FocusRight("profiles.actions");
            var activate = "activate." + id.ToString("N");
            return UI.Grid(prefix + "row." + id.ToString("N"),
                [GridTrack.Auto()], [GridTrack.Star(), GridTrack.Auto()],
                edit.FocusRight(prefix + activate),
                UI.Button("Activate", activate, prefix + activate)
                    .FocusLeft(prefix + Load(id)).FocusRight("profiles.actions").InGrid(column: 1))
                .Classes("profile-actions");
        }

        var saved = new List<WidgetElement> { Saved(Guid.Empty, "Default", "Original controls") };
        foreach (var item in data.Profiles)
            saved.Add(Saved(item.Id, item.Name, item.AppName is null ? "No linked app" :
                item.Automatic ? $"Activates automatically for {item.AppName}" : $"Linked to {item.AppName} · Manual only"));
        WidgetElement Create(string action, string label, string detail) =>
            Choice(action, label, detail).FocusLeft("profiles.saved");

        var body = UI.Grid("profiles.body", [GridTrack.Auto(), GridTrack.Star()], [GridTrack.Star(1.35), GridTrack.Star()],
            UI.Text("Saved profiles", "profiles.open").Classes("map-key-name"),
            UI.Text("Create or import", "profiles.create").Classes("map-key-name").InGrid(column: 1),
            UI.VerticalScroll("profiles.saved", saved.ToArray()).RememberChildFocus(initial)
                .Classes("profiles-list").InGrid(row: 1),
            UI.VerticalScroll("profiles.actions",
                Create("new", "New controller profile", "Start with standard controls"),
                Create("desktop", "New desktop profile", "Pointer, scrolling and shortcuts"),
                Create("copy", "Duplicate current layout", "Copy " + draft.Name + " without its app link"),
                Create("import", "Import PadForge", "Open a .pfprofile file"))
                .RememberChildFocus(prefix + "new").Classes("profiles-list").InGrid(1, 1)).Classes("profiles-body");
        // Opening a different profile should enter its saved row, not the command
        // used to create the previous draft.
        return new("dialog.profiles." + current.ToString("N"), "Profiles", body, initial, "dismiss") { StyleClass = "profiles-dialog" };
    }

    private static WidgetModal Dialog(State s, ControllerMappingSnapshot data, Draft draft)
    {
        var id = "dialog." + s.Panel.ToString().ToLowerInvariant();
        var rows = new List<WidgetElement>();
        string title, first;
        var existing = data.Profiles.FirstOrDefault(p => p.Id == draft.Id);
        WidgetElement? header = null;
        ButtonElement Option(string text, string action) => UI.Button(text, action, id + "." + action);
        switch (s.Panel)
        {
            case Panel.Profiles: return ProfileDialog(s, data, draft);
            case Panel.Activate:
                var chosen = s.ActivationFromList ?? draft.Id;
                var profile = data.Profiles.FirstOrDefault(p => p.Id == chosen);
                title = "Activate " + (profile?.Name ?? "Default");
                first = data.TargetTicket.HasValue ? "apply" : "apply.all";
                WidgetElement Scope(string action, string label, string hint) =>
                    UI.ActionSurface(action, id + "." + action, label + ", " + hint, ActionSurfaceOrientation.Vertical,
                        UI.Text(label, id + "." + action + ".label").Classes("map-key-name"),
                        UI.Text(hint, id + "." + action + ".hint").Classes("profile-detail", "map-muted-detail"))
                        .Classes("profile-choice");
                if (data.TargetTicket.HasValue)
                    rows.Add(Scope("apply", "Activate for current app", $"{data.TargetName} · Until you switch apps"));
                else
                    rows.Add(UI.Text("Current app unavailable. Switch to the app and reopen WidgetRail.", id + ".unavailable")
                        .Classes("mapper-muted"));
                if (chosen != Guid.Empty)
                    rows.Add(Scope("apply.all", "Activate across all apps", "Until you return to automatic, change saved profiles or restart"));
                if (data.DesktopSession.HasValue || data.ManualForTarget)
                    rows.Add(Scope("automatic.resume", "Return to automatic", "Use saved app rules again"));
                if (s.ActivationFromList.HasValue && draft.Dirty(data) && chosen == draft.Id)
                    rows.Add(UI.Text("Only the saved mappings will be used.", id + ".saved").Classes("mapper-muted"));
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
                    if (draft.Layout.Controls.Active)
                        rows.Add(UI.Text($"Left stick  ·  {draft.Layout.Controls.Left}     Right stick  ·  {draft.Layout.Controls.Right}", "options.sticks"));
                    rows.Add(UI.Switch("Activate automatically", draft.Automatic, "automatic", id + ".automatic"));
                    rows.Add(UI.Text("Use this layout when the linked app is in front.", "options.automaticHint").Classes("mapper-muted"));
                    var app = draft.Link.HasValue ? data.TargetName : draft.Unlink ? null : existing?.AppName;
                    rows.Add(UI.Text("Linked app · " + (app ?? "None"), "options.linked"));
                    if (data.TargetTicket.HasValue && !draft.Link.HasValue && (existing?.MatchesTarget != true || draft.Unlink))
                        rows.Add(Option("Use for " + data.TargetName, "link"));
                    if (app is not null) rows.Add(Option("Remove link", "unlink"));
                    if (draft.Id != Guid.Empty) rows.Add(Option("Delete profile", "delete").Classes("mapper-danger"));
                }
                if (!draft.IsDefault && !s.Stale)
                {
                    var pending = draft.OptionsChanged(data);
                    var commit = UI.Row("options.commit",
                        Option(pending ? "Save" : "Done", "done").Busy(s.Busy).Classes("map-primary", "map-commit"));
                    if (pending && !s.Busy) commit = commit.Classes("map-save-pulse");
                    header = UI.Row("options.actions",
                        Option(draft.Id == Guid.Empty ? "Close" : "Cancel", "dismiss"),
                        draft.NeedsFirstReview ? Option("Review changes", "review").Classes("map-primary", "map-review") :
                        commit).Classes("map-inline");
                }
                break;
            case Panel.Choose:
                title = "Choose what " + Name(s.Source, data) + " sends";
                if (ControllerLayout.IsTrigger(s.Source))
                {
                    first = "send.disable";
                    rows.Add(Option("Restore analog trigger", first));
                    break;
                }
                first = draft.Layout.Bindings[s.Source]?.ToString() ?? "disable";
                rows.Add(UI.ResponsiveGrid("picker.grid", 125, 4, ControllerLayout.Buttons.Select(b =>
                    (WidgetElement)UI.ActionSurface("send." + b, id + "." + b, Name(b, data),
                        ActionSurfaceOrientation.Vertical, UI.ControllerGlyph(b, id + ".key." + b, Name(b, data))
                            .Classes(b is Button.LeftBumper or Button.RightBumper ? "map-bumper" : "map-symbol"),
                            UI.Text(Name(b, data), id + ".label." + b).Classes("map-choice-name"))
                        .Selected(draft.Layout.Bindings[s.Source] == b).Classes("map-choice"))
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
                    rows.Add(UI.Text($"{Name(s.Source, data)}  →  {Name(output, data)}      {Name(others[0], data)}  →  {Destination(draft.Layout, s.Source, data)}", "swap.summary"));
                    rows.Add(Option("Swap", "swap").Classes("map-primary"));
                }
                rows.Add(UI.Text((others.Length == 1 ? "Both buttons" : "All assigned buttons") +
                    " will send " + Name(output, data) + ".", "both.summary"));
                rows.Add(Option(others.Length == 1 ? "Use both" : "Share assignment", "both"));
                break;
            case Panel.Review:
                first = "save"; title = "Review " + draft.Name;
                var changes = draft.Layout.ChangesFrom(draft.Base);
                if (draft.Layout.Controls.Active || draft.Base.Controls.Active)
                    rows.Add(UI.Text($"Left stick  ·  {draft.Layout.Controls.Left}     Right stick  ·  {draft.Layout.Controls.Right}", "review.sticks"));
                var missing = draft.Layout.MissingOutputs().Where(output => !draft.Layout.Controls.Buttons.ContainsKey(output)).ToArray();
                if (missing.Length != 0)
                    rows.Add(UI.Text("No button sends " + string.Join(", ", missing.Select(b => Name(b, data))) + ".", "review.missing").Classes("mapper-danger"));
                rows.Add(Option("Save layout", "save").Classes("map-primary"));
                if (!changes.IsEmpty)
                {
                    foreach (var button in changes)
                    {
                        var priorOutput = draft.Base.ControllerOutput(button);
                        var change = priorOutput == button ? Name(button, data) :
                            $"{Name(button, data)} (was {Destination(draft.Base, button, data)})";
                        rows.Add(UI.Button($"{change}  →  {Destination(draft.Layout, button, data)}",
                            "review.edit." + button, id + ".change." + button));
                    }
                }
                if (data.TargetTicket.HasValue && !draft.Link.HasValue && (draft.Unlink || existing?.AppName is null))
                    rows.Add(Option("Use for " + data.TargetName, "link"));
                rows.Add(UI.Text("Linked app · " + (draft.Link.HasValue ? data.TargetName : draft.Unlink ? "None" : existing?.AppName ?? "None") +
                    (draft.Automatic ? "  ·  Automatic" : "  ·  Manual"), "review.app"));
                rows.Add(UI.Text("WidgetRail controls stay the same.", "review.host").Classes("mapper-muted"));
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
        if (s.Message is { } message) rows.Insert(0, UI.Text(message, id + ".message").Classes("mapper-muted"));
        return new(id, title, UI.Stack(id + ".body", rows.ToArray()).Classes("map-options"), id + "." + first,
            "dismiss") { HeaderActions = header, StyleClass = s.Panel switch
            {
                Panel.Activate => "map-activation",
                Panel.Choose => "map-picker",
                Panel.Conflict => "map-conflict",
                Panel.Delete or Panel.Discard or Panel.Replace => "map-confirm",
                _ => "map-dialog"
            } };
    }
}
