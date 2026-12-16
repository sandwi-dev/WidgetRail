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

    public static ControllerLayout Default { get; } = new(Buttons.ToImmutableDictionary(b => b, b => (ControllerButton?)b));

    // Explicit null means disabled. Missing, ambiguous and reserved entries
    // are invalid, including in stored layouts from other versions.
    [JsonConstructor]
    public ControllerLayout(ImmutableDictionary<ControllerButton, ControllerButton?> bindings)
    {
        if (bindings is null || bindings.Count != Buttons.Length ||
            Buttons.Any(b => !bindings.TryGetValue(b, out var value) ||
                value is { } target && !Buttons.Contains(target)))
            throw new System.Text.Json.JsonException("Invalid controller layout.");
        Bindings = bindings;
    }

    public ImmutableDictionary<ControllerButton, ControllerButton?> Bindings { get; }

    public ControllerLayout Assign(ControllerButton source, ControllerButton? output, bool swap = false)
    {
        if (!Bindings.TryGetValue(source, out var old) || output is { } value && !Buttons.Contains(value))
            throw new ArgumentException("Choose an editable button.");
        if (output == old) return this;
        var result = Bindings;
        if (swap)
        {
            var owners = SourcesFor(output ?? throw new ArgumentException("A disabled button cannot be swapped."));
            if (owners.Length != 1) throw new InvalidOperationException("Select one button to swap.");
            result = result.SetItem(owners[0], old);
        }
        return new(result.SetItem(source, output));
    }

    public ImmutableArray<ControllerButton> SourcesFor(ControllerButton target) =>
        [.. Buttons.Where(source => Bindings[source] == target)];

    public ImmutableArray<ControllerButton> MissingOutputs() =>
        [.. Buttons.Where(target => !Bindings.ContainsValue(target))];

    public ImmutableArray<ControllerButton> ChangesFrom(ControllerLayout previous) =>
        [.. Buttons.Where(source => Bindings[source] != previous.Bindings[source])];
}
