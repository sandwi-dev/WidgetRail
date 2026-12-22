using Windows.Media.Playback;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayFrontend.WinUI.Media;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using static WidgetRail.OverlayFrontend.WinUI.Shell.DesktopDockEdge;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // Only reached after ControllerTestProfile verifies the disposable root.
    private async Task VerifyMusicDockPointerAsync(string id, NativePlaybackOwner.Track track,
        Func<string, Func<bool>, Task> wait, Action<string> log)
    {
        const string playback = "music.compact", queue = "music.upcoming";
        var host = (MainWindow)App.Window!;
        var saved = dock;
        var item = catalogItems.Single(entry => entry.Id == id);
        var screen = DisplayArea.Primary.OuterBounds;
        var clicks = 0;
        var target = new Button { Content = "Outside click validation",
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        target.Click += (_, _) => ++clicks;
        using var bench = new PinnedWidgetWindow("Dock input validation");
        if (GetCursorPos(out var original) == 0 || MouseDown) throw new InvalidOperationException("Pointer unavailable");
        var player = track.Player!;
        player.Pause();
        try
        {
            await ChangeDockAsync(saved.WithDesktopMode(id, "Interactive") with { DesktopDock = true, DesktopPrimaryOnly = true,
                DesktopShortcut = false, DesktopPanels = item.DockPanels!.Select(panel => PanelKey(item, panel)).ToArray() });
            bench.Place(new(screen.X + 80, screen.Y + 220, 400, 130));
            bench.SetContent(target);
            bench.SetInteraction(true);
            bench.Show();
            bench.Activate();
            await wait("test-foreground", () => PinnedNativeForeground() == bench.Handle);
            if (visible) host.HideOnDesktopPeerForValidation();
            await wait("test-background", () => !visible && !host.AppWindow.IsVisible &&
                player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Paused);

            async Task<DesktopDockPreview> Reveal()
            {
                bench.Activate();
                await wait("bench-active", () => PinnedNativeForeground() == bench.Handle);
                NativeContextProbeInput.MoveOnDockBench(new(screen.X + 220, screen.Y + 270));
                await wait("listening", () => host.DesktopPeerForValidation is { Listening:true, Visible:false });
                var peer = host.DesktopPeerForValidation!;
                NativeContextProbeInput.MoveOnDockBench(new(peer.TestDwellX, screen.Y + screen.Height - 1));
                await wait("dock-revealed", () => host.DesktopPeerForValidation?.Ready == true);
                if (PinnedNativeForeground() != bench.Handle || visible) throw new InvalidOperationException("Hover took focus");
                return host.DesktopPeerForValidation!;
            }
            var dockView = await Reveal();
            async Task Click(string layout)
            {
                var button = dockView.Strip.PanelForTest(layout) ?? throw new InvalidOperationException(
                    $"Missing {layout}, available: {string.Join(",", dockView.Strip.ShortcutsForTest.Select(b => b.Tag))}");
                await NativeContextProbeInput.ClickWindowElementAsync(dockView.Handle, button);
            }
            async Task Open(string layout)
            {
                await Click(layout);
                await wait("opened-" + layout, () => TestPanelReady && desktopPanel?.Selection?.LayoutId == layout &&
                    desktopPanel?.Presenter?.PlayerControlForValidation(layout + ".play") is { IsEnabled:true, IsLoaded:true });
                if (host.AppWindow.IsVisible || nativePlayback?.ValidationTrack(id) != track || track.Player != player)
                    throw new InvalidOperationException("Dock opened the overlay or replaced playback");
                await Task.Delay(200);
            }
            await Open(playback);
            await Open(queue);
            var list = WidgetStylesValidationPage.PanelChildren(desktopPanel!.Presenter!)
                .OfType<ScrollViewer>().Single(view => view.ScrollableHeight > 1);
            var controls = desktopPanel.Presenter!.PlayerControlForValidation(queue + ".play")!;
            var top = controls.TransformToVisual(null).TransformPoint(default).Y;
            using (var wheel = new NativeWheelProbe(list, dockView.Handle))
            {
                wheel.MoveToTarget();
                await Task.Delay(130);
                for (int i = 0; i < 5 && list.ScrollableHeight - list.VerticalOffset >= 2; i++)
                {
                    wheel.Send(-360);
                    await Task.Delay(220);
                }
                log($"queue scroll={list.VerticalOffset:F1}/{list.ScrollableHeight:F1}");
                await wait("wheel-end", () => list.VerticalOffset > 0 && list.ScrollableHeight - list.VerticalOffset < 2);
            }
            if (!controls.IsLoaded || Math.Abs(controls.TransformToVisual(null).TransformPoint(default).Y - top) > 1 ||
                track.Player != player || visible || !TestPanelReady) throw new InvalidOperationException("Queue wheel moved transport");
            await Open(playback);
            await Click(playback);
            await wait("toggle-closed", () => !dockView.Strip.HasPopup && PanelReleasedForTest(id, playback, queue));
            // Use the real tile while the overlay is hidden. This exercises pointer
            // ownership and the changing transport offer, including the no-art song.
            async Task HitTile(string command)
            {
                bool Offered() => dockView.Strip.ActionForTest(command) is { IsLoaded:true, IsEnabled:true };
                if (!Offered()) await Task.Delay(350);
                var button = dockView.Strip.ActionForTest(command);
                log($"tile {command} ready={dockView.Ready} shown={dockView.Visible} current={dockView==host.DesktopPeerForValidation} " +
                    $"offer={DesktopCommands(item).Any(c => c.Id == command && c.Invoke != null)} loaded={button?.IsLoaded} enabled={button?.IsEnabled}");
                await wait("tile-ready-" + command, Offered);
                // Leave the cursor over the button between operations. Returning
                // to the earlier edge coordinate can start the hide countdown.
                await NativeContextProbeInput.ClickWindowElementAsync(dockView.Handle,
                    dockView.Strip.ActionForTest(command)!, restorePointer: false);
                if (PinnedNativeForeground() != bench.Handle || !dockView.Visible)
                    throw new InvalidOperationException("Direct tile action took foreground or hid dock: " + command);
            }
            async Task Skip(string direction, string title)
            {
                var prior = track;
                await HitTile(direction);
                await wait("tile-" + direction, () => nativePlayback?.ValidationTrack(id) is { Ready:true } current &&
                    current != prior && current.Definition.SystemTitle?.StartsWith(title, StringComparison.Ordinal) == true &&
                    current.Player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                track = nativePlayback!.ValidationTrack(id)!;
                player = track.Player!;
                player.IsMuted = true;
                if (visible || prior.Player != null || MediaPlayerView.ResidentPlayers != 1)
                    throw new InvalidOperationException("Tile skip changed the player count or opened the overlay");
                await HitTile(DesktopDockCommands.NativeTransport);
                await wait("tile-paused-" + direction, () => player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
            }
            if (Environment.GetCommandLineArgs().Contains("--native-tile-skips"))
            {
                dockView = await Reveal();
                await Skip("next", "Where the River");
                await Skip("previous", "After the Rain");
                await HitTile(DesktopDockCommands.NativeTransport);
                await wait("tile-resumed", () => player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing);
                await HitTile(DesktopDockCommands.NativeTransport);
                await wait("tile-paused", () => player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused);
            }
            // Move away and let the strip fully retract before testing a fresh dwell.
            dockView = await Reveal();
            await Open(queue);
            await NativeContextProbeInput.ClickWindowElementAsync(bench.Handle, target);
            await wait("outside-closed", () => !dockView.Strip.HasPopup && !dockView.Visible && PanelReleasedForTest(id, playback, queue));
            if (clicks != 1 || PinnedNativeForeground() != bench.Handle || host.AppWindow.IsVisible ||
                track.Player != player || player.PlaybackSession.PlaybackState != Windows.Media.Playback.MediaPlaybackState.Paused)
                throw new InvalidOperationException($"Outside click count={clicks} or lost state");
            log("outside click delivered once, playback retained");
            host.ShowOverlay();
            await wait("returned", () => visible && foreground && MainFocusEnabled);
            await PinAsync(id, playback);
            await wait("pin-playback", () => pinned?.LayoutId == playback && pinned.IsCurrent && foreground);
            bench.Activate();
            await wait("bench-after-pin", () => PinnedNativeForeground() == bench.Handle);
            if (visible) host.HideOnDesktopPeerForValidation();
            dockView = await Reveal();
            await wait("pinned-conflict", () => dockView.Strip.PanelForTest(playback) is { IsEnabled:false });
            if (pinned?.LayoutId != playback || !pinned.IsCurrent || !pinned.Window.IsVisible ||
                desktopPanel != null || player != track.Player || MediaPlayerView.ResidentPlayers != 1)
                throw new InvalidOperationException("The dock displaced the existing playback pin");
            host.ShowOverlay();
            await wait("return-to-pin", () => visible && foreground && pinned?.IsCurrent == true);
            await UnpinAsync(save:false);
            await wait("released-pin", () => MainFocusEnabled && PanelReleasedForTest(id, playback, queue));
        }
        finally
        {
            NativeContextProbeInput.RestoreDockPointer(original);
            await ChangeDockAsync(saved);
        }
    }
}
