using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class WorkerMemory
{
    internal static object Sample(Process process)
    {
        process.Refresh();
        var counters = new Counters();
        if (!GetProcessMemoryInfo(process.Handle, ref counters, Marshal.SizeOf<Counters>()))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return new { privateWorkingSet = counters.PrivateWorkingSet.ToUInt64(),
            commit = process.PrivateMemorySize64, workingSet = process.WorkingSet64,
            peakWorkingSet = process.PeakWorkingSet64, handles = process.HandleCount, threads = process.Threads.Count };
    }

    // PROCESS_MEMORY_COUNTERS_EX2 on Windows x64. Private working set excludes
    // shared mapped pages. PrivateUsage is committed memory, not physical RAM.
    [StructLayout(LayoutKind.Sequential)]
    private struct Counters
    {
        public uint Size, Faults;
        public nuint PeakWs, Ws, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile,
            PrivateUsage, PrivateWorkingSet, SharedCommit;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetProcessMemoryInfo(nint process, ref Counters counters, int size);
}
