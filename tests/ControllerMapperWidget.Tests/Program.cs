using System.IO.Compression;
using WidgetRail.FirstPartyWidgets.ControllerMapper;
using WidgetRail.WidgetCatalog;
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
var compiled = WrssThemeCompiler.Compile(WrssPackageLoader.LoadFile(Path.Combine(styles, "default.wrss"),styles));
Check(compiled.IsValid, string.Join("\n", compiled.Diagnostics));

const string xml = """
<ProfileData><Name>Example</Name><ProfileSlotMappingSets>
<MappingSet><Row Target="RightThumbButton" LayerMask="Base"><Source Kind="Direct" Descriptor="Button 2"/></Row>
<Row Target="ButtonB"><Source Descriptor="Button 9"/></Row>
<Row Target="ButtonA"><Source Descriptor="Button 1" Kind="Toggle"/></Row></MappingSet>
<MappingSet><Row Target="ButtonX" CombineMode="AND"><Source Descriptor="Button 3"/></Row></MappingSet>
</ProfileSlotMappingSets><ProfileMacros><Macro/></ProfileMacros></ProfileData>
""";
static IEnumerable<ViewNode> Nodes(ViewNode node) => new[] { node }.Concat(node.Children.SelectMany(Nodes));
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
            if (command.Action == "save")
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
    Check(!Nodes(View("active").Root).Any(n => n.Id == "mapper.setup"), "Active controller offered setup");
    data = data with { Exclusive = false };
    await Act("refresh");
    await WaitReady();
    var off = Nodes(View("off").Root).ToArray();
    var setup = off.Single(n => n.Id == "mapper.setup.open");
    Check(setup.Intent is { ContractId: WidgetIntentContracts.OpenExclusiveControl, Presentation: WidgetIntentPresentation.OpenWidget } &&
        !setup.Intent.Payload.EnumerateObject().Any(), "Setup must navigate without sending settings changes");
    Check(off.Any(n => n.Id == "mapper.setup.title" && n.Text == "Exclusive control is off") &&
        off.Any(n => n.Id == "identify") && off.All(n => n.Id != "mapper.apply"), "Off state must explain why only editing is available");
    data = data with { Waiting = true };
    await Act("refresh");
    await WaitReady();
    var waiting = Nodes(View("waiting").Root).ToArray();
    Check(waiting.All(n => n.Id != "mapper.setup") && waiting.Any(n => n.Text?.Contains("Waiting for controller") == true),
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
