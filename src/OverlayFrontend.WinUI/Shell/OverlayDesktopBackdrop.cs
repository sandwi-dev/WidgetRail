using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

/// <summary>A nonactivating native WinUI scrim window behind the overlay, never an input owner.</summary>
internal sealed partial class OverlayDesktopBackdrop : IDisposable
{
    private Window? window;
    private SolidColorBrush? brush;
    private nint handle;
    private bool disposed;
    private RectInt32? requestedBounds;
    private bool placing;
    private bool queued;

    internal bool Matches(RectInt32 area) => window is not null && OverlayDisplayArea.Matches(window.AppWindow, area);

    // Windows can apply a suggested DPI resize during a cross-monitor move.
    // First move the hidden peer, then correct its size in destination pixels.
    private bool Place(RectInt32 area)
    {
        if (window is null || placing) return false;
        placing = true;
        try
        {
            var peer = window.AppWindow;
            if (!Matches(area))
            {
                if (peer.IsVisible) peer.Hide();
                OverlayDisplayArea.Place(peer, area);
            }
            return Matches(area);
        }
        finally { placing = false; }
    }

    private void BoundsChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (placing || queued || disposed || requestedBounds is not { } target ||
            !(args.DidSizeChange || args.DidPositionChange) || Matches(target)) return;
        queued = true;
        if (!window!.DispatcherQueue.TryEnqueue(() =>
        {
            queued = false;
            if (!disposed && requestedBounds is { } current && !Matches(current))
                BoundsInvalidated?.Invoke();
        })) queued = false;
    }
    internal event Action? BoundsInvalidated;
    private Grid? root;
    internal UIElement MotionLayer { get { EnsureWindow(); return root!; } }
    internal event Action? DismissRequested;
    internal bool IsVisible => window?.AppWindow.IsVisible == true;
    internal nint Handle => handle;
    internal Color PaintedColor => brush?.Color ?? default;

    internal void Apply(nint overlay, RectInt32 bounds, Color color, double opacity, bool visible)
    {
        if (disposed) return;
        if (placing) return;
        if (!visible || opacity <= 0) { requestedBounds = null; window?.AppWindow.Hide(); return; }
        requestedBounds = bounds;
        EnsureWindow();
        // Native host treats the backdrop as one opaque RGB brush with independent
        // window opacity. Authored brush alpha is not multiplied into that setting.
        color.A = (byte)Math.Clamp(Math.Round(Math.Clamp(opacity, 0, .8) * 255), 0, 255);
        if(brush!.Color!=color)brush.Color = color;
        var moved = !Matches(bounds);
        if (moved && !Place(bounds)) return;
        var showing=!IsVisible;
        if (showing)
        {
            window!.AppWindow.Show(activateWindow: false);
            if (!Matches(bounds))
            {
                if (!Place(bounds)) return;
                window.AppWindow.Show(activateWindow: false);
                // A platform that rejects both requested sizes must never expose
                // an oversized input surface or start a show/resize loop.
                if (!Matches(bounds))
                {
                    requestedBounds = null;
                    window.AppWindow.Hide();
                    return;
                }
            }
        }
        // Ordinary view publications must not refresh a native frame or pull the
        // scrim above pins already correctly placed between it and the overlay.
        if(moved||showing)OverlayWindowFrame.SuppressBorder(handle);
        try
        {
            // Relative order alone also accepts a non-topmost scrim below an
            // ordinary foreground app. Promote only after creation/demotion;
            // unchanged publications must not shuffle the overlay's peers.
            OverlayWindowFrame.KeepTopmost(handle);
            OverlayWindowFrame.EnsureBelow(handle,overlay);
        }
        catch(Win32Exception)
        {
            window!.AppWindow.Hide();
            throw;
        }
    }

    private void EnsureWindow()
    {
        if (window is not null) return;
        window = new Window { Title = "WidgetRail backdrop", SystemBackdrop = new TransparentWindowBackdrop(), ExtendsContentIntoTitleBar = true };
        handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        window.AppWindow.IsShownInSwitchers = false;
        var presenter = (OverlappedPresenter)window.AppWindow.Presenter;
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(false, false);
        OverlayWindowFrame.SuppressBorder(handle);
        const int extendedStyle = -20;
        var before = GetWindowLongPtrW(handle, extendedStyle);
        Marshal.SetLastPInvokeError(0);
        if (SetWindowLongPtrW(handle, extendedStyle, before | 0x08000000 | 0x00000080) == 0 && Marshal.GetLastPInvokeError() != 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        brush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        root = new Grid { Background = brush };
        AutomationProperties.SetAccessibilityView(root, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        root.PointerPressed += (_, args) => { args.Handled = true; DismissRequested?.Invoke(); };
        window.Content = root;
        window.AppWindow.Changed += BoundsChanged;
    }

    public void Dispose()
    {
        if (disposed) return; disposed = true;
        if (window != null) window.AppWindow.Changed -= BoundsChanged;
        window?.AppWindow.Hide(); window?.Close(); window = null; brush = null; handle = 0;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetWindowLongPtrW(nint window, int index);
    [LibraryImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SetWindowLongPtrW(nint window, int index, nint value);
}
