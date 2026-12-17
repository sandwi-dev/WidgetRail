using WidgetRail.WidgetProtocol;
namespace WidgetRail.WidgetBridge;
internal sealed record BridgeWidgetActivity(string WidgetId, string InstanceId, string RuntimeGeneration,
    long Sequence, long InitiatedAtMilliseconds, WidgetActivity Activity, BridgeWorkerRun WorkerRun)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BridgeResolvedStyleSnapshot? IconStyles { get; init; }
    // Set only by the bridge, never accepted as part of a worker report.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanLoadPublicIcon { get; init; }
}
internal sealed record BridgeWidgetActivityRetired(string WidgetId, BridgeWorkerRun WorkerRun);
