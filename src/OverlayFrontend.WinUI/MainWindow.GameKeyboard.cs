using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.WidgetProtocol;
using WidgetRail.WindowsWindowActivation;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    private sealed record Draft(TaskWindowTarget Target, string Text);
    private Draft? unsentDraft;
    private Action? stopGameKeyboard;
    private bool openingGameKeyboard;
    private Func<KeyboardEdit, bool, Func<bool>, GameInputResult> typeInForeground = GuardedKeyboardChord.TypeGame;

    private void CloseGameKeyboard() => stopGameKeyboard?.Invoke();

    private async Task OpenGameKeyboardAsync(OverlayShellPage page, bool configure = false)
    {
        if (openingGameKeyboard || cleanupStarted || !page.HasForeground || taskHandoff is not null) return;
        var target = foregroundReturnTarget;
        var windows = new WindowsTaskWindowActivation();
        if (target is null || page.OwnsBrowserUiProcess(target.ProcessId) ||
            windows.ResolveControllerApplication(target) is not { } app)
        {
            page.KeyboardNotice("Focus the game’s text field before opening WidgetRail.");
            return;
        }
        openingGameKeyboard = true;
        try
        {
            var mode = await page.ChooseGameKeyboardAsync(app, input?.CanTypeInGame == true, configure, Ready);
            if (mode is not ("draft" or "live" or "scan") || !Ready()) return;
            string? text = null;
            if (mode == "draft")
            {
                var initial = unsentDraft?.Target == target ? unsentDraft.Text : string.Empty;
                unsentDraft = null;
                text = await page.ComposeGameDraftAsync(app.DisplayName, initial);
                if (string.IsNullOrEmpty(text)) return;
                if (!Ready())
                {
                    KeepDraft("The original app changed. Nothing was inserted.");
                    return;
                }
                if (text.Any(char.IsControl) || text.Contains('\u2028') || text.Contains('\u2029'))
                {
                    KeepDraft("Remove line breaks and control characters before inserting.");
                    return;
                }
            }
            var direct = text is null;
            bool CanSend() => !cleanupStarted && !overlayRequestedVisible && !AppWindow.IsVisible &&
                (!direct || input?.CanTypeInGame == true) && windows.IsExactForeground(target);
            bool Ready() => !cleanupStarted && overlayRequestedVisible && page.HasForeground &&
                taskHandoff is null && target == foregroundReturnTarget && windows.IsCurrent(target);
            void KeepDraft(string reason)
            {
                if (cleanupStarted) return;
                if (text is not null)
                {
                    unsentDraft = new(target, text);
                    _ = ExpireDraftAsync(new(unsentDraft));
                }
                page.KeyboardNotice(reason);
            }
            if (GuardedKeyboardChord.KeyboardBusy([]) || direct && input?.CanTypeInGame != true)
            {
                KeepDraft("Check the controller and release keyboard modifiers. Try again.");
                return;
            }
            using (var handoff = new TaskHandoff())
            {
                taskHandoff = handoff;
                handoff.Cancellation.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    if (!await PrepareOverlayHandoffAsync(page, handoff) || !HandoffCurrent(handoff) ||
                        target != foregroundReturnTarget || !windows.IsCurrent(target) ||
                        direct && input?.CanTypeInGame != true)
                    {
                        KeepDraft("Couldn’t return to the app. Nothing was typed.");
                        return;
                    }
                    handoff.Committed = true;
                    var heldPump = input?.CanTypeInGame == true ? input : null;
                    if (heldPump is null) input?.SetVisible(false);
                    var handle = (nint)(nuint)target.Handle;
                    var before = WindowsTaskWindowActivation.Observe(handle);
                    var accepted = CompleteOverlayHide(restoreForeground: true);
                    // Keep the controller captured while Windows changes the foreground.
                    // Discard fresh input during this gap, never pass it to the game or editor.
                    bool interrupted = false;
                    void AwaitForeground(ControllerFrame frame)
                    {
                        if (frame.Connected == 0 || frame.ForegroundExclusive == 0 ||
                            frame.PressedButtons != 0 || frame.LeftTriggerPressed != 0 || frame.RightTriggerPressed != 0)
                            interrupted = true;
                    }
                    if (heldPump is not null) heldPump.GameKeyboardInput = AwaitForeground;
                    bool confirmed;
                    try
                    {
                        confirmed = await GameKeyboardConfirmation.ConfirmAsync(accepted, (long)handle,
                            before.LastInputAvailable ? before.LastInputTick : null, () =>
                            {
                                var now = WindowsTaskWindowActivation.Observe(handle);
                                return new(!interrupted && (heldPump is null || heldPump.CanTypeInGame) &&
                                    !cleanupStarted && !overlayRequestedVisible &&
                                    ReferenceEquals(handoff, taskHandoff) && handoff.Version == overlayVisibilityVersion &&
                                    now.TargetVisible && !now.TargetMinimized && windows.IsCurrent(target),
                                    now.Foreground, now.LastInputAvailable ? now.LastInputTick : null);
                            }, handoff.Cancellation.Token);
                    }
                    finally
                    {
                        if (heldPump is not null && heldPump.GameKeyboardInput == AwaitForeground)
                            heldPump.GameKeyboardInput = null;
                    }
                    input?.TraceInput($"Game keyboard return accepted={accepted} confirmed={confirmed} elapsedMs={Environment.TickCount64 - before.Timestamp}");
                    if (!confirmed || !CanSend())
                    {
                        KeepDraft("The app lost focus. Reopen Game keyboard to try again.");
                        return;
                    }
                    if (direct)
                    {
                        StartDirectKeyboard(page, input!, target, app.DisplayName, mode == "scan", CanSend, typeInForeground);
                        return;
                    }
                    var result = typeInForeground(new(KeyboardEditKind.Insert, text), false, CanSend);
                    input?.TraceInput($"Game keyboard draft delivery={result}");
                    if (result == GameInputResult.Partial) page.KeyboardNotice("Only part was inserted. Check the field.");
                    else if (result != GameInputResult.Delivered) KeepDraft("Nothing inserted. Reopen the draft to retry.");
                }
                catch (OperationCanceledException) when (handoff.Cancellation.IsCancellationRequested)
                {
                    KeepDraft("The handoff was interrupted. Nothing was inserted.");
                }
                finally
                {
                    if (handoff.Committed && stopGameKeyboard is null && !overlayRequestedVisible &&
                        input is { IsActive: true } pendingPump)
                        pendingPump.SetVisible(false);
                    FinishOverlayHandoff(page, handoff);
                }
            }
        }
        finally { openingGameKeyboard = false; }
    }

    private async Task ExpireDraftAsync(WeakReference<Draft> pending)
    {
        await Task.Delay(TimeSpan.FromMinutes(2));
        if (pending.TryGetTarget(out var draft) && ReferenceEquals(unsentDraft, draft)) unsentDraft = null;
    }

    private void StartDirectKeyboard(OverlayShellPage page, PlatformInputPump pump, TaskWindowTarget target,
        string name, bool scan, Func<bool> current, Func<KeyboardEdit, bool, Func<bool>, GameInputResult> deliver)
    {
        var window = new PinnedWidgetWindow("Game keyboard", layer: PeerWindowLayer.Toolbar);
        WidgetTextEntryDialog? editor = null;
        var top = false;
        var closed = false;
        var status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 15 };
        var admission = new DialogControllerAdmission();
        var hint = name + (scan ? "  ·  Compatibility mode" : "  ·  Type directly") + "  ·  Close keeps text in the game";
        status.Text = hint;
        void Close()
        {
            if (closed) return;
            closed = true;
            stopGameKeyboard = null;
#if ENABLE_WIDGET_VALIDATION
            keyboardTestPeer = null;
#endif
            pump.GameKeyboardInput = null;
            pump.ExclusiveControlPaused -= Paused;
            pump.MappingAvailabilityChanged -= AvailabilityChanged;
            try { pump.SetVisible(false); }
            finally
            {
                editor?.Erase();
                window.Hide();
                if (cleanupStarted || !DispatcherQueue.TryEnqueue(window.Dispose)) window.Dispose();
            }
        }
        void Paused(bool _) => Close();
        void AvailabilityChanged(bool active) { if (!active) Close(); }
        void Place()
        {
            var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow((nint)(nuint)target.Handle);
            var area = DisplayArea.GetFromWindowId(id, DisplayAreaFallback.Nearest).WorkArea;
            var dpi = Math.Max(1d, GetDpiForWindow((nint)(nuint)target.Handle) / 96d);
            var scale = Math.Min(dpi, Math.Min((area.Width - 20) / 740d, (area.Height - 20) / 342d));
            var w = (int)(740 * scale);
            var h = (int)(342 * scale);
            window.Place(new(area.X + (area.Width - w) / 2, area.Y + (top ? 10 : area.Height - h - 10), w, h));
            window.InterfaceScale = scale / dpi;
        }
        Task<KeyboardTextState> Send(KeyboardEdit edit)
        {
            if (closed) return Task.FromResult(new KeyboardTextState("", 0, 0));
            var result = deliver(edit, scan, current);
            status.Text = result switch
            {
                GameInputResult.Delivered => hint,
                GameInputResult.KeyboardBusy => "Release held keys before typing.",
                GameInputResult.Unsupported => "Try Type directly, or use a US keyboard with Caps Lock off.",
                _ => "Input stopped. Check the game’s text field."
            };
            editor?.ObserveGameEdit(edit, result == GameInputResult.Delivered);
            if (result is GameInputResult.Partial or GameInputResult.WrongWindow or GameInputResult.Rejected)
            {
                page.KeyboardNotice(status.Text);
                Close();
            }
            return Task.FromResult(new KeyboardTextState("", 0, 0));
        }
        try
        {
            editor = new(new ViewNode { Kind = ViewNodeKind.TextEntry, Id = "game.keys", AccessibilityLabel = "Game keyboard" },
                _ => Close(), liveEdit: Send, moveGameKeyboard: () => { top = !top; Place(); });
            var grid = editor.TakeGameKeys(status, name);
            grid.RowSpacing = 6;
            grid.ColumnSpacing = 5;
            foreach (var row in grid.RowDefinitions) row.Height = new(1, GridUnitType.Star);
            foreach (var key in grid.Children.OfType<Button>()) key.VerticalAlignment = VerticalAlignment.Stretch;
            window.SetHostIdentity("WidgetRail game keyboard", "Overlay.GameKeyboard");
            window.SetContent(new Grid
            {
                RequestedTheme = ElementTheme.Dark, CornerRadius = new(15), Padding = new(16), RowSpacing = 10,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(249, 28, 29, 32)),
                Children = { grid }
            });
            window.SetNonActivatingInput();
#if ENABLE_WIDGET_VALIDATION
            keyboardTestPeer = window;
#endif
            window.CloseRequested += Close;
            stopGameKeyboard = Close;
            pump.ExclusiveControlPaused += Paused;
            pump.MappingAvailabilityChanged += AvailabilityChanged;
            pump.GameKeyboardInput = frame =>
            {
                if (closed) return;
                if (frame.Connected == 0 || frame.ForegroundExclusive == 0 || !current()) { Close(); return; }
                if (admission.Observe(frame, true) == DialogControllerAdmissionResult.Ready)
                    editor.ReceiveKeyboardFrame(frame);
            };
            Place();
            window.Show();
            if (!current()) Close();
        }
        catch { Close(); throw; }
    }
}
