using System.Diagnostics;
using System.Globalization;

internal static partial class Program
{
    private static async Task MeasurementsAsync()
    {
        Console.WriteLine("sample,wallMs,cpuMs,allocatedBytes,privateBytes,workingSetBytes,managedBytes,handles,probeProcesses");
        // Same process and hidden forms. Keep observer polling out of timed intervals.
        foreach (var count in new[] { 1, 2 })
        foreach (var publish in new[] { false, true })
        {
            var label = $"{count}-{(publish ? "on" : "off")}";
            try
            {
                using var first = new SyntheticPlayer(publish, true);
                using var second = count == 2 ? new SyntheticPlayer(publish, false) : null;
                await WaitCountAsync(publish ? count : 0, label);
                Collect();
                var start = Sample.Begin();
                for (var i = 0; i < 24; i++)
                {
                    var playing = i % 2 == 0;
                    first.Advance(playing);
                    second?.Advance(!playing);
                    await Task.Delay(60);
                }
                Sample.Take().Write(label + "-changes", start);
                if (publish)
                {
                    await VerifyAsync(first, count);
                    if (second != null) await VerifyAsync(second, count);
                }
                var idle = Sample.Begin();
                await Task.Delay(1500);
                Sample.Take().Write(label + "-idle", idle);
                Check(first.Callbacks == 0 && second?.Callbacks is null or 0, "Unexpected external callback");
            }
            finally { await WaitCountAsync(0, label + "-close"); }
        }

        var retired = new List<WeakReference>();
        Collect();
        var previous = Sample.Take();
        previous.Write("start", previous);
        for (var i = 1; i <= 30; i++)
        {
            await CycleAsync(retired, i);
            if (i % 5 == 0)
            {
                Collect();
                var now = Sample.Take();
                now.Write($"closed-{i}", previous);
                previous = now;
            }
        }
        await Task.Delay(1000);
        Collect();
        Sample.Take().Write("closed-idle", previous);
        var live = retired.Count(reference => reference.IsAlive);
        Console.WriteLine($"retired={retired.Count} retained={live}");
        Check(live == 0, "Synthetic player survived cleanup");
        Check(Own("after").Length == 0, "Left a synthetic session");
    }

    private static async Task CycleAsync(List<WeakReference> retired, int cycle)
    {
        try
        {
            using var player = new SyntheticPlayer(true, true, artwork: true);
            retired.Add(new WeakReference(player));
            await VerifyAsync(player, 1);
            player.Advance(false);
            await VerifyAsync(player, 1);
            Check(player.Callbacks == 0, "Unexpected callback during open/close");
        }
        finally { await WaitCountAsync(0, $"closed cycle {cycle}"); }
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private readonly record struct Sample(long Time, TimeSpan Cpu, long Allocated, long PrivateBytes,
        long WorkingSet, long Managed, int Handles, int Processes)
    {
        internal static Sample Take()
        {
            using var self = Process.GetCurrentProcess();
            var end = Begin();
            var instances = Process.GetProcessesByName(self.ProcessName);
            foreach (var process in instances) process.Dispose();
            return new(end.Time, end.Cpu, end.Allocated,
                self.PrivateMemorySize64, self.WorkingSet64, GC.GetTotalMemory(false), self.HandleCount, instances.Length);
        }

        internal static Sample Begin()
        {
            using var self = Process.GetCurrentProcess();
            return new(Stopwatch.GetTimestamp(), self.TotalProcessorTime, GC.GetTotalAllocatedBytes(precise: true),
                0, 0, 0, 0, 0);
        }

        internal void Write(string label, Sample before)
        {
            double wall = Stopwatch.GetElapsedTime(before.Time, Time).TotalMilliseconds;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label},{wall:F1},{(Cpu - before.Cpu).TotalMilliseconds:F2},{Allocated - before.Allocated},{PrivateBytes},{WorkingSet},{Managed},{Handles},{Processes}"));
        }
    }
}
