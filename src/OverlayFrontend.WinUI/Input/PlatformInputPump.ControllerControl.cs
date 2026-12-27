using WidgetRail.OverlayPlatformClient;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Input;

internal sealed partial class PlatformInputPump
{
    internal event Action<bool>? MappingAvailabilityChanged;
    internal event Action<bool>? VisibilityForMapping;
    internal bool ApplyGameplayMap(ControllerLayout? layout)
    {
        if (closed || session is null || controllerRecoveryBlocked) return false;
        return session.SetGameplayMap(layout?.Compile() ?? Array.Empty<ushort>());
    }

    private readonly ControllerControlPreference controllerPreference = new();
    private bool controllerRecoveryBlocked;
    private PlatformControllerOutput appliedOutput;
    private Task controllerInitialization = Task.CompletedTask;
    private Func<Task<ControllerSettings>>? loadControllerSettings;
    private ControllerSettings? lastControllerSettings;
    private XboxModeMonitor? xboxMonitor;
    private bool xboxMode;
    private int preferenceVersion;

    private void RefreshXboxMode()
    {
        if (!closed && xboxMonitor is not null) SetXboxMode(xboxMonitor.Active);
    }

    // Called on the same dispatcher as the preference exchange and input owner.
    // Sleep retains the HidHide policy. Xbox mode must release it completely.
    internal void SetXboxMode(bool active)
    {
        if (closed || xboxMode == active) return;
        xboxMode = active;
        diagnostics.Write($"Xbox mode active={active}");
        if (lastControllerSettings is not { ExclusiveControl: true } saved) return;
        if (!active && controllerPreference.PausedForXboxMode && loadControllerSettings != null)
        {
            // The user may just have switched off while the broker's next
            // report is pending. Re-read even if the service never started.
            _ = LoadControllerSettingsAsync();
        }
        else ApplyControllerControlPreference(saved);
    }

    internal void SetControllerSuspended(bool suspended)
    {
        if (closed) return;
        if (!suspended) RefreshXboxMode();
        Guard(() => session?.SetControllerSuspended(suspended));
    }

    internal void InitializeControllerSettings(Func<Task<ControllerSettings>> load, Task<ControllerSettings>? initial = null)
    {
        if (loadControllerSettings != null) throw new InvalidOperationException("Controller startup settings already initialized.");
        loadControllerSettings = load;
        if (nativeBackend is OverlayPlatformNative)
        {
            xboxMonitor = XboxModeMonitor.Subscribe(() => TryEnqueue(RefreshXboxMode), diagnostics.Write);
            if (xboxMonitor != null) diagnostics.Write($"Xbox mode monitoring active={xboxMonitor.Active}");
            RefreshXboxMode();
        }
        controllerInitialization = LoadControllerSettingsAsync(initial);
    }

    private async Task LoadControllerSettingsAsync(Task<ControllerSettings>? initial = null)
    {
        var version = ++preferenceVersion;
        try
        {
            var preference = await (initial ?? loadControllerSettings!());
            if (!closed && version == preferenceVersion)
            {
                Diagnostics.StartupTiming.Mark("controller-configuring");
                ApplyControllerControlPreference(preference);
                Diagnostics.StartupTiming.Mark("controller-setup-returned");
            }
        }
        catch (Exception error)
        {
            if (!closed) diagnostics.Write($"Controller preference unavailable: {error.GetType().Name}");
        }
    }

    internal async Task<ControllerControlStatus> ReadControllerControlAsync(CancellationToken token)
    {
        if (closed || session is null) return ControllerControlStatus.Unavailable;
        // Persisted control/shortcut intent applies on resident startup, even
        // while the lazy widget service is still unopened. Its reply must not
        // race a newer broker preference back into an older revision.
        await controllerInitialization.WaitAsync(token);
        if (closed || session is null) return ControllerControlStatus.Unavailable;
        // This static native query only inspects prerequisites. Keep driver/service
        // discovery off the UI thread and outside the session's input lifetime lock.
        var prerequisites = await Task.Run(nativeBackend.ControllerPrerequisites, token);
        if (closed || session is null || token.IsCancellationRequested) return ControllerControlStatus.Unavailable;
        var state = session.ControllerControlState;
        return new(state switch
        {
            PlatformControllerControlState.Off when controllerPreference.PausedForXboxMode => ControllerControlState.PausedForXboxMode,
            PlatformControllerControlState.Off => ControllerControlState.Off,
            PlatformControllerControlState.Starting => ControllerControlState.Starting,
            PlatformControllerControlState.Active => ControllerControlState.Active,
            PlatformControllerControlState.WaitingForController => ControllerControlState.WaitingForController,
            PlatformControllerControlState.RecoveryRequired => ControllerControlState.RecoveryRequired,
            PlatformControllerControlState.Failed => ControllerControlState.Failed,
            _ => ControllerControlState.Unavailable,
        }, (prerequisites & 1) != 0, (prerequisites & 2) != 0, (prerequisites & 4) != 0)
        {
            SelectedController = state == PlatformControllerControlState.Active ? session.SelectedControllerKey : null,
            ViiperSupported = (prerequisites & (uint)PlatformControllerPrerequisites.ViiperSupported) != 0,
            ViiperReady = (prerequisites & (uint)PlatformControllerPrerequisites.ViiperReady) != 0,
            UsingViiper = appliedOutput is PlatformControllerOutput.ViiperXbox360 or PlatformControllerOutput.ViiperDualSense,
            UsingDualSense = appliedOutput == PlatformControllerOutput.ViiperDualSense,
        };
    }

    private void ResetControllerOwnership()
    {
        if (session is null) return;
        inputOwnership.Reset();
        shortcutConsumed = false;
        if (controllerRecoveryBlocked) navigationTimer.Stop();
        else
        {
            session.SetWindowState(visible, IsForegroundProcess());
            if (visible) { session.PrimeController(IsForegroundProcess(), Now); navigationTimer.Start(); }
        }
        UpdateGuidePolling();
    }

    internal void ApplyControllerControlPreference(ControllerSettings settings) => Guard(() =>
    {
        if (session is null) return;
        ++preferenceVersion;
        lastControllerSettings = settings;
        var wasRecoveryBlocked = controllerRecoveryBlocked;
        var result = controllerPreference.Apply(settings, enabled =>
        {
            // Output changes alone do not increment the enablement revision.
            // Re-resolve Automatic only on an explicit start, never on reconnect.
            var output = PlatformControllerOutput.Off;
            if (enabled)
            {
                var useViiper = settings.Backend == ControllerBackend.Viiper ||
                    settings.Emulation == EmulatedController.DualSense ||
                    settings.Backend == ControllerBackend.Automatic &&
                    (session.ControllerPrerequisites & PlatformControllerPrerequisites.ViiperReady) != 0;
                output = settings.ResolveOutput(true, useViiper) switch
                {
                    ControllerOutputRoute.ViiperDualSense => PlatformControllerOutput.ViiperDualSense,
                    ControllerOutputRoute.ViiperXbox360 => PlatformControllerOutput.ViiperXbox360,
                    ControllerOutputRoute.ViGEmXbox360 => PlatformControllerOutput.ViGEmXbox360,
                    _ => throw new InvalidOperationException("Unsupported controller output.")
                };
            }
            var accepted = session.SetExclusiveControl(output, enabled ? settings.PreferredController : null);
            if (accepted) appliedOutput = output;
            MappingAvailabilityChanged?.Invoke(accepted && enabled);
            return accepted;
        }, xboxMode, controllerRecoveryBlocked || session.ControllerControlState is
            PlatformControllerControlState.Failed or PlatformControllerControlState.RecoveryRequired);
        controllerRecoveryBlocked = session.ControllerControlState == PlatformControllerControlState.RecoveryRequired;
        if (result is not null || wasRecoveryBlocked != controllerRecoveryBlocked)
        {
            Diagnostics.StartupTiming.Mark($"controller-state-{session.ControllerControlState}");
            ResetControllerOwnership();
            diagnostics.Write($"Exclusive control requested={settings.ExclusiveControl} revision={settings.Revision} accepted={result} state={session.ControllerControlState} xboxPaused={controllerPreference.PausedForXboxMode}");
        }
        if (!controllerRecoveryBlocked) ApplyControllerSettings(settings);
    });
}
