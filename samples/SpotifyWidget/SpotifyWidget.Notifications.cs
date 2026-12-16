using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.SpotifyWidget;

public sealed partial class SpotifyWidget
{
    private readonly SpotifyNotificationPolicy notificationPolicy = new();
    private WidgetActivity? desiredActivity;
    private (string? Url, long Start, long Duration) railTrack;
    private readonly WidgetNotificationPublisher trackNotifications;

    private void ObservePlaybackEffects()
    {
        if (LifecycleState == WidgetLifecycleState.Destroying || !HostServices.Capabilities.IsAvailable) return;
        (string? Url, long Start, long Duration) cover;
        WidgetActivity activity; bool activityChanged; (WidgetNotification Content, bool UpdateOnly)? notice;
        lock (_gate)
        {
            var local = (_spotify as ISpotifyLocalTransport)?.GetLocalTransport()?.Playback;
            activity = local is null && !IsActive ? new() : SpotifyNotificationPolicy.Activity(_playback, local, _localPlayback);
            var playback = local ?? _playback;
            cover = (activity.LocalAudio || activity.RemotePlayback) && playback is { Item.ArtworkUrl: { Length: > 0 and <= 2048 } url }
                && Uri.TryCreate(url, UriKind.Absolute, out var art) && art.Scheme == "https" && art.UserInfo.Length == 0
                ? (url, Environment.TickCount64 - playback.ProgressMilliseconds, playback.DurationMilliseconds) : default;
            activityChanged = desiredActivity != activity || railTrack.Url != cover.Url || railTrack.Duration != cover.Duration ||
                cover.Url != null && Math.Abs((double)railTrack.Start - cover.Start) > 3000;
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
                    var local = HostServices.Activity.SetAsync("local-player", new(LocalAudio: activity.LocalAudio), context.CancellationToken);
                    var remote = HostServices.Activity.SetAsync("remote-playback", new(RemotePlayback: activity.RemotePlayback), context.CancellationToken);
                    var visual = cover.Url is null ? HostServices.Rail.ClearIconAsync(context.CancellationToken) :
                        HostServices.Rail.SetIconAsync(Shared.PlaybackRailIcon.Create(cover.Url,
                            (Environment.TickCount64 - cover.Start) / 1000d, cover.Duration / 1000d), "Now playing",
                            context.CancellationToken, advanceProgressInSeconds: cover.Duration > 0);
                    var results = await Task.WhenAll(local.AsTask(), remote.AsTask(), visual.AsTask());
                    if (results.Any(result => !result.Accepted && !result.Superseded)) lock (_gate) { if (desiredActivity == activity) desiredActivity = null; }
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
