using System.Collections.Immutable;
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

public sealed record ControllerProfile(Guid Id, string Name, ControllerLayout Layout,
    ControllerApplication? Application = null, bool Automatic = true)
{
    internal static bool ValidName(string? name, int limit) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= limit && name.Trim() == name && !name.Any(char.IsControl);
}

public sealed record ControllerProfiles(int SchemaVersion, Guid Revision, ImmutableArray<ControllerProfile> Items)
{
    public static ControllerProfiles Empty { get; } = new(1, Guid.Empty, []);
    public const int Limit = 128;

    public ControllerProfile? AutomaticFor(string? applicationKey) =>
        string.IsNullOrEmpty(applicationKey) ? null :
        Items.FirstOrDefault(item => item.Automatic && item.Application is { } app &&
            string.Equals(app.Key, applicationKey, StringComparison.OrdinalIgnoreCase));

    internal void Validate()
    {
        if (SchemaVersion != 1 || Items.IsDefault || Items.Length > Limit ||
            Revision == Guid.Empty && Items.Length != 0) throw Invalid();
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Default" };
        var apps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items)
        {
            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) ||
                !ControllerProfile.ValidName(item.Name, 64) || item.Layout is null ||
                item.Application is { Valid: false }) throw Invalid();
            if (!names.Add(item.Name)) throw new PlatformSettingsException("controller_name_conflict",
                "Choose a different profile name.");
            if (item.Automatic && item.Application is { } app && !apps.Add(app.Key))
                throw new PlatformSettingsException("controller_activation_conflict",
                    "Another profile already activates for this app.");
        }
    }

    internal static PlatformSettingsException Invalid() =>
        new("controller_profile_invalid", "The controller profiles could not be verified. Default controls are active.");
}
