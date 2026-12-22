using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using static WidgetRail.OverlayFrontend.WinUI.Shell.DesktopDockEdge;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    internal void EnableServiceDockValidation(string path)
    {
        _ = ControllerTestProfile(path);
        var started = false;
        Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            var checks = new List<string>();
            string? error = null;
            try
            {
                if (startup != null) await startup;
                var item = catalogItems.Single(i => i.Id == "indexed-owned");
                var layout = item.DockPanels!.Single().LayoutId;
                var saved = dock;
                if (GetCursorPos(out var before) == 0 || MouseDown) throw new InvalidOperationException("Pointer unavailable");
                using var bench = CreateDesktopPeer();
                var test = new ServiceDockProbe(this, bench, layout, checks);
                try
                {
                    await ChangeDockAsync(saved.WithDesktopMode(item.Id, "Interactive") with
                    {
                        DesktopDock = true, DesktopPrimaryOnly = true, DesktopShortcut = false,
                        DesktopPanels = [PanelKey(item, item.DockPanels!.Single())]
                    });
                    await test.Wait("Service widget entry", () => activeWidget == item.Id && MainFocusEnabled);
                    if (layout == "music.compact") await VerifyYoutubePanelAsync(test);
                    else if (layout == "spotify.pinned.up-next") await VerifySpotifyPanelAsync(test);
                    else throw new InvalidOperationException("Unknown test layout");
                    await PinAsync(item.Id, layout);
                    await test.Wait("Open corresponding pin", () => pinned?.LayoutId == layout &&
                        pinned.IsCurrent && pinned.Presenter is { IsLoaded:true });
                    await VerifyServicePinAsync(test, layout);
                    await test.Hide();
                    await test.Wait("Click-through pin on desktop", () => pinned is
                        { Window: { IsVisible:true, Interactive:false, DesktopInput:false, NativeInputEnabled:false } });
                    test.Check(GetAncestor(WindowFromPoint(new(pinned!.Window.Bounds.X + pinned.Window.Bounds.Width / 2,
                        pinned.Window.Bounds.Y + pinned.Window.Bounds.Height / 2)), 2) != pinned.Window.Handle,
                        "Desktop hit test passes through the inactive pin");
                    await test.Reveal();
                    await test.Wait("Pinned layout conflict", () => ((MainWindow)App.Window!).DesktopPeerForValidation?
                        .Strip.PanelForTest(layout) is { IsEnabled:false });
                    test.Check(pinned is { IsCurrent:true, Window.IsVisible:true } && desktopPanel == null,
                        "Active pin prevents opening a duplicate dock panel");
                    ((MainWindow)App.Window!).ShowOverlay();
                    await test.Wait("Return to active pin", () => visible && foreground && pinned?.IsCurrent == true);
                    await UnpinAsync(save:false);
                    await test.Wait("Release pin", () => MainFocusEnabled && PanelReleasedForTest(item.Id, layout));
                }
                finally
                {
                    NativeContextProbeInput.RestoreDockPointer(before);
                    await ChangeDockAsync(saved);
                }
            }
            catch (Exception ex) { error = ex.ToString(); }
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = error is null, checks, error }));
        };
    }

    private async Task VerifyServicePinAsync(ServiceDockProbe test, string layout)
    {
        var pin = pinned!;
        var view = pin.Presenter!;
        var spotify = layout == "spotify.pinned.up-next";
        const string prefix = "spotify.player.pinned-up-next.";
        var play = spotify ? prefix + "play-toggle" : "player.pinned.toggle";
        bool Focused(string id) => view.PlayerControlForValidation(id) is { } control &&
            ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot), control);
        await EnterPinnedAsync();
        await test.Wait("Enter player pin", () => PinnedInputActive && Focused(play));
        if (spotify)
        {
            var listId = "spotify.pinned-up-next.scroll";
            ViewNode[] Rows() => view.CurrentBinding is { } current
                ? ServiceNodes(current.View.Root).FirstOrDefault(n => n.Id == listId)?.Children.ToArray() ?? [] : [];
            await test.Wait("Pinned Spotify queue", () => Rows().Length == 10);
            var rows = Rows();
            async Task Move(WidgetRail.OverlayPlatformClient.NavigationDirection direction, string id)
            {
                var input = WidgetRail.OverlayPlatformClient.ControllerFrame.Create();
                input.Connected = 1;
                input.DpadNavigation = new() { Direction = direction, Phase = WidgetRail.OverlayPlatformClient.NavigationPhase.Pressed };
                Receive(input);
                await test.Wait("D-pad " + direction + " to " + id, () => Focused(id));
            }
            await Move(WidgetRail.OverlayPlatformClient.NavigationDirection.Right, prefix + "next");
            await Move(WidgetRail.OverlayPlatformClient.NavigationDirection.Right, prefix + "repeat");
            await Move(WidgetRail.OverlayPlatformClient.NavigationDirection.Right, rows[0].Id);
            foreach (var row in rows.Skip(1))
                await Move(WidgetRail.OverlayPlatformClient.NavigationDirection.Down, row.Id);
            var scroll = (ScrollViewer)view.PlayerElementForValidation(listId)!;
            var last = view.PlayerControlForValidation(rows[^1].Id)!;
            await test.Wait("Pinned queue reveal", () =>
                last.TransformToVisual(scroll).TransformPoint(new(0, last.ActualHeight)).Y <= scroll.ActualHeight + 1);
            test.Check(scroll.VerticalOffset > 0 && scroll.MaxHeight > 312,
                $"Spotify pin kept window sizing, tenth row at offset {scroll.VerticalOffset:F1}");
            await Move(WidgetRail.OverlayPlatformClient.NavigationDirection.Left, play);
        }
        else
        {
            foreach (var glyph in new[] { WidgetGlyph.Play, WidgetGlyph.Pause })
            {
                await RouteButtonAsync(ControllerButton.X, ControllerEventPhase.Pressed);
                await RouteButtonAsync(ControllerButton.X, ControllerEventPhase.Released);
                await test.Wait("Compact pin play/pause", () => view.CurrentBinding is { } current &&
                    ServiceNodes(current.View.Root).Any(n => n.Id == play && n.Glyph == glyph));
            }
            test.Check(view.PlayerElementForValidation("music.dock.queue") == null,
                "YouTube Music compact pin stayed compact and accepted X twice");
        }
        ExitPinnedInteraction(restoreMain:true);
        await test.Wait("Pin gives focus back", () => !PinnedInputActive && foreground);
    }

    private static IEnumerable<ViewNode> ServiceNodes(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(ServiceNodes));

    private async Task VerifyYoutubePanelAsync(ServiceDockProbe test)
    {
        static ViewNode? Node(WidgetViewPresenter view, string id) => view.CurrentBinding is { } current
            ? ServiceNodes(current.View.Root).FirstOrDefault(n => n.Id == id) : null;
        ListViewBase? Home() => WidgetStylesValidationPage.PanelChildren(test.Main).OfType<ListViewBase>()
            .FirstOrDefault(list => list.Items.Count == 100);
        int FocusIndex()
        {
            for (var node = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
                if (node is GridViewItem or ListViewItem) return Home()?.IndexFromContainer(node) ?? -1;
            return -1;
        }
        double Offset() => WidgetStylesValidationPage.PanelChildren(Home()!).OfType<ScrollViewer>().First().VerticalOffset;
        await test.Wait("Home list loaded", () => Home() != null || Node(test.Main, "setup.waveform") != null);
        if (Node(test.Main, "setup.waveform") != null) await test.Main.HandleControllerButtonAsync(ControllerButton.B);
        await test.Wait("Home content", () => Home() != null);
        await test.Wait("Home paused song", () => Node(test.Main, "player.main.title")?.Text == "Song 120");
        if (FocusIndex() < 0) test.Main.FocusHostTarget("music.scroll.home");
        await test.Wait("Home collection focus", () => FocusIndex() >= 0);
        for (var step = 0; step < 12; step++)
        {
            var previous = FocusIndex();
            test.Main.MoveFocus(FocusNavigationDirection.Down);
            await test.Wait("Home navigation", () => FocusIndex() > previous);
        }
        await Task.Delay(350);
        var homeIndex = FocusIndex();
        var homeOffset = Offset();
        test.Check(homeOffset > 0, $"Home scrolled to {homeIndex} at {homeOffset}");
        await test.Hide();
        await test.Reveal();
        await test.Open();
        Control? Toggle() => test.Panel.PlayerControlForValidation("player.pinned.toggle");
        bool Playing(bool playing) => Toggle() is { IsEnabled:true } &&
            Node(test.Panel, "player.pinned.toggle")?.Glyph == (playing ? WidgetGlyph.Pause : WidgetGlyph.Play);
        ViewNode[] Rows() => Node(test.Panel, "music.dock.queue")?.Children.ToArray() ?? [];
        bool Tenth(int index) => Rows() is { Length:10 } rows && rows[9].Id.EndsWith("." + index, StringComparison.Ordinal);
        await test.Wait("Paused plus ten upcoming", () => Playing(false) && Tenth(130));
        await test.WheelToEnd(Toggle()!);
        var rows = Rows();
        var first = rows[0].AccessibilityLabel;
        test.Check(first?.Contains("Song 121") == true && first == rows[9].AccessibilityLabel,
            "First and tenth rows offer the same recording");
        await test.Click(test.Panel.PlayerElementForValidation(rows[9].Id)!);
        await test.Wait("Later duplicate selected", () => Playing(true) && Tenth(140));
        test.Check(Node(test.Panel, "player.pinned.title")?.Text == "Song 121",
            "Tenth occurrence plays and retains the original tail");
        await test.Click(Toggle()!);
        await test.Wait("Paused from dock", () => Playing(false));
        Slider? Seek() => test.Panel.PlayerControlForValidation("player.pinned.seek.slider") as Slider;
        await test.Wait("Seek available", () => Seek() is { IsEnabled:true });
        await test.Click(Seek()!);
        await test.Wait("Paused seek", () => Seek() is { } seek && seek.Value > seek.Maximum * .35 && seek.Value < seek.Maximum * .65);
        await test.Click(Toggle()!);
        await test.Wait("Resume", () => Playing(true));
        test.Check(!visible && TestPanelReady, "Pause, seek and resume stay on the desktop");
        await test.Dismiss();
        await test.Reveal();
        await test.Open();
        await test.Wait("Reopened player", () => Playing(true) && Tenth(140) && Seek() is { } seek && seek.Value > seek.Maximum * .35);
        var ids = Rows().Select(row => row.Id).ToArray();
        await test.KeyboardRows(ids);
        var list = (ScrollViewer)test.Panel.PlayerElementForValidation("music.dock.queue")!;
        var offset = list.VerticalOffset;
        bool KeptRow() => test.Panel.PlayerControlForValidation(ids[^1]) is { } last &&
            ReferenceEquals(FocusManager.GetFocusedElement(test.Panel.XamlRoot), last) && list.IsLoaded &&
            last.TransformToVisual(list).TransformPoint(default).Y >= 0;
        await test.Wait("Track near its end", () => Seek() is { } end && end.Value > .95 * end.Maximum);
        test.Check(KeptRow() && Math.Abs(list.VerticalOffset - offset) < 2, "Progress update kept the scrolled row and viewport");
        await test.Wait("Player advanced without a click", () => Playing(true) && Tenth(141) &&
            Node(test.Panel, "player.pinned.title")?.Text == "Song 131");
        await Task.Delay(300);
        test.Check(KeptRow() && list.VerticalOffset > 0, "Automatic advance kept the focused occurrence visible");
        await test.Return();
        await test.Wait("Home focus restored", () => Home() != null && FocusIndex() == homeIndex &&
            Node(test.Main, "player.main.title")?.Text == "Song 131");
        await Task.Delay(300);
        test.Check(FocusIndex() == homeIndex && Math.Abs(Offset() - homeOffset) < 2,
            $"Home retained item {homeIndex} and offset {Offset()}");
    }

    private sealed class ServiceDockProbe
    {
        private readonly OverlayShellPage page;
        private readonly PinnedWidgetWindow bench;
        private readonly Button outside;
        private readonly string layout;
        private readonly List<string> checks;
        private readonly MainWindow host = (MainWindow)App.Window!;
        private int clicks;
        private DesktopDockPreview Peer => host.DesktopPeerForValidation ?? throw new InvalidOperationException("Dock missing");
        public WidgetViewPresenter Main => page.surface ?? throw new InvalidOperationException("Main missing");
        public WidgetViewPresenter Panel => page.desktopPanel?.Presenter ?? throw new InvalidOperationException("Panel missing");

        internal ServiceDockProbe(OverlayShellPage page, PinnedWidgetWindow bench, string layout, List<string> checks)
        {
            this.page = page;
            this.bench = bench;
            this.layout = layout;
            this.checks = checks;
            outside = new Button { Content = "Outside click", HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch };
            outside.Click += (_, _) => clicks++;
            bench.SetContent(outside);
            var screen = DisplayArea.Primary.OuterBounds;
            bench.Place(new(screen.X + 80, screen.Y + 420, 300, 110));
        }

        public async Task Wait(string description, Func<bool> condition)
        {
            var end = Environment.TickCount64 + 10000;
            while (!condition())
            {
                if (Environment.TickCount64 >= end || page.RecoveryVisible)
                    throw new TimeoutException($"{description}, active={page.activeWidget}, visible={page.visible}, " +
                        $"selected={page.desktopPanel?.Selection?.LayoutId}, ready={page.TestPanelReady}, peer={host.DesktopPeerForValidation?.Ready}, " +
                        $"scope={page.surface?.CurrentBinding?.View.ActiveInputScopeId}, panel={page.desktopPanel?.Presenter?.CurrentBinding?.View.ActiveInputScopeId}, " +
                        $"focus={Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(FocusManager.GetFocusedElement(page.XamlRoot) as DependencyObject ?? page)}");
                await Task.Delay(25);
            }
        }

        public void Check(bool pass, string message)
        {
            if (!pass) throw new InvalidOperationException(message);
            checks.Add(message);
        }

        public async Task Hide()
        {
            bench.Activate();
            await Wait("Test target active", () => PinnedNativeForeground() == bench.Handle);
            host.HideOnDesktopPeerForValidation();
            await Wait("Overlay closed", () => !page.visible && !host.AppWindow.IsVisible);
        }

        public async Task Reveal()
        {
            var bounds = DisplayArea.Primary.OuterBounds;
            var x = bounds.X + bounds.Width / 2;
            NativeContextProbeInput.MoveOnDockBench(new(x, bounds.Y + bounds.Height / 2));
            await Wait("Dock listening", () => host.DesktopPeerForValidation is { Listening:true, Visible:false });
            var top = page.Appearance.RailAtTop;
            var y = top ? bounds.Y + 1 : bounds.Y + bounds.Height - 2;
            NativeContextProbeInput.MoveOnDockBench(new(x, y + (top ? 60 : -60)));
            await Task.Delay(80);
            NativeContextProbeInput.MoveOnDockBench(new(x, y));
            await Wait("Dock revealed", () => host.DesktopPeerForValidation?.Ready == true);
            Check(!page.visible && PinnedNativeForeground() == bench.Handle, $"Dock at top={top} kept foreground app");
        }

        public async Task Open()
        {
            await Wait("Shortcut available", () => Peer.Strip.PanelForTest(layout) is { IsEnabled:true, IsLoaded:true });
            var clock = System.Diagnostics.Stopwatch.StartNew();
            page.TrackPanelStage = stage => checks.Add($"Panel {stage} at {clock.ElapsedMilliseconds}ms");
            try
            {
                await NativeContextProbeInput.ClickWindowElementAsync(Peer.Handle, Peer.Strip.PanelForTest(layout)!, restorePointer:false);
                await Wait("Open " + layout, () => page.TestPanelReady && page.desktopPanel?.Selection?.LayoutId == layout &&
                    page.desktopPanel.Presenter?.IsLoaded == true);
            }
            finally { page.TrackPanelStage = null; }
        }

        public Task Click(FrameworkElement element)
        {
            // Popup UIA coordinates can be relative to the dock client. Map
            // through the same XamlRoot and HWND as the wheel probe.
            if (!element.IsLoaded || element.ActualWidth <= 0 || element.ActualHeight <= 0)
                throw new InvalidOperationException("Unrealized panel control");
            var center = element.TransformToVisual(null).TransformPoint(new(element.ActualWidth / 2, element.ActualHeight / 2));
            var scale = element.XamlRoot.RasterizationScale;
            var point = new Point(Peer.Bounds.X + (int)(center.X * scale), Peer.Bounds.Y + (int)(center.Y * scale));
            var popup = GetAncestor(WindowFromPoint(point), 2);
            return NativeContextProbeInput.ClickWindowElementAsync(popup, element,
                screenPoint:new Windows.Foundation.Point(point.X, point.Y), restorePointer:false);
        }

        public async Task WheelToEnd(FrameworkElement fixedTransport)
        {
            ScrollViewer[] Scrollers() => WidgetStylesValidationPage.PanelChildren(Panel)
                .OfType<ScrollViewer>().Where(s => s.IsLoaded && s.ScrollableHeight > 1).ToArray();
            await Wait("Queue arranged", () => fixedTransport.ActualHeight > 0 && Panel.ActualHeight > 0);
            await Task.Delay(250);
            var outer = VisualTreeHelper.GetParent(Panel);
            while (outer != null && outer is not ScrollViewer) outer = VisualTreeHelper.GetParent(outer);
            var viewport = (ScrollViewer?)outer ?? throw new InvalidOperationException("Missing panel viewport");
            var views = Scrollers();
            checks.Add($"Panel {Panel.ActualWidth}x{Panel.ActualHeight}, outer {viewport.ViewportHeight}/{viewport.ExtentHeight}, inner scroll regions={views.Length}");
            var scroll = views.Length == 0 ? viewport : views.Single();
            var y = fixedTransport.TransformToVisual(viewport).TransformPoint(default).Y;
            using var wheel = new NativeWheelProbe(scroll, Peer.Handle);
            wheel.MoveToTarget();
            await Task.Delay(120);
            for (var i = 0; i < 12 && scroll.ScrollableHeight - scroll.VerticalOffset >= 2; i++)
            {
                wheel.Send(-360);
                await Task.Delay(220);
            }
            var after = fixedTransport.TransformToVisual(viewport).TransformPoint(default).Y;
            Check(views.Length == 1 && viewport.ScrollableHeight <= 1 && scroll.VerticalOffset > 0 &&
                scroll.ScrollableHeight - scroll.VerticalOffset < 2 && fixedTransport.IsLoaded && Math.Abs(after - y) <= 1,
                $"Queue {scroll.VerticalOffset:F1}/{scroll.ScrollableHeight:F1}, transport y={y:F1} to {after:F1}");
        }

        public async Task KeyboardRows(string[] ids)
        {
            await Wait("Queue controls realized", () => ids.All(id => Panel.PlayerControlForValidation(id) is { IsEnabled:true }));
            var first = Panel.PlayerControlForValidation(ids[0])!;
            Check(first.Focus(FocusState.Keyboard), "Keyboard enters the first queue row");
            for (var i = 1; i < ids.Length; i++)
            {
                if (PinnedNativeForeground() != Peer.Handle) throw new InvalidOperationException("Dock lost foreground");
                NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Tab);
                await Wait("Tab to row " + (i + 1), () => ReferenceEquals(FocusManager.GetFocusedElement(Panel.XamlRoot),
                    Panel.PlayerControlForValidation(ids[i])));
            }
            var scroll = WidgetStylesValidationPage.PanelChildren(Panel).OfType<ScrollViewer>()
                .Single(s => s.IsLoaded && s.ScrollableHeight > 1);
            var last = Panel.PlayerControlForValidation(ids[^1])!;
            await Wait("Reveal focused last row", () =>
            {
                var bounds = last.TransformToVisual(scroll).TransformBounds(new(0, 0, last.ActualWidth, last.ActualHeight));
                return bounds.Top >= -1 && bounds.Bottom <= scroll.ActualHeight + 1;
            });
            Check(page.TestPanelReady && !page.visible, "Tab reaches the entire tenth row without reopening the overlay");
        }

        public async Task Dismiss()
        {
            var previous = clicks;
            await NativeContextProbeInput.ClickWindowElementAsync(bench.Handle, outside, restorePointer:false);
            await Wait("Outside dismiss", () => !Peer.Visible && page.PanelReleasedForTest("indexed-owned", layout));
            Check(clicks == previous + 1 && PinnedNativeForeground() == bench.Handle && !page.visible,
                "Outside click delivered exactly once without opening overlay");
        }

        public async Task Return()
        {
            host.ShowOverlay();
            await Wait("Main restored", () => page.visible && page.MainFocusEnabled && page.activeWidget == "indexed-owned" &&
                page.PanelReleasedForTest("indexed-owned", layout));
        }
    }
}
