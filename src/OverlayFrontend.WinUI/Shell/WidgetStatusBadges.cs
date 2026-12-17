using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
namespace WidgetRail.OverlayFrontend.WinUI.Shell;

/// <summary>Non-interactive adornments. The containing widget remains the single focus target.</summary>
internal sealed partial class WidgetStatusBadges : Grid
{
    private (WidgetStatus Status, ShellChromePalette Palette, bool Compact, bool Integrated)? rendered;
    private TimeSpan travel;
    private ProductionShellGeometry.DockPose? lastPose;
    internal void Place(ProductionShellGeometry.DockPose pose, TimeSpan duration)
    {
        if (travel != duration)
        {
            travel = duration;
            primary.TranslationTransition = duration == TimeSpan.Zero ? null : new() { Duration = duration };
            secondary.TranslationTransition = duration == TimeSpan.Zero ? null : new() { Duration = duration };
        }
        lastPose = pose;
        if (primary.Visibility == Visibility.Visible) primary.Translation = new(pose.BadgeX, pose.BadgeTop, 0);
        if (secondary.Visibility == Visibility.Visible)
            secondary.Translation = rendered?.Integrated == true
                ? new(pose.DotX, pose.DotY, 0) : new(pose.BadgeX, pose.BadgeBottom, 0);
    }
    // Keep transient badges inside the current slot. Measure the actual count
    // (including scaled text) without feeding it back into the rail layout.
    internal double TrailingInset()
    {
        static double MeasureBadge(Border badge)
        {
            if (badge.Visibility != Visibility.Visible) return 0;
            badge.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            return badge.DesiredSize.Width + 4;
        }
        return Math.Max(MeasureBadge(primary), MeasureBadge(secondary));
    }

    private readonly Border primary = Badge(VerticalAlignment.Top);
    private readonly Border secondary = Badge(VerticalAlignment.Bottom);
    internal WidgetStatusBadges()
    {
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(primary, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(secondary, AccessibilityView.Raw);
        Children.Add(primary); Children.Add(secondary);
    }
    private static Border Badge(VerticalAlignment vertical) => new()
    {
        MinWidth = 18, Height = 18, Padding = new(3, 0, 3, 0), CornerRadius = new(9), BorderThickness = new(1),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = vertical, Visibility = Visibility.Collapsed,
    };
    internal void Update(WidgetStatus status, ShellChromePalette palette, bool compact, bool integratedRecording = false)
    {
        if (rendered == (status, palette, compact, integratedRecording)) return;
        rendered = (status, palette, compact, integratedRecording);
        if (integratedRecording && status.Recording)
        {
            Paint(primary, status.Pending > 0 ? WidgetStatusKind.Notifications : WidgetStatusKind.None, status.Count, palette);
            secondary.Visibility = Visibility.Visible;
            secondary.MinWidth = 0;
            secondary.Padding = new(0);
            secondary.Height = secondary.Width = 12;
            secondary.CornerRadius = new(6);
            secondary.BorderThickness = new(1.5);
            secondary.BorderBrush = ShellChromePalette.Brush(palette.Surface);
            secondary.Background = ShellChromePalette.Brush(palette.Recording);
            secondary.Child = null;
            if (lastPose is { } ready) Place(ready, TimeSpan.Zero);
            return;
        }
        secondary.Width = double.NaN;
        secondary.Height = secondary.MinWidth = 18;
        secondary.CornerRadius = new(9);
        secondary.BorderThickness = new(1);
        secondary.Padding = new(3, 0, 3, 0);
        Paint(primary, compact ? status.Radial : status.Pending > 0 ? WidgetStatusKind.Notifications : WidgetStatusKind.None, status.Count, palette);
        Paint(secondary, compact ? WidgetStatusKind.None : status.Activity, "", palette);
        if (lastPose is { } pose) Place(pose, TimeSpan.Zero);
    }
    private static void Paint(Border badge, WidgetStatusKind kind, string count, ShellChromePalette palette)
    {
        badge.Visibility = kind == WidgetStatusKind.None ? Visibility.Collapsed : Visibility.Visible;
        if (kind == WidgetStatusKind.None) return;
        // Semantic contrast from the shell palette, not brand colors or flashing states.
        var emphasized = kind is WidgetStatusKind.Notifications or WidgetStatusKind.Recording or WidgetStatusKind.Failed;
        badge.Background = ShellChromePalette.Brush(emphasized ? palette.Selected : palette.Surface);
        badge.BorderBrush = ShellChromePalette.Brush(palette.HighContrast ? palette.Text : palette.Surface);
        var foreground = ShellChromePalette.Brush(emphasized ? palette.SelectedText : palette.Text);
        if (kind == WidgetStatusKind.Recording && !palette.HighContrast)
        {
            badge.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 40, 19, 27));
            badge.Child = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10,
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 94, 110)) };
        }
        else if (kind == WidgetStatusKind.Notifications)
            badge.Child = new TextBlock { Text = count, FontSize = 10, FontWeight = new() { Weight = 600 },
                Foreground = foreground, TextAlignment = TextAlignment.Center, TextLineBounds = TextLineBounds.Tight,
                VerticalAlignment = VerticalAlignment.Center };
        else badge.Child = new FontIcon { FontFamily = new("Segoe Fluent Icons"), FontSize = 10, Foreground = foreground,
            Glyph = kind switch { WidgetStatusKind.Audio => "\uE767", WidgetStatusKind.RemotePlayback => "\uE768",
                WidgetStatusKind.Stopped => "\uE71A", WidgetStatusKind.Failed => "\uE7BA", WidgetStatusKind.Recording => "\uE7C8", _ => "" } };
        AutomationProperties.SetAccessibilityView(badge.Child, AccessibilityView.Raw);
    }
}
