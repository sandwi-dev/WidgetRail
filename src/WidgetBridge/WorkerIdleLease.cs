using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetBridge;

/// <summary>One renewable background-work hold per worker. Only the existing
/// idle-unload task waits, regardless of how often a widget reports progress.</summary>
internal sealed class WorkerIdleLease(Func<long>? clock = null)
{
    private readonly object gate = new();
    private long run, revision;
    private long? expires, ended;
    private bool unloading;
    private long Now => clock?.Invoke() ?? Environment.TickCount64;

    // Bound to the authenticated companion, never an ID supplied by a widget.
    internal Func<WidgetBackgroundWork, bool> OpenRun()
    {
        lock (gate)
        {
            var owner = ++run;
            revision = 0;
            unloading = false;
            expires = ended = null;
            return request =>
            {
                lock (gate)
                {
                    if (owner != run || unloading || request.Revision <= revision) return false;
                    revision = request.Revision;
                    var now = Now;
                    if (request.Active)
                    {
                        expires = now + 90_000;
                        ended = null;
                    }
                    else if (expires is long deadline)
                    {
                        ended = Math.Min(now, deadline);
                        expires = null;
                    }
                    return true;
                }
            };
        }
    }

    // Called under the operation gate after the ordinary idle interval.
    // Serialize the final decision with renewals without blocking broker calls
    // on that gate (a worker may call us during lifecycle acknowledgement).
    internal TimeSpan BeginUnloadOrDelay(TimeSpan idle)
    {
        lock (gate)
        {
            var now = Now;
            var until = expires ?? ended;
            if (until.HasValue)
            {
                var remaining = until.Value - now + (long)idle.TotalMilliseconds;
                // Recheck within one idle interval, so an intervening release
                // always restores the usual deadline without a separate timer.
                if (remaining > 0) return TimeSpan.FromMilliseconds(Math.Min(remaining, idle.TotalMilliseconds));
            }
            unloading = true;
            return TimeSpan.Zero;
        }
    }
}
