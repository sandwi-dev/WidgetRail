using WidgetRail.PlatformBroker;
using WidgetRail.WidgetProtocol;

internal static partial class SourceTests
{
    private static async Task<HostCaptureSourceRequest> ReviewPrompt()
    {
        await Eventually(() => Task.FromResult(CaptureLibrarySourceRequests.Pending?.Review != null));
        return CaptureLibrarySourceRequests.Pending!;
    }

    private static async Task<CaptureSourceReviewResult> Approve(Task<CaptureSourceReviewResult> pending,
        BrokerWidgetIdentity? recipient = null, string[]? ids = null, bool allowed = true)
    {
        var prompt = await ReviewPrompt();
        Check(!CaptureLibrarySourceRequests.Decide("other",new(recipient, ids ?? [], _ => Task.FromResult(true))),
            "Stale prompt authorized another action");
        Check(CaptureLibrarySourceRequests.Decide(prompt.Id, new(recipient, ids ?? [], _ => Task.FromResult(allowed))),
            "Current review not accepted");
        return await pending;
    }

    internal static async Task Repair()
    {
        using var f = new Fixture();
        var previous = Owner with { PublisherId = "unsigned." + new string('a',64) };
        var next = new BrokerWidgetIdentity("widgetrail.test.alternative", "signed." + new string('b',64), "next");
        f.Write("one.png"); f.Write("secret.png");
        string second = Path.Combine(f.Root, "second");
        Directory.CreateDirectory(second);
        var link = await f.Store.AddSourceAsync(f.Provider, "Capture folder", previous, default);
        var sibling = await f.Store.AddSourceAsync(second, "Capture folder", previous, default);
        var before = (await f.Store.LinkAsync(new(link.Id, "one.png",
            new("first-link", [new(CaptureContextReferenceRole.Subject, "game", "original")])), previous, default)).Item;
        await f.Store.UpdateMetadataAsync(new(before.Id, before.MetadataRevision, "Photo", true), default);
        var secret = (await f.Store.LinkAsync(new(link.Id, "secret.png"), previous, default)).Item;
        await f.Store.RemoveLinkAsync(Reference(secret), default);
        var legacy = await f.Store.FoldersAsync(new(new()), default);
        Check(!System.Text.Json.JsonSerializer.Serialize(legacy).Contains("Summary"),"Legacy folders reply changed shape");
        var inventory = await f.Store.FoldersAsync(new(new()) { IncludeInventory = true }, default);
        Check(inventory.Items.Count == 3 && inventory.Items.Single(i => i.SourceId == link.Id).Summary is {Legacy:true, Hidden:1},
            "Folder summary missing or hidden count incorrect");
        Check(!inventory.Items.Any(i=>i.Label.Contains(f.Root)), "Public inventory exposed absolute path");
        Task<CaptureSourceReviewResult> Repair() => f.Store.ReviewSourceAsync(Owner, new(link.Id, "repair"), default);
        var cancelled = Repair();
        var prompt = await ReviewPrompt();
        Check(prompt.Review!.Path == f.Provider && prompt.Review.Count==2,"Host did not receive complete review");
        CaptureLibrarySourceRequests.Complete(prompt.Id,null);
        Check(!(await cancelled).Completed, "Cancelled repair completed");
        await Reject(() => Approve(Repair(), next, allowed:false), "permission_denied");
        await Reject(() => Approve(Repair(), previous), "permission_denied");
        Check((await f.Store.SourcesAsync(next, default)).Items.Count==0,"Failed repair granted access");
        Check((await Approve(Repair(), next)).Completed,"Repair failed");
        f.Store.Dispose(); f.Store = f.CreateStore();
        Check((await f.Store.SourcesAsync(previous,default)).Items.Single().Id == sibling.Id, "Repair touched another grant");
        Check((await f.Store.SourcesAsync(next,default)).Items.Single().Id == link.Id, "Repair did not survive restart");
        var restored = await f.Store.GetMetadataAsync(before.Id, default);
        Check(restored.IsFavorite && restored.Title=="Photo" && restored.ContextCount==1 &&
            restored.Revision == before.Revision && restored.Origin?.PublisherId == previous.PublisherId, "Repair lost metadata");
        await Reject(()=>f.Store.RemoveSourceAsync(link.Id,previous,default),"permission_denied");
        await CaptureLibraryStore.RetireSourceOwnersAsync(Path.Combine(f.Root,"index"), [previous], default);
        f.Write("new.png");
        await f.Store.LinkAsync(new(link.Id,"new.png"),next,default);
        Check((await f.Store.FoldersAsync(new(new()) { IncludeInventory = true }, default)).Items.Single(i=>i.SourceId==link.Id) is
            {Count:2, Summary: {Hidden:1, Legacy:false}}, "New capture, hidden item or owner missing after repair");
        Check((await Approve(f.Store.ReviewSourceAsync(Owner,new(link.Id,"disconnect"),default))).Completed, "Review disconnect failed");
        Check((await f.Store.SourcesAsync(next,default)).Items.Count == 0 && File.Exists(Path.Combine(f.Provider,"one.png")), "Disconnect removed original or retained grant");
    }

    internal static async Task RepairHistory()
    {
        using var f = new Fixture();
        var previous = Owner with { PublisherId = "unsigned." + new string('a', 64) };
        var next = new BrokerWidgetIdentity("fixture.photos", "signed." + new string('c', 64), "photo.instance");
        var link = await f.Store.AddSourceAsync(f.Provider, "Achievements", previous, default);
        f.Write("shot.png");
        var context = new CaptureSaveContext("screenshot", [
            new(CaptureContextReferenceRole.Subject, "game", "demo"),
            new(CaptureContextReferenceRole.Event, "achievement", "unlocked")]);
        var original = (await f.Store.LinkAsync(new(link.Id, "shot.png", context), previous, default)).Item;
        await f.Store.UpdateMetadataAsync(new(original.Id, original.MetadataRevision, "A victory", true), default);
        var annotated = await f.Store.GetMetadataAsync(original.Id, default);
        var copy = await f.Store.SaveEditedCopyAsync(Reference(annotated), new(new(1, 0, 0, 16, 16)),
            Owner, () => true, (_, _, output, _, token) => output.WriteAsync(f.Bytes, token).AsTask(), null, default);
        File.Move(Path.Combine(f.Provider, "shot.png"), Path.Combine(f.Root, "old.png"));
        f.Write("shot.png");
        var replacement = (await f.Store.LinkAsync(new(link.Id, "shot.png"), previous, default)).Item;
        Check(original.Id != replacement.Id && replacement.ContextCount == 0, "Replacement inherited history");
        async Task<string> Snapshot()
        {
            var saved = new List<string>();
            foreach (var id in new[] { original.Id, copy.Id, replacement.Id })
            {
                saved.Add(System.Text.Json.JsonSerializer.Serialize(await f.Store.GetMetadataAsync(id, default)));
                saved.Add(System.Text.Json.JsonSerializer.Serialize((await f.Store.GetContextsAsync(new(id), default)).Items));
            }
            return string.Join("|", saved);
        }
        var expected = await Snapshot();
        Check(expected.Contains("unlocked") && expected.Contains("demo") && expected.Contains("A victory"), "Missing associations");
        await Approve(f.Store.ReviewSourceAsync(Owner, new(link.Id, "repair"), default), next);
        f.Store.Dispose();
        f.Store = f.CreateStore();
        Check(expected == await Snapshot(), "History, edited copy, replacement or associations changed across repair");
        Check(File.ReadAllBytes(Path.Combine(f.Root, "old.png")).SequenceEqual(f.Bytes) &&
            File.ReadAllBytes(Path.Combine(f.Provider, "shot.png")).SequenceEqual(f.Bytes), "Originals changed");
        Check((await f.Store.SourcesAsync(next, default)).Items.Single().Id == link.Id, "Repair did not persist");
    }

    internal static async Task HandoffChanges()
    {
        using var f = new Fixture();
        f.Write("one.png");
        var source = await f.Store.AddSourceAsync(f.Provider, "Photos", Owner, default);
        var target = new BrokerWidgetIdentity("widgetrail.tests.new", "signed." + new string('b',64), "installed.new");
        var original = (await f.Store.LinkAsync(new(source.Id,"one.png"), Owner, default)).Item;
        var request = new CaptureSourceReviewRequest(source.Id, "repair");
        // Exercise two cached catalogs without racing the fixture's background scanner for the single writer lock.
        f.Store.Dispose();
        f.Store = f.CreateStore();
        using var other = f.CreateStore();
        Check((await other.SourcesAsync(Owner,default)).Items.Single().Id == source.Id, "Missing original grant");
        using var cancellation = new CancellationTokenSource();
        var cancelled = f.Store.ReviewSourceAsync(Owner,request,cancellation.Token);
        var abandoned = await ReviewPrompt();
        cancellation.Cancel();
        try { await cancelled; throw new Exception("Cancelled review accepted"); }
        catch (OperationCanceledException) { }
        Check(!CaptureLibrarySourceRequests.Decide(abandoned.Id,new(target,[], _=>Task.FromResult(true))),"Late approval accepted");
        // An interrupted pending file never supplants a committed grant.
        File.WriteAllText(Path.Combine(f.Root,"index","source-"+source.Id+".grant.pending"),"{");
        Check((await f.Store.SourcesAsync(Owner,default)).Items.Single().Id == source.Id, "Pending file stole grant");
        await Approve(f.Store.ReviewSourceAsync(Owner,request,default), target);
        Check((await other.SourcesAsync(Owner,default)).Items.Count==0,"Stale cache retained previous authority");
        await Reject(()=>other.RemoveSourceAsync(source.Id,Owner,default),"permission_denied");
        await Reject(()=>other.LinkAsync(new(source.Id,"one.png"),Owner,default),"permission_denied");
        await Approve(f.Store.ReviewSourceAsync(Owner,request,default), target);
        Check((await f.Store.GetMetadataAsync(original.Id,default)).Revision == original.Revision,"Repeat review changed media");
        var changed = f.Store.ReviewSourceAsync(Owner,request,default);
        await ReviewPrompt();
        await f.Store.RemoveSourceAsync(source.Id,target,default);
        await Reject(()=>Approve(changed,target),"capture_library_source_unavailable");
        Check(File.Exists(Path.Combine(f.Provider,"one.png")), "Stale grant affected media");
    }

    internal static async Task InterruptedCleanup()
    {
        using var f = new Fixture();
        for (var i = 0; i < 4; i++) f.Write($"set/{i}.png");
        var source = await f.Store.AddSourceAsync(f.Provider, "Photos", Owner, default);
        await Eventually(async () => (await f.Store.QueryAsync(new(new()), default)).TotalCount == 4);
        var originals = Path.Combine(f.Root, "originals");
        Directory.Move(Path.Combine(f.Provider, "set"), originals);
        var unavailable = new CaptureLibraryQuery { UnavailableOnly = true };
        await Eventually(async () => (await f.Store.QueryAsync(new(unavailable), default)).TotalCount == 4);
        f.Store.Dispose();
        f.Store = f.CreateStore();
        var request = new CaptureSourceReviewRequest(source.Id, "cleanup");
        var offline = Path.Combine(f.Root, "offline");
        Directory.Move(f.Provider, offline);
        try
        {
            await Reject(() => f.Store.ReviewSourceAsync(Owner, request, default), "capture_library_source_unavailable");
            Check(CaptureLibrarySourceRequests.Pending == null, "Unavailable folder offered cleanup");
        }
        finally { Directory.Move(offline, f.Provider); }
        using var cancellation = new CancellationTokenSource();
        var cleanup = f.Store.ReviewSourceAsync(Owner, request, cancellation.Token);
        var prompt = await ReviewPrompt();
        var selected = prompt.Review!.Missing.Select(i => i.Id).ToArray();
        Check(selected.Length == 4, "Offline root lost missing records");
        var checks = 0;
        Check(CaptureLibrarySourceRequests.Decide(prompt.Id, new(null, selected, _ =>
        {
            // A batch approval, then one check immediately before each removal.
            if (++checks == 3) cancellation.Cancel();
            return Task.FromResult(true);
        })), "Cleanup decision rejected");
        try { await cleanup; throw new Exception("Cleanup ignored cancellation"); }
        catch (OperationCanceledException) { }
        f.Store.Dispose();
        f.Store = f.CreateStore();
        var retry = f.Store.ReviewSourceAsync(Owner, request, default);
        var remaining = await ReviewPrompt();
        Check(remaining.Review!.Missing.Select(i => i.Id).SequenceEqual(selected.Skip(1)), "Restart lost unprocessed entries");
        CaptureLibrarySourceRequests.Complete(remaining.Id, null);
        await retry;
        Check(Directory.EnumerateFiles(originals).Count() == 4, "Cleanup altered original files");
    }

    internal static async Task ReviewBatch()
    {
        using var f = new Fixture();
        for(int i = 0; i < 66; i++) f.Write($"group/{i}.png");
        var source = await f.Store.AddSourceAsync(f.Provider, "Batch", Owner, default);
        await Eventually(async()=> (await f.Store.QueryAsync(new(new()),default)).TotalCount==66);
        Directory.Move(Path.Combine(f.Provider,"group"),Path.Combine(f.Root,"moved"));
        var filter = new CaptureLibraryQuery { UnavailableOnly = true };
        await Eventually(async()=> (await f.Store.QueryAsync(new(filter),default)).TotalCount==66);
        Task<CaptureSourceReviewResult> Clean() => f.Store.ReviewSourceAsync(Owner,new(source.Id,"cleanup"),default);
        var first = Clean();
        var prior=(await ReviewPrompt()).Review!;
        Check(prior.HasMore && prior.Missing.Count==64, "Unbounded review or missing remainder");
        var ids=prior.Missing.Select(m=>m.Id).ToArray();
        var partial = await Approve(first,ids:ids[..63]);
        Check(partial.Removed == 63 && (await f.Store.QueryAsync(new(filter),default)).TotalCount==3,"Unselected media removed");
        await Reject(()=>Approve(Clean(),ids:[ids[0]]),"invalid_payload");
        var second = Clean();
        var pending=(await ReviewPrompt()).Review!;
        Check(!pending.HasMore && pending.Missing.Count==3,"Review remainder incorrect");
        Check((await Approve(second,ids:pending.Missing.Select(m=>m.Id).ToArray())).Removed==3,"Second cleanup incomplete");
        var repeat=Clean();
        var none=await ReviewPrompt();
        Check(none.Review!.Missing.Count==0, "Cleaned records returned");
        CaptureLibrarySourceRequests.Complete(none.Id, null);
        await repeat;
        Check(Directory.EnumerateFiles(Path.Combine(f.Root,"moved")).Count()==66, "Original files affected");
    }

    internal static async Task ReviewMissing()
    {
        using var f = new Fixture();
        var link = await f.Store.AddSourceAsync(f.Provider, "Photos", Owner, default);
        var items = new List<CaptureLibraryItem>();
        foreach (var path in new[] {"one.png","two.png","three.png","hidden.png","four.png"})
        {
            f.Write(path);
            items.Add((await f.Store.LinkAsync(new(link.Id,path),Owner,default)).Item);
        }
        await f.Store.RemoveLinkAsync(Reference(items[3]), default);
        foreach(var path in new[]{"one.png","two.png","three.png","hidden.png"})
            File.Move(Path.Combine(f.Provider,path), Path.Combine(f.Root,path));
        await Eventually(async () => (await f.Store.QueryAsync(new(new() { UnavailableOnly=true }), default)).TotalCount==3);
        var inventory=(await f.Store.FoldersAsync(new(new()) { IncludeInventory = true },default)).Items.Single(i=>i.SourceId==link.Id);
        Check(inventory is {Count:4, Summary: {Unavailable:3, Hidden:1}},"Hidden or unavailable counts overlap");
        Task<CaptureSourceReviewResult> Clean() => f.Store.ReviewSourceAsync(Owner,new(link.Id,"cleanup"),default);
        var cancel=Clean();
        var prompt=await ReviewPrompt();
        Check(prompt.Review!.Missing.Count==3 && !prompt.Review.Missing.Any(i=>i.Id==items[3].Id),"Hidden included");
        CaptureLibrarySourceRequests.Complete(prompt.Id,null);
        Check(!(await cancel).Completed,"Cancellation ignored");
        await Reject(()=>Approve(Clean(), ids:[items[4].Id]),"invalid_payload");
        var task=Clean(); await ReviewPrompt();
        File.Move(Path.Combine(f.Root,"two.png"), Path.Combine(f.Provider,"two.png"));
        f.Write("three.png");
        var result=await Approve(task,ids:items.Take(3).Select(i=>i.Id).ToArray());
        Check(result is {Completed:true,Removed:1,Skipped:2,Failed:0}, "Unexpected cleanup counts: "+result);
        Check(File.Exists(Path.Combine(f.Provider,"two.png")) && File.Exists(Path.Combine(f.Provider,"three.png")),"Cleanup touched restored files");
        f.Store.Dispose(); f.Store=f.CreateStore();
        Check((await f.Store.SourcesAsync(Owner, default)).Items.Single().Id == link.Id,"Connection lost");
        Check(!(await f.Store.QueryAsync(new(new()), default)).Items.Any(i=>i.Id==items[0].Id),"Metadata returned");
        Check((await f.Store.FoldersAsync(new(new()) { IncludeInventory = true },default)).Items.Single(i=>i.SourceId==link.Id).Summary?.Hidden==1,"Hidden entry lost");
        f.Write("five.png");
        await f.Store.LinkAsync(new(link.Id,"five.png"),Owner,default);
        var pending=Clean(); await ReviewPrompt();
        var oldFolder=Path.Combine(f.Root,"moved");
        Directory.Move(f.Provider,oldFolder);
        Directory.CreateDirectory(f.Provider);
        await Reject(()=>Approve(pending),"capture_library_source_unavailable");
    }
}
