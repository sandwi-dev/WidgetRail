using WidgetRail.WidgetProtocol;
namespace WidgetRail.WidgetBridge;
public sealed partial class WidgetBridgeServer
{
    private long activitySequence;
    private async ValueTask<WidgetActivityReceipt> PublishWidgetActivityAsync(ConfiguredWidget configured, WidgetActivity activity, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sequence = Interlocked.Increment(ref activitySequence);
        using var publication = _registry.TryAdmitWidgetBackgroundPublication(configured.Id, configured.WorkerFingerprint,
            activitySequence: sequence, artworkHandle: activity.Icon?.ImageNode()?.ArtworkHandle);
        if (publication is null) return new(false);
        var descriptor = publication.Value.Descriptor;
        var initiated = Environment.TickCount64;
        var styles = activity.Icon is { } icon ? ResolveSnapshotStyles(configured, icon.ToSnapshot()) : null;
        await SendEventAsync(BridgeMessageTypes.WidgetActivity, new BridgeWidgetActivity(descriptor.Id, descriptor.InstanceId,
            descriptor.RuntimeGeneration, sequence, initiated, activity, publication.Value.WorkerRun)
            { IconStyles = styles, CanLoadPublicIcon = styles != null && configured.ExecutionTrust == WidgetExecutionTrust.FullTrustCurrentUser }, token).ConfigureAwait(false);
        return new(true);
    }
}
