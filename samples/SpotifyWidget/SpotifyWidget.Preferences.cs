using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.SpotifyWidget;

public sealed partial class SpotifyWidget
{
    private sealed record PlayerPreferences
    {
        public bool WaveformInPins { get; init; } = true;
    }

    [JsonSerializable(typeof(PlayerPreferences))]
    private sealed partial class PreferencesJson : JsonSerializerContext;

    private PlayerPreferences _playerPreferences = new();
    private bool _preferencesLoaded;

    private async ValueTask LoadPlayerPreferencesAsync(CancellationToken token)
    {
        if (_preferencesLoaded || !HostServices.Capabilities.IsAvailable) return;
        try
        {
            var saved = await HostServices.PrivateState.ReadAsync<PlayerPreferences>(
                PreferencesJson.Default.Options, token).ConfigureAwait(false);
            lock (_gate) _playerPreferences = saved.Value ?? new();
            _preferencesLoaded = true;
        }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException or JsonException)
        {
            // Playback stays available even if the host cannot read preferences.
        }
    }

    private async ValueTask SetWaveformAsync(bool enabled, CancellationToken token)
    {
        PlayerPreferences next;
        lock (_gate)
        {
            if (_navigation.Value.Route != SpotifyRoute.Setup || _playerPreferences.WaveformInPins == enabled) return;
            next = _playerPreferences with { WaveformInPins = enabled };
        }
        try
        {
            await HostServices.PrivateState.WriteAsync(next, serializerOptions: PreferencesJson.Default.Options,
                cancellationToken: token).ConfigureAwait(false);
            lock (_gate) _playerPreferences = next;
            _preferencesLoaded = true;
            Invalidate();
        }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException)
        {
            ShowActionToast("Could not save waveform setting", "Try again.", ToastTone.Warning);
        }
    }
}
