using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// The shell arbitrates ownership. The dock never reserves work area,
// changes the taskbar, or creates an invisible mouse target along the edge.
internal sealed partial class DesktopDockEdge(nint handle, RectInt32 screen, bool top) : IDisposable
{
    private const uint GetState = 4, GetTaskbarPos = 5, GetAutoHideBarEx = 11;

    // Observe only. Ordinary AppBars have already inset WorkArea. Only Explorer
    // may share an auto-hide edge, and only if we can place clear of its tray.
    private nint tray;
    internal RectInt32 UsableArea(RectInt32 work)
    {
        var monitor = new DesktopDockLayout.Screen(screen.X, screen.Y, screen.Width, screen.Height);
        var depth = 0;
        tray = 0;
        var data = new AppBar { Size = (uint)Marshal.SizeOf<AppBar>() };
        if ((SHAppBarMessage(GetState, ref data) & 1) != 0 || Owner != 0)
        {
            // ABM_GETTASKBARPOS describes the system tray even when hidden.
            // Only accept it on the screen to which the returned rectangle belongs.
            if (SHAppBarMessage(GetTaskbarPos, ref data) != 0 && data.Edge == (top ? 1u : 3u))
                depth = monitor.TaskbarDepth(data.Bounds.Screen, top);

            // Windows exposes no equivalent per-display taskbar rectangle. The
            // secondary Explorer tray is best effort. Check shell process and
            // monitor before using its thickness, especially at a stacked seam.
            var shell = GetShellWindow();
            if (shell != 0 && GetWindowThreadProcessId(shell, out uint pid) != 0)
            {
                var primary = FindWindowExW(0, 0, "Shell_TrayWnd", null);
                if (depth > 0 && primary != 0 && GetWindowThreadProcessId(primary, out var owner) != 0 && owner == pid)
                    tray = primary;
                if (depth == 0)
                {
                    nint candidate = 0;
                    while ((candidate = FindWindowExW(0, candidate, "Shell_SecondaryTrayWnd", null)) != 0)
                    {
                        if (GetWindowThreadProcessId(candidate, out var process) == 0 || process != pid ||
                            IsWindowVisible(candidate) == 0 || GetWindowRect(candidate, out var bar) == 0) continue;
                        depth = monitor.TaskbarDepth(bar.Screen, top);
                        if (depth == 0) continue;
                        tray = candidate;
                        break;
                    }
                }
            }
        }
#if ENABLE_WIDGET_VALIDATION
        // Simulate a visible AppBar without changing other applications' work areas.
        if (ReservedForTest > 0)
        {
            work.Height -= ReservedForTest;
            if (top) work.Y += ReservedForTest;
        }
#endif
        var area = monitor.WithClearance(new(work.X, work.Y, work.Width, work.Height), top, depth);
        return new(area.X, area.Y, area.Width, area.Height);
    }

    internal bool Available(RectInt32 work)
    {
        var owner = Owner;
        return work.Width > 0 && work.Height > 0 && (owner == 0 || owner == tray);
    }
#if ENABLE_WIDGET_VALIDATION
    internal static int ReservedForTest { get; set; }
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
        if (Owner != 0 || (top ? work.Y != screen.Y : work.Y + work.Height != screen.Y + screen.Height) ||
            Message(SetAutoHideBarEx, 1) == 0) return false;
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
    private readonly record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal DesktopDockLayout.Screen Screen => new(Left, Top, Right - Left, Bottom - Top);
    }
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
        return SHQueryUserNotificationState(out var state) == 0 && AllowsWindow(foreground, screen, state);
    }

    // The future foreground can be checked while WidgetRail still owns input.
    // Never use the overlay's own fullscreen rectangle or transient mouse state
    // to decide which closing animation should run.
    internal static bool AllowsWindow(nint foreground, RectInt32 screen,
        DesktopDockLayout.NotificationState notificationState = DesktopDockLayout.NotificationState.AcceptsNotifications)
    {
        var target = new DesktopDockLayout.Screen(screen.X, screen.Y, screen.Width, screen.Height);
        if (GetWindowRect(foreground, out var rect) == 0) return false;
        bool maximized = IsZoomed(foreground) != 0;
        if (!maximized && rect.Left < screen.X && rect.Top < screen.Y)
        {
            const int styleIndex = -16;
            maximized = target.MatchesMaximizedFrame(rect.Screen, (uint)GetWindowLongPtrW(foreground, styleIndex));
        }
        return target.AllowsDock(notificationState, rect.Screen, maximized, foreground == GetShellWindow());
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
    private static partial int SHQueryUserNotificationState(out DesktopDockLayout.NotificationState state);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetClipCursor(out Rect area);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial short GetAsyncKeyState(int key);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial nint GetShellWindow();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint FindWindowExW(nint parent, nint after, string windowClass, string? title);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsZoomed(nint hwnd);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetWindowLongPtrW(nint hwnd, int index);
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
