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
        if (ringPaint == (value, iconSize, railPalette)) return;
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
        replayRing.Width = replayRing.Height = iconSize;
        var length = Math.PI * (iconSize - stroke) / stroke;
        replayArc!.Visibility = value > 0 ? Visibility.Visible : Visibility.Collapsed;
        replayArc.StrokeDashArray = value >= 1 ? new DoubleCollection() : new DoubleCollection { length * value, length };
        ringPaint = (value, iconSize, railPalette);
        SetBrand(false);
    }

    private void SetBrand(bool overArtwork)
    {
        var size = (float)iconSize;
        var scale = overArtwork ? .34f : replayRing is null ? 1f : .69f;
        panel.CenterPoint = new(size / 2, size / 2, 0);
        panel.Translation = overArtwork ? new(-.27f * size, .19f * size, 0) : default;
        panel.Scale = new(scale, scale, 1);
        panel.Visibility = mosaic != null || (decoration != null && !overArtwork) ? Visibility.Collapsed : Visibility.Visible;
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
                decoration.SetAutomaticFocusEnabled(false);
                decoration.SetPresentationInputEnabled(false);
                clip = new Border { Child = decoration, CornerRadius = new(9), IsHitTestVisible = false };
                art.Children.Insert(0, clip);
            }
            clip!.Height = clip.Width = iconSize;
            clip.CornerRadius = new(Math.Min(iconSize / 3, Math.Max(6, (railPalette?.DockRadius ?? 12) - 3)));
            decoration.ApplyInheritedAppearance(appearance, animations);
            if (ReferenceEquals(report, lastReport) && ReferenceEquals(artwork, decoration.DockArtwork))
            {
                SetBrand(artwork != null);
                return true;
            }
            var scope = content.ToSnapshot();
            var authority = new WidgetPresentationAuthority(item.Id, item.RuntimeGeneration, item.PresentationGeneration,
                report.Authority.SessionGeneration, item.InstanceId, report.Sequence, scope.ActiveInputScopeId)
                { WorkerRun = report.WorkerRun };
            var parent = new WidgetPresentationFrame(authority, item, scope, report.IconStyles);
            decoration.DockArtwork = artwork;
            decoration.ApplyFragment(parent, content.Root, scope.ActiveInputScopeId);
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
        lastReport = null;
        art.Children.Remove(clip!);
        clip!.Child = null;
        clip = null;
        decoration.DockArtwork = null;
        _ = decoration.DisposeAsync();
        decoration = null;
        SetBrand(false);
    }
}
