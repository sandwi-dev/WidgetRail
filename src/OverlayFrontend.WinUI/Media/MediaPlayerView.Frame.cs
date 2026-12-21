using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace WidgetRail.OverlayFrontend.WinUI.Media;

internal sealed partial class MediaPlayerView
{
    private Brush? authoredFrameBackground, authoredFrameBorder, themeFrameBorder;
    private Thickness? authoredFramePadding, authoredFrameThickness;
    private CornerRadius? authoredFrameRadius;

    // Existing WRSS surface properties belong to the actual media frame, not
    // a second ContentControl frame around it. Transport chrome keeps its theme.
    internal void ApplyFrameStyle(Brush? background, Brush? border, Thickness? padding,
        Thickness? thickness, CornerRadius? radius)
    {
        authoredFrameBackground = background; authoredFrameBorder = border;
        authoredFramePadding = padding; authoredFrameThickness = thickness; authoredFrameRadius = radius;
        if (!disposed) ApplyFrameLayout(IsExpanded);
    }

    private void ApplyFrameLayout(bool expanded)
    {
        expanded &= fullscreenGallery is null;
        // Custom audio controls have no picture. The viewport is only a
        // loading/error slot. Reapply this policy after pin and theme updates
        // as well as when the decoder first reports its track types.
        var statusOnly = chrome.Layout == WidgetRail.WidgetProtocol.MediaControlLayout.None && Track?.AudioOnly == true;
        // A custom audio viewport can share the same grid cell as a bound
        // timeline. Once the track is ready only the authored controls take input.
        IsTabStop = IsHitTestVisible = !PassiveAnimation && !statusOnly;
        card.Padding = expanded ? new(0) : authoredFramePadding ?? new(PassiveAnimation ? 0 : 8);
        card.BorderThickness = expanded || statusOnly ? new(0) : authoredFrameThickness ?? new(PassiveAnimation ? 0 : 1);
        card.CornerRadius = expanded ? new(0) : authoredFrameRadius ?? inlineRadius;
        card.BorderBrush = authoredFrameBorder ?? themeFrameBorder;
        // The stationary fullscreen backdrop owns any space outside the
        // picture. The moving card is monitor-wide even at its inline scale.
        // Keep it clear on every theme, style and placement update.
        card.Background = statusOnly || (expanded && IsVideo) ? null :
            expanded ? normalBrush : authoredFrameBackground ?? (PassiveAnimation ? null : normalBrush);
    }
}
