using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;
using Windows.UI;

namespace WidgetRail.OverlayFrontend.WinUI.Validation;

internal sealed partial class ShellAppearanceValidationPage : Page, IAsyncDisposable
{
    private readonly OverlayDesktopBackdrop backdrop = new();
    private readonly Window owner;
    private readonly TextBlock status = new() { Text = "Checking shell appearance…", TextWrapping = TextWrapping.Wrap };
    private readonly Button focus = new() { Content = "Native focus remains here" };
    private readonly List<string> checks = [];
    private readonly StackPanel specimens = new() { Orientation = Orientation.Horizontal, Spacing = 16 };
    private bool started;
    internal ShellAppearanceValidationPage(Window owner)
    {
        this.owner = owner;
        AutomationProperties.SetAutomationId(status, "ShellAppearance.Result");
        AutomationProperties.SetAutomationId(focus, "ShellAppearance.Focus");
        var hide = new Button { Content = "Hide test backdrop" };
        hide.Click += (_, _) => backdrop.Apply(0, default, default, 0, false);
        AutomationProperties.SetAutomationId(hide, "ShellAppearance.HideBackdrop");
        Content = new StackPanel { Spacing = 16, Children = { status, specimens, focus, hide } };
        Loaded += async (_, _) => { if (!started) { started = true; await RunAsync(); } };
    }

    private static IReadOnlyDictionary<string, BridgeNodeRenderStyles> Palette(string color)
    {
        var style = new Dictionary<string, BridgeComputedStyleValue>
        {
            ["background"] = new() { Kind = WrssValueKind.Color, Text = color },
            ["opacity"] = new() { Kind = WrssValueKind.Number, Text = "0.8", Number = .8 },
        };
        return new Dictionary<string, BridgeNodeRenderStyles> { ["panel"] = new() { Base = style, Focused = style, Pressed = style } };
    }

    private async Task RunAsync()
    {
        try
        {
            var ownerDisplay = DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Nearest);
            Check(ownerDisplay is not null, "live fixture owner has a display");
            Check(OverlayDisplayArea.Resolve(owner.AppWindow.Id, owner.AppWindow.Id)?.DisplayId == ownerDisplay!.DisplayId,
                "valid placement target keeps its monitor");
            var temporary = AppWindow.Create();
            var retiredId = temporary.Id;
            temporary.Destroy();
            var retiredLookup = DisplayArea.GetFromWindowId(retiredId, DisplayAreaFallback.Nearest);
            Check(retiredLookup is null, "retired foreground window reproduces a null nearest-display lookup");
            Check(OverlayDisplayArea.Resolve(retiredId, owner.AppWindow.Id)?.DisplayId == ownerDisplay.DisplayId,
                "retired placement window falls back to live overlay display");
            Check(OverlayDisplayArea.Resolve(default, owner.AppWindow.Id)?.DisplayId == ownerDisplay.DisplayId,
                "missing foreground window falls back to live overlay display");
            Check(OverlayDisplayArea.Resolve(default, default)?.DisplayId == DisplayArea.Primary.DisplayId,
                "missing window identities fall back to the primary display");
            var palette = Palette("rgba(240,40,30,0.5)");
            var settings = AppearanceSettings.Default;
            var panels = new List<Border>();
            foreach (var mode in new[] { WidgetSurfaceAppearance.Theme, WidgetSurfaceAppearance.Solid, WidgetSurfaceAppearance.Transparent })
            {
                var panel = new Border { Width = 160, Height = 120, Child = new TextBlock { Text = mode.ToString(),
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } };
                var blue = new Grid { Background = new SolidColorBrush(Color.FromArgb(255, 20, 80, 220)) };
                blue.Children.Add(panel); specimens.Children.Add(blue); panels.Add(panel);
                OverlaySurfacePaint.Apply(panel, OverlayAppearancePolicy.Resolve(settings, "fixture", mode, false), palette);
            }
            await Task.Delay(100);
            var theme = ((SolidColorBrush)panels[0].Background).Color;
            Check(theme.A == 102 && theme.R == 240 && panels[0].Opacity == 1, "Theme multiplies palette brush alpha and opacity without fading content");
            Check(((SolidColorBrush)panels[1].Background).Color.A == 255, "Solid preserves palette RGB while forcing opaque paint");
            Check(((SolidColorBrush)panels[2].Background).Color.A == 0, "Transparent removes only host panel fill");
            async Task<Color> Pixel(UIElement specimen)
            {
                var bitmap = new RenderTargetBitmap(); await bitmap.RenderAsync(specimen);
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                var offset = ((bitmap.PixelHeight / 8) * bitmap.PixelWidth + bitmap.PixelWidth / 2) * 4;
                return Color.FromArgb(pixels[offset + 3], pixels[offset + 2], pixels[offset + 1], pixels[offset]);
            }
            var themed = await Pixel(specimens.Children[0]);
            var solid = await Pixel(specimens.Children[1]);
            var clear = await Pixel(specimens.Children[2]);
            Check(Math.Abs(themed.R - 108) < 4 && Math.Abs(themed.B - 144) < 4, "native Theme pixels blend authored fill with content behind it");
            Check(solid.R > 235 && solid.B < 35 && clear.B > 215 && clear.R < 25,
                $"native Solid and Transparent pixels distinguish the declared modes ({solid}; {clear})");
            var original = panels[0].Background;
            OverlaySurfacePaint.Apply(panels[0], OverlayAppearancePolicy.Resolve(settings, "fixture", WidgetSurfaceAppearance.Theme, false), Palette("rgba(240,40,30,0.5)"));
            Check(ReferenceEquals(original, panels[0].Background), "palette updates reuse the native brush rather than replacing content");
            var reduced = OverlayAppearancePolicy.Resolve(settings with { Transparency = TransparencyPreference.Reduced }, "fixture", WidgetSurfaceAppearance.Transparent, false);
            Check(OverlaySurfacePaint.Panel(reduced, palette).A == 255, "reduced transparency forces solid fill");
            var contrast = OverlayAppearancePolicy.Resolve(settings with { Contrast = ContrastPreference.High }, "fixture", WidgetSurfaceAppearance.Transparent, false);
            var resources = Application.Current.Resources;
            var expectedWindow = resources.TryGetValue("SystemColorWindowColor", out var background) && background is Color color &&
                resources.TryGetValue("SystemColorWindowTextColor", out var foregroundColor) && foregroundColor is Color
                ? color : new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            Check(OverlaySurfacePaint.Panel(contrast, palette) == expectedWindow,
                "high contrast uses the Windows window palette with the system UI fallback");

            focus.Focus(FocusState.Keyboard);
            var ownerHandle = WinRT.Interop.WindowNative.GetWindowHandle(owner);
            var area = DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
            var foreground = GetForegroundWindow();
            // Match MainWindow.Appearance's topmost anchor before ordering peers.
            OverlayWindowFrame.KeepTopmost(ownerHandle);
            backdrop.Apply(ownerHandle, area, Microsoft.UI.Colors.Black, .64, true);
            await Task.Delay(100);
            Check(backdrop.Matches(area), "Backdrop is confined to the requested display");
            Check(backdrop.IsVisible && backdrop.PaintedColor.A == 163, "native backdrop shows bounded configured opacity across the selected monitor");
            Check(GetForegroundWindow() == foreground && ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot), focus),
                "showing the backdrop does not steal foreground or native control focus");
            const uint gwHwndPrevious = 3;
            var predecessor = GetWindow(backdrop.Handle, gwHwndPrevious);
            var above = false;
            for (var count = 0; predecessor != 0 && count < 512; ++count, predecessor = GetWindow(predecessor, gwHwndPrevious))
                if (predecessor == ownerHandle) { above = true; break; }
            Check(above, "overlay remains above its backdrop in native z order, including hidden IME windows");
            backdrop.Apply(ownerHandle, area, Microsoft.UI.Colors.Black, .2, true);
            Check(backdrop.PaintedColor.A == 51, "appearance update changes only backdrop paint opacity");
            backdrop.Apply(ownerHandle, area, default, .2, false);
            Check(!backdrop.IsVisible, "overlay hide retires visible backdrop immediately");
            backdrop.Apply(ownerHandle, area, default, 0, true);
            Check(!backdrop.IsVisible, "zero-opacity backdrop stays hidden");
            backdrop.Apply(ownerHandle, area, Microsoft.UI.Colors.Black, .64, true);
            Check(backdrop.IsVisible && GetForegroundWindow() == foreground, "backdrop reopens without another activation path");
            var displays = DisplayArea.FindAll();
            // Some WinRT vectors support indexing but do not expose IEnumerable.
            for (var i = 0; i < displays.Count; i++)
            {
                // Return to the original screen between visits to test both DPI directions.
                var destination = displays[i].OuterBounds;
                await CheckFrames(destination);
                if (destination.X != area.X || destination.Y != area.Y) await CheckFrames(area);
            }

            if (Environment.GetCommandLineArgs().Contains("--probe-display-pixels"))
                await ProbeDisplaysAsync(ownerHandle, foreground);

            async Task CheckFrames(Windows.Graphics.RectInt32 bounds)
            {
                backdrop.Apply(ownerHandle, bounds, default, .2, false);
                var work = DisplayArea.GetFromPoint(new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2),
                    DisplayAreaFallback.None)!.WorkArea;
                OverlayDisplayArea.Place(owner.AppWindow, work);
                var trace = $"{bounds.X},{bounds.Y} {bounds.Width}x{bounds.Height}";
                int frames = 0;
                string? mismatch = null;
                bool Confined() => OverlayDisplayArea.Matches(owner.AppWindow, work) &&
                    GetWindowRect(ownerHandle, out var shell) != 0 && shell.Left == work.X && shell.Top == work.Y &&
                    shell.Right == work.X + work.Width && shell.Bottom == work.Y + work.Height &&
                    backdrop.IsVisible && backdrop.Matches(bounds) &&
                    GetWindowRect(backdrop.Handle, out var rect) != 0 && rect.Left == bounds.X && rect.Top == bounds.Y &&
                    rect.Right == bounds.X + bounds.Width && rect.Bottom == bounds.Y + bounds.Height;
                void Observe(object? sender, object args)
                {
                    ++frames;
                    if (!Confined()) mismatch ??= $"Frame {frames} escaped {trace}";
                }
                CompositionTarget.Rendering += Observe;
                try
                {
                    backdrop.Apply(ownerHandle, bounds, Microsoft.UI.Colors.Black, .2, true);
                    Check(Confined(), $"Immediate native backdrop {trace}");
                    var deadline = Environment.TickCount64 + 2000;
                    do { await Task.Delay(60); } while (frames < 3 && Environment.TickCount64 < deadline);
                    var dpi = GetDpiForWindow(backdrop.Handle);
                    Check(mismatch == null && frames >= 3 && Confined() && GetForegroundWindow() == foreground &&
                        dpi > 0 && GetDpiForWindow(ownerHandle) == dpi,
                        mismatch ?? $"Backdrop {trace}, {frames} render callbacks, owner and backdrop DPI {GetDpiForWindow(ownerHandle)}/{dpi}");
                }
                finally { CompositionTarget.Rendering -= Observe; }
            }
            status.Text = $"Passed {checks.Count} shell appearance checks";
            Write(new { result = "passed", checks, pixels = new { themed, solid, clear } });
        }
        catch (Exception error) { status.Text = "Failed: " + error.Message; Write(new { result = "failed", checks, error = error.ToString() }); }
    }

    // Sample known, test-owned color patches only. A correctly sized HWND can
    // still leave stale pixels on a neighbor or intercept its pointer input.
    private async Task ProbeDisplaysAsync(nint ownerHandle, nint foreground)
    {
        var displays = DisplayArea.FindAll();
        var markers = new List<(PinnedWidgetWindow Window, Grid Patch, Windows.Graphics.RectInt32 Bounds)>();
        var baseline = new int[displays.Count];
        var original = DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Nearest).OuterBounds;
        try
        {
            backdrop.Apply(ownerHandle, original, default, 0, false);
            // Leave the marker strip outside the real, hit-testable owner.
            MoveInside(original);
            for (int i = 0; i < displays.Count; i++)
            {
                var area = displays[i].OuterBounds;
                var patch = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Orange) };
                var marker = new PinnedWidgetWindow("Display probe", ownerHandle);
                markers.Add((marker, patch, area));
                marker.SetContent(patch);
                marker.SetDesktopInput(true);
                marker.Place(new(area.X + 48, area.Y + area.Height / 2 - 48, 96, 96));
                marker.Show();
            }
            await WaitForPaint(() =>
            {
                for (int i = 0; i < markers.Count; i++)
                {
                    var (window, patch, _) = markers[i];
                    if (!patch.IsLoaded || patch.ActualWidth <= 0 || patch.ActualHeight <= 0) return false;
                    var pixel = OverlayMouseValidationPage.Pixel(patch, out var hit);
                    baseline[i] = (int)(pixel & 255);
                    if (hit != window.Handle || baseline[i] < 180 || (pixel >> 16 & 255) > 100) return false;
                }
                return true;
            }, "undimmed marker and native input on every display");

            for (int i = 0; i < markers.Count; i++)
            {
                var bounds = markers[i].Bounds;
                MoveInside(bounds);
                // Reopen immediately without yielding to any pending callbacks.
                backdrop.Apply(ownerHandle, bounds, Microsoft.UI.Colors.Black, .64, true);
                backdrop.Apply(ownerHandle, bounds, default, 0, false);
                backdrop.Apply(ownerHandle, bounds, Microsoft.UI.Colors.Black, .64, true);
                foreach (var marker in markers) OverlayWindowFrame.EnsureBelow(marker.Window.Handle, backdrop.Handle);
                var readings = new int[markers.Count];
                var hits = new string[markers.Count];
                await WaitForPaint(() =>
                {
                    bool valid = true;
                    for (int j = 0; j < markers.Count; j++)
                    {
                        var pixel = OverlayMouseValidationPage.Pixel(markers[j].Patch, out var hit);
                        readings[j] = (int)(pixel & 255);
                        hits[j] = hit == markers[j].Window.Handle ? "marker" : hit == ownerHandle ? "owner"
                            : hit == backdrop.Handle ? "backdrop" : "unknown";
                        if (j == i ? hit != backdrop.Handle || readings[j] >= baseline[j] * .8
                            : hit != markers[j].Window.Handle || Math.Abs(readings[j] - baseline[j]) > 8) valid = false;
                    }
                    return valid && backdrop.Matches(bounds) && GetForegroundWindow() == foreground;
                }, $"only {bounds.X},{bounds.Y} dimmed and hit-tested as backdrop", () =>
                    $"RGB red={string.Join(",", readings)}, hits={string.Join(",", hits)}, match={backdrop.Matches(bounds)}, " +
                    $"foreground={GetForegroundWindow() == foreground}, owner={owner.AppWindow.Position.X},{owner.AppWindow.Position.Y} " +
                    $"{owner.AppWindow.Size.Width}x{owner.AppWindow.Size.Height}");
                checks.Add($"Red for display {i}: {string.Join(",", readings)} from {string.Join(",", baseline)}");
                // An interactive pin must remain usable above a repainted backdrop.
                var pin = markers[i];
                pin.Window.ReconcileOrder(backdrop.Handle);
                backdrop.Apply(ownerHandle, bounds, Microsoft.UI.Colors.Black, .4, true);
                await WaitForPaint(() => Math.Abs((int)(OverlayMouseValidationPage.Pixel(pin.Patch, out var hit) & 255) -
                    baseline[i]) <= 8 && hit == pin.Window.Handle, $"interactive pin {i} above backdrop after repaint");
            }
        }
        finally
        {
            backdrop.Apply(ownerHandle, original, default, 0, false);
            foreach (var marker in markers) marker.Window.Dispose();
        }

        void MoveInside(Windows.Graphics.RectInt32 bounds) =>
            OverlayDisplayArea.Place(owner.AppWindow, new(bounds.X + bounds.Width / 4, bounds.Y + bounds.Height / 4,
                bounds.Width / 2, bounds.Height / 2));

        async Task WaitForPaint(Func<bool> ready, string description, Func<string>? diagnostic = null)
        {
            var deadline = Environment.TickCount64 + 2500;
            do
            {
                await Task.Delay(32);
                if (ready()) { checks.Add(description); return; }
            } while (Environment.TickCount64 < deadline);
            throw new InvalidOperationException("Timed out waiting for " + description + " " + diagnostic?.Invoke());
        }
    }

    private void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); checks.Add(message); }
    private static void Write<T>(T value)
    {
        if (FrontendArguments.Value(Environment.GetCommandLineArgs(), "--appearance-result") is { Length: > 0 } destination)
        {
            File.WriteAllText(destination, JsonSerializer.Serialize(value));
            return;
        }
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WidgetRail", "WinUI", "diagnostics");
        Directory.CreateDirectory(path); File.WriteAllText(Path.Combine(path, "shell-appearance-result.json"), JsonSerializer.Serialize(value));
    }
    public ValueTask DisposeAsync() { backdrop.Dispose(); return ValueTask.CompletedTask; }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBounds { public int Left, Top, Right, Bottom; }
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetWindowRect(nint window, out NativeBounds rect);
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetDpiForWindow(nint window);
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetWindow(nint window, uint command);
}
