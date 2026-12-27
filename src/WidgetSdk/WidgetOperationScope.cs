namespace WidgetRail.WidgetSdk;

/// <summary>
/// Immutable owners for an invocation. Pass a single route or selection token
/// directly, or combine dependencies when losing any one makes the work stale.
/// The SDK owns linked registrations for the duration of the admitted work.
/// </summary>
public readonly struct WidgetOperationScope
{
    private readonly CancellationToken _first;
    private readonly CancellationToken[]? _additional;

    private WidgetOperationScope(CancellationToken first, CancellationToken[]? additional) =>
        (_first, _additional) = (first, additional);

    public static implicit operator WidgetOperationScope(CancellationToken token) => new(token, null);

    public static WidgetOperationScope Combine(CancellationToken first, CancellationToken second,
        params ReadOnlySpan<CancellationToken> others)
    {
        var additional = new CancellationToken[others.Length + 1];
        additional[0] = second;
        others.CopyTo(additional.AsSpan(1));
        return new(first, additional);
    }

    public bool IsCancellationRequested
    {
        get
        {
            if (_first.IsCancellationRequested) return true;
            if (_additional is not null)
                foreach (var token in _additional)
                    if (token.IsCancellationRequested) return true;
            return false;
        }
    }

    internal bool SameOwners(WidgetOperationScope other) =>
        _first == other._first && _additional.AsSpan().SequenceEqual(other._additional);

    internal CancellationTokenSource Link(CancellationToken lifetime)
    {
        if (_additional == null)
            return _first.CanBeCanceled && _first != lifetime
                ? CancellationTokenSource.CreateLinkedTokenSource(lifetime, _first)
                : CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        return CancellationTokenSource.CreateLinkedTokenSource([lifetime, _first, .. _additional]);
    }
}
