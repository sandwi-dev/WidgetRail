using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetPresentationSession;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class WidgetCatalogItemContent
{
    internal Browser.BrowserOwner? AnimationBrowser { get; set; }
    private WidgetPresentationActivity? lastReport;
    private bool tallFragment;
    private bool artworkBackground;
    private double CoverSize => tallFragment && wideImage ? Math.Clamp(DesktopBody - 18, iconSize, 56) : iconSize;
    private WidgetViewPresenter? decoration;
    internal Media.NativePlaybackOwner.Track? RailSignalTrack { get; set; }
    private Border? clip;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? clock;
    private Grid? replayRing;
    private Ellipse? replayArc;
    private (double Value, double Size, ShellChromePalette? Palette)? ringPaint;

    internal void SetReplayRing(double? ready)
    {
        if (!ready.HasValue || iconSize < 24 || !CanPaintIcon || railPalette == null)
        {
            if (replayRing is null) return;
            art.Children.Remove(replayRing);
            replayRing = null;
            replayArc = null;
            ringPaint = null;
            SetBrand(decoration?.DockArtwork is not null);
            return;
        }
        var value = Math.Clamp(ready.Value, 0, 1);
        var diameter = IsWide ? 32 : iconSize;
        if (ringPaint == (value, diameter, railPalette) && replayRing?.Children.Count == (IsWide ? 3 : 2)) return;
        const double stroke = 2;
        if (replayRing is null || ringPaint?.Palette != railPalette)
        {
            if (replayRing != null) art.Children.Remove(replayRing);
            replayArc = new Ellipse
            {
                Stroke = ShellChromePalette.Brush(railPalette.Recording), StrokeThickness = stroke,
                RenderTransformOrigin = new(.5, .5), RenderTransform = new RotateTransform { Angle = -90 }
            };
            replayRing = new Grid { IsHitTestVisible = false, Children =
            {
                new Ellipse { Stroke = ShellChromePalette.Brush(railPalette.Text with { A = 64 }), StrokeThickness = stroke },
                replayArc
            }};
            art.Children.Insert(0, replayRing);
        }
        if (IsWide && replayRing.Children.Count == 2)
            replayRing.Children.Add(new Ellipse { Width = 15, Height = 15, Fill = ShellChromePalette.Brush(railPalette.Recording) });
        if (!IsWide && replayRing.Children.Count == 3) replayRing.Children.RemoveAt(2);
        replayRing.Width = replayRing.Height = diameter;
        var length = Math.PI * (diameter - stroke) / stroke;
        replayArc!.Visibility = value > 0 ? Visibility.Visible : Visibility.Collapsed;
        replayArc.StrokeDashArray = value >= 1 ? new DoubleCollection() : new DoubleCollection { length * value, length };
        ringPaint = (value, diameter, railPalette);
        SetBrand(false);
    }

    private void SetBrand(bool overArtwork)
    {
        var size = (float)iconSize;
        if (artworkBackground)
        {
            // Keep the app mark away from captions at the bottom of a cover.
            panel.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Margin = new(0);
            panel.CenterPoint = new(size / 2, size / 2, 0);
            panel.Scale = new(22 / size, 22 / size, 1);
            panel.Translation = new(20 - (float)slotWidth / 2, 20 - (float)DesktopBody / 2, 0);
            panel.Visibility = Visibility.Visible;
            return;
        }
        var side = IsWide && (wideImage || !wideFragment);
        panel.HorizontalAlignment = side ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        panel.Margin = side ? new(9 + (overArtwork ? (CoverSize - iconSize) / 2 : 0), 0, 0, 0) : new(0);
        var scale = overArtwork ? .34f : replayRing is null ? 1f : .69f;
        panel.CenterPoint = new(size / 2, size / 2, 0);
        panel.Translation = overArtwork ? new(-.27f * (float)CoverSize, .19f * (float)CoverSize, 0) : default;
        panel.Scale = new(scale, scale, 1);
        panel.Visibility = mosaic != null || (IsWide && replayRing != null) || (decoration != null && !overArtwork && !wideImage) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StopClock()
    {
        if (clock is null) return;
        clock.Stop();
        clock.Tick -= ProgressTick;
        clock = null;
    }

    private void ProgressTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!ReferenceEquals(sender, clock)) return;
        if (!IsLoaded || lastReport?.Activity.Icon?.ProgressTimestamp is not long start ||
            decoration?.AdvanceDockProgress(start) != true) StopClock();
    }
    internal bool SetLiveIcon(WidgetPresentationActivity? report, ImageSource? artwork, AppearanceSettings appearance, bool animations)
    {
        if (!CanPaintIcon || report?.Activity.Icon is not { } content || report.IconStyles is null ||
            report.WorkerRun is null || item is null || item.Id != report.Authority.WidgetId ||
            item.InstanceId != report.Authority.WidgetInstanceId || item.RuntimeGeneration != report.Authority.RuntimeGeneration)
        {
            ClearLiveIcon();
            return false;
        }
        if (lastReport != null && (lastReport.WorkerRun != report.WorkerRun || lastReport.Authority != report.Authority))
            ClearLiveIcon();
        try
        {
            if (decoration is null)
            {
                // Exactly the passive fragment presenter used for inline focus
                // content. Never attach session, browser, input or action routing.
                decoration = new(presentationOnly: true) { IsDockFragment = true, IsHitTestVisible = false };
                var descriptor = item;
                decoration.ResolvePackageIconAsync = (asset, token) => resolve(descriptor, asset.AssetId, token);
                decoration.DockTextChanged = DockTextChanged;
                decoration.SetAutomaticFocusEnabled(false);
                decoration.SetPresentationInputEnabled(false);
                clip = new Border { Child = decoration, CornerRadius = new(9), IsHitTestVisible = false };
                // ClearLiveIcon removes the presenter but keeps the cover for reuse.
                // On the next reveal the new caption must still paint above the shade.
                art.Children.Insert(coverFrame == null ? 0 : art.Children.IndexOf(coverFrame) + 1, clip);
            }
            decoration.AnimationBrowser = AnimationBrowser;
            decoration.SetRailSignals(RailSignalTrack);
            decoration.SuspendElementMotion(false);
            var wide = IsWide && content.WideRoot != null;
            var tall = DesktopCard && wide && content.TallRoot != null && DesktopBody >= content.MinimumHeight + 16;
            var background = tall && content.TallArtworkBackground;
            var changed = wideFragment != wide || tallFragment != tall || background != artworkBackground;
            tallFragment = tall;
            artworkBackground = background;
            wideFragment = wide;
            wideImage = wide && !background && content.ImageNode() != null;
            var inset = DockDetailInset(wideImage, CoverSize);
            clip!.Height = tall ? Math.Min(DesktopBody - 16, content.PreferredHeight) : wide ? 42 : iconSize;
            clip.Width = wide ? slotWidth - inset - 9 : iconSize;
            clip.HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            clip.Margin = wide ? new(inset, 0, 0, 0) : new(0);
            clip.CornerRadius = wide ? new(0) : new(Math.Min(iconSize / 3, Math.Max(6, (railPalette?.DockRadius ?? 12) - 3)));
            clip.VerticalAlignment = background ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            if (background) clip.Margin = new(inset, 0, 0, 8);
            ShowWideImage(wideImage || background ? artwork : null, background);
            decoration.ApplyInheritedAppearance(appearance, animations);
            if (!changed && ReferenceEquals(report, lastReport) && ReferenceEquals(artwork, decoration.DockArtwork))
            {
                SetBrand(artwork != null);
                if (clock is { IsRunning: false } && content.ProgressTimestamp is long resume &&
                    decoration.AdvanceDockProgress(resume)) clock.Start();
                return true;
            }
            decoration.DockArtwork = artwork;
            decoration.ApplyDockFragment(item, report, tall ? content.TallRoot! : wide ? content.WideRoot! : content.Root);
            SetBrand(artwork != null);
            lastReport = report;
            if (content.ProgressTimestamp is long start && decoration.AdvanceDockProgress(start))
            {
                if (clock is null)
                {
                    clock = DispatcherQueue.CreateTimer();
                    clock.IsRepeating = true;
                    clock.Interval = TimeSpan.FromSeconds(1);
                    clock.Tick += ProgressTick;
                    clock.Start();
                }
            }
            else StopClock();
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ClearLiveIcon();
            Diagnostics.FrontendFailureLog.Current.Write("rail-icon", error);
            return false;
        }
    }

    private void ClearLiveIcon()
    {
        if (decoration is null) return;
        StopClock();
        artworkBackground = tallFragment = wideFragment = wideImage = false;
        ShowWideImage(null);
        lastReport = null;
        art.Children.Remove(clip!);
        clip!.Child = null;
        clip = null;
        decoration.DockTextChanged = null;
        decoration.DockArtwork = null;
        _ = decoration.DisposeAsync();
        decoration = null;
        SetBrand(false);
    }
}
