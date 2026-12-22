using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static partial class GalleryTests
{
    internal static async Task ExplicitRefreshRestartsEndedWatches()
    {
        // Both initial streams have ended by the time Refresh is requested.
        // The replacement streams remain live to prove subsequent delivery.
        await using var fixture = new GalleryFixture((builder, _) => builder
            .WithResponse(WidgetCaptureLibraryCapabilities.List, new CaptureLibraryPage([], 0, 0, 0)))
            { EndInitialSubscriptions = true };
        await fixture.Start();
        await fixture.Until(() => fixture.ReplayReads == 1);
        await fixture.Action("capture-library.refresh");
        await fixture.Until(() => fixture.LibrarySubscriptions == 2 && fixture.ReplayReads == 2 && !fixture.Busy);
        fixture.Items.Add(EditedItem(fixture.Items[0]));
        fixture.Notify();
        fixture.NotifyReplay(fixture.Replay with { Revision = 2, Settings = fixture.Replay.Settings with { Enabled = true },
            Phase = CaptureReplayPhase.Recording, SessionId = new string('d', 32), BufferedDurationSeconds = 5, TargetName = "Game" });
        await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 4 &&
            fixture.Node("capture-library.replay.save") != null);
        Check(fixture.ReplaySubscriptions == 2, "Replay watch did not recover exactly once");
    }

    internal static async Task RefreshProgress()
    {
        var scan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gallery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scans = 0;
        var reads = 0;
        await using var fixture = new GalleryFixture((builder, _) => builder.WithHandler(
            WidgetCaptureLibraryCapabilities.List, async (request, token) =>
            {
                Interlocked.Increment(ref scans);
                await scan.Task.WaitAsync(token);
                return new CaptureLibraryPage([], 0, 0, 0);
            }));
        await fixture.Start();
        fixture.BeforeQuery = token => { Interlocked.Increment(ref reads); return gallery.Task.WaitAsync(token); };
        await fixture.Action("capture-library.refresh");
        await fixture.Until(() => scans == 1 && fixture.Node("capture-library.refresh.spinner") != null);
        Check(fixture.Node("capture-library.count")?.Text == "Refreshing…" && fixture.Collection != null &&
            fixture.Node("capture-library.photo")?.IsBusy != true, "Refresh hid or blocked the gallery");
        await fixture.Action("capture-library.refresh");
        scan.SetResult();
        await fixture.Until(() => reads == 1);
        Check(fixture.Node("capture-library.refresh.spinner") != null && fixture.Node("capture-library.refresh.done") == null,
            "Completed before the filtered read");
        gallery.SetResult();
        await fixture.Until(() => fixture.Node("capture-library.refresh.spinner") == null &&
            fixture.Node("capture-library.refresh.done") != null);
        Check(scans == 1 && reads == 1 && fixture.Node("capture-library.count")?.Text == "3 captures",
            "Manual refresh must merge duplicate requests and restore the count");
    }

    internal static async Task RefreshChangedFilter()
    {
        var scan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new GalleryFixture((builder, _) => builder.WithHandler(
            WidgetCaptureLibraryCapabilities.List, async (_, token) =>
            {
                await scan.Task.WaitAsync(token);
                return new CaptureLibraryPage([], 0, 0, 0);
            }));
        await fixture.Start();
        await fixture.Action("capture-library.search", "Boss");
        await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 1);
        var prior = fixture.Collection!.IndexedCollection;
        await fixture.Action("capture-library.refresh");
        await fixture.Until(() => fixture.Node("capture-library.refresh.spinner") != null);
        await fixture.Action("capture-library.search", "Capture 2");
        await fixture.Until(() => fixture.LastQuery?.Search == "Capture 2" &&
            fixture.Collection?.IndexedCollection is { Count: 1 } current && current != prior);
        var filtered = fixture.Collection!.IndexedCollection;
        fixture.Items[1] = fixture.Items[1] with { Id = new string('f', 32), Title = "Capture 2 updated" };
        fixture.AdvanceRevision();
        scan.SetResult();
        await fixture.Until(() => fixture.Node("capture-library.refresh.spinner") == null &&
            fixture.Node("capture-library.refresh.done") != null);
        Check(fixture.Collection?.IndexedCollection is { Count: 1 } changed && changed != filtered &&
            fixture.Node("capture-library.search")?.TextEntryValue == "Capture 2", "Same count left stale results or reset search");
        using var host = WidgetTestHost.CreateIndexedCollectionHost(fixture.Widget, "manual-refresh", 100);
        fixture.Host = host;
        host.PublishSnapshot();
        using var lease = await host.AcquireAsync("capture-library.entries", 0, 1);
        Check(lease.Range.Items.Single().Key == fixture.Items[1].Id && fixture.Notifications.IsEmpty &&
            fixture.Nodes.Count(node => node.Id == "capture-library.refresh.done") == 1,
            "Expected only the replacement row and a single local notice");
    }

    internal static async Task RefreshExternalUpdate()
    {
        await ExternalRead(fail: false);
        await ExternalRead(fail: true);
    }

    private static async Task ExternalRead(bool fail)
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new GalleryFixture((builder, _) => builder.WithResponse(
            WidgetCaptureLibraryCapabilities.List, new CaptureLibraryPage([], 0, 0, 0)));
        await fixture.Start();
        var reads = 0;
        fixture.BeforeQuery = async token =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            await release.Task.WaitAsync(token);
            if (fail) throw new WidgetCapabilityException("capture_library_unavailable", "Unavailable");
        };
        await fixture.Action("capture-library.refresh");
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Items.Add(EditedItem(fixture.Items[0]));
        fixture.Notify();
        await fixture.Until(() => Volatile.Read(ref reads) == 2);
        await Task.Delay(100);
        Check(fixture.Collection?.IndexedCollection?.Count == 3 && fixture.Node("capture-library.refresh.spinner") != null &&
            fixture.Node("capture-library.refresh.done") == null, "Manual progress ended before newer gallery publication");
        release.SetResult();
        if (fail)
        {
            await fixture.Until(() => fixture.LastFeedback != null && fixture.Node("capture-library.refresh.spinner") == null);
            Check(fixture.Collection?.IndexedCollection?.Count == 3 && fixture.Node("capture-library.refresh.done") == null,
                "Failed replacement read discarded old data or claimed success");
            return;
        }
        await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 4 &&
            fixture.Node("capture-library.refresh.spinner") == null);
        Check(fixture.Node("capture-library.refresh.done") != null && fixture.Notifications.IsEmpty &&
            fixture.LibrarySubscriptions == 1 && reads == 2, "Change signal lost manual completion or duplicated reads");
    }

    internal static async Task RefreshMonthGroups()
    {
        await using var fixture = new GalleryFixture((builder, _) => builder.WithResponse(
            WidgetCaptureLibraryCapabilities.List, new CaptureLibraryPage([], 0, 0, 0)));
        var groups = new[] { new CaptureLibraryGroup("2026-12", 2), new CaptureLibraryGroup("2026-11", 1) };
        fixture.GroupsOverride = (request, _) => ValueTask.FromResult(new CaptureLibraryGroups(groups, 3, request.Revision!));
        await fixture.Start();
        void CheckHeaders(CollectionLayoutKind layout)
        {
            var headers = fixture.Collection?.IndexedGroups;
            Check(fixture.Collection?.CollectionLayout?.Kind == layout, "Unexpected gallery presentation");
            Check(headers != null && headers.Count == 2 && headers[0].Key == "month." + groups[0].Key &&
                headers[0].Count == groups[0].Count && headers[1].Key == "month." + groups[1].Key &&
                headers[1].Count == groups[1].Count && headers.All(group => !string.IsNullOrWhiteSpace(group.Header)) &&
                ViewSnapshotValidator.Validate(fixture.View()).Count == 0, "Month header order or group boundaries changed");
        }
        CheckHeaders(CollectionLayoutKind.AdaptiveGrid);
        fixture.NotifyReplay(fixture.Replay with { Revision = 2, Phase = CaptureReplayPhase.Waiting,
            Settings = fixture.Replay.Settings with { Enabled = true, AutoStart = true } });
        await fixture.Until(() => fixture.Node("capture-library.replay.status")?.Text == "Waiting for a single approved application");
        CheckHeaders(CollectionLayoutKind.AdaptiveGrid);
        await fixture.Action("capture-library.view.details");
        await fixture.Until(() => !fixture.Busy);
        await fixture.Action("capture-library.selection.toggle");
        CheckHeaders(CollectionLayoutKind.List);
        fixture.NotifyReplay(fixture.Replay with { Revision = 3, Phase = CaptureReplayPhase.Recording,
            SessionId = new string('d', 32), BufferedDurationSeconds = 5, TargetName = "Game" });
        await fixture.Until(() => fixture.Node("capture-library.replay.save") != null);
        CheckHeaders(CollectionLayoutKind.List);
        groups = [new("2027-01", 1), new("2026-12", 2)];
        fixture.AdvanceRevision();
        await fixture.Action("capture-library.refresh");
        await fixture.Until(() => fixture.Node("capture-library.refresh.done") != null);
        CheckHeaders(CollectionLayoutKind.List);
        Check(fixture.Collection?.IndexedSelection?.IsActive == true, "Reordered month groups cleared selection");
        await fixture.Action("capture-library.selection.toggle");
        await fixture.Action("capture-library.sort.Title");
        await fixture.Until(() => fixture.LastQuery?.Sort == CaptureLibrarySort.Title &&
            fixture.Collection is { IndexedGroups: null or { Count: 0 } });
    }

    internal static async Task RefreshFailureAndSuspension()
    {
        var attempts = 0;
        var suspended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = new GalleryFixture((builder, _) => builder.WithHandler(
            WidgetCaptureLibraryCapabilities.List, async (request, token) =>
            {
                switch (Interlocked.Increment(ref attempts))
                {
                    case 1: throw new WidgetCapabilityException("capture_library_unavailable", "Unavailable");
                    case 2:
                        suspended.SetResult();
                        await Task.Delay(Timeout.Infinite, token);
                        break;
                }
                return new CaptureLibraryPage([], 0, 0, 0);
            }));
        await fixture.Start();
        await fixture.Action("capture-library.refresh");
        await fixture.Until(() => fixture.LastFeedback != null && fixture.Node("capture-library.refresh.spinner") == null);
        Check(fixture.Node("capture-library.refresh.done") == null && fixture.Collection != null,
            "Failed scan claimed success or removed the gallery");
        await fixture.Action("capture-library.refresh");
        await suspended.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget, WidgetLifecycleState.Background);
        await WidgetTestHost.SetLifecycleStateAsync(fixture.Widget, WidgetLifecycleState.Interactive);
        await fixture.Until(() => fixture.LibrarySubscriptions == 2 && fixture.Node("capture-library.refresh.spinner") == null);
        Check(fixture.Node("capture-library.refresh.done") == null, "Cancelled refresh reported success on reopen");
        fixture.Items.Clear();
        fixture.Notify();
        await fixture.Until(() => fixture.Node("capture-library.count")?.Text == "0 captures");
        await fixture.Action("capture-library.refresh");
        await fixture.Until(() => fixture.Node("capture-library.refresh.done") != null);
        Check(attempts == 3 && fixture.Node("capture-library.refresh.spinner") == null, "Empty library retry failed");
    }

    internal static async Task ExplicitRefreshReusesActiveWatches()
    {
        var scans = 0;
        await using var fixture = new GalleryFixture((builder, _) => builder.WithHandler(
            WidgetCaptureLibraryCapabilities.List, (request, token) =>
            {
                Interlocked.Increment(ref scans);
                return ValueTask.FromResult(new CaptureLibraryPage([], 0, 0, 0));
            }));
        await fixture.Start();
        await fixture.Until(() => fixture.ReplayReads == 1);
        var reads = 0;
        fixture.BeforeQuery = _ => { Interlocked.Increment(ref reads); return Task.CompletedTask; };
        await fixture.Action("capture-library.refresh");
        await fixture.Until(() => Volatile.Read(ref reads) > 0 && !fixture.Busy);
        await Task.Delay(300);
        Console.WriteLine($"Explicit refresh scans={scans} reads={reads} replaySubscriptions={fixture.ReplaySubscriptions} replayReads={fixture.ReplayReads}");
        Check(scans == 1 && reads == 1 && fixture.LibrarySubscriptions == 1 && fixture.ReplaySubscriptions == 1 && fixture.ReplayReads == 1,
            "Refresh restarted healthy event streams or queried the same gallery twice");
        fixture.Items.Add(EditedItem(fixture.Items[0]));
        fixture.Notify();
        await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 4);
        Check(reads == 2, "A change after Refresh must still reach the current subscription exactly once");
    }

    internal static async Task PresentationChangesKeepPendingLibraryRefresh()
    {
        foreach (var previewPreference in new[] { false, true })
        {
            await using var fixture = new GalleryFixture();
            await fixture.Start();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            fixture.GroupsOverride = async (request, _) =>
            {
                entered.TrySetResult();
                await finish.Task;
                return new([new("unknown", 4)], 4, request.Revision!);
            };
            fixture.Items.Add(fixture.Items[0] with { Id = 4.ToString("x32"), Title = "New capture" });
            fixture.Notify();
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                if (previewPreference)
                {
                    await fixture.Action("capture-library.settings"); await fixture.Action("capture-library.section.Gallery.open");
                    await fixture.Until(() => !fixture.Busy && fixture.Node("capture-library.settings.previews") is not null);
                    await fixture.Action("capture-library.option.previews.off");
                    await fixture.Until(() => !fixture.Busy && fixture.Node("capture-library.settings.previews")!.SelectOptions
                        .Any(option => option.ActionId == "capture-library.option.previews.off" && option.IsSelected));
                    await fixture.Action("capture-library.settings.back");
                }
                else await fixture.Action("capture-library.selection.toggle");
                finish.TrySetResult();
                await fixture.Until(() => fixture.Collection?.IndexedCollection?.Count == 4);
                Check(fixture.Node("capture-library.gallery.preview") is null,
                    "Publishing the current library revision overwrote newer selection/preview presentation policy.");
                Check(previewPreference || fixture.Collection?.IndexedSelection?.IsActive == true,
                    "Publishing the refreshed count ended the user's selection mode.");
            }
            finally { finish.TrySetResult(); }
        }
    }
}
