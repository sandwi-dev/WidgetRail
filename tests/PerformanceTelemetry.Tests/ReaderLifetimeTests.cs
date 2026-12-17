using System.Diagnostics;
using WidgetRail.PerformanceTelemetry;

internal static class ReaderLifetimeTests
{
    // Run the test executable as an unprivileged producer with real redirected
    // process pipes. No trace, elevation, or production hash override is needed.
    public static int Producer(string mode, string name)
    {
        if (!OperatingSystem.IsWindows()) return 2;
        using var ready = EventWaitHandle.OpenExisting(name + "-ready");
        using var stop = EventWaitHandle.OpenExisting(name);
        ready.Set();
        if (mode == "crash") return 7;
        if (mode == "ignore") { Thread.Sleep(15000); return 8; }
        if (mode == "silent") return stop.WaitOne(15000) ? 0 : 9;

        Console.WriteLine("Application,ProcessID,SwapChainAddress,MsBetweenPresents,QPCTime");
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 15000)
        {
            var frame = $"game,42,chain,10,{Stopwatch.GetTimestamp()}";
            for (int i = 0; i < 64; i++) Console.WriteLine(frame);
            if (stop.WaitOne(0)) return 0;
        }
        return 10;
    }

    public static int Stop(string name)
    {
        if (!OperatingSystem.IsWindows()) return 2;
        using var stop = EventWaitHandle.OpenExisting(name);
        stop.Set();
        return 0;
    }

    public static async Task StopAndRestart()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var mode in new[] { "silent", "busy", "silent", "busy" })
        {
            await Exercise(mode, cancel: false);
            await Exercise(mode, cancel: true);
        }
    }

    public static async Task Failure()
    {
        if (!OperatingSystem.IsWindows()) return;
        await Exercise("crash", cancel: false);
        await Exercise("ignore", cancel: true);
    }

    private static async Task Exercise(string mode, bool cancel)
    {
        var name = "WidgetRail-FPS-test-" + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name + "-ready");
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var executable = Environment.ProcessPath!;
        var messages = new List<string>();
        var runner = new PresentMonRunner(executable, messages.Add);
        using var child = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "--frame-producer", mode, name },
        })!;
        using var lifetime = new CancellationTokenSource();
        int demand = 1;
        var work = runner.MonitorSessionAsync(child, name, () => Volatile.Read(ref demand) != 0, lifetime.Token);
        try
        {
            if (!ready.WaitOne(5000)) throw new Exception("Producer failed to start");
            if (mode == "busy")
            {
                var watch = Stopwatch.StartNew();
                while (runner.Read().Processes.Count == 0)
                {
                    if (watch.ElapsedMilliseconds > 3000) throw new Exception("No rows arrived from busy producer");
                    await Task.Delay(10);
                }
            }
            if (mode != "crash")
            {
                await Task.Delay(50);
                if (work.IsCompleted) throw new Exception("Reader stopped before demand ended");
                if (cancel) lifetime.Cancel();
                else Volatile.Write(ref demand, 0);
            }
            string? failure = null;
            try { failure = await work.WaitAsync(TimeSpan.FromSeconds(8)); }
            catch (OperationCanceledException) when (cancel && lifetime.IsCancellationRequested) { }
            if ((failure is not null) != (mode == "crash") || !child.HasExited || !stop.WaitOne(0) ||
                !messages.Any(s => s.StartsWith("session-stop ", StringComparison.Ordinal)) ||
                messages.Any(s => s.StartsWith("reader-", StringComparison.Ordinal)))
                throw new Exception($"{mode} cancel={cancel} failed to retire cleanly: {string.Join(", ", messages)}");
            if (mode is "silent" or "busy" && child.ExitCode != 0)
                throw new Exception("Healthy writer required forced termination");
        }
        finally
        {
            lifetime.Cancel();
            stop.Set();
            if (!child.HasExited) child.Kill();
        }
    }
}
