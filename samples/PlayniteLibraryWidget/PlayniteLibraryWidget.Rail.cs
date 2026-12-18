using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.Widgets;

namespace WidgetRail.Samples.PlayniteLibrary;

public sealed partial class PlayniteLibraryWidget
{
    private async Task RefreshTileAfterDetailsAsync(Task completion, string id)
    {
        await completion.ConfigureAwait(false);
        if (IsActive && PlayingId(_model.Value) == id) UpdateGameTile();
    }

    private void UpdateGameTile()
    {
        lock (_gate)
        {
            var state = _model.Value;
            if (!IsActive) return;
            PublishGameTile(state);
        }
    }

    private void PublishGameTile(PlayniteLibraryRenderState state)
    {
        if (PlayingId(state) is not { } id) { _ = LiveRailTile.UpdateAsync(HostServices); return; }
        var item = PlayingItem(id);
        var title = item?.Presentation.DisplayName ?? state.RunningNames?.GetValueOrDefault(id) ?? "Running game";
        var cover = item?.Presentation.Artwork.Find(WidgetAppLibraryArtworkRole.Tile)?.Handle;
        var detail = "Playing";
        // Existing integration events include a periodic snapshot. No timer
        // or extra details read is needed just to refresh elapsed minutes.
        if (state.RunningSince?.GetValueOrDefault(id) is > 0 and var start)
        {
            long minutes = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - start) / 60000;
            detail += minutes >= 60 ? $" · {minutes / 60}h {minutes % 60}m" : $" · {minutes}m";
        }
        var play = UI.Icon(WidgetGlyph.Play, "game.play", "Playing");
        WidgetElement compact = cover == null ? play : UI.Artwork(new(cover), "game.cover", "Game cover", ImageFit.Cover);
        var caption = cover == null ? null : UI.Grid("game.card",
            [GridTrack.Star(), GridTrack.Auto(), GridTrack.Auto()], [GridTrack.Star()],
            UI.Text(LiveRailTile.Line(title), "game.title").Classes("game-card-title").InGrid(1, 0),
            UI.Text(detail, "game.time").Classes("game-card-time").InGrid(2, 0)).Classes("game-card");
        _ = LiveRailTile.UpdateAsync(HostServices, compact, title, detail, cover == null
            ? UI.Icon(WidgetGlyph.Play, "game.symbol", "Playing") : null, coverCaption: caption);
    }

    // The SDK drains the active listener before entering Background, then
    // drains this state-scoped reader before activating the foreground one.
    // Continue the same long poll cursor without starting library/UI work.
    private async ValueTask FollowBackgroundGameAsync(
        (string Instance, string Connection, long Sequence) session, WidgetOperationContext context)
    {
        var token = context.CancellationToken;
        var cursor = session.Sequence;
        var nextRenewal = 0L;
        bool monitoring = false;
        try
        {
            while (context.IsCurrent)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                if (!monitoring || Environment.TickCount64 >= nextRenewal)
                {
                    var receipt = await HostServices.Activity.SetBackgroundWorkAsync(true, deadline.Token).ConfigureAwait(false);
                    if (!receipt.Accepted) return;
                    monitoring = true;
                    nextRenewal = Environment.TickCount64 + 20_000;
                }
                var batch = await _application.ReadEventsAsync(cursor, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (!context.IsCurrent || playingAuthority != session || _model.Value.Setup.Busy) return;
                    if (batch == null || batch.ConnectionId != session.Connection || batch.InstanceId != session.Instance ||
                        batch.NextSequence < cursor || batch.RunningGames is not { Count: > 0 } games) return;
                    cursor = batch.NextSequence;
                    // The active listener reconciles full library changes on return.
                    // Keep its authority cursor and cached home data intact.
                    PublishGameTile(_model.Value with
                    {
                        RunningGames = games.ToHashSet(StringComparer.Ordinal),
                        RunningSince = batch.RunningSince, RunningNames = batch.RunningNames
                    });
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or PlayniteBridgeTransportException or
            PlayniteBridgeDataException or PlayniteCredentialException or WidgetCapabilityException or System.Text.Json.JsonException)
        {
            // Losing the event source ends the hold. Reconnect on next activation.
        }
        finally
        {
            if (context.IsCurrent)
            {
                lock (_gate)
                {
                    if (context.IsCurrent && playingAuthority == session)
                    {
                        if (monitoring)
                        {
                            _model.Update(s => s with { RunningGames = null, RunningNames = null, RunningSince = null,
                                RunningProcesses = null, PlayingGame = null, PlayingEntry = null });
                            ResetPlayingResources();
                        }
                        _ = LiveRailTile.UpdateAsync(HostServices);
                    }
                }
            }
            // Never clear the icon merely because the widget became visible.
            // A release racing a later renewal is ordered by the SDK revision.
            using var release = new CancellationTokenSource(TimeSpan.FromMilliseconds(450));
            try { await HostServices.Activity.SetBackgroundWorkAsync(false, release.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (release.IsCancellationRequested) { }
        }
    }
}
