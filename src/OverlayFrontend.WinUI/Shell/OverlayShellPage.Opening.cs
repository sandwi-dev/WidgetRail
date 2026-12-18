using Microsoft.UI.Xaml;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using Microsoft.UI.Xaml.Controls;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private WidgetOpeningIndicator? openingIndicator;
    private bool awaitingDesktopSurface;
    private WidgetCompositionMotion? desktopReveal;

    private void PrepareDesktopSurface(string? target)
    {
        // There is no outgoing widget on the desktop. Keep the last widget's
        // material out of view, but leave WidgetHost mounted for native layout.
        // A second selection while loading inherits the wait until one commits.
        if (awaitingDesktopSurface && !showingStoppedWidget)
            WidgetSurface.Visibility = Visibility.Visible;
        awaitingDesktopSurface = target != null && target != activeWidget && !startupPresentationPending;
        if (awaitingDesktopSurface) WidgetSurface.Visibility = Visibility.Collapsed;
    }

    private void StopDesktopReveal()
    {
        desktopReveal?.Dispose();
        desktopReveal = null;
    }

    private async Task RevealDesktopSurfaceAsync()
    {
        var options = WidgetMotionOptions.From(Appearance, systemUi.AnimationsEnabled);
        if (!visible || retired || options.Reduced || !Appearance.AnimateOverlayVisibility ||
            ShellChromePalette.Resolve(ShellPalette, Appearance).HighContrast) return;
        // Paint and the native backdrop are separate layers. Fade both with
        // the final content, without scaling text or blocking focus admission.
        try
        {
            using var content = WidgetCompositionTarget.ForOpacity(WidgetHost);
            using var paint = WidgetCompositionTarget.ForOpacity(WidgetSurface.Paint);
            using var acrylic = WidgetSurface.HasDesktopAcrylic ? WidgetCompositionTarget.ForOpacity(WidgetSurface.Backdrop) : null;
            using var motion = new WidgetCompositionMotion(content.Compositor, DispatcherQueue);
            desktopReveal = motion;
            var recipe = new WidgetMotionRecipe(WidgetMotionPose.Identity with { Opacity = 0 },
                WidgetMotionPose.Identity, options.Duration(180));
            var layers = new List<WidgetMotionPlayback> { new(content, recipe), new(paint, recipe) };
            if (acrylic != null) layers.Add(new(acrylic, recipe));
            try { await motion.PlayAsync(layers); }
            finally { if (desktopReveal == motion) desktopReveal = null; }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Diagnostics.FrontendFailureLog.Current.Write("desktop-widget-reveal", error); }
    }

    private void InitializeOpeningIndicator()
    {
        openingIndicator = new(ResolveTrayIconAsync) { VerticalAlignment = VerticalAlignment.Bottom };
        Canvas.SetZIndex(openingIndicator, 10);
        ShellOverlayLayer.Children.Add(openingIndicator);
        openingIndicator.SizeChanged += (_, _) => PositionOpeningIndicator();
    }

    private void BeginOpening(long version, string id, bool overlayReopen)
    {
        if (!visible || retired) return;
        var descriptor = catalogItems.FirstOrDefault(item => item.Id == id);
        // This changes feedback timing only. A newer snapshot from the same
        // owner can be pending and SelectAsync still performs full admission.
        bool resuming = overlayReopen && id == activeWidget && !RecoveryVisible && !RadialOpen &&
            descriptor is { IsStopped: false } && retainedSurfaces.TryGetValue(id, out var retained) &&
            retained.Frame is { } frame && ReferenceEquals(retained.Presenter, surface) &&
            surface is { IsLoaded: true, Visibility: Visibility.Visible, Opacity: > 0, ActualWidth: > 0, ActualHeight: > 0 } &&
            owner?.Session.GetState(id) is { Failure: null, LastGood: { } latest } &&
            SameSurfaceOwner(frame.Descriptor, descriptor) && SameSurfaceOwner(frame.Descriptor, latest.Descriptor) &&
            frame.Authority.SessionGeneration == latest.Authority.SessionGeneration &&
            frame.Authority.WorkerRun == latest.Authority.WorkerRun;
        StatusChrome.Visibility = Visibility.Collapsed;
        if (!startupPresentationPending)
            openingIndicator?.Begin(version, descriptor, resuming);
        PositionOpeningIndicator();
    }

    private void PositionOpeningIndicator()
    {
        if (openingIndicator is not { } indicator || indicator.IsCompleting) return;
        indicator.HorizontalAlignment = WidgetSurface.HorizontalAlignment;
        if (awaitingDesktopSurface && !RadialOpen)
        {
            indicator.VerticalAlignment = VerticalAlignment.Center;
            indicator.Margin = new(16);
            indicator.MaxWidth = Math.Max(1, Math.Min(360, shellViewport.Width - 80 / Appearance.InterfaceScale));
            return;
        }
        var height = RadialOpen ? radialView?.Height ?? 0 : WidgetSurface.Height;
        if (!double.IsFinite(height)) height = 0;
        // Stay near the top of the presented surface, above radial controls.
        var available = ShellOverlayLayer.Height;
        var badgeHeight = Math.Max(70, indicator.ActualHeight);
        var gap = RadialOpen ? height + 24 : Appearance.RailAtTop ? 16 : height - badgeHeight - 16;
        var inset = Math.Max(16, Math.Min(gap, available - badgeHeight - 8));
        indicator.VerticalAlignment = ContentAnchor;
        indicator.Margin = Appearance.RailAtTop ? new(16, inset, 16, 0) : new(16, 0, 16, inset);
        indicator.MaxWidth = Math.Max(1, Math.Min(360, shellViewport.Width > 0 ? shellViewport.Width - 80 / Appearance.InterfaceScale : 360));
    }
}
