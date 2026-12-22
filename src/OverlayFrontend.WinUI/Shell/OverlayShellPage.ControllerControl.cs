using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    internal Func<CancellationToken, Task<ControllerControlStatus>>? ControllerControlStatusRequested { get; set; }
    internal event Action<ControllerSettings>? ControllerControlPreferenceReceived;
    private Task? controllerControlPump;
    internal event Action? MappingSelectionChanged;
    private void ControllerMappingChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!retired && ReferenceEquals(sender, owner?.Session)) MappingSelectionChanged?.Invoke();
    });

    internal Func<Task>? MappingRetryRequested { get; set; }

    internal void MappingUnavailable(bool foreground) =>
        _ = ShowHostNoticeAsync(foreground
            ? "Default controls active. Choose the game in Task Switcher."
            : "Default controls active. Check your saved controller profiles.",
            "controller-mapping", foreground ? "Can’t identify the app" : "Controller profiles unavailable");

    private const string ControllerMapperId = "controller-mapper";
    private Task<BridgeMappingSelection?>? mappingPublication;

    internal Task<BridgeMappingSelection?> ExchangeMappingAsync(BridgeMappingTarget target) =>
        mappingPublication = PublishMappingAsync(target);

    private async Task<BridgeMappingSelection?> PublishMappingAsync(BridgeMappingTarget target)
    {
        if (retired || owner is null) return null;
        try
        {
#if ENABLE_WIDGET_VALIDATION
            if (mappingDeliveryForValidation is { } delivery) await delivery.WaitAsync(lifetime.Token);
#endif
            return await owner.Session.ExchangeMappingTargetAsync(target, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return null; }
        catch (Exception error)
        {
            if (!retired) Diagnostics.FrontendFailureLog.Current.Write("controller-mapping-context", error);
            return null;
        }
    }

    private async Task PumpControllerControlAsync()
    {
        // One ordered report/reply/apply cycle, including while the shell is
        // hidden. No visible-frame polling or action replay is involved.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                var status = await ControllerControlStatusRequested!(lifetime.Token);
                if (retired) return;
                var preference = await owner!.Session.ExchangeControllerControlAsync(status, lifetime.Token);
                if (retired) return;
                ControllerControlPreferenceReceived?.Invoke(preference);
            } while (await timer.WaitForNextTickAsync(lifetime.Token));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!retired) Diagnostics.FrontendFailureLog.Current.Write("controller-control-exchange", error);
            // The broker expires readiness after five seconds. Do not fabricate
            // a successful state or retry/replay a partially completed exchange.
        }
    }
}
