using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetTextEntryDialog
{
    // Native clicks include mouse, keyboard and UI Automation. Controller
    // commands enter directly. A touch press belongs only to this button.
    internal static void BindOpener(Button button, Action<bool> open)
    {
        bool touch = false;
        button.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) =>
            touch = args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch), true);
        button.PointerCanceled += (_, _) => touch = false;
        button.PreviewKeyDown += (_, _) => touch = false;
        button.Click += (_, _) =>
        {
            var compact = !touch;
            touch = false;
            open(compact);
        };
    }

    private readonly Button keyboardToggle = new() { Content = new FontIcon { Glyph = "\uE765" } };
    private readonly Button cancelEdit = new() { Content = "Cancel" };
    private readonly Button acceptEdit = new();
    private readonly Grid desktopActions = new();
    private Control NativeEditor => (Control?)text ?? password!;
    private Control InitialTarget => IsCompact ? NativeEditor : DefaultKey;
    private Control EditReturnTarget => IsCompact ? NativeEditor : rememberedKey ?? DefaultKey;
    internal bool IsCompact { get; private set; }
    private bool waitForControllerRelease;
    private Storyboard? reveal;

    private void InitializeAdaptiveEditor(bool compact)
    {
        // A live webpage owns its text and IME. Its controller keyboard is a
        // read-only mirror and must never turn into a second editable field.
        if (IsLive) return;
        editorHost.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        editorHost.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(keyboardToggle, 1);
        keyboardToggle.VerticalAlignment = VerticalAlignment.Top;
        keyboardToggle.Click += (_, _) => SwitchEditor(!IsCompact);
        AutomationProperties.SetAutomationId(keyboardToggle, "Widget.TextEntry.ToggleKeyboard");
        editorHost.Children.Add(keyboardToggle);
        desktopActions.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        desktopActions.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        acceptEdit.Content = CommitLabel;
        acceptEdit.HorizontalAlignment = cancelEdit.HorizontalAlignment = HorizontalAlignment.Stretch;
        acceptEdit.Style = Application.Current.Resources["AccentButtonStyle"] as Style;
        AutomationProperties.SetAutomationId(cancelEdit, "Widget.TextEntry.DesktopCancel");
        AutomationProperties.SetAutomationId(acceptEdit, "Widget.TextEntry.DesktopCommit");
        cancelEdit.Click += (_, _) => Complete(false);
        acceptEdit.Click += (_, _) => Complete(true);
        Grid.SetColumn(acceptEdit, 1);
        desktopActions.Children.Add(cancelEdit);
        desktopActions.Children.Add(acceptEdit);
        body.Children.Add(desktopActions);
        ApplyEditorMode(compact);
    }

    private void ApplyEditorMode(bool compact)
    {
        IsCompact = compact;
        keys.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        desktopActions.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        var label = compact ? "Show on-screen keyboard" : "Hide on-screen keyboard";
        AutomationProperties.SetName(keyboardToggle, label);
        NativePopupTheme.SetToolTip(keyboardToggle, label);
        if (suggestionRegion is not null)
            suggestionRegion.ColumnDefinitions[0].Width = new(compact ? 0 : 40 * interfaceScale);
        RefreshSuggestionPrompt();
    }

    private void SwitchEditor(bool compact)
    {
        if (completed || IsLive || compact == IsCompact || textCompositionActive) return;
        keyboardInputStarted = true;
        needsInitialFocus = false;
        ResetRepeat();
        if (PasswordVisible) TogglePassword();
        reveal?.Stop();
        reveal = null;
        ApplyEditorMode(compact);
        ArrangeKeyboard();
        // Keep the native editor and its selection, even when keyboard focus
        // temporarily moves to a key. PasswordBox intentionally has no selection API.
        var start = text?.SelectionStart ?? 0;
        var length = text?.SelectionLength ?? 0;
        InitialTarget.Focus(compact ? FocusState.Programmatic : FocusState.Keyboard);
        if (text is not null) text.Select(start, length);
        if (!compact)
        {
            var duration = NativeComputedStyleAdapter.DialogResizeDuration;
            if (duration > TimeSpan.Zero)
            {
                var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration };
                Storyboard.SetTarget(fade, keys);
                Storyboard.SetTargetProperty(fade, "Opacity");
                reveal = new Storyboard();
                reveal.Children.Add(fade);
                reveal.Begin();
            }
        }
        RefreshCaret();
        GuideChanged?.Invoke();
    }

    private bool ExpandForController()
    {
        if (!IsCompact) return false;
        if (!textCompositionActive) SwitchEditor(false);
        return true;
    }

    private bool DesktopActionFocused => XamlRoot is not null &&
        FocusManager.GetFocusedElement(XamlRoot) is Button button &&
        (button == keyboardToggle || button == acceptEdit || button == cancelEdit);
}
