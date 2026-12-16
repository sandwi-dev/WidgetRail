using WidgetRail.PlatformBroker;
using WidgetRail.WindowsPerformanceProvider;

internal static class WindowSamplingScenarios
{
    private static readonly TaskWindowSummary Target = new("current", "App", "Window", false)
        { PreviewTarget = new("1", 42, "2", "Example") };

    internal static async Task Stall()
    {
        var release = new TaskCompletionSource<IReadOnlyList<TaskWindowSummary>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var windows = new Applications(_ => release.Task);
        var log = new List<string>();
        await using var monitor = new WindowsPerformanceBackend(windows, "", log.Add);
        var first = await Sample(monitor);
        CheckUnavailable(first);
        var readers = Enumerable.Range(0, 64).Select(_ => Sample(monitor)).ToArray();
        foreach (var sample in await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(3)))
            CheckUnavailable(sample);
        await Task.Delay(1050);
        var next = await Sample(monitor);
        CheckUnavailable(next);
        Check(next.SampledAtUtc > first.SampledAtUtc, "Hardware stopped sampling while the window call was outstanding.");
        if (OperatingSystem.IsWindows())
            Check(next.CpuPercent is >= 0 and <= 100, "No warmed CPU sample.");
        Console.WriteLine($"INFO Stalled window lookup, CPU={next.CpuPercent:F1}% GPU={next.GpuPercent:F1}% memory={next.MemoryUsedBytes} VRAM={next.DedicatedGpuMemoryBytes}");
        Check(windows.Calls == 1, "Repeated requests started another scan.");
        release.SetResult([Target]);
        for (var i = 0; i < 100; ++i)
        {
            var sample = await Sample(monitor);
            if (sample.SelectedTargetId == Target.WindowId) break;
            await Task.Delay(5);
        }
        Check((await Sample(monitor)).SelectedTargetId == Target.WindowId && windows.Calls == 1, "Pending inventory was lost.");
        Check(log.Count(line => line == "performance-windows state=pending") == 1 &&
            log.Count(line => line == "performance-windows state=ready") == 1, "Missing or noisy recovery diagnostics.");
    }

    internal static async Task Recovery()
    {
        var windows = new Applications(_ => Task.FromResult<IReadOnlyList<TaskWindowSummary>>([Target]));
        var logs = new List<string>();
        await using var monitor = new WindowsPerformanceBackend(windows, "", logs.Add);
        Check((await Sample(monitor)).SelectedTargetId == Target.WindowId, "Initial selection missing.");
        windows.Read = _ => throw new InvalidOperationException("private window name", new TimeoutException());
        await Task.Delay(1050);
        var retained = await Sample(monitor, Target.WindowId);
        Check(retained.SelectedTargetId == Target.WindowId && retained.Targets.Single().Id == Target.WindowId &&
            retained.FramesPerSecond is null && retained.FrameStatistics is null, "Lost manual choice or retained stale frame data.");
        CheckUnavailable(await Sample(monitor));
        CheckUnavailable(await Sample(monitor, "unknown"));
        Check(windows.Calls == 2, "Failed discovery was retried within the same sampling interval.");
        windows.Read = _ => Task.FromResult<IReadOnlyList<TaskWindowSummary>>([Target]);
        await Task.Delay(1050);
        Check((await Sample(monitor, Target.WindowId)).SelectedTargetId == Target.WindowId, "Manual choice did not recover.");
        windows.Read = _ => Task.FromResult<IReadOnlyList<TaskWindowSummary>>([Target with { WindowId = "other" }]);
        await Task.Delay(1050);
        var stale = await Sample(monitor, Target.WindowId);
        Check(stale.SelectedTargetId is null && stale.Targets.Single().Id == "other", "A missing selection was silently redirected.");
        Check((await Sample(monitor)).SelectedTargetId == "other", "Auto selection did not recover.");
        Check(logs.Contains("performance-windows state=TimeoutException") &&
              logs.All(line => !line.Contains("private window name")), "Window diagnostics were missing or unsanitized.");
    }

    internal static async Task Teardown()
    {
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<TaskWindowSummary>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var windows = new Applications(token => { started.SetResult(token); return release.Task; });
        using var caller = new CancellationTokenSource();
        var monitor = new WindowsPerformanceBackend(windows, "");
        try
        {
            var read = monitor.GetPerformanceAsync(null, caller.Token);
            var lifetime = await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            caller.Cancel();
            try { await read; throw new Exception("Caller cancellation became a successful sample."); }
            catch (OperationCanceledException) when (caller.IsCancellationRequested) { }
            CheckUnavailable(await Sample(monitor));
            await monitor.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            Check(lifetime.IsCancellationRequested && windows.Calls == 1, "Outstanding work leaked or was duplicated.");
            release.SetResult([Target]);
            try { await Sample(monitor); throw new Exception("A late result revived the monitor."); }
            catch (ObjectDisposedException) { }
        }
        finally { release.TrySetResult([]); await monitor.DisposeAsync(); }
    }

    private static async Task<PerformanceSnapshot> Sample(WindowsPerformanceBackend monitor, string? id = null)
    {
        var sample = await monitor.GetPerformanceAsync(id, default).WaitAsync(TimeSpan.FromSeconds(3));
        PerformanceValidation.Validate(sample);
        return sample;
    }

    private static void CheckUnavailable(PerformanceSnapshot sample)
    {
        Check(sample.Targets.Count == 0 && sample.SelectedTargetId is null && sample.FramesPerSecond is null &&
            sample.FrameStatistics is null && sample.FpsState == "not-enabled", "Unexpected target, FPS, or implicit collector activation.");
        if (OperatingSystem.IsWindows())
            Check(sample.MemoryTotalBytes > 0 && sample.MemoryUsedBytes > 0, "Hardware readings missing.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Applications(Func<CancellationToken, Task<IReadOnlyList<TaskWindowSummary>>> read) : IAppLibraryPlatformBrokerBackend
    {
        public Func<CancellationToken, Task<IReadOnlyList<TaskWindowSummary>>> Read = read;
        public int Calls;
        public Task<IReadOnlyList<TaskWindowSummary>> GetTaskWindowsAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Read(cancellationToken);
        }
    }
}
