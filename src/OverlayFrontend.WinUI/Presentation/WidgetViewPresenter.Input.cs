using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

internal sealed partial class WidgetViewPresenter
{
    /// <summary>
    /// Routes an already-normalized button without reading hardware or introducing
    /// an action queue. Popups own input first; indexed rows preserve their semantic
    /// lease; ordinary shortcuts resolve through the existing worker input pipeline.
    /// Guide and overlay visibility remain owned by the host.
    /// </summary>
    internal async Task<bool> HandleControllerButtonAsync(ControllerButton button,
        ControllerEventPhase phase = ControllerEventPhase.Pressed,
        ControllerInputOrigin origin = ControllerInputOrigin.PhysicalController,
        CancellationToken cancellationToken = default)
    {
        if (!DispatcherQueue.HasThreadAccess) throw new InvalidOperationException("Route widget input on its WinUI dispatcher.");
        if(button==ControllerButton.LeftTrigger && phase==ControllerEventPhase.Released && heldSelectionPressed && heldSelectionOwner is not null)
        {heldSelectionPressed=false;heldSelectionOwner.ReleaseHeldSelection();return true;}
        if (!presentationInputEnabled || !presentationActive || disposed || applying || presentationOnly || frame is null) return false;
        if(previewEntered || HasTransientControl || textEntryPopup is not null ||
            button is ControllerButton.B or ControllerButton.Menu)CancelHeldCollectionSelection();
        if (pendingPrimaryPreview is not null && button == ControllerButton.B)
        {
            if (phase == ControllerEventPhase.Pressed)
            {
                pendingPrimaryPreview = null;
                CancelDeferredPreviewRead();
                NotifyControllerGuideChanged();
            }
            return true;
        }
        if (previewEntered && previewSurface?.Fragment is { } preview)
        {
            if (button == ControllerButton.B && !preview.HasTransientControl)
            {
                if (preview.FocusedMediaPlayer?.Handle(button, phase) == true) return true;
                // A nested slider owns its adjustment and release before the
                // containing preview returns focus to its source.
                if (preview.HandleSliderButton(button, phase)) return true;
                if (phase == ControllerEventPhase.Pressed) ExitFocusPreview();
                return true;
            }
            await preview.HandleControllerButtonAsync(button, phase, origin, cancellationToken);
            return true;
        }
        UseFocusedPreviewSource();
        if (phase == ControllerEventPhase.Pressed)
        {
            CancelPassiveScrollFocus();
            scrollGesture?.Stop();
            // A must not activate the old offscreen item while native motion is
            // finishing. If visible rows are still loading, consume this press.
            if (button == ControllerButton.A && !SettleScrollFocus()) return true;
        }
        if (textEntryPopup is { } edit) { edit.Dialog.Handle(button, phase); return true; }
        if (FocusedBrowser is { } browser && browser.HandleButton(button, phase)) return true;
        if (FocusedMediaPlayer?.Handle(button, phase) == true) return true;
        if (FocusedBinding() is { Element: WidgetIndexedCollectionView reading } readingBinding && Eligible(readingBinding) &&
            reading.HandleReadingMedia(button,phase)) return true;
        if (button == ControllerButton.A) UpdateControllerPressedStyle(phase);
        if (HasTransientControl)
        {
            if (phase == ControllerEventPhase.Pressed)
            {
                if (button == ControllerButton.B) DismissTransientControl();
                else if (button == ControllerButton.A) { if (!ActivateContextMenu()) ActivateSelect(); }
            }
            // No parent shortcut is allowed through an open popup, including
            // release/repeat events from a previously pressed button.
            return true;
        }
        if (HandleSliderButton(button, phase)) return true;
        if (ReturnStaticReadingGroup(button,phase)) return true;
        if(TryHeldCollectionSelection(button,phase))return true;
        if (TryEnterFocusPreview(button, phase)) return true;
        if (phase == ControllerEventPhase.Pressed && OpenContextMenu(button)) return true;
        if (button == ControllerButton.X && phase == ControllerEventPhase.Pressed &&
            PlaybackShortcut(ControllerFocusPath()) is { } playback)
        {
            playback.ExecuteControl(NativeMediaRole.PlayPause);
            return true;
        }
        if (button == ControllerButton.X && phase == ControllerEventPhase.Pressed && WaitForPlaybackShortcut())
            return true;
        if (button == ControllerButton.A)
        {
            if (phase == ControllerEventPhase.Pressed) ActivateFocused();
            return true;
        }
        if (FocusedBinding() is { Element: WidgetIndexedCollectionView collection } focused && Eligible(focused))
        {
            // A release/repeat belongs to the gesture that may have requested a
            // replacement query. It must not cancel that query's pending row
            // entry while native focus is temporarily parked on the owner.
            if (phase == ControllerEventPhase.Pressed && !collection.IsFocusParked) CancelGroupEntry();
            var publication = button == ControllerButton.B && phase == ControllerEventPhase.Pressed &&
                presentation is { Selection: null } originFrame
                ? NativePlayback?.StatePublication(originFrame.Frame.Authority) : null;
            return await collection.InvokeFocusedInputAsync(button, phase, publication);
        }
        if (previewOwner is not null) return true;
        if (Session is not { } session) return false;
        var displayed = presentation!;
        var authority = displayed.Frame.Authority;
        var input = new ControllerInputEvent(button, phase, displayed.Selection is null ? ControllerInputContext.OpenWidget : ControllerInputContext.PinnedSurface,
            FocusedBinding() is { } binding && Navigable(binding) ? binding.Identity.Id : null,
            ++actionSequence, Environment.TickCount64 * 1000, displayed.Scope,
            authority.SnapshotSequence, Origin: origin) { PinnedLayoutId = displayed.PinnedLayoutId };
        try
        {
            if (!await AdmitBindingAsync(displayed, cancellationToken)) return true;
            if (displayed.Selection is { } selection && displayed.Projection is { } projection)
                return await session.SendPinnedControllerInputAsync(selection, projection, input, cancellationToken);
            if (DispatchActionAsync is not null && session.ResolveEmbeddedMediaHostInput(displayed.Frame, input) is { } hostAction)
            { await DispatchActionAsync(new(displayed.Frame, hostAction)); return true; }
            return await session.SendControllerInputAsync(displayed.Frame, input, cancellationToken);
        }
        // A newer publication can retire the displayed input while it crosses IPC.
        // Drop it rather than replaying it against a different scope or game.
        catch (WidgetPresentationSessionException error) when
            (IsRetiredInput(error)) { session.RequestInputRefresh(displayed.Frame); return true; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || disposed) { return true; }
        catch (Exception error) { ReportFailure(error, IsBindingCurrent(displayed)); return true; }
    }
}
