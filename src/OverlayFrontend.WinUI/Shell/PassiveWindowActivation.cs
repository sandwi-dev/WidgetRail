using System.Runtime.InteropServices;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// WinUI can request activation before XAML pointer dispatch, without sending
// WM_MOUSEACTIVATE to the app window. Veto only passive windows on the
// owning UI thread. Other apps and interactive windows keep normal activation.
internal static partial class PassiveWindowActivation
{
    [ThreadStatic] private static HashSet<nint>? passive;
    [ThreadStatic] private static nint registration;

    internal static unsafe void Begin(nint window)
    {
        if (registration == 0)
            registration = SetWindowsHookExW(5 /* WH_CBT */, &Check, 0, GetCurrentThreadId());
        if (registration != 0) (passive ??= []).Add(window);
    }

    internal static void End(nint window)
    {
        if (passive == null || !passive.Remove(window) || passive.Count != 0) return;
        if (registration != 0 && UnhookWindowsHookEx(registration) != 0) registration = 0;
    }

    [UnmanagedCallersOnly]
    private static nint Check(int code, nuint target, nint data)
    {
        if (code == 5 /* HCBT_ACTIVATE */ && passive?.Contains((nint)target) == true) return 1;
        return CallNextHookEx(0, code, target, data);
    }

    [LibraryImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetCurrentThreadId();
    [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial nint SetWindowsHookExW(int type, delegate* unmanaged<int, nuint, nint, nint> callback,
        nint module, uint thread);
    [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int UnhookWindowsHookEx(nint hook);
    [LibraryImport("user32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint CallNextHookEx(nint hook, int code, nuint target, nint data);
}
