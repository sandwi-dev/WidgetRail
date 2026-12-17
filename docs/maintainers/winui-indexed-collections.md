# WinUI collection data contracts

Current status: indexed and discovered sources are implemented in the production
WinUI frontend. Playnite Home/Library, YouTube Music and Games & Apps use captured
queries for their suitable surfaces. Authors should use the current
[collection contract](../developers/indexed-collections.md).

## Two different addressing models

An indexed query has an exact count and a stable ordering for its lifetime. Any
bounded range can be read independently. Loading or evicting cached payload does
not insert/remove positions. A cursor query has opaque adjacent-page tokens and
does not acquire random access merely because a host wants an IList.

Microsoft's [data-virtualization guidance](https://learn.microsoft.com/en-us/windows/uwp/debug-test-perf/listview-and-gridview-data-optimization)
applies to Windows App SDK. Its random-access pattern is IList plus asynchronous
payload loading, with `IItemsRangeInfo` providing visible/tracked ranges. Tracked
ranges include native buffering and focus retention. Each items control needs its
own range-info instance; data caches may be shared separately.

`ISupportIncrementalLoading` is useful for forward discovery: Count is discovered
membership and WinUI requests the next batch. It is not a random-access contract.
`IItemsRangeInfo` is a demand/retention interface, not a viewport anchor API.

## Native indexed adapter

Indexed command rows retain focus while their authored `IsBusy` state blocks
actions. Explicitly disabled rows and unresolved placeholders remain unavailable.
Native ListView/GridView containers expose authored selection and busy state through
UIA ItemStatus, using the same mapping as ordinary action controls. SelectionMode
remains None: an authored selected marker is not a native selection-change command.
Worker/lease admission continues to gate UIA, pointer and controller invocation.
Cached automation providers do not gain authority after input or owner retirement.

`OverlayFrontend.WinUI/Collections/IndexedItemsSource<T>` is an internal adapter
for one fixed-count query and one native ListView/GridView consumer. It implements
IList, INotifyCollectionChanged and IItemsRangeInfo. Query identity includes runtime
incarnation, widget instance, collection and query generation. The runtime identity
must identify an incarnation, not just a package fingerprint.

The indexer returns a stable slot for requested positions. Slot payload changes
raise property notifications; eviction removes references outside native tracked
pages without shrinking Count or emitting structural collection notifications.
Visible pages take request priority over other tracked pages. Bounded concurrent
readers run off the UI thread; completion is marshaled to the dispatcher and must
still belong to the active request. Results echo query, request ID and start index,
and must have exact range length, unique keys and stable keys at retained positions.
An invalid batch cannot partly fill the cache. A new query replaces the source.

The range reader is trusted framework code, not widget code loaded into WinUI. It
must bound execution and honor cancellation. Asynchronous disposal waits for its
owned readers, including cancelled requests that have not returned. Detach the
native ItemsSource before disposing it. The source keeps outstanding work bounded even if
a provider ignores cancellation. Do not publish late rows to a replaced query.

The consumer must constrain its viewport and choose supported selection policy.
The implementation does not claim that an unbounded layout, Select All over every
logical item, or arbitrary explicit enumeration is constant-memory. Its normal
ListView range-callback path is measured, not assumed. Do not assume ItemsView
implements IItemsRangeInfo; its data source and anchoring behavior differ.

## Shipping collections

Playnite Home and Library publish a filtered ordering for the current query.
YouTube Music freezes each bounded result set and preserves queue occurrence
identity across edits. Spotify distinguishes finite Queue data from provider
pages whose total or ordering may change. Use [the authoring guide](../developers/indexed-collections.md)
to choose between fixed-count and discovered collections. Validate range
cancellation and disposal, focus across a content revision, repeated items,
reordered queries and return after native eviction.

## Indexed SDK contract

Protocol 60 adds an `IndexedCollection` node containing a source descriptor and
list/grid layout, with no inline item trees. Authors register one
`WidgetIndexedCollection<TQuery,TItem>` through `CreateIndexedCollection`, then
use the indexed overload of `UI.CollectionList` or `UI.CollectionGrid` in their
ordinary page. The source descriptor is captured when that declaration is built.

- `ReadRange(query, start, count, token)` returns exactly the requested entries.
  Count and ordering must be truthful for the immutable query snapshot, including
  count zero. Reads may run concurrently and must observe cancellation.
- `ItemKey` identifies an occurrence, including repeated songs. `RenderItem` is
  pure and uses captured query/item values. It returns one always-present Button
  or ActionSurface with ordinary presentation content and metadata.
- `WidgetIndexedItemContext.Id(name)` produces IDs scoped to source, collection
  placement and occurrence key; position changes do not rename a logical item.
- `PublishQuery` replaces membership/order/count and retires old reads.
  `UpdateContent` advances a content revision while preserving every key's index.
  Both invalidate the widget; old descriptors cannot serve a new query revision.
- Only requested items are rendered. Mutable lists in returned declarations are
  copied before retention/publication. Ranges are bounded to 64 items and 2048
  nodes, and validated against the actual main or pinned parent projection.
  Row focus/presentation metadata cannot invent a separate page or bypass the
  parent's scope and presentation-surface ownership.
- Each source permits four actual provider tasks. Cancellation/timeout releases
  the caller, but an uncooperative provider continues occupying its slot until it
  actually finishes. The default read timeout is ten seconds (100 ms-30 seconds).
  Widget/process lifetime remains the final boundary for uncooperative author code.

## Bridge and presentation-session demand path

`WidgetPresentationSession.ReadIndexedRangeAsync` now sends the source/range with
host-owned unique demand identity and the exact widget instance, runtime and
presentation generation. The bridge admits only an already-running worker and
revalidates its start ordinal, query and projection before and after loading.
Reads bypass the ordinary widget request FIFO and release its operation gate
across provider work. They are bounded to eight bridge-wide and four per widget;
cancellation and ordinary actions retain transport capacity.

Cancellation is ordered after read-frame completion and the bridge's read
admission boundary, so it cannot arrive before the matching request is registered.
Original response correlation stays alive through terminal cancellation. Query or
worker retirement cancels captured work; the registration's publication lease
prevents disposal during its actual read. The trusted worker-client adapter owns
bounded cancellation/drain and never starts or recovers a replacement worker for
an old range. The bridge verifies this with real process-backed pipe traffic.

A pending data range survives unrelated parent snapshot revisions and opening a
modal over its unchanged parent. Its source/query/content revision, parent scope,
projection and worker identity must still match. Session closure, query replacement
or explicit surface retirement cancels it. Range data does not grant input or
artwork authority; bounded semantic leases and native item-template integration
remain required before production widget adoption.


### Implemented worker-side semantic leases

The SDK requires `OnAction(query, item, action, token)` alongside
`ReadRange`, `ItemKey` and `RenderItem`. Use local row action names such as `open`
or `favorite`; the callback receives the exact captured query/item rather than
looking up a possibly replaced item by index. Ordinary page/collection shortcuts
continue to invoke `Widget.OnActionAsync`. `ResolveArtwork(query, item, handle,
token)` is optional, but required when a leased row or its focus presentation
declares opaque artwork handles. HTTPS image loading remains a host responsibility.

Internal lease acquisition retains frozen row declarations and immutable captured
values/delegates. Parent input-owner paths are resolved during admission against
an exact current worker snapshot; they are not frozen into the data lease. Each lease has a fresh opaque ID. Pending acquisition and retained
data share limits of 32 ranges, 1024 items and 32768 nodes; pending reads reserve
their worst-case node budget before loading and transfer that reservation atomically
at publication. Duplicate demand identity is rejected. Release, query/content
retirement, parent removal/scope change and widget destruction reclaim leases.
Routine parent revisions and modal opening preserve unchanged parent data.

Worker input admission validates the current snapshot sequence and logical binding,
respects nested input scopes, checks exact menu options and owner availability, and invokes either
the captured item callback or ordinary parent handler. Collection-disabled/busy
state blocks row commands while unrelated page shortcuts remain available. The
existing serial queue owns execution, diagnostics, capability/invocation context,
capacity and active-lifetime cancellation. A captured queued action survives data
lease release without retargeting. Repeat identity follows source/query/item and
projection, surviving rerealization but never joining a replacement query's action.

Captured artwork resolution validates item/handle ownership before and after the
read. It accepts retained parent artwork during modal interaction and rejects late
results after release. Four actual artwork operations may run concurrently; a
cancelled caller does not free its slot while an uncooperative provider still runs.
The resolver has a ten-second ceiling, also bounded by caller/widget cancellation.

### Runtime ownership handoff

The runtime's disposable lease handle binds to an exact already-running worker.
Acquisition/release, item input and artwork requests now cross the real worker pipe.
A failed lease reply or cancellation after reply delivery reclaims SDK retention.
Disposal cancels pending artwork, and an old lease cannot start or target a new
worker. The range and artwork lanes have separate bounded capacities and share
one cancellation/drain implementation; ordinary action execution remains serial.

Input and data have separate authority. The data lease follows its immutable query
and item values. Each input must name the current worker snapshot after trusted
origin/current binding validation, so retained data neither preserves obsolete
page shortcuts nor prevents new page shortcuts from working. The bridge integration
performs that origin/current check before forwarding the worker sequence.

### Bridge and presentation-session ownership

The bridge retains exact worker leases and compares origin/current logical input
bindings before forwarding input. Current modal scope affects interaction, not
retention of unchanged parent rows. Query/projection/registration changes release
the captured owner after active operations drain. Failed delivery and late
acquisition cancellation also release the owner, while rejected duplicate
acquisitions preserve an existing successful lease.

The presentation-session facade returns `WidgetPresentationIndexedLease` with
immutable rows, typed input admission, artwork resolution and asynchronous
disposal. The caller supplies the frame actually displayed when input originated.
An admitted action remains on the existing worker action queue; cancellation does
not retract or retarget it. Retained, reserved and retiring ranges all count toward
budgets. The host transport reserves separate capacity for provider work,
cancellation and ordinary controls; it schedules at most four releases together.
Release admission and reply have separate deadlines, and session shutdown is
bounded even if ordinary control requests stop responding.

### Native interactive templates

The shared WinUI presenter now hosts indexed declarations with `ListView` or
`GridView` and a compiled `x:Bind` item template. `WidgetIndexedRows` maps native
range callbacks to owned presentation-session leases. Ranges and opaque artwork
share the session's advertised provider capacity, so realizing a page of image
rows cannot overwhelm the service's artwork slots. Item contents use the same
declaration renderer as ordinary widget content, with native item containers
owning focus and activation. Range replies carry validated immutable computed
styles, resolved with the same theme cascade as parent snapshots.

Stacks/rows use native Grid auto/star tracks for their basic layout, including
declared growth, so a fill collection receives a finite viewport. This is an
initial layout/style mapping, not the complete WRSS implementation. Ordinary
scroll regions still own their native ScrollViewer. Lists/grids are never wrapped
in another scroll control by the collection adapter.

Spatial `FocusManager.TryMoveFocus` alone missed moves at realization boundaries
in a real-worker probe. The indexed adapter therefore chooses a logical index,
coalesces pending directional input, and uses native `ScrollIntoView` followed by
focus on the realized native container. Native WinUI still performs realization,
layout and scrolling; the adapter has no scrolling timer or layout engine.
Pointer/keyboard navigation and disabled scopes cancel pending intent. Grid
column count follows the same bounded native wrap-panel configuration.

The indexed grid template starts at 160 DIPs per tile for its first measure.
Without that estimate WinUI can size columns from an empty loading tile and
create hundreds of containers before the first viewport measurement. Once the
viewport is available, `UpdateGridWidth` fits the widget's minimum column width,
maximum column count, padding and display scale. The native offscreen buffer
and the navigation page cache have separate lifetimes.

A recycle notification ends the slot subscription immediately. WinUI can then
return the same container for the same row without raising another binding or
Loaded event. A weak-key lookup lets the host recover the renderer only after
checking the exact applied row, container and layout. A new row still has to
report its own layout. The Playnite navigation probe exercises a second round
trip one row at a time to catch stalled focus transfers that rapid repeats can
skip over.

### Native page ownership and content refresh

`IndexedItemsSource` accepts an asynchronous lifetime with each range result.
The source releases it on page eviction, successful replacement, rejected or
cancelled delivery, and disposal. Release work runs outside the UI dispatcher;
pending releases also count against preparation concurrency so slow cleanup
cannot accumulate an unbounded queue of remote owners. Disposal drains actual
fetches and releases, including a late result from a provider ignoring cancellation.

`RefreshContent` advances only the content revision. Logical count and position,
slot objects, native containers, focus and scroll offsets remain unchanged.
Existing payload stays visible until a validated replacement arrives. The new
result must match both its request and current revision, and keys cannot change at
an already retained position. Changed membership/order still requires a new query.

### Logical focus and author tests

An indexed collection is itself a focus group. Use `source.Enter(collectionId,
requestId)` to enter its remembered/default item. For an exact occurrence, pass
`source.FocusTarget(collectionId, key, index)` as the optional third argument.
Assign the result to the existing `WidgetView.FocusGroupEntryRequest`; increment
its ID for each new intent. This uses the existing one-shot request mechanism.

`WidgetActionEvent.FocusedCollectionItem` carries the worker-validated occurrence
for both captured row actions and parent shortcuts. Authors can save it for a
return request without parsing generated element IDs. It is never accepted from
ordinary serialized action data. Its identity comprises collection, source, query
generation, item key and index. A content refresh preserves identity; membership
or ordering changes require a new query and invalidate the old target.

The SDK rejects newly authored targets from another query. A consumed request may
remain in subsequent snapshots while the query changes; protocol validation allows
that structurally valid stale request and the host ignores it. Native collection
entry verifies the loaded key before focusing, uses WinUI realization/scrolling,
and cancels pending intent on withdrawal, query retirement or superseding input.
Ordinary updates neither replay entry nor cancel a still-current request.
Lightweight remembered occurrence identities are bounded to 64 collections/queries
per presenter; no native controls or semantic leases are retained for that history.

For author tests, attach `WidgetTestHost.CreateIndexedCollectionHost` to an already
initialized widget. The helper publishes explicit monotonically increasing
snapshots and owns disposable `AcquireAsync` range leases. `RouteAction` exercises
the actual serial action queue and returns admission, not action completion;
`ResolveArtworkAsync` exercises actual opaque-artwork validation. Tests can supply
an explicit input context for stale-snapshot or scope rejection. Disposing the
helper cancels pending acquisitions/releases its leases, without destroying the
widget or cancelling actions already admitted to the normal widget lifetime.

### Grouped native collections

Protocol 62 supports display-only group headings on vertical indexed lists and
grids. The query still contains one flat ordered sequence:

```csharp
UI.CollectionGrid("home.items", source, 130, 170, "Home", maximumColumns: 4)
    .Grouped(new("recommended", "Recommended", 12),
             new("albums", "Albums", 8));
```

The group counts must total `source.Descriptor.Count`. Group keys are unique
occurrence IDs; repeated heading text does not imply the same group. At most 256
groups are accepted. Empty groups are permitted and hidden. Group declarations
are copied when authored and when retained. They add no input scope, action owner,
row key, provider request or focus index. All row actions and exact focus targets
continue to use flat query indices.

Set `ShowHeaderRule = true` on an `IndexedCollectionGroup` to extend a thin
line from its label to the trailing edge. This is useful for date boundaries
above activity cards. The label remains the only accessible text in the header.

WinUI receives observable slices over that single source through its native
CollectionViewSource and a range-forwarding ICollectionView adapter. The standard
grouping wrapper alone does not forward IItemsRangeInfo. Native ListView/GridView
still own headers, layout, realization and scrolling. The shared controller adapter
accounts for each group's row origin and partial final row when choosing a logical
target; empty groups never become focus stops. Header text updates retain the view,
focused item and scroll position. Membership/order changes still publish a new
query; changing only display grouping preserves the underlying semantic leases.

### Retained presentation demand

Native container realization and displayed background/summary demand are separate
lifetimes. `IndexedItemsSource.Retain(index)` holds an existing slot/page for a
presentation consumer without retaining its XAML item container or adding another
provider/cache/semantic lease. Tokens share reference counts, are bounded to eight
distinct positions per source, follow ordinary content refresh, and become harmless
after source disposal. Native visible demand has scheduling priority, then explicit
presentation demand, then native tracked buffers. All use the same bounded provider
and release budget.

The native presenter consumes BackgroundSurface and FocusPresentationSurface through
the shared PresentationSourceCoordinator. Static declarations contribute directly;
indexed rows retain only the selected logical data for each nearest owning surface.
An offscreen selected row can update its summary/artwork without resurrecting its
tile. Source/query/surface removal releases that demand. Input scopes do not erase
a still-valid retained parent presentation. Fragments use a presentation-only native
presenter and never acquire their own focus/action authority.

### Atomic container updates

`IndexedItem` retains its individual property notifications for native bindings.
Its internal `StateChanged` event publishes once after those notifications, and
native container policy subscribes to that completed update. A newly admitted row
therefore refreshes its container/context once instead of five times. Failure
and recovery still notify immediately; recycling and disposal detach the same
subscription. This does not change the widget protocol or defer popup validation.

## Native focus during query replacement

When an authored indexed-entry request accompanies a new query, the collection
briefly holds native focus outside its ListView/GridView while replacing ItemsSource.
Without this handoff, WinUI can schedule first-row focus after our deep-row entry
has completed. The handoff requires a matching source/query/collection request;
ordinary content refresh does not reset focus or create another provider request.
Navigation coalesces its newest target and commits after native realization callbacks
unwind. Automatic fallback from a disabled loading placeholder preserves that pending
entry, while explicit departures and revoked input cancel it. No stability timer or
repeated focus reclamation is used.
