namespace WidgetRail.WidgetSdk;

public abstract partial class Widget
{
    private Lock? _stateOwner;
    private int _stateDepth;
    private bool _stateDirty;

    /// <summary>
    /// Serialize a short synchronous read or edit across models and fields.
    /// Use the same scope around render reads, callbacks and admission of
    /// replacement work. Never await, do I/O or wait for another task inside.
    /// Invalidations by this thread are combined until the outermost exit.
    /// </summary>
    protected WidgetStateScope EnterState()
    {
        var owner = LazyInitializer.EnsureInitialized(ref _stateOwner);
        owner.Enter();
        return new(this, ++_stateDepth);
    }

    /// <summary>
    /// Check currency after acquiring state. A change accepted at this point
    /// finishes before a replacement admitted through the same state owner.
    /// Check domain identity before mutating and return true for a change.
    /// Cancellation after acceptance cannot undo a mutation.
    /// </summary>
    protected bool TryCommitState(WidgetOperationContext context, Func<bool> change)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(change);
        using var state = EnterState();
        if (!context.IsCurrent || !change()) return false;
        Invalidate();
        return true;
    }

    internal void LeaveState(int depth)
    {
        if (!_stateOwner!.IsHeldByCurrentThread || _stateDepth != depth)
            throw new InvalidOperationException("Dispose state scopes in reverse order on the entering thread.");
        var publish = --_stateDepth == 0 && _stateDirty;
        if (publish) _stateDirty = false;
        _stateOwner.Exit();
        if (publish) Invalidate();
    }
}

/// <summary>
/// A stack-only state lease. Dispose with using. Already committed edits
/// publish even on exceptional exit. Use one immutable model for rollback
/// when computing the replacement throws.
/// </summary>
public ref struct WidgetStateScope
{
    private Widget? _widget;
    private readonly int _depth;
    internal WidgetStateScope(Widget widget, int depth) => (_widget, _depth) = (widget, depth);

    public void Dispose()
    {
        var widget = _widget;
        _widget = null;
        widget?.LeaveState(_depth);
    }
}
