using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Motion;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class DesktopPanelBody : ContentControl
{
    internal Action<DockPresentation?>? Configure { get; set; }
}

// A separate XAML root owns the hit targets. The content, sizing and activity
// authority are shared with the overlay. Freeze slot bounds during interaction.
internal sealed class DesktopDockStrip : IDisposable
{
    private readonly Canvas row = new();
    // Anchor a popup to the full dock height at the invoking control's X.
    // A footer anchor alone lets the flyout cover the body and its neighbors.
    private readonly Border popupAnchor = new() { IsHitTestVisible = false };
    private FlyoutBase? popup;
    private Button? panelTrigger;
    internal readonly Presentation.NativePopupTheme PopupTheme = new();
    private IDisposable? activeTheme;
    private readonly List<IDisposable> menuIcons = [];
    private readonly Func<BridgeWidgetDescriptor, WidgetDockPanel, ContentControl, Func<bool>, Action> showPanel;
    private Action? retirePanel;
    private readonly List<(DesktopDockCommands? Bar, Func<DesktopDockCommand[]> Offers)> actions = [];
    internal Action? Customize { get; set; }
    internal bool HasPopup => popup != null;
    internal Action? OpeningPopup;
    internal Action? ClosedPopup;
    internal void DismissPopup() => popup?.Hide();
    internal int Neighbor(int index, int dx, int dy) => layout.Neighbor(index, dx, dy);
    private readonly ScrollViewer scroll;
    private readonly DesktopDockLayout layout;
    private readonly RailPreferences dock;
    private readonly bool top;
    private readonly ShellChromePalette palette;
    private readonly Action<BridgeWidgetDescriptor> open;
    private bool shown;
    internal bool Shown => shown;
    internal readonly List<WidgetCatalogItemContent> Tiles = [];
    internal readonly List<Button> Buttons = [];
    internal readonly DesktopAcrylicSurface Panel = new();
    internal bool AnimateActions { get; set; }
    internal bool UseAcrylic { get; set; }
    internal Func<bool>? RequiresLayout;
    internal Func<BridgeWidgetDescriptor, WidgetDockPanel, PinnedPresentationLayout?>? PanelHints;
    internal Func<BridgeWidgetDescriptor, WidgetDockPanel, bool>? PanelPinned;
    internal Func<BridgeWidgetDescriptor, string, CancellationToken, Task<WidgetRail.WidgetPresentationSession.WidgetPresentationPackageIcon>>? ResolveIcon;
    private readonly List<(int Index, Grid Target, Button Button, BridgeWidgetDescriptor Item,
        WidgetDockPanel[] Panels, string Title, Action<bool> UpdateIcon)> footers = [];
    internal Action? Refresh;
    internal Action<bool>? VisibilityChanged;
    internal double Peak { get; }
    internal double Offset => scroll.HorizontalOffset;
    internal DesktopDockLayout Layout => layout;
    internal double Width => scroll.Width + 24;
    internal double Height => layout.Height + 12;

    internal DesktopDockStrip(DesktopDockLayout layout, ShellChromePalette palette, RailPreferences dock,
        bool top, Action<BridgeWidgetDescriptor> open,
        Func<BridgeWidgetDescriptor, WidgetDockPanel, ContentControl, Func<bool>, Action> showPanel)
    {
        this.layout = layout;
        this.dock = dock;
        this.top = top;
        this.palette = palette;
        this.open = open;
        this.showPanel = showPanel;
        row.Width = layout.Width;
        row.Height = layout.Height;
        popupAnchor.Height = row.Height;
        row.Children.Add(popupAnchor);
        // A divider belongs to the column, never to the upper button's artwork.
        foreach (var x in layout.Dividers)
        {
            var divider = new Border { Width = 1, Height = Math.Round(layout.Height * .63),
                IsHitTestVisible = false, CornerRadius = new(1),
                Background = ShellChromePalette.Brush(palette.Text with { A = palette.HighContrast ? (byte)255 : (byte)72 }) };
            Canvas.SetLeft(divider, x - .5);
            Canvas.SetTop(divider, (layout.Height - divider.Height) / 2);
            row.Children.Add(divider);
        }
        var tile = Math.Min(64, layout.Height);
        Peak = ProductionShellGeometry.Lens(0, ProductionShellGeometry.DockIconSize(tile, dock.Size), tile + dock.Gap, dock.Magnification);
        scroll = new ScrollViewer { Content = row, Width = Math.Ceiling(layout.Viewport),
            HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ZoomMode = ZoomMode.Disabled, IsTabStop = false };
        scroll.ViewChanged += (_, _) => { if (shown) Refresh?.Invoke(); };
        // A cold XAML island can load after the first preparation pass.
        row.Loaded += (_, _) => { if (shown) Refresh?.Invoke(); };
        row.PointerWheelChanged += (_, args) =>
        {
            var delta = args.GetCurrentPoint(row).Properties.MouseWheelDelta;
            if (delta == 0 || scroll.ScrollableWidth <= 0) return;
            scroll.ChangeView(Math.Clamp(scroll.HorizontalOffset - delta * .75, 0, scroll.ScrollableWidth), null, null, true);
            args.Handled = true;
        };
        var viewport = new Grid { Children = { scroll } };
        if (layout.Width > layout.Viewport)
        {
            Border Cue(bool left)
            {
                var cue = new Border { IsHitTestVisible = false, HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center, Background = ShellChromePalette.Brush(palette.Surface),
                    CornerRadius = new(7), Width = 14, Height = 28, Child = new FontIcon { FontSize = 11,
                        Glyph = left ? "\uE76B" : "\uE76C", Foreground = ShellChromePalette.Brush(palette.Text) } };
                viewport.Children.Add(cue);
                return cue;
            }
            var before = Cue(true);
            var after = Cue(false);
            void UpdateCues()
            {
                before.Visibility = scroll.HorizontalOffset > .5 ? Visibility.Visible : Visibility.Collapsed;
                after.Visibility = scroll.HorizontalOffset + scroll.ViewportWidth < layout.Width - .5 ? Visibility.Visible : Visibility.Collapsed;
            }
            scroll.ViewChanged += (_, _) => UpdateCues();
            scroll.Loaded += (_, _) => UpdateCues();
            UpdateCues();
        }
        Panel.Child = viewport;
        Panel.Paint.CornerRadius = new(22);
        Panel.Paint.BorderThickness = new(dock.Style == "Minimal" && !palette.HighContrast ? 0 : 1);
        Panel.Paint.BorderBrush = ShellChromePalette.Brush(palette.Text with { A = palette.HighContrast ? (byte)255 : (byte)55 });
        PaintBackground(false);
    }

    private void PaintBackground(bool visible)
    {
        // The host hides the entire HWND. Attach acrylic lazily and keep
        // one backdrop per peer until retirement. Reconnecting a backdrop
        // before XAML commits its detach leaks a composition handle.
        var color = palette.Surface with { A = 255 };
        bool glass = Panel.ApplyMaterial(visible && UseAcrylic && dock.Style == "Floating" && !palette.HighContrast, color);
        Panel.Paint.Background = ShellChromePalette.Brush(glass ? Microsoft.UI.Colors.Transparent :
            dock.Style == "Minimal" && !palette.HighContrast ? color with { A = 222 } : color);
    }

    internal void Add(WidgetCatalogItemContent tile, BridgeWidgetDescriptor item, Func<BridgeWidgetDescriptor, DesktopDockCommand[]> offers, BridgeWidgetDescriptor[] members, WidgetDockPanel[]? shortcuts = null)
    {
        int index = Tiles.Count;
        var slot = layout.Slots[index];
        var side = Math.Min(64, Math.Min(slot.Width, slot.Height));
        var width = slot.BodyWidth;
        tile.TileSize = side;
        tile.IconSize = ProductionShellGeometry.DockIconSize(side, dock.Size);
        tile.SetSlotWidth(width);
        var bar = slot.Actions ? new DesktopDockCommands(palette, () => shown, AnimateActions, top, text =>
        {
            if (text == null) ClearReceipt();
            else _ = ShowReceiptAsync(Buttons[index], text);
        }) : null;
        if (bar != null && ResolveIcon is { } resolve)
            bar.ResolveIcon = (asset, token) => resolve(item, asset.AssetId, token);
        shortcuts ??= [];
        actions.Add((bar, () => offers(item)));
        var footer = bar != null || !slot.Split && shortcuts.Length != 0;
        tile.DesktopCard = width > 64 && slot.Height > 64;
        tile.DesktopBody = slot.Height - (footer ? 42 : 0);
        if (tile.DesktopCard || slot.Split)
        {
            tile.TileSize = tile.DesktopBody;
            var plate = new Border { Width = slot.Width, Height = slot.Height, CornerRadius = new(palette.DockRadius),
                IsHitTestVisible = false, Background = ShellChromePalette.Brush(palette.HighContrast ? palette.Surface :
                    ShellChromePalette.Blend(palette.Surface, palette.Text, .073)) };
            Canvas.SetLeft(plate, slot.X);
            Canvas.SetTop(plate, slot.Y);
            row.Children.Add(plate);
            if (footer)
            {
                var divider = new Border { Width = width - 20, Height = 1, IsHitTestVisible = false,
                    Background = ShellChromePalette.Brush(palette.Text with { A = 36 }) };
                Canvas.SetLeft(divider, slot.X + 10);
                Canvas.SetTop(divider, slot.Y + tile.DesktopBody);
                row.Children.Add(divider);
            }
        }
        var button = new Button { Content = tile, Width = width, Height = tile.DesktopBody,
            Padding = new(0), CornerRadius = new(palette.DockRadius), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new(0), DataContext = item, FocusVisualPrimaryBrush = ShellChromePalette.Brush(palette.Focus) };
        DesktopDockCommands.Style(button, palette, top);
        if (width <= 64 && slot.Height > width)
        {
            button.Height = width;
            button.FocusVisualMargin = new(-2);
        }
        Canvas.SetLeft(button, slot.X);
        Canvas.SetTop(button, slot.Y + (tile.DesktopBody - button.Height) / 2);
        button.Click += (_, _) =>
        {
            if (!shown) return;
            if (members.Length == 0) open(item);
            else ShowMembers();
        };

        void ShowMembers()
        {
            var chooser = CreateMenu();
            foreach (var member in members)
            {
                var entry = new MenuFlyoutItem { Text = member.Name };
                AutomationProperties.SetAutomationId(entry, "DesktopDock.Member." + member.Id);
                menuIcons.Add(tile.PresentMemberIcon(entry, member));
                entry.Click += (_, _) => { if (shown && popup == chooser) open(member); };
                chooser.Items.Add(entry);
                if (!member.IsStopped && member.DockPanels is { Count: > 0 } memberPanels)
                {
                    foreach (var panel in memberPanels)
                        AddPanelEntry(chooser, member, panel, button);
                }
            }
            ShowMenu(chooser, button);
        }

        // Standalone tiles and member branches use the same offers. Keep the
        // root popup as owner so only closing the entire menu retires icons.
        void AddOptions(MenuFlyout menu, BridgeWidgetDescriptor target, MenuFlyoutSubItem? branch = null)
        {
            var items = branch?.Items ?? menu.Items;
            var launch = new MenuFlyoutItem { Text = "Open " + target.Name };
            AutomationProperties.SetAutomationId(launch, "DesktopDock.Open." + target.Id);
            launch.Click += (_, _) => { if (shown && popup == menu) open(target); };
            if (branch != null) items.Add(launch);
            if (target is { IsStopped: false, PinningSupported: true, DockPanels: { } panels })
                foreach (var panel in panels) AddPanelEntry(menu, target, panel, button, branch);
            var commands = offers(target).Where(c => c.Invoke != null);
            foreach (var command in commands)
            {
                var entry = new MenuFlyoutItem { Text = command.Name };
                if (command.Glyph is { } glyph)
                    AddMenuIcon(entry, target, glyph, command.PackageIcon);
                entry.Click += async (_, _) =>
                {
                    if (!shown || popup != menu) return;
                    if (bar != null && members.Length == 0) await bar.ExecuteAsync(command);
                    else
                    {
                        var request = visibilityVersion;
                        var result = await command.Invoke!();
                        if (request == visibilityVersion && shown && button.IsLoaded && (!result.Handled || command.Presentation?.Caption != null))
                            await ShowReceiptAsync(button, result.Handled ? "Saved" : result.Reason ?? "Action unavailable");
                    }
                };
                items.Add(entry);
            }
            if (branch == null)
            {
                if (items.Count > 0) items.Add(new MenuFlyoutSeparator());
                items.Add(launch);
            }
            else if (items.Count > 1) items.Insert(1, new MenuFlyoutSeparator());
        }

        button.ContextRequested += (_, e) =>
        {
            if (!shown || popup != null) return;
            e.Handled = true;
            var menu = CreateMenu();
            if (members.Length == 0) AddOptions(menu, item);
            else foreach (var member in members)
            {
                var branch = new MenuFlyoutSubItem { Text = member.Name };
                AutomationProperties.SetAutomationId(branch, "DesktopDock.Group." + member.Id);
                menuIcons.Add(tile.PresentMemberIcon(branch, member));
                AddOptions(menu, member, branch);
                menu.Items.Add(branch);
            }
            if (members.Length > 0 && Customize != null) menu.Items.Add(new MenuFlyoutSeparator());
            AddCustomize(menu);
            ShowMenu(menu, button);
        };
        var hoverTime = AnimateActions ? TimeSpan.FromMilliseconds(105) : TimeSpan.Zero;
        button.PointerEntered += (_, _) => tile.SetLens(Peak, 0, hoverTime, false, atTop: top);
        button.PointerExited += (_, _) => tile.SetLens(0, 0, hoverTime, false, atTop: top);
        button.GotFocus += (_, _) =>
        {
            if (shown) scroll.ChangeView(layout.Reveal(index, scroll.HorizontalOffset, dock.CenterSelection), null, null, true);
        };
        tile.SetLens(0, 0, TimeSpan.Zero, false, atTop: top);
        tile.SetItem(item);
        // A group's static images need the same loading head start as
        // standalone icons, including during the return animation. No
        // worker or live artwork is requested for a collapsed group.
        if (members.Length > 0 && InViewport(index))
            tile.SetFolder(members.Take(4).ToArray(), palette);
        Tiles.Add(tile);
        Buttons.Add(button);
        row.Children.Add(button);
        if (shortcuts.Length > 0)
        {
            if (slot.Split)
            {
                AddRule(slot.X + width, slot.Y + 14, slot.Height - 28);
                AddShortcut(index, item, shortcuts, slot.X + width, slot.Y + (slot.Height - 40) / 2, slot.PanelWidth, 40);
            }
            else
            {
                var left = slot.X + slot.Width - 4 - shortcuts.Length * slot.PanelWidth;
                var y = slot.Y + slot.Height - 39;
                for (int n = 0; n < shortcuts.Length; n++)
                {
                    var x = left + n * slot.PanelWidth;
                    if (n > 0 || bar != null) AddRule(x - (n == 0 ? 2.5 : 0), y + 7, 22);
                    AddShortcut(index, item, [shortcuts[n]], x + 1, y, slot.PanelWidth - 2, 36);
                }
            }
        }
        if (bar != null)
        {
            bar.Host.Width = slot.TransportWidth;
            Canvas.SetLeft(bar.Host, slot.X + 4);
            Canvas.SetTop(bar.Host, slot.Y + slot.Height - 38);
            row.Children.Add(bar.Host);
        }
    }

    private void AddCustomize(MenuFlyout menu)
    {
        if (Customize == null) return;
        var settings = new MenuFlyoutItem { Text = "Desktop dock settings…", Icon = new SymbolIcon(Symbol.Setting) };
        AutomationProperties.SetAutomationId(settings, "DesktopDock.Settings");
        settings.Click += (_, _) =>
        {
            if (shown && popup == menu) Customize?.Invoke();
        };
        menu.Items.Add(settings);
    }

    private void AddMenuIcon(MenuFlyoutItem entry, BridgeWidgetDescriptor item, WidgetGlyph fallback, WidgetPackageIcon? asset)
    {
        var icon = new Presentation.WidgetNativePackageIcon(value => entry.Icon = value, () => entry.XamlRoot);
        menuIcons.Add(icon);
        icon.Update(fallback, asset, entry.Text, ResolveIcon is { } resolve ?
            (source, token) => resolve(item, source.AssetId, token) : null, item.PackageContentDigest, null);
    }

    private bool CanPresentPanel(BridgeWidgetDescriptor item, WidgetDockPanel panel) =>
        PanelPinned?.Invoke(item, panel) != true && (!panel.Contextual || PanelHints?.Invoke(item, panel) != null);

    private void AddPanelEntry(MenuFlyout menu, BridgeWidgetDescriptor item, WidgetDockPanel panel, Button button,
        MenuFlyoutSubItem? branch = null)
    {
        if (!CanPresentPanel(item, panel)) return;
        var entry = new MenuFlyoutItem { Text = panel.Name == item.Name ? panel.Name + " controls" : panel.Name,
            Tag = panel.LayoutId };
        AddMenuIcon(entry, item, panel.Icon, panel.PackageIcon);
        entry.Click += (_, _) =>
        {
            if (!shown || popup != menu) return;
            menu.Closed += (_, _) => { if (shown && popup == null) ShowPanel(item, panel, button); };
        };
        (branch?.Items ?? menu.Items).Add(entry);
    }

    private void AddRule(double x, double y, double height)
    {
        var line = new Border { IsHitTestVisible = false, Width = 1, Height = height,
            Background = ShellChromePalette.Brush(palette.Text with { A = palette.HighContrast ? (byte)255 : (byte)46 }) };
        Canvas.SetLeft(line, Math.Round(x));
        Canvas.SetTop(line, y);
        row.Children.Add(line);
    }

    private void AddShortcut(int index, BridgeWidgetDescriptor item, WidgetDockPanel[] panels,
        double x, double y, double width, double height)
    {
        var panel = panels[0];
        var title = item.Name + " · " + string.Join(", ", panels.Select(p => p.Name));
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, IsHitTestVisible = false };
        // The body supplies the widget identity. Give the footer a name when
        // space permits, or use the declared panel icon alongside transport.
        ContentControl? glyph = null;
        if (width >= 96)
            content.Children.Add(new TextBlock { Text = panel.Name, MaxWidth = width - 30,
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        else if (width >= 44)
            content.Children.Add(glyph = new ContentControl { Width = 20, Height = 20, IsTabStop = false });
        content.Children.Add(new FontIcon { FontFamily = new("Segoe Fluent Icons"), FontSize = 11,
            Glyph = top ? "\uE70D" : "\uE70E" });
        Presentation.WidgetPackageIconView? view = null;
        void UpdateIcon(bool visible)
        {
            if (glyph == null || visible == (view != null)) return;
            view?.Dispose();
            view = visible ? new() { Width = 20, Height = 20, FontSize = 20 } : null;
            glyph.Content = view;
            view?.Update(new() { Id = "desktop.panel", Kind = ViewNodeKind.Icon, Glyph = panel.Icon,
                PackageIcon = panel.PackageIcon, AccessibilityLabel = panel.Name },
                ResolveIcon is { } resolve ? (asset, token) => resolve(item, asset.AssetId, token) : null,
                item.PackageContentDigest, null);
        }
        var button = new Button { Width = width, Height = height, Content = content, MinWidth = 0,
            Padding = new(0), CornerRadius = new(8), Tag = panel.LayoutId };
        DesktopDockCommands.Style(button, palette, top);
        AutomationProperties.SetName(button, title + " controls");
        AutomationProperties.SetAutomationId(button, "DesktopDock.Control." + item.Id + "." + panel.LayoutId);
        var target = new Grid { Background = ShellChromePalette.Brush(Microsoft.UI.Colors.Transparent), Children = { button } };
        footers.Add((index, target, button, item, panels, title, UpdateIcon));
        Canvas.SetLeft(target, x);
        Canvas.SetTop(target, y);
        button.GotFocus += (_, _) =>
        {
            if (shown) scroll.ChangeView(layout.Reveal(index, scroll.HorizontalOffset, dock.CenterSelection), null, null, true);
        };
        button.Click += (_, _) =>
        {
            if (!shown || popup != null) return;
            if (panels.Length == 1) { ShowPanel(item, panel, button); return; }
            var menu = CreateMenu();
            foreach (var choice in panels)
            {
                if (CanPresentPanel(item, choice)) AddPanelEntry(menu, item, choice, button);
                else menu.Items.Add(new MenuFlyoutItem { IsEnabled = false, Text = choice.Name +
                    (PanelPinned?.Invoke(item, choice) == true ? " · Already pinned" : " · Unavailable") });
            }
            ShowMenu(menu, button);
        };
        row.Children.Add(target);
    }

    internal static double PanelWidth(double room, WidgetSurfaceHints? hints, DockPresentation? dock = null)
    {
        var width = dock?.PreferredWidth ?? Math.Max(408, Math.Max(hints?.PreferredWidth ?? 0, hints?.MinimumWidth ?? 0));
        return Math.Min(Math.Max(120, room - 40), width);
    }

    // Remember only the most recent measured extent in this strip, never a
    // widget tree, input binding, bitmap, or live selection. A fresh body
    // replaces the spacer on arrival and can shrink as well as grow.
    private (BridgeWidgetDescriptor Item, WidgetDockPanel Panel, double Width, double Height)? lastPanelExtent;

    private void ShowPanel(BridgeWidgetDescriptor item, WidgetDockPanel panel, Button anchor)
    {
        if (popup != null || !shown || !CanPresentPanel(item, panel)) return;
        ClearReceipt();
        var heading = new TextBlock { Text = panel.Name, TextWrapping = TextWrapping.Wrap };
        var room = PopupTheme.DesktopRoom ?? new Windows.Foundation.Size(448, 680);
        var layout = PanelHints?.Invoke(item, panel);
        var hints = layout?.Surface;
        var viewport = PanelWidth(room.Width, hints, layout?.Dock);
        var height = Math.Clamp(room.Height - 104, 60, 572);
        var scroll = new ScrollViewer { MaxHeight = height, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var content = new StackPanel { Children = { heading, scroll } };
        var body = new DesktopPanelBody { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        body.Configure = Configure;
        scroll.Content = body;
        // Cold widgets can first declare the variant on activation. Size it
        // before attaching the presenter, without reopening the popup.
        void Configure(DockPresentation? dock)
        {
            viewport = PanelWidth(room.Width, hints, dock);
            var minimum = dock?.MinimumWidth ?? hints?.MinimumWidth ?? 0;
            bool overflow = viewport < minimum;
            body.Width = overflow ? minimum : double.NaN;
            body.MinHeight = dock == null ? Math.Min(height, hints?.MinimumHeight ?? 58) : 0;
            content.Width = viewport;
            content.Spacing = dock?.HideHeading == true ? 0 : 8;
            heading.Visibility = dock?.HideHeading == true ? Visibility.Collapsed : Visibility.Visible;
            scroll.HorizontalScrollMode = overflow ? ScrollMode.Enabled : ScrollMode.Disabled;
            scroll.HorizontalScrollBarVisibility = overflow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        }
        body.Configure(layout?.Dock);
        Border? placeholder = null;
        if (lastPanelExtent is { } extent && ReferenceEquals(extent.Item, item) && extent.Panel == panel &&
            extent.Width == viewport && extent.Height > body.MinHeight)
        {
            placeholder = new Border { Height = Math.Min(height, extent.Height), IsHitTestVisible = false };
            body.Content = placeholder;
        }
#if ENABLE_WIDGET_VALIDATION
        TestReservedHeight = placeholder?.Height ?? 0;
#endif
        body.SizeChanged += (_, args) =>
        {
            if (body.Content is Presentation.WidgetViewPresenter && args.NewSize.Height > 0 && shown)
                lastPanelExtent = (item, panel, viewport, args.NewSize.Height);
        };
        var frame = new DesktopAcrylicSurface { Child = content };
        // Dismiss on press but let the original gesture reach another dock
        // control. Never replay clicks or pass them through to other windows.
        var flyout = new Flyout { Content = frame, OverlayInputPassThroughElement = row, ShouldConstrainToRootBounds = false,
            AreOpenCloseAnimationsEnabled = false, Placement = top ? FlyoutPlacementMode.Bottom : FlyoutPlacementMode.Top };
        AutomationProperties.SetName(frame, panel.Name);
        popup = flyout;
        // Light dismiss passes the press through to the row. Let the
        // transparent footer behind the invoking button take that press,
        // otherwise its release immediately opens the same flyout again.
        // Group/menu anchors must remain available to choose other panels.
        if (footers.Any(x => x.Button == anchor && x.Panels.Length == 1))
        {
            panelTrigger = anchor;
            anchor.IsHitTestVisible = false;
        }
        activeTheme = PopupTheme.Panel(flyout, frame, heading, body);
        if (AnimateActions && !palette.HighContrast)
        {
            // Animate the frame and controls together. ContentThemeTransition
            // otherwise hides already-loaded controls behind a second fade.
            frame.Loaded += (_, _) =>
            {
                if (popup == flyout) _ = RevealPanelAsync(frame);
            };
        }
        flyout.Closed += (_, _) =>
        {
            if (popup != flyout) return;
            ReleasePopup();
            retirePanel?.Invoke();
            retirePanel = null;
        };
        try
        {
            // Overlap the fresh worker request with native popup creation.
            retirePanel = showPanel(item, panel, body, () => shown && popup == flyout);
            OpeningPopup?.Invoke();
            flyout.ShowAt(AnchorFor(anchor));
            if (popup == flyout && ReferenceEquals(body.Content, placeholder)) _ = ShowLoadingAsync();
        }
        catch
        {
            if (popup == flyout)
            {
                ReleasePopup();
                retirePanel?.Invoke();
                retirePanel = null;
            }
            throw;
        }

        async Task ShowLoadingAsync()
        {
            await Task.Delay(180);
            if (!shown || popup != flyout || !ReferenceEquals(body.Content, placeholder)) return;
            var indicator = new ProgressRing { IsActive = true, Height = 30, Width = 30, Margin = new(14) };
            if (placeholder == null) body.Content = indicator;
            else placeholder.Child = indicator;
        }
    }

    private WidgetCompositionMotion? panelEntrance;
    private async Task RevealPanelAsync(DesktopAcrylicSurface frame)
    {
        try
        {
            using var layer = WidgetCompositionTarget.ForClippedDialog(frame,
                new((float)Math.Max(1, frame.ActualWidth), (float)Math.Max(1, frame.ActualHeight)));
            using var motion = new WidgetCompositionMotion(layer.Compositor, frame.DispatcherQueue);
            panelEntrance = motion;
            var start = WidgetMotionPose.Identity with { Opacity = 0, Translation = new(0, top ? -12 : 12, 0) };
            try { await motion.PlayAsync((WidgetMotionPlayback[])[new(layer,
                new(start, WidgetMotionPose.Identity, TimeSpan.FromMilliseconds(190), WidgetMotionEasing.EaseOut))]); }
            finally { if (panelEntrance == motion) panelEntrance = null; }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Diagnostics.FrontendFailureLog.Current.Write("desktop-panel-entrance", error); }
    }

    private int visibilityVersion;
    private Popup? receipt;
    private void ClearReceipt()
    {
        if (receipt == null) return;
        receipt.IsOpen = false;
        receipt.Child = null;
        receipt = null;
    }

    // A tooltip can be dismissed by the very pointer transition that
    // invoked the action. Use a passive, non-focusable status surface.
    private async Task ShowReceiptAsync(Button button, string text)
    {
        ClearReceipt();
        if (!shown || !button.IsLoaded || button.XamlRoot is not { } root || popup is Flyout) return;
        var anchor = button.TransformToVisual(null).TransformPoint(new(button.ActualWidth / 2, 0));
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14,
            Foreground = ShellChromePalette.Brush(palette.Text) };
        var box = new Border { Child = label, CornerRadius = new(9), BorderThickness = new(1),
            Padding = new(12, 8, 12, 8), MaxWidth = Math.Min(360, root.Size.Width),
            Background = ShellChromePalette.Brush(palette.Surface with { A = 255 }),
            BorderBrush = ShellChromePalette.Brush(palette.HighContrast ? palette.Text : palette.Muted with { A = 110 }),
            IsHitTestVisible = false };
        AutomationProperties.SetName(label, text);
        AutomationProperties.SetLiveSetting(label, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        box.Measure(new(root.Size.Width, double.PositiveInfinity));
        var notice = receipt = new Popup { XamlRoot = root, Child = box, IsLightDismissEnabled = false,
            ShouldConstrainToRootBounds = false,
            HorizontalOffset = Math.Clamp(anchor.X - box.DesiredSize.Width / 2, 0, Math.Max(0, root.Size.Width - box.DesiredSize.Width)),
            VerticalOffset = top ? root.Size.Height + 6 : -box.DesiredSize.Height - 6 };
        try
        {
            notice.IsOpen = true;
            await Task.Delay(3000);
        }
        finally { if (receipt == notice) ClearReceipt(); }
    }

    private void ReleasePopup()
    {
        var hadPopup = popup != null;
        popup = null;
        if (panelTrigger is { } button)
        {
            panelTrigger = null;
            button.IsHitTestVisible = button.IsEnabled;
        }
        if (hadPopup) ClosedPopup?.Invoke();
        panelEntrance?.Dispose();
        panelEntrance = null;
        foreach (var icon in menuIcons) icon.Dispose();
        menuIcons.Clear();
        activeTheme?.Dispose();
        activeTheme = null;
    }

    private FrameworkElement AnchorFor(Button button)
    {
        var bounds = button.TransformToVisual(row).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
        popupAnchor.Width = bounds.Width;
        Canvas.SetLeft(popupAnchor, bounds.X);
        popupAnchor.UpdateLayout();
        return popupAnchor;
    }

    private void ShowMenu(MenuFlyout menu, Button owner)
    {
        ClearReceipt();
        // Wait until all items have been added before attaching focus paint.
        activeTheme = Presentation.NativePopupTheme.Menu(menu, Panel);
        try
        {
            OpeningPopup?.Invoke();
            menu.ShowAt(AnchorFor(owner));
        }
        catch { ReleasePopup(); throw; }
    }

    private MenuFlyout CreateMenu()
    {
        var menu = new MenuFlyout { OverlayInputPassThroughElement = row, ShouldConstrainToRootBounds = false, Placement = top ?
            Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom :
            Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top };
        menu.Closed += (_, _) => { if (popup == menu) ReleasePopup(); };
        popup = menu;
        return menu;
    }

#if ENABLE_WIDGET_VALIDATION
    internal bool TestPanelMaterial(DesktopAcrylicSurface frame) =>
        frame.Paint.Background is SolidColorBrush { Color.A: 0 } == (UseAcrylic && !palette.HighContrast &&
            Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported());
    internal bool TestPanelAnimating => panelEntrance != null;
    internal double TestReservedHeight { get; private set; }
    internal MenuFlyoutItem MenuIconForTest(BridgeWidgetDescriptor item)
    {
        var entry = new MenuFlyoutItem { Text = item.Name };
        AddMenuIcon(entry, item, item.Icon, item.PackageIcon);
        return entry;
    }
    internal Button[] ShortcutsForTest => footers.Select(x => x.Button).ToArray();
    internal string? PanelHintForTest(int index) =>
        (ToolTipService.GetToolTip(footers[index].Target) as ToolTip)?.Content as string;

    internal async Task<bool> TestOfferLossAsync()
    {
        var bar = new DesktopDockCommands(palette, () => true, false, top, _ => { });
        var pending = new TaskCompletionSource<TrayActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var playing = new DesktopDockCommand("toggle", "Pause", new(WidgetGlyph.Play, 1),
            WidgetGlyph.Pause, () => pending.Task);
        bar.Update([playing]);
        var button = bar.ActionForTest("toggle")!;
        var running = bar.ExecuteAsync(playing);
        var unavailable = playing with { Invoke = null };
        bar.Update([unavailable]);
        var stable = !button.IsEnabled && button.Content != null && button == bar.ActionForTest("toggle") &&
            (palette.HighContrast ? button.Opacity == 1 : button.Opacity is > 0 and < 1);
        pending.SetResult(TrayActionResult.Success);
        await running;
        var called = false;
        var resumed = playing with { Name = "Play", Glyph = WidgetGlyph.Play, Invoke = () =>
            { called = true; return Task.FromResult(TrayActionResult.Success); } };
        await bar.ExecuteAsync(unavailable);
        bar.Update([resumed]);
        await bar.ExecuteAsync(resumed);
        return stable && called && button.IsEnabled && button.Opacity == 1 && button == bar.ActionForTest("toggle") &&
            AutomationProperties.GetName(button) == "Play" && !bar.ShowingProgress;
    }

    internal string? ReceiptForTest => receipt is { IsOpen: true, Child: Border { Child: TextBlock message } } ? message.Text : null;
    internal MenuFlyoutPresenter? GroupPresenterForTest
    {
        get
        {
            for (DependencyObject? node = (popup as MenuFlyout)?.Items.FirstOrDefault(); node != null;
                node = VisualTreeHelper.GetParent(node))
                if (node is MenuFlyoutPresenter presenter) return presenter;
            return null;
        }
    }
    internal MenuFlyoutItem? SettingsForTest => (popup as MenuFlyout)?.Items.OfType<MenuFlyoutItem>()
        .FirstOrDefault(i => AutomationProperties.GetAutomationId(i) == "DesktopDock.Settings");
    internal MenuFlyoutSubItem? MemberBranchForTest(string id) => (popup as MenuFlyout)?.Items.OfType<MenuFlyoutSubItem>()
        .FirstOrDefault(i => AutomationProperties.GetAutomationId(i) == "DesktopDock.Group." + id);
    internal MenuFlyoutItem? PanelMenuForTest(string name) => (popup as MenuFlyout)?.Items.OfType<MenuFlyoutItem>()
        .FirstOrDefault(i => Equals(i.Tag, name));
    internal Button? PanelForTest(string name) => ShortcutsForTest.FirstOrDefault(button => Equals(button.Tag, name));
    internal void ClosePanelForTest() => popup?.Hide();
    internal FlyoutPresenter? FlyoutForTest
    {
        get
        {
            for (DependencyObject? node = (popup as Flyout)?.Content as FrameworkElement; node != null;
                node = VisualTreeHelper.GetParent(node))
                if (node is FlyoutPresenter presenter) return presenter;
            return null;
        }
    }
    internal bool ThemedFlyoutForTest => FlyoutForTest is { Content: DesktopAcrylicSurface { Child: StackPanel content } frame } &&
        TestPanelMaterial(frame) && frame.HasDesktopAcrylic == (frame.Paint.Background is SolidColorBrush { Color.A: 0 }) &&
        content.Children.OfType<TextBlock>().Any(t => t.Foreground is SolidColorBrush paint && paint.Color == palette.Text) &&
        !content.Children.OfType<Button>().Any();
    internal bool ThemeReleasedForTest => activeTheme == null;
    internal DesktopDockCommands BarForTest(string id) => actions.First(a => a.Bar?.ActionForTest(id) != null).Bar!;
    internal Button? ActionForTest(string id) => actions.Select(a => a.Bar?.ActionForTest(id)).FirstOrDefault(b => b != null);
#endif
    internal void RefreshPanelFooters()
    {
        foreach (var (index, target, button, item, panels, title, updateIcon) in footers)
        {
            updateIcon(InViewport(index));
            var reason = item.IsStopped ? "Start the widget to use these controls." :
                panels.Any(p => CanPresentPanel(item, p)) ? null :
                panels.Any(p => PanelPinned?.Invoke(item, p) == true) ? "Already pinned. Unpin the conflicting view to open this panel." :
                "Open the widget to start this activity.";
            button.IsEnabled = reason == null;
            button.IsHitTestVisible = button.IsEnabled && panelTrigger != button;
            AutomationProperties.SetHelpText(button, reason ?? "");
            Presentation.NativePopupTheme.SetToolTip(target, reason == null ? title : title + " · " + reason);
        }
    }

    internal void RefreshActions(int index)
    {
        var entry = actions[index];
        entry.Bar?.Update(entry.Offers());
    }

    internal bool InViewport(int i) => layout.Slots[i].X < scroll.HorizontalOffset + scroll.Width &&
        layout.Slots[i].X + layout.Slots[i].Width > scroll.HorizontalOffset;

    internal void ClearLive(int i, bool keepPixels = false)
    {
        Tiles[i].RetireDesktopDecoration(keepPixels);
        actions[i].Bar?.Clear();
    }

    private Border? returnFill;
    private WidgetCompositionMotion? materialReveal;

    // The transfer paints a flat surface. Attach the real desktop material
    // underneath the same color while its island is still hidden. Keep the
    // tiles, input and outline outside the fade.
    private void PrepareReturnMaterial()
    {
        if (returnFill != null || !AnimateActions || palette.HighContrast || dock.Style == "Solid") return;
        if (dock.Style != "Minimal" && (!UseAcrylic || dock.Style != "Floating" ||
            !Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())) return;

        returnFill = new Border { Background = ShellChromePalette.Brush(palette.Surface with { A = 255 }),
            CornerRadius = Panel.SurfaceCornerRadius, IsHitTestVisible = false };
        Panel.Children.Insert(Panel.Children.IndexOf(Panel.Paint), returnFill);
    }

    internal void RevealReturnMaterial()
    {
        if (returnFill is { } fill && materialReveal == null)
            _ = FadeReturnMaterialAsync(fill);
    }

    private async Task FadeReturnMaterialAsync(Border fill)
    {
        try
        {
            using var layer = WidgetCompositionTarget.ForOpacity(fill);
            using var motion = new WidgetCompositionMotion(layer.Compositor, Panel.DispatcherQueue);
            materialReveal = motion;
            var fade = new WidgetMotionRecipe(WidgetMotionPose.Identity,
                WidgetMotionPose.Identity with { Opacity = 0 }, TimeSpan.FromMilliseconds(180));
            await motion.PlayAsync((WidgetMotionPlayback[])[new(layer, fade)]);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Diagnostics.FrontendFailureLog.Current.Write("desktop-return-material", error); }
        finally
        {
            if (returnFill == fill) ClearReturnMaterial();
        }
    }

    private void ClearReturnMaterial()
    {
        materialReveal?.Dispose();
        materialReveal = null;
        if (returnFill != null) Panel.Children.Remove(returnFill);
        returnFill = null;
    }

#if ENABLE_WIDGET_VALIDATION
    internal bool HasReturnFill => returnFill != null;
    internal bool RevealingMaterial => materialReveal != null;
#endif

    internal void PrepareReturn()
    {
        // The hidden island can still report its initial client size. The
        // viewport uses explicit slot bounds, so populate it before the first
        // layout pass instead of measuring a tree full of fallbacks first.
        Panel.Width = Width;
        Panel.Height = Height;
        SetShown(true);
        PrepareReturnMaterial();
        Panel.UpdateLayout();
    }

    internal void SetShown(bool value)
    {
        if (value && !Panel.HasDesktopAcrylic) PaintBackground(true);
        if (shown == value) return;
        visibilityVersion++;
        shown = value;
        if (!value)
        {
            ClearReturnMaterial();
            foreach (var shortcut in footers) shortcut.UpdateIcon(false);
            ClearReceipt();
            var closing = popup;
            ReleasePopup();
            retirePanel?.Invoke();
            retirePanel = null;
            closing?.Hide();
        }
        VisibilityChanged?.Invoke(value);
        if (shown) Refresh?.Invoke();
        else for (int i = 0; i < Tiles.Count; i++)
        {
            ClearLive(i, keepPixels: true);
            Tiles[i].SetLens(0, 0, TimeSpan.Zero, false, atTop: top);
        }
    }

    public void Dispose()
    {
        SetShown(false);
        OpeningPopup = ClosedPopup = null;
        Customize = null;
        RequiresLayout = null;
        PanelHints = null;
        PanelPinned = null;
        ResolveIcon = null;
        foreach (var entry in actions) entry.Bar?.Clear();
        foreach (var shortcut in footers) shortcut.UpdateIcon(false);
        Refresh = null;
        VisibilityChanged = null;
        Panel.Retire();
        foreach (var tile in Tiles) tile.Dispose();
        row.Children.Clear();
    }
}
