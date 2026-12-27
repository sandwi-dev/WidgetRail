using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.MusicLibrary;

public sealed partial class MusicLibraryWidget
{
    // Only transport navigation owns a walk. Direct selection, source changes
    // and Retry call Play without one. Keep the walk through decoder startup
    // so an unreadable file cannot loop forever under Repeat All.
    private sealed class QueueWalk(int direction)
    {
        internal readonly int Direction = direction;
        internal readonly HashSet<string> Tried = [];
        internal readonly HashSet<string> FailedRecordings = [];
        internal int Skipped;
        internal string? FirstFailure;
    }

    private QueueWalk? pendingWalk;
    private readonly WidgetNotificationPublisher skipNotifications;

    private void ReportSkipped(QueueWalk walk, bool exhausted)
    {
        if (walk.FirstFailure == null) return;
        var title = walk.Skipped == 1 ? "Skipped an unavailable song" : $"Skipped {walk.Skipped} unavailable songs";
        if (exhausted) title = "No playable song found";
        if (IsActive && settingsOpen)
            settingsNotice.Show(UI.Toast(title, WidgetPlayerTimeline.Label(walk.FirstFailure), ToastTone.Warning, "settings.notice", TimeSpan.FromSeconds(3)));
        else if (IsActive) Confirm(title, walk.FirstFailure, ToastTone.Warning);
        else if (HostServices.Capabilities.IsAvailable)
            skipNotifications.Publish(new WidgetNotification("queue-skip", title)
            {
                CategoryId = "playback-errors", Body = walk.FirstFailure,
                Retention = WidgetNotificationRetention.BannerOnly,
                Interaction = WidgetNotificationInteraction.Informational,
                Visibility = WidgetNotificationVisibility.SourceHidden
            });
        walk.FirstFailure = null;
        walk.Skipped = 0;
    }

    // Scan missing local references without republishing each one or restarting
    // an add-on search for another copy of the same failed recording.
    private readonly record struct Destinations(Occurrence? Previous, Occurrence? Next);

    // A manual step into a known-empty tail must not discard working audio.
    // Snapshot construction only tests available choices, never contacts a provider.
    private Occurrence? Destination(int direction, QueueWalk? walk = null)
    {
        int index = library.Index;
        while (library.Neighbor(index,direction) is { } next && next.Id != library.CurrentId &&
            walk?.Tried.Contains(next.Id) != true)
        {
            if (walk?.FailedRecordings.Contains(next.RecordingId) != true &&
                CanAttempt(library.Songs[next.RecordingId])) return next;
            if (walk != null)
            {
                walk.Tried.Add(next.Id);
                walk.Skipped++;
            }
            index = (index + direction + library.Queue.Count) % library.Queue.Count;
        }
        return null;
    }

    // The caller holds state until the first await. Re-evaluate the live queue
    // after each failed attempt, including edits, shuffle and repeat changes.
    private async Task<bool> AdvanceAsync(Occurrence target, QueueWalk walk, bool native = false,
        Session? renew = null, long resume = 0, bool failed = false)
    {
        // Leave headroom for the reply within the 25s native observation deadline.
        // Leave one short recovery opportunity when the first source hangs.
        // A whole provider outage must not trigger thousands of stream requests.
        const int failureLimit = 8;
        long deadline = native ? Environment.TickCount64 + 21000 : long.MaxValue;
        walk.Tried.Add(target.Id);
        Task attempt = failed ? Task.CompletedTask : Play(target, position:resume, recovery:renew,
            fileFallback:renew != null && saveWhenPlaying != null, walk:walk);
        long expected = revision;
        while (true)
        {
            bool timedOut = false;
            try
            {
                if (native)
                {
                    var reserve = walk.Skipped == 0 ? 4000 : 0;
                    await attempt.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1,deadline - reserve - Environment.TickCount64))).ConfigureAwait(false);
                }
                else await attempt.ConfigureAwait(false);
            }
            catch (TimeoutException) { timedOut = true; }
            using (EnterState())
            {
                if (revision != expected || library.CurrentId != target.Id) return false;
                if (loaded != null)
                {
                    ReportSkipped(walk, exhausted:false);
                    return true;
                }
                if (timedOut)
                {
                    ReleasePlayback();
                    playbackProblem = new("Playback timed out.", "Retry or choose another source.");
                }
                if (playbackProblem == null) return false;
                walk.FirstFailure ??= WidgetPlayerTimeline.Label(library.Songs[target.RecordingId].Tags.Title)
                    + " · " + playbackProblem.Summary;
                walk.Skipped++;
                walk.FailedRecordings.Add(target.RecordingId);
                if (deadline <= Environment.TickCount64 || walk.FailedRecordings.Count >= failureLimit ||
                    Destination(walk.Direction,walk) is not { } next)
                {
                    pendingWalk = null;
                    ReportSkipped(walk, exhausted:true);
                    PublishIcon();
                    Refresh(RefreshReason.Playback);
                    Save();
                    return true;
                }
                target = next;
                walk.Tried.Add(target.Id);
                attempt = Play(target, walk:walk);
                expected = revision;
            }
        }
    }
}
