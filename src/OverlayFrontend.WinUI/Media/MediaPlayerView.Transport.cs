using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class MediaPlayerView
{
    private readonly Grid timeline = new() { ColumnSpacing = 12 };
    private static readonly MediaPlayerChrome DefaultChrome = new();
    private MediaPlayerChrome chrome = DefaultChrome;
    private bool resetChrome;
    internal Action<MediaPlayerView>? NativeControlsChanged { get; set; }
    internal bool HasNativeTrack => Track is { Ready: true } && player != null && CurrentPlaybackView;
    internal bool NativeMuted => player?.IsMuted == true;
    internal bool NativeSeekable => player?.PlaybackSession.CanSeek == true && Duration > 0;
    internal double NativeVolume => (player?.Volume ?? 0) * 100;
    internal double NativeProgress => NativeSeekable ? Math.Clamp(100 * player!.PlaybackSession.Position.TotalSeconds / Duration, 0, 100) : 0;
    internal string NativeTime(bool total) => total ? Duration > 0 ? FormatTime(Duration) : "Live"
        : FormatTime(player?.PlaybackSession.Position.TotalSeconds ?? 0);

    internal void SetNativeChrome(MediaPlayerChrome? value)
    {
        if (chrome == (value ?? DefaultChrome)) return;
        chrome = value ?? DefaultChrome;
        resetChrome = chrome == DefaultChrome;
        ReflowTransport();
        if (chrome.Visibility == MediaControlVisibility.Always && active && IsVideo) videoChrome.Enter();
    }

    internal void ExecuteControl(NativeMediaRole role, double? percentage = null)
    {
        if (!input || !HasNativeTrack || player == null || Track?.AcceptsCommand != true) return;
        switch (role)
        {
            case NativeMediaRole.PlayPause: Toggle(); break;
            case NativeMediaRole.Mute: ToggleMute(); break;
            case NativeMediaRole.Timeline when NativeSeekable && percentage is >= 0 and <= 100:
                player.PlaybackSession.Position = TimeSpan.FromSeconds(Duration * percentage.Value / 100);
                break;
            case NativeMediaRole.Volume when percentage is >= 0 and <= 100:
                player.Volume = percentage.Value / 100;
                player.IsMuted = false;
                RememberAudioPreferences();
                break;
        }
        Refresh();
    }

    private void LayoutNativeChrome()
    {
        if (chrome == DefaultChrome && !resetChrome) { ApplyTransportPaint(); return; }
        resetChrome = false;
        video.Stretch = chrome.Fit switch
        {
            MediaVideoFit.UniformToFill => Stretch.UniformToFill,
            MediaVideoFit.Fill => Stretch.Fill,
            MediaVideoFit.None => Stretch.None,
            _ => Stretch.Uniform
        };
        bool minimal = chrome.Layout == MediaControlLayout.Minimal;
        bool compact = chrome.Layout == MediaControlLayout.Compact;
        bool hidden = chrome.Layout == MediaControlLayout.None;
        inlineChrome.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        video.IsTabStop = !hidden && input && IsVideo;
        play.Visibility = chrome.ShowPlay ? Visibility.Visible : Visibility.Collapsed;
        timeline.Visibility = chrome.ShowTimeline ? Visibility.Visible : Visibility.Collapsed;
        mute.Visibility = !minimal && chrome.ShowMute ? Visibility.Visible : Visibility.Collapsed;
        playbackOptions.Visibility = !minimal && !compact && chrome.ShowOptions ? Visibility.Visible : Visibility.Collapsed;
        if (minimal || compact || !chrome.ShowVolume) volume.Visibility = Visibility.Collapsed;
        if (minimal || !chrome.ShowExpand) expand.Visibility = Visibility.Collapsed;
        // Use the flexible middle column for the timeline in compact audio.
        // The visual order stays play, mute, timeline and preserves the same
        // keyboard/controller targets when a viewport changes size.
        bool singleRow = compact && Track?.AudioOnly == true && chrome.ShowTimeline;
        Grid.SetColumn(timeline, singleRow ? 2 : 0);
        Grid.SetColumnSpan(timeline, singleRow ? 1 : 5);
        Grid.SetRow(timeline, singleRow ? 1 : 0);
        time.Visibility = singleRow && card.ActualWidth < 350 * Math.Max(1, time.FontSize / 14)
            ? Visibility.Collapsed : Visibility.Visible;
        if (minimal || compact)
        {
            playLabel.Visibility = Visibility.Collapsed;
            toolbar.ColumnSpacing = 4;
            toolbar.RowSpacing = 0;
            toolbar.Padding = new(4, 0, 4, 0);
        }
        if (chrome.Layout == MediaControlLayout.Overlay && !IsExpanded && Track?.AudioOnly != true)
        {
            videoControls.Margin = new(12);
            videoControls.Padding = new(0);
            videoControls.MaxWidth = 640;
            videoControls.HorizontalAlignment = HorizontalAlignment.Center;
            toolbar.MinWidth = Math.Max(0, Math.Min(600, card.ActualWidth - 24));
        }
        else
        {
            videoControls.HorizontalAlignment = HorizontalAlignment.Stretch;
            videoControls.MaxWidth = double.PositiveInfinity;
            toolbar.MinWidth = 0;
        }
        ApplyTransportPaint();
    }

    private sealed record TransportPaint(Brush? Surface, Thickness? Padding, Thickness? Gap, double? Radius,
        Brush? Play, Brush? Ink, double? PlayRadius, Brush? Accent, Brush? Rail, double? Thickness);
    private TransportPaint? paint;
    private Brush? defaultButtonInk, defaultTimeline, defaultTrack;

    internal void SetTransportPaint(Brush? surface, Thickness? padding, Thickness? gap, double? radius,
        Brush? button, Brush? ink, double? playRadius, Brush? accent, Brush? rail, double? height)
    {
        if (paint == null && surface == null && padding == null && gap == null && radius == null &&
            button == null && ink == null && playRadius == null && accent == null && rail == null && height == null) return;
        paint = new(surface, padding, gap, radius, button, ink, playRadius, accent, rail, height);
        ReflowTransport();
    }

    private void ApplyTransportPaint()
    {
        if (paint == null || highContrastChrome) return;
        toolbar.Background = paint.Surface;
        if (paint.Padding is { } pad) toolbar.Padding = pad;
        if (paint.Gap is { } gap)
        {
            toolbar.ColumnSpacing = Math.Min(32, gap.Left);
            toolbar.RowSpacing = Math.Min(32, gap.Top);
        }
        if (paint.Radius is { } radius) toolbar.CornerRadius = new(radius);
        play.Background = paint.Play ?? normalButtonBrush;
        play.Foreground = paint.Ink ?? defaultButtonInk;
        play.CornerRadius = paint.PlayRadius is { } r ? new(r) : inlineRadius;
        position.Foreground = paint.Accent ?? defaultTimeline;
        position.Background = paint.Rail ?? defaultTrack;
        const string trackHeight = "SliderTrackThemeHeight";
        if (paint.Thickness is { } thickness)
        {
            var height = Math.Clamp(thickness, 1, 12);
            if (!position.Resources.TryGetValue(trackHeight, out var previous) || !Equals(previous, height))
                position.Resources[trackHeight] = height;
        }
        else if (position.Resources.ContainsKey(trackHeight)) position.Resources.Remove(trackHeight);
    }

    private Control FirstTransportControl() =>
        controls.FirstOrDefault(c => c.Visibility == Visibility.Visible && c.IsEnabled)
        ?? (timeline.Visibility == Visibility.Visible && position.IsEnabled ? position : video);
}
