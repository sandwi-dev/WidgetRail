namespace WidgetRail.WidgetSdk;

/// <summary>
/// A single transient message for a widget or dialog. Render Current in the
/// owning stack. Replacing the message resets its deadline, including when
/// the same text is posted twice. Clear it when leaving its owning scope.
/// </summary>
public sealed class WidgetToastSlot
{
    private readonly WidgetTimedMutation expiry;
    private readonly Action invalidate;
    private readonly object gate = new();
    private ToastElement? current;
    private long generation;

    internal WidgetToastSlot(WidgetTimedMutation expiry, Action invalidate)
    {
        this.expiry = expiry;
        this.invalidate = invalidate;
    }

    public ToastElement? Current { get { lock (gate) return expiry.IsScheduled ? current : null; } }

    public void Show(ToastElement notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        lock (gate)
        {
            var next = generation + 1;
            if (!expiry.ScheduleLatest(notice.Duration, () => Expire(next)).IsAccepted) return;
            generation = next;
            current = notice;
        }
        invalidate();
    }

    public void Clear()
    {
        lock (gate)
        {
            if (current == null) return;
            ++generation;
            current = null;
            expiry.Cancel();
        }
        invalidate();
    }

    private void Expire(long expected)
    {
        lock (gate)
        {
            if (generation != expected) return;
            current = null;
        }
        invalidate();
    }

    /// <summary>Wait for any in-flight expiration callbacks to retire.</summary>
    public Task WhenIdleAsync(CancellationToken cancellationToken = default) => expiry.WhenIdleAsync(cancellationToken);
}

public abstract partial class Widget
{
    /// <summary>Create once per independent feedback scope. The widget owns cancellation.</summary>
    protected WidgetToastSlot CreateToastSlot(WidgetOperationLifetime lifetime = WidgetOperationLifetime.Active,
        TimeProvider? timeProvider = null) => new(CreateTimedMutation(lifetime, timeProvider), Invalidate);
}
