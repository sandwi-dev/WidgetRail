using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed record DesktopDockCommand(string Id, string Name, DockActionPresentation? Presentation,
    WidgetGlyph? Glyph, Func<Task<TrayActionResult>>? Invoke, WidgetPackageIcon? PackageIcon = null);

// A command is bound to the offer visible at press. Never retarget a held
// pointer when a device, track or worker changes underneath it.
internal sealed class DesktopDockCommands
{
    private readonly ShellChromePalette palette;
    private readonly Grid grid = new() { ColumnSpacing = 4, Height = 35, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Action<string?> receipt;
    private readonly Func<bool> current;
    private readonly Dictionary<string, Button> buttons = new(StringComparer.Ordinal);
    internal Func<WidgetPackageIcon, CancellationToken, Task<WidgetRail.WidgetPresentationSession.WidgetPresentationPackageIcon>>? ResolveIcon;
    private readonly Dictionary<string, WidgetPackageIconView> icons = new(StringComparer.Ordinal);

    private void ClearButtons()
    {
        foreach (var icon in icons.Values) icon.Dispose();
        icons.Clear();
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        buttons.Clear();
    }

    internal const string NativeTransport = "$native-playback";
    private DesktopDockCommand[] shown = [];
    private DesktopDockCommand? pressed;
    private DesktopDockCommand[]? deferred;
    private void ReleasePress()
    {
        pressed = null;
        if (deferred == null) return;
        var latest = deferred;
        deferred = null;
        Update(latest);
    }
    private int version;
    private bool pending;
    private FrameworkElement? progress;
    private readonly bool animate;
    private readonly bool top;

    // Blend one ink color over the stable card. Interpolating an opaque
    // tinted fill to WinUI's translucent white produces a bright midpoint.
    internal static void Style(Button button, ShellChromePalette palette, bool top, bool standalone = false)
    {
        ToolTipService.SetPlacement(button, top ? Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Bottom :
            Microsoft.UI.Xaml.Controls.Primitives.PlacementMode.Top);
        button.FocusVisualPrimaryBrush = ShellChromePalette.Brush(palette.Focus);
        if (palette.HighContrast) return;
        var baseAlpha = standalone ? (byte)18 : (byte)0;
        button.Background = ShellChromePalette.Brush(palette.Text with { A = baseAlpha });
        button.BorderBrush = ShellChromePalette.Brush(Microsoft.UI.Colors.Transparent);
        button.Foreground = ShellChromePalette.Brush(palette.Text);
        foreach (var state in new[] { "PointerOver", "Pressed", "Disabled" })
        {
            byte alpha = state == "Disabled" ? baseAlpha : state == "Pressed" ? (byte)54 : standalone ? (byte)40 : (byte)26;
            button.Resources["ButtonBackground" + state] = ShellChromePalette.Brush(palette.Text with { A = alpha });
            button.Resources["ButtonBorderBrush" + state] = button.BorderBrush;
            button.Resources["ButtonForeground" + state] = ShellChromePalette.Brush(state == "Disabled" ? palette.Muted : palette.Text);
        }
    }
    // Packaged icons can supply their own colors and themes may use the
    // same brush for normal and disabled text. Dim the command as a unit.
    // Keep system high-contrast states and the in-progress indicator intact.
    private void ApplyAvailability(Button button) =>
        button.Opacity = button.IsEnabled || palette.HighContrast ? 1 : .48;

    private void EndProgress()
    {
        if (progress == null) return;
        if (progress is ProgressRing ring) ring.IsActive = false;
        grid.Children.Remove(progress);
        progress = null;
        foreach (var b in buttons.Values) ApplyAvailability(b);
    }
    internal Grid Host { get; } = new() { VerticalAlignment = VerticalAlignment.Bottom, Height = 35 };

    internal DesktopDockCommands(ShellChromePalette palette, Func<bool> current, bool animate, bool top, Action<string?> receipt)
    {
        this.palette = palette;
        this.current = current;
        this.animate = animate;
        this.top = top;
        this.receipt = receipt;
        Host.Children.Add(grid);
    }

#if ENABLE_WIDGET_VALIDATION
    internal long Started, Completed;
    internal bool ShowingProgress => progress != null;
    internal Button? ActionForTest(string id) => buttons.GetValueOrDefault(id);
#endif
    internal void Clear()
    {
        version++;
        EndProgress();
        pressed = null;
        deferred = null;
        shown = [];
        pending = false;
        grid.Visibility = Visibility.Collapsed;
        ClearButtons();
    }

    internal void Update(DesktopDockCommand[] all)
    {
        if (pressed != null) { deferred = all; return; }
        var next = all.Where(a => a.Presentation != null).OrderBy(a => a.Presentation!.Order).Take(3).ToArray();
        // Decoder handoff can withdraw the host transport between two authored
        // queue actions. Keep the existing column and hit targets for this bar
        // only. Never retain an action, a player reference or an enabled state.
        if (shown is [var left, { Id: NativeTransport } center, var right] &&
            next is [var first, var last] && first.Id == left.Id && last.Id == right.Id)
            next = [first, center with { Invoke = null, Name = "Playback unavailable" }, last];

        // A busy provider may withdraw all offers until the service confirms
        // the change. Retain only the paint, never the previous invocation.
        for (int i = 0; i < next.Length; i++)
            if (next[i] is { Invoke: null, Presentation.SelectedGlyph: not null } unavailable &&
                shown.FirstOrDefault(old => old.Id == unavailable.Id && old.Presentation == unavailable.Presentation) is { } prior)
                next[i] = unavailable with { Glyph = prior.Glyph, PackageIcon = prior.PackageIcon };
        if (!shown.Select(x => x.Id).SequenceEqual(next.Select(x => x.Id)))
        {
            EndProgress();
            ClearButtons();
            foreach (var command in next)
            {
                var button = new Button { Padding = new(3,0,3,0), Height = 35, MinWidth = 0,
                    CornerRadius = new(8), HorizontalAlignment = HorizontalAlignment.Stretch };
                Style(button, palette, top);
                Grid.SetColumn(button, grid.ColumnDefinitions.Count);
                grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                grid.Children.Add(button);
                buttons.Add(command.Id, button);
                var id = command.Id;
                button.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) =>
                {
                    pressed = shown.FirstOrDefault(x => x.Id == id);
                }), true);
                button.Click += (_, _) =>
                {
                    var captured = pressed ?? shown.FirstOrDefault(x => x.Id == id);
                    ReleasePress();
                    if (captured != null && captured.Id == id) _ = ExecuteAsync(captured);
                };
                button.PointerCaptureLost += (_, _) =>
                {
                    var original = pressed;
                    button.DispatcherQueue.TryEnqueue(() => { if (ReferenceEquals(original, pressed)) ReleasePress(); });
                };
            }
        }
        foreach (var command in next)
        {
            var button = buttons[command.Id];
            button.IsEnabled = command.Invoke != null;
            if (progress == null) ApplyAvailability(button);
            if (button.Content != null && shown.Any(x => x.Id == command.Id && x.Name == command.Name &&
                x.Glyph == command.Glyph && x.PackageIcon == command.PackageIcon && x.Presentation == command.Presentation)) continue;
            // A bar belongs to exactly one installed descriptor. Reuse each view
            // across label/transport changes. ClearButtons retires outstanding loads.
            var node = new ViewNode { Id = "desktop.action", Kind = ViewNodeKind.Icon, Glyph = command.Glyph,
                PackageIcon = command.PackageIcon, AccessibilityLabel = command.Name };
            FrameworkElement icon;
            if (command.PackageIcon == null)
            {
                if (icons.Remove(command.Id, out var previous)) previous.Dispose();
                var glyph = new FontIcon { FontSize = 20 };
                WidgetGlyphs.Apply(glyph, node, false);
                icon = glyph;
            }
            else
            {
                if (!icons.TryGetValue(command.Id, out var view))
                    icons[command.Id] = view = new WidgetPackageIconView { Width = 20, Height = 20, FontSize = 20 };
                view.Update(node, ResolveIcon, command.Id, null);
                icon = view;
            }
            if (button.Content is StackPanel old) old.Children.Clear();
            if (command.Presentation?.Caption is { } caption && next.Length == 1)
                button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7,
                    Children = { icon, new TextBlock { Text = caption, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis } } };
            else button.Content = icon;
            AutomationProperties.SetName(button, command.Name);
            NativePopupTheme.SetToolTip(button, command.Name);
        }
        shown = next;
        grid.Visibility = Visibility.Visible;
    }

    internal async Task ExecuteAsync(DesktopDockCommand command)
    {
        if (pending || !current() || command.Invoke == null) return;
        receipt(null);
        var ticket = ++version;
        pending = true;
#if ENABLE_WIDGET_VALIDATION
        Started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
        var operation = command.Invoke();
        if (!operation.IsCompleted && await Task.WhenAny(operation, Task.Delay(150)) != operation &&
            ticket == version && current() && buttons.TryGetValue(command.Id, out var button))
        {
            // Keep the hit target and adjacent actions stable during provider work.
            progress = animate
                ? new ProgressRing { Width = 18, Height = 18, MinHeight = 0, MinWidth = 0,
                    Foreground = ShellChromePalette.Brush(palette.Text), IsActive = true }
                : new FontIcon { FontSize = 16, Glyph = "\uE823", Foreground = ShellChromePalette.Brush(palette.Text) };
            progress.IsHitTestVisible = false;
            AutomationProperties.SetName(progress, command.Name);
            Grid.SetColumn(progress, Grid.GetColumn(button));
            foreach (var other in buttons.Values) other.Opacity = other == button ? 0 : .55;
            grid.Children.Add(progress);
        }
        var result = await operation;
#if ENABLE_WIDGET_VALIDATION
        Completed = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
        if (ticket == version) EndProgress();
        if (ticket != version || !current()) return;
        pending = false;
        if (!result.Handled || command.Presentation?.Caption != null)
            receipt(result.Handled ? command.Name + " completed"
                : result.Reason ?? "Action unavailable");
    }
}
