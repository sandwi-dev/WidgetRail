using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetTextEntryDialog
{
    private readonly bool gameKeyboard;
    private Button? gameKey;
    private Button? SelectedKey => gameKeyboard ? gameKey : FocusManager.GetFocusedElement(XamlRoot) as Button;

    // A non-activating island has no keyboard focus. Reuse the same key
    // commands and XY layout with a local controller selection.
    internal Grid TakeGameKeys(TextBlock status, string appName)
    {
        if (!gameKeyboard || !body.Children.Remove(keys)) throw new InvalidOperationException();
        gameStatus = status;
        gameApp = appName;
        // Reserve a single header row. Empty suggestions give the complete
        // line back to the status without moving any character keys.
        foreach (var key in commands.Keys) Grid.SetRow(key, Grid.GetRow(key) + 1);
        keys.RowDefinitions.Insert(0, new());
        status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumnSpan(status, 20);
        keys.Children.Add(status);
        if (System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en")
        {
            for (var i = 0; i < 3; i++)
            {
                var index = i;
                var button = AddKey("", "Word." + i, 0, 5 + i * 5, 5, () => AcceptGameWord(index));
                button.Visibility = Visibility.Collapsed;
                gameWords.Add(button);
            }
            _ = LoadGameWordsAsync();
        }
        SelectGameKey(DefaultKey);
        return keys;
    }

    private readonly List<Button> gameWords = [];
    private GameWordPrefix? gamePrefix;
    private WordCompletion? gameDictionary;
    private Button? gameReturn;
    private KeyboardEdit? gameCompletionEdit;
    private TextBlock? gameStatus;
    private string gameApp = "";

    private async Task LoadGameWordsAsync()
    {
        try
        {
            var dictionary = await EnglishWords.Value;
            if (completed) return;
            gameDictionary = dictionary;
            RefreshGameWords();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The game keyboard must still work without its optional dictionary.
        }
    }

    internal void ObserveGameEdit(KeyboardEdit edit, bool delivered)
    {
        if (completed || gameWords.Count == 0) return;
        if (ReferenceEquals(edit, gameCompletionEdit))
        {
            gameCompletionEdit = null;
            return;
        }
        (gamePrefix ??= new()).Observe(edit, delivered);
        RefreshGameWords();
    }

    private void RefreshGameWords()
    {
        if (gameStatus is null || completed) return;
        if (gameKey is { } selected && gameWords.Contains(selected))
            SelectGameKey(gameReturn ?? DefaultKey);
        var matches = gameDictionary?.Complete(gamePrefix?.Value ?? "", gameWords.Count, default).Items;
        var count = matches?.Count ?? 0;
        Grid.SetColumnSpan(gameStatus, count == 0 ? 20 : 5);
        if (count > 0) gameStatus.Text = gameApp;
        for (var i = 0; i < gameWords.Count; i++)
        {
            var key = gameWords[i];
            key.Content = i < count ? matches![i].Value : "";
            key.Visibility = i < count ? Visibility.Visible : Visibility.Collapsed;
            if (i >= count) continue;
            var start = 5 + i * 15 / count;
            Grid.SetColumn(key, start);
            Grid.SetColumnSpan(key, 5 + (i + 1) * 15 / count - start);
        }
    }

    private void AcceptGameWord(int index)
    {
        var key = gameWords[index];
        if (key.Visibility != Visibility.Visible || key.Content is not string word ||
            gamePrefix?.Suffix(word) is not { } suffix) return;
        // Retire before delivery. A held A must never repeat the returned
        // character key, and a partial send must never be automatically retried.
        gamePrefix.Clear();
        RefreshGameWords();
        waitForControllerRelease = true;
        ResetRepeat();
        gameCompletionEdit = new(KeyboardEditKind.Insert, suffix);
        SendLive(gameCompletionEdit);
    }

    private void ClearGameWords()
    {
        gamePrefix?.Clear();
        gameReturn = null;
        gameCompletionEdit = null;
        foreach (var word in gameWords) word.Content = "";
        gameStatus = null;
    }

    private void SelectGameKey(Button key)
    {
        if (gameKey is { } old)
        {
            old.ClearValue(Control.BorderBrushProperty);
            old.ClearValue(Control.BorderThicknessProperty);
        }
        if (!gameWords.Contains(key)) gameReturn = key;
        gameKey = key;
        key.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White);
        key.BorderThickness = new Thickness(2);
    }

    internal void ReceiveKeyboardFrame(ControllerFrame frame)
    {
        // A simultaneous cancel/close must win over activation, in particular
        // while Send Enter is selected. View/Menu belong to the host chord.
        if (gameKeyboard)
        {
            if ((frame.PressedButtons & 0x2000) != 0 || frame.RightTriggerPressed != 0)
            {
                Complete(false);
                return;
            }
            if ((frame.State.Buttons & 0x30) != 0) { ResetRepeat(); return; }
        }
        var nav = frame.DpadNavigation.Phase != NavigationPhase.None ? frame.DpadNavigation : frame.StickNavigation;
        if (nav.Phase != NavigationPhase.None)
            MoveFocus(nav.Direction switch
            {
                NavigationDirection.Up => FocusNavigationDirection.Up,
                NavigationDirection.Down => FocusNavigationDirection.Down,
                NavigationDirection.Left => FocusNavigationDirection.Left,
                NavigationDirection.Right => FocusNavigationDirection.Right,
                _ => FocusNavigationDirection.None
            });
        foreach (var (mask, button) in Input.ControllerGestureOwnership.DigitalButtons)
        {
            if ((frame.PressedButtons & mask) != 0) Handle(button, ControllerEventPhase.Pressed);
            if ((frame.ReleasedButtons & mask) != 0) Handle(button, ControllerEventPhase.Released);
        }
        if (frame.LeftTriggerPressed != 0) Handle(ControllerButton.LeftTrigger, ControllerEventPhase.Pressed);
        if (frame.RightTriggerPressed != 0) Handle(ControllerButton.RightTrigger, ControllerEventPhase.Pressed);
        if (frame.LeftTriggerReleased != 0) Handle(ControllerButton.LeftTrigger, ControllerEventPhase.Released);
        if (frame.RightTriggerReleased != 0) Handle(ControllerButton.RightTrigger, ControllerEventPhase.Released);
        SampleHeldButtons(frame.State.Buttons, frame.PressedButtons, Environment.TickCount64);
    }
}
