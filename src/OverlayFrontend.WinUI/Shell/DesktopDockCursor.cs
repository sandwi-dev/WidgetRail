using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

// Out-of-context events arrive on the installing UI thread. Never enter
// XAML from the WinEvent callback. Coalesce movement and read the current
// position on dispatch instead of replaying a queue of stale coordinates.
internal sealed partial class DesktopDockCursor(DispatcherQueue queue, Action changed) : IDisposable
{
    [ThreadStatic] private static DesktopDockCursor? current;
    private nint hook;
    private bool queued;
    private int epoch;
    private DispatcherQueueHandler? dispatch;
    internal bool Active => hook != 0;
#if ENABLE_WIDGET_VALIDATION
    internal int Signals { get; private set; }
#endif
    internal unsafe bool Start()
    {
        if (Active) return true;
        if (current != null) return false;
        const uint locationChange = 0x800B;
        hook = SetWinEventHook(locationChange, locationChange, 0,
            (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void>)&Notify, 0, 0, 0);
        if (!Active) return false;
        var version = epoch;
        dispatch = () =>
        {
            if (!Active || epoch != version) return;
            queued = false;
            changed();
        };
        current = this;
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Notify(nint handle, uint kind, nint hwnd, int objectId, int child, uint thread, uint time)
    {
        if (objectId != -9 || current is not { } owner || handle != owner.hook) return; // OBJID_CURSOR
        try { owner.Enqueue(); }
        catch (Exception) { owner.queued = false; } // No exceptions across the Windows callback.
    }

    private void Enqueue()
    {
#if ENABLE_WIDGET_VALIDATION
        Signals++;
#endif
        if (queued) return;
        queued = true;
        if (!queue.TryEnqueue(dispatch!)) queued = false;
    }

    public void Dispose()
    {
        if (!Active) return;
        current = null;
        dispatch = null;
        epoch++;
        queued = false;
        UnhookWinEvent(hook);
        hook = 0;
    }

    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SetWinEventHook(uint first, uint last, nint module, nint callback, uint process, uint thread, uint flags);
    [LibraryImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int UnhookWinEvent(nint hook);
}
