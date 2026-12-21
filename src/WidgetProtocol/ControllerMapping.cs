using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

[JsonConverter(typeof(JsonStringEnumConverter<ControllerMappingMode>))]
public enum ControllerMappingMode { Auto, Default, Desktop }

// Stable opaque handles allow reassigning a saved app without exposing its identity key.
public sealed record ControllerMappingAssignment(Guid Id, string AppName, Guid ProfileId, bool MatchesTarget);

// The widget can name an observed target only by its current ticket. It
// cannot provide an executable, foreground PID or native controller handle.
public sealed record ControllerMappingCommand(
    [property: JsonRequired] string Action,
    Guid Revision = default, Guid ProfileId = default,
    string? Name = null, IReadOnlyDictionary<ControllerButton, ControllerButton?>? Bindings = null,
    bool Automatic = true, Guid? TargetTicket = null, bool ClearAssociation = false,
    Guid? ReplaceAutomatic = null, DesktopControls? Controls = null, bool DesktopSession = false)
{
    public ControllerMappingMode? Mode { get; init; }
    public Guid? AssignmentId { get; init; }
    public int Page { get; init; }
}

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
    // Legacy wire members remain readable. The editor no longer issues overrides.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ManualForTarget { get; init; }
    public ControllerMappingMode Mode { get; init; }
    public bool PausedForXboxMode { get; init; }
    public bool OutputUnavailable { get; init; }
    public Guid DesktopId { get; init; }
    public IReadOnlyList<ControllerMappingAssignment> Assignments { get; init; } = [];
    public Guid? SavedProfileId { get; init; }
    // SelectedProfile is the resolved return layout. Only the host can confirm
    // a successful application for this revision and target. Empty means Default.
    public Guid? AppliedProfile { get; init; }
    public string? MigrationNotice { get; init; }

    // Detailed layouts include a record for every remapped button. Keep each
    // response below the broker's 4,096-value and 224 KiB limits, including
    // the built-in Desktop profile alongside a full library.
    public const int ProfilesPerPage = 33;
    public const int AssignmentsPerPage = 64;
    public const int PageCountLimit = 4;
    public bool HasMorePages { get; init; }
}
