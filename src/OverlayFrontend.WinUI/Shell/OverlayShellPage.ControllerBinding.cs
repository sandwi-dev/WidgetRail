using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.Internal;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using Modifiers = WidgetRail.WidgetProtocol.KeyModifiers;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private async Task<ControllerButtonChoice?> PickControllerBindingAsync(ControllerButtonPrompt prompt,
        Func<bool> current, CancellationToken token)
    {
        var sony = WidgetControllerPrompts.PlayStation;
        var source = prompt.Source;
        ControllerButton? candidate = null;
        ControllerButtonChoice? result = null;
        var screen = source.HasValue ? "output" : "source";
        var chord = false;
        // Selecting a row is navigation. Only the explicit record commands
        // own D-pad, A and B as candidate buttons.
        var listening = !source.HasValue;
        var sawController = false;
        var modifiers = Modifiers.None;
        string Name(ControllerButton key) => WidgetGlyphs.AccessibleName(ControllerGuideModel.Prompt(key), sony);
        string Title() => source is { } from ? "Remap " + Name(from) : prompt.Remap ? "Choose input" : "Test a button";
        string Hint() => listening
            ? (source.HasValue ? "Press and release the output button" : "Press and release a controller button") +
              (sony ? "   ·   Options cancels" : "   ·   Menu cancels")
            : screen == "mouse" ? "Choose a mouse button. Hold the mapped control to drag."
            : screen == "keys" ? "Choose modifiers, then a key" : screen == "output" ? "Choose an output" : "Choose a button";

        HostDialogChoice[] Rows()
        {
            if (listening) return [new("browse", "Browse instead", Value: sony ? "Create" : "View")];
            if (screen == "output" && source is { } trigger && ControllerLayout.IsTrigger(trigger)) return [
                new("mouse", "Mouse", Value: "Click or drag"),
                new("keys", "Keyboard", Value: "Key or shortcut"),
                new("disable", "Restore analog trigger")];
            if (screen == "output") return [
                new("pad", "Controller", Value: "Button"),
                new("mouse", "Mouse", Value: "Click or drag"),
                new("keys", "Keyboard", Value: "Key or shortcut"),
                new("disable", "Disable button")];
            if (screen == "mouse") return [new("key.1", "Left click"), new("key.2", "Right click"), new("key.4", "Middle click")];
            if (screen == "keys")
            {
                string Flag(Modifiers flag) => modifiers.HasFlag(flag) ? "On" : "Off";
                return [new("ctrl", "Ctrl", Value: Flag(Modifiers.Control)), new("shift", "Shift", Value: Flag(Modifiers.Shift)),
                    new("alt", "Alt", Value: Flag(Modifiers.Alt)),
                    new("common", "Navigation and editing"), new("letters", "Letters"), new("numbers", "Numbers and function keys")];
            }
            if (screen is "common" or "letters" or "numbers")
                return Enumerable.Range(8, 116).Where(k => screen == "common" ? k < 48 :
                    screen == "letters" ? k is >= 65 and <= 90 : k is >= 48 and <= 57 or >= 112)
                    .Select(k => new DesktopBinding((byte)k, modifiers)).Where(binding => binding.Valid)
                    .Select(binding => new HostDialogChoice("key." + binding.Key, binding.Label)).ToArray();
            var buttons = (screen == "source" ? ControllerLayout.Inputs : ControllerLayout.Buttons).Select(key => new HostDialogChoice("pad." + key, Name(key)));
            return screen == "pad" ? [new("record", "Record a button press"), .. buttons] : [.. buttons];
        }
        try
        {
            await ShowHostChoiceAsync(Title(), Hint(), prompt.Remap ? Rows() : [], token, configure: dialog =>
            {
                void Finish(ControllerButtonChoice? value)
                {
                    result = value;
                    dialog.Hide();
                }
                void Show(string next, string? focus = null)
                {
                    screen = next;
                    dialog.ChangePreferencePage(Title(), Hint(), Rows(), new(focus,
                        screen is "source" or "output" ? "Cancel" : "Back", ListHeight: 312));
                }
                void Pick(ControllerButton key)
                {
                    if (!prompt.Remap) Finish(new(key));
                    else if (source.HasValue) Finish(new(source, key));
                    else
                    {
                        source = key;
                        if (ControllerLayout.IsTrigger(key)) listening = false;
                        Show("output");
                    }
                }
                dialog.CloseButtonText = "Cancel";
                if (prompt.Remap)
                {
                    dialog.ConfigurePreferenceList(closeLabel: "Cancel");
                    dialog.SetListHeight(312);
                    dialog.SetChoiceContent(entry =>
                    {
                        var glyph = entry.Id switch
                        {
                            "record" => "\uE7C8", "browse" => "\uE8FD",
                            "pad" => "\uE7FC", "mouse" => "\uE962", "keys" => "\uE765", "disable" => "\uE711",
                            "ctrl" or "shift" or "alt" => entry.Value == "On" ? "\uE73E" : "\uE739",
                            _ => "\uE974"
                        };
                        var row = new Grid { ColumnSpacing = 12, MinHeight = 42, Padding = new Thickness(4, 0, 4, 0) };
                        row.ColumnDefinitions.Add(new() { Width = new GridLength(24) });
                        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18 });
                        var label = new TextBlock { Text = entry.Label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                        Grid.SetColumn(label, 1);
                        row.Children.Add(label);
                        if (entry.Value is { } value)
                        {
                            var detail = new TextBlock { Text = value, Opacity = .74, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
                            Grid.SetColumn(detail, 2);
                            row.Children.Add(detail);
                        }
                        return row;
                    });
                    dialog.EnablePreferencePages(id =>
                    {
                        listening = false;
                        candidate = null;
                        if (id is null)
                        {
                            if (screen is "source" or "output") Finish(null);
                            else Show(screen is "letters" or "numbers" or "common" ? "keys" : "output", screen);
                        }
                        else if (id == "record") { listening = true; chord = false; Show("output"); }
                        else if (id == "browse") Show(screen);
                        else if (id == "disable") Finish(new(source, Disable: true));
                        else if (id.StartsWith("pad.", StringComparison.Ordinal)) Pick(Enum.Parse<ControllerButton>(id[4..]));
                        else if (id.StartsWith("key.", StringComparison.Ordinal) && byte.TryParse(id[4..], out var key))
                            Finish(new(source, Desktop: new DesktopBinding(key, screen == "mouse" ? Modifiers.None : modifiers)));
                        else if (id is "ctrl" or "alt" or "shift")
                        {
                            modifiers ^= id == "ctrl" ? Modifiers.Control : id == "shift" ? Modifiers.Shift : Modifiers.Alt;
                            Show("keys", id);
                        }
                        else Show(id);
                    });
                }
                identifyButton = frame =>
                {
                    if (!ReferenceEquals(dialog, hostChoiceDialog)) return false;
                    if (!current() || !foreground || frame.Connected == 0 && sawController)
                    {
                        Finish(null);
                        return true;
                    }
                    if (frame.Connected == 0) return true;
                    sawController = true;
                    if (!listening) return false;
                    shellGestures.CaptureFrame(frame);
                    if (result is not null) return true;
                    if ((frame.PressedButtons & 0x10) != 0) { Finish(null); return true; }
                    if ((frame.PressedButtons & 0x20) != 0)
                    {
                        if (prompt.Remap && frame.State.Buttons == 0x20)
                        {
                            listening = false;
                            candidate = null;
                            Show(screen);
                        }
                        else Finish(null);
                        return true;
                    }
                    var left = frame.State.LeftTrigger >= 30;
                    var right = frame.State.RightTrigger >= 30;
                    var neutral = frame.State.Buttons == 0 && frame.State.LeftTrigger <= 24 && frame.State.RightTrigger <= 24;
                    if (System.Numerics.BitOperations.PopCount((uint)frame.State.Buttons) + (left ? 1 : 0) + (right ? 1 : 0) > 1 ||
                        candidate.HasValue && (frame.PressedButtons != 0 ||
                            left && candidate != ControllerButton.LeftTrigger || right && candidate != ControllerButton.RightTrigger))
                        chord = true;
                    if (chord)
                    {
                        candidate = null;
                        if (neutral) chord = false;
                        return true;
                    }
                    if (candidate is null && frame.PressedButtons == frame.State.Buttons && frame.PressedButtons != 0)
                        foreach (var key in ControllerLayout.Buttons)
                            if (ControllerLayoutCompiler.Mask(key) == frame.PressedButtons) candidate = key;
                    if (!source.HasValue && candidate is null)
                    {
                        if (left && frame.LeftTriggerPressed != 0) candidate = ControllerButton.LeftTrigger;
                        if (right && frame.RightTriggerPressed != 0) candidate = ControllerButton.RightTrigger;
                    }
                    if (candidate is { } pressed && neutral)
                    {
                        candidate = null;
                        Pick(pressed);
                        // A page change resets admission. This is the release report
                        // itself, so a reader that emits only changes need not
                        // deliver a second idle report before the output press.
                        if (result is null) dialog.ControllerAdmission.Observe(frame, current() && foreground);
                    }
                    return true;
                };
            });
        }
        finally { identifyButton = null; }
        return result;
    }
}
