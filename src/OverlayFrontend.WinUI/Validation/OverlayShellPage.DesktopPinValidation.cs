using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.OverlayFrontend.WinUI.Browser;
using WidgetRail.WidgetPresentationSession;
using Windows.System;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    internal void EnableDesktopPinValidation(string path)
    {
        var browserTest = Environment.GetCommandLineArgs().Contains("--desktop-browser-input");
        if (browserTest)
            BrowserSurface.FixturePage = _ => """<html><title>Pinned input</title><body style="margin:0"><input id="field" style="width:100%;height:100%" oninput="document.title='Typed'"></body></html>""";
        var started = false;
        Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            var checks = new List<string>();
            Exception? failure = null;
            void Check(bool condition, string message)
            {
                if (!condition) throw new InvalidOperationException(message);
                checks.Add(message);
            }
            try
            {
                if (startup is not null) await startup;
                await WebAppUntil(() => foreground && activeWidget is not null && !switching);
                var widget = activeWidget!;
                if (browserTest)
                {
                    BrowserSlot? Slot(DependencyObject presenter) => FindIntroductionTarget(presenter, "browser.page") as BrowserSlot;
                    await WebAppUntil(() => surface is not null && Slot(surface)?.Surface is { IsReady: true });
                    var page = Slot(surface!)!.Surface!;
                    page.NavigateForValidation("https://example.com/pin");
                    await WebAppUntil(() => page.CurrentTitle == "Pinned input");
                    await PinAsync(widget, WidgetPinnedProjection.FullWidgetLayoutId);
                    var pin = pinned!;
                    await WebAppUntil(() => ReferenceEquals(Slot(pin.Presenter!)?.Surface, page) && page.IsLoaded);
                    var tools = await Adjust(pin);
                    tools.ClickThrough.IsOn = false;
                    await Click(tools, tools.Save);
                    await WebAppUntil(() => foreground && !PinnedAdjustmentActive);
                    using var desktop = CreateDesktopPeer();
                    await HideForDesktopInputAsync(desktop);
                    Check(pin.Window.DesktopInput, "Full browser pin accepts desktop input");
                    var address = FindControl<Button>(page, "Browser.Address")!;
                    await WebAppUntil(() => address is { IsLoaded: true, ActualWidth: > 0, IsEnabled: true });
                    await NativeContextProbeInput.ClickWindowElementAsync(pin.Window.Handle, address, pin.Window.AutomationRoot);
                    await WebAppUntil(() => page.FixtureEditor is { IsCompact: true, IsLoaded: true } entry &&
                        entry.EditorForValidation.FocusState != FocusState.Unfocused);
                    NativeContextProbeInput.PressKey(VirtualKey.Escape);
                    await WebAppUntil(() => page.FixtureEditor is null);
                    Check(!visible && page.CurrentTitle == "Pinned input", "Pinned address bar opens compact and cancels without navigating or showing the overlay");
                    await NativeContextProbeInput.ClickWindowElementAsync(pin.Window.Handle, page, pin.Window.AutomationRoot);
                    await WebAppUntil(() => page.HasNativeKeyboardFocus);
                    NativeContextProbeInput.PressKey(VirtualKey.H);
                    await WebAppUntil(() => page.CurrentTitle == "Typed");
                    Check(!visible && !App.Window!.AppWindow.IsVisible, "Click and physical typing reached the local WebView page while the overlay stayed closed");
                    ((MainWindow)App.Window!).ShowOverlay();
                    await WebAppUntil(() => foreground && !switching);
                    Check(!pin.Window.NativeInputEnabled && ReferenceEquals(Slot(pin.Presenter!)?.Surface, page),
                        "The same browser returns to passive input on overlay open");
                    return;
                }
                await PinAsync(widget, "gallery.summary");
                var summary = pinned!;
                await PinAsync(widget, "gallery.level");
                var level = pinned!;
                await PinAsync(widget, "gallery.readout");
                var passive = pinned!;
                Check(pins.Count == 3, "Three independent SDK layouts are live");
                var toolbar = await Adjust(passive);
                Check(toolbar.PendingClickThrough is null, "Display-only layout has no click-through switch");
                CancelPinnedAdjustment();
                toolbar = await Adjust(level);
                Check(toolbar.PendingClickThrough == true, "An interactive pin starts click-through");
                await CapturePinToolbarAsync(toolbar, path + ".png");
                await Click(toolbar, toolbar.ClickThrough);
                Check(toolbar.PendingClickThrough == false, "Physical mouse toggles the pin preference");
                await Click(toolbar, toolbar.Cancel);
                toolbar = await Adjust(level);
                Check(toolbar.PendingClickThrough == true, "Cancel restored click-through");
                toolbar.ClickThrough.Focus(FocusState.Keyboard);
                NativeContextProbeInput.PressKey(VirtualKey.Space);
                await WebAppUntil(() => toolbar.PendingClickThrough == false);
                await Click(toolbar, toolbar.Save);
                await WebAppUntil(() => !PinnedAdjustmentActive && foreground);
                var saved = await pinnedStore!.LoadAsync();
                Check(saved.Find(widget, level.LayoutId)?.DesktopInput == true && saved.Find(widget, summary.LayoutId)?.DesktopInput == false,
                    "Space and Save persist just the selected layout");
                await UnpinAsync(true, level);
                await PinAsync(widget, "gallery.level");
                level = pinned!;
                Check(!level.Window.NativeInputEnabled, "Re-pinned layout still uses overlay activation rules while open");
                using var peer = CreateDesktopPeer();
                await HideForDesktopInputAsync(peer);
                Check(level.Window.DesktopInput && level.Window.NativeInputEnabled && !passive.Window.NativeInputEnabled &&
                    !summary.Window.NativeInputEnabled && !PinnedInputActive, "Closed overlay enables only the opted-in layout");
                await WebAppUntil(() => FindIntroductionTarget(level.Presenter!, "gallery.pin.slider") is Slider { IsLoaded: true, ActualWidth: > 0 });
                var slider = (Slider)FindIntroductionTarget(level.Presenter!, "gallery.pin.slider")!;
                string? Readout() => Nodes(passive.Presenter!.CurrentBinding!.View.Root)
                    .FirstOrDefault(node => node.Id == "gallery.pin.readout.value")?.Text;
                var initial = Readout() ?? throw new InvalidOperationException("Missing passive readout.");
                var root = level.Window.AutomationRoot;
                var point = slider.TransformToVisual(root).TransformPoint(new(slider.ActualWidth * .75, slider.ActualHeight / 2));
                var scale = root.XamlRoot.RasterizationScale;
                await NativeContextProbeInput.ClickWindowElementAsync(level.Window.Handle, slider,
                    screenPoint: new(level.Window.Bounds.X + point.X * scale, level.Window.Bounds.Y + point.Y * scale));
                await WebAppUntil(() => Readout() != initial);
                Check(!visible && !App.Window!.AppWindow.IsVisible && !PinnedInteractionRequested,
                    "One direct click changed the worker's level in a separate passive layout without reopening");
                var clicked = Readout();
                NativeContextProbeInput.PressKey(VirtualKey.Left);
                await WebAppUntil(() => Readout() != clicked);
                Check(!visible && level.HasForeground, "Physical arrow key changes the same level with the overlay hidden");
                ((MainWindow)App.Window!).ShowOverlay();
                await WebAppUntil(() => foreground && !switching);
                Check(!level.Window.NativeInputEnabled && !level.Window.DesktopInput,
                    "Reopening restores the normal overlay activation boundary");
                toolbar = await Adjust(level);
                await Click(toolbar, toolbar.ClickThrough);
                await Click(toolbar, toolbar.Save);
                await WebAppUntil(() => !PinnedAdjustmentActive && foreground);
                ImmediateHideRequested?.Invoke();
                await WebAppUntil(() => !App.Window!.AppWindow.IsVisible);
                Check(!level.Window.NativeInputEnabled && (await pinnedStore.LoadAsync()).Find(widget, level.LayoutId)?.DesktopInput == false,
                    "Re-enabling click-through restores pass-through while hidden");
                ((MainWindow)App.Window!).ShowOverlay();
            }
            catch (Exception error) { failure = error; }
            finally
            {
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = failure is null, checks, error = failure?.ToString(),
                    visible, foreground, pointer = NativeContextProbeInput.LastPointerTrace,
                    layouts = pins.Select(pin => new { pin.LayoutId, pin.HasForeground, pin.Window.DesktopInput,
                        nodes = pin.Presenter?.CurrentBinding is { } binding ? Nodes(binding.View.Root).Select(node => new { node.Id, node.Value }).ToArray() : null }).ToArray() }));
            }

            async Task<PinnedAdjustmentToolbar> Adjust(PinnedSurface target)
            {
                await WebAppUntil(() => foreground && !switching && !PinnedAdjustmentActive);
                pinned = target;
                await BeginPinnedAdjustmentAsync();
                await WebAppUntil(() => pinAdjustmentToolbar?.Save.IsLoaded == true);
                await Task.Delay(150);
                return pinAdjustmentToolbar!;
            }
            static Task Click(PinnedAdjustmentToolbar toolbar, FrameworkElement element) =>
                NativeContextProbeInput.ClickWindowElementAsync(toolbar.Window.Handle, element, toolbar.Window.AutomationRoot);
        };
    }

    private async Task HideForDesktopInputAsync(PinnedWidgetWindow peer)
    {
        ImmediateHideRequested?.Invoke();
        await WebAppUntil(() => !App.Window!.AppWindow.IsVisible);
        peer.Activate();
        await WebAppUntil(() => PinnedNativeForeground() == peer.Handle);
    }

    private static PinnedWidgetWindow CreateDesktopPeer()
    {
        var peer = new PinnedWidgetWindow("Desktop pin input fixture", layer: PeerWindowLayer.Toolbar);
        peer.SetContent(new Button { Content = "Test desktop" });
        peer.Place(new(80, 80, 250, 135));
        peer.SetInteraction(true);
        peer.Show();
        return peer;
    }
}
