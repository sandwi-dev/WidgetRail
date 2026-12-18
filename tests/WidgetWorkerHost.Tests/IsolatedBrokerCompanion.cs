using WidgetRail.PlatformBroker;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;

internal sealed class IsolatedBrokerCompanion : IWidgetProcessCompanionSession
{
    private readonly BrokerPipeServer _server;

    public IsolatedBrokerCompanion(
        BrokerWidgetIdentity identity,
        ConsentStore consent,
        IPlatformBrokerBackend backend,
        WidgetProcessCompanionContext context)
    {
        if (context.IsolationPolicy != WidgetWorkerIsolationPolicy.RequireAppContainer ||
            string.IsNullOrWhiteSpace(context.AppContainerSid))
            throw new InvalidOperationException("The test broker requires an AppContainer SID.");
        var pipeName = $"wrail-worker-isolated-broker-{Guid.NewGuid():N}";
        _server = new BrokerPipeServer(
            pipeName,
            identity,
            [PlatformCapabilities.AudioSessionsReadV1],
            consent,
            backend,
            new BrokerPipeTransportOptions
            {
                AcceptTimeout = TimeSpan.FromSeconds(8),
                HandshakeTimeout = TimeSpan.FromSeconds(3),
                RequestTimeout = TimeSpan.FromSeconds(2),
            },
            isolatedClientAppContainerSid: context.AppContainerSid);
        _server.SetLifecycle(BrokerLifecycleState.Visible);
        WorkerArguments =
        [
            "--broker-pipe", pipeName,
            "--broker-package", identity.PackageId,
            "--broker-publisher", identity.PublisherId,
            "--broker-instance", identity.InstanceId,
            "--broker-nonce", _server.ChannelNonce,
        ];
    }

    public IReadOnlyList<string> WorkerArguments { get; }
    public void BindWorkerProcess(int processId) =>
        _server.BindExpectedIsolatedClientProcess(processId);
    public Task RunAsync(CancellationToken cancellationToken) =>
        _server.RunAsync(cancellationToken);
    public Task SetLifecycleStateAsync(
        WidgetLifecycleState state,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // This fixture grants the simulated audio read during OnCreatedAsync,
        // before the first requested lifecycle is delivered. Keep that grant
        // stable. Production lifecycle gating is tested through the bridge.
        return Task.CompletedTask;
    }
    public ValueTask DisposeAsync() => _server.DisposeAsync();
}
