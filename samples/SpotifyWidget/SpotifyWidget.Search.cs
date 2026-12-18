using WidgetRail.WidgetSdk;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.Samples.SpotifyWidget;

internal sealed record SpotifySearchCollectionItem(SpotifySearchItem Value, WidgetCollectionItemKey Key);
internal sealed record SpotifySearchPresentation(string Query, SpotifySearchKind Kind,
    SpotifyDiscoveredPresentation Results, string? SuggestionSource = null);

public sealed partial class SpotifyWidget
{
    private async Task PlaySearchResultAsync(SpotifySearchQuery query, SpotifySearchItem item,
        bool replaceQueue, CancellationToken token)
    {
        long generation;
        string? account, preferred;
        SpotifyPlaybackSummary? before;
        lock (_gate)
        {
            if (!CurrentSearch(query)) return;
            generation = _activeGeneration;
            account = _savedAccountPartition;
            preferred = _preferredPlaybackDeviceId;
            before = _playback;
        }

        var status = "Playing " + item.Title;
        if (item.Kind != SpotifySearchKind.Track || replaceQueue)
        {
            var request = replaceQueue ? new StartSpotifyPlaybackRequest(null, [item.Uri], preferred)
                : new StartSpotifyPlaybackRequest(item.Uri, null, preferred);
            await StartPlaybackAsync(request with { ExpectedAccount = account }, status, token).ConfigureAwait(false);
            return;
        }

        // Search can be used before Queue has ever been opened. The page cache
        // may also predate an edit made in a different Spotify client.
        SpotifyQueueSummary? queue;
        try { queue = await ReadSettledQueueAsync(token).ConfigureAwait(false); }
        catch (SpotifyApplicationException) { queue = null; }
        token.ThrowIfCancellationRequested();
        bool playbackChanged, sameDevice;
        lock (_gate)
        {
            if (!CurrentSearch(query) || generation != _activeGeneration || account != _savedAccountPartition) return;
            playbackChanged = preferred != _preferredPlaybackDeviceId || before?.DeviceId != _playback?.DeviceId ||
                PlaybackQueueIdentity(before) != PlaybackQueueIdentity(_playback);
            before = _playback;
            sameDevice = preferred is null || preferred == before?.DeviceId ||
                before?.LocalVolume == true && _devices?.Devices.Any(d => d.IsLocalHost && d.DeviceId == preferred) == true;
        }
        if (playbackChanged)
        {
            SetCommandStatus("Playback changed. Select the track again.");
            return;
        }

        // Skip only a confirmed first occurrence on the playing device. This
        // keeps the original Spotify context, even beyond the visible queue.
        var alreadyNext = queue?.Items.FirstOrDefault()?.Uri == item.Uri;
        if (alreadyNext && queue is { IsTruncated: false, CurrentlyPlaying: { } current, Items: [{ IsPlayable: true }, ..] } &&
            before is { IsPlaying: true, DeviceId: { } device } &&
            current.Uri == before.Item?.Uri && sameDevice &&
            SpotifyPlaybackPolicy.BuildCommand(before, SpotifyPlaybackOperation.Next, null) is { } command)
        {
            await PlayNextQueuedTrackAsync(item.Uri, command with { DeviceId = device, ExpectedAccount = account }, token)
                .ConfigureAwait(false);
            return;
        }

        // Spotify accepts one context or a bounded track list. Do not silently
        // discard episodes, unavailable items or the end of a full queue.
        if (queue is null || queue.IsTruncated ||
            queue.Items.Count + (alreadyNext ? 0 : 1) > SpotifyApplicationContract.MaximumCollectionPageSize ||
            queue.Items.Any(song => !song.IsPlayable || song.ItemType != SpotifyPlaybackItemType.Track ||
                !SpotifySavedLibrary.IsTrack(song.Uri)))
        {
            ShowActionToast("Couldn’t keep the Spotify queue",
                "Try again or choose Play and replace queue from the track menu.", ToastTone.Warning);
            return;
        }

        var tracks = queue.Items.Select(song => song.Uri);
        if (!alreadyNext) tracks = tracks.Prepend(item.Uri);
        await StartPlaybackAsync(new(null, tracks.ToArray(), preferred) { ExpectedAccount = account },
            status, token).ConfigureAwait(false);
    }
}
