using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WindowsWindowActivation;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    private readonly WindowsTaskWindowActivation mappingWindows = new();
    private ControllerProfileStore? mappingStore;
    private ControllerProfiles layouts = ControllerProfiles.Empty;
    private TaskWindowTarget? mappingWindow;
    private BridgeMappingTarget mappingContext = new(null, null, null, null, false);
    private BridgeMappingSelection? manualLayout;
    private BackgroundWindowEvent? mappingEvent;
    private nint mappingHook;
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
            _ = RefreshProfilesAsync(page, false);
        };
        input.ExclusiveControlPaused += _ => SetMappingControl(false);
        input.MappingAvailabilityChanged += SetMappingControl;
        input.VisibilityForMapping += shown =>
        {
            if (cleanupStarted || shown == mappingOverlay) return;
            mappingOverlay = shown;
            if (shown)
            {
                // The foreground return path already validated and captured
                // the window before activation. Never use WidgetRail itself.
                ObserveMappingTarget(foregroundReturnTarget, page);
                _ = ExchangeMappingAsync(page);
            }
            else
            {
                // The owner will reopen gameplay only after release. Clear
                // the previous destination before Windows activates another.
                ApplyLayout(null);
                _ = RefreshProfilesAsync(page, true);
            }
        };
        page.BridgeReady += () => { if (mappingOverlay) _ = ExchangeMappingAsync(page); };
        page.MappingSelectionChanged += () =>
        {
            if (mappingActive && mappingOverlay && !cleanupStarted) _ = RefreshProfilesAsync(page, true);
        };
        page.MappingRetryRequested = () =>
        {
            ObserveMappingTarget(foregroundReturnTarget, page, force: true);
            return ExchangeMappingAsync(page);
        };
    }

    private void SetMappingControl(bool enabled)
    {
        if (cleanupStarted || mappingActive == enabled) return;
        mappingActive = enabled;
        if (enabled && RootFrame.Content is OverlayShellPage page)
        {
            _ = RefreshProfilesAsync(page, false);
            return;
        }
        ++mappingRead;
        manualLayout = null;
        appliedProfile = null;
        if (RootFrame.Content is OverlayShellPage shell) shell.ShowControllerProfile(null, null);
        StopMappingObservation();
    }

    private async Task ExchangeMappingAsync(OverlayShellPage page)
    {
        var context = mappingContext;
        var selection = await page.ExchangeMappingAsync(context with { AppliedProfile = appliedProfile, PlayStation = Presentation.WidgetControllerPrompts.PlayStation });
        if (cleanupStarted || context != mappingContext) return;
        if (selection is null)
        {
            page.ShowControllerProfile(null, null);
            return;
        }
        manualLayout = selection.DesktopSession.HasValue ||
            selection.Ticket.HasValue && selection.Ticket == context.Ticket ? selection : null;
        UpdateProfileTile(page);
    }

    // Gameplay output is neutral while the overlay owns input. Show the
    // selected return layout, never the unsaved profile open for editing.
    private void UpdateProfileTile(OverlayShellPage page)
    {
        if (!mappingActive || !mappingOverlay || input?.HasActiveExclusiveController != true)
        {
            page.ShowControllerProfile(null, null);
            return;
        }
        var selected = manualLayout?.Revision == layouts.Revision ? manualLayout : null;
        var desktop = selected?.DesktopSession;
        var manual = selected?.Ticket == mappingContext.Ticket ? selected?.ProfileId : null;
        var profile = (desktop ?? manual) is { } id ? layouts.Items.FirstOrDefault(p => p.Id == id) :
            layouts.AutomaticFor(mappingContext.Key);
        page.ShowControllerProfile(profile?.Name, desktop.HasValue ? null : mappingContext.Name);
    }

    private async Task RefreshProfilesAsync(OverlayShellPage page, bool leaving)
    {
        if (!mappingActive || mappingStore is not { } store) return;
        var generation = ++mappingRead;
        try
        {
            if (leaving) await ExchangeMappingAsync(page);
            if (generation != mappingRead || cleanupStarted) return;
            var loaded = await Task.Run(() => store.LoadAsync());
            if (cleanupStarted || generation != mappingRead) return;
            layouts = loaded;
            UpdateProfileTile(page);
            if (layouts.Items.Length == 0)
            {
                StopMappingObservation();
                ApplyLayout(null);
                return;
            }
            if (mappingHook == 0)
            {
                // Same foreground notification as the browser dialog observer.
                // Callback is rooted and delivered on the dispatcher thread.
                mappingEvent ??= (hook, _, _, _, _, _, _) =>
                {
                    if (mappingHook != hook || cleanupStarted || mappingQueued || mappingOverlay) return;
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
        if (mappingWindows.IsOverlayForeground || nativeBrowserDialog?.HasForeground == true) return;
        var window = mappingWindows.CaptureForegroundTarget();
        if (window is not null && page.OwnsBrowserUiProcess(window.ProcessId)) return;
        // Only an explicit all-apps selection follows the user between windows.
        // The same session scope applies to controller and desktop profiles.
        if (manualLayout is { DesktopSession: { } desktop } selectedDesktop &&
            selectedDesktop.Revision == layouts.Revision &&
            layouts.Items.FirstOrDefault(p => p.Id == desktop) is { } global)
        {
            if (ApplyLayout(global)) confirmedProfile = desktop;
            return;
        }
        if (window != mappingWindow) ApplyLayout(null);
        ObserveMappingTarget(window, page);
        if (mappingContext.Key is null || window is null || !mappingWindows.IsTargetForeground(window))
        {
            ApplyLayout(null);
            if (settled) MappingFailed(page);
            else _ = RecheckUncertainTargetAsync(page, observation);
            return;
        }
        mappingWarning = false;
        var manualId = manualLayout is { } manual && manual.Ticket == mappingContext.Ticket &&
            manual.Revision == layouts.Revision ? manual.ProfileId : null;
        var profile = manualId is { } id ? layouts.Items.FirstOrDefault(p => p.Id == id)
            : layouts.AutomaticFor(mappingContext.Key);
        if (!ApplyLayout(profile) || confirmedProfile == profile?.Id) return;
        var selected = profile?.Id;
        confirmedProfile = selected;
        // Keep the map and comparison baseline current during a disconnect.
        // Never announce a waiting profile or replay it on reconnect. Recheck
        // at delivery because notification preferences can load asynchronously.
        if (manualId is null && mappingContext.Name is { } app && input?.HasActiveExclusiveController == true)
            page.NotifyAutomaticLayout(profile?.Name, app, () =>
                !cleanupStarted && mappingActive && confirmedProfile == selected && appliedProfile == selected &&
                input?.HasActiveExclusiveController == true);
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
        if (app is not null && window == mappingWindow && app.Key == mappingContext.Key) return;
        mappingWindow = window;
        if (manualLayout?.DesktopSession is null) manualLayout = null;
        mappingContext = app is null ? new(null, null, null, null, true) :
            new(Guid.NewGuid(), app.Key, app.DisplayName, null, false);
    }

    private void MappingFailed(OverlayShellPage page)
    {
        if (ApplyLayout(null)) confirmedProfile = null;
        if (mappingWarning || input?.HasActiveExclusiveController != true) return;
        mappingWarning = true;
        page.MappingUnavailable(true);
    }

    private bool ApplyLayout(ControllerProfile? profile)
    {
        if (appliedProfile == profile?.Id && (profile is null || layouts.Revision == appliedRevision)) return true;
        if (input?.ApplyGameplayMap(profile?.Layout) != true) return false;
        appliedProfile = profile?.Id;
        appliedRevision = layouts.Revision;
        return true;
    }

    private void StopMappingObservation()
    {
        confirmedProfile = null;
        ++mappingObservation;
        if (mappingHook != 0) { UnhookWinEvent(mappingHook); mappingHook = 0; }
    }
}
