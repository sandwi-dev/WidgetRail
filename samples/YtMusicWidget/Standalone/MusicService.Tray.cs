using System.Text.Json.Nodes;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.YtMusicWidget.Standalone;

public sealed partial class MusicService
{
    public TrayActionOffer? GetTrayOffer(MusicState snapshot, string id)
    {
        lock (_gate) return ReferenceEquals(snapshot, _state) ? OfferLocked(id) : null;
    }

    private TrayActionOffer? OfferLocked(string id)
    {
        if (!_state.Connected || _ratingAccountChanging || _state.Current is null ||
            _state.Player.TrackId != _state.Current.Id ||
            (_restoredSession is null && (_player is null || _playerGeneration != _generation))) return null;
        var target = (_restoredSession ?? "") + FormattableString.Invariant($"{_ratingEpoch}.{_generation}.{_state.Index}");
        if (id == "play-pause")
            return (_recoveryStopped && _restoredSession is null) || _state.Player.Buffering || _state.Player.Error is not null ? null :
                new(id, target + (_state.Player.Playing ? ".pause" : ".play"));
        if (id is not ("next" or "previous") || id == "previous" && _state.Index == 0) return null;
        var index = Destination(id);
        return (uint)index < _state.Queue.Count ? new(id, FormattableString.Invariant($"{target}.{_queueRevision}.{index}")) : null;
    }

    public async ValueTask<bool> InvokeTrayAsync(TrayActionOffer offer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (offer.Id is "previous" or "next")
            return await SelectAsync(token, step: offer.Id, expectedOffer: offer).ConfigureAwait(false);

        IMusicProcess? player;
        string command;
        long generation;
        lock (_gate)
        {
            if (OfferLocked(offer.Id) != offer) return false;
            player = _restoredSession is null ? _player : null;
            command = _state.Player.Playing ? "pause" : "play";
            generation = _generation;
        }
        if (player is null)
            return await SelectAsync(token, expectedOffer: offer, resume: true).ConfigureAwait(false);
        var reply = await player.CallAsync(command, new JsonObject { ["expectedGeneration"] = generation }, token).ConfigureAwait(false);
        return reply.TryGetProperty("applied", out var applied) && applied.GetBoolean();
    }
}
