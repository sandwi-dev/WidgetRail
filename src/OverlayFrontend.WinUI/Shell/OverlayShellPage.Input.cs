using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private readonly RightStickScroll rightStick = new();
    private Browser.BrowserSurface? dpadBrowser;
    private static ReadOnlySpan<(ushort Mask, ControllerButton Button)> Buttons => Input.ControllerGestureOwnership.DigitalButtons;

    internal void Receive(ControllerFrame frame)
    {
        var keyboard = ActiveControllerKeyboard;
        var delivered = false;
        try { ReceiveCore(frame, out delivered); }
        finally
        {
            if (!delivered) SampleBrowserDpad(null, frame);
            var current = ActiveControllerKeyboard;
            if (keyboard is not null)
            {
                if (delivered && (foreground || PinnedInputActive) && ReferenceEquals(keyboard, current))
                    keyboard.SampleHeldButtons(frame.State.Buttons, frame.PressedButtons, Environment.TickCount64);
                else keyboard.ResetRepeat();
            }
        }
    }

    private Presentation.WidgetTextEntryDialog? ActiveControllerKeyboard => expandedBrowser?.Surface?.ControllerTextEntry ??
        (PinnedInputActive ? pinned?.Popup?.Child.ControllerTextEntry ?? pinned?.Presenter?.ControllerTextEntry : interactive ? surface?.ControllerTextEntry : null);

    private void ReceiveCore(ControllerFrame frame, out bool delivered)
    {
        delivered = false;
        var controllerAvailable=frame.Connected!=0&&frame.Primed==0;
        var triggerReleasedWithoutEdge=frame.State.LeftTrigger==0&&frame.LeftTriggerReleased==0;
        surface?.ReconcileHeldSelectionInput(controllerAvailable,triggerReleasedWithoutEdge);
        if(!ReferenceEquals(pinned?.Presenter,surface))pinned?.Presenter?.ReconcileHeldSelectionInput(controllerAvailable,triggerReleasedWithoutEdge);
        // Recover lost release edges before tutorial or modal input can consume
        // the frame; a held tutorial shortcut must not leak into widget input.
        if (frame.Connected == 0) { trayHold.Reset(); shellGestures.Reset(); radialInput.Reset(); }
        else shellGestures.ReconcileReleasedState(frame);
        if (favoriteHeld != 0)
        {
            var retained = (ushort)(favoriteHeld & frame.State.Buttons);
            frame.ReleasedButtons &= (ushort)~favoriteHeld;
            favoriteHeld = frame.Connected == 0 ? (ushort)0 : retained;
            if (favoriteHeld != 0) frame.DpadNavigation = default;
        }
        if (ReceiveIntroduction(frame)) return;
        if (ReceiveWebAppEditor(frame) || ReceiveSystemFilePicker(frame) || ReceiveLocalInstall(frame)) return;
        if (ReceiveDraft(frame) || ReceiveHostChoice(frame)) return;
        if (nativeBrowserPickerActive) { heldAction.Reset(); rightStick.Reset(); return; }
        if (ReceivePinnedPlacement(frame)) { heldAction.Reset(); return; }
        if (retired || !visible || frame.Connected == 0 || frame.Primed != 0) { heldAction.Reset(); rightStick.Reset(); return; }
        if(!IsMediaFullscreen&&PinnedInteractionRequested&&!PinnedInputActive)
        {
            // Native browser focus can settle on the following dispatcher turn.
            // This is still the pin's interaction request, never main input.
            if((frame.ReleasedButtons&0x1000)!=0)CancelUnvalidatedPinPress();
            shellGestures.CaptureFrame(frame);
            heldAction.Reset();rightStick.Reset();trayHold.Reset();radialInput.Reset();
            return;
        }
        if (startupPresentationPending)
        {
            foreach (var (mask, button) in Buttons)
            {
                if ((frame.PressedButtons & mask) != 0) _ = RouteButtonAsync(button, ControllerEventPhase.Pressed);
                if ((frame.ReleasedButtons & mask) != 0) _ = RouteButtonAsync(button, ControllerEventPhase.Released);
            }
            if (frame.LeftTriggerPressed != 0) _ = RouteButtonAsync(ControllerButton.LeftTrigger, ControllerEventPhase.Pressed);
            if (frame.RightTriggerPressed != 0) _ = RouteButtonAsync(ControllerButton.RightTrigger, ControllerEventPhase.Pressed);
            if (frame.LeftTriggerReleased != 0) _ = RouteButtonAsync(ControllerButton.LeftTrigger, ControllerEventPhase.Released);
            if (frame.RightTriggerReleased != 0) _ = RouteButtonAsync(ControllerButton.RightTrigger, ControllerEventPhase.Released);
            heldAction.Reset(); rightStick.Reset(); return;
        }
        if (switching && interactive)
        {
            // Entry suppresses fresh input, but the gesture that started it must
            // still finish. Otherwise a short B/A tap leaves its ownership latch
            // set and every subsequent press of that button is discarded.
            foreach (var (mask, button) in Buttons)
                if ((frame.ReleasedButtons & mask) != 0 && shellGestures.Owns(button))
                    _ = RouteButtonAsync(button, ControllerEventPhase.Released);
            heldAction.Reset(); rightStick.Reset(); return;
        }
        if (trayHold.Capturing && (frame.State.Buttons & 0x8000) == 0 && (frame.ReleasedButtons & 0x8000) == 0)
        { trayHold.Reset(); shellGestures.Release(ControllerButton.Y); }
        _ = RunTrayHoldAsync(trayHold.Tick(TrayGestureIdentity, !reordering, Environment.TickCount64));
        Presentation.WidgetControllerPrompts.Set(frame.LastInputFamily);
        if (pinned is not null && (frame.State.Buttons & 0x300) == 0x300 && (frame.PressedButtons & 0x4000) != 0)
        { shellGestures.Claim(ControllerButton.X); _ = PinnedInputActive?UnpinAsync(save:true,pinned):ChoosePinAsync("Unpin widget",pin=>UnpinAsync(save:true,pin),selectTarget:false); return; }
        if (frame.DpadNavigation.Phase == NavigationPhase.Pressed && (frame.PressedButtons & 15) is 1 or 2 or 4 or 8 &&
            !interactive && !reordering && !PinnedInputActive && !PinnedAdjustmentActive && !IsMediaFullscreen &&
            trayMenu is null && !trayHold.Capturing && !UtilityIconFocused && !UtilityListFocused &&
            foreground)
        {
            var slot = (frame.PressedButtons & 15) switch { 1 => TrayDirection.Up, 2 => TrayDirection.Down, 4 => TrayDirection.Left, _ => TrayDirection.Right };
            if (RadialOpen)
            {
                favoriteHeld = (ushort)(frame.PressedButtons & 15);
                _ = InvokeFavoriteAsync(slot, displayedFavorites[(int)slot], ControllerInputOrigin.PhysicalController);
                return;
            }
        }
        var radialNavigation = ReceiveRadialNavigation(frame);
        var pointerPresenter = trayMenu != null ? null : PinnedInputActive ? pinned!.Presenter : interactive ? surface : null;
        var activeBrowser = radialNavigation ? null : expandedBrowser?.Surface?.ActiveSurface ??
            (PinnedInputActive && pinned?.Popup is { } activePopup ? activePopup.Child.ActiveSurface : pointerPresenter?.ControllerBrowser);
        SampleBrowserDpad(activeBrowser, frame);
        var browserPointer = !radialNavigation && (IsMediaFullscreen
            ? fullscreenLayer.MovePointer(frame.State.LeftThumbX, frame.State.LeftThumbY)
            : PinnedInputActive && pinned?.Popup is { } popup
                ? popup.Slot.MovePointer(frame.State.LeftThumbX, frame.State.LeftThumbY)
                : pointerPresenter?.MoveBrowserPointer(frame.State.LeftThumbX, frame.State.LeftThumbY) == true);
        var direction = frame.DpadNavigation.Phase != NavigationPhase.None ? frame.DpadNavigation : browserPointer ? default : frame.StickNavigation;
        var next = direction.Direction switch
        {
            NavigationDirection.Left => FocusNavigationDirection.Left,
            NavigationDirection.Right => FocusNavigationDirection.Right,
            NavigationDirection.Up => FocusNavigationDirection.Up,
            NavigationDirection.Down => FocusNavigationDirection.Down,
            _ => FocusNavigationDirection.None,
        };
        if (!radialNavigation && direction.Phase != NavigationPhase.None && next != FocusNavigationDirection.None)
        {
            if (trayMenu != null) NavigateTray(next);
            else if (IsMediaFullscreen) fullscreenLayer.MoveFocus(next, direction.Phase == NavigationPhase.Repeated);
            else if (PinnedInputActive)
            {
                if (pinned!.Presenter is { } widget) widget.MoveFocus(next, direction.Phase == NavigationPhase.Repeated);
                else if (pinned.MediaView is { } media) media.MoveFocus(next);
                else pinned.Popup?.Slot.MoveFocus(next);
            }

            else if (interactive && RecoveryVisible) FocusManager.TryMoveFocus(next, new FindNextElementOptions { SearchRoot = StatusChrome });
            else if (interactive && surface is { } focusedSurface)
            {
                rightStick.Reset();
                // Intentional boundary: neither a press nor a repeat at either
                // end of a widget transfers focus to the rail. This prevents
                // accidental widget switches after scrolling. Only an explicit
                // shell action may change focus ownership, on both rail edges.
                focusedSurface.MoveFocus(next, direction.Phase == NavigationPhase.Repeated);
            }
            else if (!NavigateTray(next)) FocusManager.TryMoveFocus(next, new FindNextElementOptions { SearchRoot = Tray });
        }
        // Images own right-stick panning only while their canvas has focus.
        // Left-stick/D-pad navigation remains available even when zoomed in.
        if (UtilityListFocused)
        {
            var delta = rightStick.Sample(frame.State.RightThumbX, frame.State.RightThumbY, Environment.TickCount64);
            if (delta.Y != 0) utilityPanel?.Scroll(delta.Y);
        }
        var imagePan = !radialNavigation && radialInput.AllowScroll && (IsMediaFullscreen
            ? fullscreenLayer.MoveAnalog(frame.State.RightThumbX, frame.State.RightThumbY)
            : pointerPresenter?.PanMediaImage(frame.State.RightThumbX, frame.State.RightThumbY) == true);
        if (!imagePan && radialInput.AllowScroll && !IsMediaFullscreen && PinnedInputActive && pinned?.Popup is { } scrollingPopup)
        {
            var delta = rightStick.Sample(frame.State.RightThumbX, frame.State.RightThumbY, Environment.TickCount64);
            if (delta.X != 0 || delta.Y != 0) scrollingPopup.Slot.Scroll(delta.X, delta.Y);
        }
        else if (trayMenu == null && !imagePan && radialInput.AllowScroll && !IsMediaFullscreen &&
            (PinnedInputActive ? pinned!.Presenter : interactive ? surface : null) is { } current)
        {
            var now = Environment.TickCount64;
            var delta = rightStick.Sample(frame.State.RightThumbX, frame.State.RightThumbY, now);
            if (delta.X != 0 || delta.Y != 0) current.ScrollBy(delta.X, delta.Y);
            else if (rightStick.ShouldSettle(now) && current.SettleScrollFocus()) rightStick.Reset();
        }
        else if (!UtilityListFocused) rightStick.Reset();
        foreach (var (mask, button) in Buttons)
        {
            if ((frame.PressedButtons & mask) != 0) _ = RouteButtonAsync(button, ControllerEventPhase.Pressed);
            if ((frame.ReleasedButtons & mask) != 0) _ = RouteButtonAsync(button, ControllerEventPhase.Released);
        }
        if (frame.LeftTriggerPressed != 0) BeginTrigger(ControllerButton.LeftTrigger);
        if (frame.LeftTriggerReleased != 0) _ = RouteButtonAsync(ControllerButton.LeftTrigger, ControllerEventPhase.Released);
        if (frame.RightTriggerPressed != 0) BeginTrigger(ControllerButton.RightTrigger);
        if (frame.RightTriggerReleased != 0) _ = RouteButtonAsync(ControllerButton.RightTrigger, ControllerEventPhase.Released);
        PumpHeldAction(frame);
        delivered = true;
    }

    private void SampleBrowserDpad(Browser.BrowserSurface? browser, ControllerFrame frame)
    {
        if (browser is { IsBrowsing: false } or { HasDialog: true } or { IsToolbarFocused: true }) browser = null;
        if (!ReferenceEquals(dpadBrowser, browser))
        {
            dpadBrowser?.CancelDpadHold();
            dpadBrowser = browser;
        }
        // Native navigation events have Pressed/Repeated but no Released phase.
        // State bits remain set between repeats, including diagonal transitions.
        // The event fallback supports synthetic controller-frame validation.
        browser?.SampleDpadHold((frame.State.Buttons & 0x000f) != 0 || frame.DpadNavigation.Phase != NavigationPhase.None);
    }

    private void FocusDirectionalTray()
    {
        // Explicit shell entry for onboarding and validation, never a fallback
        // for exhausted directional navigation inside a widget.
        radialRequested = false;
        SetInteractive(false);
        RefreshRadialChooser();
        FocusTray();
    }

    private async Task RouteButtonAsync(ControllerButton button, ControllerEventPhase phase,
        ControllerInputOrigin origin = ControllerInputOrigin.PhysicalController)
    {
        // A host-owned gesture stays owned until release, even if it moved focus
        // between the pin and main window. A queued duplicate press must not
        // become a fresh Back/View action in the newly active surface.
        if (button == ControllerButton.A && (UtilityListFocused || UtilityIconFocused))
            WindowActivationDiagnostic?.Invoke($"Utility A phase={phase} owned={shellGestures.Owns(button)} icon={UtilityIconFocused} row={utilityPanel?.FocusedId is not null} pendingFocus={utilityPanel?.HasPendingFocus} busy={utilityPanel?.Busy} interactive={interactive}");
        if (phase == ControllerEventPhase.Pressed && shellGestures.Owns(button)) return;
        if (phase == ControllerEventPhase.Released && shellGestures.Release(button))
        {
            if (button == ControllerButton.Y)
                await RunTrayHoldAsync(trayHold.Release(TrayGestureIdentity, !reordering, Environment.TickCount64));
            return;
        }
        if (retired || !visible) return;
        if (RouteIntroductionButton(button, phase)) return;
        if ((preparingIntent || backgroundDelivery is not null && !HostChoiceActive) && button == ControllerButton.B)
        {
            if (phase == ControllerEventPhase.Pressed) { shellGestures.Claim(button); intentCancellation?.Cancel(); }
            return;
        }
        if (webAppEditor is { } editor) { editor.Handle(button, phase); return; }
        if (SystemFilePickerOpen) return;
        if (nativeBrowserPickerActive) return;
        if (LocalInstallActive) { localInstallDialog?.Handle(button, phase); return; }
        if (hostChoiceDialog is { } dialog)
        { HandleHostChoiceButton(dialog, button, phase); return; }
        if (ReceiveStartupInput(button, phase)) return;
        if (switching && interactive) return;
        try
        {
            if (trayMenu?.ContextCurrent != null)
            {
                await RouteTrayButtonAsync(button, phase, origin);
                return;
            }
            if (await RoutePinnedPlacementButtonAsync(button, phase)) return;
            if (RouteFullscreenButton(button, phase)) return;
            if(PinnedInteractionRequested&&!PinnedInputActive)
            {
                if(button==ControllerButton.A&&phase==ControllerEventPhase.Released)CancelUnvalidatedPinPress();
                if(phase==ControllerEventPhase.Pressed)shellGestures.Claim(button);
                return;
            }
            if (pinned is { } pin && !IsMediaFullscreen)
            {
                if (PinnedInputActive && !CanInteractWithPin(pin))
                {
                    shellGestures.Claim(button);
                    ExitPinnedInteraction(restoreMain:true);
                    return;
                }
                if (button == ControllerButton.View && phase == ControllerEventPhase.Pressed && (PinnedInputActive || HasInteractivePins))
                {
                    shellGestures.Claim(button);
                    if (PinnedInputActive) ExitPinnedInteraction(restoreMain: true);
                    else await ChoosePinAsync("Interact with pinned widget",_=>EnterPinnedAsync(),interactionOnly:true);
                    return;
                }
                if (PinnedInputActive)
                {
                    var accepted = pin.Popup is { } popup ? popup.Slot.HandleButton(button, phase) : pin.Media is not null ? RouteCompactButton(pin, button, phase) :
                        await pin.Presenter!.HandleControllerButtonAsync(button, phase, origin, cancellationToken: lifetime.Token);
                    if (!accepted && button == ControllerButton.B && phase == ControllerEventPhase.Pressed && ReferenceEquals(pinned, pin))
                    { shellGestures.Claim(button); ExitPinnedInteraction(restoreMain: true); }
                    return;
                }
            }

            if (!interactive)
            {
                await RouteTrayButtonAsync(button, phase, origin);
                return;
            }
            if (RecoveryVisible)
            {
                if (phase == ControllerEventPhase.Pressed && (button == ControllerButton.A || showingStoppedWidget && button == ControllerButton.X) && Retry.Visibility == Visibility.Visible)
                { shellGestures.Claim(button); await RetryPresentationAsync(); }
                else if (phase == ControllerEventPhase.Pressed && button == ControllerButton.B)
                { shellGestures.Claim(button); PrepareRadialBackEntry(); SetInteractive(false); FocusTray(); }
                return;
            }
            if (surface is null) return;
            var target = surface;
            var version = selectionVersion;
            var handled = await target.HandleControllerButtonAsync(button, phase, origin, cancellationToken: lifetime.Token);
            if (!handled && button == ControllerButton.B && phase == ControllerEventPhase.Pressed &&
                !retired && visible && version == selectionVersion && ReferenceEquals(target, surface))
            {
                shellGestures.Claim(button);
                PrepareRadialBackEntry();
                SetInteractive(false);
                ResetInputPresentation();
                FocusTray();
            }
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception error) { ReportFailure(error); }
    }

    private void CancelUnvalidatedPinPress()
    {
        if(pinned is not {} current)return;
        var browser=current.Popup?.Child.ActiveSurface??current.Presenter?.ControllerBrowser??current.Presenter?.NativeKeyboardBrowser;
        browser?.CancelPendingControllerPress();
    }

}
