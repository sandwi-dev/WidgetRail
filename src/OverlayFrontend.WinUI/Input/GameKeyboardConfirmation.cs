namespace WidgetRail.OverlayFrontend.WinUI.Input;

internal readonly record struct GameKeyboardObservation(bool Current, long Foreground, uint? LastInputTick);

/// <summary>Only an accepted transition with no foreground window may settle asynchronously.
/// The caller must still verify the exact process and window at the point of delivery.</summary>
internal static class GameKeyboardConfirmation
{
    internal static async Task<bool> ConfirmAsync(bool accepted, long target, uint? lastInputTick,
        Func<GameKeyboardObservation> observe, CancellationToken token,
        Func<long>? clock = null, Func<int, CancellationToken, Task>? delay = null)
    {
        clock ??= () => Environment.TickCount64;
        delay ??= Task.Delay;
        var deadline = clock() + TaskSwitchConfirmation.ConfirmationMilliseconds;
        while (!token.IsCancellationRequested)
        {
            var state = observe();
            var remaining = deadline - clock();
            if (!state.Current || remaining < 0 || target == 0 ||
                state.LastInputTick != lastInputTick || token.IsCancellationRequested) return false;
            if (state.Foreground == target) return true;
            if (!accepted || state.Foreground != 0 || lastInputTick is null || remaining == 0) return false;
            try { await delay((int)Math.Min(16, remaining), token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        }
        return false;
    }
}
