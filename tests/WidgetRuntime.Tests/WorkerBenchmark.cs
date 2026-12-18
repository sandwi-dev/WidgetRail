using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading.Channels;
using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;

// Fixed synthetic content. Each action changes one text node, with regular
// checkpoints so we measure both IPC paths without a live account or hardware.
public sealed class WorkerBenchmarkWidget : Widget
{
    private string session = "";
    internal const int Warmup = 10;
    private int revision;
    private long allocated;
    private TimeSpan pauses;
    private int[]? collections;
    private string? report;
    private byte[]? transient;

    protected override async ValueTask OnCreatedAsync(CancellationToken widgetLifetime)
    {
        var sessions = await HostServices.Audio.GetSessionsAsync(widgetLifetime);
        session = sessions.Single().DisplayName;
    }

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        if (action.ActionId == "metrics" && collections != null)
        {
            var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            var pauseMs = (GC.GetTotalPauseDuration() - pauses).TotalMilliseconds;
            report = FormattableString.Invariant($"{bytes},{pauseMs},{GC.CollectionCount(0)-collections[0]},{GC.CollectionCount(1)-collections[1]},{GC.CollectionCount(2)-collections[2]},{GC.GetGCMemoryInfo().HeapSizeBytes}");
        }
        else if (action.ActionId == "advance")
        {
            // Optional bounded churn models replacement of decoded artwork.
            // Touch every page, retaining only one buffer between checkpoints.
            if (action.RequestedValue is { } mib)
            {
                if (mib is < 1 or > 8 || mib != Math.Truncate(mib))
                    throw new ArgumentOutOfRangeException(nameof(action));
                transient = new byte[(int)mib * 1024 * 1024];
                for (var i = 0; i < transient.Length; i += Environment.SystemPageSize)
                    transient[i] = 1;
            }
            if (Interlocked.Increment(ref revision) == Warmup + 1)
            {
                collections = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
                pauses = GC.GetTotalPauseDuration();
                allocated = GC.GetTotalAllocatedBytes(precise: true);
            }
        }
        else throw new InvalidOperationException("Unexpected benchmark action.");
        Invalidate();
        return ValueTask.CompletedTask;
    }

    public override WidgetView Render() => report is null
        ? View(session, Volatile.Read(ref revision)) : new(UI.Text(report, "metrics.result"));

    internal static WidgetView View(string label, int step) => new(UI.Stack("page",
        UI.Button("Advance", "advance", "advance"),
        UI.Button("Metrics", "metrics", "metrics"),
        UI.Text(label, "session"),
        UI.Text(step.ToString(CultureInfo.InvariantCulture), "value"),
        UI.Stack("rows", Enumerable.Range(0, 32).Select(i =>
            UI.Row($"row.{i}", UI.Text($"Channel {i}", $"title.{i}"), UI.Text($"{i}%", $"meter.{i}"))).ToArray())),
        InitialFocusId: "advance");
}

[SupportedOSPlatform("windows")]
internal static class WorkerBenchmark
{
    private const string Instance = "benchmark.test";
    private const string SessionName = "Simulated session";
    private const string Generation = "0123456789abcdef0123456789abcdef";

    internal static async Task<int> RunAsync(string[] args)
    {
        var warmHost = args is [_, _, _, _, _, _, "--warm-host"];
        if (warmHost) args = args[..^1];
        var transientMiB = 0;
        if (args.Length is not (5 or 6) ||
            (args.Length == 6 && (!int.TryParse(args[5], out transientMiB) || transientMiB is < 0 or > 8)) || !int.TryParse(args[2], out var count) || count is < 10 or > 100_000 ||
            !int.TryParse(args[3], out var idleMs) || idleMs is < 0 or > 3600000)
            throw new ArgumentException("Expected worker directory, action count, idle milliseconds, results path and optional transient MiB (0-8).");
        var root = Path.GetFullPath(args[1]);
        // Each pass creates and disposes an independent worker, job, broker,
        // consent store and pipe. Only the calling host stays warm.
        if (warmHost)
            await MeasureAsync(root, 10, 0, args[4] + ".cold.json", 0);
        await MeasureAsync(root, count, idleMs, args[4], transientMiB);
        return 0;
    }

    private static async Task MeasureAsync(string root, int count, int idleMs, string resultPath, int transientMiB)
    {
        var host = Path.Combine(root, "WidgetWorkerHost.exe");
        var fixture = Path.Combine(root, "WidgetRuntime.Tests.dll");
        if (!File.Exists(host) || !File.Exists(fixture)) throw new InvalidOperationException("Worker fixture missing.");
        using var temporary = new TemporaryDirectory();
        var identity = new BrokerWidgetIdentity("dev.benchmark.worker", "dev.benchmark", Instance);
        var consent = new ConsentStore(temporary.Path);
        await consent.SetDecisionAsync(identity, PlatformCapabilities.AudioSessionsReadV1, ConsentDecision.Grant);
        var backend = new SimulatedPlatformBrokerBackend();
        backend.SetAudioSessions([new("bench", SessionName, 0.5, false, true)]);
        await using var client = new WidgetProcessClient(new()
        {
            ExecutablePath = host,
            Arguments = ["--package-root", root, "--widget-assembly", fixture, "--widget-type", nameof(WorkerBenchmarkWidget)],
            WidgetInstanceId = Instance,
            IsolationPolicy = WidgetWorkerIsolationPolicy.RequireAppContainer,
            IsolationKey = "community-v1\ndev.benchmark\ndev.benchmark.worker",
            MaximumRestartAttempts = 0,
            CompanionSessionFactory = context => new IsolatedBrokerCompanion(identity, consent, backend, context)
        });
        var changes = Channel.CreateBounded<long>(1);
        client.Invalidated += (_, rev) => changes.Writer.TryWrite(rev);
        var start = Stopwatch.GetTimestamp();
        await client.SetLifecycleStateAsync(WidgetLifecycleState.Interactive);
        var readyMs = Elapsed(start);
        var first = await client.GetSnapshotAsync();
        var firstMs = Elapsed(start);
        Verify(first, 0);
        using var process = Process.GetProcessById(client.WorkerProcessId!.Value);
        var initial = WorkerMemory.Sample(process);
        var runtime = process.Modules.Cast<ProcessModule>().SingleOrDefault(m =>
            string.Equals(m.ModuleName, "coreclr.dll", StringComparison.OrdinalIgnoreCase));
        var runtimeVersion = runtime == null ? "no-coreclr" : Path.GetFileName(Path.GetDirectoryName(runtime.FileName));
        if (Environment.GetEnvironmentVariable("WRAIL_EXPECT_PRIVATE_RUNTIME") is { Length: > 0 } expected &&
            (runtime is null || !Path.GetFullPath(runtime.FileName).StartsWith(
                Path.GetFullPath(Path.Combine(expected, "shared", "Microsoft.NETCore.App")) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Worker did not load the requested private runtime.");
        if (client.AppliedJobAccounting == null) throw new InvalidOperationException("Missing worker job.");
        var pid = process.Id;
        int patches = 0;
        long sequence = first.Sequence;
        async Task<double> Advance(int step)
        {
            var incremental = step % 5 != 0;
            var at = Stopwatch.GetTimestamp();
            var admission = await client.AdmitActionAsync(new("advance", "advance",
                RequestedValue: !incremental && transientMiB > 0 ? transientMiB : null));
            if (admission != WidgetOperationAdmission.Enqueued) throw new InvalidOperationException($"Admission {admission}");
            await changes.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            var result = await client.GetPresentationAsync(
                incremental ? PresentationUpdateCapabilities.Current : PresentationUpdateCapabilities.None,
                incremental ? Generation : null, incremental ? sequence : 0,
                incremental ? WidgetPresentationTransactionKind.IncrementalUpdate : WidgetPresentationTransactionKind.OrdinaryCheckpoint, 0);
            var ms = Elapsed(at);
            if (result.Snapshot.Sequence != sequence + 1) throw new InvalidOperationException("Lost a publication.");
            sequence = result.Snapshot.Sequence;
            if (result.Update != null) patches++;
            Verify(result.Snapshot, step);
            return ms;
        }

        const int warmup = WorkerBenchmarkWidget.Warmup;
        for (int i = 1; i <= warmup; i++) await Advance(i);
        patches = 0;
        var samples = new List<object>();
        var latency = new double[count];
        var cpu = process.TotalProcessorTime;
        for (int i = 0; i < count; ++i)
        {
            latency[i] = await Advance(warmup + i + 1);
            if (i % 50 == 49) samples.Add(WorkerMemory.Sample(process));
        }
        var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        var active = WorkerMemory.Sample(process);
        await client.SetLifecycleStateAsync(WidgetLifecycleState.Background);
        await Task.Delay(idleMs);
        var background = WorkerMemory.Sample(process);
        start = Stopwatch.GetTimestamp();
        await client.SetLifecycleStateAsync(WidgetLifecycleState.Interactive);
        var resumed = await client.GetSnapshotAsync();
        var resumeMs = Elapsed(start);
        Verify(resumed, count + warmup);
        // Read counters once after resume. This covers the burst and idle period
        // without opening a profiler, forcing a GC or changing normal worker IPC.
        if (await client.AdmitActionAsync(new("metrics", "metrics")) != WidgetOperationAdmission.Enqueued)
            throw new InvalidOperationException("Metrics request rejected.");
        await changes.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        var fields = (await client.GetSnapshotAsync()).Root.Text?.Split(',');
        if (fields?.Length != 6) throw new InvalidOperationException("Metrics unavailable.");
        var gc = new
        {
            allocatedBytes = long.Parse(fields[0], CultureInfo.InvariantCulture),
            pauseMs = double.Parse(fields[1], CultureInfo.InvariantCulture),
            collections = fields[2..5].Select(f => int.Parse(f, CultureInfo.InvariantCulture)).ToArray(),
            heapAtLastGcBytes = long.Parse(fields[5], CultureInfo.InvariantCulture)
        };
        start = Stopwatch.GetTimestamp();
        await client.StopAsync();
        var stopMs = Elapsed(start);
        if (!process.WaitForExit(3000) || process.ExitCode != 0 || client.Starts != 1 || patches != count - count / 5)
            throw new InvalidOperationException($"Unexpected process exit, restart or update count ({patches}).");
        var ordered = latency.Order().ToArray();
        double Percentile(double q) => ordered[(int)Math.Ceiling(q * count) - 1];
        using var output = File.Open(resultPath, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(output, new
        {
            pid, runtimeVersion, readyMs, firstMs, cpuMs, initial, active, background, idleMs, resumeMs, stopMs,
            count, patches, transientMiB, gc, samples, latency, p50 = Percentile(.5), p95 = Percentile(.95),
            p99 = Percentile(.99), worst = ordered[^1]
        });
    }

    private static double Elapsed(long stamp) => Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;

    private static void Verify(ViewSnapshot actual, int step)
    {
        var expected = WorkerBenchmarkWidget.View(SessionName, step).CreateSnapshot(Instance, actual.Sequence)
            with { ProtocolVersion = actual.ProtocolVersion };
        if (!SnapshotJson.Serialize(actual).AsSpan().SequenceEqual(SnapshotJson.Serialize(expected)))
            throw new InvalidOperationException($"Materialized view differs at action {step}.");
    }
}
