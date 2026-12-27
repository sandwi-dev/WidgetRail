using WidgetRail.WidgetProtocol;

namespace WidgetRail.WidgetSdk;

/// <summary>Immutable query values and item values must be safe to read concurrently.</summary>
public sealed record WidgetIndexedCollectionOptions<TQuery, TItem> where TQuery : notnull where TItem : notnull
{
    public required Func<TQuery, int, int, CancellationToken, ValueTask<IReadOnlyList<TItem>>> ReadRange { get; init; }
    public required Func<TItem, WidgetCollectionItemKey> ItemKey { get; init; }
    /// <summary>Pure item declaration, evaluated only for demanded rows using the captured query.</summary>
    public required Func<TQuery, TItem, WidgetIndexedItemContext, WidgetElement> RenderItem { get; init; }
    /// <summary>Handles a local row action using the immutable query/item captured for that row.</summary>
    public required Func<TQuery, TItem, WidgetActionEvent, CancellationToken, ValueTask> OnAction { get; init; }
    /// <summary>Resolves opaque artwork declared by this row; HTTPS images remain host-owned.</summary>
    public Func<TQuery, TItem, WidgetArtworkHandle, CancellationToken, ValueTask<WidgetEncodedArtwork?>>? ResolveArtwork { get; init; }
    /// <summary>Optional file-or-byte resolver; existing byte resolution remains the fallback.</summary>
    public Func<TQuery, TItem, WidgetArtworkHandle, CancellationToken, ValueTask<WidgetArtworkSource?>>? ResolveArtworkSource { get; init; }
    /// <summary>Opt-in complete ordered unique occurrence keys for local queries of at most 512 items.
    /// Preserve occurrence keys across insertions/removals/reordering. Membership changes still require PublishQuery.
    /// Return null for queries that do not opt in. The host retains surviving focus and viewport; this never authorizes stale row actions.</summary>
    public Func<TQuery, IReadOnlyList<WidgetCollectionItemKey>?>? OccurrenceKeys { get; init; }
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Opt into bounded framework-owned selection; ordinary activation is unchanged until BeginSelection.</summary>
    public bool EnableSelection { get; init; }
    /// <summary>Keep an already-at-end viewport at the end during content refresh. New queries reset the domain; loaded collections can preserve it across explicit semantic continuity.</summary>
    public bool FollowEnd { get; init; }
    internal bool SupportsViewportRecovery { get; init; }
    internal bool RetainsAppendedPrefix { get; init; }
    internal bool ObservesBoundaries { get; init; }
    /// <summary>Locate a surviving occurrence in this immutable finite query, without fetching or rendering the full collection.</summary>
    public Func<TQuery, WidgetCollectionItemKey, CancellationToken, ValueTask<int?>>? FindIndex { get; init; }
}

public sealed class WidgetIndexedItemContext
{
    private readonly WidgetIdScope ids;
    public int Index { get; }
    public WidgetCollectionItemKey Key { get; }
    internal WidgetIndexedItemContext(string sourceId, string collectionId, int index, WidgetCollectionItemKey key)
    {
        Index = index; Key = key;
        // All components are validated identifiers, which cannot contain the separator.
        ids = WidgetIds.Scope(WidgetIds.Scope("indexed").KeyedId("item", sourceId + "|" + collectionId + "|" + key.Value));
    }
    /// <summary>Stable item-scoped ID, independent of its position or realization.</summary>
    public string Id(string name) => ids.Id(name);
}

internal interface IWidgetIndexedCollection
{
    IndexedCollectionDescriptor Descriptor { get; }
    ValueTask<WidgetIndexedRead> ReadAsync(IndexedCollectionRangeRequest request, CancellationToken cancellationToken);
    ValueTask<int?> LocateAsync(IndexedCollectionRangeRequest request, CancellationToken cancellationToken) => throw new NotSupportedException("This source does not support key lookup.");
    ValueTask<IndexedViewportRecoveryResult?> ControlViewportAsync(IndexedCollectionRangeRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromException<IndexedViewportRecoveryResult?>(new NotSupportedException("This source does not support viewport feedback."));
    ValueTask ContinueAsync(IndexedCollectionRangeRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromException(new InvalidOperationException("This source is a complete indexed query."));
}

/// <summary>
/// A registered exact-count source. Publishing a query changes membership/order;
/// updating content preserves all keys and their positions. Neither method renders
/// every item. Widget data/provider code stays in the worker process.
/// </summary>
public sealed partial class WidgetIndexedCollection<TQuery, TItem> : IWidgetIndexedCollection where TQuery : notnull where TItem : notnull
{
    private sealed class Query(TQuery value, IndexedCollectionDescriptor descriptor, CancellationTokenSource lifetime, IReadOnlyList<string>? keys = null)
    {
        internal IReadOnlyList<string>? Keys { get; } = keys;
        internal TQuery Value { get; } = value;
        internal IndexedCollectionDescriptor Descriptor { get; set; } = descriptor;
        internal CancellationTokenSource Lifetime { get; } = lifetime;
    }
    private readonly object gate = new();
    private readonly WidgetIndexedCollectionOptions<TQuery, TItem> options;
    private readonly Action changed;
    private readonly CancellationToken widgetLifetime;
    private Query current;
    private int activeLoads;

    internal WidgetIndexedCollection(string sourceId, TQuery query, int count,
        WidgetIndexedCollectionOptions<TQuery, TItem> options, Action changed, CancellationToken widgetLifetime)
    {
        StableIdentifier.Validate(sourceId, nameof(sourceId));
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.ReadRange);
        ArgumentNullException.ThrowIfNull(options.ItemKey);
        ArgumentNullException.ThrowIfNull(options.RenderItem);
        ArgumentNullException.ThrowIfNull(options.OnAction);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (options.ReadTimeout < TimeSpan.FromMilliseconds(100) || options.ReadTimeout > TimeSpan.FromSeconds(30))
            throw new ArgumentOutOfRangeException(nameof(options.ReadTimeout));
        this.options = options; this.changed = changed; this.widgetLifetime = widgetLifetime;
        current = new(query, new IndexedCollectionDescriptor(sourceId, 1, 0, count) { CanLocateItems = options.FindIndex is not null, EndFollowingEpoch = options.FollowEnd ? 1 : null,
            CanRecoverViewport = options.SupportsViewportRecovery, ObservesBoundaries=options.ObservesBoundaries,
            RetainsAppendedPrefix = options.RetainsAppendedPrefix && count <= IndexedCollectionLimits.MaximumContinuityItems }, new(), CaptureKeys(query, count));
    }

    private IReadOnlyList<string>? CaptureKeys(TQuery query, int count)
    {
        if (options.OccurrenceKeys is not { } getKeys) return null;
        var keys = getKeys(query);
        if (keys is null) return null; // This query does not opt into continuity.
        if (keys.Count != count || count > IndexedCollectionLimits.MaximumContinuityItems)
            throw new ArgumentException("Continuity requires all occurrence keys within its 512-item bound.");
        var frozen = Array.AsReadOnly(keys.Select(key => key.Value).ToArray());
        IndexedCollectionContract.ValidateOccurrenceKeys(frozen, new("validation", 0, 0, count));
        return frozen;
    }

    internal (IndexedCollectionDescriptor Source, IReadOnlyList<string>? Keys) CaptureDeclaration()
    { lock (gate) return (current.Descriptor, current.Keys); }

    internal (IndexedCollectionDescriptor Source, IReadOnlyList<string>? Keys, IndexedCollectionSelection? Selection) CaptureSelectableDeclaration()
    { lock (gate) return (current.Descriptor, current.Keys, SelectionLocked()); }

    public IndexedCollectionDescriptor Descriptor { get { lock (gate) return current.Descriptor; } }

    /// <summary>Creates a logical target without realizing a row. The host checks its occurrence key before focusing.</summary>
    public IndexedCollectionFocusTarget FocusTarget(string collectionId, WidgetCollectionItemKey key, int index)
    {
        var source = Descriptor;
        var target = new IndexedCollectionFocusTarget(collectionId, source.SourceId, source.QueryGeneration, key.Value, index);
        IndexedCollectionContract.ValidateFocusTarget(target, collectionId, source);
        return target;
    }

    /// <summary>Requests remembered/default collection entry, or an exact item in the current query.</summary>
    internal FocusGroupEntryRequest Enter(string collectionId, long requestId, IndexedCollectionFocusTarget? item = null)
    {
        StableIdentifier.Validate(collectionId, nameof(collectionId));
        if (requestId is <= 0 or > ProtocolConstants.MaximumFocusGroupEntryRequestId) throw new ArgumentOutOfRangeException(nameof(requestId));
        if (item is not null) IndexedCollectionContract.ValidateFocusTarget(item, collectionId, Descriptor);
        return new() { RequestId = requestId, GroupId = collectionId, IndexedItem = item };
    }

    public void PublishQuery(TQuery query, int count)
        => PublishQuery(query, count, null);

    /// <summary>Publish changed membership for the same logical filter/sort. The host may retain its current reader/focus or a nearby survivor; later user input still wins. Use PublishQuery for a different filter, search, account or navigation destination. Requires key lookup or bounded occurrence keys and protocol127.</summary>
    public void PublishRefresh(TQuery query,int count)
        =>PublishQuery(query,count,null,false,false,true);

    /// <summary>Reveals an exact occurrence without selecting it or moving focus. Issue once for a navigation event, not on every render.</summary>
    internal ScrollRevealRequest Reveal(string collectionId, long requestId, IndexedCollectionFocusTarget item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (requestId is <= 0 or > ProtocolConstants.MaximumFocusGroupEntryRequestId) throw new ArgumentOutOfRangeException(nameof(requestId));
        IndexedCollectionContract.ValidateFocusTarget(item, collectionId, Descriptor);
        return new(requestId, collectionId) { IndexedItem = item };
    }

    internal void PublishQuery(TQuery query, int count, DiscoveredCollectionState? discovery)
        => PublishQuery(query, count, discovery, false);

    internal bool PublishQuery(TQuery query, int count, DiscoveredCollectionState? discovery, bool preserveEndFollowing,
        bool appended = false, bool preserveView = false, Dictionary<WidgetCollectionItemKey, int?>? positions = null, IndexedOccurrenceMove? move = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var keys = CaptureKeys(query, count);
        Query previous;
        lock (gate)
        {
            widgetLifetime.ThrowIfCancellationRequested();
            previous = current;
            if(preserveView && options.FindIndex is null && (previous.Keys is null || keys is null))
                throw new InvalidOperationException("Query refresh continuity requires key lookup or complete bounded occurrence keys.");
            Dictionary<int, WidgetCollectionItemKey>? survivors = null;
            int? anchor = null;
            if (positions != null)
            {
                RequireSelection();
                survivors = [];
                foreach (var (oldIndex, key) in selectedKeys)
                {
                    if (!positions.TryGetValue(key, out var mapped)) return false;
                    if (mapped is not int index) continue;
                    if (keys != null && keys[index] != key.Value)
                        throw new ArgumentException("Remapped position does not match the new occurrence key.");
                    survivors.Add(index, key);
                    if (oldIndex == selectionAnchor) anchor = index;
                }
            }
            current = new(query, current.Descriptor with { QueryGeneration = checked(current.Descriptor.QueryGeneration + 1), ContentRevision = 0, Count = count, Discovery = discovery,
                Move = move,
                RefreshFromQuery=preserveView?current.Descriptor.RefreshFromQuery??current.Descriptor.QueryGeneration:null,
                RetainsAppendedPrefix = options.RetainsAppendedPrefix && count <= IndexedCollectionLimits.MaximumContinuityItems,
                ObservesBoundaries=options.ObservesBoundaries,
                EndFollowingPreviousQuery = preserveEndFollowing && appended && current.Descriptor.EndFollowingEpoch is not null ? current.Descriptor.EndFollowingPreviousQuery ?? current.Descriptor.QueryGeneration : null,
                EndFollowingEpoch = current.Descriptor.EndFollowingEpoch is { } epoch ? preserveEndFollowing ? epoch : checked(epoch + 1) : null }, new(), keys);
            ResetSelectionLocked(selectionActive);
            if (survivors != null)
            {
                foreach (var (index, key) in survivors)
                {
                    selectedIndices.Add(index);
                    selectedKeys.Add(index, key);
                }
                selectionAnchor = anchor;
            }
        }
        try { Retire(previous); }
        finally { changed(); }
        return true;
    }

    // Only the loaded adaptor may call this, after proving immutable context,
    // values and indices of the complete old prefix are unchanged.
    internal void AppendUnchangedPrefix(TQuery query, int count)
    {
        var keys = CaptureKeys(query, count);
        lock (gate)
        {
            widgetLifetime.ThrowIfCancellationRequested();
            if (!current.Descriptor.RetainsAppendedPrefix || count <= current.Descriptor.Count ||
                count > IndexedCollectionLimits.MaximumContinuityItems || keys is null ||
                current.Keys is not null && !current.Keys.SequenceEqual(keys.Take(current.Keys.Count)))
                throw new InvalidOperationException("The loaded prefix is not unchanged.");
            var descriptor = current.Descriptor with { Count = count };
            IndexedCollectionContract.ValidateDescriptor(descriptor);
            // Existing reads and actions keep their immutable captured snapshot.
            // Shared lifetime is retired on the next actual edit/reset.
            current = new(query, descriptor, current.Lifetime, keys);
        }
        changed();
    }

    private bool RetainsCapturedQuery(Query captured) => ReferenceEquals(current.Lifetime, captured.Lifetime) &&
        IndexedCollectionContract.RetainsPrefix(current.Descriptor, captured.Descriptor);

    internal void AppendPrefix(int count, DiscoveredCollectionState discovery)
    {
        lock (gate)
        {
            widgetLifetime.ThrowIfCancellationRequested();
            if (count < current.Descriptor.Count) throw new InvalidOperationException("A discovered prefix cannot remove history.");
            var next = current.Descriptor with { Count = count, Discovery = discovery };
            IndexedCollectionContract.ValidateDescriptor(next);
            current.Descriptor = next;
        }
        changed();
    }

    /// <summary>
    /// Refreshes item content without changing count, keys or ordering. Use
    /// PublishQuery for membership changes. Query values must be immutable.
    /// </summary>
    public void UpdateContent(TQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Query previous;
        lock (gate)
        {
            widgetLifetime.ThrowIfCancellationRequested();
            previous = current;
            var keys = CaptureKeys(query, current.Descriptor.Count);
            if ((current.Keys is null) != (keys is null) || current.Keys is { } previousKeys && !previousKeys.SequenceEqual(keys!))
                throw new InvalidOperationException("UpdateContent cannot change occurrence keys or order; use PublishQuery.");
            current = new(query, current.Descriptor with { ContentRevision = checked(current.Descriptor.ContentRevision + 1) }, new(), keys);
        }
        try { Retire(previous); }
        finally { changed(); }
    }

    private static void Retire(Query query)
    {
        try { query.Lifetime.Cancel(); }
        finally { query.Lifetime.Dispose(); }
    }

    async ValueTask<WidgetIndexedRead> IWidgetIndexedCollection.ReadAsync(IndexedCollectionRangeRequest request, CancellationToken cancellationToken)
    {
        IndexedCollectionContract.ValidateRequest(request);
        Query captured;
        CancellationTokenSource lifetime;
        lock (gate)
        {
            captured = current;
            if (request.Kind != IndexedCollectionRequestKind.Range || !IndexedCollectionContract.RetainsPrefix(captured.Descriptor, request.Source)) throw new InvalidOperationException("The indexed query has changed.");
            if (activeLoads >= 4) throw new InvalidOperationException("The indexed source read limit has been reached.");
            cancellationToken.ThrowIfCancellationRequested();
            widgetLifetime.ThrowIfCancellationRequested();
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, widgetLifetime, captured.Lifetime.Token);
            lifetime.CancelAfter(options.ReadTimeout);
            ++activeLoads;
        }
        var token = lifetime.Token;
        // Keep the slot until the actual provider operation terminates, even if a
        // cancelled/timed-out caller has stopped waiting. Never accumulate unbounded
        // background work from providers that ignore cancellation.
        var load = Task.Run(async () => await options.ReadRange(captured.Value, request.StartIndex, request.Count, token).ConfigureAwait(false), token);
        _ = load.ContinueWith(task =>
        {
            _ = task.Exception;
            lock (gate) --activeLoads;
            lifetime.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        IReadOnlyList<TItem> values;
        try { values = await load.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !widgetLifetime.IsCancellationRequested)
        {
            lock (gate)
                if (!RetainsCapturedQuery(captured)) throw new InvalidOperationException("The indexed query changed during loading.");
            throw new TimeoutException("The indexed source read timed out.");
        }
        if (values is null || values.Count != request.Count) throw new InvalidOperationException("An indexed reader must return exactly the requested range.");
        var copy = new TItem[request.Count];
        for (var index = 0; index < copy.Length; ++index) copy[index] = values[index];
        var result = new WidgetIndexedItemBinding[copy.Length];
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var nodeCount = 0;
        for (var index = 0; index < copy.Length; ++index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            widgetLifetime.ThrowIfCancellationRequested();
            lock (gate)
                if (!RetainsCapturedQuery(captured)) throw new InvalidOperationException("The indexed query changed during item rendering.");
            var item = copy[index];
            ArgumentNullException.ThrowIfNull(item);
            var key = options.ItemKey(item);
            StableIdentifier.Validate(key.Value, nameof(options.ItemKey));
            if (captured.Keys is { } order && order[request.StartIndex + index] != key.Value)
                throw new InvalidOperationException("Indexed reader returned an occurrence different from its declared order.");
            if (!keys.Add(key.Value)) throw new InvalidOperationException("Indexed ranges require unique occurrence keys.");
            var context = new WidgetIndexedItemContext(captured.Descriptor.SourceId, request.CollectionId, request.StartIndex + index, key);
            var element = options.RenderItem(captured.Value, item, context)
                ?? throw new InvalidOperationException("The indexed renderer returned no element.");
            var node = element.ToProtocolNode();
            if (node.Kind is not (ViewNodeKind.Button or ViewNodeKind.ActionSurface) ||
                node.VisibleWhen is not (null or ResponsiveVisibility.Always) ||
                node.CollectionItemKey is { } declared && declared != key.Value)
                throw new InvalidOperationException("Indexed item roots must be buttons/action surfaces with matching occurrence keys.");
            var declaration = new IndexedCollectionItem(key.Value,
                WidgetDeclarationSnapshot.Freeze(node with { CollectionItemKey = key.Value }, 1, ref nodeCount, indexed: true));
            result[index] = new(declaration,
                (action, token) => action.CollectionSelection is { } selection
                    ? ApplySelectionAsync(captured, context.Index, key, selection, token)
                    : options.OnAction(captured.Value, item, action, token),
                options.ResolveArtwork is { } resolver ? (handle, token) => resolver(captured.Value, item, handle, token) : null,
                options.ResolveArtworkSource is { } sourceResolver ? (handle, token) => sourceResolver(captured.Value, item, handle, token) : null);
        }
        cancellationToken.ThrowIfCancellationRequested();
        widgetLifetime.ThrowIfCancellationRequested();
        lock (gate)
            if (!RetainsCapturedQuery(captured)) throw new InvalidOperationException("The indexed query changed before publication.");
        return new(Array.AsReadOnly(result), nodeCount);
    }
}

/// <summary>Host-realized collection declaration. It never contains inline item trees.</summary>
public sealed record IndexedCollectionElement : ContainerElement
{
    internal IndexedCollectionElement(string id, IndexedCollectionDescriptor source, CollectionLayout layout,
        ScrollAxis axis, string accessibilityLabel, IReadOnlyList<string>? occurrenceKeys = null, IndexedCollectionSelection? selection = null) : base(id, [])
    {
        IndexedCollectionContract.ValidateDescriptor(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessibilityLabel);
        ArgumentNullException.ThrowIfNull(layout);
        if (!Enum.IsDefined(axis)) throw new ArgumentOutOfRangeException(nameof(axis));
        if (!Enum.IsDefined(layout.Kind) || !double.IsFinite(layout.EstimatedItemExtent) ||
            layout.EstimatedItemExtent < ProtocolConstants.MinimumVirtualCollectionItemExtent ||
            layout.EstimatedItemExtent > ProtocolConstants.MaximumVirtualCollectionItemExtent)
            throw new ArgumentOutOfRangeException(nameof(layout));
        if (layout.Kind == CollectionLayoutKind.AdaptiveGrid &&
            (axis != ScrollAxis.Vertical || layout.MinimumColumnWidth is not { } width || !double.IsFinite(width) ||
             width < ProtocolConstants.MinimumGridColumnWidth || width > ProtocolConstants.MaximumGridColumnWidth ||
             layout.MaximumColumns is < 1 or > ProtocolConstants.MaximumGridColumns))
            throw new ArgumentOutOfRangeException(nameof(layout));
        if (occurrenceKeys is not null) IndexedCollectionContract.ValidateOccurrenceKeys(occurrenceKeys, source);
        if (selection is not null) IndexedSelectionContract.Validate(selection, source);
        Selection = selection;
        OccurrenceKeys = occurrenceKeys;
        Source = source; Layout = layout; Axis = axis; AccessibilityLabel = accessibilityLabel;
    }
    public IndexedCollectionDescriptor Source { get; }
    internal IReadOnlyList<string>? OccurrenceKeys { get; }
    public IndexedCollectionSelection? Selection { get; }
    public CollectionLayout Layout { get; }
    public ScrollAxis Axis { get; }
    public string AccessibilityLabel { get; }
    public IReadOnlyList<IndexedCollectionGroup>? Groups { get; private init; }
    public IndexedCollectionBoundaries? Boundaries { get; private init; }
    public IndexedDirectionalEntryMode DirectionalEntryMode { get; private init; }
    public DirectionalScrollAnchor? DirectionalAnchor { get; private init; }
    public IndexedCollectionElement WithDirectionalAnchor(FocusAnchorPoint itemPoint, int viewportPercent)
    {
        var anchor = new DirectionalScrollAnchor(itemPoint, viewportPercent);
        if (!anchor.IsValid()) throw new ArgumentException("Specify a defined anchor point and a percentage from 0 to 100.");
        return this with { DirectionalAnchor = anchor };
    }
    public WidgetCollectionItemKey? PreferredEntryKey { get; private init; }
    /// <summary>Authored collection exits, used when the focused row has no neighbor in that direction.</summary>
    public FocusNeighbors? FocusNeighbors { get; init; }
    public IndexedCollectionElement FocusUp(string id) => this with { FocusNeighbors = (FocusNeighbors ?? new()) with { Up = RequireId(id) } };
    public IndexedCollectionElement FocusDown(string id) => this with { FocusNeighbors = (FocusNeighbors ?? new()) with { Down = RequireId(id) } };
    public IndexedCollectionElement FocusLeft(string id) => this with { FocusNeighbors = (FocusNeighbors ?? new()) with { Left = RequireId(id) } };
    public IndexedCollectionElement FocusRight(string id) => this with { FocusNeighbors = (FocusNeighbors ?? new()) with { Right = RequireId(id) } };
    /// <summary>Choose remembered entry or the visible edge for directional movement into this list. Explicit focus/reveal/return requests are unaffected. Requires protocol125 when opted in.</summary>
    public IndexedCollectionElement DirectionalEntry(IndexedDirectionalEntryMode mode)
    {
        if(!Enum.IsDefined(mode) || mode!=IndexedDirectionalEntryMode.Remembered && Layout.Kind!=CollectionLayoutKind.List)
            throw new ArgumentException("Visible-edge directional entry requires an indexed list.",nameof(mode));
        return this with{DirectionalEntryMode=mode,PreferredEntryKey=null};
    }
    /// <summary>Prefer this occurrence on default or directional entry. The host locates and realizes only the target;
    /// a missing key falls back to remembered/default entry. Explicit focus/reveal/return requests are unaffected. Requires protocol130 and FindIndex.</summary>
    public IndexedCollectionElement PreferredEntry(WidgetCollectionItemKey? key)
    {
        if(key is {} item && (!Source.CanLocateItems || string.IsNullOrEmpty(item.Value)))
            throw new ArgumentException("Preferred entry requires a valid occurrence key and a locatable source.",nameof(key));
        return this with{PreferredEntryKey=key,DirectionalEntryMode=IndexedDirectionalEntryMode.Remembered};
    }
    /// <summary>Declares the currently loadable adjacent edges without changing item/query authority.</summary>
    public IndexedCollectionElement AdjacentPages(bool before, bool after)
    {
        if (!Source.ObservesBoundaries || Layout.Kind!=CollectionLayoutKind.List)
            throw new InvalidOperationException("Adjacent pages require an opted-in indexed list.");
        return this with { Boundaries=new(before,after) };
    }
    /// <summary>
    /// Adds display-only headings over contiguous portions of this vertical flat query.
    /// Counts must partition Source.Count exactly; zero-count groups are hidden by the host.
    /// Keys identify section occurrences, including repeated titles. Row identity, actions,
    /// focus scopes and source requests remain those of the original flat collection.
    /// </summary>
    public IndexedCollectionElement Grouped(params IndexedCollectionGroup[] groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Length > IndexedCollectionLimits.MaximumGroups)
            throw new ArgumentOutOfRangeException(nameof(groups));
        var frozen = Array.AsReadOnly(groups.ToArray());
        IndexedCollectionContract.ValidateGroups(frozen, Source, Axis);
        return this with { Groups = frozen };
    }
    internal override ViewNode ToProtocolNode() => ToContainerProtocolNode(ViewNodeKind.IndexedCollection) with
    {
        IndexedCollection = Source, IndexedGroups = Groups, IndexedOccurrenceKeys = OccurrenceKeys, IndexedSelection = Selection, CollectionLayout = Layout, ScrollAxis = Axis, AccessibilityLabel = AccessibilityLabel,
        CollectionBoundaries=Boundaries,IndexedDirectionalEntry=DirectionalEntryMode,IndexedPreferredEntryKey=PreferredEntryKey?.Value,Focus=FocusNeighbors,
        DirectionalAnchor = DirectionalAnchor,
    };
}

public static partial class UI
{
    public static IndexedCollectionElement CollectionList<TQuery, TItem>(string id, WidgetIndexedCollection<TQuery, TItem> source,
        double estimatedItemExtent, string accessibilityLabel, ScrollAxis axis = ScrollAxis.Vertical) where TQuery : notnull where TItem : notnull =>
        CreateCollection(id, source, new() { Kind = CollectionLayoutKind.List, EstimatedItemExtent = estimatedItemExtent }, axis, accessibilityLabel);

    public static IndexedCollectionElement CollectionGrid<TQuery, TItem>(string id, WidgetIndexedCollection<TQuery, TItem> source,
        double minimumColumnWidth, double estimatedItemExtent, string accessibilityLabel, int? maximumColumns = null) where TQuery : notnull where TItem : notnull =>
        CreateCollection(id, source, new() { Kind = CollectionLayoutKind.AdaptiveGrid, EstimatedItemExtent = estimatedItemExtent,
            MinimumColumnWidth = minimumColumnWidth, MaximumColumns = maximumColumns }, ScrollAxis.Vertical, accessibilityLabel);

    private static IndexedCollectionElement CreateCollection<TQuery, TItem>(string id, WidgetIndexedCollection<TQuery, TItem> source,
        CollectionLayout layout, ScrollAxis axis, string accessibilityLabel) where TQuery : notnull where TItem : notnull
    {
        var captured = (source ?? throw new ArgumentNullException(nameof(source))).CaptureSelectableDeclaration();
        return new(id, captured.Source, layout, axis, accessibilityLabel, captured.Keys, captured.Selection);
    }
}

public abstract partial class Widget
{
    private readonly object indexedSourcesGate = new();
    private readonly Dictionary<string, IWidgetIndexedCollection> indexedSources = new(StringComparer.Ordinal);

    protected WidgetIndexedCollection<TQuery, TItem> CreateIndexedCollection<TQuery, TItem>(string sourceId, TQuery initialQuery,
        int count, WidgetIndexedCollectionOptions<TQuery, TItem> options) where TQuery : notnull where TItem : notnull
    {
        var source = new WidgetIndexedCollection<TQuery, TItem>(sourceId, initialQuery, count, options,
            () => { RetireIndexedLeases(); Invalidate(); }, WidgetLifetimeToken);
        lock (indexedSourcesGate)
            if (!indexedSources.TryAdd(sourceId, source)) throw new ArgumentException("Indexed source IDs must be unique within a widget.", nameof(sourceId));
        return source;
    }

    internal async ValueTask<IndexedCollectionRange> ReadIndexedRangeAsync(IndexedCollectionRangeRequest request, CancellationToken cancellationToken)
    {
        var parent = Volatile.Read(ref _latestSnapshot) ?? throw new InvalidOperationException("No parent presentation has been published.");
        var scope = IndexedCollectionContract.ResolveScope(parent, request);
        IWidgetIndexedCollection source;
        lock (indexedSourcesGate)
            source = indexedSources.GetValueOrDefault(request.Source.SourceId) ?? throw new InvalidOperationException("Indexed source is not registered.");
        if (request.Kind is IndexedCollectionRequestKind.ObserveViewport or IndexedCollectionRequestKind.RecoverViewport)
        {
            var recovered = await source.ControlViewportAsync(request, cancellationToken).ConfigureAwait(false);
            var response = new IndexedCollectionRange(parent.WidgetInstanceId, request.CollectionId, request.Source, scope, 0,
                request.DemandId, [], request.PinnedLayoutId) { ViewportRecovered = recovered?.Recovered, ViewportAnchorKey = recovered?.AnchorKey };
            parent = Volatile.Read(ref _latestSnapshot) ?? throw new InvalidOperationException("Parent presentation retired during viewport control.");
            IndexedCollectionContract.ValidateRange(parent, request, response);
            return response;
        }
        if (request.Kind == IndexedCollectionRequestKind.Locate)
        {
            var found = await source.LocateAsync(request, cancellationToken).ConfigureAwait(false);
            var located = new IndexedCollectionRange(parent.WidgetInstanceId, request.CollectionId, request.Source, scope,
                0, request.DemandId, [], request.PinnedLayoutId) { LocatedIndex = found };
            parent = Volatile.Read(ref _latestSnapshot) ?? throw new InvalidOperationException("Parent presentation retired during lookup.");
            IndexedCollectionContract.ValidateRange(parent, request, located);
            cancellationToken.ThrowIfCancellationRequested(); WidgetLifetimeToken.ThrowIfCancellationRequested();
            return located;
        }
        if (request.Kind is not (IndexedCollectionRequestKind.Range or IndexedCollectionRequestKind.FocusPreview))
        {
            await source.ContinueAsync(request, cancellationToken).ConfigureAwait(false);
            parent = Volatile.Read(ref _latestSnapshot) ?? throw new InvalidOperationException("Parent presentation retired during continuation.");
            _ = IndexedCollectionContract.ResolveScope(parent, request);
            return new(parent.WidgetInstanceId, request.CollectionId, request.Source, scope, request.StartIndex, request.DemandId, [], request.PinnedLayoutId);
        }
        var read = await source.ReadAsync(request, cancellationToken).ConfigureAwait(false);
        var items = Array.AsReadOnly(read.Items.Select(item => item.Declaration).ToArray());
        var result = new IndexedCollectionRange(parent.WidgetInstanceId, request.CollectionId, request.Source,
            scope, request.StartIndex, request.DemandId, items, request.PinnedLayoutId);
        parent = Volatile.Read(ref _latestSnapshot) ?? throw new InvalidOperationException("Parent presentation retired during range loading.");
        IndexedCollectionContract.ValidateRange(parent, request, result);
        cancellationToken.ThrowIfCancellationRequested();
        WidgetLifetimeToken.ThrowIfCancellationRequested();
        return result;
    }
}
