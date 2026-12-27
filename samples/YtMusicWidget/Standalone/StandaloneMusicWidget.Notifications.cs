using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public sealed partial class StandaloneMusicWidget
{
    // The generated JSON reader uses the constructor default for records
    // written before pin waveforms were introduced.
    public sealed record NotificationSettings(bool SetupSeen = false, bool WaveformInPins = true);

    [JsonSerializable(typeof(NotificationSettings))]
    private sealed partial class PreferencesJson : JsonSerializerContext;

    private NotificationSettings notificationSettings = new();
    private bool notificationSettingsReady;
    private string? _preferenceError;
    private readonly MusicNotificationPolicy notificationPolicy = new();
    private readonly WidgetNotificationPublisher trackNotifications;

    private async Task LoadNotificationSettingsAsync(CancellationToken token)
    {
        try
        {
            var stored = await HostServices.PrivateState.ReadAsync<NotificationSettings>(PreferencesJson.Default.Options, token);
            lock (_gate) notificationSettings = stored.Value is { } value
                ? value : new();
        }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException or System.Text.Json.JsonException)
        { lock (_gate) notificationSettings = new(SetupSeen: true); }
        lock (_gate) { notificationSettingsReady = true; notificationPolicy.Observe(_service.State, false); }
    }
    // Persist explicit preferences before advertising a changed slider. Setup
    // completion shares this record, so leaving setup must not replay an old
    // value or spend a write on an already acknowledged preference.
    private ValueTask SetWaveformAsync(bool enabled, CancellationToken token) =>
        SaveMusicPreferencesAsync(enabled, token);

    private async ValueTask SaveMusicPreferencesAsync(bool? waveform, CancellationToken token)
    {
        NotificationSettings next;
        lock (_gate)
        {
            if (!notificationSettingsReady || (waveform is null
                ? notificationSettings.SetupSeen
                : _panel != "setup" || notificationSettings.WaveformInPins == waveform)) return;
            next = waveform is bool enabled
                ? notificationSettings with { WaveformInPins = enabled }
                : notificationSettings with { SetupSeen = true };
        }
        try
        {
            await HostServices.PrivateState.WriteAsync(next, serializerOptions: PreferencesJson.Default.Options,
                cancellationToken: token).ConfigureAwait(false);
            lock (_gate)
            {
                notificationSettings = next;
                _preferenceError = null;
            }
        }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException)
        {
            lock (_gate) _preferenceError = "Music settings could not be saved. Try again.";
        }
        Invalidate();
    }

    private void ObserveTrackNotification()
    {
        lock (_gate)
        {
            if (!notificationSettingsReady) return;
            var update = notificationPolicy.Observe(_service.State, true);
            if (update is null) return;
            trackNotifications.Publish(update.Value.Content, update.Value.UpdateOnly);
        }
    }
    private void NotificationSettingAction(WidgetActionEvent action)
    {
        if (action.ActionId != "notifications.configure") return;
        Operations.RunLatest("music.notification-preferences", async context =>
        {
            try
            {
                if (!(await HostServices.Notifications.ConfigureAsync("song-changes", context.CancellationToken)).Accepted && context.IsCurrent)
                    SetStatus("Notification preferences could not be opened. Try again.");
            }
            catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException)
            { if (context.IsCurrent) SetStatus("Notification preferences could not be opened. Try again."); }
        });
    }
}
