using PresentationSession = WidgetRail.WidgetPresentationSession.WidgetPresentationSession;
using Microsoft.UI.Dispatching;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using System.Runtime.CompilerServices;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetUi.State.Collections;

namespace WidgetRail.OverlayFrontend.WinUI.Collections;

internal sealed record WidgetIndexedRow(IndexedCollectionItem Item, WidgetPresentationIndexedLease Lease,
    WidgetIndexedRows Owner)
{
    internal IReadOnlyList<WidgetStaticArtworkPaint>? RetainedArtwork { get; init; }
}

/// <summary>Maps native range demand to explicitly owned sandboxed widget data.</summary>
internal sealed partial class WidgetIndexedRows : IAsyncDisposable
{
    private sealed record SourcePresentation(WidgetPresentationBinding Binding, ViewNode Collection)
    { internal WidgetPresentationFrame Frame => Binding.Frame; }
    private readonly PresentationSession session;
    private readonly DispatcherQueue dispatcher;
    private static readonly ConditionalWeakTable<PresentationSession, SemaphoreSlim> Admissions = new();
    internal static SemaphoreSlim ProviderAdmission(PresentationSession session)=>Admissions.GetValue(session,owner=>new(owner.MaximumConcurrentIndexedRequests,owner.MaximumConcurrentIndexedRequests));
    private readonly SemaphoreSlim admission;
    private SourcePresentation presentation;
    internal IndexedItemsSource<WidgetIndexedRow> Items { get; }
    internal PresentationSession Session => session;
    internal WidgetPresentationBinding Presentation => Volatile.Read(ref presentation).Binding;
    internal WidgetPresentationFrame Frame => Presentation.Frame;
    internal string ActiveScope => Presentation.Scope;
    internal ViewNode Declaration => Volatile.Read(ref presentation).Collection;
    // The session retires range authority before its publication reaches the UI
    // dispatcher. Keep the old frame's paint until that already-accepted frame
    // commits; this does not make its old actions or artwork requests current.
    internal bool HasPendingPresentation
    {
        get
        {
            var current = Presentation;
            var state = session.GetState(current.Frame.Authority.WidgetId);
            return !lifetime.IsCancellationRequested && IsPresentationActive && current.IsCurrent &&
                state is { Failure: null, LastGood: { } next } &&
                SameOwner(current.Frame.Authority, next.Authority) &&
                next.Authority.SnapshotSequence > current.Frame.Authority.SnapshotSequence;
        }
    }

    internal Action<Exception>? Failed { get; set; }
    internal Task? Entrance { get; init; }
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource activity = new();
    internal bool IsPresentationActive => Items.IsPresentationActive;
    internal async Task SetPresentationActiveAsync(bool active)
    {
        if (Items.IsPresentationActive == active) return;
        if (!active)
        {
            activity.Cancel();
            var drain = Items.SetPresentationActiveAsync(false);
            if (continuation is { } pending) await pending;
            await drain;
        }
        else
        {
            activity.Dispose(); activity = new();
            ContinuationFailed = false;
            await Items.SetPresentationActiveAsync(true);
        }
    }
    private TaskCompletionSource? continuationPublication;
    private Task? continuation;
    private long continuationRevision;
    private int emptyContinuations;
    internal bool ContinuationFailed { get; private set; }
    internal bool ContinuationPaused { get; private set; }
    internal event Action? DiscoveryChanged;
    internal event Action? StylesChanged;

    internal WidgetIndexedRows(PresentationSession session, WidgetPresentationFrame frame, ViewNode collection, DispatcherQueue dispatcher)
        : this(session, WidgetPresentationBinding.ForMain(frame), collection, dispatcher) { }
    internal bool CanUpdate(WidgetPresentationFrame frame, ViewNode collection) => CanUpdate(WidgetPresentationBinding.ForMain(frame), collection);
    internal void Update(WidgetPresentationFrame frame, ViewNode collection) => Update(WidgetPresentationBinding.ForMain(frame), collection);

    internal WidgetIndexedRows(PresentationSession session, WidgetPresentationBinding binding, ViewNode collection,
        DispatcherQueue dispatcher)
    {
        this.session = session;
        this.dispatcher = dispatcher;
        if (session.MaximumConcurrentIndexedRequests < 1) throw new InvalidOperationException("The session has no indexed provider capacity.");
        admission = ProviderAdmission(session);
        var source = collection.IndexedCollection ?? throw new ArgumentException("Missing indexed source.", nameof(collection));
        var frame = binding.Frame;
        presentation = new(binding, collection);
        Items = new(new(new(frame.Authority.RuntimeGeneration, frame.Authority.WidgetInstanceId, collection.Id), source.QueryGeneration),
            source.Count, dispatcher, ReadAsync, contentRevision: source.ContentRevision);
        if (source.Discovery is not null)
        {
            Items.CanLoadMore = () => Declaration.IndexedCollection?.Discovery is
                { HasMore: true, Status: DiscoveredCollectionStatus.Ready } && !ContinuationFailed && !ContinuationPaused && continuation is not { IsCompleted: false };
            Items.LoadMore = token => ContinueAsync(false, token);
        }
    }

    internal bool CanUpdate(WidgetPresentationBinding binding, ViewNode collection)
    {
        var previous = presentation;
        var source = previous.Collection.IndexedCollection!;
        return previous.Binding.SameSurface(binding) && previous.Collection.Id == collection.Id &&
            collection.IndexedCollection is { } next && next.SourceId == source.SourceId &&
            (next.Discovery is null) == (source.Discovery is null) &&
            next.QueryGeneration == source.QueryGeneration &&
            (next.Discovery is not null ? IndexedCollectionContract.RetainsPrefix(next, source) :
                IndexedCollectionContract.RetainsPrefix(next, source) ||
                next.Count == source.Count && next.ContentRevision >= source.ContentRevision);
    }

    internal void Update(WidgetPresentationBinding binding, ViewNode collection)
    {
        if (!CanUpdate(binding, collection)) throw new InvalidOperationException("The indexed query requires a new native source.");
        var appearanceOnly = binding.IsAppearanceUpdateOf(presentation.Binding) && ReferenceEquals(collection, presentation.Collection);
        Volatile.Write(ref presentation, new(binding, collection));
        if (appearanceOnly) return;
        Items.RefreshContent(collection.IndexedCollection!.ContentRevision);
        Items.Append(collection.IndexedCollection.Count);
        Items.RetryFailedPages();
        if (collection.IndexedCollection.Discovery is { Status: not DiscoveredCollectionStatus.Loading } next && next.Revision > continuationRevision)
            continuationPublication?.TrySetResult();
    }

    internal IndexedOccurrenceMove? SingleMove(WidgetPresentationBinding binding, ViewNode collection)
    {
        if (!presentation.Binding.SameInput(binding) || Frame.Authority.WorkerRun != binding.Frame.Authority.WorkerRun ||
            Declaration.Id != collection.Id || Declaration.IndexedGroups != null || collection.IndexedGroups != null ||
            Declaration.IndexedCollection is not { Discovery:null, EndFollowingEpoch:null } prior ||
            collection.IndexedCollection is not { Discovery:null, EndFollowingEpoch:null } next ||
            next.SourceId != prior.SourceId || next.Count != prior.Count || next.QueryGeneration <= prior.QueryGeneration)
            return null;
        var move = Declaration.IndexedOccurrenceKeys is { } before && collection.IndexedOccurrenceKeys is { } after
            ? IndexedOccurrenceMove.Detect(before, after, key => key)
            : next.QueryGeneration - 1 == prior.QueryGeneration ? next.Move : null;
        return move != null && Items.CanMove(move) ? move : null;
    }

    internal void ApplyMove(WidgetPresentationBinding binding, ViewNode collection, IndexedOccurrenceMove move)
    {
        var next = collection.IndexedCollection!;
        Volatile.Write(ref presentation, new(binding, collection));
        Items.MoveOccurrence(Items.Query with { Generation = next.QueryGeneration }, next.ContentRevision, move);
    }

    internal bool CanRebaseWindow(WidgetPresentationBinding binding, ViewNode collection) =>
        presentation.Binding.SameInput(binding) && Frame.Authority.WorkerRun == binding.Frame.Authority.WorkerRun &&
        Declaration.Id == collection.Id && Declaration.IndexedGroups is null && collection.IndexedGroups is null &&
        Declaration.IndexedCollection is { Discovery: null } previous &&
        collection.IndexedCollection is { Discovery: null } next && next.SourceId == previous.SourceId &&
        next.QueryGeneration > previous.QueryGeneration &&
        Declaration.IndexedOccurrenceKeys is { } before && collection.IndexedOccurrenceKeys is { } after &&
        IndexedItemsSource<WidgetIndexedRow>.CanRebaseWindow(before, after);

    internal void RebaseWindow(WidgetPresentationBinding binding, ViewNode collection, PreparedIndexedWindow<WidgetIndexedRow>? prepared = null)
    {
        if (!CanRebaseWindow(binding, collection)) throw new InvalidOperationException("The indexed window cannot retain its rows.");
        var before = Declaration.IndexedOccurrenceKeys!;
        var next = collection.IndexedCollection!;
        prepared?.Validate(Items.Query with { Generation = next.QueryGeneration },next.ContentRevision,collection.IndexedOccurrenceKeys!,Items.PageSize);
        if (prepared is not null && prepared.Ranges.Any(range => range.Items.Any(item => !item.Value.Lease.IsCurrent)))
            throw new OperationCanceledException("Prepared window authority retired before commit.");
        Volatile.Write(ref presentation, new(binding, collection));
        Items.RebaseWindow(Items.Query with { Generation = next.QueryGeneration }, next.ContentRevision,
            before, collection.IndexedOccurrenceKeys!, prepared);
    }

    internal Task ContinueAsync(bool retry = false, CancellationToken cancellationToken = default)
    {
        if (!IsPresentationActive) return Task.CompletedTask;
        if (continuation is { IsCompleted: false }) return continuation;
        return continuation = ContinueCoreAsync(retry, cancellationToken);
    }
    private async Task ContinueCoreAsync(bool retry, CancellationToken cancellationToken)
    {
        if (ContinuationPaused && !retry) return;
        if (retry) { ContinuationPaused = false; emptyContinuations = 0; }
        ContinuationFailed = false;
        var activeToken = activity.Token;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token, activeToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(35));
        var current = presentation;
        var source = current.Collection.IndexedCollection!;
        if (source.Discovery is not { HasMore: true }) return;
        var frame = session.GetState(current.Frame.Authority.WidgetId)?.LastGood ?? current.Frame;
        var publication = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        continuationRevision = source.Discovery.Revision;
        continuationPublication = publication;
        try
        {
            await admission.WaitAsync(cancellation.Token);
            try
            {
                frame = session.GetState(current.Frame.Authority.WidgetId)?.LastGood ?? frame;
                if (!SameOwner(current.Frame.Authority, frame.Authority)) throw new OperationCanceledException("Indexed widget owner changed.");
                if (current.Binding.Selection is { } selected)
                {
                    var projected = session.ResolvePinnedProjection(frame, current.Binding.PinnedLayoutId!);
                    await session.ContinuePinnedDiscoveredCollectionAsync(selected, projected, current.Collection.Id, source, retry, cancellation.Token);
                }
                else await session.ContinueDiscoveredCollectionAsync(frame.Authority, current.Collection.Id, source, retry, cancellation.Token);
            }
            finally { admission.Release(); }
            if (Declaration.IndexedCollection?.Discovery is { } next && next.Revision > source.Discovery.Revision && next.Status != DiscoveredCollectionStatus.Loading)
                publication.TrySetResult();
            await publication.Task.WaitAsync(cancellation.Token);
            if (Items.Count == source.Count && Declaration.IndexedCollection?.Discovery is
                { HasMore: true, Status: DiscoveredCollectionStatus.Ready })
            {
                // Native underfill demand must not consume unlimited provider
                // quota across filtered/duplicate-only pages with no new rows.
                ContinuationPaused = ++emptyContinuations >= 4;
            }
            else emptyContinuations = 0;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested || activeToken.IsCancellationRequested || cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        { ContinuationFailed = true; }
        finally
        {
            if (ReferenceEquals(continuationPublication, publication)) continuationPublication = null;
            if (!lifetime.IsCancellationRequested && !activeToken.IsCancellationRequested) DiscoveryChanged?.Invoke();
        }
    }

    internal async Task<int?> LocateAsync(string key, CancellationToken token)
    {
        var captured = Volatile.Read(ref presentation);
        var query = captured.Collection.IndexedCollection!;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token, activity.Token);
        await admission.WaitAsync(cancellation.Token).ConfigureAwait(false);
        try
        {
            var frame = session.GetState(captured.Frame.Authority.WidgetId)?.LastGood ?? captured.Frame;
            if (!captured.Binding.IsCurrent || !SameOwner(captured.Frame.Authority, frame.Authority)) throw new OperationCanceledException("Lookup owner retired.");
            var result = await session.LocateIndexedItemAsync(frame.Authority, captured.Collection.Id, query, key,
                captured.Binding.PinnedLayoutId, cancellation.Token).ConfigureAwait(false);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!captured.Binding.IsCurrent || Declaration.IndexedCollection != query) throw new OperationCanceledException("Lookup query retired.");
            return result;
        }
        finally { admission.Release(); }
    }

    private async Task<IndexedRangeResult<WidgetIndexedRow>> ReadAsync(IndexedRangeRequest request, CancellationToken cancellation)
    {
        var current = Volatile.Read(ref presentation);
        return await ReadAsync(current,request,cancellation).ConfigureAwait(false);
    }

    private async Task<IndexedRangeResult<WidgetIndexedRow>> ReadAsync(SourcePresentation current, IndexedRangeRequest request, CancellationToken cancellation)
    {
        var source = current.Collection.IndexedCollection!;
        if (source.QueryGeneration != request.Query.Generation || source.ContentRevision != request.ContentRevision)
            throw new OperationCanceledException("Indexed query or content changed before admission.");
        // The UI may not have applied an unrelated parent revision yet. Data is
        // query-owned; input still carries the exact frame actually displayed.
        var frame = session.GetState(current.Frame.Authority.WidgetId)?.LastGood ?? current.Frame;
        if (!SameOwner(current.Frame.Authority, frame.Authority)) throw new OperationCanceledException("Indexed widget owner changed.");
        WidgetPresentationIndexedLease lease;
        await admission.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            // Admission can wait behind artwork. Resolve the newest unchanged
            // query after that wait, without changing input's displayed frame.
            frame = session.GetState(current.Frame.Authority.WidgetId)?.LastGood ?? frame;
            if (!SameOwner(current.Frame.Authority, frame.Authority)) throw new OperationCanceledException("Indexed widget owner changed.");
            if (!current.Binding.IsCurrent) throw new OperationCanceledException("Pinned selection retired before range admission.");
            lease = await session.AcquireIndexedRangeAsync(frame.Authority, current.Collection.Id, source,
                request.StartIndex, request.Count, current.Binding.PinnedLayoutId, cancellationToken: cancellation).ConfigureAwait(false);
        }
        finally { admission.Release(); }
        try
        {
            // Fetch while the section slides. Publishing a range synchronously
            // materializes native rows. Never hold provider capacity or trust
            // an old lease across the wait for the incoming view to settle.
            if (Entrance is { IsCompleted: false } entrance)
                await entrance.WaitAsync(cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (!lease.IsCurrent || !current.Binding.IsCurrent) throw new OperationCanceledException("Indexed rows retired before native admission.");
            // The lease owns this subscription; the source does not retain old
            // leases after page eviction. Dispatch style-only notifications, not
            // collection Reset/reacquisition or provider ContentRevision changes.
            lease.RenderStylesChanged += (_, _) => ItemsDispatcherStylesChanged();
            // Backgrounding can retire the worker lease without changing the
            // widget's query or content revision. Keep the drawn rows until
            // their demanded replacement arrives, but never reuse retired input.
            return new(request.Query, request.RequestId, request.StartIndex,
                lease.Range.Items.Select(item => new KeyedCollectionItem<WidgetIndexedRow>(item.Key, new(item, lease, this))).ToArray(),
                request.ContentRevision, lease, () => lease.IsCurrent);
        }
        catch { await lease.DisposeAsync().ConfigureAwait(false); throw; }
    }

    private void ItemsDispatcherStylesChanged() => dispatcher.TryEnqueue(() =>
    {
        if (!lifetime.IsCancellationRequested) StylesChanged?.Invoke();
    });

    internal async Task<WidgetArtworkSource?> ResolveArtworkAsync(WidgetIndexedRow row, string handle, CancellationToken cancellation, bool allowFileSource = true)
    {
        // A recycled native template can finish binding a retained row after its
        // query has retired. It may keep its pixels, but cannot start new work
        // through the retired owner's (already disposed) cancellation sources.
        if (lifetime.IsCancellationRequested || !row.Lease.IsCurrent) return null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, activity.Token, lifetime.Token);
        await admission.WaitAsync(linked.Token).ConfigureAwait(false);
        try { return allowFileSource
            ? await row.Lease.ResolveArtworkSourceAsync(row.Item.Key, handle, linked.Token).ConfigureAwait(false)
            : await row.Lease.ResolveArtworkAsync(row.Item.Key, handle, linked.Token).ConfigureAwait(false); }
        finally { admission.Release(); }
    }

    internal static bool SameOwner(WidgetPresentationAuthority first, WidgetPresentationAuthority second) =>
        first.WidgetId == second.WidgetId && first.WidgetInstanceId == second.WidgetInstanceId &&
        first.RuntimeGeneration == second.RuntimeGeneration && first.PresentationGeneration == second.PresentationGeneration &&
        first.SessionGeneration == second.SessionGeneration;

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        if (continuation is not null) await continuation;
        await Items.DisposeAsync();
        lifetime.Dispose();
        activity.Dispose();
    }
}
