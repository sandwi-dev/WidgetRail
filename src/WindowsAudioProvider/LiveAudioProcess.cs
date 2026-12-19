using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WidgetRail.WindowsAudioProvider;

/// <summary>Resolve one process lifetime without enumerating the desktop or reading command lines.</summary>
internal readonly partial record struct LiveAudioProcess(uint Id, uint ParentId, ulong Created, string Image)
{
    internal static unsafe LiveAudioProcess? Read(uint id)
    {
        if (id is 0 or > int.MaxValue) return null;
        using var process = OpenProcess(0x1000 | 0x100000 /* query limited information, synchronize */, 0, id);
        if (process.IsInvalid || GetProcessTimes(process, out var created, out _, out _, out _) == 0)
            return null;

        ProcessBasicInformation info;
        const int processBasicInformation = 0;
        var size = (uint)sizeof(ProcessBasicInformation);
        try
        {
            if (NtQueryInformationProcess(process, processBasicInformation, out info, size, out var bytes) != 0 ||
                bytes != size || info.ProcessId != id || info.ParentId > int.MaxValue) return null;
        }
        catch (EntryPointNotFoundException) { return null; }
        catch (DllNotFoundException) { return null; }

        char* image = stackalloc char[2048];
        uint length = 2048;
        if (QueryFullProcessImageNameW(process, 0, image, ref length) == 0 || length is 0 or > 2048 ||
            WaitForSingleObject(process, 0) != 258 /* WAIT_TIMEOUT */) return null;
        return new(id, (uint)info.ParentId, created, new string(image, 0, (int)length));
    }

    // PROCESS_BASIC_INFORMATION uses six pointer-sized slots. Reject a different layout above.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public nint Reserved1, Peb, Reserved2, Reserved3;
        public nuint ProcessId, ParentId;
    }

    [LibraryImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int NtQueryInformationProcess(SafeProcessHandle process, int informationClass,
        out ProcessBasicInformation information, uint size, out uint returned);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeProcessHandle OpenProcess(uint access, int inherit, uint processId);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetProcessTimes(SafeProcessHandle process, out ulong created, out ulong exited,
        out ulong kernel, out ulong user);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        char* image, ref uint length);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
}
