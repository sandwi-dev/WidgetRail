using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

// The native Thumb still owns pointer capture, focus, range math and automation.
// Only the paint is suppressed. Unknown templates and high contrast stay native.
internal sealed partial class WidgetSlider
{
    private Action? trackChanged;
    private Thumb? thumb;
    private UIElement? track, decrease;
    private bool highContrast;
    private SolidColorBrush? contrastOutline;
    private long minToken, maxToken;

    internal void TrackContrast(bool value)
    {
        if (value || highContrast)
            UpdateContrastOutline(value);
        if (highContrast == value) return;
        highContrast = value;
        RefreshTrack();
    }

    // Slider.Background paints the unplayed segment. In the app's contrast
    // mode it can be the same color as the window. Outline only the native
    // track so the full range remains visible even at zero or on pointer over.
    private void UpdateContrastOutline(bool enabled)
    {
        if (GetTemplateChild("HorizontalTrackRect") is not Rectangle rail) return;
        if (enabled)
        {
            if (rail.Stroke != null && !ReferenceEquals(rail.Stroke, contrastOutline)) return;
            var color = Shell.ShellChromePalette.WindowColors().Foreground;
            contrastOutline ??= new SolidColorBrush(color);
            if (contrastOutline.Color != color) contrastOutline.Color = color;
            if (rail.Stroke == null) rail.Stroke = contrastOutline;
        }
        else if (contrastOutline != null && ReferenceEquals(rail.Stroke, contrastOutline))
            rail.ClearValue(Shape.StrokeProperty);
    }

    internal void ObserveTrack(Action update)
    {
        bool first = trackChanged == null;
        trackChanged += update;
        if (!first) return;
        ValueChanged += OnTrackValue;
        SizeChanged += OnTrackSize;
        minToken = RegisterPropertyChangedCallback(MinimumProperty, OnTrackRange);
        maxToken = RegisterPropertyChangedCallback(MaximumProperty, OnTrackRange);
        RefreshTrack();
    }

    internal void ForgetTrack(Action update)
    {
        trackChanged -= update;
        if (trackChanged != null) return;
        ValueChanged -= OnTrackValue;
        SizeChanged -= OnTrackSize;
        UnregisterPropertyChangedCallback(MinimumProperty, minToken);
        UnregisterPropertyChangedCallback(MaximumProperty, maxToken);
        RestoreNativeTrack();
    }

    private void OnTrackValue(object sender, RangeBaseValueChangedEventArgs args) => trackChanged?.Invoke();
    private void OnTrackSize(object sender, SizeChangedEventArgs args) => trackChanged?.Invoke();
    private void OnTrackRange(DependencyObject sender, DependencyProperty property) => trackChanged?.Invoke();

    internal (double Start, double Position, double End)? TrackRange()
    {
        if (thumb == null || container == null || !(ActualWidth > 0)) return null;
        double start = Padding.Left + container.Margin.Left + thumb.Width / 2;
        double end = ActualWidth - Padding.Right - container.Margin.Right - thumb.Width / 2;
        double ratio = Maximum > Minimum ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1) : 0;
        return end > start ? (start, start + ratio * (end - start), end) : null;
    }

    private void RefreshTrack()
    {
        if (trackChanged == null) return;
        if (highContrast) RestoreNativeTrack();
        else if (thumb == null && horizontalTemplate != null && container != null &&
            GetTemplateChild("HorizontalTrackRect") is UIElement rail &&
            GetTemplateChild("HorizontalDecreaseRect") is UIElement fill &&
            GetTemplateChild("HorizontalThumb") is Thumb handle && double.IsFinite(handle.Width))
        {
            thumb = handle;
            track = rail;
            decrease = fill;
            rail.Opacity = fill.Opacity = handle.Opacity = 0;
        }
        trackChanged.Invoke();
    }

    private void RestoreNativeTrack()
    {
        if (thumb == null) return;
        track!.ClearValue(OpacityProperty);
        decrease!.ClearValue(OpacityProperty);
        thumb.ClearValue(OpacityProperty);
        track = decrease = thumb = null;
    }
}
