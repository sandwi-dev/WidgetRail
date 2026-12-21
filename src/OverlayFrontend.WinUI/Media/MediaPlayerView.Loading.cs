using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class MediaPlayerView
{
    private readonly Grid feedback = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        MaxWidth = 480, Margin = new(16), IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly ProgressRing loading = new()
    {
        Width = 32, Height = 32, IsIndeterminate = true, IsActive = false,
        IsTabStop = false, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private void ShowLoading(bool visible = true)
    {
        ApplyFeedbackLayout(false);
        status.Text = string.Empty;
        status.Visibility = Visibility.Collapsed;
        loading.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        feedback.Visibility = loading.Visibility;
        RefreshLoadingActivity();
    }

    private void HideMediaStatus()
    {
        feedback.Visibility = status.Visibility = loading.Visibility = Visibility.Collapsed;
        loading.IsActive = false;
    }

    private void ShowMediaStatus(string text, bool visible = true)
    {
        HideMediaStatus();
        ApplyFeedbackLayout(true);
        status.Text = text;
        status.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        feedback.Visibility = status.Visibility;
    }

    private void ApplyFeedbackLayout(bool message)
    {
        // A custom player can put the status slot over its own artwork and
        // timeline. Give an error its own readable surface in that slot.
        bool panel = message && chrome.Layout == WidgetRail.WidgetProtocol.MediaControlLayout.None;
        feedback.HorizontalAlignment = panel ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        feedback.VerticalAlignment = panel ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        feedback.Margin = new(panel ? 0 : 16);
        feedback.MaxWidth = panel ? double.PositiveInfinity : 480;
        status.MaxWidth = panel ? 480 : double.PositiveInfinity;
        feedback.Background = panel && !highContrastChrome && normalBrush is Microsoft.UI.Xaml.Media.SolidColorBrush fill
            ? new Microsoft.UI.Xaml.Media.SolidColorBrush(fill.Color with { A = 255 })
            : highContrastChrome || panel ? normalBrush : null;
        feedback.Padding = highContrastChrome || panel ? new(12, 8, 12, 8) : new(0);
    }

    private void RefreshLoadingActivity() => loading.IsActive = !disposed && active &&
        !retainedForPageExit && IsLoaded && loading.Visibility == Visibility.Visible;
}
