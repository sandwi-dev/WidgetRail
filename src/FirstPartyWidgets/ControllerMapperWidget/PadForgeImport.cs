using System.Collections.Immutable;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using WidgetRail.WidgetProtocol;
using Button = WidgetRail.WidgetProtocol.ControllerButton;

namespace WidgetRail.FirstPartyWidgets.ControllerMapper;

internal sealed record InputMatch(string Description, Button? Output, Button? Source = null, DesktopBinding? Desktop = null);
internal sealed record ImportSlot(int Number, ImmutableArray<InputMatch> Inputs, ImmutableArray<string> Warnings,
    StickAction Left = StickAction.Controller, StickAction Right = StickAction.Controller)
{
    internal int StickCount => (Left != StickAction.Controller ? 1 : 0) + (Right != StickAction.Controller ? 1 : 0);
    internal bool CanImport => StickCount > 0 || Inputs.Any(i => i.Source.HasValue);
    internal ControllerLayout Layout()
    {
        var layout = new ControllerLayout(ControllerLayout.Default.Bindings, DesktopControls.Empty with { Left = Left, Right = Right });
        foreach (var row in Inputs)
            if (row.Source is { } source)
                layout = row.Desktop is { } desktop ? layout.AssignDesktop(source, desktop) : layout.Assign(source, row.Output);
        return layout;
    }
}

internal sealed record ImportReview(string Name, ImmutableArray<ImportSlot> Slots, int Selected = 0)
{
    internal ImportSlot Slot => Slots[Selected];
    internal ImportReview Identify(int index, Button? source)
    {
        if (source is { } trigger && ControllerLayout.IsTrigger(trigger) && Slot.Inputs[index].Desktop is null)
            throw new InvalidOperationException("A trigger needs a desktop action.");
        if (source.HasValue && Slot.Inputs.Where((_, i) => i != index).Any(item => item.Source == source))
            throw new InvalidOperationException("Already assigned.");
        var changed = Slot with { Inputs = Slot.Inputs.SetItem(index, Slot.Inputs[index] with { Source = source }) };
        return this with { Slots = Slots.SetItem(Selected, changed) };
    }
}

internal static class PadForgeImport
{
    private const int MaximumArchive = 8 * 1024 * 1024;
    private const int MaximumXml = 2 * 1024 * 1024;
    private static readonly Dictionary<string, Button> Outputs = new(StringComparer.Ordinal)
    {
        ["ButtonA"] = Button.A, ["ButtonB"] = Button.B, ["ButtonX"] = Button.X, ["ButtonY"] = Button.Y,
        ["LeftShoulder"] = Button.LeftBumper, ["RightShoulder"] = Button.RightBumper,
        ["LeftThumbButton"] = Button.LeftStick, ["RightThumbButton"] = Button.RightStick,
        ["DPadUp"] = Button.DPadUp, ["DPadDown"] = Button.DPadDown,
        ["DPadLeft"] = Button.DPadLeft, ["DPadRight"] = Button.DPadRight
    };

    internal static async Task<ImportReview> ReadAsync(Stream source, CancellationToken token)
    {
        if (source.Length is <= 0 or > MaximumArchive) throw new InvalidDataException();
        // Broker streams support async reads. Never extract packages, resolve paths or activate macros.
        var bytes = new byte[(int)source.Length];
        await source.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        if (archive.Entries.Count > 256) throw new InvalidDataException();
        var matches = archive.Entries.Where(e => e.FullName.Equals("profile.xml", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || matches[0].Length is <= 0 or > MaximumXml) throw new InvalidDataException();
        var xml = new byte[(int)matches[0].Length];
        using (var entry = matches[0].Open())
        {
            await entry.ReadExactlyAsync(xml, token).ConfigureAwait(false);
            if (entry.ReadByte() != -1) throw new InvalidDataException();
        }
        var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            MaxCharactersInDocument = MaximumXml, IgnoreComments = true, IgnoreProcessingInstructions = true };
        using var input = new MemoryStream(xml, writable: false);
        using (var verify = XmlReader.Create(input, options))
        {
            int nodes = 0;
            while (verify.Read())
            {
                if (verify.Depth > 32 || ++nodes > 24000 || verify.AttributeCount > 256) throw new InvalidDataException();
                token.ThrowIfCancellationRequested();
            }
        }
        input.Position = 0;
        using var reader = XmlReader.Create(input, options);
        var root = XElement.Load(reader);
        if (root.Name != "ProfileData" || root.Elements("ProfileSlotMappingSets").Take(2).Count() > 1)
            throw new InvalidDataException();
        var name = root.Element("Name")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl) ||
            name.Equals("Default", StringComparison.OrdinalIgnoreCase)) name = "Imported layout";
        var table = root.Element("ProfileSlotMappingSets") ?? throw new NotSupportedException("Legacy profile");
        var sets = table.Elements("MappingSet").ToArray();
        if (sets.Length is 0 or > 32) throw new InvalidDataException();
        var created = root.Element("ProfileSlotCreated")?.Elements("Created").ToArray();
        var enabled = root.Element("ProfileSlotEnabled")?.Elements("Enabled").ToArray();
        var slots = ImmutableArray.CreateBuilder<ImportSlot>();
        for (int i = 0; i < sets.Length; ++i)
        {
            if (!sets[i].Elements("Row").Any()) continue;
            // Empty array positions still count toward the slot number in the exported profile.
            if (!ActiveAt(created, i) || !ActiveAt(enabled, i))
                slots.Add(new(i + 1, [], ["This controller slot is inactive in PadForge."]));
            else
                slots.Add(ParseSlot(sets[i], i + 1, root.Element("ProfileMacros")?.HasElements == true));
        }
        if (slots.Count == 0) throw new InvalidDataException();
        return new(name, slots.ToImmutable());
    }

    private static bool ActiveAt(XElement[]? flags, int index) =>
        flags is null || index >= flags.Length || XmlConvert.ToBoolean(flags[index].Value.Trim());

    // PadForge ImportBuilder.AllKeyboardsGuid and AllMiceGuid. Both can use "Button N"
    // descriptors. Other device IDs are opaque and always need player identification.
    private static readonly Guid AllKeyboards = new("2f969a82-1627-9fe3-39e4-8c0822bbbe5b");
    private static readonly Guid AllMice = new("658d5467-bd55-242e-a304-124c556c7099");

    private static ImportSlot ParseSlot(XElement set, int number, bool macros)
    {
        var warnings = ImmutableArray.CreateBuilder<string>();
        var inputs = ImmutableArray.CreateBuilder<InputMatch>();
        if (macros || set.Elements("Menu").Any()) warnings.Add("Macros and menus skipped.");
        var rows = set.Elements("Row").ToArray();
        if (rows.Length > 512) throw new InvalidDataException();
        var baseRows = rows.Where(r => (string?)r.Attribute("LayerMask") is null or "" or "Base").ToArray();
        if (baseRows.Length != rows.Length || set.Elements("ShiftActivator").Any())
            warnings.Add("Only the base layer is imported.");
        var devices = baseRows.SelectMany(r => r.Elements("Source")).Select(s => (string?)s.Attribute("DeviceGuid") ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (devices.Length > 1) return new(number, [], ["This slot combines multiple devices."]);
        if (Guid.TryParse(devices.FirstOrDefault(), out var id) && (id == AllKeyboards || id == AllMice))
            return new(number, [], ["Keyboard and mouse inputs are unsupported."]);
        int skipped = 0;
        bool unbound = false;
        var axes = new Dictionary<string, string>();
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var skippedTouch = false;
        foreach (var group in baseRows.GroupBy(r => (string?)r.Attribute("Target") ?? ""))
        {
            var row = group.First();
            var sources = group.SelectMany(r => r.Elements("Source")).ToArray();
            if (sources.Length == 0) { unbound = true; continue; }
            var descriptors = sources.Select(v => (string?)v.Attribute("Descriptor") ?? "").ToArray();
            var axis = group.Key is "KbmMouseX" or "KbmMouseY" or "KbmScroll" or "KbmScrollH";
            var mode = (string?)row.Attribute("CombineMode");
            if (group.Count() != 1 || sources.Length > 14 ||
                Outputs.ContainsKey(group.Key) && descriptors.Any(d => !Digital(d) && NamedInput(d) is null) ||
                (mode is not (null or "") && mode != (axis ? "MaxAbs" : "OR")) ||
                !string.IsNullOrEmpty((string?)row.Attribute("CombineExpression")) ||
                sources.Any(v => !Direct(v)))
            {
                blocked.UnionWith(descriptors);
                skipped++;
                continue;
            }
            if (axis)
            {
                // The starter layout also uses optional touchpad pointers. Accept
                // just a single complete stick pair. Never combine two axes
                // from different sticks or infer an axis from a device number.
                var horizontal = group.Key is "KbmMouseX" or "KbmScrollH";
                var suffix = horizontal ? "X" : "Y";
                var sticks = descriptors.Where(x => x == "Gamepad LeftStick" + suffix ||
                    x == "Gamepad RightStick" + suffix).ToArray();
                if (sticks.Length == 1 && descriptors.All(x => x == sticks[0] ||
                    group.Key.StartsWith("KbmMouse", StringComparison.Ordinal) &&
                    (x == "Touchpad 0 Pointer " + suffix || x == "Touchpad 1 Pointer " + suffix)))
                {
                    axes.Add(group.Key, sticks[0]);
                    skippedTouch |= descriptors.Length > 1;
                }
                else { blocked.UnionWith(descriptors); ++skipped; }
                continue;
            }
            foreach (var description in descriptors)
            {
                if (!destinations.TryGetValue(description, out var targets))
                    destinations.Add(description, targets = []);
                targets.Add(group.Key);
            }
        }

        StickAction Route(string side)
        {
            var x = "Gamepad " + side + "StickX";
            var y = "Gamepad " + side + "StickY";
            bool Pair(string a, string b) => axes.GetValueOrDefault(a) == x && axes.GetValueOrDefault(b) == y;
            if (blocked.Contains(x) || blocked.Contains(y) || destinations.ContainsKey(x) || destinations.ContainsKey(y) ||
                axes.Values.Count(v => v == x || v == y) != 2) return StickAction.Controller;
            if (Pair("KbmMouseX", "KbmMouseY")) return StickAction.Pointer;
            if (Pair("KbmScrollH", "KbmScroll")) return StickAction.Scroll;
            return StickAction.Controller;
        }
        var left = Route("Left");
        var right = Route("Right");
        if (skippedTouch) warnings.Add("Touchpad input skipped.");
        if (axes.Count > 2 * ((left != StickAction.Controller ? 1 : 0) + (right != StickAction.Controller ? 1 : 0)))
            warnings.Add("Incomplete or conflicting stick axes skipped.");
        if (left != StickAction.Controller || right != StickAction.Controller)
            warnings.Add("Sticks use WidgetRail speed and dead zones.");

        foreach (var (description, targets) in destinations)
        {
            var source = NamedInput(description);
            if (blocked.Contains(description) || source is null && !Digital(description))
            { ++skipped; continue; }
            if (targets.Count == 1 && Outputs.TryGetValue(targets[0], out var target) &&
                !(source is { } key && ControllerLayout.IsTrigger(key)))
                inputs.Add(new(description, target, source));
            else if (TryDesktop(targets, out var binding))
                inputs.Add(new(description, null, source, binding));
            else ++skipped;
        }
        if (unbound) warnings.Add("Empty outputs skipped. Disable individual buttons in the draft.");
        if (skipped > 0) warnings.Add($"Unsupported, conditional or conflicting mappings skipped · {skipped}");
        if (inputs.Any(i => i.Desktop is { Key: > 4 })) warnings.Add("Keyboard actions send one keystroke per press.");
        if (inputs.Count > ControllerLayout.Inputs.Length) throw new InvalidDataException();
        return new(number, inputs.ToImmutable(), warnings.ToImmutable(), left, right);
    }

    private static bool Direct(XElement s) =>
        (string?)s.Attribute("Kind") is null or "Direct" &&
        (string?)s.Attribute("Invert") is null or "false" or "0" &&
        (string?)s.Attribute("InvertOutput") is null or "false" or "0" &&
        (string?)s.Attribute("ParamModifier") is null or "" &&
        (string?)s.Attribute("GateDescriptor") is null or "" &&
        (string?)s.Attribute("Gate2Descriptor") is null or "" &&
        (string?)s.Attribute("HalfAxis") is null or "false" or "0" &&
        (string?)s.Attribute("Bidirectional") is null or "false" or "0" &&
        (s.Attribute("DescriptorDeviceGuid") is not { } original ||
            string.Equals(original.Value, (string?)s.Attribute("DeviceGuid") ?? "", StringComparison.OrdinalIgnoreCase));

    private static Button? NamedInput(string description) => description switch
    {
        "Gamepad ButtonA" => Button.A, "Gamepad ButtonB" => Button.B,
        "Gamepad ButtonX" => Button.X, "Gamepad ButtonY" => Button.Y,
        "Gamepad LeftShoulder" => Button.LeftBumper, "Gamepad RightShoulder" => Button.RightBumper,
        "Gamepad LeftStick" => Button.LeftStick, "Gamepad RightStick" => Button.RightStick,
        "Gamepad LeftTrigger" => Button.LeftTrigger, "Gamepad RightTrigger" => Button.RightTrigger,
        "Gamepad DPadUp" => Button.DPadUp, "Gamepad DPadDown" => Button.DPadDown,
        "Gamepad DPadLeft" => Button.DPadLeft, "Gamepad DPadRight" => Button.DPadRight,
        _ => null
    };

    // PadForge stores one row per output. Combine only a single key and
    // unique modifiers from the same direct input. No macro interpretation.
    private static bool TryDesktop(List<string> targets, out DesktopBinding binding)
    {
        binding = default;
        if (targets.Count == 1)
        {
            byte click = targets[0] switch { "KbmMBtn0" => 1, "KbmMBtn1" => 2, "KbmMBtn2" => 4, _ => 0 };
            if (click != 0) { binding = new(click); return true; }
        }
        byte key = 0;
        var modifiers = KeyModifiers.None;
        foreach (var target in targets)
        {
            if (target.Length != 8 || !target.StartsWith("KbmKey", StringComparison.Ordinal) ||
                !byte.TryParse(target.AsSpan(6), System.Globalization.NumberStyles.AllowHexSpecifier,
                    System.Globalization.CultureInfo.InvariantCulture, out var vk)) return false;
            var flag = vk switch
            {
                0x10 or 0xA0 => KeyModifiers.Shift, 0x11 or 0xA2 => KeyModifiers.Control,
                0x12 or 0xA4 => KeyModifiers.Alt, _ => KeyModifiers.None
            };
            if (flag == KeyModifiers.None)
            {
                if (key != 0 || vk <= 4) return false;
                key = vk;
            }
            else if ((modifiers & flag) != 0) return false;
            else modifiers |= flag;
        }
        binding = new(key, modifiers);
        return binding.Valid;
    }

    private static bool Digital(string? descriptor)
    {
        if (descriptor is not { Length: > 0 and < 32 }) return false;
        var words = descriptor.Split(' ');
        return (words is ["Button", _] || words is ["POV", _, "Up" or "Down" or "Left" or "Right"]) &&
            words[1].Length is > 0 and <= 3 && words[1].All(char.IsAsciiDigit);
    }
}
