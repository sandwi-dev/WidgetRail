using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI
{
    public sealed partial class MainWindow
    {
        internal OverlayDesktopBackdropTestState DockTransferState(DisplayArea target) => new(
            AppWindow.IsVisible, desktopBackdrop?.IsVisible == true,
            Shell.OverlayDisplayArea.Matches(AppWindow, target.WorkArea), desktopBackdrop?.Matches(target.OuterBounds) == true,
            !overlayOpenPending && activeTransfer == null && overlayMotion?.Playback is { IsCompleted:true },
            GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)),
            desktopBackdrop is { IsVisible:true } backdrop ? GetDpiForWindow(backdrop.Handle) : 0);

        internal readonly record struct OverlayDesktopBackdropTestState(bool Owner, bool Backdrop, bool WorkArea,
            bool FullMonitor, bool Settled, uint OwnerDpi, uint BackdropDpi);
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Shell
{
    internal sealed partial class OverlayShellPage
    {
        private bool? transferRailAtTop;

        // A real dock and pin on an isolated profile. Require explicit layout
        // entries so following the previous display cannot pass by inheritance.
        private async Task VerifyDockMonitorTransferAsync(PinnedWidgetWindow pin, AppearanceSettings settings,
            Action<bool, string> check)
        {
            var app = (MainWindow)App.Window!;
            var displays = DisplayArea.FindAll();
            var placement = pin.Bounds;
            if (displays.Count < 2 || DesktopDockEdge.MouseDown || DesktopDockEdge.GetCursorPos(out var prior) == 0)
                throw new InvalidOperationException("Requires two displays and an idle pointer");
            using var bench = CreateDesktopPeer();
            try
            {
                var edges = new HashSet<bool>();
                var seen = new HashSet<string>();
                // Return through the original display after visiting its neighbors.
                for (int i = 1; i <= displays.Count; i++)
                {
                    var display = displays[i % displays.Count];
                    var area = display.OuterBounds;
                    var context = await Task.Run(() => WindowsDisplayProvider.WindowDisplayContext.ReadMonitor(
                        Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(display.DisplayId)));
                    var key = await Task.Run(() => WindowsDisplayProvider.DisplayScaleIdentity.Resolve(context.DevicePaths));
                    if (string.IsNullOrEmpty(key) || !seen.Add(key) || !settings.DisplayLayouts.TryGetValue(key, out var layout))
                        throw new InvalidOperationException("Expected distinct saved monitor choices");
                    var top = layout.RailAtTop;
                    edges.Add(top);
                    int x = area.X + area.Width / 3;
                    int y = top ? area.Y + 1 : area.Y + area.Height - 2;
                    var label = $"{area.X},{area.Y} {area.Width}x{area.Height} {layout.Alignment} top={top}";
                    var work = display.WorkArea;
                    bench.Place(new(work.X + 96, work.Y + 96, 250, 135));
                    bench.Activate();
                    await WebAppUntil(() => PinnedNativeForeground() == bench.Handle);
                    app.HideOnDesktopPeerForValidation();
                    await WebAppUntil(() => !visible && app.DesktopPeerForValidation is { Listening:true });
                    await WebAppUntil(() => !retainingExitPresentation && PinnedNativeForeground() == bench.Handle);
                    await ShowHostNoticeAsync("Monitor placement", "display-probe", "Foreground test");
                    await WebAppUntil(() => notificationBanner?.IsVisible == true);
                    var banner = notificationBanner!.Bounds;
                    check(banner.X >= work.X && banner.Y >= work.Y &&
                        banner.X + banner.Width <= work.X + work.Width && banner.Y + banner.Height <= work.Y + work.Height &&
                        bannerAtTopRail == top && PinnedNativeForeground() == bench.Handle,
                        $"Banner follows foreground at {label}, bounds {banner}");
                    HideNotificationBanner();
                    // Approach the edge from inside the destination screen.
                    foreach (var inset in new[] { 160, 70, 24, 12, 0 })
                    {
                        NativeContextProbeInput.MoveOnDockBench(new(x, y + (top ? inset : -inset)));
                        await Task.Delay(25);
                    }
                    await WebAppUntil(() => app.DesktopPeerForValidation is { Ready:true } p &&
                        p.Bounds.X <= x && p.Bounds.X + p.Bounds.Width > x &&
                        Math.Abs((top ? p.Bounds.Y - p.Clearance : p.Bounds.Y + p.Bounds.Height - 1 + p.Clearance) - y) <= 4);
                    var dockPeer = app.DesktopPeerForValidation!;
                    check(PinnedNativeForeground() == bench.Handle && pin.IsVisible && pin.Bounds == placement,
                        $"Destination dock revealed without moving pin or taking focus at {label}");
                    var index = Array.FindIndex(dockPeer.Strip.Layout.Slots, slot => slot.Id == "settings");
                    if (index < 0) throw new InvalidOperationException("Missing Settings tile");
                    transferRailAtTop = null;
                    var frames = 0;
                    string? failure = null;
                    void Observe(object? sender, object args)
                    {
                        var sample = app.DockTransferState(display);
                        if ((sample.Owner && !sample.WorkArea) || (sample.Backdrop && !sample.FullMonitor))
                            failure ??= $"Unexpected window bounds during {label} at frame {frames} {sample}";
                        if (!pin.IsVisible || pin.Bounds != placement) failure ??= $"Pin changed at {label}";
                        if (sample.Owner && (activeDisplayId != key || Appearance.RailAtTop != top ||
                            Grid.GetRow(RailRegion) != (top ? 0 : 4) || Appearance.OverlayPosition != layout.Alignment))
                            failure ??= $"Wrong layout during {label} frame {frames}, top={Appearance.RailAtTop} row={Grid.GetRow(RailRegion)}";
                        if (sample.Owner && sample.Backdrop) frames++;
                    }
                    CompositionTarget.Rendering += Observe;
                    try
                    {
                        await NativeContextProbeInput.ClickWindowElementAsync(dockPeer.Handle, dockPeer.Strip.Buttons[index], right:false);
                        await WebAppUntil(() => app.DesktopPeerForValidation == null && activeWidget == "settings" &&
                            MainFocusEnabled && !switching && frames >= 3 && app.DockTransferState(display).Settled);
                        var end = app.DockTransferState(display);
                        if (DockMotion.Duration(230) > TimeSpan.Zero && Appearance.AnimateOverlayVisibility)
                            check(transferRailAtTop == top, $"Transfer artwork targets the correct rail edge at {label}, measured top={transferRailAtTop}");
                        check(failure == null && end.Owner && end.Backdrop && end.OwnerDpi == end.BackdropDpi &&
                            end.OwnerDpi > 0 && activeDisplayId == key && Appearance.RailAtTop == top &&
                            Grid.GetRow(RailRegion) == (top ? 0 : 4) && Appearance.OverlayPosition == layout.Alignment &&
                            pinned is { IsCurrent:true } && pinned.Window == pin,
                            failure ?? $"Dock to overlay {label}, {frames} frames, {end}");
                    }
                    finally { CompositionTarget.Rendering -= Observe; }
                }
                check(edges.Count == 2, "Independent top and bottom edges exercised");
            }
            finally
            {
                NativeContextProbeInput.RestoreDockPointer(prior);
                await DisableDesktopDockAsync();
            }
        }
    }
}
