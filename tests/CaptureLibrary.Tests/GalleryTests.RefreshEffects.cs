using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static partial class GalleryTests
{
    internal static async Task ExpiredPreviewRemoval()
    {
        await using var fixture = new GalleryFixture();
        await fixture.Start();
        bool removed = false;
        int reads = 0;
        fixture.OpenOverride = (request, _) =>
        {
            if (removed) throw new WidgetCapabilityException("capture_library_not_found", "removed");
            return ValueTask.FromResult(fixture.Items.Single(i => i.Id == request.Id).Media with
            {
                Id = Guid.NewGuid().ToString("N"), Origin = CaptureAttachmentOrigin.SavedLibrary,
                ExpiresAtUnixMilliseconds = DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeMilliseconds()
            });
        };
        using var host = await OpenEditingSource(fixture);
        fixture.MetadataOverride = (request, _) =>
        {
            Interlocked.Increment(ref reads);
            if (removed) throw new WidgetCapabilityException("capture_library_not_found", "removed");
            return ValueTask.FromResult(fixture.Items.Single(i=>i.Id==request.Id));
        };
        for (int i=0;i<3;i++)
        {
            await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget, WidgetLifecycleState.Background);
            var prior = Volatile.Read(ref reads);
            removed = true;
            await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget, WidgetLifecycleState.Interactive);
            await fixture.Until(()=>Volatile.Read(ref reads)>prior && !fixture.Busy && !fixture.Notifications.IsEmpty);
        }
        Check(fixture.Notifications.Count == 1 && fixture.LastFeedback?.Contains("removed outside")==true,
            "Expired preview retried a removed capture: " + string.Join(" | ",fixture.Notifications.Select(n=>n.Body)));
        Check(Preview(fixture)==null && fixture.Node("capture-library.back")!=null, "Removed preview retained an expired attachment");
        Check(fixture.Node("capture-library.delete")==null && fixture.Node("capture-library.edit-copy")==null &&
            fixture.Node("capture-library.unavailable")?.Text?.Contains("removed")==true,
            "Removed preview offered stale actions");
    }

    internal static async Task ExpiredPreviewRevision()
    {
        foreach (var scenario in new[] { "unchanged", "changed", "replaced-during-open", "removed-during-open" })
        {
            await using var fixture = new GalleryFixture();
            await fixture.Start();
            var original = Guid.NewGuid().ToString("N");
            var replacement = Guid.NewGuid().ToString("N");
            bool removed = false;
            int reads = 0;
            fixture.OpenOverride = (request, _) =>
            {
                var first = fixture.Opened == 1;
                if (!first && scenario == "replaced-during-open")
                    fixture.Items[0] = fixture.Items[0] with { Revision = 2 };
                if (!first && scenario == "removed-during-open")
                {
                    removed = true;
                    throw new WidgetCapabilityException("capture_library_not_found", "removed");
                }
                return ValueTask.FromResult(fixture.Items.Single(i=>i.Id==request.Id).Media with
                {
                    Id = first ? original : replacement, Origin = CaptureAttachmentOrigin.SavedLibrary,
                    ExpiresAtUnixMilliseconds = DateTimeOffset.UtcNow.AddMinutes(first ? -1 : 2).ToUnixTimeMilliseconds()
                });
            };
            using var host = await OpenEditingSource(fixture);
            await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget,WidgetLifecycleState.Background);
            if (scenario == "changed") fixture.Items[0] = fixture.Items[0] with { Revision = 2 };
            fixture.MetadataOverride = (request, _) =>
            {
                Interlocked.Increment(ref reads);
                if (removed) throw new WidgetCapabilityException("capture_library_not_found", "removed");
                return ValueTask.FromResult(fixture.Items.Single(i=>i.Id==request.Id));
            };
            await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget,WidgetLifecycleState.Interactive);
            await fixture.Until(()=>Volatile.Read(ref reads)>0 && !fixture.Busy && fixture.Released>0 &&
                (scenario=="unchanged" || !fixture.Notifications.IsEmpty));
            Check(fixture.Opened == (scenario=="changed" ? 1 : 2), "Unexpected open count: "+scenario);
            if (scenario=="unchanged")
                Check(Preview(fixture)?.Id==replacement && fixture.Released==1 && fixture.Notifications.IsEmpty,
                    "Valid preview failed to renew");
            else
                Check(Preview(fixture)==null && fixture.Notifications.Count==1 &&
                    fixture.Released==(scenario=="replaced-during-open" ? 2 : 1) &&
                    fixture.LastFeedback?.Contains(removed ? "removed outside" : "changed outside")==true,
                    "A stale preview acquired new authority or leaked a lease: "+scenario);
            if (scenario!="unchanged")
            {
                Check(fixture.Node("capture-library.delete")==null && fixture.Node("capture-library.edit-title")==null &&
                    fixture.Node("capture-library.unavailable")?.Text?.Contains(removed?"removed":"changed")==true,
                    "Stale preview offered actions for the wrong revision");
                await fixture.Action("capture-library.back");
                await fixture.Until(()=>fixture.Collection!=null && !fixture.Busy);
            }
        }
    }

    internal static async Task PreviewChangeNotifications()
    {
        await using var fixture = new GalleryFixture();
        await fixture.Start(); using var host = await OpenEditingSource(fixture);
        int metadataReads = 0;
        var initial = fixture.Items[0].Id;
        var missing = false;
        fixture.MetadataOverride = (request, _) =>
        {
            Interlocked.Increment(ref metadataReads);
            if (request.Id == initial && missing)
                throw new WidgetCapabilityException("capture_library_not_found", "Removed");
            return ValueTask.FromResult(fixture.Items.Single(item => item.Id == request.Id));
        };
        int Warnings() => fixture.Notifications.Count(n => n.Body?.Contains("changed outside") == true);
        int Removed() => fixture.Notifications.Count(n => n.Body?.Contains("removed outside") == true);
        async Task Reopen()
        {
            await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget, WidgetLifecycleState.Background);
            var before = Volatile.Read(ref metadataReads);
            await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget, WidgetLifecycleState.Interactive);
            await fixture.Until(() => Volatile.Read(ref metadataReads) > before && !fixture.Busy);
        }
        fixture.Items[0] = fixture.Items[0] with { Revision = 2 };
        fixture.Notify();
        await fixture.Until(() => Warnings() == 1);
        for (int i=0;i<3;i++) await Reopen();
        Check(Warnings() == 1, "Unchanged preview warned again on activation");
        fixture.Items[0] = fixture.Items[0] with { Revision = 3 };
        fixture.Notify();
        await fixture.Until(() => Warnings() >= 2);
        fixture.Signal();
        await Task.Delay(250);
        Check(Warnings() == 2, "Reopening or rechecking the same stale preview repeated a warning");
        missing = true;
        fixture.Notify();
        await fixture.Until(() => Removed() == 1);
        await Reopen();
        Check(Removed() == 1 && Warnings() == 2, "Removal warned twice or became a modification");
        await fixture.Action("capture-library.viewer.next");
        await fixture.Until(() => !fixture.Busy && fixture.Node("capture-library.edit-title")?.TextEntryValue == "Capture 2");
        await Reopen();
        Check(Removed() == 1 && Warnings() == 2, "Warning followed the user to an unrelated preview");
    }

    internal static async Task GalleryAnchorDoesNotWarn()
    {
        await using var fixture = new GalleryFixture();
        await fixture.Start();
        using var host = await OpenEditingSource(fixture);
        var original = fixture.Items[0];
        int reads = 0;
        fixture.MetadataOverride = (request,_) =>
        {
            Interlocked.Increment(ref reads);
            return ValueTask.FromResult(fixture.Items.Single(i => i.Id == request.Id));
        };
        await fixture.Action("capture-library.back");
        await fixture.Until(() => !fixture.Busy && fixture.Collection != null &&
            fixture.View().FocusGroupEntryRequest?.IndexedItem?.ItemKey == original.Id);
        fixture.Items[0] = original with { Revision = original.Revision+1 };
        fixture.Items.Insert(0,original with { Id = 4.ToString("x32"), Title = "New capture" });
        fixture.Notify();
        await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 4);
        Check(fixture.View().FocusGroupEntryRequest?.IndexedItem?.ItemKey==original.Id,
            "A changed capture lost the requested gallery return key");
        Check(fixture.Notifications.IsEmpty && Volatile.Read(ref reads)==0,
            "A gallery anchor was treated as a preview: "+fixture.LastFeedback);
        fixture.Items.RemoveAt(0);
        fixture.Notify();
        await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 3);
        fixture.Items.RemoveAt(0);
        fixture.Notify();
        await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 2);
        Check(fixture.Notifications.IsEmpty && Volatile.Read(ref reads)==0,
            "Removing an old gallery anchor requested a stale preview");
    }

    internal static Task WatchReadCannotWarnNewPreview() => WatchReadEffects(back: false);
    internal static Task WatchReadCannotRemapNewBack() => WatchReadEffects(back: true);
    private static async Task WatchReadEffects(bool back)
    {
        await using var fixture = new GalleryFixture();
        await fixture.Start(); using var host = await OpenEditingSource(fixture);
        var originalId = fixture.Items[0].Id; var nextId = fixture.Items[1].Id;
        var openEntered = Signal(); var openFinish = Signal();
        var oldMetadataEntered = Signal(); var oldMetadataFinish = Signal();
        var backReleaseEntered = Signal(); var backReleaseFinish = Signal();
        var returnQueryEntered = Signal(); var returnQueryFinish = Signal();
        var publication = Signal();
        EventHandler<WidgetInvalidatedEventArgs> invalidated = (_, _) => publication.TrySetResult();
        fixture.OpenOverride = async (request, _) =>
        {
            openEntered.TrySetResult(); await openFinish.Task;
            return fixture.Items.Single(item => item.Id == request.Id).Media with
            { Id = Guid.NewGuid().ToString("N"), Origin = CaptureAttachmentOrigin.SavedLibrary };
        };
        fixture.MetadataOverride = async (request, _) =>
        {
            if (request.Id == originalId) { oldMetadataEntered.TrySetResult(); await oldMetadataFinish.Task; }
            return fixture.Items.Single(item => item.Id == request.Id);
        };
        try
        {
            // Next is admitted under revision1 before an external change.
            await fixture.Action("capture-library.viewer.next"); await openEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            fixture.Items[0] = fixture.Items[0] with { Revision = fixture.Items[0].Revision + 1 };
            fixture.Items.Add(fixture.Items[0] with { Id = 4.ToString("x32"), Title = "New capture" });
            fixture.Notify(); await oldMetadataEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            openFinish.TrySetResult();
            await fixture.Until(() => !fixture.Busy && fixture.Node("capture-library.edit-title")?.TextEntryValue == "Capture 2");
            if (back)
            {
                fixture.ReleaseOverride = async (_, _) =>
                { backReleaseEntered.TrySetResult(); await backReleaseFinish.Task; return new(true); };
                await fixture.Action("capture-library.back"); await backReleaseEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            fixture.Widget.Invalidated += invalidated;
            oldMetadataFinish.TrySetResult();
            await publication.Task.WaitAsync(TimeSpan.FromSeconds(3));
            fixture.Widget.Invalidated -= invalidated;
            if (back)
            {
                // Back reconciles the gallery without reading the old preview.
                // Hold that reconciliation until the stale read has been checked.
                fixture.BeforeQuery = async _ => { returnQueryEntered.TrySetResult(); await returnQueryFinish.Task; };
                backReleaseFinish.TrySetResult();
                await returnQueryEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(fixture.Collection?.IndexedCollection?.Count == 4,
                    "Ignoring stale preview effects also discarded current library data.");
                Check(fixture.View().FocusGroupEntryRequest?.IndexedItem?.ItemKey != originalId,
                    "An old watch read remapped the new Back request using the previous capture's position.");
            }
            Check(fixture.LastFeedback?.Contains("changed outside", StringComparison.Ordinal) != true,
                "An old watch read attached the previous capture's warning to a newer preview/route.");
            if (back)
            {
                returnQueryFinish.TrySetResult();
                await fixture.Until(() => !fixture.Busy && fixture.View().FocusGroupEntryRequest?.IndexedItem?.ItemKey == nextId);
            }
            else Check(fixture.Node("capture-library.edit-title")?.TextEntryValue == "Capture 2",
                "Background metadata replaced the explicitly selected next capture.");
        }
        finally
        {
            fixture.Widget.Invalidated -= invalidated;
            openFinish.TrySetResult(); oldMetadataFinish.TrySetResult(); backReleaseFinish.TrySetResult(); returnQueryFinish.TrySetResult();
        }
        static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
