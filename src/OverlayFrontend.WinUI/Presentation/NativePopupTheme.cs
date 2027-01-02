using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;

namespace WidgetRail.OverlayFrontend.WinUI.Presentation;

/// <summary>
/// A host-owned theme context for native popups, whose visual trees leave their
/// declaration's ancestor chain. Leases retain only open controls and update
/// their existing brushes when appearance changes; native templates/input remain.
/// </summary>
internal sealed partial class NativePopupTheme
{
    private static readonly ConditionalWeakTable<FrameworkElement, NativePopupTheme> Owners = new();
    private readonly HashSet<Lease> leases = [];
    private readonly SolidColorBrush surface = new(), ink = new(), muted = new(), selected = new(), selectedInk = new(), border = new(), focus = new(), key = new();
    private readonly SolidColorBrush clear = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush dockBorder = new();
    private IReadOnlyDictionary<string, BridgeNodeRenderStyles>? styles;
    private AppearanceSettings appearance = AppearanceSettings.Default;
    private double fontSize = 16;
    private FontFamily? font;
    private Windows.UI.Text.FontWeight fontWeight = new() { Weight = 400 };
    private ShellChromePalette? palette;
    private readonly LinearGradientBrush panelPaint = new() { StartPoint = new(0, 0), EndPoint = new(0, 1) };
    private double cornerRadius = 10;
    private Style? menuPresenterStyle;
    private readonly Dictionary<Control, NativePopupSelection> decorations = [];

    internal void Attach(FrameworkElement root) { Owners.Remove(root); Owners.Add(root, this); }
    internal static IDisposable? Menu(MenuFlyout menu, FrameworkElement origin)
    { var owner = Find(origin); return owner?.TrackMenu(menu); }
    internal static IDisposable Dialog(ContentDialog dialog, FrameworkElement origin)
    {
        var owner = Find(origin);
        var placement = new NativeDialogPresentation(dialog, origin, () => owner?.ApplyDialogParts(dialog));
        // Native dialogs leave their origin's visual tree. Nested selection menus
        // still need the same theme authority for the lifetime of this presentation.
        if (owner is not null) { Owners.Remove(dialog); Owners.Add(dialog, owner); }
        void Detach() { if (owner is not null && Owners.TryGetValue(dialog, out var current) && ReferenceEquals(current, owner)) Owners.Remove(dialog); }
        try { return new DialogLease(owner?.Track(() => { owner.Apply(dialog); owner.ApplyDialogParts(dialog); }), placement, Detach); }
        catch { Detach(); placement.Dispose(); throw; }
    }
    private sealed class DialogLease(IDisposable? theme, IDisposable placement, Action detach) : IDisposable
    {
        private bool disposed;
        public void Dispose() { if (disposed) return; disposed = true; placement.Dispose(); theme?.Dispose(); detach(); }
    }
    private static NativePopupTheme? Find(FrameworkElement origin)
    {
        for (DependencyObject? current = origin; current is not null; current = PresentationLayers.LogicalParent(current))
            if (current is FrameworkElement element && Owners.TryGetValue(element, out var owner)) return owner;
        return null;
    }
    // Desktop panels live outside a very short XAML island. Size both
    // their menus and nested widget selects against the same monitor.
    internal Windows.Foundation.Size? DesktopRoom { get; set; }
    private IDisposable TrackMenu(MenuFlyout menu)
    {
        if (DesktopRoom.HasValue) menu.ShouldConstrainToRootBounds = false;
        var controls = MenuItems(menu.Items).OfType<Control>().ToArray();
        // Item resources are already set before opening. Loading attaches a
        // presenter (including for submenus) and establishes the focus state.
        // Neither changes the theme of the rest of the menu.
        RoutedEventHandler loaded = (sender, _) =>
        {
            var control = (Control)sender;
            if (menuPresenterStyle is { } style) ApplyPresenter(control, style);
            PaintMenuItem(control);
        };
        RoutedEventHandler changed = (sender, _) => PaintMenuItem((Control)sender);
        foreach (var control in controls)
        { control.GotFocus += changed; control.LostFocus += changed; control.Loaded += loaded; decorations.Add(control, new(control)); }
        return Track(() => Apply(menu), () =>
        { foreach (var control in controls)
          { control.GotFocus -= changed; control.LostFocus -= changed; control.Loaded -= loaded; if (decorations.Remove(control, out var decoration)) decoration.Dispose(); } });
    }
    private Lease Track(Action apply, Action? release = null)
    {
        var lease = new Lease(this, apply, release); leases.Add(lease);
        try { apply(); return lease; } catch { lease.Dispose(); throw; }
    }
    internal sealed class Lease(NativePopupTheme owner, Action apply, Action? release) : IDisposable
    {
        internal void Apply() { if (owner.leases.Contains(this)) apply(); }
        public void Dispose() { if (owner.leases.Remove(this)) release?.Invoke(); }
    }

    internal void Update(IReadOnlyDictionary<string, BridgeNodeRenderStyles>? next, AppearanceSettings settings)
    {
        var resolved = ShellChromePalette.Resolve(next, settings);
        if (ReferenceEquals(styles, next) && appearance == settings && palette == resolved) return;
        styles = next; appearance = settings; palette = resolved; menuPresenterStyle = null;
        surface.Color = resolved.Surface; ink.Color = resolved.Text; muted.Color = resolved.Muted;
        selected.Color = ShellChromePalette.Composite(resolved.Surface, resolved.Selected); selectedInk.Color = resolved.SelectedText;
        focus.Color = resolved.Focus;
        border.Color = resolved.HighContrast ? resolved.Focus : resolved.Muted with { A = (byte)Math.Round(resolved.Muted.A * .55) };
        // The dock frame is a surface edge, not a menu separator or a focus
        // ring. Preserve the theme's panel hairline. Limit opaque theme strokes
        // over acrylic, where they can otherwise read as a selection outline.
        var edge = next?.GetValueOrDefault("panel")?.Base.GetValueOrDefault("border-color")?.Text is { } stroke &&
            NativeComputedStyleAdapter.TryColor(stroke, out var color) ? color : resolved.Text with { A = 41 };
        dockBorder.Color = resolved.HighContrast ? resolved.Focus : edge with { A = Math.Min(edge.A, (byte)64) };
        panelPaint.GradientStops.Clear();
        panelPaint.GradientStops.Add(new() { Offset = 0, Color = Shade(resolved.Surface, .06) });
        panelPaint.GradientStops.Add(new() { Offset = .5, Color = resolved.Surface });
        panelPaint.GradientStops.Add(new() { Offset = 1, Color = Shade(resolved.Surface, -.06) });
        cornerRadius = Math.Clamp(OverlaySurfacePaint.CornerRadius(next) * .75, 0, 12);
        key.Color = resolved.HighContrast ? resolved.Surface : ShellChromePalette.Blend(resolved.Surface, resolved.Text, .055);
        fontSize = Math.Clamp((next?.GetValueOrDefault("body")?.Base.GetValueOrDefault("font-size")?.Number ?? 16) * settings.TextScale, 8, 96);
        font = next?.GetValueOrDefault("body")?.Base.GetValueOrDefault("font-family")?.Text is { Length: > 0 } family ? new FontFamily(family) : null;
        var authoredWeight = next?.GetValueOrDefault("body")?.Base.GetValueOrDefault("font-weight");
        ushort weight = authoredWeight?.Number is { } number ? (ushort)Math.Clamp(number, 100, 900) :
            authoredWeight?.Text == "bold" ? (ushort)700 : (ushort)400;
        fontWeight = new() { Weight = WidgetAccessibilityPolicy.From(settings).FontWeight(weight) ?? weight };
        UpdateDialogPalette(resolved);
        foreach (var lease in leases.ToArray()) lease.Apply();
    }

    // Like MenuFlyout, Flyout hosts its presenter in a separate popup root.
    // Style the host chrome only. Child widget views retain their own WRSS.
    internal IDisposable Panel(Flyout flyout, DesktopAcrylicSurface frame, TextBlock heading, ContentControl content)
    {
        Attach(frame);
        return Track(() =>
        {
            double zoom = appearance.InterfaceScale;
            // Use one material, with the same tint and Windows fallback as a
            // pinned surface. The native popup still owns input and dismissal.
            var style = new Style(typeof(FlyoutPresenter));
            style.Setters.Add(new Setter(Control.BackgroundProperty, clear));
            style.Setters.Add(new Setter(Control.ForegroundProperty, ink));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(cornerRadius * zoom)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, DesktopRoom is { } room
                ? Math.Max(120, room.Width - 40) + 34 * zoom : double.PositiveInfinity));
            flyout.FlyoutPresenterStyle = style;
            frame.Paint.Padding = new(14 * zoom);
            frame.Paint.BorderThickness = new((palette?.HighContrast == true ? 2 : 1) * zoom);
            frame.Paint.BorderBrush = dockBorder;
            frame.Paint.CornerRadius = new(cornerRadius * zoom);
            bool glass = frame.ApplyMaterial(palette is { HighContrast: false } && appearance.AcrylicEffects &&
                appearance.Transparency == TransparencyPreference.Full, surface.Color);
            frame.Paint.Background = glass ? clear : ResolvedPanel;
            heading.Foreground = ink;
            heading.FontSize = fontSize * zoom * 1.18;
            heading.FontWeight = new() { Weight = Math.Max((ushort)600, fontWeight.Weight) };
            content.Foreground = ink;
            content.FontSize = fontSize * zoom;
            if (font != null) heading.FontFamily = content.FontFamily = font;
        }, () => { frame.Retire(); Owners.Remove(frame); });
    }

    private void Apply(MenuFlyout menu)
    {
#if ENABLE_WIDGET_VALIDATION
        ++MenuPasses;
#endif
        // Flyouts live outside OverlayScaleRoot's transform. Apply its layout
        // zoom once here so native popup metrics match the originating widget.
        var zoom = appearance.InterfaceScale;
        var style = menuPresenterStyle;
        if (style is null)
        {
            style = new Style(typeof(MenuFlyoutPresenter));
            style.Setters.Add(new Setter(Control.BackgroundProperty, ResolvedPanel));
            style.Setters.Add(new Setter(Control.ForegroundProperty, ink));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, DesktopRoom.HasValue ? dockBorder : border));
            style.Setters.Add(new Setter(Control.FontSizeProperty, fontSize * zoom));
            style.Setters.Add(new Setter(Control.FontWeightProperty, fontWeight));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6 * zoom)));
            style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(cornerRadius * zoom)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(zoom)));
            var maxWidth = DesktopRoom is { } area ? Math.Min(area.Width, 580 * zoom * Math.Max(1, appearance.TextScale)) :
                360 * zoom * Math.Max(1, appearance.TextScale);
            style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, Math.Min(220 * zoom, maxWidth)));
            style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, maxWidth));
            if (font is not null) style.Setters.Add(new Setter(Control.FontFamilyProperty, font));
            menuPresenterStyle = style;
        }
        menu.MenuFlyoutPresenterStyle = style;
        foreach (var item in MenuItems(menu.Items))
        {
            if (item is MenuFlyoutSeparator separator)
            { separator.Resources["MenuFlyoutSeparatorBackground"] = border; continue; }
            if (item is not Control control) continue;
#if ENABLE_WIDGET_VALIDATION
            ++StyledControls;
#endif
            ApplyPresenter(control, style);
            control.FontSize = fontSize * zoom;
            control.FontWeight = fontWeight;
            control.MinHeight = 48 * zoom * Math.Max(1, appearance.TextScale);
            control.Padding = new Thickness(18 * zoom, 8 * zoom, 12 * zoom, 8 * zoom);
            control.CornerRadius = new(cornerRadius * .65 * zoom);
            if (font is not null) control.FontFamily = font;
            else control.ClearValue(Control.FontFamilyProperty);
            foreach (var prefix in new[] { "MenuFlyoutItem", "MenuFlyoutSubItem", "ToggleMenuFlyoutItem" })
            foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
            {
                var active = state is "PointerOver" or "Pressed";
                control.Resources[prefix + "Background" + state] = active ? selected : clear;
                control.Resources[prefix + "Foreground" + state] = state == "Disabled" ? muted : active ? selectedInk : ink;
                control.Resources[prefix + "KeyboardAcceleratorTextForeground" + state] = muted;
                control.Resources[prefix + "CheckGlyphForeground" + state] = state == "Disabled" ? muted : active ? selectedInk : ink;
            }
            control.Resources["MenuFlyoutSubItemChevron"] = focus;
            control.FocusVisualPrimaryBrush = focus;
            control.UseSystemFocusVisuals = palette?.HighContrast == true;
            PaintMenuItem(control);
        }
    }

    private void ApplyPresenter(Control control, Style style)
    {
        for (var ancestor = VisualTreeHelper.GetParent(control); ancestor is not null;
            ancestor = VisualTreeHelper.GetParent(ancestor))
        {
            if (ancestor is not MenuFlyoutPresenter presenter) continue;
            if (!ReferenceEquals(presenter.Style, style)) presenter.Style = style;
            if (DesktopRoom is { } room) presenter.MaxHeight = room.Height;
            else if (presenter.XamlRoot is { } root) presenter.MaxHeight = Math.Max(48, root.Size.Height - 32);
            break;
        }
    }

    private static IEnumerable<MenuFlyoutItemBase> MenuItems(IEnumerable<MenuFlyoutItemBase> items)
    {
        foreach (var item in items)
        {
            yield return item;
            if (item is MenuFlyoutSubItem sub)
                foreach (var child in MenuItems(sub.Items)) yield return child;
        }
    }

    private void PaintMenuItem(Control control)
    {
        var active = control.IsEnabled && control.FocusState != FocusState.Unfocused;
        control.Background = active ? selected : clear;
        control.Foreground = !control.IsEnabled ? muted : active ? selectedInk : ink;
        if (decorations.TryGetValue(control, out var decoration))
            decoration.Apply(active, palette?.HighContrast == true, appearance.InterfaceScale,
                cornerRadius * .65, selected.Color, focus.Color);
    }

    private Brush ResolvedPanel => palette?.HighContrast == true ? surface : panelPaint;
    private static Windows.UI.Color Shade(Windows.UI.Color color, double amount)
    {
        byte Channel(byte value) => (byte)Math.Clamp(Math.Round(amount >= 0 ? value + (255 - value) * amount : value * (1 + amount)), 0, 255);
        return Windows.UI.Color.FromArgb(color.A, Channel(color.R), Channel(color.G), Channel(color.B));
    }

    private void Apply(ContentDialog dialog)
    {
        var zoom = appearance.InterfaceScale;
        var size = fontSize * zoom;
        dialog.FontSize = size;
        dialog.BorderThickness = new Thickness(zoom);
        dialog.CornerRadius = new CornerRadius(cornerRadius * zoom);
        dialog.FontWeight = fontWeight;
        if (font is not null) dialog.FontFamily = font;
        else dialog.ClearValue(Control.FontFamilyProperty);
        SetDialogResource(dialog, "ControlContentThemeFontSize", size);
        if (dialog is HostChoiceDialog hostChoices) hostChoices.ApplyListTypography(size);
        if (dialog is WidgetTextEntryDialog textEntry) textEntry.ApplyPopupMetrics(zoom, size, fontWeight, font);
        SetDialogResource(dialog, "TextControlSelectionHighlightColor", dialogSelected);
        SetDialogResource(dialog, "TextControlHeaderForeground", dialogText);
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            SetDialogResource(dialog, "TextControlButtonForeground" + state, state == "Disabled" ? dialogDescription : dialogText);
            SetDialogResource(dialog, "TextControlButtonBackground" + state, state is "PointerOver" or "Pressed" ? dialogSelected : clear);
        }
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            SetDialogResource(dialog, "TextControlBackground" + state, dialogButton);
            SetDialogResource(dialog, "TextControlForeground" + state, state == "Disabled" ? dialogDescription : dialogText);
            SetDialogResource(dialog, "TextControlPlaceholderForeground" + state, dialogDescription);
            SetDialogResource(dialog, "TextControlBorderBrush" + state, state == "Focused" ? dialogFocus : dialogBorder);
        }
        ApplyDialogResources(dialog);
    }
}
