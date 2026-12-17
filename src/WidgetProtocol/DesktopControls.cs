using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace WidgetRail.WidgetProtocol;

public enum StickAction { Controller, Pointer, Scroll }

[Flags]
public enum KeyModifiers { None = 0, Control = 1, Shift = 2, Alt = 4 }

// A single mouse button or a single key combination. No text, sequences or timings.
public readonly record struct DesktopBinding(byte Key, KeyModifiers Modifiers = KeyModifiers.None)
{
    [JsonIgnore] public bool Valid => (Modifiers & ~(KeyModifiers)7) == 0 &&
        (Key is 1 or 2 or 4 && Modifiers == KeyModifiers.None ||
         Key is 8 or 9 or 13 or 27 or 32 or >= 33 and <= 40 or 45 or 46 or
            >= 48 and <= 57 or >= 65 and <= 90 or >= 112 and <= 123);

    [JsonIgnore] public string Label =>
        (Modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl + " : "") +
        (Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift + " : "") +
        (Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt + " : "") +
        (Key switch
        {
            1 => "Left click", 2 => "Right click", 4 => "Middle click",
            8 => "Backspace", 9 => "Tab", 13 => "Enter", 27 => "Esc", 32 => "Space",
            33 => "Page up", 34 => "Page down", 35 => "End", 36 => "Home",
            37 => "Left", 38 => "Up", 39 => "Right", 40 => "Down", 45 => "Insert", 46 => "Delete",
            >= 112 and <= 123 => $"F{Key - 111}", _ => ((char)Key).ToString()
        });
}

public sealed record DesktopControls(ImmutableDictionary<ControllerButton, DesktopBinding> Buttons,
    StickAction Left = StickAction.Controller, StickAction Right = StickAction.Controller)
{
    public static DesktopControls Empty { get; } = new(ImmutableDictionary<ControllerButton, DesktopBinding>.Empty);
    [JsonIgnore] public bool Active => Buttons.Count != 0 || Left != StickAction.Controller || Right != StickAction.Controller;

    public bool Matches(IReadOnlyDictionary<ControllerButton, ControllerButton?> bindings) =>
        Enum.IsDefined(Left) && Enum.IsDefined(Right) && Buttons is { Count: <= 14 } &&
        Buttons.All(p => p.Value.Valid && (ControllerLayout.IsTrigger(p.Key) ||
            ControllerLayout.Buttons.Contains(p.Key) && bindings.TryGetValue(p.Key, out var mapped) && mapped is null));
}
