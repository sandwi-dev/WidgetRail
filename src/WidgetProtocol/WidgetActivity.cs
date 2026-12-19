namespace WidgetRail.WidgetProtocol;

/// <summary>Current activity owned by this widget. Remote playback does not imply local audio output.</summary>
public sealed record WidgetActivity(bool LocalAudio = false, bool RemotePlayback = false, bool Recording = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RailIcon? Icon { get; init; }
    /// <summary>Optional local player shared with authorized media and audio consumers.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WidgetPlayer? Player { get; init; }
}
/// <summary>A worker-local, ordered renewal or release. The host owns the deadline.</summary>
public sealed record WidgetBackgroundWork(long Revision, bool Active);

public sealed record WidgetActivityReceipt(bool Accepted, bool Superseded = false);
