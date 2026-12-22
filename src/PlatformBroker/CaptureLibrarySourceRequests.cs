namespace WidgetRail.PlatformBroker;

public sealed record HostMissingCapture(string Id, string Name);
public sealed record HostSourceReview(string Action, string Path, string PreviousPackageId, int Count,
    IReadOnlyList<HostMissingCapture> Missing, int Skipped, bool HasMore);
internal sealed record CaptureSourceDecision(BrokerWidgetIdentity? Recipient, string[] Selected, Func<CancellationToken, Task<bool>> StillAllowed);

public sealed record HostCaptureSourceRequest(string Id, BrokerWidgetIdentity Widget, string Label)
{
    public HostSourceReview? Review { get; init; }
    public WidgetRail.WidgetProtocol.CaptureLibraryKnownLocation? KnownLocation { get; init; }
}

/// <summary>Only the trusted host can complete a source folder selection.</summary>
internal static class CaptureLibrarySourceRequests
{
    private static readonly object gate = new();
    private static HostCaptureSourceRequest? pending;
    private static TaskCompletionSource<string?>? completion;
    internal static HostCaptureSourceRequest? Pending { get { lock (gate) return pending; } }
    internal static async Task<string?> ChooseAsync(BrokerWidgetIdentity widget, string label, CancellationToken token,
        WidgetRail.WidgetProtocol.CaptureLibraryKnownLocation? knownLocation = null)
    {
        TaskCompletionSource<string?> waiting;
        lock (gate)
        {
            if (pending is not null) throw new BrokerException("capture_library_busy", "A capture folder is already being chosen.");
            pending = new(Guid.NewGuid().ToString("N"), widget, label) { KnownLocation = knownLocation };
            completion = waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try { return await waiting.Task.WaitAsync(TimeSpan.FromSeconds(120), token).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }
        finally { lock (gate) { if (ReferenceEquals(waiting, completion)) { pending = null; completion = null; } } }
    }
    private static TaskCompletionSource<CaptureSourceDecision?>? reviewCompletion;

    internal static async Task<CaptureSourceDecision?> ReviewAsync(BrokerWidgetIdentity caller, HostSourceReview review, CancellationToken token)
    {
        TaskCompletionSource<CaptureSourceDecision?> operation;
        lock (gate)
        {
            if (pending is not null) throw new BrokerException("capture_library_busy", "A folder is being reviewed.");
            pending = new(Guid.NewGuid().ToString("N"), caller, "Capture folders") { Review = review };
            reviewCompletion = operation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try { return await operation.Task.WaitAsync(TimeSpan.FromSeconds(120), token).ConfigureAwait(false); }
        catch (TimeoutException) { return null; }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(operation, reviewCompletion)) { pending = null; reviewCompletion = null; }
            }
        }
    }

    internal static bool Decide(string id, CaptureSourceDecision decision)
    {
        lock (gate) return pending?.Id == id && reviewCompletion?.TrySetResult(decision) == true;
    }

    internal static void Complete(string id, string? directory)
    {
        if (directory is not null && (!Path.IsPathFullyQualified(directory) || directory.Length > 32760 || directory.Any(char.IsControl)))
            throw new BrokerException("invalid_payload", "Invalid capture source folder.");
        lock (gate)
        {
            if (pending?.Id != id) return;
            completion?.TrySetResult(directory);
            reviewCompletion?.TrySetResult(null);
        }
    }
}
