using System.Text.Json.Nodes;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public sealed partial class MusicService
{
    public WidgetPlayer? GetPlayer(MusicState snapshot)
    {
        lock (_gate) return ReferenceEquals(snapshot, _state) ? PlayerLocked() : null;
    }

    private WidgetPlayer? PlayerLocked()
    {
        var player = _state.Player;
        // A restored queue has no player until the user actually resumes.
        if (_closing || _restoredSession != null || _player == null || _playerGeneration != _generation ||
            !_state.Connected || _ratingAccountChanging || _state.Current is not { } song ||
            player.TrackId != song.Id || player.Error != null || _recoveryStopped) return null;
        var duration = Math.Clamp((long)(player.Duration * 1000), 0, 604800000);
        var canToggle = OfferLocked("play-pause") != null;
        return new(FormattableString.Invariant($"{_ratingEpoch}.{_generation}.{_state.Index}.{_queueRevision}"),
            WidgetPlayerTimeline.Label(song.Title, "YouTube Music"), WidgetPlayerTimeline.Label(song.Subtitle), player.Playing)
        {
            CanPlay = canToggle && !player.Playing,
            CanPause = canToggle && player.Playing,
            CanNext = OfferLocked("next") != null,
            CanPrevious = OfferLocked("previous") != null,
            PositionMilliseconds = Math.Clamp((long)(player.Position * 1000), 0, duration),
            DurationMilliseconds = duration,
            Volume = _preferredVolume,
            Muted = player.Muted
        };
    }

    public async ValueTask<bool> InvokePlayerAsync(WidgetPlayerRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TrayActionOffer? transport;
        IMusicProcess player;
        long generation, account, volumeRevision;
        lock (_gate)
        {
            if (PlayerLocked()?.Allows(request) != true) return false;
            player = _player!;
            generation = _generation;
            account = _ratingEpoch;
            volumeRevision = request.Operation == WidgetPlayerOperation.SetVolume ? ++_volumeRevision : 0;
            transport = request.Operation switch
            {
                WidgetPlayerOperation.Previous => OfferLocked("previous"),
                WidgetPlayerOperation.Next => OfferLocked("next"),
                WidgetPlayerOperation.Play or WidgetPlayerOperation.Pause => OfferLocked("play-pause"),
                _ => null
            };
        }
        if (transport != null) return await InvokeTrayAsync(transport, token).ConfigureAwait(false);
        var payload = new JsonObject { ["expectedGeneration"] = generation };
        if (request.Operation == WidgetPlayerOperation.SetMuted) payload["muted"] = request.Value == 1;
        else payload["value"] = request.Value;
        var reply = await player.CallAsync("volume", payload, token).ConfigureAwait(false);
        if (!reply.TryGetProperty("applied", out var applied) || !applied.GetBoolean()) return false;
        lock (_gate)
        {
            if (_closing || _ratingEpoch != account || _generation != generation || !ReferenceEquals(player, _player)) return false;
            if (request.Operation == WidgetPlayerOperation.SetVolume)
            {
                // The widget's own slider can supersede a pending mixer write on the same track.
                if (_volumeRevision != volumeRevision) return false;
                _preferredVolume = request.Value!.Value;
                _volumePreference.Set(_preferredVolume);
                _state = _state with { Player = _state.Player with { Volume = _preferredVolume } };
            }
        }
        PlaybackChanged();
        return true;
    }
}
