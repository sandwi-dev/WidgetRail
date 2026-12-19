using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
namespace WidgetRail.Samples.YtMusicWidget.Standalone;
public sealed partial class StandaloneMusicWidget
{
    private readonly WidgetPlayerTimeline timeline = new();
    protected override ValueTask<bool> OnPlayerCommandAsync(WidgetPlayerRequest request, CancellationToken token) =>
        _service.InvokePlayerAsync(request, token);

    private WidgetActivity? desiredActivity;
    private (string? Url, string? Title, string? Artist) railTrack;
    private void ObservePlaybackActivity()
    {
        var state = _service.State;
        var player = state.Player;
        var activity = new WidgetActivity(LocalAudio: player.Playing && !player.Buffering && !player.Muted && player.Volume > 0 && player.Error is null)
            { Player = timeline.Observe(_service.GetPlayer(state)) };
        // The new selection is known before the stream is ready. Resolve its
        // cover without reporting audio or animating during buffering.
        var showCover = activity.LocalAudio || player.Buffering && player.Error is null && player.Volume > 0;
        string? url = showCover && state.Current is { Artwork: { Length: > 0 and <= 2048 } art } song &&
            song.Id == player.TrackId && Uri.TryCreate(art, UriKind.Absolute, out var uri) &&
            uri.Scheme == "https" && uri.UserInfo.Length == 0 ? art : null;
        var cover = url == null ? default : (url, state.Current?.Title, state.Current?.Subtitle);
        lock (_gate)
        {
            if (desiredActivity == activity && railTrack == cover) return;
            desiredActivity = activity;
            railTrack = cover;
        }
        Operations.RunLatest("music.activity", async context =>
        {
            try
            {
                var rail = HostServices.Rail.WithActivity("player", activity);
                var result = await (url == null ? rail.ClearIconAsync(context.CancellationToken) :
                    Shared.PlaybackRailIcon.PublishAsync(rail, url, state.Current?.Title, state.Current?.Subtitle,
                        context.CancellationToken, player.Buffering));
                if (!result.Accepted && !result.Superseded)
                    lock (_gate) { if (context.IsCurrent && desiredActivity == activity && railTrack == cover) desiredActivity = null; }
            }
            catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException or OperationCanceledException)
            { lock (_gate) { if (desiredActivity == activity && context.IsCurrent) desiredActivity = null; } }
        }, WidgetOperationLifetime.Widget);
    }
}
