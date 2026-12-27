using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.PlatformSettings;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.WindowsDisplayProvider;
using Windows.Graphics;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    private bool placementQueued;
    private bool resolvingDisplay;
    private bool displayDirty;
    private bool applyingPlacement;
    private nint placementWindow;
    private ulong? placementDisplay;
    private XamlRoot? observedXamlRoot;
    private bool chooserHidePending;
    private long chooserHideVersion;

    private async Task OfferControllerSwitchAsync(OverlayShellPage page, uint ticket)
    {
        if (cleanupStarted || input is not { } pump) return;
        uint Request(ControllerSwitchOperation action) => pump.ControllerSwitch(ticket, action);
        var family = Request(ControllerSwitchOperation.Family);
        if (family == 0) return;
        try
        {
            if (!overlayRequestedVisible || !pump.IsForeground) ShowOverlay();
            if (!overlayRequestedVisible) return;
            await page.ConfirmControllerSwitchAsync(family == 2, Request);
        }
        catch (Exception error)
        {
            Diagnostics.FrontendFailureLog.Current.Write("controller-switch", error);
        }
        finally { Request(ControllerSwitchOperation.Cancel); }
    }

    private void ToggleOverlay()
    {
        if (chooserHidePending) { ShowOverlay(); return; }
        if (overlayRequestedVisible && AppWindow.IsVisible &&
            ((input?.IsForeground ?? (RootFrame.Content as OverlayShellPage)?.HasForeground) == true || nativeBrowserDialog?.HasForeground == true)) { HideOverlay(); return; }
        ShowOverlay();
    }

    internal void ShowOverlay() => OpenOverlayCore(null, 0);

    private void OpenOverlayCore(string? desktopWidget, nint source, bool customizeDesktop = false)
    {
        if (cleanupStarted) return;
        if (desktopReturn != null) RetireDesktopPeer();
        EndDockTransfer();
        CloseGameKeyboard();
        CancelTaskHandoff();
        if (input?.PrepareShow() == false) return;
        RememberForegroundReturn();
        chooserHidePending = false; ++chooserHideVersion;
        var entering = !overlayRequestedVisible;
        overlayRequestedVisible = true;
        pendingDockApproach = null;
        if (entering)
        {
            ++overlayVisibilityVersion;
            EnsureOverlayMotion();
            overlayOpenPending = true;
        }
        ShellRoot.IsHitTestVisible = true;
        if (RootFrame.Content is Shell.OverlayShellPage page)
        {
            placementWindow = source != 0 ? source : input?.PlacementWindow ?? WinRT.Interop.WindowNative.GetWindowHandle(this);
            // A dock click supplies its own HWND. Other openings follow the
            // foreground target, including Windows' normal desktop fallback.
            var display = OverlayDisplayArea.Resolve(Win32Interop.GetWindowIdFromWindow(placementWindow), AppWindow.Id);
            if (display is not null)
                page.PrepareOpeningDisplay(page.HasDisplayPreferences ? DisplayKey(display) : null);
            ResolveOverlayPlacement(page, display);
            // The source may retire as soon as the dock hands off to the rail.
            placementWindow = WinRT.Interop.WindowNative.GetWindowHandle(this);
            QueueDisplayRefresh();
            BeginForegroundBackground();
            page.PrepareDesktopEntrance(desktopOrigin != null && overlayMotion != null);
            // Reopening can activate a retained surface before StartInput. Send
            // the captured target now, without admitting any controller input early.
            SetMappingVisibility(page, true);
            page.SetVisible(true, desktopWidget: desktopWidget, customizeDesktop: customizeDesktop);
        }
        AppWindow.Show();
        Diagnostics.StartupTiming.Mark("window-shown");
        nativeBrowserDialog?.SetHostVisibility(true);
        Activate();
        if (desktopOrigin is { Visible: true } outgoing)
            OverlayWindowFrame.EnsureAbove(outgoing.Handle, WinRT.Interop.WindowNative.GetWindowHandle(this));
        input?.AcquireForeground();
        if (entering && Input.PlatformInputPump.IsForegroundProcess())
        {
            try { mouseSession?.Begin(); }
            catch (Exception error)
            {
                mouseSession?.End();
                Diagnostics.FrontendFailureLog.Current.Write("overlay-mouse", error);
            }
        }
        StartInput();
        QueueOverlayOpen();
    }

    private void HideOverlay()
    {
        if (cleanupStarted || !overlayRequestedVisible) return;
        if (DeferHideForChooser(immediate: false)) return;
        mouseSession?.End();
        nativeBrowserDialog?.SetHostVisibility(false);
        if (overlayOpenPending && overlayMotion?.Playback is not { IsCompleted: false })
        { HideOverlayImmediately(); return; }
        overlayRequestedVisible = false;
        overlayOpenPending = false;
        var version = ++overlayVisibilityVersion;
        ShellRoot.IsHitTestVisible = false;
        // Logical visibility and input retire now; native pixels survive only
        // until this short exit completes. No widget action waits on animation.
        (RootFrame.Content as Shell.OverlayShellPage)?.SetVisible(false, retainExitPresentation: true);
        input?.SetVisible(false);
        _ = PlayOverlayVisibilityAsync(version, opening: false);
    }

    private bool DeferHideForChooser(bool immediate)
    {
        if (cleanupStarted || nativeBrowserDialog is not { Active: true } chooser) return false;
        if (chooserHidePending) return true;
        chooserHidePending = true;
        var version = ++chooserHideVersion;
        _ = CompleteAsync();
        return true;
        async Task CompleteAsync()
        {
            await chooser.CloseBeforeHideAsync();
            if (cleanupStarted || !chooserHidePending || version != chooserHideVersion) return;
            chooserHidePending = false;
            if (immediate) HideOverlayImmediately(); else HideOverlay();
        }
    }

    private void DismissForExternalForeground(nint observed)
    {
        // Recheck at the consumer: an obsolete observation must never hide a
        // newly reopened overlay, or a transfer to one of our own pinned HWNDs.
        if (cleanupStarted || !AppWindow.IsVisible || input?.IsCurrentExternalForeground(observed) != true) return;
        input.TraceInput("Hiding overlay after confirmed external foreground change");
        HideOverlayImmediately();
    }

    private void ApplyOverlayPlacement(AppearanceSettings appearance) => QueueOverlayPlacement();

    private void InitializeOverlaySizing(OverlayShellPage page)
    {
        placementWindow = input?.PlacementWindow ?? WinRT.Interop.WindowNative.GetWindowHandle(this);
        page.DisplayKey = DisplayKey;
        page.AppearanceLoaded += _ => WarmDisplayKeys(page);
        page.BridgeReady += QueueDisplayRefresh;
        page.SizingChanged += QueueOverlayPlacement;
        RootFrame.SizeChanged += (_, _) => QueueOverlayPlacement();
        page.Loaded += (_, _) =>
        {
            observedXamlRoot = ShellRoot.XamlRoot;
            if (observedXamlRoot is not null) observedXamlRoot.Changed += OverlayXamlRootChanged;
            QueueDisplayRefresh();
        };
        AppWindow.Changed += OverlayWindowChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OverlayDisplaySettingsChanged;
    }

    private void RetireOverlaySizing()
    {
        if (observedXamlRoot is not null) observedXamlRoot.Changed -= OverlayXamlRootChanged;
        AppWindow.Changed -= OverlayWindowChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OverlayDisplaySettingsChanged;
    }

    private void OverlayDisplaySettingsChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        ++displayTopology;
        pendingDockApproach = waitingDockDisplay = null;
        displayKeys.Clear();
        if (RootFrame.Content is OverlayShellPage page) WarmDisplayKeys(page);
        QueueDisplayRefresh();
        QueueDesktopDock();
    });
    private void OverlayXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => QueueOverlayPlacement();
    private void OverlayWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (applyingPlacement || cleanupStarted || RootFrame.Content is not OverlayShellPage || !args.DidPositionChange) return;
        var display = OverlayDisplayArea.Resolve(AppWindow.Id, AppWindow.Id);
        if (display is null) return;
        var current = display.DisplayId.Value;
        if (current == placementDisplay) return;
        placementWindow = WinRT.Interop.WindowNative.GetWindowHandle(this);
        QueueDisplayRefresh();
    }

    // Shared by overlays, dock peers and banners. A cache miss never runs
    // display hardware queries on the UI thread or changes Settings' target.
    private readonly Dictionary<ulong, string?> displayKeys = new();
    private int displayTopology;

    private void WarmDisplayKeys(OverlayShellPage page)
    {
        if (cleanupStarted || !page.HasDisplayPreferences || displayKeys.Count != 0) return;
        var displays = DisplayArea.FindAll();
        for (var i = 0; i < displays.Count; ++i) DisplayKey(displays[i]);
    }

    private string? DisplayKey(DisplayArea display)
    {
        var id = display.DisplayId.Value;
        if (displayKeys.TryGetValue(id, out var key)) return key;
        displayKeys[id] = null;
        _ = ResolveDisplayKeyAsync(id, Win32Interop.GetMonitorFromDisplayId(display.DisplayId), displayTopology);
        return null;
    }

    private async Task ResolveDisplayKeyAsync(ulong id, nint monitor, int generation)
    {
        string? key;
        try { key = await Task.Run(() => DisplayScaleIdentity.Resolve(WindowDisplayContext.ReadMonitor(monitor).DevicePaths)); }
        catch (Exception e)
        {
            Diagnostics.FrontendFailureLog.Current.Write("display-identity", e);
            key = null;
        }
        if (cleanupStarted || generation != displayTopology) return;
        displayKeys[id] = key ?? string.Empty;
        if (waitingDockDisplay == id) QueueDesktopDock();
    }

    private void QueueDisplayRefresh()
    {
        if (cleanupStarted) return;
        displayDirty = true;
        if (resolvingDisplay) return;
        _ = RefreshDisplayAsync();
    }

    private async Task RefreshDisplayAsync()
    {
        resolvingDisplay = true;
        try
        {
            while (displayDirty && !cleanupStarted && RootFrame.Content is OverlayShellPage page)
            {
                displayDirty = false;
                var target = placementWindow;
                var context = await Task.Run(() => WindowDisplayContext.Read(target));
                if (cleanupStarted) return;
                // One HWND can cross multiple monitors while the adapter lookup runs.
                if (displayDirty || target != placementWindow) { displayDirty = true; continue; }
                await page.SetDisplayAsync(context);
                QueueOverlayPlacement();
            }
        }
        catch (Exception error) { (RootFrame.Content as OverlayShellPage)?.ReportFailure(error); }
        finally { resolvingDisplay = false; }
    }

    private void QueueOverlayPlacement()
    {
        if (placementQueued || cleanupStarted) return;
        placementQueued = true;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            placementQueued = false;
            if (cleanupStarted || RootFrame.Content is not OverlayShellPage page) return;
            try { ResolveOverlayPlacement(page); }
            catch (Exception error) { page.ReportFailure(error); }
        })) placementQueued = false;
    }

    private void ResolveOverlayPlacement(OverlayShellPage page, DisplayArea? destination = null)
    {
        var appearance = page.Appearance;
        var target = placementWindow != 0 ? placementWindow : WinRT.Interop.WindowNative.GetWindowHandle(this);
        var display = destination ?? OverlayDisplayArea.Resolve(Win32Interop.GetWindowIdFromWindow(target), AppWindow.Id);
        // Preserve the last valid placement if Windows is between display
        // configurations. Display/XamlRoot notifications will request it again.
        if (display is null) return;
        var work = display.WorkArea;
        // The work-area shell stays stationary across widget sizes. Native Grid
        // owns its chrome and the content surface resolves within the space above it.
        ScaleRoot.InterfaceScale = appearance.InterfaceScale;
        placementDisplay = display.DisplayId.Value;
        if (OverlayDisplayArea.Matches(AppWindow, work))
        {
            // The remembered foreground HWND chooses only the monitor. Its DPI
            // awareness must not decide our layout scale. Wait for our own XAML
            // viewport, including its native DPI transition on monitor changes.
            if (ScaleRoot.ActualWidth > 0 && ScaleRoot.ActualHeight > 0)
                page.ConfigureProductionViewport(new(ScaleRoot.ActualWidth / appearance.InterfaceScale,
                    ScaleRoot.ActualHeight / appearance.InterfaceScale));
            return;
        }
        applyingPlacement = true;
        try { OverlayDisplayArea.Place(AppWindow, work); }
        finally { applyingPlacement = false; }
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetDpiForWindow(nint window);
}
