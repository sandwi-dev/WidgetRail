using Microsoft.UI.Xaml.Controls;
using WidgetRail.PlatformSettings;
using WidgetRail.WindowsWindowActivation;
using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    internal Func<bool, Task>? GameKeyboardRequested { get; set; }
    internal Func<ControllerApplicationIdentity?>? GameKeyboardTarget { get; set; }
    private GameKeyboardPreferences KeyboardPreferences => new(new(options.SettingsRoot));
    private string keyboardDescription = KeyboardDefault;
    private const string KeyboardDefault = "Type in the app behind WidgetRail";
    private const string GameKeyboardId = "host-game-keyboard";
    private WidgetTextEntryDialog? gameDraft;
    private readonly DialogControllerAdmission draftAdmission = new();
    private ShellUtilityEntry GameKeyboardEntry() => new(GameKeyboardId, "Game keyboard. " + keyboardDescription, keyboardDescription,
        () => new ShellUtilityActionRow("Game keyboard", keyboardDescription, "\uE765", () =>
        {
            if (shownUtility == ShellUtility.Tasks && utilityPanel is { } panel)
                _ = ActivateUtilityItemAsync(panel, ShellUtility.Tasks, GameKeyboardId, true);
        }), DismissLabel: "Typing mode");

    private static string ModeName(string mode) => mode switch
    {
        "live" => "Type directly", "scan" => "Compatibility mode", _ => "Write a draft"
    };

    private static bool PreferenceError(Exception error) =>
        error is IOException or UnauthorizedAccessException or PlatformSettingsException;

    private async Task LoadKeyboardDescriptionAsync(ShellUtilityPanel panel, CancellationToken token)
    {
        if (GameKeyboardTarget?.Invoke() is not { } target) return;
        try
        {
            var saved = await KeyboardPreferences.GetAsync(target.Key, token);
            if (!token.IsCancellationRequested && ReferenceEquals(panel, utilityPanel) && target == GameKeyboardTarget?.Invoke())
                keyboardDescription = (saved is null ? "Choose typing mode" : ModeName(saved)) + "  ·  " + target.DisplayName;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (PreferenceError(error)) { }
    }

    internal async Task<string?> ChooseGameKeyboardAsync(ControllerApplicationIdentity app, bool direct,
        bool configure, Func<bool> current)
    {
        string? saved = null;
        var store = KeyboardPreferences;
        var canSave = true;
        try { saved = await store.GetAsync(app.Key, lifetime.Token); }
        catch (Exception error) when (PreferenceError(error)) { canSave = false; }
        if (!current()) return null;
        var unavailable = !direct && saved is "live" or "scan";
        if (!configure && !unavailable && saved is not null) return saved;

        var rows = new List<HostDialogChoice>();
        if (direct)
        {
            rows.Add(new("live", ModeName("live"), Value: "Best for most text fields"));
            rows.Add(new("scan", ModeName("scan"), Value: "For games that ignore text · US layout, Caps Lock off"));
        }
        rows.Add(new("draft", ModeName("draft"), Value: "Compose first, then insert once"));
        var message = direct ? "Focus the game’s text field first." :
            "Direct typing requires Exclusive control. The game may still see your controller.";
        if (!canSave) message += " Saved choices unavailable. Reset them in Settings → Controllers.";
        if (unavailable) message += " Your saved mode is still remembered.";
        CheckBox? remember = null;
        var mode = await ShowHostChoiceAsync("Game keyboard · " + app.DisplayName, message, rows, lifetime.Token,
            configure: dialog =>
            {
                dialog.ConfigurePreferenceList(unavailable ? null : saved);
                if (canSave && (!unavailable || configure))
                {
                    remember = dialog.AddBooleanOption("Remember for " + app.DisplayName, "Host.Choice.Remember");
                    remember.IsChecked = saved is not null;
                }
            });
        if (mode is null || !current()) return null;
        if (remember is not null)
        {
            var next = remember.IsChecked == true ? unavailable ? saved : mode : null;
            if (next != saved)
            {
                try { await store.SetAsync(app.Key, next, lifetime.Token); }
                catch (Exception error) when (PreferenceError(error))
                {
                    KeyboardNotice("Couldn’t change the saved mode. Reset keyboard preferences in Settings → Controllers.");
                    return null;
                }
            }
        }
        return mode;
    }

    internal Task<string?> ComposeGameDraftAsync(string name, string initial) =>
        ComposeHostTextAsync("game.draft", "Insert into " + name, initial, 256, "Insert",
            "Insert text only. Check the field in the game before submitting.");

    private async Task<string?> ComposeHostTextAsync(string id, string title, string initial, int limit,
        string commitLabel, string help)
    {
        if (!foreground || !visible || HostChoiceActive || retired || XamlRoot is null) return null;
        var commit = false;
        var editor = new WidgetTextEntryDialog(new ViewNode
        {
            Kind = ViewNodeKind.TextEntry, Id = id, AccessibilityLabel = title,
            TextEntryMaximumLength = limit, TextEntryValue = initial
        }, accepted => { commit = accepted; gameDraft?.Hide(); }, commitLabel: commitLabel,
            description: help);
        gameDraft = editor;
        draftAdmission.Reset();
        try
        {
            editor.BindRoot(XamlRoot);
            editor.ThemeLease = NativePopupTheme.Dialog(editor, this);
            using var close = lifetime.Token.Register(() => DispatcherQueue.TryEnqueue(() =>
                { if (ReferenceEquals(editor, gameDraft)) editor.Hide(); }));
            await editor.ShowAsync();
            return commit && visible && foreground && !retired ? editor.TakeValue() : null;
        }
        finally
        {
            gameDraft = null;
            editor.Erase();
            draftAdmission.Reset();
        }
    }

    private bool ReceiveDraft(ControllerFrame frame)
    {
        if (gameDraft is not { } editor) return false;
        shellGestures.CaptureFrame(frame);
        if (draftAdmission.Observe(frame, visible && foreground) == DialogControllerAdmissionResult.Ready)
            editor.ReceiveKeyboardFrame(frame);
        else editor.ResetRepeat();
        return true;
    }

    internal void KeyboardNotice(string message) =>
        _ = ShowHostNoticeAsync(message, "game-keyboard", "Game keyboard");
}
