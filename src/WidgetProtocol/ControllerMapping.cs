using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

// The widget can name an observed target only by its current ticket. It
// cannot provide an executable, foreground PID or native controller handle.
public sealed record ControllerMappingCommand(
    [property: JsonRequired] string Action,
    Guid Revision = default, Guid ProfileId = default,
    string? Name = null, IReadOnlyDictionary<ControllerButton, ControllerButton?>? Bindings = null,
    bool Automatic = true, Guid? TargetTicket = null, bool ClearAssociation = false,
    Guid? ReplaceAutomatic = null, DesktopControls? Controls = null, bool DesktopSession = false);

public sealed record ControllerMappingItem(
    Guid Id, string Name, IReadOnlyDictionary<ControllerButton, ControllerButton?> Bindings,
    bool Automatic, string? AppName, bool MatchesTarget, DesktopControls? Controls = null);

// A remap is one bounded, host-owned gesture. Source is supplied for a row edit.
// No output means the user asked for the ordinary picker. No button means cancel.
public sealed record ControllerButtonPrompt(bool Remap = false, ControllerButton? Source = null);
public sealed record ControllerButtonChoice(ControllerButton? Button, ControllerButton? Output = null,
    DesktopBinding? Desktop = null, bool Disable = false);

public sealed record ControllerMappingSnapshot(
    Guid Revision, IReadOnlyList<ControllerMappingItem> Profiles,
    bool Exclusive, Guid? TargetTicket, string? TargetName, Guid? SelectedProfile,
    bool DetectionFailed = false, bool PlayStation = false, bool Waiting = false, bool DualSenseOutput = false,
    Guid? DesktopSession = null)
{
    // DesktopSession is the existing all-apps session slot. A target override
    // can also explicitly select Default, so it cannot be inferred from the ID.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ManualForTarget { get; init; }
}
