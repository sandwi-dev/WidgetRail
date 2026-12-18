using WidgetRail.PlatformBroker;

internal static class CaptureStartupTests
{
    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    internal static async Task BackgroundGate()
    {
        using var f = new Fixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var timedOut = false;
        var starts = 0;
        using var store = new CaptureLibraryStore(f.Library, f.Exports)
        {
            StartupPhase = (phase, _) =>
            {
                if (phase != "capture-recovery-skipped") return;
                ++starts;
                entered.TrySetResult();
                timedOut = !release.Wait(TimeSpan.FromSeconds(10));
            }
        };
        store.StartSources();
        try
        {
            var first = store.QueryAsync(new(new()), default);
            store.StartSources();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(!timedOut && !first.IsCompleted, "Startup blocked its caller or let the first query overtake recovery");
            using var cancel = new CancellationTokenSource();
            var cancelled = store.QueryAsync(new(new()), cancel.Token);
            cancel.Cancel();
            try { await cancelled; throw new Exception("Cancelled read completed"); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            release.Set();
            await first.WaitAsync(TimeSpan.FromSeconds(5));
            Check(starts == 1 && store.Reconciliations == 1, "Startup scanned more than once");
        }
        finally { release.Set(); }
    }

    internal static async Task RetryAndSkip()
    {
        using var f = new Fixture();
        var edits = Directory.CreateDirectory(Path.Combine(f.Library, "edits")).FullName;
        var receipt = Path.Combine(edits, $"receipt-{Guid.NewGuid():N}.json");
        File.WriteAllText(receipt, "completed");
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var skipped = false;
        using var store = new CaptureLibraryStore(f.Library, f.Exports)
        {
            StartupPhase = (phase, _) =>
            {
                if (phase == "capture-library-unavailable") failed.TrySetResult();
                if (phase == "capture-recovery-skipped") skipped = true;
            }
        };
        using (File.Create(Path.Combine(f.Library, ".lock")))
        {
            store.StartSources();
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await store.QueryAsync(new(new()), default);
        Check(skipped && File.Exists(receipt) && !File.Exists(Path.Combine(f.Library, ".edit.lock")),
            "Receipt-only recovery acquired the editor lock or failed to retry after contention");
    }

    internal static async Task OrphanStage()
    {
        using var f = new Fixture();
        Directory.CreateDirectory(Path.Combine(f.Library, "edits"));
        var staging = Directory.CreateDirectory(Path.Combine(f.Exports, ".widgetrail-edits")).FullName;
        var abandoned = Path.Combine(staging, Guid.NewGuid().ToString("N") + ".mp4");
        var unrelated = Path.Combine(staging, "original.mp4");
        File.WriteAllBytes(abandoned, [1]);
        File.WriteAllBytes(unrelated, [2]);
        var deferred = false;
        using (File.Create(Path.Combine(f.Library, ".edit.lock")))
        using (var busy = new CaptureLibraryStore(f.Library, f.Exports)
            { StartupPhase = (stage, _) => deferred |= stage == "capture-recovery-deferred" })
        {
            busy.StartSources();
            await busy.QueryAsync(new(new()), default);
            Check(deferred && File.Exists(abandoned), "Recovery bypassed the editor lock");
        }
        using var reopened = new CaptureLibraryStore(f.Library, f.Exports);
        reopened.StartSources();
        await reopened.QueryAsync(new(new()), default);
        Check(!File.Exists(abandoned) && File.Exists(unrelated), "Stage-only cleanup must recognize generated names");
    }

    internal static async Task DraftsAndOrphans()
    {
        using var f = new Fixture();
        using var draft = await f.Store.ReserveDraftVideoOutputAsync(Fixture.Identity, 1024 * 1024, 30, default);
        File.WriteAllBytes(draft.Path, [1]);
        var staging = Path.GetDirectoryName(draft.Path)!;
        var edits = Path.Combine(f.Library, "edits");
        var invalid = Guid.NewGuid().ToString("N");
        var protectedPath = Path.Combine(staging, invalid + ".mp4");
        File.WriteAllBytes(protectedPath, [2]);
        File.WriteAllText(Path.Combine(edits, invalid + ".json"), "{");
        var abandoned = Path.Combine(staging, Guid.NewGuid().ToString("N") + ".mp4");
        using (var file = File.Create(abandoned)) file.SetLength(256L * 1024 * 1024);
        var staleLock = Path.Combine(edits, Guid.NewGuid().ToString("N") + ".lock");
        File.WriteAllBytes(staleLock, []);
        using var reopened = new CaptureLibraryStore(f.Library, f.Exports);
        reopened.StartSources();
        await reopened.QueryAsync(new(new()), default);
        Check(File.Exists(draft.Path) && File.Exists(protectedPath), "Recovery removed live or unverified output");
        Check(!File.Exists(staleLock) && !File.Exists(abandoned), "Recovery missed abandoned output");
    }
}
