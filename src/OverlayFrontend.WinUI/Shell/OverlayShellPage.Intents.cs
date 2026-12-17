using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private CancellationTokenSource? intentCancellation;
    private (string Ticket, string Source, WidgetPresentationFrame Receiver)? backgroundDelivery;
    private bool preparingIntent;
    private PinnedSurface? intentPinnedTarget;
    private TaskCompletionSource? intentForegroundAcquired;
    private bool browserExternalPending;
    internal Input.OverlayMouseSession? DialogMouseSession { get; set; }
    private HostChoiceDialog? hostChoiceDialog;
    private TaskCompletionSource? hostChoiceCompletion;
    private PinnedSurface? hostChoicePin;
    private bool HostChoiceActive => gameDraft is not null || hostChoiceDialog is not null || webAppEditor is not null;
    private bool HostChoiceHasForeground => hostChoicePin is { } pin
        ? ReferenceEquals(pinned, pin) && pin.IsCurrent && PinnedInputActive : foreground;
    internal Func<Uri, CancellationToken, Task<bool>>? OpenExternalWebPageRequested { get; set; }

    private async Task InvokePinnedIntentAsync(PinnedSurface pin, WidgetActionRequest request)
    {
        if (retired || !visible || !ReferenceEquals(pinned, pin) || !pin.IsCurrent ||
            !pin.HasForeground || !pin.Window.Interactive || !ReferenceEquals(request.PinnedSelection, pin.Selection)) return;
        await InvokeIntentAsync(request);
    }

    private Task<bool> InvokeIntentAsync(WidgetActionRequest request) => InvokeIntentCoreAsync(request);

    private async Task<bool> InvokeIntentCoreAsync(WidgetActionRequest? request = null,
        Func<CancellationToken, Task<WidgetIntentPreparation>>? prepareNotification = null, Func<bool>? notificationCurrent = null)
    {
        if (intentCancellation is not null || HostChoiceActive || LocalInstallActive || SystemFilePickerOpen || owner is null) return false;
        var session = owner.Session;
        // Chooser input suspension may close and release a deferred preview.
        // Keep only its admitted semantic lease, never native controls. Session
        // invalidation still revokes this owner immediately.
        await using var sourceRetention = request?.IsPreviewIntent == true ? request.IndexedLease?.Retain() : null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        intentCancellation = cancellation;
        void DemandNotificationCurrent()
        {
            if (notificationCurrent?.Invoke() == false) cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        }
        Task<WidgetIntentPreparation> Prepare() => prepareNotification is not null ? prepareNotification(cancellation.Token) : request!.IndexedLease is { } lease && request.IndexedItemKey is { } key
                ? session.PrepareIndexedIntentAsync(lease, request.Displayed, key, request.Action, cancellation.Token)
                : request.PinnedSelection is { } sourceSelection && request.PinnedProjection is { } sourceProjection
                    ? session.PreparePinnedIntentAsync(sourceSelection, sourceProjection, request.Action, cancellation.Token)
                    : session.PrepareIntentAsync(request.Displayed, request.Action, cancellation.Token);
        WidgetIntentPreparation? prepared = null;
        // Notification activation follows a dialog's asynchronous close. That
        // dialog already owns the release, which may have arrived before here.
        if (prepareNotification is null) shellGestures.Claim(ControllerButton.A);
        try
        {
            DemandNotificationCurrent();
            preparingIntent = true;
            prepared = await Prepare();
            preparingIntent = false;
            DemandNotificationCurrent();
            if (prepared.PreparationFailed) return false;
            var sourcePin = request?.PinnedSelection is not null ? pinned : null;
            if (request?.PinnedSelection is not null && (sourcePin is null || !sourcePin.IsCurrent || !sourcePin.HasForeground ||
                !ReferenceEquals(sourcePin.Selection, request.PinnedSelection))) return false;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var staysInSourcePin = sourcePin is not null && prepared.Kind == WidgetIntentLaunchKind.Widget &&
                    prepared.Presentation == WidgetIntentPresentation.PreferExistingSurface &&
                    prepared.Destinations.Single() is { SupportsPassiveDelivery: true } only && only.WidgetId == sourcePin.WidgetId;
                if (sourcePin is not null && !staysInSourcePin && prepared.Presentation != WidgetIntentPresentation.StayInSource) await ReturnIntentToMainAsync(cancellation.Token);
                if (prepared.Kind is WidgetIntentLaunchKind.Rejected or WidgetIntentLaunchKind.Unavailable)
                {
                    if (prepareNotification is null && !(prepared.Presentation == WidgetIntentPresentation.StayInSource && prepared.SourceReportsResult)) await ShowHostChoiceAsync("Cannot open this item", "No compatible widget is available for this action.", [], cancellation.Token);
                    return false;
                }
                WidgetPresentationFrame? target = null;
                WidgetPresentationFrame? committedReceiver = null;
                WidgetIntentCompletion? completion = null;
                if (prepared.Kind is WidgetIntentLaunchKind.Widget or WidgetIntentLaunchKind.ChooseHandler)
                {
                    var selected = prepared.Destinations[0].WidgetId;
                    if (prepared.Kind == WidgetIntentLaunchKind.ChooseHandler)
                    {
                        selected = await ShowHostChoiceAsync("Open with", "Choose a widget for this item.",
                            prepared.Destinations.Select(item => new HostDialogChoice(item.WidgetId, item.Name)).ToArray(), cancellation.Token);
                        if (selected is null) return false;
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (prepared.Destinations.Single(item => item.WidgetId == selected).OpenStoppedPage &&
                        session.GetTarget(selected).Descriptor.IsStopped)
                    {
                        if (prepared.Presentation == WidgetIntentPresentation.StayInSource)
                        {
                            if (await ShowHostChoiceAsync("Start widget?", $"You previously stopped {session.GetTarget(selected).Descriptor.Name}. Start it again?",
                                (HostDialogChoice[])[new("start", "Start widget")], cancellation.Token, directDecisionButtons: true) != "start") return false;
                            cancellation.Token.ThrowIfCancellationRequested();
                            await ChangeWidgetStoppedAsync(selected, stopped: false);
                            if (session.GetTarget(selected).Descriptor.IsStopped) return false;
                            // Restart changes the catalogue fingerprint. Re-admit the original displayed action.
                            await session.CancelIntentAsync(prepared);
                            prepared = await Prepare();
                            if (prepared.Kind != WidgetIntentLaunchKind.Widget || prepared.Destinations.Single().WidgetId != selected) return false;
                        }
                        else
                        {
                            await SelectAsync(selected, preserveIntent: true, selectionCancellation: cancellation.Token);
                            return !retired && visible && activeWidget == selected && showingStoppedWidget;
                        }
                    }
                    var destinationPin=pins.OrderByDescending(pin=>ReferenceEquals(pin,pinned))
                        .FirstOrDefault(pin=>pin.WidgetId==selected && pin.IsCurrent && pin.Window.IsVisible &&
                            pin.Selection is not null && pin.Presenter?.CurrentBinding is not null);
                    if (prepared.Presentation == WidgetIntentPresentation.StayInSource)
                    {
                        preparingIntent = true;
                        committedReceiver = await session.PrepareBackgroundReceiverAsync(prepared, selected, cancellation.Token);
                        preparingIntent = false;
                        cancellation.Token.ThrowIfCancellationRequested();
                        backgroundDelivery = (prepared.TicketId!, prepared.SourceWidgetId, committedReceiver);
                        try { completion = await session.CommitIntentAsync(prepared, committedReceiver, cancellation.Token); }
                        finally { backgroundDelivery = null; }
                    }
                    else if (prepared.Presentation == WidgetIntentPresentation.PreferExistingSurface &&
                        prepared.Destinations.Single(item => item.WidgetId == selected).SupportsPassiveDelivery &&
                        destinationPin is {Selection:{ } selection,Presenter.CurrentBinding:{ } binding} pin)
                    {
                        intentPinnedTarget = pin;
                        var projection = session.ResolvePinnedProjection(binding.Frame, pin.LayoutId);
                        completion = await session.CommitPinnedIntentAsync(prepared, selection, projection, cancellation.Token);
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (retired || !visible || !(foreground || staysInSourcePin && PinnedInputActive) || !pins.Contains(pin) || !pin.IsCurrent || !pin.Window.IsVisible) return false;
                        if (completion.RequiresInteraction)
                        {
                            // The receiver already stored this request. Open its
                            // normal presentation without delivering it a second time.
                            if (staysInSourcePin) await ReturnIntentToMainAsync(cancellation.Token);
                            await SelectAsync(selected, preserveIntent: true);
                            cancellation.Token.ThrowIfCancellationRequested();
                        }
                    }
                    else if (prepared.Presentation == WidgetIntentPresentation.PreferExistingSurface &&
                        prepared.Destinations.Single(item => item.WidgetId == selected).SupportsPassiveDelivery &&
                        pinned is { IsCurrent: true, Window.IsVisible: true, Media: { } compact } mediaPin && mediaPin.WidgetId == selected)
                    {
                        intentPinnedTarget = mediaPin;
                        completion = await session.CommitCompactMediaIntentAsync(prepared, compact, cancellation.Token);
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (retired || !visible || !foreground || !ReferenceEquals(pinned, mediaPin)) return false;
                        if (completion.RequiresInteraction) await SelectAsync(selected, preserveIntent: true);
                    }
                    else
                    {
                        await SelectAsync(selected, preserveIntent: true,
                            beforeReveal: async (frame, token) =>
                            {
                                DemandNotificationCurrent();
                                completion = await session.CommitIntentAsync(prepared, frame, token);
                                committedReceiver = frame;
                            },
                            selectionCancellation: cancellation.Token, retainIntentSource: request?.IsPreviewIntent == true);
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (retired || !visible || !foreground || activeWidget != selected || surface?.CurrentBinding is not { } destination)
                            return false;
                        target = destination.Frame;
                    }
                }
                DemandNotificationCurrent();
                completion ??= await session.CommitIntentAsync(prepared, target, cancellation.Token);
                if (completion.FollowUp is { } followUp)
                {
                    prepared = followUp;
                    sourcePin = null;
                    intentPinnedTarget = null;
                    continue;
                }
                var external = completion.ExternalUrl;
                if (completion.Accepted && completion.RequestedPinLayout is { } layout && committedReceiver is { } receiver)
                {
                    var selection = selectionVersion;
                    var opening = visibleSince;
                    bool Current() => !retired && visible && foreground && !switching && !IsMediaFullscreen &&
                        !cancellation.IsCancellationRequested && opening == visibleSince && selection == selectionVersion &&
                        ReferenceEquals(session, owner?.Session) && activeWidget == (prepared.Presentation == WidgetIntentPresentation.StayInSource ? prepared.SourceWidgetId : receiver.Descriptor.Id) &&
                        session.GetState(receiver.Descriptor.Id)?.LastGood is { Descriptor.PinningSupported: true } latest &&
                        latest.Authority.WorkerRun == receiver.Authority.WorkerRun && latest.Authority.SessionGeneration == receiver.Authority.SessionGeneration;
                    await OpenRequestedLayoutAsync(receiver.Descriptor.Id, layout, Current);
                }
                if (!completion.Accepted)
                {
                    if (notificationCurrent is not null || prepared.Presentation == WidgetIntentPresentation.StayInSource && prepared.SourceReportsResult) return false;
                    if (staysInSourcePin) await ReturnIntentToMainAsync(cancellation.Token);
                    if (completion.BrowserFallbackUrl is { } fallback)
                    {
                        if (await ShowHostChoiceAsync("Could not open the link", "The selected widget could not open this page.",
                            (HostDialogChoice[])[new("browser", "Open in default browser")], cancellation.Token, directDecisionButtons:true) == "browser") external = fallback;
                    }
                    else if (completion.Failure == WidgetIntentFailure.FileCapacity)
                        await ShowHostChoiceAsync("Could not attach files", "Too many files are waiting to be shared. Send or remove attachments from existing drafts, then try again. Your drafts were kept.", [], cancellation.Token);
                    else await ShowHostChoiceAsync("Cannot open this item", "The destination is no longer available. Please try again.", [], cancellation.Token);
                }
                if (external is not null && OpenExternalWebPageRequested is { } open)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    // The release-aware native handoff now owns visibility and cancellation.
                    // Its intentional hide must not cancel itself through SetVisible(false).
                    intentCancellation = null;
                    intentPinnedTarget = null;
                    if (!await open(new Uri(external), lifetime.Token) && !retired && visible && foreground)
                        await ShowHostChoiceAsync("Could not open browser", "Windows could not open this page. Please try again.", [], lifetime.Token);
                }
                return completion.Accepted;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested || retired) { }
        catch (Exception error)
        {
            Diagnostics.FrontendFailureLog.Current.Write("widget-intent", error);
            if (prepareNotification is null && !retired && visible && foreground && !cancellation.IsCancellationRequested)
                await ShowHostChoiceAsync("Cannot open this item", "The request could not complete. Please try again.", [], cancellation.Token);
        }
        finally
        {
            preparingIntent = false;
            if (prepared?.TicketId is not null) await session.CancelIntentAsync(prepared);
            if (ReferenceEquals(intentCancellation, cancellation))
            { intentCancellation = null; intentPinnedTarget = null; }
            PublishControllerGuide();
        }
        return false;
    }

    private async Task ReturnIntentToMainAsync(CancellationToken token)
    {
        var acquired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        intentForegroundAcquired = acquired;
        try
        {
            ExitPinnedInteraction(restoreMain: true);
            if (!foreground) await acquired.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
            token.ThrowIfCancellationRequested();
        }
        finally { if (ReferenceEquals(intentForegroundAcquired, acquired)) intentForegroundAcquired = null; }
    }

    private async Task<bool> OpenBrowserExternalAsync(Uri uri, CancellationToken token)
    {
        if (browserExternalPending || retired || !visible || OpenExternalWebPageRequested is not { } open) return false;
        browserExternalPending = true;
        try
        {
            if (PinnedInputActive) await ReturnIntentToMainAsync(token);
            return foreground && await open(uri, token);
        }
        finally { browserExternalPending = false; }
    }

    private Task<string?> ShowHostPreferenceAsync(string title, string message, IReadOnlyList<HostDialogChoice> choices,
        CancellationToken token, PinnedSurface? pinnedOwner = null, string? currentChoiceId = null, string closeLabel = "Back",
        HostPreferencePages? pages = null, double listHeight = 320)
    {
        Task<string?> Open(Action<HostChoiceDialog> configure) =>
            ShowHostChoiceAsync(title, message, choices, token, pinnedOwner: pinnedOwner, configure: configure);
        if (pages is null) return Open(dialog => dialog.ConfigurePreferenceList(currentChoiceId, closeLabel));
        return pages.ChooseAsync(title, message, choices, new(currentChoiceId, closeLabel, ListHeight: listHeight), Open,
            view => !retired && visible && HostChoiceHasForeground && ReferenceEquals(hostChoiceDialog, view) &&
                ReferenceEquals(hostChoicePin, pinnedOwner), token);
    }

    internal async Task ConfirmControllerSwitchAsync(bool sony, Func<ControllerSwitchOperation, uint> request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(30);
        try
        {
            // A hidden cold start may still be attaching its initial widget.
            while (visible && !retired && (!foreground || XamlRoot is null || surface is null))
                await Task.Delay(40, token);
            if (request(ControllerSwitchOperation.Family) == 0) return;
            await ShowHostChoiceAsync("Switch controller?",
                sony ? "Use this DualSense for Exclusive control instead of the disconnected controller?"
                     : "Use this gamepad for Exclusive control instead of the disconnected controller?",
                (HostDialogChoice[])[new("switch", sony ? "Switch controller  (Cross)" : "Switch controller  (A)")],
                token, directDecisionButtons: true, configure: dialog =>
                {
                    dialog.FocusFirstOptionOnOpen = true;
                    dialog.CloseButtonText = sony ? "Cancel  (Circle)" : "Cancel  (B)";
                    ControllerSwitchProgress? progress = null;
                    void Update(ControllerSwitchProgress next)
                    {
                        if (progress == next) return;
                        progress = next;
                        switch (next)
                        {
                            case ControllerSwitchProgress.Active:
                                timer.Stop();
                                dialog.Hide();
                                break;
                            case ControllerSwitchProgress.Switching:
                                dialog.ShowDecisionStatus("Switching controller…",
                                    sony ? "Connecting your DualSense to Exclusive control." : "Connecting your gamepad to Exclusive control.", true);
                                break;
                            case ControllerSwitchProgress.AwaitingRelease:
                                dialog.ShowDecisionStatus("Switching controller…",
                                    "Release the buttons and triggers, then center both sticks.", true);
                                break;
                            default:
                                timer.Stop();
                                dialog.ShowDecisionStatus("Couldn’t switch controller",
                                    "Check the connection and try the overlay shortcut again.", false);
                                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                                break;
                        }
                    }
                    dialog.KeepOpenOnChoice = _ =>
                    {
                        if (!progress.HasValue && !token.IsCancellationRequested && visible && foreground && !retired &&
                            ReferenceEquals(hostChoiceDialog, dialog))
                        {
                            // The 20-second offer deadline no longer applies after confirmation.
                            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                            timer.Interval = TimeSpan.FromMilliseconds(60);
                            Update(request(ControllerSwitchOperation.Accept) != 0
                                ? ControllerSwitchProgress.Switching : ControllerSwitchProgress.Unavailable);
                        }
                        return true;
                    };
                    dialog.Opened += (_, _) =>
                    {
                        if (request(ControllerSwitchOperation.Open) == 0) { timeout.Cancel(); return; }
                        timer.Start();
                    };
                    dialog.Closing += (_, _) => timer.Stop();
                    timer.Tick += (_, _) =>
                    {
                        if (retired || !visible || !foreground || !ReferenceEquals(hostChoiceDialog, dialog))
                        { timeout.Cancel(); return; }
                        if (progress.HasValue)
                        {
                            Update((ControllerSwitchProgress)request(ControllerSwitchOperation.Progress));
                            return;
                        }
                        switch (request(ControllerSwitchOperation.Poll))
                        {
                            case 0: timeout.Cancel(); break;
                            case 2: dialog.CompleteChoice("switch"); break;
                            case 3: timer.Stop(); dialog.Hide(); break;
                        }
                    };
                });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { timer.Stop(); }
    }

    private async Task<string?> ShowHostChoiceAsync(string title, string message, IReadOnlyList<HostDialogChoice> choices, CancellationToken token, string? primaryButtonText = null, bool directDecisionButtons = false, PinnedSurface? pinnedOwner = null,
        Action<HostChoiceDialog>? configure = null)
    {
        // Input ownership is released immediately on pin exit, but WinUI's
        // native modal teardown must finish before another dialog is shown.
        if (!HostChoiceActive && hostChoiceCompletion is { } closing)
            await closing.Task.WaitAsync(token);
        var original = pinnedOwner is null ? surface : pinnedOwner.Presenter;
        bool Current() => pinnedOwner is null ? foreground && ReferenceEquals(surface, original) :
            ReferenceEquals(pinned, pinnedOwner) && pinnedOwner.IsCurrent && PinnedInputActive;
        if (HostChoiceActive || LocalInstallActive || SystemFilePickerOpen || retired || !visible || !Current())
        {
            Diagnostics.FrontendFailureLog.Current.Write("host-choice-rejected", null,
                $"choice={HostChoiceActive} install={LocalInstallActive} picker={SystemFilePickerOpen} retired={retired} visible={visible} owner={Current()}");
            return null;
        }
        var root = pinnedOwner?.Window.AutomationRoot.XamlRoot ?? XamlRoot;
        var originalFocus = FocusManager.GetFocusedElement(root) as Control;
        var originalState = original?.CapturePresentationState();
        var dialog = new HostChoiceDialog(title, message, choices, directDecisionButtons || primaryButtonText is not null && choices.Count==1) { XamlRoot = root };
        dialog.ConstrainMessageViewport(root.Size.Height);
        if (primaryButtonText is not null) dialog.PrimaryButtonText = primaryButtonText;
        dialog.SelectionContextChanged += PublishControllerGuide;
        hostChoiceDialog = dialog;
        if (pinnedOwner is null)
            dialog.Opened += (_, _) =>
            {
                if (visible && foreground && ReferenceEquals(hostChoiceDialog, dialog))
                    DialogMouseSession?.RestoreForDialog();
            };
#if ENABLE_WIDGET_VALIDATION
        AttachValidationInputReplay(dialog);
#endif
        configure?.Invoke(dialog);
        hostChoicePin = pinnedOwner;
        if(pinnedOwner is not null)ActivatePinForHostDialog(pinnedOwner);
        pinnedOwner?.SetInput(false);
        original?.SetPresentationInputEnabled(false);
        original?.SetAutomaticFocusEnabled(false);
        ResetInputPresentation(); PublishControllerGuide();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hostChoiceCompletion = completion;
        try
        {
            using var theme = NativePopupTheme.Dialog(dialog, original ?? pinnedOwner?.Window.AutomationRoot ?? (FrameworkElement)this);
            using var dismiss = token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
            if (!ReferenceEquals(hostChoiceDialog, dialog) || !Current()) return null;
            await dialog.ShowAsync();
            token.ThrowIfCancellationRequested();
            return ReferenceEquals(hostChoiceDialog, dialog) ? dialog.SelectedId : null;
        }
        finally
        {
            dialog.SelectionContextChanged -= PublishControllerGuide;
            if (ReferenceEquals(hostChoiceCompletion, completion)) hostChoiceCompletion = null;
            completion.TrySetResult();
            // Explicit pin exit revokes ownership before Hide's asynchronous
            // teardown. A retired dialog must not clear a newer dialog or
            // restore input/focus after the user has left its pin.
            var ownsDialog = ReferenceEquals(hostChoiceDialog, dialog);
            if (ownsDialog)
            {
                hostChoiceDialog = null;
                hostChoicePin = null;
                ResetInputPresentation(); PublishControllerGuide();
            }
            if (ownsDialog && !retired && visible && Current())
            {
                var enabled = pinnedOwner is not null || MainFocusEnabled;
                if (originalState is not null) original?.RestorePresentationState(originalState);
                pinnedOwner?.SetInput(enabled);
                original?.SetPresentationInputEnabled(enabled);
                original?.SetAutomaticFocusEnabled(enabled);
                if (enabled && originalFocus is { IsLoaded: true, IsEnabled: true } && WithinOriginal(originalFocus))
                    originalFocus.Focus(FocusState.Keyboard);
                // Native dialog teardown can finish focus restoration after
                // ShowAsync completes. Re-enter through the presenter's logical
                // memory instead of relying on a possibly stale Control reference.
                if (expandedBrowser is not null) fullscreenLayer.FocusContent();
                else if (pinnedOwner is not null) pinnedOwner.Enter();
                else if (MainFocusEnabled) original?.Enter(restoreNativeFocus: true);
                else if (!interactive)
                {
                    if (ReferenceEquals(originalFocus, notificationBell)) notificationBell.Focus(FocusState.Keyboard);
                    else FocusTray();
                }
            }
        }

        bool WithinOriginal(DependencyObject node)
        {
            for (var current = node; current is not null; current = Presentation.PresentationLayers.LogicalParent(current))
                if (ReferenceEquals(current, original) || pinnedOwner is not null && ReferenceEquals(current, pinnedOwner.Window.AutomationRoot)) return true;
            return false;
        }
    }

    private void DismissPinnedHostChoice(PinnedSurface pin)
    {
        if (ReferenceEquals(fileBrowserPin,pin)) fileBrowserLifetime?.Cancel();
        if (!ReferenceEquals(hostChoicePin, pin) || hostChoiceDialog is not { } dialog) return;
        hostChoiceDialog = null;
        hostChoicePin = null;
        dialog.ResetController();
        dialog.Hide();
        ResetInputPresentation(); PublishControllerGuide();
    }

    private void HandleHostChoiceButton(HostChoiceDialog dialog, ControllerButton button, ControllerEventPhase phase, bool physicalController = false)
    {
        if (!visible || !HostChoiceHasForeground || !ReferenceEquals(hostChoiceDialog, dialog)) return;
        if (button == ControllerButton.View && phase == ControllerEventPhase.Pressed && hostChoicePin is not null)
            ExitPinnedInteraction(restoreMain: true);
        else dialog.Handle(button, phase, physicalController);
    }

    private bool ReceiveHostChoice(ControllerFrame frame)
    {
        if (hostChoiceDialog is not { } dialog) return false;
        // Recover stale ownership even if a native lifecycle notification was
        // missed. Consume this frame; subsequent input follows normal routing.
        if (hostChoicePin is { } pin && (!visible || !HostChoiceHasForeground))
        { DismissPinnedHostChoice(pin); return true; }
        heldAction.Reset(); rightStick.Reset();
        shellGestures.ReleaseDigitalButtons(frame);
        var admission = dialog.ControllerAdmission.Observe(frame, visible && HostChoiceHasForeground);
        if (admission == Input.DialogControllerAdmissionResult.Unavailable) dialog.ResetController();
        // A deliberate controller gesture takes hover ownership back from
        // a previously moved mouse. Idle frames and repeats cannot steal it.
        if (admission == Input.DialogControllerAdmissionResult.Ready && hostChoicePin is null &&
            (frame.PressedButtons != 0 || frame.StickNavigation.Phase == NavigationPhase.Pressed ||
             frame.DpadNavigation.Phase == NavigationPhase.Pressed) &&
            DialogMouseSession is { WaitingForMovement: false } mouse)
        {
            try { mouse.Begin(); }
            catch (Exception error)
            {
                mouse.End();
                Diagnostics.FrontendFailureLog.Current.Write("overlay-mouse", error);
            }
        }
        if (identifyButton is not null && (admission == Input.DialogControllerAdmissionResult.Ready || frame.Connected == 0) &&
            identifyButton(frame)) return true;
        if (admission != Input.DialogControllerAdmissionResult.Ready) return true;
        dialog.SampleScroll(frame.State.RightThumbX, frame.State.RightThumbY, Environment.TickCount64);
        var direction = frame.DpadNavigation.Phase != NavigationPhase.None ? frame.DpadNavigation : frame.StickNavigation;
        var next = direction.Direction switch
        {
            NavigationDirection.Left => FocusNavigationDirection.Left, NavigationDirection.Right => FocusNavigationDirection.Right,
            NavigationDirection.Up => FocusNavigationDirection.Up, NavigationDirection.Down => FocusNavigationDirection.Down,
            _ => FocusNavigationDirection.None,
        };
        if (direction.Phase != NavigationPhase.None && next != FocusNavigationDirection.None) dialog.MoveFocus(next, direction.Phase == NavigationPhase.Repeated);
        foreach (var (mask, button) in Buttons)
        {
            if ((frame.PressedButtons & mask) != 0) { shellGestures.Claim(button); HandleHostChoiceButton(dialog, button, ControllerEventPhase.Pressed, physicalController: true); }
            if ((frame.ReleasedButtons & mask) != 0) HandleHostChoiceButton(dialog, button, ControllerEventPhase.Released);
        }
        return true;
    }
}
