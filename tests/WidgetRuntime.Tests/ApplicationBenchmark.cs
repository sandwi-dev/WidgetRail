using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetRuntime;

// Only run trusted local builds. No widget activation, broker access or user actions.
// Alternate order to avoid giving one runtime the advantage of always launching second.
[SupportedOSPlatform("windows")]
internal static class ApplicationBenchmark
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 5 || !int.TryParse(args[3], out var pairs) || pairs is < 1 or > 100)
            throw new ArgumentException("Expected managed executable, native executable, pair count and output file.");
        var managed = Path.GetFullPath(args[1]);
        var native = Path.GetFullPath(args[2]);
        if (!File.Exists(managed) || !File.Exists(native) || Path.GetFileName(managed) != Path.GetFileName(native))
            throw new ArgumentException("Supply two builds of the same executable.");

        await using var output = File.Open(args[4], FileMode.CreateNew, FileAccess.Write);
        for (var pair = 0; pair <= pairs; pair++)
        {
            // Pair zero primes host JIT and the file cache. Keep its results separate.
            foreach (var isNative in new[] { pair % 2 == 0, pair % 2 != 0 })
            {
                var result = await MeasureAsync(isNative ? native : managed, isNative, pair);
                await JsonSerializer.SerializeAsync(output, result);
                output.WriteByte((byte)'\n');
                await output.FlushAsync();
            }
        }
        return 0;
    }

    private static async Task<object> MeasureAsync(string executable, bool native, int pair)
    {
        await using var client = new WidgetProcessClient(new()
        {
            ExecutablePath = executable,
            WidgetInstanceId = "benchmark.application",
            IsolationPolicy = WidgetWorkerIsolationPolicy.FullTrustCommunity,
            MaximumRestartAttempts = 0
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var start = Stopwatch.GetTimestamp();
        var first = await client.GetSnapshotAsync(deadline.Token);
        var firstMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ViewSnapshotValidator.Validate(first).Count != 0 || client.AppliedJobAccounting is null)
            throw new InvalidOperationException("Invalid first presentation or missing worker job.");

        using var process = Process.GetProcessById(client.WorkerProcessId!.Value);
        var initial = WorkerMemory.Sample(process);
        var clr = process.Modules.Cast<ProcessModule>().SingleOrDefault(module =>
            string.Equals(module.ModuleName, "coreclr.dll", StringComparison.OrdinalIgnoreCase));
        if (native != (clr is null)) throw new InvalidOperationException("Unexpected worker runtime.");
        var runtime = clr == null ? "native" : Path.GetFileName(Path.GetDirectoryName(clr.FileName));
        var snapshotsMs = new double[10];
        for (int i = 0; i < snapshotsMs.Length; ++i)
        {
            start = Stopwatch.GetTimestamp();
            var next = await client.GetSnapshotAsync(deadline.Token);
            snapshotsMs[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (ViewSnapshotValidator.Validate(next).Count != 0)
                throw new InvalidOperationException("Invalid follow-up presentation.");
        }
        await Task.Delay(500, deadline.Token);
        var settled = WorkerMemory.Sample(process);
        start = Stopwatch.GetTimestamp();
        await client.StopAsync();
        var stopMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (!process.WaitForExit(3000) || process.ExitCode != 0 || client.Starts != 1)
            throw new InvalidOperationException("Unexpected exit or restart.");
        return new { pair, native, runtime, firstMs, initial, snapshotsMs, settled, stopMs };
    }
}
