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
    private WidgetViewPresenter? decoration;
    private Border? clip;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? clock;
    private Grid? replayRing;
    private Ellipse? replayArc;
    private (double Value, double Size, ShellChromePalette? Palette)? ringPaint;

    internal void SetReplayRing(double? ready)
    {
        if (!ready.HasValue || iconSize < 24 || !IsLoaded || disposed || railPalette == null)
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
        var side = IsWide && (wideImage || !wideFragment);
        panel.HorizontalAlignment = side ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        panel.Margin = side ? new(9, 0, 0, 0) : new(0);
        var scale = overArtwork ? .34f : replayRing is null ? 1f : .69f;
        panel.CenterPoint = new(size / 2, size / 2, 0);
        panel.Translation = overArtwork ? new(-.27f * size, .19f * size, 0) : default;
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
        if (disposed || !IsLoaded || report?.Activity.Icon is not { } content || report.IconStyles is null ||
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
                art.Children.Insert(0, clip);
            }
            decoration.AnimationBrowser = AnimationBrowser;
            decoration.SuspendElementMotion(false);
            var wide = IsWide && content.WideRoot != null;
            var changed = wideFragment != wide;
            wideFragment = wide;
            wideImage = wide && content.ImageNode() != null;
            var inset = DockDetailInset(wideImage, iconSize);
            clip!.Height = wide ? 42 : iconSize;
            clip.Width = wide ? slotWidth - inset - 9 : iconSize;
            clip.HorizontalAlignment = wide ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            clip.Margin = wide ? new(inset, 0, 0, 0) : new(0);
            clip.CornerRadius = wide ? new(0) : new(Math.Min(iconSize / 3, Math.Max(6, (railPalette?.DockRadius ?? 12) - 3)));
            ShowWideImage(wideImage ? artwork : null);
            decoration.ApplyInheritedAppearance(appearance, animations);
            if (!changed && ReferenceEquals(report, lastReport) && ReferenceEquals(artwork, decoration.DockArtwork))
            {
                SetBrand(artwork != null);
                if (clock is { IsRunning: false } && content.ProgressTimestamp is long resume &&
                    decoration.AdvanceDockProgress(resume)) clock.Start();
                return true;
            }
            decoration.DockArtwork = artwork;
            decoration.ApplyDockFragment(item, report, wide ? content.WideRoot! : content.Root);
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
        wideFragment = wideImage = false;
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
