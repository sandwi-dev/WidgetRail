namespace WidgetRail.Samples.SpotifyWidget;

// One complete, timestamped observation from the local SDK. Never combine
// transport flags for one track with cloud metadata for a different track.
public sealed record SpotifyLocalTransportObservation(SpotifyPlaybackSummary Playback)
{
    public string PlayerKey { get; init; } = Guid.NewGuid().ToString("N");
    public bool Muted { get; init; }
}

public interface ISpotifyLocalTransport
{
    event EventHandler? LocalTransportChanged;
    SpotifyLocalTransportObservation? GetLocalTransport();
    ValueTask<bool> ControlLocalPlayerAsync(WidgetRail.WidgetProtocol.WidgetPlayerRequest request, CancellationToken token) =>
        ValueTask.FromResult(false);
}
