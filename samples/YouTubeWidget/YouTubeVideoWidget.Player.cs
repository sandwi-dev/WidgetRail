using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YouTubeWidget;

public sealed partial class YouTubeVideoWidget
{

    private static WidgetPlayer? Player(YouTubePlaybackState playback)
    {
        if (!playback.HasPlayed || playback.VideoId == null || playback.Error != null ||
            playback.PlaybackSemantic is not (EmbeddedMediaPlaybackState.Playing or EmbeddedMediaPlaybackState.Paused))
            return null;
        var duration = (long)(playback.Duration * 1000);
        var playing = playback.PlaybackSemantic == EmbeddedMediaPlaybackState.Playing;
        return new(playback.LoadSequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
            WidgetPlayerTimeline.Label(playback.VideoTitle, "YouTube video"), "", playing)
        {
            Volume = playback.Volume, Muted = playback.Muted,
            CanPause = playing, CanPlay = playback.CanResume,
            DurationMilliseconds = duration,
            PositionMilliseconds = Math.Clamp((long)(playback.Position * 1000), 0, duration)
        };
    }

    private void ReportPlayer()
    {
        if (!HostServices.Capabilities.IsAvailable || LifecycleState == WidgetLifecycleState.Destroying) return;
        var playback = _model.Value.Playback;
        // Rebuffering an already playing load must not retire its broker identity
        // and redirect the selected session to a browser. A new load resets HasPlayed.
        // Command admission below still checks the actual, current player state.
        if (playback.HasPlayed && playback.Error == null && playback.State == EmbeddedMediaPlaybackState.Loading) return;
        var player = Player(playback);
        _ = HostServices.Activity.SetAsync("video", new WidgetActivity { Player = player });
    }

    protected override ValueTask<bool> OnPlayerCommandAsync(WidgetPlayerRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var intent = request.Operation switch
        {
            WidgetPlayerOperation.Play or WidgetPlayerOperation.Pause => YouTubePlaybackIntent.TogglePlayback,
            WidgetPlayerOperation.SetVolume => YouTubePlaybackIntent.SetVolume,
            WidgetPlayerOperation.SetMuted => YouTubePlaybackIntent.SetMuted,
            _ => (YouTubePlaybackIntent?)null
        };
        return ValueTask.FromResult(intent is { } action && RunPlayback(
            new(action, RequestedValue: request.Value, PlayerCommand: request)));
    }
}
