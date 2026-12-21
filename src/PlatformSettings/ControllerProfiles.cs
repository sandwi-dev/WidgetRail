using System.Collections.Immutable;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformSettings;

public static class ControllerLayoutCompiler
{
    public static ushort Mask(ControllerButton button) => (ushort)(1 << Bit(button));

    private static int Bit(ControllerButton button) => button switch
    {
        ControllerButton.A => 12, ControllerButton.B => 13,
        ControllerButton.X => 14, ControllerButton.Y => 15,
        ControllerButton.LeftBumper => 8, ControllerButton.RightBumper => 9,
        ControllerButton.LeftStick => 6, ControllerButton.RightStick => 7,
        ControllerButton.DPadUp => 0, ControllerButton.DPadDown => 1,
        ControllerButton.DPadLeft => 2, ControllerButton.DPadRight => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(button))
    };

    // Compile once on selection. Reserved View/Menu/system bits remain pass-through.
    public static ushort[] Compile(this ControllerLayout layout)
    {
        var triggers = layout.Controls.Buttons.Keys.Any(ControllerLayout.IsTrigger);
        var result = new ushort[triggers ? 36 : layout.Controls.Active ? 34 : 16];
        for (var bit = 0; bit < 16; bit++) result[bit] = (ushort)(1 << bit);
        foreach (var (source, output) in layout.Bindings)
            result[Bit(source)] = output is { } target ? (ushort)(1 << Bit(target)) : (ushort)0;
        if (layout.Controls.Active)
        {
            // Extended map = 16 controller masks, 16 VK/modifier pairs and two stick routes.
            foreach (var (source, binding) in layout.Controls.Buttons)
            {
                var index = source switch
                {
                    ControllerButton.LeftTrigger => 34, ControllerButton.RightTrigger => 35,
                    _ => 16 + Bit(source)
                };
                result[index] = (ushort)(binding.Key | ((int)binding.Modifiers << 8));
            }
            result[32] = (ushort)layout.Controls.Left;
            result[33] = (ushort)layout.Controls.Right;
        }
        return result;
    }
}

public sealed record ControllerApplication(string Key, string Name)
{
    internal bool Valid => Key is { Length: 64 } && Key.All(Uri.IsHexDigit) &&
        Key.Any(c => c != '0') && ControllerProfile.ValidName(Name, 160);
}

public sealed record ControllerProfile(Guid Id, string Name, ControllerLayout Layout)
{
    internal static bool ValidName(string? name, int limit) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= limit && name.Trim() == name && !name.Any(char.IsControl);
}

public sealed record ControllerAssignment(Guid Id, ControllerApplication Application, Guid ProfileId);

public sealed record ControllerProfiles(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] Guid Revision,
    [property: JsonRequired] ImmutableArray<ControllerProfile> Items,
    [property: JsonRequired] ControllerProfile Desktop,
    [property: JsonRequired] ControllerMappingMode Mode,
    [property: JsonRequired] ImmutableArray<ControllerAssignment> Assignments,
    Guid? LegacyDesktopId = null)
{
    public const int Limit = 128;
    public const int AssignmentLimit = 256;
    public static ControllerProfiles Empty { get; } = new(2, Guid.Empty, [], CreateDesktop([]), ControllerMappingMode.Auto, []);
    [JsonIgnore] public string? MigrationNotice { get; init; }

    internal static ControllerProfile CreateDesktop(ImmutableArray<ControllerProfile> items)
    {
        // The built-in has a deterministic identity even before the first write.
        // Never take over an existing user's ID, even in a hand-authored v1 file.
        for (var n = 1; n <= Limit + 1; n++)
        {
            var id = new Guid(n, 0x44, 0x45, 0x53, 0x4b, 0x54, 0x4f, 0x50, 0, 0, 1);
            if (!items.Any(item => item.Id == id)) return new(id, "Desktop", ControllerLayout.Desktop);
        }
        throw Invalid();
    }

    public ControllerProfile? Find(Guid id) => Desktop.Id == id ? Desktop : Items.FirstOrDefault(item => item.Id == id);

    public string? DisplayName(ControllerProfile? profile) => profile is not null && profile.Id == LegacyDesktopId
        ? profile.Name + " (custom)" : profile?.Name;

    public ControllerAssignment? AssignmentFor(string? key) => key is null ? null :
        Assignments.FirstOrDefault(row => row.Application.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    // A null profile is the original controller map, never a guess based on the app title.
    public ControllerProfile? Resolve(string? applicationKey) => Mode switch
    {
        ControllerMappingMode.Desktop => Desktop,
        ControllerMappingMode.Auto when AssignmentFor(applicationKey) is { } assignment => Find(assignment.ProfileId),
        _ => null,
    };

    internal void Validate()
    {
        if (SchemaVersion != 2 || Items.IsDefault || Items.Length > Limit || !Enum.IsDefined(Mode) ||
            Assignments.IsDefault || Assignments.Length > AssignmentLimit || Desktop is null ||
            Desktop.Name != "Desktop" || Desktop.Id == Guid.Empty || Desktop.Layout is null ||
            Revision == Guid.Empty && (Items.Length != 0 || Assignments.Length != 0 || Mode != ControllerMappingMode.Auto))
            throw Invalid();
        var ids = new HashSet<Guid> { Desktop.Id };
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Default" };
        foreach (var item in Items)
        {
            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) ||
                !ControllerProfile.ValidName(item.Name, 64) || item.Layout is null) throw Invalid();
            if (!names.Add(item.Name) || item.Name.Equals("Desktop", StringComparison.OrdinalIgnoreCase) && item.Id != LegacyDesktopId)
                throw new PlatformSettingsException("controller_name_conflict", "Choose a different profile name.");
        }
        if (LegacyDesktopId is { } legacy && !Items.Any(p => p.Id == legacy &&
            p.Name.Equals("Desktop", StringComparison.OrdinalIgnoreCase))) throw Invalid();
        var apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var handles = new HashSet<Guid>();
        foreach (var assignment in Assignments)
            if (assignment is null || assignment.Id == Guid.Empty || !handles.Add(assignment.Id) ||
                assignment.Application is not { Valid: true } app || !apps.Add(app.Key) ||
                !ids.Contains(assignment.ProfileId)) throw Invalid();
    }

    internal static PlatformSettingsException Invalid() =>
        new("controller_profile_invalid", "The controller profiles could not be verified.");
}
