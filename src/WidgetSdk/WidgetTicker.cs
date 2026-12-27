namespace WidgetRail.WidgetSdk;

public enum WidgetTickSchedule
{
    /// <summary>Use a periodic timer, coalescing ticks during slow work.</summary>
    Periodic,
    /// <summary>Wait the full interval after each read. Suitable for service polling.</summary>
    AfterCompletion
}

/// <summary>
/// Runs bounded, non-overlapping update work for the lifetime of an active
/// widget. The host-provided activation token is the authority for stopping
/// the loop; callers must not replace it with a process-lifetime token.
/// </summary>
public static class WidgetTicker
{
    /// <summary>Maximum public update rate: four ticks per second.</summary>
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Longest useful periodic interval accepted by this helper.</summary>
    public static readonly TimeSpan MaximumInterval = TimeSpan.FromHours(1);

    /// <summary>
    /// Runs <paramref name="tickAsync"/> serially until the activation lifetime
    /// is cancelled. Normal lifetime cancellation completes successfully.
    /// Callback failures are not swallowed and fault the returned task.
    /// </summary>
    public static async Task RunAsync(
        TimeSpan interval,
        Func<CancellationToken, ValueTask> tickAsync,
        CancellationToken activeLifetime,
        bool tickImmediately = false,
        TimeProvider? timeProvider = null,
        WidgetTickSchedule schedule = WidgetTickSchedule.Periodic)
    {
        if (!Enum.IsDefined(schedule)) throw new ArgumentOutOfRangeException(nameof(schedule));
        ArgumentNullException.ThrowIfNull(tickAsync);
        if (interval < MinimumInterval || interval > MaximumInterval)
            throw new ArgumentOutOfRangeException(
                nameof(interval), interval,
                $"Periodic widget updates must be between {MinimumInterval.TotalMilliseconds:0} ms " +
                $"and {MaximumInterval.TotalHours:0} hour.");

        if (activeLifetime.IsCancellationRequested) return;

        try
        {
            if (tickImmediately)
                await tickAsync(activeLifetime).ConfigureAwait(false);

            if (schedule == WidgetTickSchedule.AfterCompletion)
            {
                while (!activeLifetime.IsCancellationRequested)
                {
                    await Task.Delay(interval, timeProvider ?? TimeProvider.System, activeLifetime).ConfigureAwait(false);
                    activeLifetime.ThrowIfCancellationRequested();
                    await tickAsync(activeLifetime).ConfigureAwait(false);
                }
                return;
            }

            using var timer = new PeriodicTimer(interval, timeProvider ?? TimeProvider.System);
            while (await timer.WaitForNextTickAsync(activeLifetime).ConfigureAwait(false))
                await tickAsync(activeLifetime).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (activeLifetime.IsCancellationRequested)
        {
            // Deactivation is the normal completion path.
        }
    }
}
