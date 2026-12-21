using Microsoft.UI.Xaml;
using WidgetRail.WidgetPresentationSession;
using Windows.Media.Playback;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class MediaPlayerView
{
    internal NativePlaybackOwner? SessionOwner { get; set; }
    internal WidgetPresentationAuthority? SessionAuthority { get; set; }
    internal bool PinViewport { get; set; }
    internal bool AcceptsPlaybackInput => input;
    internal NativePlaybackOwner.Track? Track { get; set; }
    internal bool CurrentPlaybackView => !disposed && active && !retainedForPageExit &&
        !lifetime.IsCancellationRequested && currentAuthority?.Invoke() == true;

    private MediaPlayer? mountedPlayer;
    internal void Mount(MediaPlayer? next)
    {
        if (ReferenceEquals(mountedPlayer, next)) return;
        picturePress = null;
        mountedPlayer = next;
        video.SetMediaPlayer(next);
        video.Visibility = next == null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void PresentTrack(NativePlaybackOwner.Track track, bool show)
    {
        if (Track != track || disposed || !track.Ready || track.Player == null || !CurrentPlaybackView) return;
        var first = player == null;
        player = track.Player;
        resolved = track.Resolved;
        imageReplacementPending = false;
        Mount(show && !track.AudioOnly ? player : null);
        if (show || track.AudioOnly) HideMediaStatus();
        else ShowMediaStatus(PinViewport ? "Video in the main widget" : "Video in the mini player");
        if (track.AudioOnly && !videoChrome.Visible) videoChrome.Enter();
        if (!first) return;
        requestedRate = player.PlaybackSession.PlaybackRate;
        toolbar.Visibility = Visibility.Visible;
        ReflowTransport();
        SetActive(active, requestedInput);
        Refresh();
        InteractionChanged?.Invoke();
    }

    internal void RetireTrack(NativePlaybackOwner.Track track)
    {
        if (Track != track) return;
        Track = null;
        Mount(null);
        player = null;
        resolved = null;
        definition = null;
        StopMediaChrome();
        videoControls.Visibility = toolbar.Visibility = Visibility.Collapsed;
        foreach (var control in controls) control.IsEnabled = false;
        // A decoder failure retires the track without a new widget snapshot.
        // The custom transport belongs to this viewport and can bind again.
        NativeControlsChanged?.Invoke(this);
    }

    internal void SessionUnavailable(string message)
    {
        imageReplacementPending = false;
        ShowMediaStatus(message);
    }
}
