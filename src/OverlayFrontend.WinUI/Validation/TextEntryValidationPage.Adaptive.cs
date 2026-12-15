using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetProtocol;
using Windows.System;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class TextEntryValidationPage
{
    private async Task VerifyAdaptiveEditorAsync()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.Window!);
        async Task WaitFor(Func<bool> condition, string step)
        {
            for (var attempt = 0; attempt < 120; attempt++)
            {
                if (condition()) return;
                await Task.Delay(25);
            }
            throw new InvalidOperationException($"Adaptive editor timeout at {step}, focus={FocusedId}, {failure}");
        }
        void ToggleKeyboard()
        {
            // Floating popups have their own HWND. Use the real accessible
            // button command here and cover screen coordinates externally.
            var toggle = (Button)FindDialog("Widget.TextEntry.ToggleKeyboard")!;
            ((IInvokeProvider)new ButtonAutomationPeer(toggle).GetPattern(PatternInterface.Invoke)).Invoke();
        }
        async Task<WidgetTextEntryDialog> OpenDesktop(bool mouse = true)
        {
            var field = (Button)Find(presenter, "Widget.entry")!;
            if (mouse) await NativeContextProbeInput.ClickWindowElementAsync(hwnd, field);
            else
            {
                field.Focus(FocusState.Keyboard);
                NativeContextProbeInput.PressKey(VirtualKey.Enter);
            }
            await WaitFor(() => EditorOrNull() is not null && FocusedId == "Widget.TextEntry.Editor", "native open");
            await Task.Delay(160);
            var current = presenter.ControllerTextEntry!;
            Check(current.IsCompact && current.EditorForValidation.FocusState != FocusState.Unfocused &&
                current.ActualHeight < 260 && current.ActualHeight > 60, (mouse ? "Mouse" : "Keyboard") + " opens a compact editor with native focus");
            return current;
        }
        var dialog = await OpenDesktop();
        await CapturePopupAsync(dialog, "text-entry-compact");
        var opener = (Button)Find(presenter, "Widget.entry")!;
        var bounds = opener.TransformToVisual(XamlRoot.Content).TransformBounds(new(0, 0, opener.ActualWidth, opener.ActualHeight));
        Check(dialog.SuggestionPositionForValidation.Top >= bounds.Bottom - 1 ||
            dialog.SuggestionPositionForValidation.Top + dialog.ActualHeight <= bounds.Top + 1,
            "Desktop popup sits next to the initiating field");
        var editor = (TextBox)Editor();
        editor.Select(1, 1);
        dialog.SampleHeldButtons(0, 0, 0);
        dialog.MoveFocus(FocusNavigationDirection.None);
        await presenter.HandleControllerButtonAsync(ControllerButton.X, ControllerEventPhase.Released);
        Check(dialog.IsCompact && editor.SelectionLength == 1, "Neutral input and releases leave the desktop selection alone");
        await presenter.HandleControllerButtonAsync(ControllerButton.A);
        dialog.SampleHeldButtons(0x1000, 0x1000, 100);
        dialog.SampleHeldButtons(0x1000, 0, 600);
        dialog.SampleHeldButtons(0, 0, 700);
        await WaitFor(() => dialog.InitialFocusForValidation, "controller takeover");
        Check(!dialog.IsCompact && ReferenceEquals(editor, Editor()) && editor.Text == "ab" &&
            editor.SelectionStart == 1 && editor.SelectionLength == 1, "First gamepad press and hold expand in place without typing or losing the selection");
        await presenter.HandleControllerButtonAsync(ControllerButton.A);
        Check(editor.Text == "aq", "Next controller press replaces just the selected text");
        NativeContextProbeInput.PressKey(VirtualKey.Number3);
        await WaitFor(() => dialog.IsCompact && FocusedId == "Widget.TextEntry.Editor", "physical typing from Q");
        Check(editor.Text == "aq3", "First physical character is inserted exactly once");
        NativeContextProbeInput.PressKey(VirtualKey.Number4);
        await WaitFor(() => editor.Text == "aq34", "continued native typing");
        NativeContextProbeInput.PressKey(VirtualKey.Enter);
        await Closed();
        Check(actions.Count == 1 && actions[0].Action.CommittedText == "aq34", "Physical Enter commits the shared draft once");
        actions.Clear();

        dialog = await OpenDesktop(mouse: false);
        editor = (TextBox)Editor();
        editor.Select(1, 0);
        dialog.SetCompositionForValidation(true);
        await presenter.HandleControllerButtonAsync(ControllerButton.Y);
        Check(dialog.IsCompact && editor.Text == "ab", "Controller takeover waits for native composition");
        dialog.SetCompositionForValidation(false);
        presenter.MoveFocus(FocusNavigationDirection.Down);
        await WaitFor(() => dialog.InitialFocusForValidation, "stick takeover");
        Check(editor.SelectionStart == 1 && actions.Count == 0, "First navigation expands without moving the caret");
        await Task.Delay(220);
        ToggleKeyboard();
        await WaitFor(() => dialog.IsCompact, "mouse collapse");
        await Task.Delay(180);
        ToggleKeyboard();
        await WaitFor(() => !dialog.IsCompact && dialog.InitialFocusForValidation, "mouse expand");
        Check(ReferenceEquals(Editor(), editor) && editor.Text == "ab", "Keyboard toggle retains the same editor and draft");
        await presenter.HandleControllerButtonAsync(ControllerButton.B);
        await Closed();

        dialog = await OpenDesktop();
        var requests = 0;
        dialog.EnableSuggestions(new ViewNode { Id = "entry", Kind = ViewNodeKind.TextEntry,
            TextEntrySuggestions = new("fixture"), TextEntryMaximumLength = maximumLength }, (_, _) =>
        {
            requests++;
            return Task.FromResult(new TextSuggestionResult((TextSuggestion[])[new("item", "ABC", "abc")]));
        });
        await WaitForSuggestions();
        var queryCount = requests;
        NativeContextProbeInput.PressKey(VirtualKey.Up);
        await WaitFor(() => dialog.SuggestionsFocused, "desktop suggestions");
        NativeContextProbeInput.PressKey(VirtualKey.Enter);
        await WaitFor(() => dialog.TakeValue() == "abc" && FocusedId == "Widget.TextEntry.Editor", "accept suggestion");
        Check(dialog.IsCompact && actions.Count == 0, "Desktop suggestion selection returns to the editor without committing");
        await presenter.HandleControllerButtonAsync(ControllerButton.Y);
        Check(!dialog.IsCompact && dialog.TakeValue() == "abc" && requests == queryCount, "First Clear reveals keys without clearing or querying again");
        await presenter.HandleControllerButtonAsync(ControllerButton.B);
        await Closed();
        sensitive = true; value = ""; Apply();
        dialog = await OpenDesktop();
        var password = (PasswordBox)Editor();
        NativeContextProbeInput.PressKey(VirtualKey.Number1);
        await WaitFor(() => password.Password.Length == 1, "protected typing");
        await presenter.HandleControllerButtonAsync(ControllerButton.X);
        Check(!dialog.IsCompact && password.Password.Length == 1 && !dialog.PasswordVisible, "First Delete preserves protected input and masking");
        await presenter.HandleControllerButtonAsync(ControllerButton.RightStick);
        Check(dialog.PasswordVisible, "Explicit controller reveal remains available");
        NativeContextProbeInput.PressKey(VirtualKey.Number2);
        await WaitFor(() => dialog.IsCompact && !dialog.PasswordVisible, "protected handoff");
        Check(password.Password.Length == 2 && password.PasswordRevealMode == PasswordRevealMode.Hidden,
            "Returning to desktop masks the password and preserves both keystrokes");
        NativeContextProbeInput.PressKey(VirtualKey.Escape);
        await Closed();
        Check(password.Password.Length == 0 && actions.Count == 0, "Escape clears the protected draft without submitting");
        sensitive = false; value = "ab"; Apply();
        await Task.Delay(140);
        var priorWidth = presenter.Width;
        presenter.Width = 300;
        await Task.Delay(150);
        dialog = await OpenDesktop();
        var owner = presenter.TransformToVisual(XamlRoot.Content).TransformBounds(new(0, 0, presenter.ActualWidth, presenter.ActualHeight));
        Check(dialog.ActualWidth > owner.Width && Math.Abs(dialog.SuggestionPositionForValidation.Top +
            dialog.ActualHeight / 2 - owner.Y - owner.Height / 2) < 3, "Narrow host centers the same editor without squeezing it");
        presenter.SetPresentationInputEnabled(false);
        await Closed();
        Check(actions.Count == 0, "A compact editor cannot submit after input revocation");
        presenter.Width = priorWidth;
        presenter.SetPresentationInputEnabled(true);
        await Task.Delay(150);
    }
}
