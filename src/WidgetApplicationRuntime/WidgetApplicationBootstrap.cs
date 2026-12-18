using WidgetRail.WidgetSdk;

namespace WidgetRail.WidgetRuntime;

/// <summary>
/// Static worker bootstrap shared by packaged native workers and approved
/// full-access applications. The host selects the isolation policy before
/// launch. Both routes use the authenticated, permission-checked broker.
/// </summary>
public static class WidgetApplicationBootstrap
{
    public static Task<int> RunAsync(string[] args, Func<Widget> widgetFactory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(widgetFactory);
        return RunAsync(args, _ => widgetFactory(), cancellationToken);
    }

    public static Task<int> RunAsync(
        string[] args,
        Func<WidgetHostServices, Widget> widgetFactory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(widgetFactory);
        return RunCoreAsync(args, (services, _) => widgetFactory(services), cancellationToken);
    }

    /// <summary>Reports only named enum constants to the worker's bounded, process-local diagnostic log.</summary>
    public static Task<int> RunWithDiagnosticsAsync<TFailure>(
        string[] args, Func<WidgetHostServices, Action<TFailure>, Widget> widgetFactory,
        CancellationToken cancellationToken = default) where TFailure : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(widgetFactory);
        return RunCoreAsync(args, (services, diagnostics) =>
            widgetFactory(services, code => diagnostics?.RecordApplicationFailure(code)), cancellationToken);
    }

    private static async Task<int> RunCoreAsync(string[] args,
        Func<WidgetHostServices, WidgetWorkerDiagnosticLog?, Widget> widgetFactory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(widgetFactory);
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            shutdown.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        var diagnostics = WidgetWorkerDiagnosticLog.TryCreate(args);
        var startupPhase = "arguments";
        try
        {
            var launch = WidgetWorkerLaunchArguments.Parse(args);
            startupPhase = "capability";
            await using var connection = await WorkerCapabilityConnection.ConnectAsync(launch.Broker, shutdown.Token).ConfigureAwait(false);
            startupPhase = "factory";
            var services = new WidgetHostServices(connection.Client);
            var widget = widgetFactory(services, diagnostics) ?? throw new InvalidOperationException(
                "The widget factory returned no widget.");
            startupPhase = "session";
            await new WidgetWorkerServer(
                    widget,
                    launch.WidgetInstanceId,
                    launch.WidgetPipeName,
                    launch.MaximumMessageBytes,
                    hostServices: services,
                    sessionNonce: launch.SessionNonce,
                    diagnostics: diagnostics)
                .RunAsync(shutdown.Token).ConfigureAwait(false);
            return 0;
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            return 0;
        }
        catch (ArgumentException)
        {
            diagnostics?.RecordRuntimeFailure(startupPhase == "session" ? "worker-session" : $"startup-{startupPhase}", "invalid_arguments");
            Console.Error.WriteLine(
                "Community application failed (invalid_arguments): Host launch arguments are invalid.");
            return 1;
        }
        catch (Exception exception)
        {
            if (startupPhase == "session") diagnostics?.RecordSessionFailure(exception);
            else diagnostics?.RecordStartupFailure(startupPhase, exception);
            Console.Error.WriteLine(
                "Community application failed: The overlay session could not be started.");
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

}
