using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class WidgetLoadedCollectionTests
{
    internal static async Task Run()
    {
        var input = Enumerable.Range(0, 10000).Select(index => new Item("item-" + index, "Value " + index)).ToArray();
        await MovesAsync(input);
        var widget = new Fixture(input);
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        try
        {
            input[0] = new("mutated", "Caller changed its array");
            Check(widget.Source.Items[0].Key == "item-0", "Published list borrowed the caller's mutable array.");
            Check(widget.Source.IndexOf(new("item-9999"), 0) == 9999 &&
                  widget.Source.IndexOf(new("item-9999"), 9999) == 9999 &&
                  widget.Source.IndexOf(new("removed"), 9999) == -1, "A hint replaced occurrence identity.");
            using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "loaded");
            Check(widget.Renders == 0 && widget.Source.Descriptor.Count == 10000, "Loaded list eagerly rendered rows or capped count.");
            using var deep = await host.AcquireAsync("items", 9999, 1);
            Check(widget.Renders == 1 && deep.Range.Items[0].Key == "item-9999", "Deep range was not lazy.");
            var before = widget.Source.Descriptor;
            Check(before.EndFollowingEpoch == 1, "End following did not begin with an explicit continuity domain.");
            Check(widget.Source.Publish("initial", "context", widget.Source.Items) == WidgetLoadedCollectionChange.Unchanged &&
                widget.Source.Descriptor == before, "Unchanged publication changed authority.");
            var copy = widget.Source.Items.ToArray();
            copy[9999] = copy[9999] with { Label = "Updated" };
            var keyReads = widget.KeyReads;
            Check(widget.Source.Publish("initial", "updated-context", copy) == WidgetLoadedCollectionChange.Content,
                "Content change replaced membership.");
            Check(widget.KeyReads - keyReads == 1, "Updating one immutable item recomputed every occurrence key.");
            Check(widget.Source.Descriptor.QueryGeneration == before.QueryGeneration &&
                widget.Source.Descriptor.ContentRevision > before.ContentRevision, "Content update lost query identity.");
            Check(widget.Source.Descriptor.EndFollowingEpoch == before.EndFollowingEpoch, "Content change reset end-following domain.");
            Check(deep.RouteAction("item-9999", ControllerButton.A) is null, "Retired content accepted an old row action.");
            host.PublishSnapshot();
            using var updated = await host.AcquireAsync("items", 9999, 1);
            Check(updated.Range.Items[0].Root.Text == "updated-context:Updated", "Range did not capture new context/item content.");
            Check(updated.RouteAction("item-9999", ControllerButton.A) == WidgetOperationAdmission.Enqueued,
                "Current loaded row did not admit its action.");
            Check(await widget.Action.Task.WaitAsync(TimeSpan.FromSeconds(3)) == "updated-context:Updated",
                "Action did not retain its captured context/item.");

            var oldQuery = widget.Source.Descriptor.QueryGeneration;
            Check(widget.Source.Publish("different-filter", "updated-context", copy) == WidgetLoadedCollectionChange.Query &&
                widget.Source.Descriptor.QueryGeneration > oldQuery, "Same keys concealed a semantic query change.");
            Check(widget.Source.Descriptor.EndFollowingEpoch == before.EndFollowingEpoch + 1, "Equal keys bridged end following into a different semantic identity.");
            var priorEndEpoch = widget.Source.Descriptor.EndFollowingEpoch;
            oldQuery = widget.Source.Descriptor.QueryGeneration;
            Check(widget.Source.Publish("different-filter", "updated-context", copy, forceReset: true) == WidgetLoadedCollectionChange.Query &&
                widget.Source.Descriptor.QueryGeneration > oldQuery, "Explicit reset did not retire authority.");
            Check(widget.Source.Descriptor.EndFollowingEpoch == priorEndEpoch + 1, "Force reset retained end-following authority.");
            widget.Source.Publish("small", "small-context", [new("duplicate.1", "Same"), new("duplicate.2", "Same")]);
            host.PublishSnapshot();
            Check(Find(host.CurrentSnapshot.Root, "items").IndexedOccurrenceKeys is null, "Semantic replacement bridged occurrence memory from a different context.");
            priorEndEpoch = widget.Source.Descriptor.EndFollowingEpoch;
            var priorAppendQuery = widget.Source.Descriptor.QueryGeneration;
            using var retainedPrefix = await host.AcquireAsync("items", 0, 1);
            widget.Source.Publish("small", "small-context", [new("duplicate.1", "Same"), new("duplicate.2", "Same"), new("third", "Third")]);
            host.PublishSnapshot();
            Check(Find(host.CurrentSnapshot.Root, "items").IndexedOccurrenceKeys!.Count == 3,
                "Small complete query did not publish bounded continuity keys.");
            Check(widget.Source.Descriptor.EndFollowingEpoch == priorEndEpoch, "Live append changed the semantic end-following domain.");
            Check(widget.Source.Descriptor.QueryGeneration == priorAppendQuery && widget.Source.Descriptor.RetainsAppendedPrefix,
                "Unchanged finite prefix retired its query instead of preserving exact row authority.");
            Check(retainedPrefix.RouteAction("duplicate.1", ControllerButton.A) == WidgetOperationAdmission.Enqueued,
                "Appending an unchanged prefix retired its admitted row action.");
            widget.Source.Publish("small", "small-context", [new("duplicate.1", "Edited"), new("duplicate.2", "Same"), new("third", "Third")]);
            host.PublishSnapshot();
            Check(retainedPrefix.RouteAction("duplicate.1", ControllerButton.A) is null,
                "Editing a retained prefix left its old row action current.");
            Check(ViewSnapshotValidator.Validate(host.CurrentSnapshot with { ProtocolVersion = 117 }).Any(issue => issue.Code.Contains("version", StringComparison.OrdinalIgnoreCase)),
                "End following was accepted by an older protocol consumer.");
            widget.Source.Publish("small", "small-context", [new("duplicate.2", "Same"), new("duplicate.1", "Same")]);
            Check(widget.Source.Descriptor.EndFollowingPreviousQuery is null, "Reorder/removal falsely claimed append provenance.");
            Check(widget.Source.Descriptor.ContentRevision == 0, "Reordering was misclassified as content.");
            try
            {
                widget.Source.Publish("bad", "bad", [new("same", "First"), new("same", "Second")]);
                throw new InvalidOperationException("Duplicate occurrence keys were accepted.");
            }
            catch (ArgumentException) { }
            Check(widget.Source.Items.Count == 2 && widget.Source.Context == "small-context", "Invalid publication changed committed state.");
            widget.Source.Publish("empty", "empty", []);
            Check(widget.Source.Descriptor.Count == 0, "Empty publication retained rows.");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        var retained = new RetentionFixture();
        await WidgetTestHost.InitializeAsync(retained);
        var contexts = PublishRetiredContexts(retained);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Check(contexts.Take(contexts.Count - 1).All(reference => !reference.IsAlive) && contexts[^1].IsAlive,
            "Loaded source retained retired publication contexts.");
        GC.KeepAlive(retained);
        await WidgetTestHost.DestroyAsync(retained);
    }

    private static List<WeakReference> PublishRetiredContexts(RetentionFixture fixture)
    {
        var references = new List<WeakReference>();
        for (var i = 0; i < 64; ++i)
        {
            var context = new object();
            fixture.Source.Publish("identity", context, fixture.Source.Items);
            references.Add(new(context));
        }
        return references;
    }

    private sealed class RetentionFixture : Widget
    {
        internal readonly WidgetLoadedCollection<object, int> Source;
        internal RetentionFixture() => Source = CreateLoadedCollection<object, int>("retention", "identity", new object(), [1], new()
        {
            ItemKey = value => new("item-" + value),
            RenderItem = (_, _, ids) => UI.Button("Item", "open", ids.Id("row")),
            OnAction = (_, _, _, _) => ValueTask.CompletedTask,
        });
        public override WidgetView Render() => new(UI.Stack("root"));
    }

    private sealed record Item(string Key, string Label);
    private sealed class Fixture : Widget
    {
        internal readonly WidgetLoadedCollection<string, Item> Source;
        internal int Renders;
        internal int KeyReads;
        internal readonly TaskCompletionSource<string> Action = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Fixture(IReadOnlyList<Item> items, bool moves=false) => Source = CreateLoadedCollection<string, Item>("loaded-source", "initial", "context", items, new()
        {
            PreserveOccurrences = true,
            FollowEnd = !moves,
            ReportLargeMoves = moves,
            ItemKey = item => { KeyReads++; return new(item.Key); },
            RenderItem = (context, item, ids) => { Renders++; return UI.Button(context + ":" + item.Label, "open", ids.Id("row")); },
            OnAction = (context, item, _, _) => { Action.TrySetResult(context + ":" + item.Label); return ValueTask.CompletedTask; },
        });
        public override WidgetView Render() => new(UI.Stack("root", UI.CollectionList("items", Source, 48, "Items")), "items", ActiveInputScopeId: "root");
    }

    private static async Task MovesAsync(Item[] input)
    {
        var widget = new Fixture(input, moves:true);
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        try
        {
            using var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"moves");
            using var old = await host.AcquireAsync("items",9999,1);
            var rows=input.ToList();
            var last=rows[^1];
            rows.RemoveAt(9999);
            rows.Insert(3,last);
            widget.Source.Publish("initial","context",rows);
            var descriptor=widget.Source.Descriptor;
            var move=descriptor.Move!;
            Check(move is { From:9999, To:3, Key:"item-9999" } &&
                Enumerable.Range(0,input.Length).All(i=>rows[move.Map(i)]==input[i]),"Move changed another occurrence");
            Check(old.RouteAction(last.Key,ControllerButton.A)==null,"Stale action survived move");
            var snapshot=widget.RenderSnapshot("moves",2);
            // Indexed widgets negotiate the current protocol because rows are
            // realized later. The move itself still requires exactly version 162.
            Check(snapshot.ProtocolVersion==ProtocolConstants.CurrentVersion &&
                ViewSnapshotValidator.Validate(snapshot with { ProtocolVersion = ProtocolConstants.IndexedMoveVersion }).Count==0 &&
                ViewSnapshotValidator.Validate(snapshot with { ProtocolVersion = ProtocolConstants.IndexedMoveVersion-1 })
                    .Any(e=>e.Code=="feature_requires_version"),"Move version gate changed");
            Check(
                Find(snapshot.Root,"items").IndexedOccurrenceKeys==null && widget.Renders==1,"Move was not bounded");
            var roundTrip=SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot));
            Check(Find(roundTrip.Root,"items").IndexedCollection?.Move==move,"Move delta lost on wire");
            host.PublishSnapshot();
            using var current=await host.AcquireAsync("items",3,1);
            Check(current.Range.Items[0].Key==last.Key && current.RouteAction(last.Key,ControllerButton.A)==WidgetOperationAdmission.Enqueued,
                "Moved occurrence did not acquire new authority");
            foreach (var invalid in new[] { move with { From = -1 },move with { To=rows.Count },move with { To=move.From }, move with {Key=""} })
            {
                try { IndexedCollectionContract.ValidateDescriptor(descriptor with {Move=invalid}); throw new Exception("Accepted invalid move"); }
                catch (ArgumentException) { }
            }
            rows.Reverse();
            widget.Source.Publish("initial","context",rows);
            Check(widget.Source.Descriptor.Move==null,"Shuffle retained move proof");
            widget.Source.Publish("different","context",input);
            Check(widget.Source.Descriptor.Move==null,"Move crossed query identity");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    private static ViewNode Find(ViewNode node, string id) => node.Id == id ? node : node.Children.Select(child => FindOrNull(child, id)).First(result => result is not null)!;
    private static ViewNode? FindOrNull(ViewNode node, string id) => node.Id == id ? node : node.Children.Select(child => FindOrNull(child, id)).FirstOrDefault(result => result is not null);
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
