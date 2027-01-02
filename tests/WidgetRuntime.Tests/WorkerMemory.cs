using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

public static class WorkerMemory
{
    internal static object Sample(Process process)
    {
        process.Refresh();
        return new { privateWorkingSet = Read(process).PrivateWorkingSet.ToUInt64(),
            commit = process.PrivateMemorySize64, workingSet = process.WorkingSet64,
            peakWorkingSet = process.PeakWorkingSet64, handles = process.HandleCount, threads = process.Threads.Count };
    }

    // Also loaded by the PowerShell process-tree sampler.
    public static object SampleTreeMember(Process process)
    {
        var counters = Read(process);
        uint handles;
        if (!GetProcessHandleCount(process.Handle, out handles))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return new { privateWorkingSet = counters.PrivateWorkingSet.ToUInt64(),
            commit = counters.PrivateUsage.ToUInt64(), workingSet = counters.Ws.ToUInt64(), handles };
    }

    private static Counters Read(Process process)
    {
        var counters = new Counters();
        if (!GetProcessMemoryInfo(process.Handle, ref counters, Marshal.SizeOf(typeof(Counters))))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return counters;
    }

    // PROCESS_MEMORY_COUNTERS_EX2 on Windows x64. Private working set excludes
    // shared mapped pages. PrivateUsage is committed memory, not physical RAM.
    [StructLayout(LayoutKind.Sequential)]
    private struct Counters
    {
        public uint Size, Faults;
        public UIntPtr PeakWs, Ws, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile,
            PrivateUsage, PrivateWorkingSet, SharedCommit;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref Counters counters, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetProcessHandleCount(IntPtr process, out uint handles);
}
