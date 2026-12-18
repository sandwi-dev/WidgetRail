using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.SpotifyWidget;

internal sealed record SpotifyLikedQuery(bool Open, string? Account);
internal sealed record SpotifyLikedSong(SpotifyMediaItemSummary Track, WidgetCollectionItemKey Key, int Offset);

public sealed partial class SpotifyWidget
{
    private const string LikedScrollId = "spotify.liked.scroll";
    private readonly WidgetDiscoveredCollection<SpotifyLikedQuery, SpotifyLikedSong> _likedSongs;
    private SpotifyLikedQuery _likedQuery = new(false, null);

    private void OpenLikedSongs(WidgetActionEvent action)
    {
        lock (_gate)
        {
            if (!IsActive || _viewState != SpotifyWidgetViewState.Ready || _navigation.Value.Route != SpotifyRoute.Playlists)
                return;
            ResetLikedSongsLocked();
        }
        if (_navigation.PushFromAction(SpotifyRoute.LikedSongs, action, action.SourceElementId) != WidgetNavigationResult.Changed)
            lock (_gate) ResetLikedSongsLocked(open: false);
    }

    private void ResetLikedSongsLocked(bool open = true)
    {
        _likedQuery = new(open, open ? _savedAccountPartition : null);
        _likedSongs.ReplaceQuery(_likedQuery);
    }

    private bool CurrentLikes(SpotifyLikedQuery query) =>
        IsActive && _viewState == SpotifyWidgetViewState.Ready && _navigation.Value.Route == SpotifyRoute.LikedSongs &&
        query.Open && ReferenceEquals(query, _likedQuery) && query.Account == _savedAccountPartition;

    private async ValueTask HandleLikedSongAsync(SpotifyLikedQuery query, SpotifyLikedSong song,
        WidgetActionEvent action, CancellationToken token)
    {
        lock (_gate) if (!CurrentLikes(query)) return;
        if (action.ActionId == "spotify.library.remove")
            await ChangeSavedSongAsync(song.Track.Uri, false, token).ConfigureAwait(false);
        else if (song.Track.IsPlayable && action.ActionId == "spotify.liked.enqueue." + song.Key.Value)
            await AddCapturedToQueueAsync(song.Track.Uri, () => CurrentLikes(query), token).ConfigureAwait(false);
        else if (song.Track.IsPlayable && action.ActionId == "spotify.liked.track." + song.Key.Value)
            await RunCommandOperationAsync(cancellation => PlayLikedSongsAsync(query, song, cancellation), token).ConfigureAwait(false);
    }

    private async Task PlayLikedSongsAsync(SpotifyLikedQuery query, SpotifyLikedSong? song, CancellationToken token)
    {
        string? device;
        lock (_gate)
        {
            if (!CurrentLikes(query)) return;
            device = _preferredPlaybackDeviceId;
        }
        // Liked Songs has no playlist context URI. Fetch a bounded run starting
        // at the selection and verify the URI before trusting a mutable offset.
        SpotifyPlaylistItemsPageSummary page;
        try
        {
            page = await _spotify.GetLikedSongsAsync(song?.Offset ?? 0,
                SpotifyApplicationContract.MaximumCollectionPageSize, query.Account, token).ConfigureAwait(false);
        }
        catch (SpotifyApplicationException error)
        {
            lock (_gate) if (!CurrentLikes(query)) return;
            ShowActionToast("Could not play Liked Songs", PageError(error), ToastTone.Warning);
            return;
        }
        token.ThrowIfCancellationRequested();
        lock (_gate) if (!CurrentLikes(query) || device != _preferredPlaybackDeviceId) return;
        var tracks = page.Items.AsEnumerable();
        if (song is not null) tracks = tracks.SkipWhile(track => track.Uri != song.Track.Uri);
        var uris = tracks.Where(track => track.IsPlayable).Select(track => track.Uri).ToArray();
        if (uris.Length == 0 || song is not null && uris[0] != song.Track.Uri)
        {
            ShowActionToast("Liked Songs changed", "Refresh Liked Songs and choose a track again.", ToastTone.Warning);
            return;
        }
        await StartPlaybackAsync(new(null, uris, device) { ExpectedAccount = query.Account },
            song is null ? "Playing Liked Songs" : "Playing " + song.Track.Title, token).ConfigureAwait(false);
    }
}
