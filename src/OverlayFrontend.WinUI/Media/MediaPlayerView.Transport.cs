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
    internal long NativePositionMilliseconds => (long)(player?.PlaybackSession.Position.TotalMilliseconds ?? 0);
    internal string NativeTime(bool total) => total ? Duration > 0 ? FormatTime(Duration) : "Live"
        : FormatTime(player?.PlaybackSession.Position.TotalSeconds ?? 0, Duration);

    internal void SetNativeChrome(MediaPlayerChrome? value)
    {
        if (chrome == (value ?? DefaultChrome)) return;
        chrome = value ?? DefaultChrome;
        resetChrome = chrome == DefaultChrome;
        ReflowTransport();
        if (chrome.Visibility == MediaControlVisibility.Always && active && IsVideo) videoChrome.Enter();
    }

    internal long? CuePosition(NativeMediaBinding binding)
    {
        if (!HasNativeTrack || !NativeSeekable || binding.CueTarget(NativePositionMilliseconds) is not { } target ||
            target >= Duration * 1000) return null;
        return target;
    }

    internal void SeekCue(NativeMediaBinding binding)
    {
        if (!input || player == null || Track?.AcceptsCommand != true || CuePosition(binding) is not { } target) return;
        player.PlaybackSession.Position = TimeSpan.FromMilliseconds(target);
        Refresh();
    }

    internal void StepTimeline(bool forward)
    {
        if (!NativeSeekable) return;
        var target = player!.PlaybackSession.Position.TotalSeconds + (forward ? SeekStep : -SeekStep);
        ExecuteControl(NativeMediaRole.Timeline, Math.Clamp(target / Duration * 100, 0, 100));
    }

    internal void ExecuteControl(NativeMediaRole role, double? percentage = null)
    {
        if (!input || !HasNativeTrack || player == null || Track?.AcceptsCommand != true) return;
        switch (role)
        {
            case NativeMediaRole.PlayPause: Toggle(); break;
            case NativeMediaRole.Back10: Seek(-10); break;
            case NativeMediaRole.Forward10: Seek(10); break;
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
        if (chrome == DefaultChrome && !resetChrome && !skipLayout) { ApplyTransportPaint(); return; }
        if (!IsExpanded) ApplyFrameLayout(false);
        resetChrome = false;
        video.Stretch = cropFullscreen ? Stretch.UniformToFill : chrome.Fit switch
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
            videoControls.Margin = new(0);
            videoControls.Padding = new(0, 24, 0, 0);
        }
        videoControls.HorizontalAlignment = HorizontalAlignment.Stretch;
        videoControls.MaxWidth = IsExpanded ? 960 : double.PositiveInfinity;
        toolbar.MinWidth = 0;
        var skip = chrome.ShowSkipButtons && !minimal && !hidden && chrome.ShowPlay &&
            Track?.AudioOnly != true && card.ActualWidth >= (compact ? 280 : 390) * Math.Max(1, time.FontSize / 16);
        if (skipLayout != skip) ArrangeSkipControls(skip);
        if (skip)
        {
            Grid.SetColumnSpan(timeline, 7);
            playLabel.Visibility = Visibility.Collapsed;
            volume.Width = Math.Clamp((Math.Min(card.ActualWidth, 640) - 350) / 2, 48, 134);
            if (card.ActualWidth < 490) volume.Visibility = Visibility.Collapsed;
            playbackOptions.HorizontalAlignment = HorizontalAlignment.Right;
        }
        ApplyTransportPaint();
    }

    private bool skipLayout;
    private void ArrangeSkipControls(bool show)
    {
        skipLayout = show;
        skipBack.Visibility = skipAhead.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // Equal flexible columns on each side keep Play centered when the
        // volume slider or options disappear in the compact view.
        controls = show ? [mute, volume, skipBack, play, skipAhead, playbackOptions, expand]
            : [play, mute, volume, playbackOptions, expand, skipBack, skipAhead];
        toolbar.ColumnDefinitions.Clear();
        for (int i = 0; i < controls.Length; ++i)
        {
            if (show || i < 5)
                toolbar.ColumnDefinitions.Add(new() { Width = (show ? i is 1 or 5 : i == 2)
                    ? new(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(controls[i], i);
            controls[i].TabIndex = i + 1;
        }
        if (!show) playbackOptions.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    private static TextBlock SkipIcon(bool forward)
    {
        return new() { Text = forward ? "+10 s" : "−10 s", FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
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
        play.Visibility == Visibility.Visible && play.IsEnabled ? play :
        controls.FirstOrDefault(c => c.Visibility == Visibility.Visible && c.IsEnabled)
        ?? (timeline.Visibility == Visibility.Visible && position.IsEnabled ? position : video);
}
