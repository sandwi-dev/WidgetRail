using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.PlatformBroker;

public sealed partial class CaptureReplayService
{
    private enum ReplayEvent
    {
        ManualStart, AutomaticStart, Stop, Shutdown, Power, Configuration, Authority, Interruption, AutomaticStartFailed
    }

    private sealed record ReplayEntry(DateTimeOffset Time, ReplayEvent Event, CaptureReplayIssue Issue,
        bool AutomaticRestartBlocked, int NativeError);

    // The broker serializes lifecycle transitions. Per-frame and buffer updates never enter this path.
    private void RecordReplayEvent(ReplayEvent reason, CaptureReplayIssue issue = CaptureReplayIssue.None, int nativeError = 0) =>
        history.Append(new(clock.GetUtcNow(), reason, issue, automaticStartBlocked && configuration.Settings.AutoStart, nativeError));

    private sealed class ReplayHistory
    {
        private const int Capacity = 32;
        private static readonly JsonSerializerOptions Json = new()
        {
            Converters = { new JsonStringEnumConverter<ReplayEvent>() }
        };
        private readonly string? path;
        private readonly Queue<ReplayEntry> entries = new();
        private ReplayInterruptionSummary summary = new(null);
        internal ReplayInterruptionSummary Summary => Volatile.Read(ref summary);

        internal ReplayHistory(string? path)
        {
            this.path = path;
            if (path is null) return;
            try
            {
                using var file = File.OpenRead(path);
                if (file.Length > 32 * 1024) return;
                var saved = JsonSerializer.Deserialize<ReplayEntry[]>(file, Json);
                if (saved is null || saved.Length > Capacity) return;
                foreach (var entry in saved)
                    if (entry is not null && entry.Time != default && Enum.IsDefined(entry.Event) && Enum.IsDefined(entry.Issue))
                        Remember(entry);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }

        private void Remember(ReplayEntry entry)
        {
            if (entries.Count == Capacity) entries.Dequeue();
            entries.Enqueue(entry);
            var last = entries.LastOrDefault(e => e.Event is ReplayEvent.Authority or ReplayEvent.Interruption
                or ReplayEvent.AutomaticStartFailed or ReplayEvent.Power or ReplayEvent.Configuration);
            Volatile.Write(ref summary, new(last is null ? null : new(last.Time, last.Issue, last.AutomaticRestartBlocked)
                { PowerChange = last.Event == ReplayEvent.Power }));
        }

        internal void Append(ReplayEntry entry)
        {
            Remember(entry);
            if (path is null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".tmp";
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(entries, Json));
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Keep the in-memory history even when profile storage is unavailable.
            }
        }
    }
}
