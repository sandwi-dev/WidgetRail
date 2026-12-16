using WidgetRail.PlatformBroker;

namespace WidgetRail.WindowsPerformanceProvider;

public sealed class WindowsPerformanceBackend(IAppLibraryPlatformBrokerBackend applications, string collectorExecutable, Action<string>? diagnostic = null)
    : IPerformancePlatformBackend, IAsyncDisposable
{
    private readonly WindowsSystemSampler _system = new();
    private readonly FpsCollectorClient _fps = new(collectorExecutable, diagnostic);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private static readonly TimeSpan WindowBudget = TimeSpan.FromMilliseconds(200);
    private sealed record WindowRead(long CompletedAt, IReadOnlyList<TaskWindowSummary> Windows, string? Error);
    private Task<WindowRead>? _windowRead;
    private string? _windowError;
    private PerformanceTarget[] _lastTargets = [];
    private long _diagnosticAt;
    private string? _diagnosticState;
    private uint _diagnosticTarget;

    public async Task<PerformanceSnapshot> GetPerformanceAsync(string? targetId, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_lifetime.IsCancellationRequested, this);
            var windows = ReadTargetsAsync(token);
            var sampling = Task.Run(_system.Read, token);
            await Task.WhenAll(windows, sampling).ConfigureAwait(false);
            var system = sampling.Result;
            var targets = windows.Result;
            token.ThrowIfCancellationRequested();
            var selected = targetId is null ? targets?.FirstOrDefault() : targets?.FirstOrDefault(w => w.WindowId == targetId);
            // A failed scan cannot prove a manually chosen window has closed.
            // Preserve only its picker entry. Never use cached native identity for FPS.
            PerformanceTarget[] choices;
            if (targets is not null)
            {
                _lastTargets = targets.Select(w => new PerformanceTarget(w.WindowId, w.ApplicationName, w.Title)).ToArray();
                choices = _lastTargets;
            }
            else
            {
                choices = targetId is not null && _lastTargets.FirstOrDefault(t => t.Id == targetId) is { } prior
                    ? [prior] : [];
            }
            var collection = _fps.Read(selected is not null);
            var frames = selected?.PreviewTarget is { } target
                ? collection.Processes.FirstOrDefault(p => p.ProcessId == target.ProcessId) : null;
            var rate = frames?.FramesPerSecond;
            var state = collection.State == "collecting" && selected is null ? "no-target" :
                collection.State == "collecting" && rate is null ? "no-frames" : collection.State;
            var processId = selected?.PreviewTarget?.ProcessId ?? 0;
            if (diagnostic is not null && (_diagnosticState != state || _diagnosticTarget != processId || Environment.TickCount64 >= _diagnosticAt))
            {
                _diagnosticState = state; _diagnosticTarget = processId; _diagnosticAt = Environment.TickCount64 + 10_000;
                diagnostic($"sample state={state} target-pid={processId} streams={collection.Processes.Count} selected-samples={frames?.SampleCount ?? 0}");
            }
            return new(system.SampledAtUtc, system.CpuPercent, system.GpuPercent, system.MemoryUsedBytes, system.MemoryTotalBytes,
                system.DedicatedGpuMemoryBytes, collection.State == "collecting" ? rate : null, state, targets is null ? choices.FirstOrDefault()?.Id : selected?.WindowId, choices)
                { FrameStatistics = state == "collecting" ? frames?.FrameStatistics : null };
        }
        finally { _gate.Release(); }
    }

    // The read is shared by all monitors and pins. A slow first inventory can
    // finish between samples. Never queue another behind it or use stale PIDs.
    private async Task<IReadOnlyList<TaskWindowSummary>?> ReadTargetsAsync(CancellationToken token)
    {
        if (_windowRead is null || _windowRead.IsCompleted &&
            (!_windowRead.IsCompletedSuccessfully || Environment.TickCount64 - _windowRead.Result.CompletedAt >= 1000))
        {
            var lifetime = _lifetime.Token;
            _windowRead = Task.Run(() => ReadWindowsAsync(applications, lifetime));
            try { await _windowRead.WaitAsync(WindowBudget, token).ConfigureAwait(false); }
            catch (TimeoutException) { } // Hardware readings still have value without FPS.
        }

        var result = _windowRead.IsCompletedSuccessfully ? _windowRead.Result : null;
        var error = result is null ? "pending" : result.Error;
        if (_windowError != error)
        {
            _windowError = error;
            diagnostic?.Invoke($"performance-windows state={error ?? "ready"}");
        }
        return result is { Error: null } ? result.Windows : null;
    }

    private static async Task<WindowRead> ReadWindowsAsync(IAppLibraryPlatformBrokerBackend backend, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var windows = await backend.GetTaskWindowsAsync(token).ConfigureAwait(false);
            return new(Environment.TickCount64, windows, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new(Environment.TickCount64, [], error.GetBaseException().GetType().Name);
        }
    }

    public Task<PerformanceEnableResult> EnableFpsAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new PerformanceEnableResult(_fps.Enable()));
    }

    public Task<PerformanceEnableResult> DisableFpsAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new PerformanceEnableResult(_fps.Disable()));
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_lifetime.IsCancellationRequested) return;
            _lifetime.Cancel();
            _lifetime.Dispose();
            _windowRead = null;
            _lastTargets = [];
            _system.Dispose();
            await _fps.DisposeAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
