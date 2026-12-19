using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.SpotifyWidget;

public sealed partial class SpotifyWidget
{
    private readonly SpotifyNotificationPolicy notificationPolicy = new();
    private WidgetActivity? desiredActivity;
    private readonly WidgetPlayerTimeline playerTimeline = new();

    protected override ValueTask<bool> OnPlayerCommandAsync(WidgetPlayerRequest request, CancellationToken token) =>
        _spotify is ISpotifyLocalTransport transport ? transport.ControlLocalPlayerAsync(request, token) : ValueTask.FromResult(false);

    private static WidgetPlayer? LocalPlayer(SpotifyLocalTransportObservation? observation)
    {
        if (observation?.Playback is not { IsAvailable: true, LocalVolume: true, Item: { } item } current) return null;
        var duration = Math.Clamp(current.DurationMilliseconds, 0, 604800000);
        return new(observation.PlayerKey, WidgetPlayerTimeline.Label(item.Title, "Spotify"),
            WidgetPlayerTimeline.Label(item.Subtitle), current.IsPlaying)
        {
            CanPlay = !current.IsPlaying && !current.DisallowedActions.Resuming,
            CanPause = current.IsPlaying && !current.DisallowedActions.Pausing,
            CanPrevious = !current.DisallowedActions.SkippingPrevious,
            CanNext = !current.DisallowedActions.SkippingNext,
            PositionMilliseconds = Math.Clamp(current.ProgressMilliseconds, 0, duration),
            DurationMilliseconds = duration, Volume = current.VolumePercent / 100d, Muted = observation.Muted
        };
    }
    private (string? Url, string? Title, string? Artist) railTrack;
    private readonly WidgetNotificationPublisher trackNotifications;

    private void ObservePlaybackEffects()
    {
        if (LifecycleState == WidgetLifecycleState.Destroying || !HostServices.Capabilities.IsAvailable) return;
        (string? Url, string? Title, string? Artist) cover;
        WidgetActivity activity; bool activityChanged; (WidgetNotification Content, bool UpdateOnly)? notice;
        lock (_gate)
        {
            var observation = (_spotify as ISpotifyLocalTransport)?.GetLocalTransport();
            var local = observation?.Playback;
            // A background Connect command is a fresh observation too. Only
            // unsolicited track notifications require active remote demand.
            activity = SpotifyNotificationPolicy.Activity(_playback, local, _localPlayback) with
                { Player = playerTimeline.Observe(_authorizationState == SpotifyAuthorizationState.Connected ? LocalPlayer(observation) : null) };
            if (observation?.Muted == true) activity = activity with { LocalAudio = false };
            var playback = local ?? _playback;
            cover = (activity.LocalAudio || activity.RemotePlayback) && playback is { Item.ArtworkUrl: { Length: > 0 and <= 2048 } url }
                && Uri.TryCreate(url, UriKind.Absolute, out var art) && art.Scheme == "https" && art.UserInfo.Length == 0
                ? (url, playback.Item.Title, playback.Item.Subtitle) : default;
            activityChanged = desiredActivity != activity || railTrack != cover;
            if (activityChanged) { desiredActivity = activity; railTrack = cover; }
            notice = local is not null || IsActive ? notificationPolicy.Observe(local ?? _playback) : null;
            if (notice is { } update)
            {
                trackNotifications.Publish(update.Content, update.UpdateOnly);
            }
        }
        if (activityChanged)
            Operations.RunLatest("spotify.activity", async context =>
            {
                try
                {
                    var rail = HostServices.Rail.WithActivity("spotify.playback", activity);
                    var result = await (cover.Url is null ? rail.ClearIconAsync(context.CancellationToken) :
                        Shared.PlaybackRailIcon.PublishAsync(rail, cover.Url, cover.Title, cover.Artist, context.CancellationToken));
                    if (!result.Accepted && !result.Superseded)
                        lock (_gate) { if (context.IsCurrent && desiredActivity == activity && railTrack == cover) desiredActivity = null; }
                }
                catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException or OperationCanceledException)
                { lock (_gate) { if (context.IsCurrent && desiredActivity == activity) desiredActivity = null; } }
            }, WidgetOperationLifetime.Widget);
    }
    private void ConfigureSongNotifications() => Operations.RunLatest("spotify.notification-preferences", async context =>
    {
        try
        {
            var result = await HostServices.Notifications.ConfigureAsync("song-changes", context.CancellationToken);
            if (!result.Accepted && context.IsCurrent) { lock (_gate) _status = "Notification preferences could not be opened. Try again."; Invalidate(); }
        }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException)
        { if (context.IsCurrent) { lock (_gate) _status = "Notification preferences could not be opened. Try again."; Invalidate(); } }
    });
}
