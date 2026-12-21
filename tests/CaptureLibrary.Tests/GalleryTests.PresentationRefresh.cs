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
