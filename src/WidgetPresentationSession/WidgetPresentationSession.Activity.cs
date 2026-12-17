using System.Text.Json;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
namespace WidgetRail.WidgetPresentationSession;
public sealed record WidgetPresentationActivity(WidgetHostEffectAuthority Authority, WidgetActivity Activity)
{
    public BridgeWorkerRun? WorkerRun { get; init; }
    public long Sequence { get; init; }
    public bool CanLoadPublicIcon { get; init; }
    public IReadOnlyDictionary<string, BridgeNodeRenderStyles>? IconStyles { get; init; }
}
public sealed class WidgetActivityEventArgs(WidgetPresentationActivity activity) : EventArgs
{
    public WidgetPresentationActivity Activity { get; } = activity;
}
public sealed partial class WidgetPresentationSession
{
    private readonly Dictionary<string, BridgeWorkerRun> activityRuns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BridgeWorkerRun> retiredActivityRuns = new(StringComparer.Ordinal);
    private static int CompareActivityRuns(BridgeWorkerRun left, BridgeWorkerRun right) =>
        left.RegistryGeneration == right.RegistryGeneration ? left.StartOrdinal.CompareTo(right.StartOrdinal) : left.RegistryGeneration.CompareTo(right.RegistryGeneration);
    private readonly Dictionary<string, string> railHandles = new(StringComparer.Ordinal);
    private void RetireRailHandleLocked(string id)
    {
        if (!railHandles.Remove(id)) return;
        foreach (var pair in _artwork.Where(p => p.Value.Rail && p.Value.Authority.WidgetId == id).ToArray())
        {
            _artwork.Remove(pair.Key);
            pair.Value.Completion.TrySetException(new WidgetPresentationSessionException(
                "stale_artwork_authority", "Rail declaration changed."));
        }
    }
    private readonly Dictionary<string, long> activitySequences = new(StringComparer.Ordinal);
    public event EventHandler<WidgetActivityEventArgs>? ActivityReceived;
    private void HandleWidgetActivity(JsonElement payload)
    {
        var message = BridgeJson.FromElement<BridgeWidgetActivity>(payload);
        _ = ReadHostIdentifier(payload, "widgetId");
        _ = ReadHostIdentifier(payload, "instanceId");
        _ = ReadHostIdentifier(payload, "runtimeGeneration");
        if (message.Sequence <= 0 || message.InitiatedAtMilliseconds < 0 || message.Activity is null ||
            message.WorkerRun is not { RegistryGeneration: > 0, StartOrdinal: > 0 })
            throw new BridgeProtocolException("Invalid widget activity.");
        IReadOnlyDictionary<string, BridgeNodeRenderStyles>? styles = null;
        if (message.Activity.Icon is { } icon)
        {
            if (!icon.IsValid() || message.IconStyles is not { Revision: >= 0 } resolved)
                throw new BridgeProtocolException("Invalid icon presentation.");
            styles = BridgeRenderStyleContract.ValidateAndFreeze(resolved.RenderStyles,
                BridgeRenderStyleContract.SnapshotNodeIds(icon.ToSnapshot()), requireComplete: true);
        }
        WidgetHostEffectAuthority? authority = null;
        using (_gate.Enter())
        {
            if (_disposed || _terminalFailure is not null || message.Sequence <= activitySequences.GetValueOrDefault(message.WidgetId) ||
                retiredActivityRuns.TryGetValue(message.WidgetId, out var retiredRun) && CompareActivityRuns(message.WorkerRun, retiredRun) <= 0 ||
                activityRuns.TryGetValue(message.WidgetId, out var currentRun) && CompareActivityRuns(message.WorkerRun, currentRun) < 0) return;
            if (_descriptors.TryGetValue(message.WidgetId, out var descriptor) && !descriptor.IsStopped && descriptor.InstanceId == message.InstanceId &&
                descriptor.RuntimeGeneration == message.RuntimeGeneration &&
                (!_hostEffectAdmissionBoundaries.TryGetValue(descriptor.Id, out var boundary) || message.InitiatedAtMilliseconds > boundary))
            {
                RetireRailHandleLocked(descriptor.Id);
                if (message.Activity.Icon?.ImageNode()?.ArtworkHandle is { } handle) railHandles[descriptor.Id] = handle;
                activitySequences[descriptor.Id] = message.Sequence;
                activityRuns[descriptor.Id] = message.WorkerRun;
                authority = new(descriptor.Id, descriptor.InstanceId, descriptor.RuntimeGeneration, _sessionGenerations.GetValueOrDefault(descriptor.Id));
            }
        }
        if (authority is not null) ActivityReceived?.Invoke(this, new(new(authority, message.Activity)
            { IconStyles = styles, CanLoadPublicIcon = message.CanLoadPublicIcon, Sequence = message.Sequence, WorkerRun = message.WorkerRun }));
    }
    private void HandleWidgetActivityRetired(JsonElement payload)
    {
        var message = BridgeJson.FromElement<BridgeWidgetActivityRetired>(payload);
        _ = ReadHostIdentifier(payload, "widgetId");
        if (message.WorkerRun is not { RegistryGeneration: > 0, StartOrdinal: > 0 }) throw new BridgeProtocolException("Invalid activity retirement.");
        WidgetHostEffectAuthority? authority = null;
        using (_gate.Enter())
        {
            if (_disposed || _terminalFailure is not null || !_descriptors.TryGetValue(message.WidgetId, out var descriptor)) return;
            if (!retiredActivityRuns.TryGetValue(message.WidgetId, out var previous) || CompareActivityRuns(message.WorkerRun, previous) > 0)
                retiredActivityRuns[message.WidgetId] = message.WorkerRun;
            if (activityRuns.TryGetValue(message.WidgetId, out var current) && CompareActivityRuns(current, message.WorkerRun) <= 0)
            {
                RetireRailHandleLocked(message.WidgetId);
                activityRuns.Remove(message.WidgetId);
                authority = new(descriptor.Id, descriptor.InstanceId, descriptor.RuntimeGeneration, _sessionGenerations.GetValueOrDefault(descriptor.Id));
            }
        }
        if (authority is not null) ActivityReceived?.Invoke(this, new(new(authority, new())));
    }

}
