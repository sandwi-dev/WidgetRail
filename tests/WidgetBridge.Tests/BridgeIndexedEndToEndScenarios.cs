using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;
using WidgetRail.PlatformSettings;

internal static class BridgeIndexedEndToEndScenarios
{
    internal static async Task ServeThemedValidationAsync(string pipe, string settingsRoot, bool returnFixture = false, bool selectionFixture = false)
    {
        var paths = new PlatformSettingsPaths(Path.GetFullPath(settingsRoot));
        var store = new PlatformSettingsStore(paths);
        await store.UpdateAsync(value => value with { Appearance = value.Appearance with
            { ThemeId = ThemeIdentity.BuiltInNeonCircuit, ThemeVersion = ThemeIdentity.BuiltInNeonCircuitVersion } });
        await using var appearance = new PlatformAppearanceService(paths, new ThemeManager(store, new ThemeCatalog(paths)));
        await appearance.StartAsync();
        var document = WrssParser.Parse("image { width: 48px; height: 48px; } text { font-size: 16px; color: var(--text); }" +
            (returnFixture ? " .return-row-tall { min-height: 84px; }" : ""), "native-validation.wrss").Document;
        var configured = new ConfiguredWidget
        {
            Id = "indexed-owned", Name = "Indexed ownership", InstanceId = selectionFixture ? "indexed-selection.instance" : returnFixture ? "indexed-return.instance" : "indexed-owned.instance",
            PackageId = "dev.indexed", PublisherId = "dev", WorkerExecutable = Environment.ProcessPath!,
            WorkerFingerprint = new('a', 64), CatalogFingerprint = new('a', 64), StylePackage = new([document], []),
        };
        await using var server = new WidgetBridgeServer(pipe, new([configured]), appearance: appearance);
        await server.RunAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
    }

    internal static async Task ServeValidationAsync(string pipe)
    {
        var theme = WrssThemeCompiler.Compile([WrssParser.Parse("image { width: 48px; height: 48px; } text { font-size: 16px; } .wheel-game { height: 72px; focus-snap-end: 72px; }", "native-validation.wrss").Document]);
        if (!theme.IsValid) throw new InvalidOperationException("Native validation styles are invalid.");
        var configured = new ConfiguredWidget
        {
            Id = "indexed-owned", Name = "Indexed ownership", InstanceId = "indexed-owned.instance",
            PackageId = "dev.indexed", PublisherId = "dev", WorkerExecutable = Environment.ProcessPath!,
            WorkerFingerprint = new('a', 64), CatalogFingerprint = new('a', 64),
            CompiledTheme = theme.Theme,
        };
        await using var server = new WidgetBridgeServer(pipe, new([configured]));
        await server.RunAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
    }
    internal static async Task SessionToRealWorker()
    {
        var configured = new ConfiguredWidget
        {
            Id = "indexed-owned", Name = "Indexed ownership", InstanceId = "indexed-owned.instance",
            PackageId = "dev.indexed", PublisherId = "dev", WorkerExecutable = Environment.ProcessPath!,
            WorkerFingerprint = new('a', 64), CatalogFingerprint = new('a', 64),
        };
        var pipe = "indexed-owned-" + Guid.NewGuid().ToString("N");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var server = new WidgetBridgeServer(pipe, new([configured]));
        var serving = server.RunAsync(TimeSpan.FromSeconds(3), deadline.Token);
        await using var session = await WidgetPresentationSession.ConnectAsync(pipe, cancellationToken: deadline.Token);
        _ = await session.ListWidgetsAsync(deadline.Token);
        var frame = await session.EstablishPresentationAsync(session.GetTarget(configured.Id), WidgetLifecycleState.Interactive, deadline.Token);
        var descriptor = frame.Snapshot.Root.Children.Single(node => node.Id == "items").IndexedCollection!;
        await using var lease = await session.AcquireIndexedRangeAsync(frame.Authority, "items", descriptor, 7, 2, cancellationToken: deadline.Token);
        Check(lease.Range.Items.Select(item => item.Key).SequenceEqual(["item.7", "item.8"]), "Real worker range lost item identities.");
        Check(await lease.ResolveArtworkAsync("item.7", "cover", deadline.Token) is { ContentType: WidgetArtworkContentType.Png },
            "Row artwork did not cross both process protocols.");

        var displayed = frame;
        frame = await session.RefreshAsync(frame.Authority, deadline.Token);
        Check(lease.IsCurrent && frame.Authority.SnapshotSequence > displayed.Authority.SnapshotSequence,
            "The test did not create receive-thread publication ahead of the displayed frame.");
        Check(lease.ClaimsInput(displayed, "item.7", ControllerButton.A), "The unchanged displayed action lost ownership.");
        await Invoke(ControllerButton.A, "row:0:7:open", displayed);
        await Invoke(ControllerButton.X, "parent");
        Check(lease.IsCurrent, "Unrelated page updates retired row semantics.");
        await Invoke(ControllerButton.Y, "row:0:7:replace");
        Check(!lease.IsCurrent, "Query replacement failed to retire the captured row.");
        await lease.DisposeAsync();
        var next = frame.Snapshot.Root.Children.Single(node => node.Id == "items").IndexedCollection!;
        Check(next.QueryGeneration > descriptor.QueryGeneration, "Worker query did not change.");
        await using var replacement = await session.AcquireIndexedRangeAsync(frame.Authority, "items", next, 7, 2, cancellationToken: deadline.Token);
        Check(replacement.LeaseId != lease.LeaseId && replacement.IsCurrent, "Replacement range did not receive fresh ownership.");
        await session.DisposeAsync();
        await serving.WaitAsync(TimeSpan.FromSeconds(5));
        Check(!replacement.IsCurrent, "Session shutdown retained remote row ownership.");

        async Task Invoke(ControllerButton button, string expected, WidgetPresentationFrame? displayedOrigin = null)
        {
            var invalidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<WidgetPresentationInvalidatedEventArgs> handler = (_, _) => invalidated.TrySetResult();
            session.Invalidated += handler;
            try
            {
                Check(await lease.AdmitInputAsync(displayedOrigin ?? frame, "item.7", button, cancellationToken: deadline.Token) == WidgetOperationAdmission.Enqueued,
                    "Indexed input did not enter the existing worker queue.");
                await invalidated.Task.WaitAsync(TimeSpan.FromSeconds(3));
                // The session refreshes invalidations itself. Wait for that
                // publication; the previously displayed authority may already
                // have been superseded by the receive pump.
                var until = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                while (true)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    frame = session.GetState(configured.Id)!.LastGood!;
                    if (frame.Snapshot.Root.Children.Single(node => node.Id == "status").Text == expected) break;
                    if (DateTime.UtcNow >= until) throw new TimeoutException($"Indexed action {button} was not published.");
                    await Task.Delay(10, deadline.Token);
                }
                Check(frame.Snapshot.Root.Children.Single(node => node.Id == "status").Text == expected,
                    $"Indexed action {button} expected {expected}; observed {frame.Snapshot.Root.Children.Single(node => node.Id == "status").Text}.");
            }
            finally { session.Invalidated -= handler; }
        }
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    internal static async Task RealWorkerModalDataAndInputScopes()
    {
        var configured = new ConfiguredWidget
        {
            Id = "indexed-owned", Name = "Indexed modal", InstanceId = "indexed-owned.instance",
            PackageId = "dev.indexed", PublisherId = "dev", WorkerExecutable = Environment.ProcessPath!,
            WorkerFingerprint = new('a', 64), CatalogFingerprint = new('a', 64),
        };
        var pipe = "indexed-modal-" + Guid.NewGuid().ToString("N");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var server = new WidgetBridgeServer(pipe, new([configured]));
        var serving = server.RunAsync(TimeSpan.FromSeconds(3), deadline.Token);
        await using var session = await WidgetPresentationSession.ConnectAsync(pipe, cancellationToken: deadline.Token);
        await session.ListWidgetsAsync(deadline.Token);
        var frame = await session.EstablishPresentationAsync(session.GetTarget(configured.Id), WidgetLifecycleState.Interactive, deadline.Token);
        await Change(() => session.SendActionAsync(frame.Authority, new("modal-mode", "root", InputScopeId: "root"), deadline.Token));
        var descriptor = Find(frame.Snapshot.Root, "items").IndexedCollection!;
        await using var lease = await session.AcquireIndexedRangeAsync(frame.Authority, "items", descriptor, 75, 1, cancellationToken: deadline.Token);
        await Change(() => lease.AdmitInputAsync(frame.Authority, "item.75", ControllerButton.A, cancellationToken: deadline.Token));
        Check(frame.Snapshot.Root.Kind == ViewNodeKind.ModalLayer && frame.Authority.ActiveInputScopeId.StartsWith("details.75.", StringComparison.Ordinal),
            "Captured deep row did not open its own modal scope.");
        Check(lease.IsCurrent && await lease.ResolveArtworkAsync("item.75", "background", deadline.Token) is not null,
            "Modal scope retired unchanged parent data or artwork authority.");
        try
        {
            await lease.AdmitInputAsync(frame.Authority, "item.75", ControllerButton.A, cancellationToken: deadline.Token);
            throw new InvalidOperationException("Inactive parent row action was admitted.");
        }
        catch (WidgetPresentationSessionException error) when (error.Code == "input_scope_stale") { }
        await Change(() => session.SendActionAsync(frame.Authority,
            new("modal-play", "modal-play", InputScopeId: frame.Authority.ActiveInputScopeId), deadline.Token));
        Check(Find(frame.Snapshot.Root, "status").Text == "modal-play", "Modal command did not reach worker.");
        await Change(() => session.SendControllerInputAsync(frame.Authority, new(ControllerButton.B, ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget, "modal-play", 1, 1, frame.Authority.ActiveInputScopeId,
            frame.Authority.SnapshotSequence), deadline.Token));
        Check(frame.Snapshot.Root.Kind != ViewNodeKind.ModalLayer && Find(frame.Snapshot.Root, "status").Text == "modal-dismiss" && lease.IsCurrent,
            "Modal B did not dismiss exactly its scope while preserving the parent.");
        await Change(() => lease.AdmitInputAsync(frame.Authority, "item.75", ControllerButton.A, cancellationToken: deadline.Token));
        await Change(() => session.SendActionAsync(frame.Authority,
            new("modal-replace", "modal-replace", InputScopeId: frame.Authority.ActiveInputScopeId), deadline.Token));
        Check(!lease.IsCurrent && frame.Snapshot.Root.Kind == ViewNodeKind.ModalLayer,
            "Parent query replacement must retire old row data without closing the modal.");
        await session.DisposeAsync();
        await serving.WaitAsync(TimeSpan.FromSeconds(5));

        async Task Change(Func<Task> change)
        {
            var priorSequence = frame.Authority.SnapshotSequence;
            var invalidated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<WidgetPresentationInvalidatedEventArgs> handler = (_, _) => invalidated.TrySetResult();
            session.Invalidated += handler;
            try
            {
                await change();
                await invalidated.Task.WaitAsync(TimeSpan.FromSeconds(4));
                // Let the session's own invalidation consumer publish. Issuing a
                // second explicit Refresh races it and manufactures stale test
                // authority unrelated to modal data/input semantics.
                var stable = 0;
                while (stable < 2)
                {
                    await Task.Delay(20, deadline.Token);
                    var latest = session.GetState(configured.Id)!.LastGood!;
                    stable = latest.Authority.SnapshotSequence > priorSequence && latest.Authority == frame.Authority ? stable + 1 : 0;
                    frame = latest;
                }
            }
            finally { session.Invalidated -= handler; }
        }
        static ViewNode Find(ViewNode root, string id) => FindOptional(root, id) ?? throw new InvalidOperationException("Missing " + id);
        static ViewNode? FindOptional(ViewNode root, string id) => root.Id == id ? root :
            root.Children.Select(child => FindOptional(child, id)).FirstOrDefault(node => node is not null);
    }
}

internal sealed partial class IndexedOwnedBridgeProbeWidget : Widget
{
    private readonly WidgetIndexedCollection<int, int> source;
    private bool selectionTriggerConflict;
    private bool selectionRefreshOnMode,selectionPresentationActive;
    private TaskCompletionSource? selectionReadGate;
    private readonly WidgetLoadedCollection<string, int> endFollowingSource;
    private bool endFollowingMode;
    private string endFollowingIdentity = "first";
    private TaskCompletionSource? viewportRecoveryGate;
    private int viewportRecoveries;
    private int viewportRecoveryCommits;
    private int viewportRecoveryFinished;
    private bool deleteRecoveryAnchor;
    private readonly WidgetFocusPreviewSource<(int Revision,bool ReadOnly)> previews;
    private bool deferredMode;private bool deferredReadonly;private bool deferredPrimary;private bool deferredReading;private int previewRevision;private long previewReads;
    private string status = "initial";
    private bool inlinePreviewMode;
    private bool inlineSourceVisible = true;
    private string inlineChoice = "all";
    private int inlineApplied;
    private double inlineVolume = 50;
    private bool grid;
    private string? wheelMode;
    private bool grouped;
    private int headerRevision;
    private bool repartitioned;
    private bool surfaces;
    private bool focusPreviews;
    private bool modalMode;
    private int? modalItem;
    private long modalOpening;
    private int modalRevision;
    private readonly TaskCompletionSource releaseBackground = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string backgroundState = "idle";
    private TaskCompletionSource? activationReadGate;
    private TaskCompletionSource? previewReadGate;
    private long calls;
    private readonly WidgetNavigator<int> returnNavigation;
    private FocusGroupEntryRequest? entry;
    private ScrollRevealRequest? reveal;
    private WidgetFocusRequest? deferredRevealIntent;
    private readonly WidgetLoadedCollection<string,int> deferredActivationSource;
    private bool deferredActivationMode;
    private readonly WidgetIndexedCollection<int,int> entryRebaseSource;
    private TaskCompletionSource? entryRebaseGate;
    private bool entryRebaseMode,entryRebaseHorizontal;
    private bool refreshProbeMode;
    internal IndexedOwnedBridgeProbeWidget(bool returnFixture = false, bool selectionFixture = false)
    {
        entryRebaseSource=CreateIndexedCollection<int,int>("entry-rebase",0,20,new()
        {
            FollowEnd=true,OccurrenceKeys=query=>EntryRebaseItems(query).Select(item=>new WidgetCollectionItemKey("item."+item)).ToArray(),
            ReadRange=async(query,start,count,token)=>
            {
                if(entryRebaseGate is {} gate)await gate.Task.WaitAsync(token);
                return EntryRebaseItems(query).Skip(start).Take(count).ToArray();
            },
            ItemKey=item=>new("item."+item),
            RenderItem=(query,item,ids)=>UI.Button("Entry item "+item+(entryRebaseHorizontal?new string('W',query==1?120:3):""),"open",ids.Id("row")),
            OnAction=(_,_,_,_)=>ValueTask.CompletedTask
        });
        deferredActivationSource=CreateLoadedCollection<string,int>("deferred-activation","initial","initial",[],new()
        {
            PreserveOccurrences=true,FollowEnd=true,ItemKey=item=>new("item."+item),
            RenderItem=(_,item,ids)=>UI.Button("Item "+item+string.Concat(Enumerable.Repeat("\nDeferred initial content",40)),"open",ids.Id("row")),
            OnAction=(_,_,_,_)=>ValueTask.CompletedTask
        });
        endFollowingSource = CreateLoadedCollection<string, int>("end-following", "first", "first", Enumerable.Range(0, 30).ToArray(), new()
        {
            PreserveOccurrences = true, FollowEnd = true,
            LiveOrder = (left, right) => left.CompareTo(right),
            ItemKey = item => new("item." + item),
            RenderItem = (context, item, ids) => UI.Button("Item " + item + (context == "long" ? string.Concat(Enumerable.Repeat("\nLong initial content", 40 + item % 5)) : context == "expanded" ? "\nMore detail\nAdditional detail" : ""), "open", ids.Id("row")).PresentOnFocus(UI.Button("Inspect item " + item + (context == "edited" ? " edited" : ""), "inspect", ids.Id("inspect"))),
            OnAction = (_, _, _, _) => ValueTask.CompletedTask,
            OnViewportChanged = (_, state, _) =>
            {
                var text = state.FollowsEnd ? "following" : "reading";
                if (Volatile.Read(ref backgroundState) != text) { Volatile.Write(ref backgroundState, text); Invalidate(); }
                return ValueTask.CompletedTask;
            },
            OnRecoverViewport = async (context, request, _) =>
            {
                Interlocked.Increment(ref viewportRecoveries); Invalidate();
                try
                {
                var release = Volatile.Read(ref viewportRecoveryGate);
                if (release is not null) await release.Task; // Deliberately ignores cancellation to test late commit rejection.
                var key = int.Parse(request.AnchorKey.Value.AsSpan(5), System.Globalization.CultureInfo.InvariantCulture);
                var values = Enumerable.Range(Math.Max(0, key - 10), 30).Where(value => !deleteRecoveryAnchor || value != key).ToArray();
                var resolved = deleteRecoveryAnchor ? request.NeighborKeys.FirstOrDefault(candidate => values.Contains(int.Parse(candidate.Value.AsSpan(5), System.Globalization.CultureInfo.InvariantCulture))) : request.AnchorKey;
                if (resolved.Value is null) return WidgetViewportRecoveryResult.NotFound;
                return request.TryCommit(resolved, () => { endFollowingSource!.Publish(context, context, values); Interlocked.Increment(ref viewportRecoveryCommits); return true; })
                    ? WidgetViewportRecoveryResult.Recovered : WidgetViewportRecoveryResult.NotFound;
                }
                finally { Interlocked.Increment(ref viewportRecoveryFinished); Invalidate(); }
            },
        });
        returnNavigation = CreateNavigator("probe-navigation", 0, new WidgetNavigatorOptions<int>
        { RouteScopeIds = new Dictionary<int, string> { [0] = "root", [1] = "detail" } });
        previews=CreateFocusPreviewSource("preview-provider",(0,false),new WidgetFocusPreviewOptions<(int Revision,bool ReadOnly)>
        {
            Resolve=async(context,key,token)=>
            {
                var gate = key == "item.0" ? Volatile.Read(ref previewReadGate) : null;
                Interlocked.Increment(ref previewReads);Invalidate();
                if (gate is not null)
                {
                    if (context.Revision == Volatile.Read(ref previewRevision)) { Volatile.Write(ref backgroundState, "preview-waiting"); Invalidate(); }
                    await gate.Task.WaitAsync(token);
                }
                else await Task.Delay(key=="item.0"?350:35,token);
                var text=UI.Stack("preview.copy",UI.Text(key,"preview.key"),UI.RichText("preview.rich",UI.Text("Details for ","preview.prefix"),UI.Text(key,"preview.value")));
                return UI.Stack("preview.content",UI.Text("Context "+context.Revision,"preview.context"),text,
                    context.ReadOnly?UI.Text("Read only","preview.readonly"):UI.Stack("preview.actions",
                        UI.Button("Apply","preview-apply","preview.apply"),
                        UI.Select("Equip in", new[] { new SelectOption("none", "Choose slot", "preview-none", true),
                            new SelectOption("slot", "Weapon", "preview-equip") }, "preview.equip"),
                        UI.Slider(50,0,100,5,"preview-volume","preview.volume","Volume").RequireControllerActivation()));
            },
            OnAction=(context,key,action,token)=>{Volatile.Write(ref status,$"preview:{context.Revision}:{key}:{action.ActionId}"+(action.RequestedValue is { } value?":"+value.ToString(System.Globalization.CultureInfo.InvariantCulture):""));Invalidate();return ValueTask.CompletedTask;},
        });
        source = CreateIndexedCollection<int, int>("owned", 0, 100, new()
        {
            EnableSelection = selectionFixture,
            FindIndex = selectionFixture ? FindProbeIndexAsync : null,
            ReadRange = async (query, start, count, token) =>
            {
                if(selectionReadGate is {} selectionDelay)await selectionDelay.Task.WaitAsync(token);
                if(query==813&&Volatile.Read(ref activationReadGate) is {} refreshGate)
                {Volatile.Write(ref backgroundState,"refresh-reading");Invalidate();await refreshGate.Task;}
                if (query == 605 && Volatile.Read(ref activationReadGate) is { } continuityGate) await continuityGate.Task.WaitAsync(token);
                if (query == 500) throw new InvalidOperationException("Native theme fixture provider failure.");
                if ((query is >= 300 and <= 303 or 97) && Volatile.Read(ref activationReadGate) is { } gate) await gate.Task.WaitAsync(token);
                await Task.Delay(query == 99 ? 500 : 80, query==813?CancellationToken.None:token);
                if(query==813){Volatile.Write(ref backgroundState,"refresh-completed");Invalidate();}
                return query >= 800 ? Enumerable.Range(start,count).Select(index => query is 811 or 813 ? index>=7500?index+1:index : query == 801 ? index == 0 ? 10000 : index - 1 : query == 802 ? 9999-index : index).ToArray() :
                    query >= 600 ? ContinuityOrder(query).Skip(start).Take(count).ToArray() : Enumerable.Range(start, count).ToArray();
            },
            OccurrenceKeys = query => query is >= 600 and < 800 ? ContinuityOrder(query).Select(item => new WidgetCollectionItemKey("item." + item)).ToArray() : null,
            ItemKey = item => new("item." + item),
            RenderItem = (query, item, context) =>
            {
                WidgetElement tile = query == 98 && item < 2
                    ? UI.Button($"Disabled {item}", "open", context.Id("row")).Disabled()
                    : UI.ActionSurface(query == 302 ? "alternate" : "open", context.Id("row"), $"Item {item}",
                        ActionSurfaceOrientation.Horizontal, UI.Artwork(new("cover"), context.Id("cover"), "Cover"),
                        UI.Text($"Item {item}", context.Id("title"))).Shortcut(ControllerButton.Y, actionId: "replace");
                if (query >= 400) tile = ((ActionSurfaceElement)tile).ContextMenuShortcut(ControllerButton.X)
                    .ContextAction("context-play", "Play").ContextAction("context-disabled", "Unavailable", disabled: true)
                    .ContextAction("context-remove", "Remove", WidgetContextActionStyle.Danger);
                if (query == 303) tile = ((ActionSurfaceElement)tile).Disabled();
                if (query is 304 or 305) tile = ((ActionSurfaceElement)tile).Selected();
                if (query == 305) tile = ((ActionSurfaceElement)tile).Busy();
                if (deferredMode && deferredReading) tile = UI.ReadingSurface(context.Id("row"), $"Item {item}",
                    ActionSurfaceOrientation.Horizontal, UI.Text($"Item {item}", context.Id("title")));
                if(deferredMode)return tile.PresentOnFocus("item."+item);
                return query is >= 100 and < 600 ? tile.FocusBackground(new("background")).PresentOnFocus(UI.Text($"Summary {query}:{item}", context.Id("summary"))) : tile;
            },
            OnAction = (query, item, action, _) =>
            {
                if(action.ActionId.StartsWith("refresh-probe-",StringComparison.Ordinal))return OnActionAsync(action);
                Interlocked.Increment(ref calls);
                Volatile.Write(ref status, $"row:{query}:{item}:{action.ActionId}");
                if (action.ActionId == "replace") source!.PublishQuery(query + 1, 100);
                if (modalMode && action.ActionId == "open") { modalItem = item; ++modalOpening; modalRevision = 0; entry = null; }
                Invalidate();
                return ValueTask.CompletedTask;
            },
            ResolveArtwork = async (query, item, handle, _) =>
            {
                // Adjacent rows deliberately share the same handle and range lease,
                // but decode to different pixel widths. A late provider ignores cancellation.
                if (query == 100 && item == 2 && handle.Value == "background")
                {
                    Volatile.Write(ref backgroundState, "pending"); Invalidate();
                    await releaseBackground.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Volatile.Write(ref backgroundState, "completed"); Invalidate();
                }
                // A contrasting yellow/dark checker makes missing or misplaced row
                // images visible even when the parent background is the blue swatch.
                // Background widths still distinguish adjacent retained item identities.
                var png = handle.Value != "background"
                    ? "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAYAAADED76LAAAAIUlEQVR4nGP4f83hPwiriJmAMTqfgaACXBIwPmEFg8ANADROkCEUK5WhAAAAAElFTkSuQmCC"
                    : item % 3 == 0
                    ? "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY9CYduI/AAT2AoYAkFFrAAAAAElFTkSuQmCC"
                    : item % 3 == 1
                    ? "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAPSURBVBhXYwiYduI/CAMAFd8FW0f/X3EAAAAASUVORK5CYII="
                    : "iVBORw0KGgoAAAANSUhEUgAAAAMAAAABCAYAAAAb4BS0AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAPSURBVBhXY6iYduI/DAMANJwIgAW7QakAAAAASUVORK5CYII=";
                return new(WidgetArtworkContentType.Png, Convert.FromBase64String(png));
            },
        });
        if(selectionFixture)source.SelectionChanged+=(_,_)=>
        {
            var active=source.Selection!.IsActive;
            if(active==selectionPresentationActive)return;
            selectionPresentationActive=active;
            // Selection scenarios use query 0. Exercise the same lease refresh
            // boundary as Capture Library's mode-dependent preview policy.
            if(selectionRefreshOnMode)source.UpdateContent(0);
        };
        if (returnFixture) HandleReturnProbe("return-mode");
    }
    private async ValueTask<int?> FindProbeIndexAsync(int query, WidgetCollectionItemKey key, CancellationToken token)
    {
        if (query == 803 && Volatile.Read(ref activationReadGate) is { } gate)
        {if(preferredProbeKey is not null){backgroundState="preferred-lookup-waiting";Invalidate();}await gate.Task;}
        if (!int.TryParse(key.Value.AsSpan("item.".Length), out var item) || item < 0) return null;
        return query switch { 811 or 813 when item==7500=>null,811 or 813 when item<10000=>item>7500?item-1:item,814=>null,
            801 when item == 10000 => 0, 801 when item < 10000 => item+1,
            802 when item < 10000 => 9999-item, >=800 when item <10000 => item, <600 when item<source.Descriptor.Count => item, _ => null };
    }
    private static int[] ContinuityOrder(int query) => query switch
    {
        601 => new[] { 999 }.Concat(Enumerable.Range(0, 100)).ToArray(),
        602 => Enumerable.Range(0, 100).Where(item => item != 40).ToArray(),
        603 => Enumerable.Range(0, 100).Reverse().ToArray(),
        604 => [],
        606 => Enumerable.Range(0, 100).Where(item => item != 75).ToArray(),
        _ => Enumerable.Range(0, 100).ToArray(),
    };
    private int parentClicks;
    private void ActivateParent()
    {
        if (surfaces) releaseBackground.TrySetResult();
        Volatile.Write(ref status, "direct:" + ++parentClicks);
        Invalidate();
    }

    private WidgetView RenderParent()
    {
        var root=UI.Stack("root", UI.Text(Volatile.Read(ref status), "status"),
        UI.Text($"Calls: {Interlocked.Read(ref calls)}", "calls"), UI.Text(endFollowingMode ? $"{Volatile.Read(ref viewportRecoveries)}:{Volatile.Read(ref viewportRecoveryCommits)}:{Volatile.Read(ref viewportRecoveryFinished)}" : Interlocked.Read(ref previewReads).ToString(),"preview.reads"), UI.Text(Volatile.Read(ref backgroundState), "background-state"),
        UI.Row("toolbar", UI.Button("Parent", ActivateParent, "parent").FocusDown("items"), UI.Button("Refresh content", "content", "content"), UI.Button("Toggle grid", "grid", "grid"), UI.Button("Toggle groups", "groups", "groups"), UI.Button("Surfaces", "surfaces", "surfaces"), UI.Button("Loaded source", "loaded", "loaded"))
            .ContextMenu(ControllerButton.Menu, new WidgetContextAction("more", "More")),
        Collection())
        .Shortcut(ControllerButton.LeftBumper, actionId: "focus-exact")
        .Shortcut(ControllerButton.RightBumper, actionId: "focus-default")
        .Shortcut(ControllerButton.RightTrigger, actionId: "focus-stale")
        .Shortcut(ControllerButton.Menu, actionId: "focus-delayed")
        .Shortcut(ControllerButton.RightStick, actionId: "focus-disabled")
        .Shortcut(ControllerButton.LeftStick, actionId: "group-label")
        .Shortcut(ControllerButton.X, actionId: "group-partition")
        .Shortcut(ControllerButton.B, actionId: "focus-clear");
        // The navigation fixture deliberately owns LT. The selection fixture
        // leaves it available to the shared collection modifier instead.
        if(source.Selection is null||selectionTriggerConflict)root=root.Shortcut(ControllerButton.LeftTrigger,actionId:"focus-wrong");
        return new(root,deferredMode?"parent":"items") { FocusGroupEntryRequest=entry,ScrollRevealRequest=reveal };
    }
    private WidgetView RenderInlinePreview() => new(UI.Stack("root",
        UI.Text(inlineChoice, "inline.choice"), UI.Text(inlineApplied.ToString(), "inline.applied"),
        UI.Text(inlineVolume.ToString(System.Globalization.CultureInfo.InvariantCulture), "inline.volume.status"),
        UI.Text(Volatile.Read(ref status), "status"),
        UI.Button("Refresh", "inline.refresh", "inline.refresh"),
        UI.FocusPresentationSurface(inlineSourceVisible
            ? UI.ReadingSurface("inline.source", "Filters and view", ActionSurfaceOrientation.Horizontal,
                UI.Text("Filters and view", "inline.source.label"))
                .PresentOnFocus(UI.Stack("inline.preview",
                    UI.Select("Type", (SelectOption[])[new("all", "All captures", "inline.all", inlineChoice == "all"),
                        new("screenshots", "Screenshots", "inline.screenshots", inlineChoice == "screenshots"),
                        new("clips", "Clips", "inline.clips", inlineChoice == "clips")], "inline.type"),
                    UI.Button("Apply", "inline.apply", "inline.apply"),
                    UI.Slider(inlineVolume, 0, 100, 5, "inline.volume", "inline.volume", "Volume").RequireControllerActivation()))
            : UI.Text("Source removed", "inline.removed"), UI.Text("", "inline.empty"), "inline.surface")
        with { Preview = new(360, 360) { EnterButton = ControllerButton.A, SizeToContentHeight = true } }), "inline.refresh");

    public override WidgetView Render()
    {
        if (inlinePreviewMode) return RenderInlinePreview();
        if (returnProbe is not null) return RenderReturnProbe();
        if (loadedProbe is not null) return RenderLoadedProbe();
        if (wheelMode == "wheel-sections")
        {
            var posts = UI.CollectionGrid("items", source, 220, 100, "Activity", 2)
                .WithDirectionalAnchor(FocusAnchorPoint.Leading, 25)
                .Grouped(new("today", "Today", 8), new("older", "Earlier", 92)).FocusUp("games");
            var sections = UI.Grid("root", [GridTrack.Auto(), GridTrack.Auto(), GridTrack.Star()], [GridTrack.Star()],
                UI.Button("Playing", "parent", "playing").FocusDown("games"),
                UI.Button("Games", "parent", "games").FocusUp("playing").FocusDown("items").Classes("wheel-game").InGrid(row: 1),
                posts.InGrid(row: 2)).Spacing(12, 0).RevealBodyOnFocus();
            return new(sections, "items");
        }
        var parent = RenderParent();
        if (modalItem is not { } item) return parent;
        return parent.WithModal(new($"details.{item}.{modalOpening}", $"Item {item} details revision {modalRevision}",
            UI.Stack("modal.content",
                UI.Button("Play", "modal-play", "modal-play"),
                UI.Button("Update details", "modal-update", "modal-update"),
                UI.Button("Replace parent query", "modal-replace", "modal-replace"),
                UI.Text($"Item {item}; revision {modalRevision}", "modal-status")),
            "modal-play", "modal-dismiss"));
    }
    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        if (action.ActionId is "wheel-list" or "wheel-group" or "wheel-grid" or "wheel-rail" or "wheel-free" or "wheel-sections")
        {
            wheelMode = action.ActionId;
            source.PublishQuery(wheelMode == "wheel-sections" ? 10 : 110, 100);
            Volatile.Write(ref status, wheelMode);
            Invalidate();
            return ValueTask.CompletedTask;
        }
        if(HandlePreferredProbe(action.ActionId))return ValueTask.CompletedTask;
        if(action.ActionId.StartsWith("refresh-probe-",StringComparison.Ordinal))
        {
            refreshProbeMode=true;entryRebaseMode=endFollowingMode=deferredActivationMode=deferredMode=modalMode=surfaces=focusPreviews=grouped=false;grid=true;modalItem=null;entry=null;reveal=null;
            if(action.ActionId=="refresh-probe-start"){activationReadGate?.TrySetResult();activationReadGate=null;source.PublishQuery(810,10000);}
            else if(action.ActionId=="refresh-probe-content")source.UpdateContent(812);
            else if(action.ActionId=="refresh-probe-remove")source.PublishRefresh(811,9999);
            else if(action.ActionId=="refresh-probe-delayed"){activationReadGate=new(TaskCreationOptions.RunContinuationsAsynchronously);source.PublishRefresh(813,9999);}
            else if(action.ActionId=="refresh-probe-release")activationReadGate?.TrySetResult();
            else if(action.ActionId=="refresh-probe-empty")source.PublishRefresh(814,0);
            else if(action.ActionId=="refresh-probe-reset")source.PublishQuery(811,9999);
            Volatile.Write(ref status,action.ActionId);Invalidate();return ValueTask.CompletedTask;
        }
        if(action.ActionId.StartsWith("entry-rebase-",StringComparison.Ordinal))
        {
            entryRebaseMode=true;endFollowingMode=false;entry=null;reveal=null;grid=grouped=surfaces=modalMode=false;modalItem=null;
            if(action.ActionId is "entry-rebase-start" or "entry-rebase-start-horizontal")
            {
                entryRebaseHorizontal=action.ActionId.EndsWith("horizontal",StringComparison.Ordinal);
                entryRebaseGate=new(TaskCreationOptions.RunContinuationsAsynchronously);entryRebaseSource.PublishQuery(0,20);
            }
            else if(action.ActionId=="entry-rebase-prepend")entryRebaseSource.PublishQuery(1,40,null,preserveEndFollowing:true);
            else if(action.ActionId=="entry-rebase-evict")entryRebaseSource.PublishQuery(3,39,null,preserveEndFollowing:true);
            else if(action.ActionId=="entry-rebase-reset")entryRebaseSource.PublishQuery(2,20);
            else if(action.ActionId=="entry-rebase-release")entryRebaseGate?.TrySetResult();
            Volatile.Write(ref status,action.ActionId);Invalidate();return ValueTask.CompletedTask;
        }
        if (action.ActionId.StartsWith("locator-", StringComparison.Ordinal))
        {
            selectionRefreshOnMode=false;
            if (action.ActionId == "locator-release") activationReadGate?.TrySetResult();
            else
            {
                surfaces = focusPreviews = modalMode = deferredMode = grid = grouped = false; modalItem = null; entry = null;
                var query = action.ActionId switch { "locator-insert" => 801, "locator-shuffle" => 802, "locator-delayed" => 803, _ => 800 };
                if (query == 803) activationReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                source.PublishQuery(query, query == 801 ? 10001 : 10000); source.EndSelection();
            }
            Volatile.Write(ref status, action.ActionId); Invalidate(); return ValueTask.CompletedTask;
        }
        if (action.ActionId.StartsWith("selection-", StringComparison.Ordinal))
        {
            selectionRefreshOnMode=true;
            surfaces = focusPreviews = modalMode = deferredMode = false; modalItem = null;
            if(action.ActionId is not ("selection-delay" or "selection-release"))entry=null;
            if(action.ActionId=="selection-trigger-conflict")selectionTriggerConflict=true;
            else if(action.ActionId=="selection-delay")
            {selectionReadGate=new(TaskCreationOptions.RunContinuationsAsynchronously);source.UpdateContent(0);}
            else if(action.ActionId=="selection-release")
            {selectionReadGate?.TrySetResult();selectionReadGate=null;}
            else if (action.ActionId == "selection-end") source.EndSelection();
            else if (action.ActionId == "selection-clear") source.ClearSelection();
            else
            {
                selectionTriggerConflict=false;
                grid = action.ActionId is "selection-grid" or "selection-grouped";
                grouped = action.ActionId == "selection-grouped"; repartitioned = false;
                source.PublishQuery(0, action.ActionId == "selection-large" ? 100_000 : 100);
                source.BeginSelection();
            }
            Volatile.Write(ref status, action.ActionId); Invalidate(); return ValueTask.CompletedTask;
        }
        if (action.ActionId.StartsWith("return-", StringComparison.Ordinal))
        { HandleReturnProbe(action.ActionId); return ValueTask.CompletedTask; }
        if (action.ActionId.StartsWith("loaded", StringComparison.Ordinal))
        { HandleLoadedProbe(action.ActionId); return ValueTask.CompletedTask; }
        Interlocked.Increment(ref calls);
        Volatile.Write(ref status, action.ActionId);
        if (action.ActionId == "inline-preview-mode") { inlinePreviewMode = inlineSourceVisible = true; inlineChoice = "all"; inlineApplied = 0; inlineVolume = 50; }
        if (action.ActionId == "inline.screenshots") inlineChoice = "screenshots";
        if (action.ActionId == "inline.clips") inlineChoice = "clips";
        if (action.ActionId == "inline.all") inlineChoice = "all";
        if (action.ActionId == "inline.apply") inlineApplied++;
        if (action.ActionId == "inline.volume" && action.RequestedValue is { } value) inlineVolume = value;
        if (action.ActionId == "inline.hide") inlineSourceVisible = false;
        if(action.ActionId is "deferred-mode" or "deferred-readonly" or "deferred-primary" or "deferred-reading")
        {
            deferredMode=true;surfaces=focusPreviews=grid=grouped=modalMode=false;modalItem=null;entry=null;
            deferredPrimary=action.ActionId is "deferred-primary" or "deferred-reading";deferredReading=action.ActionId=="deferred-reading";
            Volatile.Write(ref previewReadGate, deferredPrimary ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null);
            Volatile.Write(ref backgroundState, deferredPrimary ? "preview-holding" : "idle");
            deferredReadonly=action.ActionId=="deferred-readonly";previews.Publish((++previewRevision,deferredReadonly));source.PublishQuery(0,100);
            if (deferredPrimary) entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.0"), 0));
        }
        if (action.ActionId == "deferred-hold")
        {
            Volatile.Write(ref previewReadGate, new(TaskCreationOptions.RunContinuationsAsynchronously));
            Volatile.Write(ref backgroundState, "preview-holding");
            previews.Publish((++previewRevision, deferredReadonly));
        }
        if (action.ActionId == "deferred-release")
        {
            Interlocked.Exchange(ref previewReadGate, null)?.TrySetResult();
        }
        if (action.ActionId == "deferred-focus-first") entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.0"), 0));
        if (action.ActionId == "deferred-selection") source.BeginSelection();
        if(action.ActionId=="deferred-replace")previews.Publish((++previewRevision,deferredReadonly));
        if (action.ActionId == "parent" && surfaces) releaseBackground.TrySetResult();
        if (action.ActionId == "content") source.UpdateContent(surfaces ? 101 : 1);
        if (action.ActionId == "preview-mode")
        {
            focusPreviews = true; surfaces = grid = grouped = modalMode = false; modalItem = null; reveal = null;
            source.PublishQuery(150, 100);
            entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.75"), 75));
        }
        if (action.ActionId == "preview-replace") { entry = null; source.PublishQuery(151, 100); }
        if (action.ActionId == "focus-placeholder")
        {
            activationReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            source.PublishQuery(97, 34);
            entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.33"), 33));
        }
        if (action.ActionId == "focus-placeholder-end")
        {
            activationReadGate?.TrySetResult(); activationReadGate = null;
            source.PublishQuery(0, 100); entry = null;
        }
        if (action.ActionId == "activation-mode")
        {
            activationReadGate?.TrySetResult(); activationReadGate = null;
            modalMode = grid = grouped = false; surfaces = true; modalItem = null;
            source.PublishQuery(300, 100);
            entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.75"), 75));
        }
        if (action.ActionId is "focus-default-replace" or "focus-default-republish")
        {
            activationReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            source.PublishQuery(97, 2);
            if (action.ActionId == "focus-default-replace") entry = CreateFocusRequest().EnterCollection(source, "items");
        }
        if (action.ActionId is "activation-refresh" or "activation-changed" or "activation-disabled")
        {
            activationReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            source.UpdateContent(action.ActionId == "activation-changed" ? 302 : action.ActionId == "activation-disabled" ? 303 : 301);
        }
        if (action.ActionId == "activation-release") activationReadGate?.TrySetResult();
        if (action.ActionId is "activation-selected" or "activation-busy" or "activation-ready")
        {
            activationReadGate?.TrySetResult(); activationReadGate = null;
            source.UpdateContent(action.ActionId == "activation-selected" ? 304 : action.ActionId == "activation-busy" ? 305 : 306);
        }
        if (action.ActionId == "activation-replace") { source.PublishQuery(300, 100); entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.75"), 75)); }
        if (action.ActionId == "activation-modal") { modalItem = 75; ++modalOpening; }
        if (action.ActionId == "context-mode")
        {
            modalMode = true; surfaces = true; grid = grouped = false; modalItem = null;
            source.PublishQuery(400, 100);
            entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.75"), 75));
        }
        if (action.ActionId == "context-refresh") source.UpdateContent(401);
        if (action.ActionId == "context-replace") source.PublishQuery(402, 100);
        if (action.ActionId == "modal-mode")
        {
            modalMode = true; surfaces = true; grid = grouped = false; modalItem = null;
            source.PublishQuery(200, 100);
            entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.75"), 75));
        }
        if (action.ActionId == "modal-dismiss") modalItem = null;
        if (action.ActionId == "modal-update") { ++modalRevision; source.UpdateContent(201); }
        if (action.ActionId == "modal-replace") source.PublishQuery(210, 100);
        if (action.ActionId == "grid") grid = !grid;
        if (action.ActionId == "groups") { grouped = !grouped; grid = true; source.UpdateContent(0); }
        if (action.ActionId == "surfaces") { surfaces = !surfaces; source.PublishQuery(surfaces ? 100 : 0, 100); }
        if (action.ActionId == "failure-mode") { surfaces = true; source.PublishQuery(500, 100); }
        if (action.ActionId == "group-label") { ++headerRevision; }
        if (action.ActionId == "group-partition") { grouped = true; repartitioned = !repartitioned; }
        if (action.ActionId == "focus-exact")
        {
            var opening = action with { FocusedCollectionItem = source.FocusTarget("items", new("item.75"), 75) };
            if (returnNavigation.PushFromCollectionAction(1, opening, source.Descriptor) != WidgetNavigationResult.Changed ||
                returnNavigation.Back() != WidgetNavigationResult.Changed)
                throw new InvalidOperationException("Native return fixture failed to navigate.");
            entry = returnNavigation.Value.CollectionReturnFocus!.Resolve("items", source.Descriptor);
        }
        if (action.ActionId == "focus-default") entry = CreateFocusRequest().EnterCollection(source, "items");
        if (action.ActionId == "focus-exact-85") entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.85"), 85));
        if (action.ActionId == "focus-wrong") entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("wrong-key"), 80));
        if (action.ActionId == "focus-stale")
        {
            entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.75"), 75));
            source.PublishQuery(3, 100);
        }
        if (action.ActionId == "focus-clear") entry = null;
        if (action.ActionId.StartsWith("continuity-", StringComparison.Ordinal))
        {
            entry = null; reveal = null; grid = grouped = surfaces = modalMode = false; modalItem = null;
            activationReadGate?.TrySetResult();
            var query = action.ActionId switch
            {
                "continuity-insert" => 601, "continuity-remove-before" => 602,
                "continuity-shuffle" => 603, "continuity-empty" => 604,
                "continuity-delayed" => 605, "continuity-remove-focused" => 606, _ => 600,
            };
            activationReadGate = query == 605 ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            source.PublishQuery(query, ContinuityOrder(query).Length);
        }
        if (action.ActionId.StartsWith("end-following-", StringComparison.Ordinal))
        {
            endFollowingMode = true; entry = null; reveal = null; grid = grouped = surfaces = modalMode = false; modalItem = null;
            deferredActivationMode=action.ActionId is "end-following-unobserved-defer" or "end-following-unobserved-middle";
            if(action.ActionId=="end-following-unobserved-defer")
            {
                deferredActivationSource.Publish("initial","initial",[],forceReset:true);
                deferredRevealIntent=CreateFocusRequest();
                reveal=deferredRevealIntent.DeferCollectionReveal(deferredActivationSource,"items");
            }
            else if(action.ActionId=="end-following-unobserved-middle")
            {
                deferredActivationSource.Publish("initial","initial",Enumerable.Range(0,20).ToArray());
                reveal=deferredRevealIntent!.RevealCollection(deferredActivationSource,"items",deferredActivationSource.FocusTarget("items",new("item.7"),7));
            }
            else if (action.ActionId == "end-following-start") endFollowingSource.Publish(endFollowingIdentity, endFollowingIdentity, Enumerable.Range(0, 30).ToArray(), forceReset: true);
            else if (action.ActionId == "end-following-empty") endFollowingSource.Publish(endFollowingIdentity, endFollowingIdentity, [], forceReset: true);
            else if(action.ActionId=="end-following-defer")
            {
                endFollowingSource.Publish(endFollowingIdentity,endFollowingIdentity,[],forceReset:true);
                deferredRevealIntent=CreateFocusRequest();
                reveal=deferredRevealIntent.DeferCollectionReveal(endFollowingSource,"items");
            }
            else if(action.ActionId=="end-following-defer-replace")
            {
                endFollowingSource.Publish(endFollowingIdentity,endFollowingIdentity,[],forceReset:true);
                reveal=deferredRevealIntent!.DeferCollectionReveal(endFollowingSource,"items");
            }
            else if(action.ActionId is "end-following-defer-complete" or "end-following-defer-middle")
            {
                endFollowingSource.Publish(endFollowingIdentity,"long",Enumerable.Range(0,20).ToArray());
                var target=action.ActionId=="end-following-defer-middle"?7:19;
                reveal=deferredRevealIntent!.RevealCollection(endFollowingSource,"items",endFollowingSource.FocusTarget("items",new("item."+target),target));
            }
            else if (action.ActionId == "end-following-long")
            {
                endFollowingSource.Publish(endFollowingIdentity, "long", Enumerable.Range(0, 20).ToArray());
                reveal = CreateFocusRequest().RevealCollection(endFollowingSource, "items", endFollowingSource.FocusTarget("items", new("item.19"), 19));
            }
            else if (action.ActionId == "end-following-reset")
            {
                endFollowingIdentity = endFollowingIdentity == "first" ? "second" : "first";
                endFollowingSource.Publish(endFollowingIdentity, endFollowingIdentity, Enumerable.Range(0, 36).ToArray());
            }
            else if (action.ActionId == "end-following-append")
                endFollowingSource.Publish(endFollowingIdentity, endFollowingIdentity, endFollowingSource.Items.Concat([endFollowingSource.Items.Max() + 1]).ToArray());
            else if (action.ActionId == "end-following-prepend")
                endFollowingSource.Publish(endFollowingIdentity, endFollowingIdentity, new[] { endFollowingSource.Items.Min() - 1 }.Concat(endFollowingSource.Items).ToArray());
            else if (action.ActionId == "end-following-roll")
                endFollowingSource.Publish(endFollowingIdentity, endFollowingIdentity, Enumerable.Range(endFollowingSource.Items.Max() + 1, 30).ToArray());
            else if (action.ActionId == "end-following-hold") viewportRecoveryGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            else if (action.ActionId == "end-following-release") viewportRecoveryGate?.TrySetResult();
            else if (action.ActionId == "end-following-delete-anchor") deleteRecoveryAnchor = true;
            else if (action.ActionId == "end-following-edit") endFollowingSource.Publish(endFollowingIdentity, "edited", endFollowingSource.Items);
            else if (action.ActionId is "end-following-grow" or "end-following-shrink")
                endFollowingSource.Publish(endFollowingIdentity, action.ActionId == "end-following-grow" ? "expanded" : endFollowingIdentity, endFollowingSource.Items);
        }
        if (action.ActionId is "reveal-exact" or "reveal-wrong" or "reveal-delayed")
        {
            entry = null; grid = grouped = surfaces = modalMode = false; modalItem = null;
            activationReadGate?.TrySetResult();
            activationReadGate = action.ActionId == "reveal-delayed" ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            source.PublishQuery(action.ActionId == "reveal-delayed" ? 97 : 0, 100);
            reveal = CreateFocusRequest().RevealCollection(source, "items", source.FocusTarget("items", new(action.ActionId == "reveal-wrong" ? "wrong-key" : "item.75"), 75));
        }
        if (action.ActionId == "reveal-clear") { reveal = null; entry = null; source.PublishQuery(0, 100); }
        if (action.ActionId == "reveal-republish") source.UpdateContent(0);
        if (action.ActionId == "reveal-replace") source.PublishQuery(0, 100);
        if (action.ActionId == "focus-delayed")
        {
            source.PublishQuery(99, 100);
            entry = CreateFocusRequest().EnterCollection(source, "items", source.FocusTarget("items", new("item.75"), 75));
        }
        if (action.ActionId == "focus-disabled")
        {
            source.PublishQuery(98, 100);
            entry = CreateFocusRequest().EnterCollection(source, "items");
        }
        Invalidate(); return ValueTask.CompletedTask;
    }
    private WidgetElement Collection()
    {
        if (wheelMode is not null)
        {
            var items = wheelMode switch
            {
                "wheel-rail" => UI.CollectionList("items", source, 150, "Games", ScrollAxis.Horizontal)
                    .WithDirectionalAnchor(FocusAnchorPoint.Center, 50),
                "wheel-grid" => UI.CollectionGrid("items", source, 180, 100, "Library", 5)
                    .WithDirectionalAnchor(FocusAnchorPoint.Center, 45),
                "wheel-group" => UI.CollectionList("items", source, 64, "Activity by date")
                    .WithDirectionalAnchor(FocusAnchorPoint.Leading, 25)
                    .Grouped(new("today", "Today", 3), new("yesterday", "Yesterday", 4), new("older", "Earlier", 93)),
                "wheel-list" => UI.CollectionList("items", source, 64, "Activity")
                    .WithDirectionalAnchor(FocusAnchorPoint.Leading, 25),
                _ => UI.CollectionList("items", source, 64, "Free scroll"),
            };
            return UI.FocusPresentationSurface(items, UI.Text("Default summary", "default-summary"), "summary-surface");
        }
        if(preferredProbeKey is {} preferred)return UI.CollectionList("items",source,64,"Preferred items").PreferredEntry(new(preferred));
        if(entryRebaseMode)return UI.CollectionList("items",entryRebaseSource,64,"Items",entryRebaseHorizontal?ScrollAxis.Horizontal:ScrollAxis.Vertical);
        if(refreshProbeMode)return UI.CollectionGrid("items",source,160,80,"Refresh items",4);
        if (endFollowingMode) return UI.FocusPresentationSurface(UI.CollectionList("items", deferredActivationMode?deferredActivationSource:endFollowingSource, 64, "Items"),
            UI.Text("", "end.preview.empty"), "end.preview.surface") with { Preview = new(280, 140, DelayMilliseconds: 100) { EnterButton = ControllerButton.X } };
        var element = grid ? UI.CollectionGrid("items", source, 180, 100, "Items", 5) : UI.CollectionList("items", source, 64, "Items");
        if(deferredMode)return UI.FocusPresentationSurface(element,UI.Text("","preview.empty"),"deferred.surface")
            with{Preview=new(360,280,DelayMilliseconds:100){SizeToContentHeight=true,EnterButton=deferredReadonly?null:deferredPrimary?ControllerButton.A:ControllerButton.X},PreviewSource=previews.Descriptor};
        if (focusPreviews) return UI.FocusPresentationSurface(element, UI.Text("No selection", "preview-default"), "preview-surface")
            with { Preview = new(320, 180, DelayMilliseconds: 100) };
        if (surfaces) return UI.BackgroundSurface(
            UI.FocusPresentationSurface(element.Shortcut(ControllerButton.X, "parent"), UI.Text("Default summary", "default-summary"), "summary-surface") with { RetainLastPresentation = true },
            "background-surface").UseFocusedDescendantArtwork();
        if (grouped && repartitioned) return element.Grouped(new("first", $"Section A {headerRevision}", 40), new("second", $"Section B {headerRevision}", 60)).Shortcut(ControllerButton.X, "parent");
        return (grouped ? element.Grouped(new("first", $"Section A {headerRevision}", 5), new("empty", "Empty section", 0),
            new("second", $"Section B {headerRevision}", 7), new("third", $"Section C {headerRevision}", 88)) : element).Shortcut(ControllerButton.X, "parent");
    }
    private static int[] EntryRebaseItems(int query)=>query is 1 or 3?Enumerable.Range(80,query==1?40:39).ToArray():Enumerable.Range(query==2?200:100,20).ToArray();
}
