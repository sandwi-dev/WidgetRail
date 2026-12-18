using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class WidgetCatalogItemContent
{
    private double slotWidth;
    private bool IsWide => slotWidth > 64;
    private bool wideFragment, wideImage;
    internal Action? DockTextChanged { get; init; }
    internal bool ShowsCompleteDetails => IsWide && (wideFragment ? decoration?.DockTextFits() == true :
        caption?.Visibility == Visibility.Visible && title is { IsTextTrimmed: false } &&
        subtitle is { Visibility: Visibility.Visible, IsTextTrimmed: false });
    private Border? wideSurface, coverFrame, profileIndicator;
    private Image? coverImage;
    private StackPanel? caption;
    private TextBlock? title, subtitle;
    private (ShellChromePalette, bool, double)? widePaint;

    internal void SetSlotWidth(double width)
    {
        slotWidth = Width = width;
        SizeBadges();
        lens.CenterPoint = new((float)width / 2, (float)tileSize / 2, 0);
        if (!IsWide)
        {
            if (wideSurface != null) wideSurface.Visibility = Visibility.Collapsed;
            if (caption != null) caption.Visibility = Visibility.Collapsed;
            if (replayRing != null)
            {
                replayRing.HorizontalAlignment = HorizontalAlignment.Center;
                replayRing.Margin = new(0);
            }
            ShowWideImage(null);
        }
        SetBrand(decoration?.DockArtwork != null);
    }

    private Border? coverShade;
    private void ShowWideImage(ImageSource? artwork, bool background = false)
    {
        if (artwork == null && !background)
        {
            if (coverImage != null) coverImage.Source = null;
            if (coverFrame != null) coverFrame.Visibility = Visibility.Collapsed;
            return;
        }
        if (coverImage == null)
        {
            coverImage = new Image { Stretch = Stretch.UniformToFill };
            coverFrame = new Border { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(9, 0, 0, 0),
                CornerRadius = new(8), Child = coverImage };
            art.Children.Insert(0, coverFrame);
        }
        if (background && coverShade == null)
        {
            // Keep a readable caption while the image is pending and when a
            // provider has no pixels. One source, one decode, no backdrop blur.
            var fade = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
            foreach (var (offset, alpha) in new[] { (0d, 24), (.24, 40), (.56, 174), (1d, 234) })
                fade.GradientStops.Add(new GradientStop { Offset = offset, Color = Windows.UI.Color.FromArgb((byte)alpha, 5, 7, 12) });
            coverShade = new Border { Background = fade };
            coverFrame!.Child = null;
            coverFrame.Child = new Grid { Children = { coverImage, coverShade } };
        }
        if (coverShade != null) coverShade.Visibility = background ? Visibility.Visible : Visibility.Collapsed;
        coverFrame!.Width = background ? slotWidth : CoverSize;
        coverFrame.Height = background ? DesktopBody : CoverSize;
        coverFrame.Margin = background ? new(0) : new(9, 0, 0, 0);
        coverFrame.CornerRadius = new(background ? railPalette?.DockRadius ?? 12 : 8);
        coverFrame.Background = background ? ShellChromePalette.Brush(Windows.UI.Color.FromArgb(255, 28, 31, 40)) : null;
        coverImage.Source = artwork;
        coverFrame.Visibility = Visibility.Visible;
    }

    internal static double DockDetailInset(bool hasCover, double size) => hasCover ? size + 18 : 9;

    internal static TextBlock DockCaption(bool heading) => new()
    {
        FontSize = heading ? 13 : 12, FontWeight = new FontWeight { Weight = (ushort)(heading ? 600 : 400) },
        TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
    };

    internal void SetWideCaption(double? replay, int? seconds, ShellChromePalette palette, WidgetStatus status, bool live,
        string? hostTitle = null, string? hostDetail = null, string? liveDescription = null)
    {
        var indicateProfile = !IsWide && hostTitle != null;
        if (indicateProfile && profileIndicator == null)
        {
            profileIndicator = new Border { Width = 12, Height = 12, CornerRadius = new(6),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new(5, 0, 0, 8), BorderThickness = new(2) };
            stage.Children.Add(profileIndicator);
        }
        if (profileIndicator != null)
        {
            profileIndicator.Visibility = indicateProfile ? Visibility.Visible : Visibility.Collapsed;
            if (indicateProfile)
            {
                profileIndicator.Background = ShellChromePalette.Brush(palette.Focus);
                profileIndicator.BorderBrush = ShellChromePalette.Brush(palette.Surface);
            }
        }
        if (!IsWide) return;
        if (wideSurface == null)
        {
            wideSurface = new Border { HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center };
            face.Children.Insert(0, wideSurface);
            title = DockCaption(true);
            subtitle = DockCaption(false);
            title.IsTextTrimmedChanged += (_, _) => DockTextChanged?.Invoke();
            subtitle.IsTextTrimmedChanged += (_, _) => DockTextChanged?.Invoke();
            caption = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, subtitle } };
            art.Children.Add(caption);
        }
        wideSurface.Visibility = DesktopCard ? Visibility.Collapsed : Visibility.Visible;
        wideSurface.Width = slotWidth;
        wideSurface.Height = Math.Min(tileSize - 4, 56);
        if (widePaint != (palette, replay.HasValue, iconSize))
        {
            widePaint = (palette, replay.HasValue, iconSize);
            wideSurface.CornerRadius = new(Math.Max(8, palette.DockRadius));
            wideSurface.Background = ShellChromePalette.Brush(ShellChromePalette.Blend(palette.Surface,
                replay.HasValue ? palette.Recording : palette.Text, replay.HasValue ? .14 : .075));
            title!.Foreground = ShellChromePalette.Brush(palette.Text);
            subtitle!.Foreground = ShellChromePalette.Brush(palette.Muted);
        }
        caption!.Visibility = live && wideFragment ? Visibility.Collapsed : Visibility.Visible;
        if (replayRing != null)
        {
            replayRing.HorizontalAlignment = HorizontalAlignment.Left;
            replayRing.Margin = new(9, 0, 0, 0);
        }
        if (live && wideFragment) return;
        var left = replay.HasValue ? 48 : DockDetailInset(true, iconSize);
        caption.Margin = new(left, 0, 6, 0);
        if (clip != null) { clip.HorizontalAlignment = HorizontalAlignment.Left; clip.Margin = new(9, 0, 0, 0); }
        title!.Text = replay.HasValue ? "Recording" : hostTitle ?? item?.Name ?? "";
        subtitle!.Text = replay.HasValue ? $"{seconds ?? 0}s ready" :
            hostDetail ?? liveDescription ?? (live ? lastReport?.Activity.Icon?.AccessibleName ?? "" :
            status.RemotePlayback ? "Remote playback" : status.Audio ? "Playing" : "");
        subtitle.Visibility = subtitle.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SetBrand(decoration?.DockArtwork != null);
    }
}
