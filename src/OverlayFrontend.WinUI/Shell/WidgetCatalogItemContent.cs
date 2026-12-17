using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

/// <summary>
/// Catalog content only: the containing native control owns focus, selection and input.
/// A radial or list item can reuse the icon without retaining another input surface.
/// </summary>
internal sealed partial class WidgetCatalogItemContent : ContentControl, IDisposable
{
    internal Action<WidgetPackageIconView, BridgeWidgetDescriptor>? ApplyWebAppIcon { get; set; }
    private readonly Func<BridgeWidgetDescriptor, string, CancellationToken, Task<WidgetPresentationPackageIcon>> resolve;
    private readonly StackPanel panel = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Grid stage = new();
    private readonly Grid lens = new();
    private readonly Grid art = new();
    private readonly Grid? revealViewport;
    private readonly Grid face;
    private readonly Border plate = new() { HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
    private WidgetFocusDecoration? outline;
    private WidgetMotionOptions dockMotion;
    private bool framed;
    private void PaintFocus()
    {
        if (!railTile || railPalette is not { } palette || selectionOwner is null) return;
        if (!framed && outline is null) { plate.Opacity = 0; return; }
        outline ??= WidgetFocusDecoration.Create(selectionOwner, plate);
        var stroke = (float)Math.Clamp(palette.FocusWidth, 1.5, 3);
        if (outline != null)
        {
            plate.BorderThickness = new(0);
            outline.Apply(palette.Focus, stroke, (float)plate.CornerRadius.TopLeft, -stroke, framed, dockMotion);
        }
        else
        {
            plate.BorderThickness = new(stroke);
            plate.BorderBrush = ShellChromePalette.Brush(palette.Focus);
        }
        plate.Opacity = framed ? 1 : 0;
    }

    private Grid? mosaic;
    private BridgeWidgetDescriptor[]? groupMembers;

    private double MemberSize(int count) => count == 1 ? iconSize - 8 : Math.Max(9, (iconSize - 9) / 2);

    internal void SetFolder(BridgeWidgetDescriptor[]? members, ShellChromePalette palette)
    {
        if (members == null && groupMembers == null) return;
        if (members != null && groupMembers != null && members.SequenceEqual(groupMembers) && mosaic != null)
        {
            if (mosaic.Width != iconSize)
            {
                mosaic.Width = mosaic.Height = iconSize;
                foreach (var child in mosaic.Children.OfType<WidgetPackageIconView>())
                    child.Width = child.Height = child.FontSize = MemberSize(members.Length);
            }
            mosaic.Background = ShellChromePalette.Brush(ShellChromePalette.Blend(palette.Surface, palette.Text, .15));
            return;
        }
        ClearFolder();
        if (members is null) return;
        groupMembers = members;
        panel.Visibility = Visibility.Collapsed;
        mosaic = new Grid
        {
            Width = iconSize, Height = iconSize, Padding = new(3), CornerRadius = new(9),
            Background = ShellChromePalette.Brush(ShellChromePalette.Blend(palette.Surface, palette.Text, .15)),
            RowDefinitions = { new(), new() }, ColumnDefinitions = { new(), new() }
        };
        for (var i = 0; i < members.Length; i++)
        {
            var size = MemberSize(members.Length);
            var child = new WidgetPackageIconView { Width = size, Height = size, FontSize = size, ShowPendingFallback = false, PeakPaintScale = peakPaintScale };
            child.UpdateCatalogIcon(members[i], resolve);
            ApplyWebAppIcon?.Invoke(child, members[i]);
            Grid.SetRow(child, i / 2);
            Grid.SetColumn(child, i % 2);
            if (members.Length <= 2) Grid.SetRowSpan(child, 2);
            if (members.Length == 1 || (members.Length == 3 && i == 2)) Grid.SetColumnSpan(child, 2);
            mosaic.Children.Add(child);
        }
        art.Children.Insert(0, mosaic);
    }

    private void ClearFolder()
    {
        if (mosaic is null) return;
        foreach (var icon in mosaic.Children.OfType<WidgetPackageIconView>()) icon.Dispose();
        art.Children.Remove(mosaic);
        mosaic = null;
        groupMembers = null;
        panel.Visibility = Visibility.Visible;
    }

    private readonly Border divider = new() { Width = 1, HorizontalAlignment = HorizontalAlignment.Left,
        Height = 36, Visibility = Visibility.Collapsed };
    private TimeSpan lensDuration;
    private double peakPaintScale = 1;
    private TimeSpan markerDuration;
    private double slotGap;
    internal void SetDockQuality(double peak, WidgetMotionOptions motion, double gap)
    {
        var duration = motion.Duration(165);
        if (dockMotion != motion)
        {
            dockMotion = motion;
            PaintFocus();
        }
        if (markerDuration != duration)
        {
            markerDuration = duration;
            selectedMark.OpacityTransition = duration == TimeSpan.Zero ? null : new() { Duration = duration };
        }
        // The dock scales its own visual, outside a widget's WRSS motion.
        // Prepare both glyph paint and SVG pixels once for the full travel.
        slotGap = gap;
        var scale = 1 + (IsWide ? ProductionShellGeometry.WideZoom(slotWidth, gap, peak) : peak);
        if (peakPaintScale == scale) return;
        peakPaintScale = scale;
        lens.RasterizationScale = scale;
        if (icon != null) icon.PeakPaintScale = scale;
        if (mosaic != null)
            foreach (var child in mosaic.Children.OfType<WidgetPackageIconView>()) child.PeakPaintScale = scale;
    }
    private bool railTile;
    private ShellChromePalette? railPalette;
    internal void SetRailPalette(ShellChromePalette palette, bool separated)
    {
        if (!railTile)
        {
            selectedMark.ClearValue(Border.BackgroundProperty);
            railTile = true;
        }
        if (railPalette != palette)
        {
            railPalette = palette;
            selectedMark.Background = ShellChromePalette.Brush(palette.Focus);
            plate.CornerRadius = new(Math.Max(8, palette.DockRadius));
            plate.Background = ShellChromePalette.Brush(palette.HighContrast ? palette.Surface :
                ShellChromePalette.Blend(palette.Surface, palette.Selected, .65) with { A = 188 });
            Foreground = ShellChromePalette.Brush(palette.Text);
            PaintFocus();
            divider.Background = ShellChromePalette.Brush(palette.Text with { A = palette.HighContrast ? (byte)255 : (byte)78 });
        }
        divider.Visibility = separated ? Visibility.Visible : Visibility.Collapsed;
    }

    private ProductionShellGeometry.DockPose lastPose;
    internal void SetLens(double weight, double shift, TimeSpan duration, bool pressed, bool focus = false)
    {
        var pose = ProductionShellGeometry.ArrangeIcon(tileSize, iconSize, weight, shift, pressed, focus);
        if (IsWide)
        {
            var zoom = ProductionShellGeometry.WideZoom(slotWidth, slotGap, weight);
            pose = new(pressed ? .97f : (float)(1 + zoom), 0, (float)(-1 - zoom * 12), -1, 0, -6, -1, -6);
        }
        if (framed != focus)
        {
            framed = focus;
            PaintFocus();
        }
        if (lastPose == pose && (duration == lensDuration || pose.Scale == 1)) return;
        if (duration != lensDuration)
        {
            lensDuration = duration;
            lens.ScaleTransition = duration == TimeSpan.Zero ? null : new() { Duration = duration };
            lens.TranslationTransition = duration == TimeSpan.Zero ? null : new() { Duration = duration };
        }
        if (lastPose.Scale != pose.Scale) lens.Scale = new(pose.Scale, pose.Scale, 1);
        if (lastPose.X != pose.X || lastPose.Y != pose.Y) lens.Translation = new(pose.X, pose.Y, 0);
        badges.Place(pose, duration);
        lastPose = pose;
    }

    private readonly WidgetStatusBadges badges = new() { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    internal BridgeWidgetDescriptor? Descriptor => item;
    internal WidgetPackageIconView? CatalogIcon => icon;
    internal void SetStatus(WidgetStatus value, ShellChromePalette palette)
    {
        badges.Visibility = tileSize >= 32 ? Visibility.Visible : Visibility.Collapsed;
        // Active album art already identifies local playback. Preserve the
        // remote-device, recording, failure and notification indicators.
        if (decoration?.DockArtwork != null && lastReport?.Activity.LocalAudio == true && value.Audio)
            value = value with { Audio = false };
        if (IsWide && replayRing != null) value = value with { Recording = false };
        badges.Update(value, palette, tileSize < 50, integratedRecording: replayRing != null && !IsWide);
        var inset = IsWide ? badges.TrailingInset() : 0;
        if (clip != null) clip.MaxWidth = wideFragment && inset > 9
            ? Math.Max(1, slotWidth - clip.Margin.Left - inset) : double.PositiveInfinity;
        if (caption != null) caption.MaxWidth = inset > 6
            ? Math.Max(1, slotWidth - caption.Margin.Left - inset) : double.PositiveInfinity;
    }
    private double tileSize = 64;
    private void SizeBadges()
    {
        badges.Width = IsWide ? slotWidth : tileSize;
        badges.Height = tileSize;
        plate.Height = IsWide ? Math.Min(56, tileSize - 4) : Math.Max(1, Math.Min(tileSize - 8, iconSize + 2 * ProductionShellGeometry.FocusPadding));
        plate.Width = IsWide ? slotWidth : plate.Height;
    }
    private readonly Border selectedMark = new() { Height = 4, CornerRadius = new(2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0 };
    private SelectorItem? selectionOwner;
    private long selectionToken;
    private readonly TextBlock label = new() { VerticalAlignment = VerticalAlignment.Center };
    private WidgetPackageIconView? icon;
    private BridgeWidgetDescriptor? item;
    private bool disposed;
    private double iconSize = 24;
    internal double TileSize
    {
        set
        {
            var extent = Math.Max(1, value);
            tileSize = extent; SizeBadges();
            Height = extent;
            SetSlotWidth(slotWidth > 64 ? slotWidth : extent);
            panel.VerticalAlignment = VerticalAlignment.Center;
            selectedMark.Width = Math.Max(1, Math.Min(18, extent * .28));
            selectedMark.Height = Math.Min(3, extent * .09);
            selectedMark.Margin = new(0, 0, 0, 1);
        }
    }
    internal double IconSize
    {
        get => iconSize;
        set
        {
            iconSize = double.IsFinite(value) ? Math.Clamp(value, 1, 128) : 24;
            SizeBadges();
            if (icon is not null) { icon.Width = icon.Height = iconSize; icon.FontSize = iconSize * .85; }
        }
    }

    internal WidgetCatalogItemContent(
        Func<BridgeWidgetDescriptor, string, CancellationToken, Task<WidgetPresentationPackageIcon>> resolve, bool dockSlot = false)
    {
        this.resolve = resolve;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        IsTabStop = false; IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        panel.Children.Add(label);
        art.Children.Add(panel);
        face = lens;
        if (dockSlot)
        {
            face = new();
            revealViewport = new() { Children = { face } };
            lens.Children.Add(revealViewport);
        }
        face.Children.Add(plate);
        face.Children.Add(art);
        stage.Children.Add(divider);
        stage.Children.Add(lens);
        stage.Children.Add(badges);
        stage.Children.Add(selectedMark);
        Content = stage;
        selectedMark.SetBinding(Border.BackgroundProperty, new Microsoft.UI.Xaml.Data.Binding
            { Source = this, Path = new PropertyPath(nameof(Foreground)), Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay });
        DataContextChanged += (_, args) => SetItem(args.NewValue as BridgeWidgetDescriptor);
        Loaded += (_, _) => { PresentIcon(); AttachSelection(); };
        Unloaded += (_, _) => { ReleaseIcon(); DetachSelection(); };
    }

    // Hosts can hide the label for radial items; their button supplies the accessible name.
    internal bool ShowLabel { get => label.Visibility == Visibility.Visible; set => label.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }

    internal void SetItem(BridgeWidgetDescriptor? descriptor)
    {
        if (disposed) return;
        if (!ReferenceEquals(item, descriptor)) { ReleaseCover(); ClearLiveIcon(); SetReplayRing(null); }
        if (item?.Id != descriptor?.Id) SetLens(0, 0, TimeSpan.Zero, false);
        item = descriptor;
        label.Text = descriptor?.Name ?? string.Empty;
        AutomationProperties.SetName(this, label.Text);
        if (descriptor is null) ReleaseIcon();
        else PresentIcon();
    }

    private void PresentIcon()
    {
        if (disposed || !IsLoaded || item is not { } captured) return;
        if (icon is null)
        {
            icon = new() { Width = IconSize, Height = IconSize, FontSize = IconSize * .85, ShowPendingFallback = false, PeakPaintScale = peakPaintScale };
            panel.Children.Insert(0, icon);
        }
        icon.UpdateCatalogIcon(captured, resolve);
        ApplyWebAppIcon?.Invoke(icon, captured);
    }

    private void ReleaseIcon()
    {
        ReleaseCover();
        ClearLiveIcon();
        SetReplayRing(null);
        ClearFolder();
        if (icon is null) return;
        icon.Dispose(); panel.Children.Remove(icon); icon = null;
    }

    private void AttachSelection()
    {
        DetachSelection();
        for (var ancestor = VisualTreeHelper.GetParent(this); ancestor is not null; ancestor = VisualTreeHelper.GetParent(ancestor))
            if (ancestor is SelectorItem item)
            {
                selectionOwner = item;
                selectionToken = item.RegisterPropertyChangedCallback(SelectorItem.IsSelectedProperty, (_, _) => UpdateSelection());
                UpdateSelection(); PaintFocus(); break;
            }
    }
    private void UpdateSelection() => selectedMark.Opacity = !ShowLabel && selectionOwner?.IsSelected == true ? 1 : 0;
    private void DetachSelection()
    {
        selectionOwner?.UnregisterPropertyChangedCallback(SelectorItem.IsSelectedProperty, selectionToken);
        outline?.Dispose(); outline = null;
        framed = false; plate.Opacity = 0;
        selectionOwner = null; selectedMark.Opacity = 0;
    }

    public void Dispose() { if (disposed) return; disposed = true; ReleaseIcon(); DetachSelection(); item = null; }
}

internal static class CatalogIconPresentation
{
    // An unmounted banner can measure the semantic glyph without requesting package assets.
    internal static void UpdateCatalogIcon(this WidgetPackageIconView icon, BridgeWidgetDescriptor captured,
        Func<BridgeWidgetDescriptor, string, CancellationToken, Task<WidgetPresentationPackageIcon>>? resolve)
    {
        var asset = captured.IconAssets.FirstOrDefault(candidate => candidate.AssetId == captured.PackageIcon?.AssetId);
        var generation = $"{captured.Id}|{captured.InstanceId}|{captured.RuntimeGeneration}|{captured.PresentationGeneration}|{captured.PackageContentDigest}|{asset?.SourceSha256}|{asset?.NormalizedSha256}";
        icon.Update(new() { Id = "catalog.icon", Kind = ViewNodeKind.Icon, Glyph = captured.Icon,
            PackageIcon = resolve is null ? null : captured.PackageIcon, AccessibilityLabel = captured.Name },
            resolve is null ? null : (reference, token) => resolve(captured, reference.AssetId, token), generation, null);
    }
}
