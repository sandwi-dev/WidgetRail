using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// The shell arbitrates ownership. The dock never reserves work area,
// changes the taskbar, or creates an invisible mouse target along the edge.
internal sealed partial class DesktopDockEdge(nint handle, RectInt32 screen, bool top) : IDisposable
{
    private const uint GetAutoHideBarEx = 11;
    // A passive widget surface must never occupy Explorer's exclusive
    // auto-hide registration, including when Explorer enables it later.
    internal bool Available(RectInt32 work) =>
        (top ? work.Y == screen.Y : work.Y + work.Height == screen.Y + screen.Height) && Owner == 0;
#if ENABLE_WIDGET_VALIDATION
    // Only the independent competing test window may take an edge.
    private const uint SetAutoHideBarEx = 12;
    private bool registered;
#endif
    internal nint Owner => Message(GetAutoHideBarEx);
#if ENABLE_WIDGET_VALIDATION
    internal bool OwnsEdge => registered && Owner == handle;
    internal bool TryRegister(RectInt32 work)
    {
        if (registered) return OwnsEdge;
        if (!Available(work) || Message(SetAutoHideBarEx, 1) == 0) return false;
        registered = true;
        return OwnsEdge;
    }

#endif
    public void Dispose()
    {
#if ENABLE_WIDGET_VALIDATION
        if (OwnsEdge) Message(SetAutoHideBarEx, 0);
        registered = false;
#endif
    }

    private nint Message(uint operation, nint enable = 0)
    {
        var data = new AppBar { Size = (uint)Marshal.SizeOf<AppBar>(), Window = handle,
            Edge = top ? 1u : 3u, Bounds = new(screen.X, screen.Y, screen.X + screen.Width, screen.Y + screen.Height),
            Enable = enable };
        return SHAppBarMessage(operation, ref data);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBar
    {
        internal uint Size;
        internal nint Window;
        internal uint Callback, Edge;
        internal Rect Bounds;
        internal nint Enable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Rect(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Point(int X, int Y);

    internal static bool MouseDown => GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 ||
        GetAsyncKeyState(4) < 0 || GetAsyncKeyState(5) < 0 || GetAsyncKeyState(6) < 0;

    internal static bool AllowsReveal(nint foreground, RectInt32 screen)
    {
        if (foreground == 0 || MouseDown || GetClipCursor(out var clip) == 0 ||
            clip.Left > screen.X || clip.Top > screen.Y ||
            clip.Right < screen.X + screen.Width || clip.Bottom < screen.Y + screen.Height) return false;
        var threadInfo = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (GetGUIThreadInfo(0, ref threadInfo) == 0 || threadInfo.Capture != 0 || (threadInfo.Flags & 0x1E) != 0) return false;
        if (SHQueryUserNotificationState(out var state) != 0 || state is 1 or 2 or 3 or 4 or 7) return false;
        return AllowsWindow(foreground, screen);
    }

    // The future foreground can be checked while WidgetRail still owns input.
    // Never use the overlay's own fullscreen rectangle or transient mouse state
    // to decide which closing animation should run.
    internal static bool AllowsWindow(nint foreground, RectInt32 screen)
    {
        if (foreground == GetShellWindow() || IsZoomed(foreground) != 0) return true;
        return GetWindowRect(foreground, out var rect) != 0 &&
            (rect.Left > screen.X || rect.Top > screen.Y ||
             rect.Right < screen.X + screen.Width || rect.Bottom < screen.Y + screen.Height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        internal uint Size, Flags;
        internal nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        internal Rect CaretRect;
    }

    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetGUIThreadInfo(uint id, ref GuiThreadInfo info);
    [LibraryImport("shell32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SHAppBarMessage(uint operation, ref AppBar data);
    [LibraryImport("shell32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SHQueryUserNotificationState(out int state);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetClipCursor(out Rect area);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial short GetAsyncKeyState(int key);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetShellWindow();
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsZoomed(nint hwnd);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetWindowRect(nint hwnd, out Rect rect);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial int GetCursorPos(out Point point);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial nint WindowFromPoint(Point point);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial nint GetAncestor(nint hwnd, uint flags);
}
