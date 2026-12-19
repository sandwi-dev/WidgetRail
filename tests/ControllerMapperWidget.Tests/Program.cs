using System.IO.Compression;
using WidgetRail.FirstPartyWidgets.ControllerMapper;
using WidgetRail.WidgetCatalog;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;
using Button = WidgetRail.WidgetProtocol.ControllerButton;

int checks = 0;
void Check(bool ok, string reason)
{
    if (!ok) throw new Exception(reason);
    ++checks;
}
var root = Path.Combine(Environment.CurrentDirectory, "src/FirstPartyWidgets/ControllerMapperWidget");
var manifest = ManifestJson.Deserialize(await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json")));
var errors = WidgetManifestValidator.Validate(manifest);
Check(errors.Count == 0, string.Join("\n", errors));
foreach (var asset in manifest.IconAssets.Values)
    Check(SvgIconNormalizer.Normalize(await File.ReadAllBytesAsync(Path.Combine(root, asset.Path))).Bytes.Length > 0, asset.Path);
var styles = Path.Combine(root, "styles");
var mapperStyles = WrssPackageLoader.LoadFile(Path.Combine(styles, "default.wrss"), styles);
var compiled = WrssThemeCompiler.Compile(mapperStyles);
Check(compiled.IsValid, string.Join("\n", compiled.Diagnostics));
var themeRoot = Directory.CreateTempSubdirectory("wrail-mapper-theme-");
try
{
    var catalog = new ThemeCatalog(new PlatformSettingsPaths(themeRoot.FullName));
    foreach (var entry in catalog.BuiltInThemes)
    {
        var layer = ThemeLayerCompiler.Compile(catalog.BuiltInDefault.Package, mapperStyles, entry.Package);
        Check(layer.IsValid, string.Join("\n", layer.Diagnostics));
        foreach (var focused in new[] { false, true })
        {
            var states = new HashSet<WrssPseudoState>();
            if (focused) states.Add(WrssPseudoState.Focused);
            var standard = layer.Theme!.Resolve(new WrssElement("button", "options", new HashSet<string>(), states));
            var primary = layer.Theme.Resolve(new WrssElement("button", "mapper.apply", new HashSet<string> { "map-primary" }, states));
            var reviewStyle = layer.Theme.Resolve(new WrssElement("button", "mapper.review",
                new HashSet<string> { "map-primary", "map-review" }, states));
            Check(reviewStyle.Get("scale")?.Number == (focused ? 1.045 : 1),
                $"{entry.Descriptor.Id} review focus scale incorrect");
            foreach (var property in new[] { "border-width", "border-color", "outline-width", "outline-color" })
                Check(standard.Get(property)?.Text == primary.Get(property)?.Text,
                    $"{entry.Descriptor.Id} mapper action overrides {property} with focused={focused}");
        }
    }
}
finally { themeRoot.Delete(true); }

const string desktopXml = """
<ProfileData><Name>Desktop fixture</Name><ProfileSlotMappingSets><MappingSet>
<Row Target="KbmMouseX"><Source Descriptor="Touchpad 0 Pointer X"/><Source Descriptor="Gamepad RightStickX"/></Row>
<Row Target="KbmMouseY"><Source Descriptor="Touchpad 0 Pointer Y"/><Source Descriptor="Gamepad RightStickY"/></Row>
<Row Target="KbmScrollH"><Source Descriptor="Gamepad LeftStickX"/></Row>
<Row Target="KbmScroll"><Source Descriptor="Gamepad LeftStickY"/></Row>
<Row Target="KbmMBtn0"><Source Descriptor="Gamepad RightTrigger"/></Row>
<Row Target="KbmMBtn1"><Source Descriptor="Gamepad LeftTrigger"/></Row>
<Row Target="KbmMBtn2"><Source Descriptor="Gamepad LeftStick"/></Row>
<Row Target="KbmKey1B"><Source Descriptor="Gamepad ButtonB"/><Source Descriptor="Gamepad ButtonStart"/></Row>
<Row Target="KbmKey0D"><Source Descriptor="Gamepad ButtonA"/></Row>
<Row Target="KbmKeyA2"><Source Descriptor="Button 3"/></Row>
<Row Target="KbmKey43"><Source Descriptor="Button 3"/></Row>
<Row Target="KbmKey20" LayerMask="Shift"><Source Descriptor="Gamepad ButtonY"/></Row>
</MappingSet></ProfileSlotMappingSets></ProfileData>
""";
const string xml = """
<ProfileData><Name>Example</Name><ProfileSlotMappingSets>
<MappingSet><Row Target="RightThumbButton" LayerMask="Base"><Source Kind="Direct" Descriptor="Button 2"/></Row>
<Row Target="ButtonB"><Source Descriptor="Button 9"/></Row>
<Row Target="ButtonA"><Source Descriptor="Button 1" Kind="Toggle"/></Row></MappingSet>
<MappingSet><Row Target="ButtonX" CombineMode="AND"><Source Descriptor="Button 3"/></Row></MappingSet>
</ProfileSlotMappingSets><ProfileMacros><Macro/></ProfileMacros></ProfileData>
""";
static IEnumerable<ViewNode> Nodes(ViewNode node) => new[] { node }.Concat(node.Children.SelectMany(Nodes));
await OptionsFlow();
async Task OptionsFlow()
{
    var id = Guid.NewGuid();
    var other = Guid.NewGuid();
    var ticket = Guid.NewGuid();
    var current = new ControllerMappingItem(id, "Work", ControllerLayout.Desktop.Bindings, false, null, false, ControllerLayout.Desktop.Controls);
    var active = new ControllerMappingItem(other, "Gaming", ControllerLayout.Default.Bindings, true, "Example", true);
    var data = new ControllerMappingSnapshot(Guid.NewGuid(), [current, active], true, ticket, "Example", other);
    var calls = new List<ControllerMappingCommand>();
    var api = new WidgetTestHostServicesBuilder();
    foreach (var op in new[] { "read", "save" })
        api.WithHandler(new WidgetCapabilityOperation<ControllerMappingCommand, ControllerMappingSnapshot>(
            "controllers.profiles.v1", "profiles." + op), (command, _) =>
            {
                if (op == "save")
                {
                    calls.Add(command);
                    if (command.Name == "Duplicate") throw new WidgetCapabilityException("controller_name_conflict", "Taken");
                    current = current with { Name = command.Name!, Automatic = command.Automatic, Bindings = command.Bindings!,
                        Controls = command.Controls, AppName = command.TargetTicket == ticket ? "Example" : null,
                        MatchesTarget = command.TargetTicket == ticket };
                    if (command.ReplaceAutomatic == other) active = active with { Automatic = false };
                    data = data with { Profiles = [current, active], Revision = Guid.NewGuid(),
                        SelectedProfile = current.Automatic && current.MatchesTarget ? id : active.Automatic ? other : null };
                }
                return ValueTask.FromResult(data);
            });
    var mapper = WidgetTestHost.Attach(new ControllerMapperWidget(), api.Build());
    ViewNode[] View() => Nodes(mapper.Render().CreateSnapshot("mapper.test", 1).Root).ToArray();
    async Task Act(string action, string? name = null)
    {
        await mapper.OnActionAsync(new(action, "mapper.test") { CommittedText = name });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (View().Any(n => n.Text is "Working…" or "Loading profiles…")) await Task.Delay(10, deadline.Token);
    }
    await WidgetTestHost.SetLifecycleStateAsync(mapper, WidgetLifecycleState.Visible);
    await Act("refresh");
    await Act("profiles");
    await Act("load." + id.ToString("N"));
    Check(View().Any(n => n.Id == "mapper.active.reason" && n.Text == "Activated automatically for this app") &&
        View().Any(n => n.Id == "mapper.target" && n.Text == "Example"), "Automatic match must describe the active layout");
    Check(View().Any(n => n.Id == "mapper.active.name" && n.Text == "Gaming") &&
        View().Any(n => n.Id == "profiles" && n.Text!.Contains("Work")), "Editing masked the actual active profile");
    void CheckCommit(bool pending)
    {
        var view = View();
        Check(view.Single(n => n.Id == "dialog.edit.done").Text == (pending ? "Save" : "Done"),
            "Options label did not reflect pending profile edits");
        Check(view.Single(n => n.Id == "options.commit").StyleClasses.Contains("map-save-pulse") == pending,
            "Options pulse did not reflect pending profile edits");
    }
    await Act("options");
    CheckCommit(false);
    await Act("automatic");
    CheckCommit(true);
    await Act("automatic");
    CheckCommit(false);
    await Act("done");
    Check(calls.Count == 0, "No-op Done invalidated a session");
    await Act("options");
    await Act("rename", "Cancelled");
    CheckCommit(true);
    await Act("rename", "Work");
    CheckCommit(false);
    await Act("link");
    CheckCommit(true);
    await Act("dismiss");
    Check(View().All(n => n.Id != "mapper.review") && calls.Count == 0, "Cancelled option leaked into draft");
    await Act("options");
    await Act("rename", "Duplicate");
    await Act("done");
    Check(View().Any(n => n.Id == "dialog.edit.name" && n.TextEntryValue == "Duplicate") &&
        View().Any(n => n.Id == "dialog.edit.message"), "Failed save lost edited options");
    CheckCommit(true);
    await Act("rename", "Office");
    await Act("done");
    Check(calls.Count == 2 && current.Name == "Office" && View().All(n => n.Id != "mapper.review"),
        "Profile-only edit still required review");
    await Act("reset.A");
    await Act("mapper.stick.left.Scroll");
    var revision = data.Revision;
    await Act("options");
    CheckCommit(false);
    await Act("automatic");
    await Act("link");
    await Act("done");
    Check(calls.Count == 2 && View().Any(n => n.Id == "dialog.replace.replace"), "Automatic conflict bypassed");
    await Act("dismiss");
    Check(View().Any(n => n.Id == "dialog.edit.done"), "Replacement Back did not return to options");
    CheckCommit(true);
    await Act("done");
    await Act("replace");
    Check(calls.Count == 3 && calls[^1].Revision == revision && calls[^1].ReplaceAutomatic == other &&
        calls[^1].TargetTicket == ticket && current.Controls?.Left == StickAction.Pointer &&
        current.Controls.Buttons.ContainsKey(Button.A), "Options wrote pending layout or lost confirmation");
    Check(View().Any(n => n.Id == "mapper.active.name" && n.Text == "Office") &&
        View().Any(n => n.Id == "mapper.review") && View().Any(n => n.Id == "undo"), "Save lost draft or active identity");
    await Act("options");
    CheckCommit(false);
    await Act("unlink");
    CheckCommit(true);
    await Act("dismiss");
    await Act("undo");
    await Act("review");
    Check(View().Any(n => n.Id == "dialog.review.change.A"), "Pending button disappeared");
    var newRevision = data.Revision;
    await Act("save");
    Check(calls.Count == 4 && calls[^1].Revision == newRevision && current.Controls?.Left == StickAction.Pointer &&
        !current.Controls.Buttons.ContainsKey(Button.A), "Review failed to save rebased draft");
    await WidgetTestHost.DestroyAsync(mapper);
}

foreach (var sony in new[] {false, true})
{
    var target = Guid.NewGuid();
    var profile = Guid.NewGuid();
    var data = new ControllerMappingSnapshot(Guid.NewGuid(), [], true, target, "Avowed", null, PlayStation: sony);
    var services = new WidgetTestHostServicesBuilder();
    foreach (var action in new[]{"read","save","delete","apply"})
        services.WithHandler(new WidgetCapabilityOperation<ControllerMappingCommand,ControllerMappingSnapshot>(
            "controllers.profiles.v1", "profiles." + action), (command, _) =>
        {
            if (command.Action == "apply" && command.DesktopSession)
            {
                Check(command.TargetTicket == null, "Desktop activation unexpectedly bound to a window");
                data = data with { DesktopSession = command.ProfileId == Guid.Empty ? null : command.ProfileId,
                    SelectedProfile = command.ProfileId == Guid.Empty ? null : command.ProfileId, ManualForTarget = false };
            }
            else if (command.Action == "apply")
            {
                Check(command.TargetTicket == data.TargetTicket && data.TargetTicket != null, "Lost target ticket");
                data = data with { DesktopSession = null, SelectedProfile = command.ProfileId, ManualForTarget = true };
            }
            if (command.Action == "save" && command.Controls is { } controls)
            {
                Check(command.TargetTicket == null && !command.Automatic && controls.Left == StickAction.Pointer &&
                    controls.Right == StickAction.Scroll && controls.Buttons[Button.A].Label == "Left click", "Wrong desktop defaults");
                data = data with { Profiles = [new(profile, command.Name!, command.Bindings!, false, null, false, controls)],
                    Revision = Guid.NewGuid() };
            }
            else if (command.Action == "save")
            {
                Check(command.Revision == data.Revision && command.TargetTicket == target, "save lost app or revision");
                Check(command.Bindings![Button.B] == Button.RightStick && command.Bindings[Button.RightStick] == Button.B,
                    "wrong swap");
                data = data with { Profiles = [new(profile, command.Name!, command.Bindings, command.Automatic, "Avowed", true)],
                    Revision = Guid.NewGuid(), SelectedProfile = command.Automatic ? profile : null };
            }
            if (command.Action == "delete") data = data with { Profiles = [], Revision = Guid.NewGuid(), SelectedProfile = null };
            return ValueTask.FromResult(data);
        });
    Button? press = null, output = null;
    ControllerButtonPrompt? lastPrompt = null;
    var bytes = Archive(xml).ToArray();
    var file = new WidgetFileReference(new string('a',32), "example.pfprofile", "application/octet-stream", bytes.Length, long.MaxValue);
    var released = 0;
    var cancelFile = false;
    var releaseStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var finishRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    services.WithHandler(WidgetFileCapabilities.Choose, (_, _) => ValueTask.FromResult(new WidgetFileSelection(cancelFile ? [] : [file])))
        .WithHandler(WidgetFileCapabilities.Get, (_, _) => ValueTask.FromResult(file))
        .WithHandler(WidgetFileCapabilities.Read, (request, _) =>
        {
            var count = Math.Min(request.Count, bytes.Length - (int)request.Offset);
            return ValueTask.FromResult(new WidgetFileReadChunk(request.Offset, bytes.AsSpan((int)request.Offset, count).ToArray(),
                request.Offset + count == bytes.Length));
        })
        .WithHandler(WidgetFileCapabilities.Release, async (_, _) =>
        {
            releaseStarted.TrySetResult();
            await finishRelease.Task.WaitAsync(TimeSpan.FromSeconds(5));
            ++released;
            return new WidgetCapabilityAcknowledgement(true);
        });
    services.WithHandler(new WidgetCapabilityOperation<ControllerButtonPrompt, ControllerButtonChoice>(
        "controllers.profiles.v1", "profiles.identify"), (request, _) =>
        {
            lastPrompt = request;
            return ValueTask.FromResult(new ControllerButtonChoice(press, output));
        });
    var widget = WidgetTestHost.Attach(new ControllerMapperWidget(), services.Build());
    ViewSnapshot View(string action)
    {
        ViewSnapshot v;
        try { v = widget.Render().CreateSnapshot("mapper.test", checks); }
        catch (ProtocolValidationException error) { throw new Exception(action + " " + string.Join("\n", error.Errors)); }
        var problems = ViewSnapshotValidator.Validate(v);
        Check(problems.Count == 0, action + " " + string.Join("\n", problems.Take(5)));
        return v;
    }
    async Task<ViewSnapshot> Act(string id, string? text = null)
    {
        await widget.OnActionAsync(new(id, "test"){ CommittedText = text });
        return View(id);
    }
    async Task WaitReady()
    {
        using var timeout = new CancellationTokenSource(4000);
        while (Nodes(View("load").Root).FirstOrDefault(n => n.Id == "mapper.status")?.Text is null or "Working…")
            await Task.Delay(10, timeout.Token);
    }
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    await WaitReady();
    var toolbar = Nodes(View("toolbar").Root).Where(node => node.Id is "identify" or "options").ToDictionary(node => node.Id!);
    Check(toolbar["identify"].StyleClasses.SequenceEqual(toolbar["options"].StyleClasses),
        "The remap action should use the same normal button styling as Options.");
    Check(!Nodes(View("active").Root).Any(n => n.Id == "mapper.setup"), "Active controller offered setup");
    await Act("profiles");
    await Act("desktop");
    await Act("dismiss");
    Check(Nodes(View("desktop").Root).Any(n => n.Text == "Left click"), "Missing click output");
    var inlineSticks = Nodes(View("inline sticks").Root).ToArray();
    Check(inlineSticks.Any(n => n.Id == "mapper.stick.left" && n.SelectOptions?.Count == 3) &&
        inlineSticks.Any(n => n.Id == "mapper.scroll" && n.DirectionalAnchor != null) &&
        inlineSticks.All(n => n.Id != "mapper.foot"), "Stick controls must share the anchored mapping list");
    await Act("mapper.stick.left.Scroll");
    await Act("undo");
    await Act("review");
    await Act("save");
    await WaitReady();
    Check(data.SelectedProfile is null && Nodes(View("manual").Root).Any(n => n.Id == "mapper.activate"), "Desktop not manual");
    await Act("apply.all");
    Check(data.SelectedProfile == null, "Undisplayed activation succeeded");
    await Act("activate");
    Check(Nodes(View("scope").Root).Any(n => n.Id == "dialog.activate.apply") &&
        Nodes(View("scope").Root).Any(n => n.Id == "dialog.activate.apply.all"), "Activation scopes missing");
    await Act("apply.all");
    await WaitReady();
    Check(data.SelectedProfile == profile && Nodes(View("desktop active").Root).Any(n => n.Id == "mapper.resume"), "Desktop not active");
    Check(Nodes(View("all apps").Root).Single(n => n.Id == "mapper.active.reason").Text == "Manually activated for all apps",
        "Global override appears tied to one app");
    await Act("automatic.resume");
    await WaitReady();
    Check(data.SelectedProfile is null, "Desktop stayed active");
    var savedDesktop = data.Profiles.Single();
    data = data with { TargetName = "ChatGPT", Profiles = [savedDesktop with { AppName = "ChatGPT", MatchesTarget = true }] };
    await Act("refresh");
    var fallback = Nodes(View("manual link with Default").Root).ToArray();
    Check(fallback.Single(n => n.Id == "mapper.active.name").Text == "Default" &&
          fallback.Single(n => n.Id == "mapper.target").Text == "ChatGPT" &&
          fallback.Single(n => n.Id == "mapper.target.label").Text == "Current app" &&
          fallback.Single(n => n.Id == "mapper.active.reason").Text == savedDesktop.Name + " is linked but requires manual activation" &&
          fallback.All(n => n.Id != "mapper.resume"), "Manual link was presented as an automatic activation");
    data = data with { ManualForTarget = true, SelectedProfile = Guid.Empty };
    await Act("refresh");
    Check(Nodes(View("manual default").Root).Single(n => n.Id == "mapper.active.reason").Text == "Manually activated for this app",
        "An intentional Default override must differ from fallback");
    data = data with { ManualForTarget = false, SelectedProfile = null };
    await Act("refresh");
    await WaitReady();
    await Act("profiles");
    await Act("load." + profile.ToString("N"));
    Check(Nodes(View("linked").Root).Any(n => n.Id == "mapper.activate"), "Linked desktop has no activation action");
    data = data with { TargetName = "Avowed", Profiles = [savedDesktop with { AppName = "ChatGPT", MatchesTarget = false }] };
    await Act("refresh");
    Check(Nodes(View("other link").Root).Single(n => n.Id == "mapper.active.reason").Text == "No automatic profile for this app",
        "Another app's link was shown as relevant");
    await WaitReady();
    Check(data.SelectedProfile == null, "An unlinked foreground was activated implicitly");
    await Act("profiles");
    var choose = "activate." + profile.ToString("N");
    Check(Nodes(View("saved").Root).Any(n => n.ActionId == choose), "Saved profile has no Activate button");
    await Act(choose);
    await Act("dismiss");
    Check(Nodes(View("back").Root).Any(n => n.ActionId == choose), "Back did not return to Profiles");
    await Act(choose);
    await Act("apply");
    await WaitReady();
    Check(data.ManualForTarget && data.SelectedProfile == profile && data.Profiles.Single().AppName == "ChatGPT",
        "Explicit app override lost its linked profile");
    await Act("automatic.resume");
    await WaitReady();
    data = data with { TargetTicket = null, TargetName = null, DetectionFailed = true };
    await Act("refresh");
    await WaitReady();
    var recovery = Nodes(View("foreground recovery").Root).ToArray();
    Check(recovery.Single(n => n.Id == "mapper.tasks").Focus?.Down == "row.A" &&
          recovery.Single(n => n.Id == "row.A").Focus?.Up == "mapper.tasks",
          "Task switcher should lead directly into the first mapping in both directions");
    Check(recovery.Single(n => n.Id == "mapper.scroll").InitialChildFocusId != null &&
          recovery.Single(n => n.Id == "mapper.list").InitialChildFocusId == null &&
          recovery.Single(n => n.Id == "mapper.activate").Focus?.Right == "mapper.scroll",
          "Toolbar entry should remember only mapping rows");
    await Act("activate");
    Check(Nodes(View("no target").Root).All(n => n.Id != "dialog.activate.apply") &&
        Nodes(View("no target").Root).Any(n => n.Id == "dialog.activate.apply.all"), "Unknown foreground offered a local override");
    await Act("apply");
    Check(!data.ManualForTarget, "Application override accepted without a ticket");
    await Act("dismiss");
    data = data with { TargetTicket = target, TargetName = "Avowed", DetectionFailed = false };
    data = data with { Exclusive = false, Profiles = [] };
    await Act("refresh");
    await WaitReady();
    var off = Nodes(View("off").Root).ToArray();
    var setup = off.Single(n => n.Id == "mapper.setup.open");
    Check(setup.Intent is { ContractId: WidgetIntentContracts.OpenExclusiveControl, Presentation: WidgetIntentPresentation.OpenWidget } &&
        !setup.Intent.Payload.EnumerateObject().Any(), "Setup must navigate without sending settings changes");
    Check(off.Any(n => n.Id == "mapper.setup.title" && n.Text == "Exclusive control is off") &&
        off.Any(n => n.Id == "identify") && off.All(n => n.Id != "mapper.activate"), "Off state must explain why only editing is available");
    data = data with { Waiting = true };
    await Act("refresh");
    await WaitReady();
    var waiting = Nodes(View("waiting").Root).ToArray();
    Check(waiting.All(n => n.Id != "mapper.setup") && waiting.Any(n => n.Text?.Contains("Waiting for controller") == true) &&
        waiting.Any(n => n.Id == "mapper.waiting.help" && n.Text!.Contains("overlay shortcut")),
        "Do not prompt a waiting controller to enable Exclusive control");
    data = data with { Waiting = false, Exclusive = true };
    await Act("refresh");
    await WaitReady();
    await Act("identify");
    await WaitReady();
    Check(View("cancel identify").InitialFocusId == "row.A", "Cancelled identify changed selection");
    press = Button.B;
    await Act("identify");
    await WaitReady();
    Check(View("identify").InitialFocusId == "dialog.choose.B", "Fresh B did not open B assignments");
    await Act("dismiss");
    var editor = View("loaded");
    foreach (var key in ControllerLayout.Inputs)
    {
        var row = Nodes(editor.Root).Single(n => n.Id == "row." + key);
        var marker = Nodes(row.FocusPresentation!).Single(n => n.Kind == ViewNodeKind.Drawing);
        var ring = marker.Drawing!.Layers.Last();
        Check(!marker.IsFocusable && marker.Drawing is { Width: 600, Height: 360 } &&
            ring.Stroke == DrawingPaint.Focus && ring.X >= 0 && ring.Y >= 0 &&
            ring.X + ring.Width <= 600 && ring.Y + ring.Height <= 360, "Invalid controller overlay " + key);
        if (key == Button.B)
            Check(ring.Shape == DrawingShape.Ellipse && ring.X + ring.Width / 2 == (sony ? 505 : 494) &&
                ring.Y + ring.Height / 2 == 122, "Wrong face button location");
        Check(row.Children.Single(n => n.Id == row.Id + ".arrow").Glyph == WidgetGlyph.Forward &&
            row.Children.Single(n => n.Id == row.Id + ".status").Glyph == null &&
            row.Children.All(n => n.Glyph != WidgetGlyph.ChevronRight), "Redundant arrow on " + key);
    }
    var figure = Nodes(editor.Root).Single(n=>n.Id == "row.B").FocusPresentation!;
    Check(Nodes(editor.Root).Single(n => n.Id == "mapper.art").PackageIcon?.AssetId == (sony ? "sony-body" : "xbox-body"),
        "wrong stable controller body");
    Check(Nodes(figure).Any(n => n.Id == "row.B.figure.marker") && !Nodes(figure).Any(n => n.PackageIcon != null),
        "focused highlight should not load an SVG");
    await Act("profiles");
    await Act("dismiss");
    output = Button.RightStick;
    await Act("identify");
    await WaitReady();
    Check(lastPrompt == new ControllerButtonPrompt(true) && View("two presses").InitialFocusId == "dialog.conflict.swap",
        "Physical assignment bypassed conflict check");
    await Act("dismiss");
    await Act("dismiss");
    await Act("edit.B");
    await WaitReady();
    Check(lastPrompt == new ControllerButtonPrompt(true, Button.B), "Row didn't skip source identification");
    output = null;
    var picker = await Act("dismiss");
    Check(picker.InitialFocusId == "dialog.choose.B","Conflict Back did not return to the picker");
    await Act("send.RightStick");
    var review = await Act("both");
    Check(Nodes(review.Root).Any(n=>n.Id == "mapper.review"), "Review not offered");
    Check(Nodes(review.Root).Single(n => n.Id == "row.B.status").Glyph == WidgetGlyph.Edit,
        "Unsaved mapping lost its edit marker");
    Check(Nodes((await Act("review")).Root).Any(n=>n.Id == "review.missing"), "Missing output not disclosed");
    await Act("dismiss");
    await Act("undo");
    await Act("edit.B");
    await WaitReady();
    await Act("send.RightStick");
    await Act("swap");
    await Act("options");
    await Act("rename","My layout");
    await Act("link");
    await Act("dismiss");
    await Act("review");
    await Act("save");
    await WaitReady();
    Check(data.Profiles.Single().Automatic && data.Profiles.Single().Name == "My layout", "default activation lost");
    await Act("test");
    await Act("identify");
    await WaitReady();
    Check(Nodes(View("physical test").Root).Any(n => n.Id == "mapper.status" && n.Text == (sony ? "Last test · Circle → R3" : "Last test · B → Right stick click")),
        "Test mode did not translate B");
    await Act("edit.B");
    await Act("test");
    await Act("options");
    await Act("delete");
    await Act("delete.confirm");
    await WaitReady();
    Check(data.Profiles.Count == 0, "Delete did not complete");
    await Act("profiles");
    await Act("import");
    await releaseStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    try
    {
        Check(!Nodes(View("held release").Root).Any(n => n.Id == "slot.0"),
            "Slot list published while input is still blocked");
    }
    finally { finishRelease.TrySetResult(); }
    await WaitReady();
    Check(released == 1 && View("slots").InitialFocusId == "slot.0", "Source not retired or slots missing");
    var unsupported = await Act("slot.1");
    Check(unsupported.InitialFocusId == "import.cancel" && Nodes(unsupported.Root).Any(n => n.Id == "mapping.empty"),
        "Empty slot should offer Back");
    Check((await Act("dismiss")).InitialFocusId == "slot.1", "Back lost the selected controller");
    await Act("slot.0");
    await Act("input.0");
    await Act("import.identify");
    await WaitReady();
    Check(Nodes(View("matched").Root).Any(n => n.Id == "import.accept"), "Identified output missing");
    await Act("input.1");
    await Act("import.identify");
    await WaitReady();
    Check(Nodes(View("duplicate").Root).Any(n => n.Id == "input.warning"), "Duplicate silently accepted");
    press = Button.RightStick;
    await Act("import.identify");
    await WaitReady();
    Check(View("matched second input").InitialFocusId == "input.1", "Lost identified binding");
    await Act("dismiss");
    await Act("slot.1");
    await Act("dismiss");
    Check((await Act("slot.0")).InitialFocusId == "input.0", "Stale binding index followed the next slot");
    Check(Nodes(View("reopened").Root).Any(n => n.Id == "import.accept"), "Matches lost after slot change");
    await Act("accept");
    await Act("dismiss");
    Check(Nodes(View("new draft").Root).Any(n => n.Id == "mapper.review") && data.Profiles.Count == 0,
        "Import should be a draft only");
    await Act("review");
    Check(Nodes(View("preview").Root).Any(n => n.Id == "dialog.review.change.B"),
        "Missing reviewed PadForge B assignment");
    await Act("dismiss");
    await Act("profiles");
    await Act("import");
    cancelFile = true;
    await Act("discard");
    await WaitReady();
    Check(released == 1 && !Nodes(View("picker cancelled").Root).Any(n => n.Id == "mapper.review"),
        "Discarded edits returned after cancelling the picker");
    cancelFile = false;
    data = data with
    {
        Revision = Guid.NewGuid(),
        Profiles = [new(profile, "EXAMPLE", ControllerLayout.Default.Bindings, true, "Avowed", true)]
    };
    await Act("refresh");
    await WaitReady();
    await Act("profiles");
    await Act("import");
    await WaitReady();
    await Act("slot.0");
    await Act("input.0");
    await Act("physical.B");
    var copy = await Act("accept");
    Check(Nodes(copy.Root).Any(n => n.Id == "dialog.edit.name" && n.TextEntryValue == "Layout 1") &&
        Nodes(copy.Root).Any(n => n.Id == "options.linked" && n.Text!.EndsWith("None")) &&
        data.Profiles.Single().Name == "EXAMPLE", "Duplicate name replaced a profile or inherited its app");
    await Act("dismiss");
    bytes[0] = 0;
    await Act("profiles");
    await Act("import");
    await Act("discard");
    await WaitReady();
    Check(released == 3 && Nodes(View("bad archive").Root).Any(n => n.Id == "mapper.status" &&
        n.Text!.Contains("valid .pfprofile")), "Invalid source retained or error suppressed");
    bytes = Archive(desktopXml).ToArray();
    file = new WidgetFileReference(new string('b',32), "desktop.pfprofile", "application/octet-stream", bytes.Length, long.MaxValue);
    await Act("profiles");
    await Act("import");
    await WaitReady();
    var detected = Nodes(View("desktop import").Root).ToArray();
    Check(detected.Any(n => n.Id == "mapping.left" && n.Text!.Contains("Scroll")) &&
        detected.Any(n => n.Id == "mapping.right" && n.Text!.Contains("Pointer")) &&
        detected.Any(n => n.Text?.Contains("Left click") == true) &&
        detected.Any(n => n.Text?.Contains("Ctrl + C") == true), "Desktop targets missing from review");
    var numbered = detected.Single(n => n.Text?.Contains("Button 3  ·  Identify") == true);
    await Act(numbered.Id!);
    await Act("physical.X");
    var imported = await Act("accept");
    Check(Nodes(imported.Root).Any(n => n.Id == "options.linked" && n.Text!.EndsWith("None")), "Auto-linked an imported layout");
    await Act("dismiss");
    var desktopReview = await Act("review");
    Check(Nodes(desktopReview.Root).Any(n => n.Id == "dialog.review.change.RightTrigger" && n.Text!.Contains("Left click")) &&
        Nodes(desktopReview.Root).Any(n => n.Id == "dialog.review.change.X" && n.Text!.Contains("Ctrl + C")) &&
        Nodes(desktopReview.Root).Any(n => n.Id == "review.app" && n.Text!.EndsWith("Manual")), "Imported draft lost a mapping or activation");
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
}

static MemoryStream Archive(string content, bool duplicate = false)
{
    var memory = new MemoryStream();
    using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen:true))
        for (int i=0;i<(duplicate?2:1);i++)
        {
            using var writer = new StreamWriter(archive.CreateEntry("profile.xml").Open());
            writer.Write(content);
        }
    memory.Position = 0;
    return memory;
}
var import = await PadForgeImport.ReadAsync(Archive(xml), default);
Check(import.Slots.Length == 2 && import.Slot.Inputs.Length == 2 && import.Slot.Warnings.Length == 2 &&
      import.Slots[1].Inputs.IsEmpty, "Unsupported mappings must not be flattened");
Check(import.Slot.Inputs.All(i => i.Source is null), "Guessed a numbered input");
var identified = import.Identify(0, Button.B).Identify(1, Button.RightStick);
Check(identified.Slot.Layout().Bindings[Button.B] == Button.RightStick &&
      identified.Slot.Layout().Bindings[Button.RightStick] == Button.B, "Incorrect PadForge translation");
// PadForge ProfileData shape. Slot arrays are positional even when a MappingSet is empty.
const string exported = """
<ProfileData xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
<Name>Controller</Name><ExecutableNames>C:\Example\Game.exe</ExecutableNames>
<ProfileSlotMappingSets>
  <MappingSet xsi:nil="true"/>
  <MappingSet>
    <Row Target="ButtonA" LayerMask="Shift" NoInherit="true"/>
    <Row Target="ButtonA" LayerMask="Base" CombineMode="OR" CombineExpression="">
      <Source Kind="Direct" DeviceGuid="" Descriptor="Button 0" Invert="false" ParamModifier="" />
      <Source Kind="Direct" DeviceGuid="" Descriptor="POV 0 Up"/>
    </Row>
    <Row Target="ButtonB"/>
    <Row Target="ButtonY" LayerMask="Shift"><Source Descriptor="Button 7"/></Row>
    <Row Target="ButtonX" CombineMode="XOR"><Source Descriptor="Button 4"/></Row>
    <Row Target="LeftShoulder"><Source Descriptor="Button 3"/><Source Descriptor="Axis 2"/></Row>
  </MappingSet>
  <MappingSet><Row Target="ButtonY"><Source Descriptor="Button 7"/></Row></MappingSet>
</ProfileSlotMappingSets>
<ProfileSlotCreated><Created>false</Created><Created>true</Created><Created>true</Created></ProfileSlotCreated>
<ProfileSlotEnabled><Enabled>false</Enabled><Enabled>true</Enabled><Enabled>false</Enabled></ProfileSlotEnabled>
</ProfileData>
""";
var layered = await PadForgeImport.ReadAsync(Archive(exported), default);
Check(layered.Slots.Length == 2 && layered.Slot.Number == 2 && layered.Slots[1].Inputs.IsEmpty,
    "Inactive controller revived or slots renumbered");
Check(layered.Slot.Inputs.Length == 2 && layered.Slot.Warnings.Length == 3 &&
    layered.Slot.Inputs.All(i => i.Output == Button.A && i.Source is null), "Layer, output or OR semantics lost");
var shared = layered.Identify(0, Button.X).Identify(1, Button.DPadUp).Slot.Layout();
Check(shared.Bindings[Button.X] == Button.A && shared.Bindings[Button.DPadUp] == Button.A &&
    shared.Bindings[Button.B] == Button.B, "Unbound output disabled a physical button or the OR inputs changed");
foreach (var id in new[] { "2f969a82-1627-9fe3-39e4-8c0822bbbe5b", "658d5467-bd55-242e-a304-124c556c7099" })
    Check((await PadForgeImport.ReadAsync(Archive(exported.Replace("DeviceGuid=\"\"", $"DeviceGuid=\"{id}\"")), default))
        .Slot.Inputs.IsEmpty, "Keyboard or mouse inputs offered for identification");
var mixed = exported.Replace("DeviceGuid=\"\" Descriptor=\"Button 0\"", "DeviceGuid=\"controller-2\" Descriptor=\"Button 0\"");
Check((await PadForgeImport.ReadAsync(Archive(mixed), default)).Slot.Inputs.IsEmpty, "Combined different controllers");
var duplicateInput = xml.Replace("Button 9", "Button 2");
Check((await PadForgeImport.ReadAsync(Archive(duplicateInput), default)).Slot.Inputs.IsEmpty, "Ambiguous input guessed");
var desktopFile = await PadForgeImport.ReadAsync(Archive(desktopXml), default);
var kbm = desktopFile.Slot.Layout();
Check(kbm.Controls.Left == StickAction.Scroll && kbm.Controls.Right == StickAction.Pointer &&
    desktopFile.Slot.Warnings.Any(w => w.Contains("Touchpad")), "Lost paired axes or silently added touch");
Check(kbm.Controls.Buttons[Button.RightTrigger].Key == 1 && kbm.Controls.Buttons[Button.LeftTrigger].Key == 2 &&
    kbm.Controls.Buttons[Button.LeftStick].Key == 4, "Mouse buttons did not match exported inputs");
Check(kbm.Controls.Buttons[Button.B].Key == 27 && kbm.Controls.Buttons[Button.A].Key == 13 &&
    kbm.ControllerOutput(Button.Y) == Button.Y && !kbm.Controls.Buttons.ContainsKey(Button.Menu), "Lost base assignments or touched reserved input");
var number = Array.FindIndex(desktopFile.Slot.Inputs.ToArray(), i => i.Description == "Button 3");
Check(desktopFile.Slot.Inputs[number].Source == null &&
    desktopFile.Identify(number, Button.X).Slot.Layout().Controls.Buttons[Button.X].Label == "Ctrl + C", "Unknown input or chord translation");
foreach (var broken in new[] { "Kind=\"Toggle\"", "GateDescriptor=\"Button 1\"", "Invert=\"true\"" })
{
    var bad = desktopXml.Replace("Target=\"KbmKeyA2\"><Source", $"Target=\"KbmKeyA2\"><Source {broken}");
    Check(!(await PadForgeImport.ReadAsync(Archive(bad), default)).Slot.Inputs.Any(i => i.Description == "Button 3"),
        "Unsupported modifier became an ordinary key");
}
var partialAxes = desktopXml.Replace("Gamepad RightStickY", "Axis 2");
Check((await PadForgeImport.ReadAsync(Archive(partialAxes), default)).Slot.Right == StickAction.Controller, "Partial pointer inferred");
var largeXml = Archive("<ProfileData>" + new string('a', 2 * 1024 * 1024) + "</ProfileData>");
var manyFiles = Archive(xml);
using (var package = new ZipArchive(manyFiles, ZipArchiveMode.Update, leaveOpen:true))
    for (var i = 0; i < 256; i++) package.CreateEntry("data/" + i);
manyFiles.Position = 0;
foreach (var archive in new[]{largeXml, manyFiles, Archive(xml,true), Archive("<!DOCTYPE ProfileData []>"+xml), Archive("<ProfileData/>")})
{
    try { await PadForgeImport.ReadAsync(archive,default); throw new Exception("Unexpected import"); }
    catch(Exception error) when(error is InvalidDataException or NotSupportedException or System.Xml.XmlException){++checks;}
}
Console.WriteLine($"Controller Mapper passed {checks} checks.");
