using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
namespace WidgetRail.Samples.YtMusicWidget.Standalone;
public sealed partial class StandaloneMusicWidget
{
    private WidgetActivity? desiredActivity;
    private (string? Url, double Start, double Duration) railTrack;
    private void ObservePlaybackActivity()
    {
        var state = _service.State;
        var player = state.Player;
        var activity = new WidgetActivity(LocalAudio: player.Playing && !player.Buffering && player.Volume > 0 && player.Error is null);
        string? url = activity.LocalAudio && state.Current is { Artwork: { Length: > 0 and <= 2048 } art } song &&
            song.Id == player.TrackId && Uri.TryCreate(art, UriKind.Absolute, out var uri) &&
            uri.Scheme == "https" && uri.UserInfo.Length == 0 ? art : null;
        var start = Environment.TickCount64 / 1000d - player.Position;
        lock (_gate)
        {
            if (desiredActivity == activity && railTrack.Url == url && (url is null ||
                railTrack.Duration == player.Duration && Math.Abs(railTrack.Start - start) < 3)) return;
            desiredActivity = activity;
            railTrack = (url, start, player.Duration);
        }
        Operations.RunLatest("music.activity", async context =>
        {
            try
            {
                var report = HostServices.Activity.SetAsync("player", activity, context.CancellationToken);
                var timed = player.Duration is > 0 and < 86400 && double.IsFinite(start);
                var visual = url == null ? HostServices.Rail.ClearIconAsync(context.CancellationToken) :
                    HostServices.Rail.SetIconAsync(Shared.PlaybackRailIcon.Create(url, player.Position, timed ? player.Duration : 0),
                        "Now playing", context.CancellationToken, advanceProgressInSeconds: timed);
                var results = await Task.WhenAll(report.AsTask(), visual.AsTask());
                if (results.Any(result => !result.Accepted && !result.Superseded)) lock (_gate) { if (desiredActivity == activity) desiredActivity = null; }
            }
            catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException or OperationCanceledException)
            { lock (_gate) { if (desiredActivity == activity && context.IsCurrent) desiredActivity = null; } }
        }, WidgetOperationLifetime.Widget);
    }
}
