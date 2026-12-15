using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.Samples.PlayniteLibrary;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Tests.PlayniteLibrary;

public sealed partial class PlayniteLibraryTests
{
    private const string DetailAction = "playnite-library.details.";

    [TestMethod, Timeout(30_000)]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DestructionUsesSdkRetirementAndDisposesTheApplication(bool fromBackground)
    {
        var host = new FakeHost(1);
        var widget = Create(host, out TestApplicationService application);
        await Interactive(widget);
        await Ready(widget, host);
        if (fromBackground) await Background(widget);
        await WidgetTestHost.DestroyAsync(widget);
        Assert.AreEqual(1, application.DisposeCalls);
    }

    [TestMethod, Timeout(30_000)]
    public async Task RejectedDetailOperationsDoNotLeaveLoadingOrBusyState()
    {
        var host = new FakeHost(1);
        var widget = Create(host);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Interactive(widget);
        try
        {
            await Ready(widget, host);
            var game = PageNodes(widget, Snapshot(widget, 190_001).Root)
                .First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
            var operations = (WidgetOperations)typeof(Widget).GetProperty("Operations",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(widget)!;
            var held = new List<WidgetOperationHandle>();
            for (var index = 0; index <= WidgetOperations.MaximumTrackedKeys; ++index)
            {
                var handle = operations.RunLatest("test.capacity." + index,
                    async context => await release.Task.WaitAsync(context.CancellationToken), WidgetOperationLifetime.Widget);
                if (!handle.IsAccepted) break;
                held.Add(handle);
            }
            Assert.IsTrue(held.Count > 0);
            await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
            await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
            await widget.OnActionAsync(new(DetailAction + "tab.activity", "tab"));
            await widget.OnActionAsync(new(DetailAction + "uninstall", "uninstall"));
            await widget.OnActionAsync(new(DetailAction + "uninstall.confirm", "confirm"));
            var state = widget.RenderState.Value;
            Assert.IsFalse(state.DetailsLoading, "Rejected overview remained loading.");
            Assert.IsFalse(state.DetailsExtras.CompletionStatusesLoading, "Rejected statuses remained loading.");
            Assert.IsFalse(state.DetailsExtras.AchievementsLoading, "Rejected achievements remained loading.");
            Assert.IsFalse(state.DetailsExtras.ActivityLoading, "Rejected activity remained loading.");
            Assert.IsFalse(state.DetailsExtras.OperationBusy, "Rejected installation request remained busy.");
            release.SetResult();
            await Task.WhenAll(held.Select(handle => handle.Completion));
            await widget.OnActionAsync(new(DetailAction + "retry.activity", "retry"));
            await widget.OnActionAsync(new(DetailAction + "tab.information", "tab"));
            await widget.OnActionAsync(new(DetailAction + "retry.details", "retry"));
            await Bounded(widget.WhenDetailsIdleAsync(), "recovered detail operations");
            Assert.IsNull(widget.RenderState.Value.DetailsError);
            Assert.IsFalse(widget.RenderState.Value.DetailsExtras.ActivityLoading);
        }
        finally { release.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
    }

    [TestMethod]
    public void DetailsLinkManifestDeclaresStandardWebIntent()
    {
        var manifest = ManifestJson.Deserialize(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "manifest.json")));
        var contract = manifest.Intents!.Requests.Single(value => value.Id == WidgetIntentContracts.OpenWebPage);
        Assert.AreEqual(WidgetIntentContracts.OpenWebPage, contract.Id);
        Assert.AreEqual(CompiledWidgetIntentContract.Create(WidgetIntentContracts.Web).SchemaDigest,
            CompiledWidgetIntentContract.Create(contract).SchemaDigest);
        Assert.AreEqual(0, WidgetManifestValidator.Validate(manifest).Count);
    }

    [TestMethod]
    public void HtmlStructurePreservesParagraphsListsInlineWordsAndEntities()
    {
        var html = "<p>A free up<b>grade</b> &amp; more.</p><p>Another paragraph.<br>A line break.</p>"
            + "<ul><li>First item</li><li>Second item</li></ul><script>bad()</script><style>bad{}</style>";
        Assert.AreEqual("A free upgrade & more.\n\nAnother paragraph.\nA line break.\n\n• First item\n\n• Second item",
            PlayniteDescriptionText.Normalize(html));
        Assert.AreEqual("First paragraph.\n\nSecond paragraph.",
            PlayniteDescriptionText.Normalize("First paragraph.\r\n\r\nSecond paragraph."));
        Assert.AreEqual("First paragraph.\n\nSecond paragraph.",
            PlayniteDescriptionText.Normalize("First paragraph.<br><br>Second paragraph."));
        Assert.AreEqual("\u2022 Explore the caverns", PlayniteDescriptionText.Normalize("<ul><li><p>Explore the caverns</p></li></ul>"));
        Assert.AreEqual("A formatted source line.",
            PlayniteDescriptionText.Normalize("<p>A formatted\nsource line.</p>"));
    }

    [TestMethod]
    public void CompletionPrefersFreshDetailsAndConfirmedMutationsUntilRefresh()
    {
        var game = new PlayniteBridgeGame("game", "Game", "Steam", true, false, false,
            "Completed", [], [], [], 0, null);
        var item = new FakeHost(1).ItemFactory(0);
        var extras = new PlayniteDetailsExtras { Full = new(item, game) };
        Assert.AreEqual("Completed", extras.ResolveCompletionStatus("Not Played"));
        Assert.IsNull((extras with { Full = new(item, game with { CompletionStatus = null }) })
            .ResolveCompletionStatus("Not Played"));
        extras = extras with { ConfirmedCompletionStatus = "Playing" };
        Assert.AreEqual("Playing", extras.ResolveCompletionStatus("Not Played"),
            "An older in-flight full response must not override a confirmed mutation.");
        Assert.AreEqual("Completed", (extras with { ConfirmedCompletionStatus = null }).ResolveCompletionStatus("Not Played"));
    }

    [TestMethod, Timeout(30_000)]
    public async Task GameOptionsChangesCompletionWithoutLeavingTheSelectedSection()
    {
        var host = new FakeHost(1);
        var widget = Create(host, out TestApplicationService app);
        app.CompletionStatusesHandler = _ => ValueTask.FromResult<IReadOnlyList<string>>(["Playing", "Completed"]);
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 131_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await Bounded(widget.WhenDetailsIdleAsync(), "completion statuses");
        var page = Snapshot(widget, 131_002);
        var options = Nodes(page.Root).Single(node => node.Id == PlayniteLibraryDetailsPresentation.OptionsId);
        var choose = options.ContextActions.Single(action => action.ActionId == DetailAction + "choose-status");
        await widget.OnActionAsync(new(choose.ActionId, options.Id));
        var dialog = Snapshot(widget, 131_003);
        Assert.AreEqual(ViewNodeKind.ModalLayer, dialog.Root.Kind);
        Assert.IsTrue(await Route(widget, dialog, ControllerButton.B, dialog.InitialFocusId!));
        await WaitFor(() => !widget.RenderState.Value.DetailsExtras.ChoosingCompletion, "cancel completion chooser");
        Assert.AreEqual(0, app.CompletionRequests.Count);
        await widget.OnActionAsync(new(choose.ActionId, options.Id));
        var complete = Nodes(Snapshot(widget, 131_004).Root).Single(node => node.Text == "Completed" && node.ActionId != null);
        await widget.OnActionAsync(new(complete.ActionId!, complete.Id));
        Assert.AreEqual(("saved-00000", "Completed"), app.CompletionRequests.Single());
        Assert.AreEqual(page.ActiveInputScopeId, Snapshot(widget, 131_005).ActiveInputScopeId);
        Assert.AreEqual(PlayniteDetailsTab.Description, widget.RenderState.Value.DetailsExtras.Tab);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task CompletionDropdownRejectsASelectionFromAnotherOpening()
    {
        var host = new FakeHost(3);
        var widget = Create(host, out TestApplicationService application);
        await Interactive(widget);
        await Ready(widget, host);
        var games = PageNodes(widget, Snapshot(widget, 129_001).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).Take(2).ToArray();
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, games[0].Id));
        await widget.OnActionAsync(new(DetailAction + "tab.information", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "first details");
        var before = Snapshot(widget, 129_002);
        var dropdown = PageNodes(widget, before.Root).Single(node => node.Id == DetailAction + "completion.action");
        var stale = dropdown.SelectOptions.Single(option => option.Label == "Completed");
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsClose, "close"));
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, games[1].Id));
        await widget.OnActionAsync(new(DetailAction + "tab.information", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "second details");
        await widget.OnActionAsync(new(stale.ActionId, dropdown.Id));
        Assert.AreEqual(0, application.CompletionRequests.Count);
        var after = Snapshot(widget, 129_003);
        var current = PageNodes(widget, after.Root).Single(node => node.Id == dropdown.Id).SelectOptions
            .Single(option => option.Label == "Completed");
        Assert.AreNotEqual(stale.ActionId, current.ActionId);
        await widget.OnActionAsync(new(current.ActionId, dropdown.Id));
        Assert.AreEqual(("saved-00001", "Completed"), application.CompletionRequests.Single());
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    [DataRow("empty")]
    [DataRow("failure")]
    [DataRow("oversized")]
    public async Task UnavailableCompletionListsLeaveADisabledDropdown(string scenario)
    {
        var host = new FakeHost(1);
        var widget = Create(host, out TestApplicationService application);
        application.CompletionStatusesHandler = _ => scenario == "failure"
            ? throw new InvalidOperationException("Fixture failure")
            : ValueTask.FromResult<IReadOnlyList<string>>(scenario == "empty" ? []
                : Enumerable.Range(0, 128).Select(index => "Status " + index).ToArray());
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 130_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await widget.OnActionAsync(new(DetailAction + "tab.information", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "status list failure");
        var view = Snapshot(widget, 130_002);
        var select = PageNodes(widget, view.Root).Single(node => node.Id == DetailAction + "completion.action");
        Assert.IsTrue(select.IsDisabled == true);
        Assert.AreEqual(1, select.SelectOptions.Count);
        Assert.IsTrue(select.SelectOptions[0].IsSelected);
        Assert.IsNotNull(widget.RenderState.Value.DetailsExtras.CompletionStatusesError);
        Assert.IsTrue(PageNodes(widget, view.Root).Any(node => node.Id == DetailAction + "completion.error"));
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(view).Count);
        await widget.OnActionAsync(new(DetailAction + "tab.links", "tab"));
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 130_003).Root).Any(node => node.Id == DetailAction + "completion.error"));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CompletionControlUpdatesVisibleValueWithoutReloadingDetails(bool reject)
    {
        var host = new FakeHost(3);
        host.SetCompletionStatus("saved-00000", "Not Played");
        var widget = Create(host, out TestApplicationService application);
        application.RejectCompletionChanges = reject;
        application.CompletionStatusesHandler = _ => ValueTask.FromResult<IReadOnlyList<string>>(
            ["Not Played", "Playing", "Completed", "On hold"]);
        var detailReads = 0;
        application.DetailsHandler = async (id, token) =>
        {
            detailReads++;
            return new((await application.ResolveSavedAsync([id], token)).Single());
        };
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 127_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await widget.OnActionAsync(new(DetailAction + "tab.information", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "loaded details");
        var before = Snapshot(widget, 127_002);
        var tabMotion = PageNodes(widget, before.Root).Single(n => n.Id == DetailAction + "tab.content").Transition;
        Assert.AreEqual("information", tabMotion!.Key);
        Assert.AreEqual("Not Played", PageNodes(widget, before.Root).Single(n => n.Id == DetailAction + "completion.action").SelectOptions.Single(option => option.IsSelected).Label);
        var full = widget.RenderState.Value.DetailsExtras.Full;
        var activity = widget.RenderState.Value.DetailsExtras.Activity;
        var dropdown = PageNodes(widget, before.Root).Single(node => node.Id == DetailAction + "completion.action");
        Assert.AreEqual(ViewNodeKind.Select, dropdown.Kind);
        Assert.AreEqual("Not Played", dropdown.SelectOptions.Single(option => option.IsSelected).Label);
        var selected = dropdown.SelectOptions.Single(option => option.Label == "On hold");
        await widget.OnActionAsync(new(selected.ActionId, dropdown.Id));
        await Bounded(widget.WhenDetailsIdleAsync(), "completion action");
        var after = Snapshot(widget, 127_003);
        Assert.AreEqual(tabMotion, PageNodes(widget, after.Root).Single(n => n.Id == DetailAction + "tab.content").Transition,
            "Completion and provider updates must not replay the details tab transition.");
        Assert.AreEqual(reject ? "Not Played" : "On hold",
            PageNodes(widget, after.Root).Single(n => n.Id == DetailAction + "completion.action").SelectOptions.Single(option => option.IsSelected).Label);
        Assert.AreEqual(("saved-00000", "On hold"), application.CompletionRequests.Single());
        Assert.AreEqual(reject ? "Not Played" : "On hold", PageNodes(widget, after.Root)
            .Single(node => node.Id == dropdown.Id).SelectOptions.Single(option => option.IsSelected).Label);
        Assert.AreEqual(1, detailReads, "Changing completion must not refetch and clear the modal.");
        Assert.AreSame(full, widget.RenderState.Value.DetailsExtras.Full);
        Assert.AreSame(activity, widget.RenderState.Value.DetailsExtras.Activity);
        Assert.AreEqual(before.ActiveInputScopeId, after.ActiveInputScopeId);
        Assert.AreEqual(PlayniteDetailsTab.Information, widget.RenderState.Value.DetailsExtras.Tab);
        if (reject) StringAssert.Contains(widget.RenderState.Value.DetailsExtras.OperationMessage!, "could not");
        else Assert.IsNull(widget.RenderState.Value.DetailsExtras.OperationMessage);
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(after).Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task HeaderGameOptionsResolveToTheOpenGame()
    {
        var host = new FakeHost(3);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 128_001).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).Skip(1).First();
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await Bounded(widget.WhenDetailsIdleAsync(), "loaded details");
        var before = Snapshot(widget, 128_002);
        Assert.IsTrue(PageNodes(widget, before.Root).Single(n => n.Id == PlayniteLibraryDetailsPresentation.OptionsId)
            .ContextActions.Any(action => action.Label == "Add favorite"));
        await widget.OnActionAsync(new(PlayniteLibraryActions.Favorite, PlayniteLibraryDetailsPresentation.OptionsId));
        var after = Snapshot(widget, 128_003);
        Assert.IsTrue(PageNodes(widget, after.Root).Single(n => n.Id == PlayniteLibraryDetailsPresentation.OptionsId)
            .ContextActions.Any(action => action.Label == "Remove favorite"));
        Assert.AreEqual("saved-00001", widget.RenderState.Value.DetailsItem!.Value.SavedId);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task DetailsShowsCachedUnlockBeforeItsOwnReadCompletes()
    {
        var provider = new FakeHost(2);
        var widget = Create(provider, out TestApplicationService app);
        var complete = new TaskCompletionSource<PlayniteAchievements>(TaskCreationOptions.RunContinuationsAsynchronously);
        var feedReads = 0;
        app.RecentActivityHandler = _ =>
        {
            Interlocked.Increment(ref feedReads);
            var awards = Enumerable.Range(0, 2).Select(i => new PlayniteRecentAchievement(provider.ItemFactory(i).SavedId,
                "Same title", "award", "Cached unlock", DateTimeOffset.UnixEpoch, null)).ToArray();
            return ValueTask.FromResult(new PlayniteRecentActivity([], awards));
        };
        app.AchievementsHandler = (_, token) => new(complete.Task.WaitAsync(token));
        app.ActivityHandler = (_, _) => ValueTask.FromResult(PlayniteActivity.Unavailable);
        try
        {
            await Interactive(widget);
            await Ready(widget, provider);
            await PrivateField<WidgetResource<PlayniteRecentActivity>>(widget, "homeRecentActivity").WhenIdleAsync();
            var before = feedReads;
            var game = PageNodes(widget, Snapshot(widget, 129001).Root).First(n => n.ActionId == PlayniteLibraryActions.DetailsOpen);
            await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
            using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "warm-history");
            const string listId = DetailAction + "timeline";
            Assert.AreEqual(1, Nodes(host.CurrentSnapshot.Root).Single(n => n.Id == listId).IndexedCollection!.Count);
            using (var row = await host.AcquireAsync(listId, 0, 1))
                Assert.IsTrue(Nodes(row.Range.Items[0].Root).Any(n => n.Text == "Cached unlock"));
            complete.SetResult(new(true, 0, 0, []));
            await Bounded(widget.WhenDetailsIdleAsync(), "authoritative empty game journal");
            Assert.IsFalse(Nodes(host.PublishSnapshot().Root).Any(n => n.Id == listId));
            Assert.AreEqual(before, feedReads);
        }
        finally
        {
            complete.TrySetResult(PlayniteAchievements.Unavailable);
            await Background(widget);
        }
    }

    [TestMethod, Timeout(30_000)]
    public async Task LargeSessionHistoryRealizesOnlyRequestedRowsAndDrillsWithTheCachedProviderRead()
    {
        const string prefix = DetailAction + "sessions.";
        var provider = new FakeHost(3);
        var widget = Create(provider, out TestApplicationService app);
        var reads = 0;
        var sessions = Enumerable.Range(0, 10000)
            .Select(i => new PlayniteSession(DateTimeOffset.UnixEpoch.AddDays(i), 1800, "Play")).ToArray();
        app.ActivityHandler = (_, _) =>
        {
            reads++;
            return ValueTask.FromResult(new PlayniteActivity(true, 18000000, sessions));
        };
        await Interactive(widget);
        await Ready(widget, provider);
        var game = PageNodes(widget, Snapshot(widget, 126001).Root).First(n => n.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await widget.OnActionAsync(new(DetailAction + "tab.activity", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "activity read");
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "large-sessions");
        await Bounded(widget.WhenDetailsIdleAsync(), "weekly analysis");
        host.PublishSnapshot();
        await widget.OnActionAsync(new(prefix + "range", prefix + "range"));
        host.PublishSnapshot();
        await Bounded(widget.WhenDetailsIdleAsync(), "all-history analysis");
        var snapshot = host.PublishSnapshot();
        var list = Nodes(snapshot.Root).Single(n => n.Id == prefix + "history");
        Assert.AreEqual(10000, list.IndexedCollection!.Count);
        Assert.IsNull(list.IndexedGroups);
        Assert.IsNull(list.IndexedOccurrenceKeys);
        Assert.IsTrue(Nodes(snapshot.Root).Count() < 512);
        Assert.IsEmpty(ViewSnapshotValidator.Validate(snapshot));
        using var tail = await host.AcquireAsync(list.Id, 9997, 3);
        Assert.HasCount(3, tail.Range.Items);
        var period = Nodes(snapshot.Root).Last(n => n.ActionId?.StartsWith(prefix + "period.") == true);
        await widget.OnActionAsync(new(period.ActionId!, period.Id));
        var detail = host.PublishSnapshot();
        Assert.AreEqual(list.Id, detail.FocusGroupEntryRequest?.GroupId);
        Assert.IsTrue(Nodes(detail.Root).Single(n => n.Id == list.Id).IndexedCollection!.Count < 10000);
        Assert.IsTrue(await Route(widget, detail, ControllerButton.B, list.Id));
        await WaitFor(() => widget.RenderState.Value.DetailsExtras.SessionPeriodKey is null, "return to chart");
        Assert.AreEqual(period.Id, host.PublishSnapshot().FocusGroupEntryRequest?.TargetId);
        Assert.AreEqual(1, reads);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task SessionHighlightsArriveAfterActivityAndReturnFocusToTheirOccurrence()
    {
        const string list = DetailAction + "sessions.history";
        var provider = new FakeHost(2);
        var widget = Create(provider, out TestApplicationService app);
        var awards = new TaskCompletionSource<PlayniteAchievements>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = DateTimeOffset.UnixEpoch;
        app.AchievementsHandler = (_, token) => new(awards.Task.WaitAsync(token));
        app.ActivityHandler = (_, _) => ValueTask.FromResult(new PlayniteActivity(true, 240, [new(start, 240, "Play")]));
        await Interactive(widget);
        await Ready(widget, provider);
        var game = PageNodes(widget, Snapshot(widget, 127001).Root).First(n => n.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await widget.OnActionAsync(new(DetailAction + "tab.activity", "tab"));
        await WaitFor(() => widget.RenderState.Value.DetailsExtras.Activity?.Available == true, "early session history");
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "session-highlights");
        using var early = await host.AcquireAsync(list, 0, 1);
        Assert.IsNull(early.Range.Items[0].Root.ActionId);
        var unlocks = Enumerable.Range(1, 8).Select(i => new PlayniteAchievement("Unlock " + i, "", true,
            start.AddSeconds(i), null, null, false)).ToArray();
        awards.SetResult(new(true, 8, 8, unlocks));
        await Bounded(widget.WhenDetailsIdleAsync(), "achievement evidence");
        host.PublishSnapshot();
        using var enriched = await host.AcquireAsync(list, 0, 1);
        var key = enriched.Range.Items[0].Key;
        Assert.IsTrue(Nodes(enriched.Range.Items[0].Root).Any(n => n.Text == "+5"));
        Assert.AreEqual(early.Range.Items[0].Key, key);
        Assert.AreEqual(WidgetOperationAdmission.Enqueued, enriched.RouteAction(key, ControllerButton.A));
        await WaitFor(() => widget.RenderState.Value.DetailsExtras.ExpandedSession == key, "expanded highlights");
        var expanded = host.PublishSnapshot();
        Assert.AreEqual(9, Nodes(expanded.Root).Single(n => n.Id == list).IndexedGroups!.Single().Count);
        using var open = await host.AcquireAsync(list, 0, 9);
        Assert.IsTrue(Nodes(open.Range.Items[^1].Root).Any(n => n.Text == "Unlock 8"));
        Assert.AreEqual(WidgetOperationAdmission.Enqueued, open.RouteAction(open.Range.Items[^1].Key, ControllerButton.B));
        await WaitFor(() => widget.RenderState.Value.DetailsExtras.ExpandedSession is null, "collapse highlights");
        Assert.AreEqual(key, host.PublishSnapshot().FocusGroupEntryRequest?.IndexedItem?.ItemKey);
        using var current = await host.AcquireAsync(list, 0, 1);
        Assert.AreEqual(WidgetOperationAdmission.Enqueued, current.RouteAction(key, ControllerButton.RightBumper));
        await WaitFor(() => widget.RenderState.Value.DetailsExtras.Tab != PlayniteDetailsTab.Activity, "section switch from session");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task DetailsResumeWithSameTabScopeAndCompletedDataUntilExplicitlyDismissed()
    {
        var host = new FakeHost(3);
        var widget = Create(host, out TestApplicationService application);
        var reads = 0;
        application.ActivityHandler = (_, _) =>
        {
            reads++;
            return ValueTask.FromResult(new PlayniteActivity(true, 60, [new(null, 60, "Play")]));
        };
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 124_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await widget.OnActionAsync(new(DetailAction + "tab.activity", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "loaded details");
        var before = Snapshot(widget, 124_002);
        var full = widget.RenderState.Value.DetailsExtras.Full;
        var activity = widget.RenderState.Value.DetailsExtras.Activity;
        await Background(widget);
        Assert.AreEqual(ViewNodeKind.ModalLayer, Snapshot(widget, 124_003).Root.Kind);
        await Interactive(widget);
        await Bounded(widget.WhenDetailsIdleAsync(), "resumed details");
        var after = Snapshot(widget, 124_004);
        Assert.AreEqual(before.ActiveInputScopeId, after.ActiveInputScopeId);
        var history = PageNodes(widget, before.Root).Single(n => n.StyleClasses.Contains("sessions-history"));
        var resumedHistory = PageNodes(widget, after.Root).Single(n => n.StyleClasses.Contains("sessions-history"));
        Assert.AreEqual(history.Id, resumedHistory.Id);
        Assert.AreEqual(history.IndexedCollection!.QueryGeneration, resumedHistory.IndexedCollection!.QueryGeneration);
        Assert.AreEqual(PlayniteDetailsTab.Activity, widget.RenderState.Value.DetailsExtras.Tab);
        Assert.AreSame(full, widget.RenderState.Value.DetailsExtras.Full);
        Assert.AreSame(activity, widget.RenderState.Value.DetailsExtras.Activity);
        Assert.AreEqual(1, reads);
        Assert.IsTrue(await Route(widget, after, ControllerButton.B, after.InitialFocusId!));
        await WaitFor(() => widget.RenderState.Value.DetailsItem is null, "explicit details dismissal");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    [DataRow("overview")]
    [DataRow("achievements")]
    [DataRow("activity")]
    [DataRow("statuses")]
    public async Task InterruptedDetailsReadsRestartOnResume(string section)
    {
        var host = new FakeHost(3);
        var widget = Create(host, out TestApplicationService application);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        async Task WaitFirst(CancellationToken token)
        {
            if (Interlocked.Increment(ref reads) != 1) return;
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
        }
        if (section == "overview") application.DetailsHandler = async (id, token) =>
        {
            await WaitFirst(token);
            var items = await application.ResolveSavedAsync([id], token);
            return new(items.Single());
        };
        else if (section == "achievements") application.AchievementsHandler = async (_, token) =>
        {
            await WaitFirst(token);
            return PlayniteAchievements.Unavailable;
        };
        else if (section == "statuses") application.CompletionStatusesHandler = async token =>
        {
            await WaitFirst(token);
            return ["Not Played", "Completed"];
        };
        else application.ActivityHandler = async (_, token) =>
        {
            await WaitFirst(token);
            return PlayniteActivity.Unavailable;
        };
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 125_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        if (section is "achievements" or "activity") await widget.OnActionAsync(new(DetailAction + "tab." + section, "tab"));
        await Bounded(started.Task, "details request started");
        var scope = Snapshot(widget, 125_002).ActiveInputScopeId;
        await Background(widget);
        await Interactive(widget);
        await Bounded(widget.WhenDetailsIdleAsync(), "resumed interrupted request");
        Assert.AreEqual(2, reads);
        Assert.IsFalse(widget.RenderState.Value.DetailsLoading);
        Assert.IsFalse(widget.RenderState.Value.DetailsExtras.AchievementsLoading);
        Assert.IsFalse(widget.RenderState.Value.DetailsExtras.ActivityLoading);
        Assert.IsFalse(widget.RenderState.Value.DetailsExtras.CompletionStatusesLoading);
        Assert.AreEqual(scope, Snapshot(widget, 125_003).ActiveInputScopeId);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task ResumeDoesNotReplayInstallationOrRetainConfirmation()
    {
        var host = new FakeHost(3);
        var widget = Create(host, out TestApplicationService application);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        application.InstallationHandler = async (_, _, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return true;
        };
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 126_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await Bounded(widget.WhenDetailsIdleAsync(), "loaded details");
        await widget.OnActionAsync(new(DetailAction + "uninstall", "options"));
        await Background(widget);
        await Interactive(widget);
        Assert.IsFalse(widget.RenderState.Value.DetailsExtras.ConfirmUninstall);
        await widget.OnActionAsync(new(DetailAction + "uninstall", "options"));
        await widget.OnActionAsync(new(DetailAction + "uninstall.confirm", "confirm"));
        await Bounded(started.Task, "uninstall started");
        await widget.OnActionAsync(new(DetailAction + "retry.timeline", "retry"));
        Assert.IsTrue(widget.RenderState.Value.DetailsExtras.OperationBusy, "Retry must not cancel a submitted operation.");
        await Background(widget);
        await Interactive(widget);
        await Bounded(widget.WhenDetailsIdleAsync(), "resumed after operation");
        Assert.AreEqual(1, application.InstallationRequests.Count);
        Assert.IsFalse(widget.RenderState.Value.DetailsExtras.OperationBusy);
        StringAssert.Contains(widget.RenderState.Value.DetailsExtras.OperationMessage!, "Check its outcome in Playnite");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task EachOpeningGetsFreshScopeButLoadingAndTabsKeepIt()
    {
        var host = new FakeHost(3);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var page = Snapshot(widget, 123_001);
        var games = PageNodes(widget, page.Root).Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).Take(2).ToArray();
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, games[0].Id));
        var first = Snapshot(widget, 123_002);
        Assert.AreEqual(DetailAction + "tab.description", Nodes(first.Root).Single(n => n.Id == first.InitialFocusId).ActionId);
        await widget.OnActionAsync(new(DetailAction + "tab.information", "tab"));
        var firstScroll = PageNodes(widget, Snapshot(widget, 123_020).Root).Single(node => node.StyleClasses.Contains("playnite-library-details-scroll")).Id;
        await Bounded(widget.WhenDetailsIdleAsync(), "detail loading");
        Assert.AreEqual(first.ActiveInputScopeId, Snapshot(widget, 123_003).ActiveInputScopeId);
        await widget.OnActionAsync(new(DetailAction + "tab.activity", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "detail tab");
        Assert.AreEqual(first.ActiveInputScopeId, Snapshot(widget, 123_005).ActiveInputScopeId);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsClose, "close"));
        Assert.AreEqual(page.ActiveInputScopeId, Snapshot(widget, 123_006).ActiveInputScopeId);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, games[1].Id));
        var second = Snapshot(widget, 123_007);
        Assert.AreNotEqual(first.ActiveInputScopeId, second.ActiveInputScopeId);
        Assert.AreEqual(DetailAction + "tab.description", Nodes(second.Root).Single(n => n.Id == second.InitialFocusId).ActionId);
        await widget.OnActionAsync(new(DetailAction + "tab.information", "tab"));
        Assert.AreNotEqual(firstScroll, PageNodes(widget, Snapshot(widget, 123_021).Root).Single(node => node.StyleClasses.Contains("playnite-library-details-scroll")).Id);
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(second).Count);
        await Background(widget);
        Assert.IsNotNull(widget.RenderState.Value.DetailsItem);
        Assert.AreEqual(second.ActiveInputScopeId, Snapshot(widget, 123_008).ActiveInputScopeId);
        var restartedHost = new FakeHost(3);
        var restarted = Create(restartedHost);
        await Interactive(restarted);
        await Ready(restarted, restartedHost);
        var reloadedGame = PageNodes(restarted, Snapshot(restarted, 123_009).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await restarted.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, reloadedGame.Id));
        Assert.AreNotEqual(first.ActiveInputScopeId, Snapshot(restarted, 123_010).ActiveInputScopeId,
            "A new worker must not reuse focus from an old worker's first opening.");
        await Background(restarted);
    }

    [TestMethod, Timeout(30_000)]
    public async Task HomeAndDedicatedSectionsShareReads()
    {
        var host = new FakeHost(3);
        var widget = Create(host, out TestApplicationService application);
        var achievementReads = 0;
        var activityReads = 0;
        application.AchievementsHandler = (_, _) =>
        {
            achievementReads++;
            return ValueTask.FromResult(new PlayniteAchievements(true, 0, 0, []));
        };
        application.ActivityHandler = (_, _) =>
        {
            activityReads++;
            return ValueTask.FromResult(PlayniteActivity.Unavailable);
        };
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 120_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await Bounded(widget.WhenDetailsIdleAsync(), "overview");
        Assert.AreEqual(PlayniteDetailsTab.Description, widget.RenderState.Value.DetailsExtras.Tab);
        await widget.OnActionAsync(new(DetailAction + "tab.previous", "tab"));
        Assert.AreEqual(PlayniteDetailsTab.Links, widget.RenderState.Value.DetailsExtras.Tab);
        await widget.OnActionAsync(new(DetailAction + "tab.next", "tab"));
        Assert.AreEqual(PlayniteDetailsTab.Description, widget.RenderState.Value.DetailsExtras.Tab);
        await widget.OnActionAsync(new(DetailAction + "tab.next", "tab"));
        Assert.AreEqual(PlayniteDetailsTab.Information, widget.RenderState.Value.DetailsExtras.Tab);
        await Bounded(widget.WhenDetailsIdleAsync(), "local sections do not request optional providers");
        Assert.AreEqual(1, achievementReads);
        Assert.AreEqual(1, activityReads);
        await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "achievements");
        var empty = Snapshot(widget, 120_002);
        Assert.IsTrue(PageNodes(widget, empty.Root).Any(node => node.Id == DetailAction + "achievements.empty"));
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(empty).Count);
        await widget.OnActionAsync(new(DetailAction + "tab.activity", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "activity");
        var unavailable = Snapshot(widget, 120_003);
        Assert.IsTrue(PageNodes(widget, unavailable.Root).Any(node => node.Id == DetailAction + "activity.unavailable"));
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(unavailable).Count);
        await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "cached achievements");
        Assert.AreEqual(1, achievementReads);
        Assert.AreEqual(1, activityReads);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task LateOptionalResultsCannotReplaceAnotherGameOrClosedModal()
    {
        var host = new FakeHost(3);
        var widget = Create(host, out TestApplicationService application);
        var completion = new TaskCompletionSource<PlayniteAchievements>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGame = new PlayniteAchievements(true, 3, 2, []);
        var reads = 0;
        application.AchievementsHandler = (_, _) => Interlocked.Increment(ref reads) == 1 ? new(completion.Task) : ValueTask.FromResult(secondGame);
        await Interactive(widget);
        await Ready(widget, host);
        var games = PageNodes(widget, Snapshot(widget, 121_001).Root).Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).Take(2).ToArray();
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, games[0].Id));
        await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsClose, "close"));
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, games[1].Id));
        var savedId = widget.RenderState.Value.DetailsItem!.Value.SavedId;
        completion.SetResult(new(true, 0, 0, []));
        await Bounded(widget.WhenDetailsIdleAsync(), "late optional result");
        Assert.AreEqual(savedId, widget.RenderState.Value.DetailsItem!.Value.SavedId);
        Assert.AreSame(secondGame, widget.RenderState.Value.DetailsExtras.Achievements);
        Assert.AreEqual(PlayniteDetailsTab.Description, widget.RenderState.Value.DetailsExtras.Tab);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsClose, "close"));
        Assert.IsNull(widget.RenderState.Value.DetailsItem);
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(Snapshot(widget, 121_002)).Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NewOpeningWaitsForOldAchievementReadWithoutReusingItsResult(bool sameGame)
    {
        var host = new FakeHost(3);
        var widget = Create(host, out TestApplicationService application);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<PlayniteAchievements>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var active = 0;
        var peak = 0;
        var current = new PlayniteAchievements(true, 2, 1, []);
        application.AchievementsHandler = async (_, _) =>
        {
            peak = Math.Max(peak, Interlocked.Increment(ref active));
            try
            {
                if (Interlocked.Increment(ref reads) == 1)
                { entered.SetResult(); return await release.Task; }
                return current;
            }
            finally { Interlocked.Decrement(ref active); }
        };
        await Interactive(widget);
        try
        {
            await Ready(widget, host);
            var games = PageNodes(widget, Snapshot(widget, 191_001).Root)
                .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).Take(2).ToArray();
            await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, games[0].Id));
            await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
            await Bounded(entered.Task, "first achievement read");
            var opening = widget.RenderState.Value.DetailsOpening;
            await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsClose, "close"));
            await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, games[sameGame ? 0 : 1].Id));
            await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
            Assert.AreNotEqual(opening, widget.RenderState.Value.DetailsOpening);
            Assert.IsTrue(widget.RenderState.Value.DetailsExtras.AchievementsLoading);
            Assert.IsNull(widget.RenderState.Value.DetailsExtras.Achievements);
            release.SetResult(new(true, 99, 99, []));
            await Bounded(widget.WhenDetailsIdleAsync(), "replacement achievement read");
            Assert.AreSame(current, widget.RenderState.Value.DetailsExtras.Achievements);
            Assert.AreEqual(2, reads);
            Assert.AreEqual(1, peak);
        }
        finally { release.TrySetResult(PlayniteAchievements.Unavailable); await WidgetTestHost.DestroyAsync(widget); }
    }

    [TestMethod, Timeout(30_000)]
    public async Task FailedAchievementRefreshKeepsLastGoodValueAndRetries()
    {
        var host = new FakeHost(1);
        var widget = Create(host, out TestApplicationService application);
        var original = new PlayniteAchievements(true, 2, 1, []) { CanRefresh = true };
        var refreshed = original with { Unlocked = 2 };
        var reads = 0;
        application.AchievementsHandler = (_, _) => ++reads switch
        {
            1 => ValueTask.FromResult(original),
            2 => ValueTask.FromException<PlayniteAchievements>(new Exception("private provider detail")),
            _ => ValueTask.FromResult(refreshed),
        };
        await Interactive(widget);
        try
        {
            await Ready(widget, host);
            var game = PageNodes(widget, Snapshot(widget, 192_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
            await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
            await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
            await Bounded(widget.WhenDetailsIdleAsync(), "first achievements");
            await widget.OnActionAsync(new(PlayniteLibraryDetailsPresentation.SyncGameAction, "sync"));
            await Bounded(widget.WhenDetailsIdleAsync(), "failed refresh");
            Assert.AreSame(original, widget.RenderState.Value.DetailsExtras.Achievements);
            Assert.IsFalse(widget.RenderState.Value.DetailsExtras.AchievementsLoading);
            Assert.IsNotNull(widget.RenderState.Value.DetailsExtras.AchievementsError);
            Assert.IsFalse(widget.RenderState.Value.DetailsExtras.AchievementsError!.Contains("private"));
            var retry = Nodes(Snapshot(widget, 192_002).Root).Single(node => node.ActionId == PlayniteLibraryDetailsPresentation.RetryAchievementsAction);
            Assert.AreEqual("Try again", retry.Text);
            await widget.OnActionAsync(new(retry.ActionId!, retry.Id));
            await Bounded(widget.WhenDetailsIdleAsync(), "retry achievements");
            Assert.AreSame(refreshed, widget.RenderState.Value.DetailsExtras.Achievements);
            Assert.IsNull(widget.RenderState.Value.DetailsExtras.AchievementsError);
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }

    [TestMethod, Timeout(30_000)]
    public async Task SecretAchievementsRequireRevealAndUninstallRequiresConfirmation()
    {
        var host = new FakeHost(3);
        var widget = Create(host, out TestApplicationService application);
        application.AchievementsHandler = (_, _) => ValueTask.FromResult(new PlayniteAchievements(true, 1, 0,
            [new("Secret name", "Secret description", false, null, null, null, true)]));
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 122_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        var savedId = widget.RenderState.Value.DetailsItem!.Value.SavedId;
        await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "secret achievement");
        var secret = Snapshot(widget, 122_002);
        Assert.IsFalse(PageNodes(widget, secret.Root).Any(node => node.Text is "Secret name" or "Secret description"));
        Assert.IsFalse(PageNodes(widget, secret.Root).Any(node => node.AccessibilityLabel?.Contains("Secret name") == true));
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(secret).Count);
        var achievementKey = PlayniteAchievementEntry.KeyFor(widget.RenderState.Value.DetailsExtras.Achievements!.Items[0]);
        await widget.OnActionAsync(new(DetailAction + "achievement.reveal." + achievementKey, "achievement"));
        Assert.IsTrue(widget.RenderState.Value.DetailsExtras.RevealedAchievements.Contains(achievementKey));
        await widget.OnActionAsync(new(DetailAction + "uninstall.confirm", "confirm"));
        Assert.AreEqual(0, application.InstallationRequests.Count);
        await widget.OnActionAsync(new(DetailAction + "uninstall", "options"));
        var confirmation = Snapshot(widget, 122_004);
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(confirmation).Count);
        Assert.AreEqual(DetailAction + "uninstall.cancel", confirmation.InitialFocusId);
        Assert.IsTrue(await Route(widget, confirmation, ControllerButton.B, confirmation.InitialFocusId!));
        await WaitFor(() => !widget.RenderState.Value.DetailsExtras.ConfirmUninstall, "cancel uninstall");
        Assert.IsNotNull(widget.RenderState.Value.DetailsItem);
        Assert.AreEqual(0, application.InstallationRequests.Count);
        await widget.OnActionAsync(new(DetailAction + "uninstall", "options"));
        await widget.OnActionAsync(new(DetailAction + "uninstall.confirm", "confirm"));
        await Bounded(widget.WhenDetailsIdleAsync(), "uninstall request");
        Assert.AreEqual((savedId, false), application.InstallationRequests.Single());
        await Background(widget);
        Assert.IsNotNull(widget.RenderState.Value.DetailsExtras.Achievements);
        Assert.IsFalse(widget.RenderState.Value.DetailsExtras.OperationBusy);
        Assert.IsFalse(widget.RenderState.Value.DetailsExtras.ConfirmUninstall);
    }
}

public sealed partial class PlayniteLibraryLayoutTests
{
    [TestMethod]
    public async Task WordmarkTitleStaysVisuallyEmptyUntilMetadataOrArtworkResolves()
    {
        var game = ArtworkItem("logo-app", "logo-game", "Example game", "Steam", "poster", "hero");
        var page = (await CapturePresentationAsync(State(Snapshot(WidgetPagedResourceStatus.Ready, [game]),
            PlayniteLibraryPrivateState.Empty, PlayniteLibraryRoute.Library, []))).View;
        var marked = game.Value with { Presentation = game.Presentation with { Artwork = new(
            game.Presentation.Artwork.Items.Append(new WidgetAppLibraryArtwork(WidgetAppLibraryArtworkRole.Logo,
                "wordmark", "1", WidgetAppLibraryArtworkFallback.Game)).ToArray()) } };
        ViewNode Title(bool loading, PlayniteGameDetails? full, string? error = null)
        {
            var snapshot = new PresentationWidget(PlayniteLibraryDetailsPresentation.Create(page, game, true,
                null, "Ready", null, loading, error, new() { Full = full })).RenderSnapshot("wordmarks", 1);
            return Nodes(snapshot.Root).Single(node => node.Id == "playnite-library.details.title");
        }
        var pending = Title(true, null);
        Assert.IsTrue(string.IsNullOrEmpty(pending.Text));
        Assert.AreEqual("Example game", pending.AccessibilityLabel);
        var image = Title(false, new(marked));
        Assert.AreEqual(ViewNodeKind.Image, image.Kind);
        Assert.AreEqual("wordmark", image.ArtworkHandle);
        Assert.IsNull(image.Text);
        Assert.AreEqual("Example game", image.AccessibilityLabel);
        Assert.AreEqual("Example game", Title(false, new(game.Value)).Text);
        Assert.AreEqual("Example game", Title(false, null, "Unavailable").Text);
        var summary = PlayniteLibraryPresentation.FocusedGameSummary(game.Value.SavedId, "Example game", "Steam",
            "Play", false, null, PlayniteLibraryItem.From(marked), false, true);
        var home = new PresentationWidget(new WidgetView(summary)).RenderSnapshot("home.wordmark", 1);
        Assert.AreEqual(2, Nodes(home.Root).Count(node => node.ArtworkHandle == "wordmark"), "Compact and expanded title slots");
        Assert.IsFalse(Nodes(home.Root).Any(node => node.Text == "Example game"));
        var theme = CompileStyles();
        var expanded = Nodes(home.Root).Single(node => node.StyleClasses.Contains("playnite-home-logo"));
        var logo = theme.Resolve(new("image", expanded.Id, expanded.StyleClasses.ToHashSet()));
        var text = theme.Resolve(new("text", expanded.Id,
            new HashSet<string>(["playnite-library-summary-title", "playnite-library-summary-title-home"])));
        Assert.AreEqual("92px", logo.Get("height")?.Text);
        Assert.AreEqual(logo.Get("height")?.Text, text.Get("min-height")?.Text,
            "The title fallback should reserve the same vertical space as the expanded logo.");
        Assert.AreEqual("contain", logo.Get("object-fit")?.Text);
    }

    [TestMethod]
    public async Task DescriptionKeepsRealParagraphsInsteadOfFixedCharacterChunks()
    {
        var paragraph = string.Join(" ", Enumerable.Repeat("A sentence that wraps naturally without splitting its paragraph.", 20));
        var description = paragraph + "\n\nA second paragraph.\n\n• A feature\n• Another feature";
        var game = ArtworkItem("description-app", "description-id", "Description game", "Steam", "poster", "hero");
        game = game.WithProjectedValue(game.Value with
        {
            Presentation = game.Presentation with
            {
                Metadata = new WidgetAppLibraryMetadata("description", new("test", "test", "Steam", 1))
                { Description = description },
            },
        });
        var page = (await CapturePresentationAsync(State(Snapshot(WidgetPagedResourceStatus.Ready, [game]),
            PlayniteLibraryPrivateState.Empty, PlayniteLibraryRoute.Library, []))).View;
        var snapshot = new PresentationWidget(PlayniteLibraryDetailsPresentation.Create(page,
            game, true, null, "Ready", null, extras: new() { Tab = PlayniteDetailsTab.Information })).RenderSnapshot("description.paragraphs", 1);
        var paragraphs = Nodes(snapshot.Root).Single(node => node.Id == "playnite-library.details.description.paragraphs");
        Assert.AreEqual(3, paragraphs.Children.Count);
        Assert.AreEqual(paragraph, paragraphs.Children[0].Text);
        Assert.AreEqual("A second paragraph.", paragraphs.Children[1].Text);
        Assert.AreEqual("• A feature\n• Another feature", paragraphs.Children[2].Text);
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(snapshot).Count);
    }

    [TestMethod]
    [DataRow("Played")]
    [DataRow(null)]
    public async Task PopulatedGameDetailsRemainValidAcrossTabs(string? completion)
    {
        var item = PlayniteLibraryItem.From(Item("full-app", "full-game", "Test game", "Steam"));
        var metadata = new PlayniteBridgeGame(item.Value.SavedId, "Test game", "Steam",
            true, true, false, completion, ["Favorites"], ["Adventure"], ["Windows"], 600, 1)
        {
            Developers = ["Developer"], Publishers = ["Publisher"], ReleaseDate = "2026-01-01",
            Features = ["Controller"], Series = ["Series"], AgeRatings = ["Teen"], Tags = ["Story"],
            PlayCount = 3, InstallSize = 1024, CriticScore = 80, CommunityScore = 85, UserScore = 90,
            Notes = "Saved game notes", Links = [new("Website", "https://example.com/game"),
                new("Unsafe scheme", "file:///C:/example"), new("Credentials", "https://user:password@example.com")],
        };
        var organization = PlayniteLibraryPrivateState.Empty with
        {
            Categories = Enumerable.Range(0, 7).Select(index =>
                new PlayniteLibraryCategory("category." + index, "Category " + index, [])).ToArray(),
        };
        var page = (await CapturePresentationAsync(State(Snapshot(WidgetPagedResourceStatus.Ready, [item]),
            organization, PlayniteLibraryRoute.Library, []))).View;
        foreach (var tab in Enum.GetValues<PlayniteDetailsTab>())
        {
            var modal = PlayniteLibraryDetailsPresentation.Create(page, item, true, null, "Ready", null,
                extras: new() { Full = new(item.Value, metadata), Tab = tab }, categories: organization.Categories);
            var snapshot = new PresentationWidget(modal).RenderSnapshot("populated.details", 1);
            Assert.AreEqual(0, ViewSnapshotValidator.Validate(snapshot).Count);
            var nodes = Nodes(snapshot.Root).ToArray();
            Assert.AreEqual(ProtocolConstants.MaximumContextActionCount,
                nodes.Single(node => node.Id == PlayniteLibraryDetailsPresentation.OptionsId).ContextActions.Count);
            var button = nodes.SingleOrDefault(node => node.Id == "playnite-library.details.completion.action");
            Assert.AreEqual(tab == PlayniteDetailsTab.Information, button is not null);
            Assert.AreEqual(tab == PlayniteDetailsTab.Information, nodes.Any(node => node.Id == "playnite-library.details." + "description"));
            Assert.AreEqual(tab == PlayniteDetailsTab.Information, nodes.Any(node => node.Id == "playnite-library.details." + "developers"));
            Assert.AreEqual(tab == PlayniteDetailsTab.Links, nodes.Any(node => node.Id == "playnite-library.details." + "link.0"));
            if (tab == PlayniteDetailsTab.Links)
            {
                var intent = nodes.Single(node => node.Id == "playnite-library.details.link.0").Intent;
                Assert.IsNotNull(intent);
                Assert.AreEqual(WidgetIntentContracts.OpenWebPage, intent.ContractId);
                Assert.AreEqual("https://example.com/game", intent.Payload.GetProperty("url").GetString());
                Assert.IsFalse(nodes.Any(node => node.Id is "playnite-library.details.link.1" or "playnite-library.details.link.2"));
            }
            if (tab == PlayniteDetailsTab.Information && completion is not null)
            {
                Assert.AreEqual(completion, button!.SelectOptions.Single(option => option.IsSelected).Label);
                Assert.AreNotEqual("playnite-library.details.completion", button!.Id,
                    "The action control must not collide with the loaded metadata row.");
            }
        }
    }

    [TestMethod]
    public async Task DetailsUsesPosterAndSameGameOptionsWithoutCategorySection()
    {
        var game = ArtworkItem("game-app", "game-id", "Test game", "Steam", "poster-handle", "hero-handle");
        var organization = PlayniteLibraryPrivateState.Empty with
        { Categories = [new("favorites", "My games", [game.Value.SavedId])], FavoriteSavedIds = [game.Value.SavedId] };
        var captured = await CapturePresentationAsync(State(Snapshot(WidgetPagedResourceStatus.Ready, [game]),
            organization, PlayniteLibraryRoute.Library, []));
        var page = captured.View;
        var tile = captured.RowNodes.Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        var modal = PlayniteLibraryDetailsPresentation.Create(page, game, true, null, "Ready", null,
            categories: organization.Categories, openingId: "details.opening.7", favorite: true);
        var snapshot = new PresentationWidget(modal).RenderSnapshot("details.options", 2);
        var nodes = Nodes(snapshot.Root.Children[1]).ToArray();
        var options = nodes.Single(node => node.Id == PlayniteLibraryDetailsPresentation.ContentId);
        Assert.AreEqual(ViewNodeKind.Row, nodes.Single(node => node.Id == "playnite-library.details.actions").Kind);
        Assert.AreEqual(ViewNodeKind.Grid, options.Kind);
        Assert.AreEqual(GridTrackSizing.Auto, options.GridLayout!.Rows[0].Sizing);
        Assert.AreEqual(GridTrackSizing.Auto, options.GridLayout.Rows[1].Sizing);
        Assert.AreEqual(GridTrackSizing.Star, options.GridLayout.Rows[2].Sizing);
        var section = options.Children[2];
        Assert.AreEqual("playnite-library.details.overview-header", options.Children[0].Id);
        Assert.AreEqual(ViewNodeKind.Grid, section.Children[0].Kind);
        Assert.IsTrue(Nodes(options.Children[1]).Any(node => node.StyleClasses.Contains("playnite-library-details-tabs")));
        var strip = Nodes(options.Children[1]).Single(node => node.StyleClasses.Contains("playnite-library-details-tabs"));
        Assert.AreEqual(5, strip.Children.Count(node => node.StyleClasses.Contains("wrail-navigation-shell__separator")));
        for (var i = 2; i < strip.Children.Count - 1; i += 2)
        {
            Assert.AreEqual(ViewNodeKind.Spacer, strip.Children[i].Kind);
            Assert.AreNotEqual(true, strip.Children[i].IsFocusable);
            Assert.AreEqual(strip.Children[i+1].Id, strip.Children[i-1].Focus?.Right);
        }
        Assert.IsFalse(Nodes(options.Children[1]).Any(node => node.Id == "playnite-library.details." + "poster"));
        CollectionAssert.AreEqual(new[] { "Home", "Information", "Achievements", "Captures", "Sessions", "Links" },
            Nodes(options.Children[1]).Where(node => node.ActionId?.StartsWith("playnite-library.details." + "tab.") == true)
                .Select(node => node.Text).ToArray());
        Assert.IsFalse(nodes.Any(node => node.Kind == ViewNodeKind.Button && node.Text is "Close" or "Refresh"));
        var header = nodes.Single(node => node.Id == "playnite-library.details.heading");
        Assert.IsTrue(Nodes(header).Any(node => node.Id == "playnite-library.details.title"));
        var back = nodes.Single(node => node.Id == "playnite-library.details.back");
        Assert.AreEqual("Back to games", back.AccessibilityLabel);
        Assert.AreEqual(PlayniteLibraryActions.DetailsClose, back.ActionId);

        var anchor = nodes.Single(node => node.Id == PlayniteLibraryDetailsPresentation.OptionsId);
        CollectionAssert.IsSubsetOf(tile.ContextActions.ToArray(), anchor.ContextActions.ToArray());
        Assert.IsTrue(anchor.ContextActions.Any(action => action.ActionId == "playnite-library.details.uninstall"));
        Assert.AreEqual(ControllerButton.X, anchor.ContextMenuButton);
        Assert.AreEqual(0, options.ContextActions.Count);
        Assert.IsTrue(Nodes(header).Any(node => node.Id == anchor.Id));
        Assert.IsFalse(anchor.ContextActions.Any(action => action.Label == "Refresh details"));
        var facts = nodes.Single(node => node.Id == "playnite-library.details.identity");
        var platform = facts.Children.Last();
        Assert.AreEqual("Platform", platform.Children[0].Text);
        Assert.AreEqual("Steam", platform.Children[1].Text);
        Assert.IsFalse(Nodes(header).Any(node => node.Text == "Steam"));
        Assert.IsTrue(anchor.ContextActions.Any(option => option.ActionId == "playnite-library.details.choose-status"));
        Assert.IsFalse(nodes.Any(node => node.Text is "Installed" or "Not installed"));
        Assert.AreEqual("poster-handle", nodes.Single(node => node.Id == "playnite-library.details.poster").ArtworkHandle,
            "The compact header retains one identifying poster when store media is unavailable.");
        Assert.IsFalse(nodes.Any(node => node.Id == "playnite-library.details." + "categories.title"));
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(snapshot).Count);
    }

    [TestMethod]
    public async Task RichDetailsRemainBoundedAndValidAcrossOptionalStates()
    {
        var game = PlayniteLibraryItem.From(Item("details-app", "details-game", "Test game", "Steam"));
        var achievements = new PlayniteAchievements(true, 4000, 0,
            Enumerable.Range(0, 4000).Select(index => new PlayniteAchievement(
                "Achievement " + index, "A description", false, null, null, null, false)).ToArray());
        var activity = new PlayniteActivity(true, 600000,
            Enumerable.Range(0, 10000).Select(_ => new PlayniteSession(null, 60, "Play")).ToArray());
        var cases = new PlayniteDetailsExtras[]
        {
            new() { Tab = PlayniteDetailsTab.Description },
            new() { Tab = PlayniteDetailsTab.Information },
            new() { Tab = PlayniteDetailsTab.Links },
            new() { Tab = PlayniteDetailsTab.Achievements, AchievementsLoading = true },
            new() { Tab = PlayniteDetailsTab.Achievements, AchievementsError = "Refresh to retry" },
            new() { Tab = PlayniteDetailsTab.Achievements, Achievements = new(true, 0, 0, []) },
            new() { Tab = PlayniteDetailsTab.Achievements, Achievements = achievements },
            new() { Tab = PlayniteDetailsTab.Achievements, Achievements = achievements, Page = 199 },
            new() { Tab = PlayniteDetailsTab.Activity, ActivityLoading = true },
            new() { Tab = PlayniteDetailsTab.Activity, ActivityError = "Refresh to retry" },
            new() { Tab = PlayniteDetailsTab.Activity, Activity = activity },
            new() { Tab = PlayniteDetailsTab.Activity, Activity = activity, Page = 499 },
            new() { ConfirmUninstall = true },
        };
        var page = (await CapturePresentationAsync(State(Snapshot(WidgetPagedResourceStatus.Ready, [game]),
            PlayniteLibraryPrivateState.Empty, PlayniteLibraryRoute.Library, []))).View;
        string? sharedHeader = null;
        foreach (var state in cases)
        {
            var view = PlayniteLibraryDetailsPresentation.Create(page, game, true, null, "Ready", null, extras: state);
            var snapshot = new PresentationWidget(view).RenderSnapshot("details.fixture", 1);
            Assert.AreEqual(0, ViewSnapshotValidator.Validate(snapshot).Count, state.ToString());
            Assert.IsTrue(Nodes(snapshot.Root).Count() < 300, "Optional lists must not expand the entire provider result into the view.");
            if (!state.ConfirmUninstall)
            {
                var layout = Nodes(snapshot.Root).Single(node => node.Id == PlayniteLibraryDetailsPresentation.ContentId);
                Assert.AreEqual(3, layout.Children.Count);
                var header = layout.Children[0];
                Assert.AreEqual("playnite-library.details.overview-header", header.Id);
                var headerJson = System.Text.Json.JsonSerializer.Serialize(header);
                sharedHeader ??= headerJson;
                Assert.AreEqual(sharedHeader, headerJson, "Artwork and game controls must retain the same layout on every tab and load state.");
                Assert.IsTrue(Nodes(header).All(node => node.Transition is null), "The shared game header must not animate with a section.");
                var rail = layout.Children[1];
                Assert.IsTrue(Nodes(rail).Any(node => node.StyleClasses.Contains("playnite-library-details-tabs")),
                    "Tabs stay below the shared header, ahead of every variable-height section.");
                Assert.IsFalse(Nodes(rail).Any(node => node.Id == "playnite-library.details.overview-header"));
                var section = layout.Children[2];
                Assert.AreEqual("playnite-library.details.tab.content", section.Id);
                Assert.AreEqual(state.Tab.ToString().ToLowerInvariant(), section.Transition!.Key,
                    "Achievements, including loading and empty states, must share the section transition.");
                Assert.AreEqual(GridTrackSizing.Star, layout.GridLayout!.Rows[2].Sizing);
                Assert.AreEqual(GridTrackSizing.Star, section.GridLayout!.Rows[0].Sizing);
                Assert.IsFalse(Nodes(section).Any(node => node.Id is "playnite-library.details.overview-header" or "playnite-library.details.play"));
                Assert.AreEqual(state.Tab is PlayniteDetailsTab.Achievements or PlayniteDetailsTab.Description ? ViewNodeKind.Grid : ViewNodeKind.Scroll,
                    section.Children[0].Kind, "Each virtualized list owns its viewport.");
            }
            ExportFixture("Details-" + state.Tab + "-" + state.Page + "-" + state.AchievementsLoading + "-" + state.ActivityLoading + "-" + state.ConfirmUninstall, snapshot);
        }
    }

    [TestMethod]
    public async Task SharedNavigationSeparatesPageAndGameOptionsAndLibraryAdvertisesSearch()
    {
        var game = PlayniteLibraryItem.From(Item("app-layout", "saved-layout", "Test game", "Steam"));
        ViewNode? previousHeader = null;
        foreach (var route in new[] { PlayniteLibraryRoute.Library, PlayniteLibraryRoute.Browse })
        {
            var state = State(Snapshot(WidgetPagedResourceStatus.Ready, [game]), PlayniteLibraryPrivateState.Empty, route, []);
            var snapshot = new PresentationWidget((await CapturePresentationAsync(state)).View).RenderSnapshot("navigation", 1);
            var nodes = Nodes(snapshot.Root).ToArray();
            var header = nodes.Single(node => node.Id == "playnite-library.home.actions");
            if (previousHeader is not null)
            {
                CollectionAssert.AreEqual(previousHeader.StyleClasses.ToArray(), header.StyleClasses.ToArray());
                CollectionAssert.AreEqual(previousHeader.Children.Select(node => node.Id).ToArray(), header.Children.Select(node => node.Id).ToArray());
            }
            previousHeader = header;
            Assert.IsTrue(nodes.Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).All(node => node.ContextMenuButton == ControllerButton.X));
            var menu = nodes.Single(node => node.Id == "playnite-library.library.menu");
            Assert.AreEqual(ControllerButton.Menu, menu.ContextMenuButton);
            Assert.IsTrue(menu.ContextActions.Any(action => action.ActionId == PlayniteLibraryActions.CategoriesOpen));
            if (route == PlayniteLibraryRoute.Browse)
            {
                var frame = nodes.Single(node => node.Id == "playnite-library.browse.frame");
                CollectionAssert.AreEqual(new[] { header.Id, "playnite-library.browse.page" }, frame.Children.Select(node => node.Id).ToArray());
                var hint = nodes.Single(node => node.Id == "playnite-library.browse.hint.search.key");
                Assert.AreEqual(ControllerPrompt.LeftStickPress, hint.ControllerPrompt);
                Assert.IsTrue(nodes.SelectMany(node => node.Shortcuts).Any(shortcut => shortcut.Button == ControllerButton.LeftStick && shortcut.ActionId == PlayniteLibraryActions.SearchFocus));
            }
            Assert.AreEqual(0, ViewSnapshotValidator.Validate(snapshot).Count);
        }
    }
}
