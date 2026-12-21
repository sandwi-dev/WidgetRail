using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class MediaPlayerView
{
    internal void VerifyNativeControls()
    {
        if (FormatTime(72.9, 599) != "1:12" || FormatTime(599, 600) != "09:59" ||
            FormatTime(600, 985) != "10:00" || FormatTime(3599, 3600) != "0:59:59" ||
            FormatTime(3600, 36000) != "01:00:00" || FormatTime(90061) != "25:01:01")
            throw new InvalidOperationException("Elapsed and duration clocks require matching precision");
        var original = chrome;
        var first = Track?.Player;
        if (first == null || original.Layout != MediaControlLayout.Overlay ||
            !highContrastChrome && (paint?.Gap?.Left != 10 || paint.PlayRadius != 22 || paint.Accent == null || play.CornerRadius.TopLeft != 22))
            throw new InvalidOperationException($"Missing media parts or themed video {original.Layout} {paint?.Gap} {paint?.PlayRadius} {play.CornerRadius.TopLeft}");
        try
        {
            foreach (var mode in Enum.GetValues<MediaControlLayout>())
            foreach (var fit in Enum.GetValues<MediaVideoFit>())
            {
                SetNativeChrome(new(mode, fit));
                if (video.Stretch != Enum.Parse<Stretch>(fit.ToString()) ||
                    (inlineChrome.Visibility == Visibility.Collapsed) != (mode == MediaControlLayout.None) ||
                    (playbackOptions.Visibility == Visibility.Visible) != (mode is not (MediaControlLayout.Minimal or MediaControlLayout.Compact)) ||
                    mute.Visibility == Visibility.Visible && mode == MediaControlLayout.Minimal ||
                    Track?.Player != first)
                    throw new InvalidOperationException($"Native controls: {mode} {fit}");
            }
            SetNativeChrome(new(ShowPlay: false, ShowVolume: false, ShowExpand: false, ShowOptions: false, ShowTimeline: false,
                Visibility: MediaControlVisibility.Always));
            if (FirstTransportControl() != mute || timeline.Visibility != Visibility.Collapsed ||
                volume.Visibility != Visibility.Collapsed || expand.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Transport includes hidden controls");
        }
        finally { SetNativeChrome(original); }
    }
}
