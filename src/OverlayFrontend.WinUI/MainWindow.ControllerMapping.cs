using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WindowsWindowActivation;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    private readonly WindowsTaskWindowActivation mappingWindows = new();
    private ControllerProfileStore? mappingStore;
    private ControllerProfiles layouts = ControllerProfiles.Empty;
    private TaskWindowTarget? mappingWindow;
    private BridgeMappingTarget mappingContext = new(null, null, null, null, false);
    private long mappingExchange;
    private bool acceptedMap;
    private string? appliedAppKey;
    private BackgroundWindowEvent? mappingEvent;
    private nint mappingHook, announcedForeground;
    private bool mappingQueued, mappingWarning, mappingOverlay, mappingActive;
    private long mappingRead, mappingObservation;
    private Guid? appliedProfile;
    // Native output is cleared defensively between windows and on overlay
    // return. Only compare profiles confirmed for a verified foreground app.
    private Guid? confirmedProfile;
    private Guid appliedRevision;

    private void InitializeMapping(OverlayShellPage page, string settingsRoot)
    {
        mappingStore = new(new(settingsRoot));
        input!.ExclusiveControlActivated += () =>
        {
            // A reconnect can retain the native map. Revalidate the existing
            // selection synchronously, including a switch to an unlinked app.
            mappingActive = true;
            if (!mappingOverlay && mappingHook != 0) ReconcileMapping(page);
            else ApplyLayout(null);
            _ = RefreshProfilesAsync(page);
        };
        input.ExclusiveControlPaused += _ => SetMappingControl(false);
        input.MappingAvailabilityChanged += SetMappingControl;
        input.VisibilityForMapping += shown => SetMappingVisibility(page, shown);
        page.BridgeReady += () => { if (mappingOverlay) _ = ExchangeMappingAsync(page); };
        page.MappingSelectionChanged += () =>
        {
            if (mappingActive && !cleanupStarted) _ = RefreshProfilesAsync(page);
        };
        page.MappingRetryRequested = () =>
        {
            ObserveMappingTarget(foregroundReturnTarget, page, force: true);
            return ExchangeMappingAsync(page);
        };
    }

    private void SetMappingVisibility(OverlayShellPage page, bool shown)
    {
        if (mappingStore is null || cleanupStarted || shown == mappingOverlay) return;
        mappingOverlay = shown;
        announcedForeground = 0;
        ++mappingObservation;
        if (shown)
        {
            // The foreground return path already validated and captured
            // the window before activation. Never use WidgetRail itself.
            ObserveMappingTarget(foregroundReturnTarget, page, force: true);
            _ = ExchangeMappingAsync(page);
        }
        else
        {
            // The owner will reopen gameplay only after release. Clear
            // the previous destination before Windows activates another.
            ApplyLayout(null);
            // Retire a displayed ticket even if Exclusive control is off.
            _ = ExchangeMappingAsync(page);
            _ = RefreshProfilesAsync(page);
        }
    }

    private void SetMappingControl(bool enabled)
    {
        if (cleanupStarted || mappingActive == enabled) return;
        mappingActive = enabled;
        if (enabled && RootFrame.Content is OverlayShellPage page)
        {
            _ = RefreshProfilesAsync(page);
            return;
        }
        ++mappingRead;
        acceptedMap = false;
        appliedProfile = null;
        if (RootFrame.Content is OverlayShellPage shell)
        {
            shell.ShowControllerProfile(null, null);
            if (mappingOverlay) _ = ExchangeMappingAsync(shell);
        }
        StopMappingObservation();
    }

    private async Task ExchangeMappingAsync(OverlayShellPage page)
    {
        var sequence = ++mappingExchange;
        var context = mappingOverlay ? mappingContext : new BridgeMappingTarget(null, null, null, null, false);
        var confirmed = mappingOverlay && mappingActive && acceptedMap && input?.HasActiveExclusiveController == true &&
            appliedRevision == layouts.Revision &&
            (layouts.Mode != ControllerMappingMode.Auto || layouts.Assignments.IsEmpty || appliedAppKey == context.Key) &&
            appliedProfile == layouts.Resolve(context.Key)?.Id;
        var reply = await page.ExchangeMappingAsync(context with
        {
            Observation = sequence,
            AppliedProfile = confirmed ? appliedProfile ?? Guid.Empty : null,
            AppliedRevision = confirmed ? appliedRevision : null,
            PlayStation = Presentation.WidgetControllerPrompts.PlayStation,
        });
        if (cleanupStarted || sequence != mappingExchange) return;
        if (reply is null) page.ShowControllerProfile(null, null);
        else UpdateProfileTile(page);
    }

    // The overlay tile previews the saved return layout, never a draft.
    private void UpdateProfileTile(OverlayShellPage page)
    {
        if (!mappingActive || !mappingOverlay || input?.HasActiveExclusiveController != true)
        {
            page.ShowControllerProfile(null, null);
            return;
        }
        var profile = layouts.Resolve(mappingContext.Key);
        page.ShowControllerProfile(layouts.DisplayName(profile), layouts.Mode == ControllerMappingMode.Auto ? mappingContext.Name : null);
    }

    private async Task RefreshProfilesAsync(OverlayShellPage page)
    {
        if (!mappingActive || mappingStore is not { } store) return;
        var generation = ++mappingRead;
        try
        {
            var loaded = await Task.Run(() => store.LoadAsync());
            if (cleanupStarted || generation != mappingRead) return;
            layouts = loaded;
            UpdateProfileTile(page);
            if (layouts.Mode == ControllerMappingMode.Default ||
                layouts.Mode == ControllerMappingMode.Auto && layouts.Assignments.IsEmpty)
            {
                var announce = layouts.Mode == ControllerMappingMode.Auto && confirmedProfile.HasValue;
                StopMappingObservation();
                if (ApplyLayout(null) && announce && !mappingOverlay && input?.HasActiveExclusiveController == true &&
                    mappingWindow is { } last && mappingWindows.IsTargetForeground(last) && mappingContext.Name is { } app)
                    page.NotifyAutomaticLayout(null, app, () => !cleanupStarted && !mappingOverlay && mappingActive &&
                        mappingRead == generation && input?.HasActiveExclusiveController == true &&
                        mappingWindows.IsTargetForeground(last));
                return;
            }
            if (mappingHook == 0)
            {
                // Same foreground notification as the browser dialog observer.
                // Callback is rooted and delivered on the dispatcher thread.
                mappingEvent ??= (hook, _, window, _, _, _, _) =>
                {
                    if (mappingHook != hook || cleanupStarted || mappingOverlay) return;
                    announcedForeground = window;
                    if (mappingQueued) return;
                    mappingQueued = DispatcherQueue.TryEnqueue(() =>
                    {
                        mappingQueued = false;
                        if (!cleanupStarted && mappingHook == hook) ReconcileMapping(page);
                    });
                };
                mappingHook = SetWinEventHook(3, 3, 0, mappingEvent, 0, 0, 0);
            }
            if (mappingHook == 0) { MappingFailed(page); return; }
            ReconcileMapping(page);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformSettingsException)
        {
            if (cleanupStarted || generation != mappingRead) return;
            layouts = ControllerProfiles.Empty;
            page.ShowControllerProfile(null, null);
            StopMappingObservation();
            ApplyLayout(null);
            page.MappingUnavailable(false);
        }
    }

    private void ReconcileMapping(OverlayShellPage page, bool settled = false)
    {
        if (cleanupStarted || mappingOverlay || !mappingActive || mappingHook == 0) return;
        var observation = ++mappingObservation;
        // EVENT_SYSTEM_FOREGROUND can precede the new foreground HWND.
        // The old app may still be a perfectly valid target. Withdraw its
        // automatic map without announcing a profile change during the gap.
        if (announcedForeground != 0 && DesktopDockEdge.GetForegroundWindow() != announcedForeground)
        {
            if (layouts.Mode == ControllerMappingMode.Auto) ApplyLayout(null);
            _ = ConfirmMappingForegroundAsync(page, observation);
            return;
        }
        announcedForeground = 0;
        if (mappingWindows.IsOverlayForeground || nativeBrowserDialog?.HasForeground == true)
        {
            ApplyLayout(null);
            return;
        }
        var window = mappingWindows.CaptureForegroundTarget();
        if (window is not null && page.OwnsBrowserUiProcess(window.ProcessId))
        {
            ApplyLayout(null);
            return;
        }
        if (window != mappingWindow && layouts.Mode == ControllerMappingMode.Auto) ApplyLayout(null);
        ObserveMappingTarget(window, page);
        if (window is null || !mappingWindows.IsTargetForeground(window) ||
            mappingContext.Key is null && layouts.Mode == ControllerMappingMode.Auto)
        {
            ApplyLayout(null);
            if (settled) MappingFailed(page);
            else _ = RecheckUncertainTargetAsync(page, observation);
            return;
        }
        mappingWarning = false;
        var profile = layouts.Resolve(mappingContext.Key);
        if (!ApplyLayout(profile)) return;
        appliedAppKey = mappingContext.Key;
        if (confirmedProfile == profile?.Id) return;
        var selected = profile?.Id;
        confirmedProfile = selected;
        // While waiting, stage the selection without announcing it on reconnect.
        // Late notification callbacks must still refer to this app and revision.
        if (layouts.Mode == ControllerMappingMode.Auto && mappingContext.Name is { } app &&
            input?.HasActiveExclusiveController == true)
        {
            var revision = layouts.Revision;
            page.NotifyAutomaticLayout(layouts.DisplayName(profile), app, () =>
                !cleanupStarted && mappingActive && !mappingOverlay && layouts.Revision == revision &&
                confirmedProfile == selected && appliedProfile == selected && acceptedMap &&
                input?.HasActiveExclusiveController == true && mappingWindows.IsTargetForeground(window));
        }
    }

    private async Task ConfirmMappingForegroundAsync(OverlayShellPage page, long observation)
    {
        // Bound the wait to the same 400 ms as an unidentified target. A
        // superseding event, overlay visit or disabled hook invalidates it.
        var deadline = Environment.TickCount64 + 400;
        do
        {
            await Task.Delay(16);
            if (observation != mappingObservation || cleanupStarted || mappingQueued) return;
        }
        while (Environment.TickCount64 < deadline && DesktopDockEdge.GetForegroundWindow() != announcedForeground);

        // The notification is only a hint. Resolve the actual window and
        // verify the process even after the deadline or a cancelled switch.
        announcedForeground = 0;
        ReconcileMapping(page);
    }

    private async Task RecheckUncertainTargetAsync(OverlayShellPage page, long observation)
    {
        await Task.Delay(400);
        if (observation == mappingObservation) ReconcileMapping(page, settled: true);
    }

    private void ObserveMappingTarget(TaskWindowTarget? window, OverlayShellPage page, bool force = false)
    {
        if (!force && window is not null && window == mappingWindow && mappingContext.Key is not null &&
            mappingWindows.IsCurrent(window)) return;
        var app = window is null || page.OwnsBrowserUiProcess(window.ProcessId)
            ? null : mappingWindows.ResolveControllerApplication(window);
        if (!force && app is not null && window == mappingWindow && app.Key == mappingContext.Key) return;
        mappingWindow = window;
        mappingContext = app is null ? new(null, null, null, null, true) :
            new(Guid.NewGuid(), app.Key, app.DisplayName, null, false);
    }

    private void MappingFailed(OverlayShellPage page)
    {
        if (ApplyLayout(null)) confirmedProfile = null;
        if (mappingWarning || input?.HasActiveExclusiveController != true) return;
        mappingWarning = true;
        input?.TraceInput("Controller mapping notice: foreground identity unavailable");
        page.MappingUnavailable(true);
    }

    private bool ApplyLayout(ControllerProfile? profile)
    {
        if (acceptedMap && appliedProfile == profile?.Id && layouts.Revision == appliedRevision) return true;
        acceptedMap = input?.ApplyGameplayMap(profile?.Layout) == true;
        if (!acceptedMap) return false;
        appliedAppKey = null;
        appliedProfile = profile?.Id;
        appliedRevision = layouts.Revision;
        return true;
    }

    private void StopMappingObservation()
    {
        confirmedProfile = null;
        announcedForeground = 0;
        ++mappingObservation;
        if (mappingHook != 0) { UnhookWinEvent(mappingHook); mappingHook = 0; }
    }
}
