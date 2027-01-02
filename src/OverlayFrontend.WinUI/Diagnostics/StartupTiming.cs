using System.Diagnostics;
using WidgetRail.OverlayFrontend.WinUI.Input;

namespace WidgetRail.OverlayFrontend.WinUI.Diagnostics;

// A single bounded timeline for this frontend. No settings, identities or input
// payloads. Markers before profile election stay in memory in losing processes.
internal static class StartupTiming
{
    private static readonly long Start = Stopwatch.GetTimestamp();
    private static readonly DateTimeOffset Entry = DateTimeOffset.UtcNow;
    private static readonly Lock Gate = new();
    private static readonly HashSet<string> Seen = new(StringComparer.Ordinal);
    private static readonly List<string> Early = [];
    private static PlatformInputDiagnostics? output;
    private static long bridgeStart;

    // A manual Retry starts another bounded sequence. Record even repeated
    // phases, without adding a new set of names to the one-shot markers.
    internal static Action<string>? BeginBridgeStart()
    {
        if (output is not { } log) return null;
        var start = Interlocked.Increment(ref bridgeStart);
        return stage => log.Write($"stage={stage} elapsed-ms={(long)Stopwatch.GetElapsedTime(Start).TotalMilliseconds} bridge-start={start}");
    }

    internal static void Mark(string stage)
    {
        lock (Gate)
        {
            if (!Seen.Add(stage)) return;
            var line = $"stage={stage} elapsed-ms={(long)Stopwatch.GetElapsedTime(Start).TotalMilliseconds}";
            if (output == null) Early.Add(line);
            else output.Write(line);
        }
    }

    internal static void Attach(string root)
    {
        lock (Gate)
        {
            output = new(Path.Combine(root, "WinUI", "diagnostics", "startup.log"), 64 * 1024);
            output.Write($"pid={Environment.ProcessId} managed-entry={Entry:O}");
            foreach (var line in Early) output.Write(line);
            Early.Clear();
            // Account for runtime startup before Main without putting a process query on the UI thread.
            _ = Task.Run(() =>
            {
                try
                {
                    using var process = Process.GetCurrentProcess();
                    var created = process.StartTime.ToUniversalTime();
                    output.Write($"process-created={created:O} pre-main-ms={(long)(Entry - created).TotalMilliseconds}");
                }
                catch (Exception) { /* Timing is best effort. */ }
            });
        }
    }

    internal static void Close() => output?.Dispose();
}
