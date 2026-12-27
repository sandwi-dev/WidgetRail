using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

public record WidgetActionFailedEventArgs(
    WidgetActionEvent Action,
    Exception Exception);

public abstract partial class Widget
{
    public const int ActionQueueCapacity = 16;

    private sealed class ActionQueueState(CancellationToken lifetime)
    {
        public CancellationToken Lifetime { get; } = lifetime;
        public LinkedList<QueuedAction> Pending { get; } = [];
        public QueuedAction? Active { get; set; }
        public SemaphoreSlim Available { get; } = new(0);
        public TaskCompletionSource Completion { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record QueuedAction(
        WidgetActionEvent Action,
        WidgetCapabilityGestureContext? GestureContext,
        WidgetActionExecutionBinding? Execution);

    private readonly object _actionQueueLock = new();
    private ActionQueueState? _actionQueue;
    private long _actionExecutionSequence;

    // One opt-in, isolated preview. Never forward IDs, handler names, values or exception text.
    internal Action<string, string>? PreviewActionTrace { get; set; }

    internal bool IsActionQueueIdle
    { get { lock(_actionQueueLock)return _actionQueue is null || _actionQueue.Active is null && _actionQueue.Pending.Count==0; } }

    internal event EventHandler<WidgetActionExecutionTerminal>? ActionTerminated;

    /// <summary>
    /// Raised when an accepted action later fails. Admission acknowledgement is
    /// intentionally decoupled from action completion.
    /// </summary>
    public event EventHandler<WidgetActionFailedEventArgs>? ActionFailed;

    /// <summary>Observes bounded serial action-queue progress.</summary>
    protected virtual void OnActionDiagnostic(
        WidgetActionEvent action,
        string stage,
        string code)
    {
    }

    /// <summary>
    /// Appends to the active lifetime's bounded serial FIFO. A contiguous tail
    /// of absolute changes for the same slider is latest-wins coalesced; a
    /// button or different slider is an ordering boundary and is never crossed.
    /// </summary>
    internal WidgetOperationAdmission AdmitAction(
        WidgetActionEvent action,
        WidgetCapabilityGestureContext? gestureContext = null,
        WidgetActionExecutionBinding? execution = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!IsActive)
        {
            ObserveActionDiagnostic(action, "admission", "rejected-inactive");
            return WidgetOperationAdmission.RejectedInactive;
        }
        var lifetime = ActiveCancellationToken;
        if (lifetime.IsCancellationRequested)
        {
            ObserveActionDiagnostic(action, "admission", "rejected-inactive");
            return WidgetOperationAdmission.RejectedInactive;
        }

        if (execution is null && !ResolveCommand(action, out execution))
        {
            ObserveActionDiagnostic(action, "admission", "rejected-command");
            return WidgetOperationAdmission.RejectedInactive;
        }

        ActionQueueState queue;
        WidgetOperationAdmission admission;
        WidgetActionEvent? replacedAction = null;
        lock (_actionQueueLock)
        {
            if (!IsActive || lifetime.IsCancellationRequested)
                admission = WidgetOperationAdmission.RejectedInactive;
            else
            {
                if (_actionQueue is null || _actionQueue.Lifetime != lifetime)
                {
                    queue = new ActionQueueState(lifetime);
                    _actionQueue = queue;
                    _ = ConsumeActionsAsync(queue);
                }
                else queue = _actionQueue;

                if (action.Phase == ControllerEventPhase.Repeated &&
                    ((queue.Active is { } active &&
                      IsSameDiscreteAction(active.Action, action) && Equals(active.Execution?.Identity, execution?.Identity)) ||
                     HasPendingDiscreteAction(queue, action, execution)))
                {
                    // A held action owns at most one active or pending
                    // invocation. Due ticks while it is still owned coalesce
                    // instead of filling the bounded discrete-action FIFO.
                    // Unrelated actions can interleave, so the whole bounded
                    // queue is scanned rather than just its tail.
                    admission = WidgetOperationAdmission.Joined;
                }
                else if (action.RequestedValue is not null && queue.Pending.Last is { } tail &&
                    CanCoalesceSliderChange(tail.Value.Action, action) && Equals(tail.Value.Execution?.Identity, execution?.Identity))
                {
                    replacedAction = tail.Value.Action;
                    tail.Value = new(action, gestureContext, execution);
                    admission = WidgetOperationAdmission.Replaced;
                }
                else if (queue.Pending.Count >= ActionQueueCapacity)
                    admission = WidgetOperationAdmission.RejectedCapacity;
                else
                {
                    queue.Pending.AddLast(new QueuedAction(action, gestureContext, execution));
                    admission = WidgetOperationAdmission.Enqueued;
                }
            }
            // Only the fixed preview recorder runs under this lock. Publish admission
            // before the consumer can race ahead, even when a handler is synchronous.
            if (PreviewActionTrace is { } trace)
            {
                if (replacedAction is not null) trace("terminal", "replaced");
                trace("admission", AdmissionCode(admission));
            }
            if (admission == WidgetOperationAdmission.Enqueued) _actionQueue!.Available.Release();
        }
        if (replacedAction is not null)
            ObserveActionDiagnostic(replacedAction, "terminal", "replaced", recorded: true);
        ObserveActionDiagnostic(action, "admission", AdmissionCode(admission), recorded: true);
        return admission;
    }

    private bool TryQueueControllerAction(
        WidgetActionEvent action,
        WidgetCapabilityGestureContext? gestureContext = null) =>
        IsAccepted(AdmitAction(action, gestureContext));

    private static bool IsAccepted(WidgetOperationAdmission admission) => admission is not (
        WidgetOperationAdmission.RejectedInactive or WidgetOperationAdmission.RejectedCapacity);

    private static bool CanCoalesceSliderChange(
        WidgetActionEvent previous,
        WidgetActionEvent current) =>
        previous.RequestedValue is not null && current.RequestedValue is not null &&
        string.Equals(previous.ActionId, current.ActionId, StringComparison.Ordinal) &&
        string.Equals(previous.SourceElementId, current.SourceElementId, StringComparison.Ordinal) &&
        string.Equals(previous.InputScopeId, current.InputScopeId, StringComparison.Ordinal);

    private static bool HasPendingDiscreteAction(
        ActionQueueState queue,
        WidgetActionEvent action, WidgetActionExecutionBinding? execution)
    {
        for (var node = queue.Pending.First; node is not null; node = node.Next)
            if (IsSameDiscreteAction(node.Value.Action, action) && Equals(node.Value.Execution?.Identity, execution?.Identity)) return true;
        return false;
    }

    private static bool IsSameDiscreteAction(
        WidgetActionEvent previous,
        WidgetActionEvent current) =>
        previous.RequestedValue is null && current.RequestedValue is null &&
        string.Equals(previous.ActionId, current.ActionId, StringComparison.Ordinal) &&
        string.Equals(previous.SourceElementId, current.SourceElementId, StringComparison.Ordinal) &&
        string.Equals(previous.InputScopeId, current.InputScopeId, StringComparison.Ordinal) &&
        previous.ControllerButton == current.ControllerButton;

    private async Task ConsumeActionsAsync(ActionQueueState queue)
    {
        try
        {
            while (true)
            {
                await queue.Available.WaitAsync(queue.Lifetime).ConfigureAwait(false);
                QueuedAction? queued;
                lock (_actionQueueLock)
                {
                    if (queue.Pending.First is not { } first) continue;
                    queued = first.Value;
                    queue.Pending.RemoveFirst();
                    queue.Active = queued;
                }

                var executionId = Interlocked.Increment(ref _actionExecutionSequence);
                if (executionId <= 0)
                    throw new InvalidOperationException("Action execution identity exhausted.");
                var actionInvocation = new WidgetActionInvocationState(executionId);
                ObserveActionDiagnostic(queued.Action, "dequeue", "started");
                WidgetActionExecutionOutcome outcome;
                Exception? failure = null;
                var stop = false;
                try
                {
                    using (WidgetCapabilityInvocationContext.Enter(queued.GestureContext))
                    using (WidgetActionInvocationContext.Enter(actionInvocation))
                    {
                        if (queued.Execution is { } execution)
                            await execution.Invoke(queued.Action, queue.Lifetime).ConfigureAwait(false);
                        else await OnActionAsync(queued.Action, queue.Lifetime).ConfigureAwait(false);
                    }
                    await actionInvocation.Seal().WaitAsync(queue.Lifetime).ConfigureAwait(false);
                    outcome = WidgetActionExecutionOutcome.Succeeded;
                }
                catch (OperationCanceledException) when (queue.Lifetime.IsCancellationRequested)
                {
                    _ = actionInvocation.Seal();
                    outcome = WidgetActionExecutionOutcome.Canceled;
                    stop = true;
                }
                catch (Exception exception)
                {
                    _ = actionInvocation.Seal();
                    outcome = WidgetActionExecutionOutcome.Failed;
                    failure = exception;
                }
                ObserveActionDiagnostic(queued.Action, "terminal", outcome switch
                {
                    WidgetActionExecutionOutcome.Succeeded => actionInvocation.DiagnosticOutcome,
                    WidgetActionExecutionOutcome.Canceled => "canceled",
                    _ => "failed",
                });
                if (actionInvocation.HadHostEffectRequest)
                    ReportActionTerminal(new WidgetActionExecutionTerminal(executionId, outcome));
                if (failure is not null) ReportActionFailure(queued.Action, failure);
                // A test barrier must include terminal diagnostics and failures.
                lock (_actionQueueLock)
                {
                    if (ReferenceEquals(queue.Active, queued)) queue.Active = null;
                }
                if (stop) return;
            }
        }
        catch (OperationCanceledException) when (queue.Lifetime.IsCancellationRequested)
        {
        }
        finally
        {
            List<WidgetActionEvent> canceled = [];
            lock (_actionQueueLock)
            {
                canceled.AddRange(queue.Pending.Select(item => item.Action));
                queue.Pending.Clear();
                if (ReferenceEquals(_actionQueue, queue)) _actionQueue = null;
            }
            foreach (var action in canceled)
                ObserveActionDiagnostic(action, "terminal", "canceled");
            queue.Available.Dispose();
            queue.Completion.TrySetResult();
        }
    }

    private async Task DrainActionQueueAsync(
        CancellationToken lifetime,
        CancellationToken cancellationToken)
    {
        Task? completion = null;
        lock (_actionQueueLock)
        {
            if (_actionQueue?.Lifetime == lifetime) completion = _actionQueue.Completion.Task;
        }
        if (completion is not null)
            await completion.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void ReportActionFailure(WidgetActionEvent action, Exception exception)
    {
        var diagnosticAction = action with { CommittedText = null };
        InvokeFailureHandlers(ActionFailed, new WidgetActionFailedEventArgs(diagnosticAction, exception));

    }

    private void ReportActionTerminal(WidgetActionExecutionTerminal terminal)
    {
        var handlers = ActionTerminated?.GetInvocationList();
        if (handlers is null) return;
        foreach (var candidate in handlers)
        {
            try { ((EventHandler<WidgetActionExecutionTerminal>)candidate)(this, terminal); }
            catch { }
        }
    }

    private static string AdmissionCode(WidgetOperationAdmission admission) => admission switch
    {
        WidgetOperationAdmission.Enqueued => "enqueued",
        WidgetOperationAdmission.Replaced => "replaced",
        WidgetOperationAdmission.Joined => "joined",
        WidgetOperationAdmission.RejectedInactive => "rejected-inactive",
        WidgetOperationAdmission.RejectedCapacity => "rejected-capacity",
        _ => "unknown",
    };

    private void ObserveActionDiagnostic(WidgetActionEvent action, string stage, string code, bool recorded = false)
    {
        if (!recorded) PreviewActionTrace?.Invoke(stage, code);
        // Diagnostics retain correlation metadata but never receive text-entry
        // contents. The widget action callback remains the sole consumer of a
        // committed value.
        try { OnActionDiagnostic(action with { CommittedText = null }, stage, code); }
        catch { }
    }

    private void InvokeFailureHandlers<T>(EventHandler<T>? handler, T args)
    {
        var handlers = handler?.GetInvocationList();
        if (handlers is null) return;
        foreach (var candidate in handlers)
        {
            try
            {
                ((EventHandler<T>)candidate)(this, args);
            }
            catch
            {
                // An observer cannot terminate the serial action consumer.
            }
        }
    }
}
