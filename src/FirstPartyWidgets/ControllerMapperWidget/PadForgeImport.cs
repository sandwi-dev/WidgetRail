using System.Collections.Immutable;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using WidgetRail.WidgetProtocol;
using Button = WidgetRail.WidgetProtocol.ControllerButton;

namespace WidgetRail.FirstPartyWidgets.ControllerMapper;

internal sealed record InputMatch(string Description, Button Output, Button? Source = null);
internal sealed record ImportSlot(int Number, ImmutableArray<InputMatch> Inputs, ImmutableArray<string> Warnings)
{
    internal ControllerLayout Layout()
    {
        var layout = ControllerLayout.Default;
        foreach (var row in Inputs)
            if (row.Source is { } source) layout = layout.Assign(source, row.Output);
        return layout;
    }
}

internal sealed record ImportReview(string Name, ImmutableArray<ImportSlot> Slots, int Selected = 0)
{
    internal ImportSlot Slot => Slots[Selected];
    internal ImportReview Identify(int index, Button? source)
    {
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
        foreach (var group in baseRows.GroupBy(r => (string?)r.Attribute("Target") ?? ""))
        {
            // Do not flatten a shifted or conditional action into a normal press.
            var row = group.First();
            if (!Outputs.TryGetValue(group.Key, out var target) || group.Count() != 1 ||
                (string?)row.Attribute("CombineMode") is not (null or "" or "OR") ||
                !string.IsNullOrEmpty((string?)row.Attribute("CombineExpression")))
            { ++skipped; continue; }
            var sources = row.Elements("Source").ToArray();
            // An unbound output says nothing about which physical input to disable.
            if (sources.Length == 0) { unbound = true; continue; }
            if (sources.Length > 12 || sources.Any(s =>
                (string?)s.Attribute("Kind") is not (null or "Direct") ||
                (string?)s.Attribute("Invert") is not (null or "false" or "0") ||
                (string?)s.Attribute("InvertOutput") is not (null or "false" or "0") ||
                (string?)s.Attribute("ParamModifier") is not (null or "") ||
                (string?)s.Attribute("HalfAxis") is not (null or "false" or "0") ||
                (string?)s.Attribute("Bidirectional") is not (null or "false" or "0") ||
                s.Attribute("DescriptorDeviceGuid") is { } original &&
                    !string.Equals(original.Value, (string?)s.Attribute("DeviceGuid") ?? "", StringComparison.OrdinalIgnoreCase) ||
                !Digital((string?)s.Attribute("Descriptor"))))
            { ++skipped; continue; }
            foreach (var source in sources)
                inputs.Add(new((string)source.Attribute("Descriptor")!, target));
        }
        if (unbound) warnings.Add("Empty outputs skipped. Disable individual buttons in the draft.");
        if (skipped > 0) warnings.Add($"Unsupported or conditional outputs skipped · {skipped}");
        var duplicates = inputs.GroupBy(i => i.Description, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (duplicates.Count > 0) warnings.Add("Inputs targeting several outputs skipped.");
        var usable = inputs.Where(i => !duplicates.Contains(i.Description)).ToImmutableArray();
        if (usable.Length > ControllerLayout.Buttons.Length) throw new InvalidDataException();
        return new(number, usable, warnings.ToImmutable());
    }

    private static bool Digital(string? descriptor)
    {
        if (descriptor is not { Length: > 0 and < 32 }) return false;
        var words = descriptor.Split(' ');
        return (words is ["Button", _] || words is ["POV", _, "Up" or "Down" or "Left" or "Right"]) &&
            words[1].Length is > 0 and <= 3 && words[1].All(char.IsAsciiDigit);
    }
}
