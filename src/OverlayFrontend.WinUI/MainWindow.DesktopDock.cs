using Microsoft.UI.Windowing;
using System.Runtime.InteropServices;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.WidgetBridge;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    private DesktopDockPreview? desktopDock;
    private ulong? pendingDockApproach, waitingDockDisplay;
    private bool desktopQueued, desktopPaused, desktopLocked, desktopSuspended, desktopSessionRegistered;
    private nint desktopSessionWindow;
    private DesktopDockPreview? desktopOrigin, desktopReturn;
    private Motion.DesktopDockTransfer? activeTransfer;
    private long transferVersion;

    private void EndDockTransfer()
    {
        var active = activeTransfer;
        if (active == null) return;
        activeTransfer = null;
        active.Dispose();
        (RootFrame.Content as OverlayShellPage)?.FinishDockTransfer();
    }

    private async Task RunDockTransferAsync(OverlayShellPage page, long version, bool opening)
    {
        var peer = opening ? desktopOrigin : desktopReturn;
        desktopOrigin = null;
        EndDockTransfer();
        if (peer == null || cleanupStarted || version != overlayVisibilityVersion) return;
        transferVersion = version;
        try
        {
            var point = AppWindow.Position;
            activeTransfer = page.PrepareDockTransfer(DockTransferLayer, peer, opening, point.X, point.Y);
            if (activeTransfer != null)
            {
                var playback = activeTransfer.Play();
                if (opening) _ = ReleaseDesktopAfterPaintAsync(peer);
                await playback;
            }
            if (!opening && version == overlayVisibilityVersion && !cleanupStarted && !overlayRequestedVisible &&
                desktopDock == peer && desktopReturn == peer && peer.PresentReturn())
                await CommitDockFrameAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Diagnostics.FrontendFailureLog.Current.Write("desktop-dock-motion", error); }
        finally
        {
            if (version == transferVersion)
            {
                if (activeTransfer == null) page.FinishDockTransfer();
                EndDockTransfer();
                if (opening && desktopDock == peer) QueueDesktopDock();
            }
        }
    }

    private async Task ReleaseDesktopAfterPaintAsync(DesktopDockPreview source)
    {
        await CommitDockFrameAsync();
        if (desktopDock == source && overlayRequestedVisible) RetireDesktopPeer();
    }

    // Both directions need the destination painted before the source
    // disappears. Bound the wait if Windows suspends composition.
    private static async Task CommitDockFrameAsync()
    {
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Render(object? sender, object args) => frame.TrySetResult();
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Render;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(180));
            await frame.Task.WaitAsync(timeout.Token);
            await Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread().RequestCommitAsync().AsTask(timeout.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Diagnostics.FrontendFailureLog.Current.Write("desktop-dock-commit", error); }
        finally { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Render; }
    }

    private bool ReturnToDesktopDock(OverlayShellPage page)
    {
        if (!page.DesktopDockEnabled || !overlayRequestedVisible || cleanupStarted || desktopPaused ||
            desktopLocked || desktopSuspended || !page.DesktopDockAvailable || taskHandoff != null || chooserHidePending) return false;
        try
        {
            // A click on the active tile should close directly into a game.
            // Otherwise ResumeFromOverlay must immediately hide the new dock,
            // producing a flash. Recheck after hide too in case the target changed.
            var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
            if (screen != null && foregroundReturnTarget is { } target && BackgroundWindowVisible(target) &&
                !DesktopDockEdge.AllowsWindow((nint)(nuint)target.Handle, screen.OuterBounds))
            {
                HideOverlay();
                return true;
            }
            RefreshDesktopDock(page, returning: true);
            if (desktopDock is not { EdgeAvailable: true } peer) { RetireDesktopPeer(); return false; }
            desktopReturn = peer;
            HideOverlay();
            if (!overlayRequestedVisible) return true;
            desktopReturn = null;
            RetireDesktopPeer();
        }
        catch (Exception error)
        {
            desktopReturn = null;
            RetireDesktopPeer();
            Diagnostics.FrontendFailureLog.Current.Write("desktop-dock-return", error);
        }
        return false;
    }

    private void InitializeDesktopDock(OverlayShellPage page)
    {
        page.ReturnToDesktop = () => ReturnToDesktopDock(page);
        page.DesktopDockChanged += () =>
        {
            // Catalogue publication also projects the rail. Leave unchanged
            // slots in their live HWND. A replaced provider must drop its
            // hit targets immediately, even during a pointer interaction.
            if (!AppWindow.IsVisible && !overlayRequestedVisible && page.DesktopDockEnabled &&
                page.DesktopDockAvailable && desktopDock is { Visible: true } peer &&
                peer.Strip.RequiresLayout?.Invoke() == false) return;
            QueueDesktopDock();
        };
        page.DesktopContentChanged += () =>
        {
            if (desktopDock is not { } peer || AppWindow.IsVisible || desktopQueued) return;
            var changed = peer.Strip.RequiresLayout?.Invoke() == true;
            // A pending change can also reverse before the user leaves.
            if (peer.Visible) peer.PendingLayout = changed;
            else if (changed) QueueDesktopDock();
        };
        page.AppearanceLoaded += _ => QueueDesktopDock();
        AppWindow.Changed += (_, change) =>
        {
            if (!change.DidVisibilityChange) return;
            if (AppWindow.IsVisible && (desktopOrigin != null || activeTransfer != null)) return;
            if (AppWindow.IsVisible) desktopDock?.Stop();
            else if (desktopReturn == desktopDock && desktopReturn != null)
            {
                var peer = desktopReturn;
                desktopReturn = null;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!cleanupStarted && desktopDock == peer && !AppWindow.IsVisible && !overlayRequestedVisible)
                        peer.ResumeFromOverlay();
                });
                return;
            }
            QueueDesktopDock();
        };
    }

    private void QueueDesktopDock()
    {
        if (cleanupStarted || desktopQueued || RootFrame.Content is not OverlayShellPage page) return;
        if (!page.DesktopDockEnabled && desktopDock == null && !desktopSessionRegistered) return;
        desktopQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            desktopQueued = false;
            if (cleanupStarted) return;
            if ((desktopOrigin != null || desktopReturn != null || activeTransfer != null) && page.DesktopDockEnabled &&
                !desktopPaused && !desktopSuspended && !desktopLocked) return;
            try { RefreshDesktopDock(page); }
            catch (Exception e)
            {
                RetireDesktopPeer();
                page.DesktopDockStatus = "Unavailable";
                Diagnostics.FrontendFailureLog.Current.Write("desktop-dock", e);
            }
        })) desktopQueued = false;
    }

    private void RefreshDesktopDock(OverlayShellPage page, bool returning = false)
    {
        var enteredDisplay = desktopDock?.TravelRequested == true;
        var approach = pendingDockApproach;
        pendingDockApproach = waitingDockDisplay = null;
        RetireDesktopPeer();
        if (!page.DesktopDockEnabled)
        {
            desktopPaused = false;
            page.DesktopDockStatus = null;
            RetireDesktopSession();
            return;
        }
        if (desktopPaused || desktopLocked || desktopSuspended || !page.DesktopDockAvailable)
        {
            page.DesktopDockStatus = desktopPaused ? "Paused" : "Waiting";
            return;
        }
        if (!desktopSessionRegistered)
        {
            desktopSessionWindow = WinRT.Interop.WindowNative.GetWindowHandle(this);
            desktopSessionRegistered = WTSRegisterSessionNotification(desktopSessionWindow, 0) != 0;
            if (!desktopSessionRegistered) { page.DesktopDockStatus = "Session unavailable"; return; }
        }
        var display = DisplayArea.Primary;
        if (returning)
        {
            var origin = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
            if (origin == null || page.DesktopPrimaryOnly && origin.DisplayId != display.DisplayId) return;
            display = origin;
        }
        else if (!page.DesktopPrimaryOnly && DesktopDockEdge.GetCursorPos(out var pointer) != 0)
        {
            // Some WinRT builds omit the IEnumerable projection on this vector.
            var displays = DisplayArea.FindAll();
            for (var index = 0; index < displays.Count; index++)
            {
                var candidate = displays[index];
                var r = candidate.OuterBounds;
                if (!new DesktopDockLayout.Screen(r.X, r.Y, r.Width, r.Height).Contains(pointer.X, pointer.Y)) continue;
                display = candidate;
                break;
            }
        }
        var work = display.WorkArea;
        page.DesktopDockWorkArea = new(work.X, work.Y, work.Width, work.Height);
        var bounds = display.OuterBounds;
        var top = page.Appearance.RailAtTop;
        if (page.HasDisplayLayouts && !returning && !AppWindow.IsVisible && !overlayRequestedVisible)
        {
            var id = display.DisplayId.Value;
            // A fast move can reach the destination edge before its display
            // identity is available. Retiring the previous peer must not lose
            // that approach. Never arm a parked pointer after startup or resume.
            enteredDisplay |= !page.DesktopPrimaryOnly && approach == id;
            var key = DisplayKey(display);
            if (key is null)
            {
                waitingDockDisplay = id;
                if (enteredDisplay) pendingDockApproach = id;
                return;
            }
            top = page.DockEdgeForDisplay(key);
        }
        if (!returning && (AppWindow.IsVisible || overlayRequestedVisible))
        {
            if (page.DesktopDockStatus is not "Shortcut in use" and not "Edge busy · Shortcut in use")
            {
                using var probe = new DesktopDockEdge(0, bounds, top);
                bool busy = !probe.Available(probe.UsableArea(work));
                page.DesktopDockStatus = busy ? page.DesktopShortcut ? "Keyboard only" : "Edge busy" : "On";
            }
            return;
        }

        var monitor = PinnedDisplayAreas.Read().FirstOrDefault(m =>
            m.WorkArea == new PinnedBounds(work.X, work.Y, work.Width, work.Height));
        if (monitor == null) { page.DesktopDockStatus = "Waiting for display"; return; }
        var (available, height, scale) = DesktopDockLayout.Available(monitor, page.Appearance.InterfaceScale);
        if (available < 100) { page.DesktopDockStatus = "Display too narrow"; return; }
        var strip = page.CreateDesktopStrip(available, item => OpenDesktopTile(page, item),
            availableHeight: height, top: top);
        if (page.DesktopSettings is { } settings)
            strip.Customize = () => OpenDesktopTile(page, settings, customize: true);
        desktopDock = new(display, scale, top, page.SystemAnimationsEnabled && page.Appearance.Motion != PlatformSettings.MotionPreference.Reduced,
            () => AppWindow.IsVisible || overlayRequestedVisible || cleanupStarted, strip, page.DesktopShortcut, page.Appearance.InterfaceScale, !page.DesktopPrimaryOnly);
        if (page.HasDesktopExclusions)
            desktopDock.Excluded = window =>
            {
                var target = mappingWindows.CaptureForegroundTarget();
                return target != null && (nint)(nuint)target.Handle == window &&
                    mappingWindows.ResolveControllerApplication(target) is { } app && page.ExcludesDesktopApplication(app.Key);
            };
        desktopDock.Invalidated += QueueDesktopDock;
        if (!returning)
        {
            desktopDock.Start(enteredDisplay: enteredDisplay);
            Diagnostics.StartupTiming.Mark("dock-started");
        }
        page.DesktopDockStatus = desktopDock.EdgeAvailable
            ? page.DesktopShortcut && !desktopDock.ShortcutAvailable ? "Shortcut in use" : "On"
            : desktopDock.ShortcutAvailable ? "Keyboard only" : page.DesktopShortcut ? "Edge busy · Shortcut in use" : "Edge busy";
    }

    private void OpenDesktopTile(OverlayShellPage page, BridgeWidgetDescriptor item, bool customize = false)
    {
        if (cleanupStarted || desktopDock is not { Visible: true } source || !page.CanOpenDesktopTile(item)) return;
        // Leave XAML's Click handler before retiring the island. A catalog
        // replacement or another opening in the meantime cancels this handoff.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (cleanupStarted || desktopDock != source || AppWindow.IsVisible || !page.CanOpenDesktopTile(item)) return;
            desktopOrigin = source;
            // A keyboard-opened dock or explicit popup can own foreground. Remember the external
            // window captured before that activation, never an arbitrary HWND.
            if (DesktopDockEdge.GetForegroundWindow() == source.Handle && source.ForegroundSource is { } prior &&
                mappingWindows.IsCurrent(prior) && !page.OwnsBrowserUiProcess(prior.ProcessId))
                foregroundReturnTarget = prior;
            source.YieldInput();
            OpenOverlayCore(item.Id, source.Handle, customize);
            if (!overlayRequestedVisible) desktopOrigin = null;
            if (!overlayRequestedVisible) QueueDesktopDock();
        });
    }

    private void RetireDesktopPeer()
    {
        if (desktopDock == null) return;
        if (desktopReturn == desktopDock) desktopReturn = null;
        desktopDock.Invalidated -= QueueDesktopDock;
        desktopDock.Dispose();
        desktopDock = null;
    }

    private void RetireDesktopSession()
    {
        EndDockTransfer();
        RetireDesktopPeer();
        if (desktopSessionRegistered) WTSUnRegisterSessionNotification(desktopSessionWindow);
        desktopSessionRegistered = false;
    }

    [LibraryImport("wtsapi32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int WTSRegisterSessionNotification(nint hwnd, uint flags);
    [LibraryImport("wtsapi32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int WTSUnRegisterSessionNotification(nint hwnd);
}
