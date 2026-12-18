using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace WidgetRail.OverlayFrontend.WinUI.Input;

// Windows gaming full screen experience (Xbox mode), independent of whether a
// particular game is fullscreen. The callback only queues work on the UI thread.
internal sealed unsafe partial class XboxModeMonitor : IDisposable
{
    private const string Contract = "api-ms-win-gaming-experience-l1-1-0";
    private const string Library = Contract + ".dll";
    // Never pass a managed address to Windows. Late callbacks after shutdown
    // cannot resolve a retired subscription or a new window under the old ID.
    private static readonly ConcurrentDictionary<nint, Action> Callbacks = new();
    private static long nextId;
    private readonly nint id = (nint)Interlocked.Increment(ref nextId);
    private nint registration;

    private XboxModeMonitor() { }

    internal static XboxModeMonitor? Subscribe(Action changed, Action<string> diagnostic)
    {
        var monitor = new XboxModeMonitor();
        try
        {
            if (IsApiSetImplemented(Contract) == 0 || IsGamingFullScreenExperienceSupported() == 0)
                return null;
            Callbacks[monitor.id] = changed;
            var hr = RegisterGamingFullScreenExperienceChangeNotification(&Notify, monitor.id, out var handle);
            if (hr >= 0 && handle != 0)
            {
                monitor.registration = handle;
                return monitor;
            }
            diagnostic($"Xbox mode notification unavailable (0x{hr:X8})");
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            diagnostic($"Xbox mode API unavailable ({error.GetType().Name})");
        }
        Callbacks.TryRemove(monitor.id, out _);
        return null;
    }

    internal bool Active => IsGamingFullScreenExperienceActive() != 0;

    [UnmanagedCallersOnly]
    private static void Notify(nint context)
    {
        try { if (Callbacks.TryGetValue(context, out var changed)) changed(); }
        catch (Exception) { /* No managed exception may escape a Windows callback. */ }
    }

    public void Dispose()
    {
        if (Callbacks.TryRemove(id, out _) && registration != 0)
            UnregisterGamingFullScreenExperienceChangeNotification(registration);
    }

    [LibraryImport("api-ms-win-core-apiquery-l2-1-0.dll", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsApiSetImplemented(string contract);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsGamingFullScreenExperienceSupported();

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int IsGamingFullScreenExperienceActive();

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int RegisterGamingFullScreenExperienceChangeNotification(
        delegate* unmanaged<nint, void> callback, nint context, out nint registration);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void UnregisterGamingFullScreenExperienceChangeNotification(nint registration);
}
