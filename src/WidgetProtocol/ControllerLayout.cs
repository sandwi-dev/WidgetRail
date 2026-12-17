using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

// Physical order in the editor. Both supported readers normalize to these
// positions. Never infer a button from its label, theme glyph or enum ordinal.
public sealed record ControllerLayout
{
    public static ImmutableArray<ControllerButton> Buttons { get; } =
    [
        ControllerButton.A, ControllerButton.B, ControllerButton.X, ControllerButton.Y,
        ControllerButton.LeftBumper, ControllerButton.RightBumper,
        ControllerButton.LeftStick, ControllerButton.RightStick,
        ControllerButton.DPadUp, ControllerButton.DPadDown, ControllerButton.DPadLeft, ControllerButton.DPadRight
    ];

    public static ImmutableArray<ControllerButton> Inputs { get; } =
        [.. Buttons, ControllerButton.LeftTrigger, ControllerButton.RightTrigger];

    public static bool IsTrigger(ControllerButton button) => button is ControllerButton.LeftTrigger or ControllerButton.RightTrigger;

    public static ControllerLayout Default { get; } = new(Buttons.ToImmutableDictionary(b => b, b => (ControllerButton?)b));

    public static ControllerLayout Desktop { get; } = new(Buttons.ToImmutableDictionary(b => b, _ => (ControllerButton?)null),
        new(new Dictionary<ControllerButton, DesktopBinding>
        {
            [ControllerButton.A] = new(1), [ControllerButton.B] = new(2),
            [ControllerButton.X] = new(13), [ControllerButton.Y] = new(27),
            [ControllerButton.LeftBumper] = new(37, KeyModifiers.Alt),
            [ControllerButton.RightBumper] = new(39, KeyModifiers.Alt),
            [ControllerButton.DPadUp] = new(38), [ControllerButton.DPadDown] = new(40),
            [ControllerButton.DPadLeft] = new(37), [ControllerButton.DPadRight] = new(39),
            [ControllerButton.LeftStick] = new(4), [ControllerButton.RightStick] = new(32)
        }.ToImmutableDictionary(), StickAction.Pointer, StickAction.Scroll));

    // Explicit null means disabled. Missing, ambiguous and reserved entries
    // are invalid, including in stored layouts from other versions.
    [JsonConstructor]
    public ControllerLayout(ImmutableDictionary<ControllerButton, ControllerButton?> bindings, DesktopControls? controls = null)
    {
        Controls = controls ?? DesktopControls.Empty;
        if (bindings is null || !Controls.Matches(bindings) || bindings.Count != Buttons.Length ||
            Buttons.Any(b => !bindings.TryGetValue(b, out var value) ||
                value is { } target && !Buttons.Contains(target)))
            throw new System.Text.Json.JsonException("Invalid controller layout.");
        Bindings = bindings;
    }

    public ImmutableDictionary<ControllerButton, ControllerButton?> Bindings { get; }

    public DesktopControls Controls { get; }

    public ControllerButton? ControllerOutput(ControllerButton source) =>
        IsTrigger(source) ? Controls.Buttons.ContainsKey(source) ? null : source : Bindings[source];

    public ControllerLayout Reset(ControllerButton source) => IsTrigger(source)
        ? new(Bindings, Controls with { Buttons = Controls.Buttons.Remove(source) })
        : Assign(source, source);

    public ControllerLayout AssignDesktop(ControllerButton source, DesktopBinding binding) =>
        new(IsTrigger(source) ? Bindings : Bindings.SetItem(source, null),
            Controls with { Buttons = Controls.Buttons.SetItem(source, binding) });

    public ControllerLayout Assign(ControllerButton source, ControllerButton? output, bool swap = false)
    {
        if (!Bindings.TryGetValue(source, out var old) || output is { } value && !Buttons.Contains(value))
            throw new ArgumentException("Choose an editable button.");
        var desktop = Controls.Buttons.Remove(source);
        if (output == old && desktop == Controls.Buttons) return this;
        var result = Bindings;
        if (swap)
        {
            var owners = SourcesFor(output ?? throw new ArgumentException("A disabled button cannot be swapped."));
            if (owners.Length != 1) throw new InvalidOperationException("Select one button to swap.");
            result = result.SetItem(owners[0], old);
            if (Controls.Buttons.TryGetValue(source, out var binding))
                desktop = desktop.SetItem(owners[0], binding);
        }
        return new(result.SetItem(source, output), Controls with { Buttons = desktop });
    }

    public ImmutableArray<ControllerButton> SourcesFor(ControllerButton target) =>
        [.. Buttons.Where(source => Bindings[source] == target)];

    public ImmutableArray<ControllerButton> MissingOutputs() =>
        [.. Buttons.Where(target => !Bindings.ContainsValue(target))];

    public ImmutableArray<ControllerButton> ChangesFrom(ControllerLayout previous) =>
        [.. Inputs.Where(source => ControllerOutput(source) != previous.ControllerOutput(source) ||
            Controls.Buttons.GetValueOrDefault(source) != previous.Controls.Buttons.GetValueOrDefault(source))];
}
