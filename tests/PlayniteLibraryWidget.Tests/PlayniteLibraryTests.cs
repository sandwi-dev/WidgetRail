using System.Text.Json;
using System.Text;
using System.Globalization;
using WidgetRail.Samples.PlayniteLibrary;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LauncherWidget = WidgetRail.Samples.PlayniteLibrary.PlayniteLibraryWidget;

namespace WidgetRail.Tests.PlayniteLibrary;

[TestClass]
public sealed partial class PlayniteLibraryTests
{
    [TestMethod, Timeout(30_000)]
    public async Task PageNavigationKeepsBackgroundOutsideTheChangingInputScope()
    {
        var host = new FakeHost(3);
        var widget = Create(host);
        await Interactive(widget); await Ready(widget, host);
        var home = Snapshot(widget, 112_001);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "library"));
        var browse = Snapshot(widget, 112_002);
        Assert.AreNotEqual(home.ActiveInputScopeId, browse.ActiveInputScopeId,
            "Navigation retains independent page focus and action scopes.");
        Assert.AreEqual(home.Root.InputScopeId, browse.Root.InputScopeId);
        Assert.AreEqual("playnite-library.presentation", home.Root.InputScopeId);
        foreach (var page in new[] { home, browse })
        {
            var background = page.Root.Children.Single();
            Assert.AreEqual(ViewNodeKind.BackgroundSurface, background.Kind);
            Assert.AreEqual("playnite-library.cinematic", background.Id);
            Assert.AreEqual(page.ActiveInputScopeId, background.Children.Single().InputScopeId);
            Assert.AreEqual(0, ViewSnapshotValidator.Validate(page).Count);
        }
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task DetailsFetchFullDescriptionWithoutReplacingLibraryProjection()
    {
        var host = new FakeHost(3);
        host.ResolveHandler = request => request.SavedIds.Select(id =>
        {
            var item = host.ItemFactory(int.Parse(id.AsSpan(id.LastIndexOf('-') + 1)));
            return item with { Presentation = item.Presentation with
            {
                Metadata = new WidgetAppLibraryMetadata("full", new("Playnite", "full", "Steam", 1))
                { Description = "Full game description from the detail endpoint." },
            } };
        }).ToArray();
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 112_001).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await Bounded(widget.WhenDetailsIdleAsync(), "full details");
        await widget.OnActionAsync(new(DetailAction + "tab.information", "tab"));
        var modal = Snapshot(widget, 112_002);
        Assert.AreEqual("Full game description from the detail endpoint.",
            PageNodes(widget, modal.Root).Single(node => node.Id == "playnite-library.details.description").Text);
        Assert.IsNull(HomeItems(widget).First().Presentation.Metadata?.Description);
        var poster = PageNodes(widget, modal.Root).Single(node => node.Id == "playnite-library.details.poster");
        Assert.IsTrue(poster.Kind is ViewNodeKind.Image or ViewNodeKind.Icon);
        Assert.IsFalse(Nodes(poster).Any(node => node.Id == PlayniteLibraryDetailsPresentation.PlayId));
        Assert.IsTrue(PageNodes(widget, modal.Root).Any(node => node.Id == PlayniteLibraryDetailsPresentation.PlayId));
        await Background(widget);
    }

    [TestMethod]
    public void HtmlDescriptionsAreReadableAndLongDescriptionsAreBoundedNotDiscarded()
    {
        Assert.AreEqual("Explore & discover", PlayniteDescriptionText.Normalize("<p>Explore &amp; <b>discover</b></p><script>bad()</script>"));
        var longDescription = PlayniteDescriptionText.Normalize("<p>" + new string('x', 6000) + "</p>");
        Assert.IsNotNull(longDescription);
        Assert.AreEqual(4096, longDescription.Length);
        Assert.IsFalse(longDescription.Contains('<'));
    }

    [TestMethod, Timeout(30_000)]
    public async Task DetailsPlayUsesExactGameAndSurvivesDeactivation()
    {
        var host = new FakeHost(3);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 111_000).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).Skip(1).First();
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        var modal = Snapshot(widget, 111_001);
        Assert.AreEqual(DetailAction + "tab.description", Nodes(modal.Root).Single(n => n.Id == modal.InitialFocusId).ActionId);
        await widget.OnActionAsync(new(PlayniteLibraryActions.Launch, PlayniteLibraryDetailsPresentation.PlayId));
        CollectionAssert.AreEqual(new[] { "app-00001" }, host.Launches.ToArray());
        await Background(widget);
        Assert.AreEqual("saved-00001", widget.RenderState.Value.DetailsItem!.Value.SavedId);
        Assert.AreEqual(ViewNodeKind.ModalLayer, Snapshot(widget, 111_002).Root.Kind);
        await widget.OnActionAsync(new(PlayniteLibraryActions.Launch, PlayniteLibraryDetailsPresentation.PlayId));
        Assert.AreEqual(1, host.Launches.Count, "Hidden details cannot launch another game.");
    }

    [TestMethod, Timeout(30_000)]
    public async Task DetailsStayReadableButCannotLaunchRemovedGames()
    {
        var host = new FakeHost(3);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var game = PageNodes(widget, Snapshot(widget, 111_010).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        host.QueryHandler = (_, _) => ValueTask.FromResult(new WidgetAppLibraryPage([], null, null, "removed"));
        await widget.OnActionAsync(new(PlayniteLibraryActions.Refresh, "refresh"));
        await Bounded(widget.WhenLibraryIdleAsync(), "removed game refresh");
        var modal = Snapshot(widget, 111_011);
        Assert.AreEqual(ViewNodeKind.ModalLayer, modal.Root.Kind);
        Assert.IsTrue(PageNodes(widget, modal.Root).Single(node => node.Id == PlayniteLibraryDetailsPresentation.PlayId).IsDisabled == true);
        await widget.OnActionAsync(new(PlayniteLibraryActions.Launch, PlayniteLibraryDetailsPresentation.PlayId));
        Assert.AreEqual(0, host.Launches.Count);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsClose, "close"));
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(Snapshot(widget, 111_012)).Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task GameActivationOpensDetailsModalAndBackRestoresTheLibrary()
    {
        var host = new FakeHost(20);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var page = Snapshot(widget, 110_001);
        var game = PageNodes(widget, page.Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        Assert.IsTrue(await Route(widget, page, ControllerButton.A, game.Id));
        await WaitFor(() => widget.RenderState.Value.DetailsItem is not null, "details opening");
        var modal = Snapshot(widget, 110_002);
        Assert.AreEqual(ViewNodeKind.ModalLayer, modal.Root.Kind);
        Assert.AreEqual(0, host.Launches.Count, "Opening details must not launch a game.");
        Assert.AreEqual(page.Root.Id, modal.Root.Children[0].Id);
        // Opening details keeps the library in place. Only the inside of the dialog owns capture navigation.
        Assert.IsFalse(Nodes(modal.Root.Children[0]).Any(node => node.Transition?.Kind == WidgetTransitionKind.Page));
        var frame = Nodes(modal.Root).Single(node => node.Transition?.Kind == WidgetTransitionKind.Page);
        Assert.AreEqual("playnite-library.details.frame", frame.Id);
        Assert.AreEqual("overview", frame.Transition!.Key);
        Assert.AreEqual(page.Surface, modal.Surface);
        Assert.IsFalse(await Route(widget, modal, ControllerButton.A, game.Id), "Background controls cannot activate.");
        Assert.IsTrue(await Route(widget, modal, ControllerButton.B, modal.InitialFocusId!));
        await WaitFor(() => widget.RenderState.Value.DetailsItem is null, "details closing");
        var returned = Snapshot(widget, 110_003);
        Assert.AreEqual(page.ActiveInputScopeId, returned.ActiveInputScopeId);
        Assert.AreEqual(page.Root.Id, returned.Root.Id);
        Assert.IsTrue(PageNodes(widget, returned.Root).Any(node => node.Id == game.Id));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task LibraryIsRootAndLeftStickClickTargetsOnlySearch()
    {
        var host = new FakeHost(20);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "library"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Library");
        var page = Snapshot(widget, 110_010);
        Assert.IsFalse(await Route(widget, page, ControllerButton.B, page.InitialFocusId!),
            "Root Library leaves Back to the host.");
        Assert.IsTrue(await Route(widget, page, ControllerButton.LeftStick, page.InitialFocusId!));
        await WaitFor(() => widget.RenderState.Value.SearchFocusPending, "search entry");
        var search = Snapshot(widget, 110_011);
        Assert.AreEqual("playnite-library.search.group", search.FocusGroupEntryRequest?.GroupId);
        Assert.AreEqual("playnite-library.search", search.InitialFocusId);
        var request = search.FocusGroupEntryRequest!.RequestId;
        Assert.AreEqual(request, Snapshot(widget, 110_012).FocusGroupEntryRequest?.RequestId);
        Assert.IsTrue(await Route(widget, Snapshot(widget, 110_012), ControllerButton.LeftStick, search.InitialFocusId!));
        await WaitFor(() => widget.RenderState.Value.ContentEntryRequestId > request, "repeat search entry");
        Assert.IsTrue(Snapshot(widget, 110_013).FocusGroupEntryRequest!.RequestId > request);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        var preview = Snapshot(widget, 110_014);
        Assert.IsNull(preview.FocusGroupEntryRequest, "Moving to the tray must retire the search request.");
        Assert.IsFalse(widget.RenderState.Value.SearchFocusPending);
        await Interactive(widget);
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(Snapshot(widget, 110_015)).Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task ClearLibrarySearchPreservesFiltersAndReturnsToSearch()
    {
        var host = new FakeHost(20);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "library"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Library");
        await widget.OnActionAsync(new(PlayniteLibraryActions.InstalledFilter, "filter"));
        await widget.OnActionAsync(new(PlayniteLibraryActions.SearchCommit, "playnite-library.search") { CommittedText = "game" });
        await Bounded(widget.WhenLibraryIdleAsync(), "Search");
        var before = Snapshot(widget, 110_020);
        var group = PageNodes(widget, before.Root).Single(node => node.Id == "playnite-library.search.group");
        Assert.AreEqual(ControllerPrompt.LeftStickPress, group.Children[0].ControllerPrompt);
        Assert.AreEqual("playnite-library.search", group.Children[1].Id);
        var clear = PageNodes(widget, before.Root).Single(node => node.Id == PlayniteLibraryActions.SearchClear);
        Assert.IsFalse(clear.IsDisabled == true);
        await widget.OnActionAsync(new(PlayniteLibraryActions.SearchClear, clear.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "Clear search");
        var after = Snapshot(widget, 110_021);
        Assert.AreEqual("", PageNodes(widget, after.Root).Single(node => node.Id == "playnite-library.search").TextEntryValue);
        Assert.AreEqual("playnite-library.search.group", after.FocusGroupEntryRequest!.GroupId);
        Assert.IsTrue(PageNodes(widget, after.Root).Single(node => node.Id == PlayniteLibraryActions.InstalledFilter).StyleClasses.Contains("playnite-library-filter-active"));
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(after).Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task DestinationNavigationRequestsOnlyGameContentOnce()
    {
        var host = new FakeHost(20);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var home = Snapshot(widget, 99_200);
        var homeGroup = Nodes(home.Root).Single(node => node.Id == PlayniteLibraryPresentation.HomeRailId);
        Assert.AreEqual(ViewNodeKind.IndexedCollection, homeGroup.Kind, "The native rail owns remembered focus.");
        Assert.IsFalse(Nodes(homeGroup).Any(node => node.Id.StartsWith("playnite-library.nav.", StringComparison.Ordinal)));
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "playnite-library.nav.library"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Library header entry");
        var browse = Snapshot(widget, 99_201);
        var browseRequest = AssertContentEntry(browse);
        Assert.AreEqual(browseRequest, Snapshot(widget, 99_202).FocusGroupEntryRequest!.RequestId,
            "Ordinary renders must not issue a fresh focus request.");
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "playnite-library.nav.library"));
        var repeated = Snapshot(widget, 99_203);
        Assert.IsTrue(AssertContentEntry(repeated) > browseRequest, "A on the active destination still enters its content.");
        Assert.IsTrue(await NavigateHome(widget, repeated.InitialFocusId!));
        await Bounded(widget.WhenLibraryIdleAsync(), "Home destination game content");
        var returned = Snapshot(widget, 99_204);
        Assert.IsTrue(AssertContentEntry(returned) > browseRequest);
        await Background(widget);
        Assert.IsNull(Snapshot(widget, 99_205).FocusGroupEntryRequest, "Hidden widgets must retire pending focus entry.");

        static long AssertContentEntry(ViewSnapshot snapshot)
        {
            Assert.AreEqual(0, ViewSnapshotValidator.Validate(snapshot).Count);
            var request = snapshot.FocusGroupEntryRequest;
            Assert.IsNotNull(request);
            var group = Nodes(snapshot.Root).Single(node => node.Id == request.GroupId);
            Assert.IsFalse(Nodes(group).Any(node => node.Id.StartsWith("playnite-library.nav.", StringComparison.Ordinal) ||
                node.Id.StartsWith("playnite-library.filter.", StringComparison.Ordinal)));
            Assert.IsTrue(group.Kind == ViewNodeKind.IndexedCollection || Nodes(group).Any(node => node.Id == group.InitialChildFocusId &&
                node.ActionId == PlayniteLibraryActions.DetailsOpen));
            return request.RequestId;
        }
    }

    [TestMethod, Timeout(30_000)]
    public async Task HomeNavigationReturnsFromBrowseWithoutResettingItsQuery()
    {
        var host = new FakeHost(20);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var initialQueries = host.Queries.Count;
        await widget.OnActionAsync(new(PlayniteLibraryActions.HomeOpen, "playnite-library.nav.home"));
        Assert.AreEqual(initialQueries, host.Queries.Count, "Selecting the current Home must be a no-op.");
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "playnite-library.nav.library"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse navigation");
        await widget.OnActionAsync(new(PlayniteLibraryActions.SearchCommit, "playnite-library.search")
        {
            CommittedText = "Game 00001",
        });
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse search");
        var browseQuery = widget.RenderState.Value.BrowseCollection.Query;
        var beforeReturn = host.Queries.Count;
        await widget.OnActionAsync(new(PlayniteLibraryActions.HomeOpen, "playnite-library.nav.home"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Home navigation");
        Assert.AreEqual(beforeReturn + 1, host.Queries.Count);
        var home = Snapshot(widget, 99_100);
        Assert.IsTrue(PageNodes(widget, home.Root).Single(node => node.ActionId == PlayniteLibraryActions.HomeOpen).IsSelected == true);
        Assert.AreEqual(browseQuery, widget.RenderState.Value.BrowseCollection.Query);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "playnite-library.nav.library"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse reopen");
        Assert.AreEqual(browseQuery, widget.RenderState.Value.BrowseCollection.Query);
        await Background(widget);
        await widget.OnActionAsync(new(PlayniteLibraryActions.HomeOpen, "playnite-library.nav.home"));
        Assert.IsTrue(PageNodes(widget, Snapshot(widget, 99_101).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.BrowseOpen && node.Id != "playnite-library.home.view-library").IsSelected == true,
            "Inactive navigation must not change the route.");
    }

    [TestMethod, Timeout(30_000)]
    public async Task InstalledFilterCombinesWithFavoritesAndClearRestoresAllGames()
    {
        var host = new FakeHost(20);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        await widget.OnActionAsync(new(PlayniteLibraryActions.Favorite,
            Snapshot(widget, 91_000).InitialFocusId!));
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse");
        Assert.IsFalse(widget.RenderState.Value.BrowseCollection.Query.InstalledOnly);
        var before = widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner;
        await widget.OnActionAsync(new(PlayniteLibraryActions.InstalledFilter, PlayniteLibraryActions.InstalledFilter));
        await Bounded(widget.WhenLibraryIdleAsync(), "installed filter");
        Assert.IsTrue(host.Queries[^1].Query.InstalledOnly);
        Assert.AreNotEqual(before, widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner);
        var enabled = PageNodes(widget, Snapshot(widget, 91_001).Root).Single(node => node.Id == PlayniteLibraryActions.InstalledFilter);
        Assert.AreEqual("Installed", enabled.Text);
        CollectionAssert.Contains(enabled.StyleClasses.ToArray(), "playnite-library-filter-active");
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 91_002).Root).Single(node => node.Id == PlayniteLibraryActions.AllGames).IsDisabled == true);
        await widget.OnActionAsync(new(PlayniteLibraryActions.FavoritesFilter, PlayniteLibraryActions.FavoritesFilter));
        await Bounded(widget.WhenLibraryIdleAsync(), "installed favorites");
        Assert.IsTrue(widget.RenderState.Value.BrowseCollection.FavoriteFilter);
        Assert.IsTrue(host.Queries[^1].Query.InstalledOnly);
        await widget.OnActionAsync(new(PlayniteLibraryActions.InstalledFilter, PlayniteLibraryActions.InstalledFilter));
        await Bounded(widget.WhenLibraryIdleAsync(), "all favorites");
        Assert.IsFalse(host.Queries[^1].Query.InstalledOnly);
        Assert.IsTrue(widget.RenderState.Value.BrowseCollection.FavoriteFilter);
        await widget.OnActionAsync(new(PlayniteLibraryActions.InstalledFilter, PlayniteLibraryActions.InstalledFilter));
        await Bounded(widget.WhenLibraryIdleAsync(), "installed again");
        await widget.OnActionAsync(new(PlayniteLibraryActions.QueryClear, PlayniteLibraryActions.QueryClear));
        await Bounded(widget.WhenLibraryIdleAsync(), "clear filters");
        Assert.IsFalse(host.Queries[^1].Query.InstalledOnly);
        Assert.IsFalse(widget.RenderState.Value.BrowseCollection.FavoriteFilter);
        Assert.AreEqual("Installed", PageNodes(widget, Snapshot(widget, 91_003).Root).Single(node => node.Id == PlayniteLibraryActions.InstalledFilter).Text);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task BrowseIncludesUninstalledGamesWithOptionsButCannotLaunchThem()
    {
        var clock = new ManualTimerTimeProvider();
        var host = new FakeHost(3);
        host.ItemFactory = index => index != 1 ? Item(index) : Item(index) with
        {
            Presentation = Item(index).Presentation with
            {
                Availability = new(WidgetAppLibraryAvailabilityState.Unavailable, false, "owned_not_installed"),
                Capabilities = new([]),
            },
        };
        var widget = Create(host, clock);
        await Interactive(widget);
        await Ready(widget, host);
        Assert.IsTrue(host.Queries[0].Query.InstalledOnly);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "all-games Browse");
        Assert.IsFalse(host.Queries[^1].Query.InstalledOnly);
        var tile = BrowseNodes(widget).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen && node.AccessibilityLabel!.StartsWith("Game 00001", StringComparison.Ordinal));
        Assert.IsFalse(tile.IsDisabled == true, "The game remains navigable and its X options remain available.");
        StringAssert.Contains(tile.AccessibilityLabel!, "Not installed");
        Assert.AreEqual(ControllerButton.X, tile.ContextMenuButton);
        Assert.IsTrue(tile.ContextActions.Where(action => action.ActionId != PlayniteLibraryActions.Launch).All(action => !action.IsDisabled));
        Assert.IsTrue(tile.ContextActions.Single(action => action.ActionId == PlayniteLibraryActions.Launch).IsDisabled);
        Assert.IsTrue(Nodes(tile).Any(node => node.Text == "Not installed"),
            "A missing cover must retain readable availability alongside its title.");
        var focusRequest = Snapshot(widget, 90_010_1).InitialFocusId;
        await widget.OnActionAsync(new(PlayniteLibraryActions.Launch, tile.Id));
        Assert.AreEqual(0, host.Launches.Count);
        Assert.IsNull(widget.RenderState.Value.LaunchingSavedId);
        var feedback = Snapshot(widget, 90_011);
        Assert.IsTrue(PageNodes(widget, feedback.Root).Any(node => node.Text == "Game not installed"));
        Assert.IsTrue(PageNodes(widget, feedback.Root).Any(node => node.Text ==
            "Open Playnite and install this game first. Then refresh your library here."));
        Assert.AreEqual(focusRequest, feedback.InitialFocusId,
            "Showing install guidance must not replace the current focus request.");
        clock.Advance(UI.DefaultToastDuration);
        await Bounded(widget.WhenActionFeedbackIdleAsync(), "install guidance expiry");
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 90_012).Root).Any(node => node.Text == "Game not installed"));
        await widget.OnActionAsync(new(PlayniteLibraryActions.Favorite, tile.Id));
        CollectionAssert.Contains(host.Authority.FavoriteGameIds.ToArray(), "saved-00001");
        await widget.OnActionAsync(new(PlayniteLibraryActions.Hide, tile.Id));
        CollectionAssert.Contains(host.Authority.HiddenGameIds.ToArray(), "saved-00001");
        await widget.OnActionAsync(new(PlayniteLibraryActions.QueryClear, PlayniteLibraryActions.QueryClear));
        Assert.IsFalse(widget.RenderState.Value.BrowseCollection.Query.InstalledOnly);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task HeaderNavigationRetainsGameEntryWithoutRoutineRefresh()
    {
        var host = new FakeHost(20);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var snapshot = Snapshot(widget, 90_001);
        var header = PageNodes(widget, snapshot.Root).Single(node => node.Id == "playnite-library.home.actions");
        CollectionAssert.AreEquivalent(new[] { PlayniteLibraryActions.HomeOpen, PlayniteLibraryActions.BrowseOpen },
            Nodes(header).Where(node => node.ActionId is PlayniteLibraryActions.HomeOpen or PlayniteLibraryActions.BrowseOpen)
                .Select(node => node.ActionId).ToArray());
        Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, snapshot.InitialFocusId);
        Assert.IsFalse(PageNodes(widget, snapshot.Root).Single(node => node.Id == "playnite-library.library.menu")
            .ContextActions.Any(action => action.ActionId == PlayniteLibraryActions.Refresh));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task HomeAndBrowseRetainExactIndexedQueriesAcrossReopening()
    {
        var host = new FakeHost(40);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        Assert.AreEqual(10_000, host.MaximumRequestedLimit);
        Assert.AreEqual(40, HomeItems(widget).Count);
        using (var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "home-demand"))
        using (var lease = await indexed.AcquireAsync(PlayniteLibraryPresentation.HomeRailId, 32, 4))
            Assert.AreEqual(4, lease.Range.Items.Count);
        Assert.AreEqual(1, host.Queries.Count, "Demanded rows must not requery the provider.");
        var queryCount = host.Queries.Count;
        await Background(widget);
        await Visible(widget);
        await Bounded(widget.WhenWarmStateIdleAsync(), "Home activation warm state");
        await Bounded(widget.WhenLibraryIdleAsync(), "Home activation refresh");
        Assert.AreEqual(queryCount + 1, host.Queries.Count);
        Assert.AreEqual(40, HomeItems(widget).Count);
        await Interactive(widget);
        await Visible(widget);
        await Interactive(widget);
        await Bounded(widget.WhenLibraryIdleAsync(), "focus transitions");
        Assert.AreEqual(queryCount + 1, host.Queries.Count,
            "Visible/Interactive focus changes must not refresh Home again.");
        var selected = HomeItems(widget)[0];
        await widget.OnActionAsync(new(PlayniteLibraryActions.Favorite,
            PlayniteLibraryIdentity.FocusId("grid", selected.Key)));
        CollectionAssert.Contains(host.Authority.FavoriteGameIds.ToArray(), selected.Value.SavedId,
            "Cached games must retain usable favorite authority after reopening.");

        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "initial Browse load");
        Assert.AreEqual(40, BrowseItems(widget).Count);
        Assert.AreEqual(10_000, host.MaximumRequestedLimit, "The test application captures its complete logical query once.");
        queryCount = host.Queries.Count;
        var browseGeneration = widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner;
        await Background(widget);
        await Interactive(widget);
        await Bounded(widget.WhenLibraryIdleAsync(), "cached Browse reopen");
        Assert.AreEqual(queryCount, host.Queries.Count, "Reopening must not issue a Browse query.");
        Assert.AreEqual(browseGeneration, widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner);
        await widget.OnActionAsync(new(PlayniteLibraryActions.Refresh, PlayniteLibraryActions.Refresh));
        await Bounded(widget.WhenLibraryIdleAsync(), "explicit Browse refresh");
        Assert.AreEqual(queryCount + 1, host.Queries.Count);
        Assert.AreSame(browseGeneration, widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner, "A refresh with unchanged membership preserves logical identity.");
        var browse = Snapshot(widget, 901);
        queryCount = host.Queries.Count;
        Assert.IsTrue(await NavigateHome(widget, browse.InitialFocusId!));
        await Bounded(WaitForHomeRefresh(), "Browse return refresh");
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse return drain");
        Assert.AreEqual(queryCount + 1, host.Queries.Count,
            "Returning from Browse must refresh Home exactly once.");
        await Background(widget);

        async Task WaitForHomeRefresh()
        {
            while (host.Queries.Count == queryCount) await Task.Delay(1);
        }
    }

    [TestMethod, Timeout(30_000)]
    public async Task HomeActivationRetriesAnErrorOnce()
    {
        var host = new FakeHost(40) { FailAfterOffset = 0 };
        var widget = Create(host);
        await Interactive(widget);
        await Bounded(host.FirstQueryStarted.Task, "failed initial query");
        await Bounded(widget.WhenLibraryIdleAsync(), "failed initial query completion");
        Assert.AreEqual(WidgetPagedResourceStatus.Error, widget.HomeCollection.Status);
        var queryCount = host.Queries.Count;
        await Background(widget);
        host.FailAfterOffset = null;
        await Interactive(widget);
        await Bounded(widget.WhenWarmStateIdleAsync(), "recovery warm state");
        await Bounded(widget.WhenLibraryIdleAsync(), "activation recovery");
        Assert.AreEqual(queryCount + 1, host.Queries.Count);
        Assert.AreEqual(WidgetPagedResourceStatus.Ready, widget.HomeCollection.Status);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task QueuedRefreshAndReopenCanContinueHomeRangeDemand()
    {
        var host = new FakeHost(300) { YieldQueries = true };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var owner = widget.RenderState.Value.IndexedHome.Publication!.QueryOwner;
        for (var iteration = 0; iteration < 12; iteration++)
        {
            await widget.OnActionAsync(new(PlayniteLibraryActions.Refresh, PlayniteLibraryActions.Refresh));
            await widget.WhenLibraryIdleAsync();
            using (var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "home-reopen"))
            using (var lease = await indexed.AcquireAsync(PlayniteLibraryPresentation.HomeRailId, 250, 4))
                Assert.AreEqual(PlayniteLibraryIdentity.Key("saved-00250").Value, lease.Range.Items[0].Key);
            await Background(widget);
            await Interactive(widget);
            await widget.WhenWarmStateIdleAsync();
            await widget.WhenLibraryIdleAsync();
            Assert.AreSame(owner, widget.RenderState.Value.IndexedHome.Publication!.QueryOwner);
        }
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task HomeFavoriteKeepsFocusWhileSavingAndAfterCompletion()
    {
        foreach (var succeeds in new[] { true, false })
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new FakeHost(8) { FavoriteCompletion = completion.Task };
            var widget = Create(host);
            await Interactive(widget);
            await Ready(widget, host);
            var before = Snapshot(widget, 1);
            var tile = PageNodes(widget, before.Root).Where(node => node.CollectionItemKey is not null).Skip(1).First();
            var favorite = widget.OnActionAsync(new(PlayniteLibraryActions.Favorite, tile.Id)).AsTask();
            try
            {
                Assert.IsTrue(widget.RenderState.Value.OrganizationBusy);
                var saving = Snapshot(widget, 2);
                Assert.AreEqual(before.InitialFocusId, saving.InitialFocusId,
                    "Saving a favorite must not replace the rail default with Refresh.");
                Assert.IsTrue(PageNodes(widget, saving.Root).Single(node => node.Id == tile.Id).IsDisabled == true,
                    "Keeping focus must not re-enable activation during the mutation.");
            }
            finally { completion.TrySetResult(succeeds); }
            await Bounded(favorite, "favorite completion");
            Assert.AreEqual(before.InitialFocusId, Snapshot(widget, 3).InitialFocusId);
            Assert.IsFalse(widget.RenderState.Value.OrganizationBusy);
            await Background(widget);
        }
    }

    [TestMethod, Timeout(30_000)]
    public async Task BrowseCountUsesQueryTotalAcrossPages()
    {
        var host = new FakeHost(LauncherWidget.PageSize + 4);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "browse count initial");
        string CountText() => PageNodes(widget, Snapshot(widget, 100).Root).Single(node => node.Id == "playnite-library.status").Text!;
        Assert.AreEqual($"{LauncherWidget.PageSize + 4} games", CountText());
        await widget.OnActionAsync(new("playnite-library.browse.cursor.after",
            PlayniteLibraryPresentation.ScrollId));
        await Bounded(widget.WhenLibraryIdleAsync(), "browse count final page");
        Assert.AreEqual($"{LauncherWidget.PageSize + 4} games", CountText());
        await Background(widget);
    }




    [TestMethod]
    public void CategoryPolicyBoundsResetOnlyCategoriesAndCasReplayExactDelta()
    {
        var a = new PlayniteLibraryDisplayItem("saved-a", "A", "Steam");
        var b = new PlayniteLibraryDisplayItem("saved-b", "B", "Windows");
        var favorite = new[] { a.SavedId };
        var state = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [a, b])
        {
            FavoriteSavedIds = favorite,
            Categories = Enumerable.Range(0, PlayniteLibraryPrivateState.MaximumCategories + 1)
                .Select(_ => new PlayniteLibraryCategory(
                    PlayniteLibraryCategoryPolicy.NewId(), "Category " + Guid.NewGuid().ToString("N")[..8],
                    Array.Empty<string>()))
                .ToArray(),
        };
        var normalized = PlayniteLibraryOrganizationPolicy.Normalize(state);
        Assert.AreEqual(0, normalized.Categories.Count);
        CollectionAssert.AreEqual(favorite, normalized.FavoriteSavedIds.ToArray());
        Assert.AreEqual(2, normalized.Items.Count);

        var valid = PlayniteLibraryOrganizationPolicy.Normalize(state with
        {
            Categories = [new(PlayniteLibraryCategoryPolicy.NewId(), "Arcade", [a.SavedId])],
        });
        var json = JsonSerializer.Serialize(valid);
        Assert.IsTrue(json.Length < 64 * 1024,
            "Bounded category state exceeded the private-state limit.");

        var baseline = PlayniteLibraryPrivateState.Empty with
        {
            Items = [a, b],
            FavoriteSavedIds = [a.SavedId],
            Categories = [new(PlayniteLibraryCategoryPolicy.NewId(), "Arcade", [a.SavedId])],
        };
        var concurrent = baseline with
        {
            FavoriteSavedIds = [a.SavedId, b.SavedId],
        };
        PlayniteLibraryPrivateState? written = null;
        var writes = 0;
        var result = PlayniteLibraryStateStore.SaveAsync(
            candidate => PlayniteLibraryCategoryPolicy.SetMembership(
                candidate, candidate.Categories[0].Id, b, included: true),
            (candidate, _, _) =>
            {
                writes++;
                if (writes == 1)
                    return ValueTask.FromException<WidgetPrivateStateMutation>(
                        new WidgetCapabilityException("state_conflict", "conflict"));
                written = candidate;
                return ValueTask.FromResult(new WidgetPrivateStateMutation(3));
            },
            _ => ValueTask.FromResult(new WidgetPrivateStateValue<PlayniteLibraryPrivateState>(
                true, concurrent, 2)),
            baseline, 1, default).GetAwaiter().GetResult();
        Assert.IsTrue(result.Saved);
        CollectionAssert.AreEqual(new[] { a.SavedId, b.SavedId },
            written!.FavoriteSavedIds.ToArray());
        CollectionAssert.AreEqual(new[] { a.SavedId, b.SavedId },
            written.Categories[0].SavedIds.ToArray());
    }

    [TestMethod, Timeout(30_000)]
    public async Task MissingCategoryMemberDoesNotRecreateGameFromCachedDisplay()
    {
        var display = new PlayniteLibraryDisplayItem(
            "saved-00001", "Temporarily missing", "Steam");
        var category = new PlayniteLibraryCategory(
            PlayniteLibraryCategoryPolicy.NewId(), "Offline", [display.SavedId]);
        var stored = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [display])
        {
            Categories = [category],
        };
        var host = new FakeHost(0, new WidgetTestPrivateState(
            JsonSerializer.Serialize(stored), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        await widget.OnActionAsync(new("playnite-library.categories.open",
            "playnite-library.categories.open"));
        await widget.OnActionAsync(new("playnite-library.category.open." + category.Id,
            "playnite-library.category.open-button." + category.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "missing category member load");
        var snapshot = Snapshot(widget, 20);
        Assert.IsFalse(PageNodes(widget, snapshot.Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen),
            "A cached display record must not recreate a game absent from the current category query.");
        CollectionAssert.Contains(host.Authority.Categories.Single().SavedIds.ToArray(), display.SavedId,
            "An empty current query must not erase provider-owned category membership.");
        var staleTileId = PlayniteLibraryIdentity.FocusId("grid", PlayniteLibraryIdentity.Key(display.SavedId));
        await widget.OnActionAsync(new(PlayniteLibraryActions.Launch, staleTileId));
        Assert.AreEqual(0, host.ResolveRequests.Count);
        Assert.AreEqual(0, host.Launches.Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task UnavailableAndStaleResolvedRowsNeverAuthorizeLaunch()
    {
        foreach (var state in new[]
                 {
                     WidgetAppLibraryAvailabilityState.Unavailable,
                     WidgetAppLibraryAvailabilityState.StaleSource,
                 })
        {
            var host = new FakeHost(1);
            host.ResolveHandler = request => request.SavedIds.Select(_ =>
            {
                var current = host.ItemFactory(0);
                return current with
                {
                    Presentation = current.Presentation with
                    {
                        Availability = new(state, false,
                            state == WidgetAppLibraryAvailabilityState.Unavailable
                                ? "unavailable" : "stale"),
                        Capabilities = new([]),
                    },
                };
            }).ToArray();
            var widget = Create(host);
            await Interactive(widget);
            await Ready(widget, host);
            var tile = PageNodes(widget, Snapshot(widget, 1).Root).Single(node =>
                node.ActionId == PlayniteLibraryActions.DetailsOpen);

            await widget.OnActionAsync(new("playnite-library.launch", tile.Id));

            Assert.AreEqual(0, host.Launches.Count);
            await Background(widget);
        }
    }

    [TestMethod, Timeout(30_000)]
    public async Task EpicGameProjectsExactSourceAndLaunchIdentity()
    {
        var host = new FakeHost(1)
        {
            ItemFactory = _ => InstalledItem(
                "app-epic", "saved-epic", "Epic Game",
                WidgetAppLibraryKind.Game,
                "source-epic-installed", "Epic"),
        };
        host.ResolveHandler = _ => [host.ItemFactory(0)];
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        var item = CurrentItems(widget).Single();
        Assert.AreEqual("Epic", item.Presentation.Source.DisplayName);
        var tile = PageNodes(widget, Snapshot(widget, 2).Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen);
        StringAssert.Contains(tile.AccessibilityLabel!, "Epic");
        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));
        Assert.AreEqual("app-epic", host.Launches.Single());
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task GogGameProjectsExactSourceWithoutLaunchAuthority()
    {
        var host = new FakeHost(1)
        {
            ItemFactory = _ => InstalledItem(
                "app-gog", "saved-gog", "GOG Game",
                WidgetAppLibraryKind.Game,
                "source-gog-installed", "GOG") with
            {
                Presentation = InstalledItem(
                    "app-gog", "saved-gog", "GOG Game",
                    WidgetAppLibraryKind.Game,
                    "source-gog-installed", "GOG").Presentation with
                {
                    Availability = new(
                        WidgetAppLibraryAvailabilityState.Installed,
                        false, "play_unavailable"),
                    Capabilities = new([]),
                },
            },
        };
        host.ResolveHandler = _ => [host.ItemFactory(0)];
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        var item = CurrentItems(widget).Single();
        Assert.AreEqual("GOG", item.Presentation.Source.DisplayName);
        var tile = PageNodes(widget, Snapshot(widget, 3).Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen);
        StringAssert.Contains(tile.AccessibilityLabel!, "GOG");
        StringAssert.Contains(tile.AccessibilityLabel!, "Play unavailable");
        Assert.IsTrue(tile.IsDisabled);
        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));
        Assert.AreEqual(0, host.Launches.Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task WindowsPackageGameProjectsExactSourceAndLaunchIdentity()
    {
        var host = new FakeHost(1)
        {
            ItemFactory = _ => InstalledItem(
                "app-xbox", "saved-xbox", "Package Game",
                WidgetAppLibraryKind.Game,
                "source-microsoft-games-installed", "Xbox / Microsoft Store"),
        };
        host.ResolveHandler = _ => [host.ItemFactory(0)];
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        var item = CurrentItems(widget).Single();
        Assert.AreEqual("Xbox / Microsoft Store",
            item.Presentation.Source.DisplayName);
        var tile = PageNodes(widget, Snapshot(widget, 3).Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen);
        StringAssert.Contains(tile.AccessibilityLabel!, "Xbox / Microsoft Store");
        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));
        Assert.AreEqual("app-xbox", host.Launches.Single());
        await Background(widget);
    }


    [TestMethod, Timeout(30_000)]
    public async Task EveryTopControlKeepsPendingAndCommittedSnapshotsValid()
    {
        var displays = Enumerable.Range(0, 32)
            .Select(index => new PlayniteLibraryDisplayItem(
                $"saved-{index:D5}", $"Game {index:D5}",
                index % 2 == 0 ? "Steam" : "Windows"))
            .ToArray();
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, displays)
        {
            FavoriteSavedIds = [displays[1].SavedId],
            RecentSavedIds = [displays[2].SavedId],
            ExcludedSavedIds = [displays[0].SavedId],
        };
        var host = new FakeHost(32, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1))
        {
            ItemFactory = index => WithPresentation(Item(index),
                source: index % 2 == 0 ? "Steam" : "Windows"),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        await Bounded(widget.WhenWarmStateIdleAsync(), "top-control warm state");
        long sequence = 700;

        foreach (var (actionId, optionId) in new[]
                 {
                     ("playnite-library.filter.favorites", (string?)null),
                     ("playnite-library.filter.sort",
                         PlayniteLibraryActions.SortDisplayNameDescending),
                     ("playnite-library.query.clear", (string?)null),
                     ("playnite-library.filter.recent", (string?)null),
                 })
        {
            var started = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<WidgetAppLibraryPage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var before = host.Queries.Count;
            host.QueryHandler = (request, token) =>
            {
                started.TrySetResult();
                return new(release.Task.WaitAsync(token));
            };

            Task terminal;
            if (optionId is not null)
            {
                var select = PageNodes(widget, Snapshot(widget, sequence++).Root).Single(node => node.Id == actionId);
                Assert.IsTrue(select.SelectOptions.Any(option => option.ActionId == optionId),
                    "The test must select an option published by the current Select control.");
                terminal = widget.OnActionAsync(new(optionId, select.Id)).AsTask();
            }
            else
            {
                terminal = widget.OnActionAsync(new(actionId, actionId)).AsTask();
            }
            await Bounded(started.Task, actionId + " admission");
            Assert.AreEqual(before + 1, host.Queries.Count,
                actionId + " must admit one replacement query.");
            AssertValidCollectionAnchor(Snapshot(widget, sequence++));

            release.TrySetResult(new(
                [host.ItemFactory(0), host.ItemFactory(1), host.ItemFactory(2)], null, null, actionId));
            await Bounded(terminal, actionId + " terminal");
            await Bounded(widget.WhenLibraryIdleAsync(), actionId + " drain");

            AssertValidCollectionAnchor(Snapshot(widget, sequence++));
        }

        host.QueryHandler = null;
        await AssertRoute("playnite-library.categories.open", PlayniteLibraryRoute.Categories);
        await AssertRoute("playnite-library.hidden.open", PlayniteLibraryRoute.Hidden);
        var unpublished = new[]
        {
            "playnite-library.add.open", "playnite-library.add.back",
            "playnite-library.running.open", "playnite-library.running.back",
        };
        var beforeRoute = widget.RenderState.Value.Collection;
        foreach (var actionId in unpublished)
            await widget.OnActionAsync(new(actionId, actionId));
        Assert.AreEqual(beforeRoute, widget.RenderState.Value.Collection,
            "Unpublished retired routes changed the widget model.");
        var current = Snapshot(widget, sequence++);
        foreach (var actionId in unpublished)
            Assert.IsFalse(PageNodes(widget, current.Root).Any(node => node.ActionId == actionId),
                $"Retired action '{actionId}' was still published.");
        await Background(widget);

        async Task AssertRoute(string actionId, PlayniteLibraryRoute expected)
        {
            var beforeQueries = host.Queries.Count;
            var homeGeneration = widget.HomeCollection.WindowGeneration;
            var beforeResolves = host.ResolveRequests.Count;
            await widget.OnActionAsync(new(actionId, actionId));
            await Bounded(widget.WhenLibraryIdleAsync(), actionId + " route load");
            if (expected == PlayniteLibraryRoute.Hidden)
                await Bounded(widget.WhenHiddenRowsIdleAsync(), actionId + " hidden rows");
            var route = Snapshot(widget, sequence++);
            var expectedTitle = expected switch
            {
                PlayniteLibraryRoute.Categories => "Categories",
                _ => "Hidden games",
            };
            var titleId = expected == PlayniteLibraryRoute.Categories
                ? "playnite-library.categories.title" : "playnite-library.hidden.title";
            Assert.AreEqual(expectedTitle, PageNodes(widget, route.Root).Single(node => node.Id == titleId).Text);
            Assert.AreEqual(homeGeneration, widget.HomeCollection.WindowGeneration,
                "Secondary navigation must not replace the Home cursor.");
            Assert.AreEqual(beforeQueries, host.Queries.Count,
                "Neither secondary route must fetch a new cursor page.");
            Assert.AreEqual(beforeResolves + (expected == PlayniteLibraryRoute.Hidden ? 1 : 0), host.ResolveRequests.Count,
                "Hidden resolves the exact saved identities; Categories uses the current provider catalog.");
            if (expected == PlayniteLibraryRoute.Categories)
            {
                Assert.AreEqual(beforeQueries, host.Queries.Count);
                Assert.AreEqual(
                    "Browse your Playnite categories or create a new one.",
                    PageNodes(widget, route.Root).Single(node =>
                        node.Id == "playnite-library.categories.help").Text);
                Assert.AreEqual(ViewNodeKind.TextEntry, PageNodes(widget, route.Root).Single(node =>
                    node.Id == "playnite-library.category.create").Kind);
            }

            var backId = expected switch
            {
                PlayniteLibraryRoute.Categories => "playnite-library.categories.back",
                _ => "playnite-library.hidden.back",
            };
            var queriesBeforeBack = host.Queries.Count;
            await widget.OnActionAsync(new(backId, backId));
            await Bounded(widget.WhenLibraryIdleAsync(), backId + " route load");
            Assert.AreEqual(queriesBeforeBack, host.Queries.Count,
                "Returning to the parent Library preserves its loaded query.");
            AssertValidCollectionAnchor(Snapshot(widget, sequence++));
        }
    }

    [TestMethod, Timeout(30_000)]
    public async Task SecondaryRouteBackRestoresAnAnchoredHomePosterFocus()
    {
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion,
            [new("saved-00000", "Game 00000", "Steam")])
        {
            ExcludedSavedIds = ["saved-00000"],
            Categories = [new("category.focus", "Focus", ["saved-00000"])],
        };
        var host = new FakeHost(2, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        await Bounded(widget.WhenWarmStateIdleAsync(), "secondary focus warm state");

        foreach (var (open, back) in new[]
                 {
                     ("playnite-library.categories.open", "playnite-library.categories.back"),
                     ("playnite-library.hidden.open", "playnite-library.hidden.back"),
                 })
        {
            await widget.OnActionAsync(new(open, open));
            await Bounded(widget.WhenLibraryIdleAsync(), open + " route load");
            await widget.OnActionAsync(new(back, back));
            await Bounded(widget.WhenLibraryIdleAsync(), back + " route return");
            var home = Snapshot(widget, host.Queries.Count + 10_000);
            Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, home.InitialFocusId,
                back + " must enter the native rail's remembered item.");
            Assert.IsNotNull(widget.RenderState.Value.IndexedHome.Publication);
        }
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task HiddenBackThenDelayedAuthorityRefreshSelectsACurrentHomePoster()
    {
        var displays = Enumerable.Range(0, 3).Select(index =>
            new PlayniteLibraryDisplayItem(
                $"saved-{index:D5}", $"Game {index:D5}", "Steam")).ToArray();
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, displays)
        {
            ExcludedSavedIds = [displays[0].SavedId],
        };
        var host = new FakeHost(3, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        var home = Snapshot(widget, 70_001);
        var returningPoster = PageNodes(widget, home.Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen &&
            (node.AccessibilityLabel ?? string.Empty).StartsWith(
                displays[1].DisplayName, StringComparison.Ordinal));
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.HiddenOpen, returningPoster.Id));
        await Bounded(widget.WhenHiddenRowsIdleAsync(), "Hidden route load");
        var hidden = Snapshot(widget, 70_002);
        var hiddenPoster = PageNodes(widget, hidden.Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.Restore);
        var returnInvalidation = NextInvalidation(widget);
        Assert.IsTrue(await Route(
            widget, hidden, ControllerButton.B, hiddenPoster.Id));
        await Bounded(returnInvalidation, "Hidden controller Back invalidation");
        var returned = Snapshot(widget, 70_003);
        Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, returned.InitialFocusId);

        host.SetHidden(displays[1].SavedId, hidden: true);
        var refreshInvalidation = NextInvalidation(widget);
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.Refresh, PlayniteLibraryActions.Refresh));
        await Bounded(refreshInvalidation, "post-Back refresh invalidation");
        await Bounded(widget.WhenLibraryIdleAsync(),
            "post-Back authority refresh completion");
        var refreshed = Snapshot(widget, 70_004);
        var errors = ViewSnapshotValidator.Validate(refreshed);
        Assert.AreEqual(0, errors.Count, string.Join(Environment.NewLine,
            errors.Select(error => $"{error.Path}: {error.Code}: {error.Message}")));
        Assert.AreNotEqual(returningPoster.Id, refreshed.InitialFocusId,
            "An asynchronously retired return target must not survive as Home focus.");
        Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, refreshed.InitialFocusId);
        Assert.IsTrue(PageNodes(widget, refreshed.Root).Any(node => node.ActionId == PlayniteLibraryActions.DetailsOpen &&
            node.IsFocusable && node.IsDisabled is not true), "The native rail must have a current enabled poster.");

        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task HomeLibraryNavigationOpensBrowseAndReactivationRetainsLastGoodPosters()
    {
        var displays = Enumerable.Range(0, 3).Select(index =>
            new PlayniteLibraryDisplayItem(
                $"saved-{index:D5}", $"Game {index:D5}", "Steam")).ToArray();
        var category = new PlayniteLibraryCategory(
            PlayniteLibraryCategoryPolicy.NewId(), "Lifecycle", [displays[0].SavedId]);
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, displays)
        {
            FavoriteSavedIds = [displays[0].SavedId],
            ExcludedSavedIds = [displays[2].SavedId],
            Categories = [category],
        };
        var host = new FakeHost(3, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        const string reconstructedBackground =
            "library.background.reconstructed-home";
        host.ItemFactory = index => WithPresentation(
            Item(index), artworkHandle: reconstructedBackground);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        var home = Snapshot(widget, 40_001);
        AssertFullCinematicEnvelope(home, "Initial Home");
        var homeNodes = PageNodes(widget, home.Root).ToArray();
        var expectedPosterCount = homeNodes.Count(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen);
        var expectedAnchor = widget.RenderState.Value.IndexedHome.Publication!.QueryOwner;
        var expectedHomeQuery = widget.RenderState.Value.Collection;
        var expectedHomeItems = HomeItems(widget)
            .Select(item => item.Value.SavedId).ToArray();
        var libraryNavigation = PageNodes(widget, home.Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.BrowseOpen && node.Id != "playnite-library.home.view-library");
        Assert.IsTrue(libraryNavigation.IsFocusable);
        var libraryAction = libraryNavigation.ActionId;
        Assert.IsNotNull(libraryAction);
        Assert.AreEqual("playnite-library.browse.open", libraryAction);
        await widget.OnActionAsync(new(libraryAction, libraryNavigation.Id));
        var browse = Snapshot(widget, 40_002);
        Assert.IsTrue(PageNodes(widget, browse.Root).Any(node =>
            node.Id == PlayniteLibraryPresentation.ScrollId),
            "The Home library-navigation primary action must enter Browse.");
        await widget.OnActionAsync(new WidgetActionEvent(
            "playnite-library.search.commit", "playnite-library.search")
            { CommittedText = "No matching installed game" });
        await Bounded(widget.WhenLibraryIdleAsync(), "empty Browse query");
        Assert.AreEqual(0, CurrentItems(widget).Count,
            "The fixture must prove Home restoration from an empty Browse result.");
        Assert.AreEqual(expectedHomeQuery, widget.RenderState.Value.Collection,
            "Browse query state changed Home's independent selection/query owner.");
        Assert.AreEqual("No matching installed game",
            widget.RenderState.Value.BrowseCollection.Query.SearchText);
        CollectionAssert.AreEqual(expectedHomeItems,
            HomeItems(widget).Select(item => item.Value.SavedId).ToArray(),
            "Browse replacement changed Home's independent cursor window.");
        Assert.AreEqual(expectedAnchor, widget.RenderState.Value.IndexedHome.Publication!.QueryOwner,
            "Browse replacement changed Home's independent selection anchor.");
        Assert.AreEqual(PlayniteLibraryQueryScope.Library, host.QueryContexts[^1].Scope,
            "The Browse route must use its independent ordinary library query context.");

        var queriesBeforeBack = host.Queries.Count;
        var browseSnapshot = Snapshot(widget, 40_005);
        var returnInvalidation = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, browseSnapshot.InitialFocusId!));
        await Bounded(returnInvalidation, "Browse return invalidation");
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse return drain");
        Assert.AreEqual(queriesBeforeBack + 1, host.Queries.Count,
            "Browse Back must refresh Home exactly once.");
        Assert.AreEqual(WidgetPagedResourceStatus.Ready, widget.HomeCollection.Status);
        var returnedHome = Snapshot(widget, 40_006);
        AssertFullCinematicEnvelope(returnedHome, "Browse return");
        void AssertRetainedHome(ViewSnapshot snapshot, string phase)
        {
            var nodes = PageNodes(widget, snapshot.Root).ToArray();
            var posters = nodes.Where(node =>
                node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();
            Assert.AreEqual(expectedPosterCount, posters.Length,
                phase + " must retain every current Home poster.");
            Assert.IsTrue(posters.All(node => node.IsDisabled != true),
                phase + " must not dim a provider-authorized game.");
            foreach (var poster in posters)
            {
                CollectionAssert.AreEqual(new[]
                {
                    "playnite-library.launch",
                    "playnite-library.favorite",
                    "playnite-library.hide",
                    "playnite-library.category." + category.Id,
                }, poster.ContextActions.Select(action => action.ActionId).ToArray(),
                    phase + " must retain the exact game Menu declarations.");
                Assert.IsFalse((poster.AccessibilityLabel ?? string.Empty).Contains(
                    "Ready", StringComparison.Ordinal));
                Assert.IsFalse((poster.AccessibilityLabel ?? string.Empty).Contains(
                    "Paused", StringComparison.Ordinal));
            }
            var rail = nodes.Single(node =>
                node.Id == PlayniteLibraryPresentation.HomeRailId);
            Assert.AreEqual(ViewNodeKind.IndexedCollection, rail.Kind,
                phase + " retains the native collection owner.");
            if (snapshot.FocusGroupEntryRequest is not null)
                Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, snapshot.InitialFocusId,
                    phase + " enters the game content rather than a header button.");
            var returnTarget = nodes.Single(node => node.Id == snapshot.InitialFocusId);
            Assert.IsTrue(returnTarget.IsFocusable,
                phase + " return target must remain focusable in the current Home scope.");
            Assert.IsTrue(returnTarget.IsDisabled != true,
                phase + " return target must remain enabled in the current Home scope.");
            var favoritePoster = posters.Single(node =>
                (node.AccessibilityLabel ?? string.Empty).StartsWith(
                    displays[0].DisplayName, StringComparison.Ordinal));
            CollectionAssert.Contains(favoritePoster.ContextActions.Select(action =>
                    action.Label).ToArray(), "Remove favorite",
                phase + " must preserve current favorite presentation metadata.");
            CollectionAssert.Contains(favoritePoster.ContextActions.Select(action =>
                    action.Label).ToArray(), "Remove from Lifecycle",
                phase + " must preserve current category presentation metadata.");
            Assert.IsFalse(posters.Any(node =>
                    (node.AccessibilityLabel ?? string.Empty).StartsWith(
                        displays[2].DisplayName, StringComparison.Ordinal)),
                phase + " must preserve current hidden presentation metadata.");
            var menu = nodes.Single(node => node.Id == "playnite-library.library.menu");
            Assert.IsFalse(nodes.Single(node => node.ActionId == PlayniteLibraryActions.BrowseOpen && node.Id != "playnite-library.home.view-library").IsDisabled == true);
            Assert.IsFalse(menu.ContextActions.Single(action =>
                action.ActionId == "playnite-library.hidden.open").IsDisabled);
        }

        AssertRetainedHome(returnedHome, "Browse return");
        Assert.AreEqual(expectedPosterCount, HomeItems(widget).Count,
            "Browse return must preserve the independent Home cursor window.");
        Assert.AreEqual(expectedAnchor, widget.RenderState.Value.IndexedHome.Publication!.QueryOwner,
            "Browse return must preserve the independent Home anchor.");
        Assert.AreEqual(0, BrowseItems(widget).Count,
            "Returning Home must not repopulate Browse's empty query window.");
        Assert.AreEqual("No matching installed game",
            widget.RenderState.Value.BrowseCollection.Query.SearchText,
            "Returning Home rewrote Browse's independent query state.");
        await Background(widget);

        static void AssertFullCinematicEnvelope(ViewSnapshot snapshot, string phase)
        {
            Assert.AreEqual(WidgetSurfaceAxisMode.FillAvailable,
                snapshot.Surface?.WidthMode, phase);
            Assert.AreEqual(WidgetSurfaceAxisMode.FillAvailable,
                snapshot.Surface?.HeightMode, phase);
            var page = Nodes(snapshot.Root).Single(node => node.Id == "playnite-library.root");
            CollectionAssert.Contains(page.StyleClasses.ToArray(), "playnite-library-home-surface", phase);
            Assert.AreEqual(1, page.Children.Count, phase);
            var background = snapshot.Root.Children.Single();
            Assert.AreEqual(ViewNodeKind.BackgroundSurface, background.Kind, phase);
            Assert.AreEqual("playnite-library.cinematic", background.Id, phase);
            CollectionAssert.Contains(background.StyleClasses.ToArray(),
                "playnite-library-home-background", phase);
            Assert.AreEqual(1, background.Children.Count, phase);
            Assert.AreSame(page, background.Children[0], phase);
            var stage = page.Children[0];
            Assert.AreEqual("playnite-library.home.stage", stage.Id, phase);
            CollectionAssert.Contains(stage.StyleClasses.ToArray(),
                "playnite-library-home-stage", phase);
            CollectionAssert.Contains(stage.StyleClasses.ToArray(),
                "playnite-library-surface-stage", phase);
            CollectionAssert.DoesNotContain(stage.StyleClasses.ToArray(),
                "playnite-library-home-foreground", phase);
            Assert.AreEqual(1, stage.Children.Count, phase);
            Assert.AreEqual("playnite-library.home.foreground",
                stage.Children[0].Id, phase);
            var foreground = Nodes(background).Single(node =>
                node.Id == "playnite-library.home.foreground");
            CollectionAssert.Contains(foreground.StyleClasses.ToArray(),
                "playnite-library-home-foreground", phase);
        }
    }

    [TestMethod, Timeout(30_000)]
    public async Task PagedHomeWindowAnchorAndFixedRowsSurviveBrowseWorkAndBack()
    {
        var manual = new PlayniteLibraryDisplayItem(
            "saved-00999", "Manual utility", "Windows");
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [manual])
        {
            ManualSavedIds = [manual.SavedId],
        };
        var host = new FakeHost(130, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        host.ResolveHandler = request => request.SavedIds.Select(savedId =>
        {
            var index = int.Parse(savedId.AsSpan(savedId.LastIndexOf('-') + 1),
                System.Globalization.CultureInfo.InvariantCulture);
            return WithPresentation(host.ItemFactory(index),
                kind: WidgetAppLibraryKind.Application);
        }).ToArray();
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        await widget.OnActionAsync(new(
            "playnite-library.library.cursor.after",
            PlayniteLibraryPresentation.HomeRailId));
        await Bounded(widget.WhenLibraryIdleAsync(), "paged Home window");
        Assert.IsGreaterThan(LauncherWidget.PageSize, HomeItems(widget).Count,
            "The fixture must retain items admitted beyond Home's first provider page.");
        Assert.IsGreaterThanOrEqualTo(LauncherWidget.PageSize, host.MaximumObservedIndex,
            "The fixture did not request the adjacent Home provider page.");
        Assert.IsNull(widget.HomeCollection.RequestedFocusId,
            "Automatic Home prefetch must not request a focus move.");
        var homeItems = HomeItems(widget).Select(item => item.Value.SavedId).ToArray();
        var homeAnchor = widget.RenderState.Value.IndexedHome.Publication!.QueryOwner;
        var homeFixedRows = widget.RenderState.Value.FixedRows.All
            .Select(item => item.Value.SavedId).ToArray();
        Assert.IsGreaterThan(0, homeFixedRows.Length,
            "The fixture must retain a Home-owned fixed row while Browse changes.");
        var fixedRowsRevision = widget.RenderState.Value.FixedRowsRevision;
        var homeFocusPreference = widget.RenderState.Value.PreferLibraryContentFocus;
        var homeQuery = widget.RenderState.Value.Collection;

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "initial Browse window");
        var browseScrollId = PlayniteLibraryPresentation.ScrollId;
        await widget.OnActionAsync(new(
            "playnite-library.browse.cursor.after", browseScrollId));
        await Bounded(widget.WhenLibraryIdleAsync(), "paged Browse window");
        await widget.OnActionAsync(new WidgetActionEvent(
            PlayniteLibraryActions.SearchCommit, "playnite-library.search")
        {
            CommittedText = "Game 00100",
        });
        await Bounded(widget.WhenLibraryIdleAsync(), "filtered Browse window");

        CollectionAssert.AreEqual(homeItems,
            HomeItems(widget).Select(item => item.Value.SavedId).ToArray(),
            "Browse paging or filtering replaced the independent Home window.");
        Assert.AreEqual(homeAnchor, widget.RenderState.Value.IndexedHome.Publication!.QueryOwner,
            "Browse paging or filtering changed the independent Home anchor.");
        CollectionAssert.AreEqual(homeFixedRows,
            widget.RenderState.Value.FixedRows.All.Select(item => item.Value.SavedId).ToArray(),
            "Browse work cleared Home-owned fixed rows.");
        Assert.AreEqual(fixedRowsRevision, widget.RenderState.Value.FixedRowsRevision);
        Assert.AreEqual(homeFocusPreference,
            widget.RenderState.Value.PreferLibraryContentFocus);

        var homeQueriesBeforeBack = host.QueryContexts.Count(context =>
            context.Scope == PlayniteLibraryQueryScope.Home);
        var allQueriesBeforeBack = host.Queries.Count;
        var browse = Snapshot(widget, 40_007);
        var backInvalidation = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, browse.InitialFocusId!));
        await Bounded(backInvalidation, "paged Browse return invalidation");
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse Back Home refresh");

        Assert.AreEqual(homeQueriesBeforeBack + 1, host.QueryContexts.Count(context =>
            context.Scope == PlayniteLibraryQueryScope.Home));
        Assert.AreEqual(allQueriesBeforeBack + 1, host.Queries.Count,
            "Browse Back must refresh Home exactly once.");
        CollectionAssert.AreEqual(homeItems,
            HomeItems(widget).Select(item => item.Value.SavedId).ToArray());
        Assert.AreEqual(homeAnchor, widget.RenderState.Value.IndexedHome.Publication!.QueryOwner);
        CollectionAssert.AreEqual(homeFixedRows,
            widget.RenderState.Value.FixedRows.All.Select(item => item.Value.SavedId).ToArray());
        Assert.IsGreaterThan(fixedRowsRevision, widget.RenderState.Value.FixedRowsRevision);
        Assert.AreEqual(homeFocusPreference,
            widget.RenderState.Value.PreferLibraryContentFocus);
        Assert.AreEqual(homeQuery, widget.RenderState.Value.Collection);
        Assert.AreEqual("Game 00100",
            widget.RenderState.Value.BrowseCollection.Query.SearchText,
            "Returning Home rewrote Browse's independent query state.");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task CategoryBrowseIndexedQuerySurvivesHomeRoundTrip()
    {
        var displays = Enumerable.Range(0, 200)
            .Select(index => new PlayniteLibraryDisplayItem(
                $"saved-{index:D5}", $"Game {index:D5}", "Steam"))
            .ToArray();
        var category = new PlayniteLibraryCategory(
            PlayniteLibraryCategoryPolicy.NewId(), "Complete catalog",
            displays.Select(display => display.SavedId).ToArray());
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, displays)
        {
            Categories = [category],
        };
        var host = new FakeHost(200, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var homeItems = HomeItems(widget).Select(item => item.Value.SavedId).ToArray();
        var homeAnchor = widget.RenderState.Value.IndexedHome.Publication!.QueryOwner;
        var homeQuery = widget.RenderState.Value.Collection;
        var homeQueries = host.QueryContexts.Count(context =>
            context.Scope == PlayniteLibraryQueryScope.Home);

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "initial category Browse");
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryOpen(category.Id),
            PlayniteLibraryActions.CategoryFilter));
        await Bounded(widget.WhenLibraryIdleAsync(), "category Browse query");

        Assert.AreEqual(category.Id, widget.RenderState.Value.ActiveCategoryId);
        Assert.AreEqual(PlayniteLibraryQueryScope.Category, host.QueryContexts[^1].Scope);
        Assert.AreEqual(category.Name, host.QueryContexts[^1].CategoryName);
        var browseItems = BrowseItems(widget)
            .Select(item => item.Value.SavedId).ToArray();
        var browseAnchor = widget.BrowseCollection.Anchor;
        var browseOwner = widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner;
        var queriesBeforeBack = host.Queries.Count;
        var browse = Snapshot(widget, 40_008);
        var backInvalidation = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, browse.InitialFocusId!));
        await Bounded(backInvalidation, "category Browse Home return");
        await Bounded(widget.WhenLibraryIdleAsync(), "category Browse Home idle");

        Assert.AreEqual(queriesBeforeBack + 1, host.Queries.Count,
            "Category Browse Back must refresh Home exactly once.");
        Assert.AreEqual(category.Id, widget.RenderState.Value.ActiveCategoryId,
            "Home return detached the retained Browse cursor from its category query.");
        CollectionAssert.AreEqual(homeItems,
            HomeItems(widget).Select(item => item.Value.SavedId).ToArray());
        Assert.AreEqual(homeAnchor, widget.RenderState.Value.IndexedHome.Publication!.QueryOwner);
        Assert.AreEqual(homeQuery, widget.RenderState.Value.Collection);
        Assert.AreEqual(homeQueries + 1, host.QueryContexts.Count(context =>
            context.Scope == PlayniteLibraryQueryScope.Home));

        var queriesBeforeReopen = host.Queries.Count;
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "reopened category Browse");
        Assert.AreEqual(queriesBeforeReopen, host.Queries.Count,
            "Reopening an already loaded category Browse window replaced its cursor.");
        Assert.AreEqual(category.Id, widget.RenderState.Value.ActiveCategoryId);
        CollectionAssert.AreEqual(browseItems,
            BrowseItems(widget).Select(item => item.Value.SavedId).ToArray());
        Assert.AreEqual(browseAnchor, widget.BrowseCollection.Anchor);

        var browseScrollId = PlayniteLibraryPresentation.ScrollId;
        await widget.OnActionAsync(new(
            "playnite-library.next", browseScrollId));
        await Bounded(widget.WhenLibraryIdleAsync(), "reopened category next page");
        Assert.AreSame(browseOwner, widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner,
            "Reopened category retains the same random-access logical query.");
        Assert.IsNull(host.Queries[^1].Cursor, "Indexed demand never fabricates a provider cursor.");
        Assert.AreEqual(PlayniteLibraryQueryScope.Category, widget.RenderState.Value.IndexedBrowse.Publication!.Query.Source.Context.Scope);
        Assert.AreEqual(category.Name, widget.RenderState.Value.IndexedBrowse.Publication!.Query.Source.Context.CategoryName);
        CollectionAssert.AreEqual(homeItems,
            HomeItems(widget).Select(item => item.Value.SavedId).ToArray());
        Assert.AreEqual(homeAnchor, widget.RenderState.Value.IndexedHome.Publication!.QueryOwner);
        Assert.AreEqual(homeQuery, widget.RenderState.Value.Collection);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task FavoriteMutationRefreshesOnlyLoadedFavoriteQueryOwners()
    {
        var displays = Enumerable.Range(0, 3)
            .Select(index => new PlayniteLibraryDisplayItem(
                $"saved-{index:D5}", $"Game {index:D5}", "Steam"))
            .ToArray();
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, displays)
        {
            FavoriteSavedIds = [displays[0].SavedId],
        };
        var host = new FakeHost(3, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var homeItems = HomeItems(widget).Select(item => item.Value.SavedId).ToArray();

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.FavoritesFilter, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "loaded Browse Favorites");
        CollectionAssert.AreEqual(new[] { displays[0].SavedId },
            BrowseItems(widget).Select(item => item.Value.SavedId).ToArray());
        var favoriteBrowse = Snapshot(widget, 40_009);
        var backInvalidation = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, favoriteBrowse.InitialFocusId!));
        await Bounded(backInvalidation, "Favorites Browse Home return");
        await Bounded(widget.WhenLibraryIdleAsync(), "Favorites Browse Home idle");
        var homeRevision = widget.HomeCollection.Revision;

        var home = Snapshot(widget, 40_010);
        var first = PageNodes(widget, home.Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen &&
            (node.AccessibilityLabel ?? string.Empty).StartsWith(
                displays[0].DisplayName, StringComparison.Ordinal));
        var queriesBeforeRemove = host.Queries.Count;
        await widget.OnActionAsync(new(PlayniteLibraryActions.Favorite, first.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "remove retained Browse favorite");
        Assert.AreEqual(queriesBeforeRemove + 1, host.Queries.Count,
            "The mutation must refresh only the loaded Favorites-filtered Browse owner.");
        Assert.AreEqual(WidgetPagedResourceStatus.Ready, widget.BrowseCollection.Status);
        Assert.IsEmpty(BrowseItems(widget),
            "The retained Browse Favorites window kept an unfavorited item.");
        CollectionAssert.AreEqual(homeItems,
            HomeItems(widget).Select(item => item.Value.SavedId).ToArray());
        Assert.AreEqual(homeRevision, widget.HomeCollection.Revision,
            "Refreshing inactive Browse Favorites replaced unfiltered Home.");

        var second = PageNodes(widget, Snapshot(widget, 40_011).Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen &&
            (node.AccessibilityLabel ?? string.Empty).StartsWith(
                displays[1].DisplayName, StringComparison.Ordinal));
        var queriesBeforeAdd = host.Queries.Count;
        await widget.OnActionAsync(new(PlayniteLibraryActions.Favorite, second.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "add retained Browse favorite");
        Assert.AreEqual(queriesBeforeAdd + 1, host.Queries.Count);
        CollectionAssert.AreEqual(new[] { displays[1].SavedId },
            BrowseItems(widget).Select(item => item.Value.SavedId).ToArray(),
            "The retained Browse Favorites window missed a newly favorited item.");
        Assert.AreEqual(homeRevision, widget.HomeCollection.Revision);

        var queriesBeforeReopen = host.Queries.Count;
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "reopen reconciled Browse Favorites");
        Assert.AreEqual(queriesBeforeReopen, host.Queries.Count,
            "Reopening the reconciled Favorites owner issued another provider request.");
        Assert.IsTrue(widget.RenderState.Value.BrowseCollection.FavoriteFilter);
        var reopened = Snapshot(widget, 40_012);
        Assert.IsFalse(PageNodes(widget, reopened.Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen &&
            (node.AccessibilityLabel ?? string.Empty).StartsWith(
                displays[0].DisplayName, StringComparison.Ordinal)));
        Assert.IsTrue(BrowseNodes(widget).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen &&
            (node.AccessibilityLabel ?? string.Empty).StartsWith(
                displays[1].DisplayName, StringComparison.Ordinal)));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task RetainedRenderedArtworkPinsBeforeSameGameLiveBrowseRevision()
    {
        const string retainedHandle = "artwork.retained.revision";
        const string liveHandle = "artwork.live.revision";
        var host = new FakeHost(1)
        {
            ItemFactory = index => WithPresentation(
                Item(index), artworkHandle: retainedHandle),
        };
        var widget = Create(host, out var application);
        await Interactive(widget);
        await Ready(widget, host);
        _ = Snapshot(widget, 40_101);

        host.ItemFactory = index => WithPresentation(
            Item(index), artworkHandle: liveHandle);
        await widget.OnActionAsync(new("playnite-library.browse.open",
            "playnite-library.library.menu"));
        await widget.OnActionAsync(new WidgetActionEvent(
            "playnite-library.search.commit", "playnite-library.search")
            { CommittedText = "Game" });
        await Bounded(widget.WhenLibraryIdleAsync(), "live Browse revision");
        var browse = Snapshot(widget, 40_102);

        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshRelease = new TaskCompletionSource<WidgetAppLibraryPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.QueryHandler = (_, token) =>
        {
            refreshStarted.TrySetResult();
            return new(refreshRelease.Task.WaitAsync(token));
        };
        var queriesBeforeBack = host.Queries.Count;
        var returnInvalidation = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, browse.InitialFocusId!));
        await Bounded(returnInvalidation, "retained Home pin transition");
        await Bounded(refreshStarted.Task, "Home return refresh started");
        Assert.AreEqual(queriesBeforeBack + 1, host.Queries.Count,
            "Browse Back must refresh Home exactly once while retaining current artwork.");
        _ = Snapshot(widget, 40_103);

        var retainedIndex = Array.IndexOf(application.LastPinnedArtworkHandles,
            retainedHandle);
        var liveIndex = Array.IndexOf(application.LastPinnedArtworkHandles, liveHandle);
        Assert.AreEqual(-1, retainedIndex, "Indexed Home artwork belongs to semantic leases, not global pins.");
        var retainedContent = widget.RenderState.Value.IndexedHome.Publication!;
        Assert.AreEqual(retainedHandle, retainedContent.Query.ReadRange(0, 1)[0].Row.Current!.Presentation.Artwork.Items[0].Handle);
        Assert.AreEqual(-1, liveIndex,
            "Indexed Browse artwork is retained by semantic leases, never the legacy global pin registry.");

        refreshRelease.TrySetResult(new([host.ItemFactory(0)], null, null, "refreshed"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Home artwork refresh completion");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task BrowseSearchFinalWidgetViewRetiresFilteredNavigationFocus()
    {
        var host = new FakeHost(3);
        host.QueryHandler = (request, token) =>
        {
            token.ThrowIfCancellationRequested();
            var items = Enumerable.Range(0, 3).Select(host.ItemFactory);
            if (request.Query.SearchText is { } search)
                items = items.Where(item => item.Presentation.DisplayName.Contains(
                    search, StringComparison.OrdinalIgnoreCase));
            return ValueTask.FromResult(new WidgetAppLibraryPage(
                items.ToArray(), null, null, "search-focus"));
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        await widget.OnActionAsync(new("playnite-library.browse.open",
            "playnite-library.library.menu"));
        var firstBrowse = AssertValidSnapshot(50_001, "initial Browse");
        var firstBrowseScrollId = BrowseScrollId(firstBrowse);
        var restoredTile = BrowseNodes(widget).Where(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen).Skip(1).First();
        var firstReturn = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, restoredTile.Id),
            "Selecting Home returns through the root navigation action.");
        await Bounded(firstReturn, "seed Browse return invalidation");
        await Bounded(widget.WhenLibraryIdleAsync(), "seed Browse return focus");
        _ = AssertValidSnapshot(50_002, "seeded Home return");

        await widget.OnActionAsync(new("playnite-library.browse.open",
            "playnite-library.library.menu"));
        var reopenedBrowse = AssertValidSnapshot(50_003, "directly reopened Browse");
        Assert.AreEqual(firstBrowseScrollId, BrowseScrollId(reopenedBrowse),
            "Reopening retained Browse keeps its stable viewport identity.");
        Assert.IsNotNull(reopenedBrowse.FocusGroupEntryRequest);
        var reentryGroup = Nodes(reopenedBrowse.Root).Single(node =>
            node.Id == reopenedBrowse.FocusGroupEntryRequest.GroupId);
        Assert.IsTrue(BrowseNodes(widget).Any(node => node.Id == restoredTile.Id),
            "The remembered game remains eligible for host-owned content focus restoration.");
        var resetBeforeSearch = widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner;
        await CommitSearch("Game", "replace Browse query while retaining matching results");
        var restoredBrowse = AssertValidSnapshot(50_004, "navigator-owned restored Browse");
        Assert.AreEqual("playnite-library.search", restoredBrowse.InitialFocusId,
            "A new search must keep focus on Search even when the previous tile still matches.");
        Assert.IsTrue(BrowseNodes(widget).Any(node => node.Id == restoredTile.Id));
        Assert.AreNotSame(resetBeforeSearch, widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner,
            "Changing the query must reset the collection rather than preserve its old position.");

        await CommitSearch("Game 00000", "matching search");
        var matching = AssertValidSnapshot(50_005, "matching search");
        Assert.AreNotEqual(restoredTile.Id, matching.InitialFocusId,
            "A filtered-out navigator target must not overwrite presentation focus.");
        Assert.AreEqual("playnite-library.search", matching.InitialFocusId);
        Assert.AreEqual("Game 00000", BrowseNodes(widget).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen).AccessibilityLabel?.Split(',')[0]);

        await CommitSearch("No matching game", "zero-result search");
        var empty = AssertValidSnapshot(50_006, "zero-result search");
        Assert.AreEqual("playnite-library.search", empty.InitialFocusId);

        await widget.OnActionAsync(new("playnite-library.query.clear",
            "playnite-library.query.clear"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse query clear");
        var cleared = AssertValidSnapshot(50_007, "cleared Browse");
        Assert.AreEqual("playnite-library.search", cleared.InitialFocusId,
            "Reset returns to the search control which remains in the toolbar.");
        Assert.IsFalse(Nodes(cleared.Root).Single(node => node.Id == cleared.InitialFocusId).IsDisabled == true);
        Assert.AreEqual(3, BrowseNodes(widget).Count(node => node.ActionId == PlayniteLibraryActions.DetailsOpen),
            "Clearing the query restores all games without restoring the old tile focus.");

        var finalReturn = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, cleared.InitialFocusId!),
            "Browse return must remain navigator-owned after query transitions.");
        await Bounded(finalReturn, "final Browse return invalidation");
        await Bounded(widget.WhenLibraryIdleAsync(), "final Browse return");
        _ = AssertValidSnapshot(50_008, "final Home return");
        await Background(widget);

        async Task CommitSearch(string value, string phase)
        {
            await widget.OnActionAsync(new WidgetActionEvent(
                "playnite-library.search.commit", "playnite-library.search")
                { CommittedText = value });
            await Bounded(widget.WhenLibraryIdleAsync(), phase);
        }

        ViewSnapshot AssertValidSnapshot(long sequence, string phase)
        {
            var snapshot = Snapshot(widget, sequence);
            var errors = ViewSnapshotValidator.Validate(snapshot);
            Assert.AreEqual(0, errors.Count,
                phase + Environment.NewLine + string.Join(Environment.NewLine,
                    errors.Select(error => $"{error.Path}: {error.Code}: {error.Message}")));
            Assert.IsNotNull(snapshot.InitialFocusId, phase + " must publish initial focus.");
            var focus = PageNodes(widget, snapshot.Root).Single(node =>
                node.Id == snapshot.InitialFocusId);
            Assert.IsTrue(focus.IsFocusable,
                phase + " must publish a protocol-focusable initial target.");
            return snapshot;
        }

        static string BrowseScrollId(ViewSnapshot snapshot) =>
            Nodes(snapshot.Root).Single(node =>
                node.Id is PlayniteLibraryPresentation.ScrollId).Id;
    }

    [TestMethod, Timeout(30_000)]
    public async Task BrowsePreservesApplicationOrderAndPublishesExactQueryControls()
    {
        var items = new[]
        {
            WithPresentation(Item(0), displayName: "Zulu", source: "Steam"),
            WithPresentation(Item(1), displayName: "Alpha", source: "GOG"),
            WithPresentation(Item(2), displayName: "Charlie", source: "Xbox"),
            WithPresentation(Item(3), displayName: "Bravo", source: "Steam"),
        };
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion,
            items.Select(item => new PlayniteLibraryDisplayItem(
                item.SavedId, item.Presentation.DisplayName,
                item.Presentation.Source.DisplayName)).ToArray())
        {
            FavoriteSavedIds = [items[0].SavedId],
        };
        var host = new FakeHost(items.Length, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        host.ItemFactory = index => items[index];
        var sources = new[]
        {
            new WidgetAppLibrarySource("source-gog", "GOG",
                WidgetAppLibrarySourceHealth.Healthy, 1, "connected"),
            new WidgetAppLibrarySource("source-steam", "Steam",
                WidgetAppLibrarySourceHealth.Healthy, 1, "connected"),
            new WidgetAppLibrarySource("source-ubisoft", "Ubisoft",
                WidgetAppLibrarySourceHealth.Healthy, 1, "connected"),
            new WidgetAppLibrarySource("source-xbox", "Xbox",
                WidgetAppLibrarySourceHealth.Healthy, 1, "connected"),
        };
        host.QueryHandler = (request, token) =>
        {
            token.ThrowIfCancellationRequested();
            IEnumerable<WidgetAppLibraryItem> result = items;
            if (request.Query.SearchText is { } search)
                result = result.Where(item => item.Presentation.DisplayName.Contains(
                    search, StringComparison.OrdinalIgnoreCase));
            if (request.Query.SourceAttribution is { } source)
                result = result.Where(item => string.Equals(
                    item.Presentation.Source.DisplayName, source,
                    StringComparison.OrdinalIgnoreCase));
            if (request.Query.FavoriteSavedIds.Count != 0)
                result = result.Where(item => request.Query.FavoriteSavedIds.Contains(
                    item.SavedId, StringComparer.Ordinal));
            result = request.Query.Sort switch
            {
                WidgetAppLibrarySortOrder.DisplayNameDescending => result
                    .OrderByDescending(item => item.Presentation.DisplayName,
                        StringComparer.OrdinalIgnoreCase),
                WidgetAppLibrarySortOrder.SourceThenDisplayName => result
                    .OrderBy(item => item.Presentation.Source.DisplayName,
                        StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.Presentation.DisplayName,
                        StringComparer.OrdinalIgnoreCase),
                _ => result.OrderBy(item => item.Presentation.DisplayName,
                    StringComparer.OrdinalIgnoreCase),
            };
            return ValueTask.FromResult(new WidgetAppLibraryPage(
                result.ToArray(), null, null, "browse-order") { Sources = sources });
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        await widget.OnActionAsync(new("playnite-library.browse.open",
            "playnite-library.library.menu"));
        var ascending = Snapshot(widget, 50_201);
        CollectionAssert.AreEqual(new[] { "Alpha", "Bravo", "Charlie", "Zulu" },
            BrowseTitles(ascending),
            "Browse must preserve the application-provided A–Z order instead of promoting the favorite Zulu tile.");
        Assert.IsFalse(PageNodes(widget, ascending.Root).Any(node =>
            node.ActionId == "playnite-library.browse.back"));
        Assert.IsFalse(ascending.Root.Shortcuts.Any(shortcut =>
            shortcut.Button == ControllerButton.B &&
            shortcut.ActionId == "playnite-library.navigation.back"));
        var ascendingScrollId = PageNodes(widget, ascending.Root).Single(node =>
            node.Id == PlayniteLibraryPresentation.ScrollId).Id;

        await Choose(
            PlayniteLibraryActions.SortFilter,
            PlayniteLibraryActions.SortDisplayNameDescending,
            "Z–A sort");
        var descending = Snapshot(widget, 50_202);
        CollectionAssert.AreEqual(new[] { "Zulu", "Charlie", "Bravo", "Alpha" },
            BrowseTitles(descending));
        Assert.AreEqual("Sort: Z–A", PageNodes(widget, descending.Root).Single(node =>
            node.Id == "playnite-library.filter.sort").Text);
        Assert.AreEqual(WidgetAppLibrarySortOrder.DisplayNameDescending,
            host.Queries[^1].Query.Sort);
        Assert.AreEqual(PlayniteLibraryActions.SortFilter,
            descending.InitialFocusId,
            "The completed query must restore focus to the initiating Sort control.");
        var descendingScrollId = PageNodes(widget, descending.Root).Single(node =>
            node.StyleClasses.Contains("playnite-library-browse-scroll",
                StringComparer.Ordinal)).Id;
        Assert.AreEqual(ascendingScrollId, descendingScrollId,
            "A changed sort keeps a stable Browse viewport identity.");
        Assert.IsNull(host.Queries[^1].Cursor,
            "A changed sort must restart the provider cursor at the first page.");

        await Choose(
            PlayniteLibraryActions.SortFilter,
            PlayniteLibraryActions.SortSourceThenDisplayName,
            "Source sort");
        var bySource = Snapshot(widget, 50_203);
        CollectionAssert.AreEqual(new[] { "Alpha", "Bravo", "Zulu", "Charlie" },
            BrowseTitles(bySource));
        Assert.AreEqual("Sort: Source", PageNodes(widget, bySource.Root).Single(node =>
            node.Id == "playnite-library.filter.sort").Text);
        Assert.AreEqual(WidgetAppLibrarySortOrder.SourceThenDisplayName,
            host.Queries[^1].Query.Sort);

        var queriesBefore = host.Queries.Count;
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersOpen, PlayniteLibraryActions.FiltersOpen));
        var draft = Snapshot(widget, 50_210);
        var source = PageNodes(widget, draft.Root).Single(node => node.Id == "playnite-library.filters.source");
        Assert.AreEqual(1, source.SelectOptions.Count(option => option.IsSelected));
        Assert.AreEqual("All", source.SelectOptions.Single(option => option.IsSelected).Label);
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersCancel, "cancel"));
        Assert.AreEqual(queriesBefore, host.Queries.Count, "Cancel never reloads the library.");
        foreach (var name in new[] { "GOG", "Steam", "Ubisoft" })
        {
            await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersOpen, PlayniteLibraryActions.FiltersOpen));
            var opened = Snapshot(widget, 50_211);
            source = PageNodes(widget, opened.Root).Single(node => node.Id == "playnite-library.filters.source");
            var option = source.SelectOptions.Single(value => value.Label == name);
            var beforeDraft = host.Queries.Count;
            await widget.OnActionAsync(new(option.ActionId, source.Id));
            Assert.AreEqual(beforeDraft, host.Queries.Count, "Editing draft filters does not query the provider.");
            await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersApply, PlayniteLibraryActions.FiltersApply));
            await Bounded(widget.WhenLibraryIdleAsync(), "source filter " + name);
            var filtered = Snapshot(widget, 50_212);
            Assert.AreEqual(beforeDraft + 1, host.Queries.Count);
            Assert.AreEqual(name, host.Queries[^1].Query.SourceAttribution);
            Assert.AreEqual(name, PageNodes(widget, filtered.Root).Single(node => node.Id == "playnite-library.filter-summary.source").Text);
            Assert.AreEqual(PlayniteLibraryActions.FiltersOpen, filtered.InitialFocusId);
            Assert.IsNull(host.Queries[^1].Cursor);
            if (name == "GOG") CollectionAssert.AreEqual(new[] { "Alpha" }, BrowseTitles(filtered));
        }
        await widget.OnActionAsync(new(PlayniteLibraryActions.FavoritesFilter, PlayniteLibraryActions.FavoritesFilter));
        await Bounded(widget.WhenLibraryIdleAsync(), "combined favorite filter");
        Assert.AreEqual("Ubisoft", host.Queries[^1].Query.SourceAttribution);
        CollectionAssert.AreEqual(new[] { items[0].SavedId }, host.Queries[^1].Query.FavoriteSavedIds.ToArray());
        Assert.AreEqual(0, BrowseTitles(Snapshot(widget, 50_213)).Length);
        await Background(widget);

        async Task Choose(string actionId, string optionId, string phase)
        {
            var browse = Snapshot(widget, host.Queries.Count + 60_000L);
            var select = PageNodes(widget, browse.Root).Single(node => node.Id == actionId);
            Assert.AreEqual(ViewNodeKind.Select, select.Kind);
            Assert.IsTrue(select.SelectOptions.Any(option => option.ActionId == optionId));
            var scope = browse.ActiveInputScopeId;
            await widget.OnActionAsync(new(optionId, actionId));
            await Bounded(widget.WhenLibraryIdleAsync(), phase);
            Assert.AreEqual(scope, Snapshot(widget, host.Queries.Count + 61_000L).ActiveInputScopeId);
        }

        string[] BrowseTitles(ViewSnapshot snapshot) => BrowseNodes(widget)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen)
            .Select(node => node.AccessibilityLabel!.Split(',')[0])
            .ToArray();
    }

    [TestMethod, Timeout(30_000)]
    public async Task BrowseSelectsKeepScopeAndSemanticQueriesReplaceTheViewport()
    {
        var items = new[]
        {
            WithPresentation(Item(0), displayName: "Alpha", source: "Steam"),
            WithPresentation(Item(1), displayName: "Bravo", source: "GOG"),
        };
        var sources = new[]
        {
            new WidgetAppLibrarySource("source-gog", "GOG",
                WidgetAppLibrarySourceHealth.Healthy, 1, "connected"),
            new WidgetAppLibrarySource("source-steam", "Steam",
                WidgetAppLibrarySourceHealth.Healthy, 1, "connected"),
        };
        var host = new FakeHost(items.Length)
        {
            QueryHandler = (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                return ValueTask.FromResult(new WidgetAppLibraryPage(
                    items, null, "cursor.after", "initial") { Sources = sources });
            },
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.BrowseOpen,
            "playnite-library.library.menu"));

        var initial = Snapshot(widget, 50_301);
        var initialScrollId = BrowseScroll(initial).Id;
        Assert.AreEqual(PlayniteLibraryPresentation.ScrollId,
            initialScrollId);
        AssertBrowseComposition(initial);

        var queriesBeforeNoOpClear = host.Queries.Count;
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.QueryClear,
            PlayniteLibraryActions.QueryClear));
        Assert.AreEqual(queriesBeforeNoOpClear, host.Queries.Count,
            "Clearing an already-default Browse query must not replace its viewport or reload.");

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.Refresh,
            PlayniteLibraryActions.Refresh));
        await Bounded(widget.WhenLibraryIdleAsync(), "ordinary Browse refresh");
        var refreshed = Snapshot(widget, 50_302);
        Assert.AreEqual(initialScrollId, BrowseScroll(refreshed).Id,
            "An ordinary refresh must preserve the host-owned Browse viewport.");

        var sourceScope = refreshed.ActiveInputScopeId;
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersOpen, PlayniteLibraryActions.FiltersOpen));
        var sourceSelect = PageNodes(widget, Snapshot(widget, 50_303).Root).Single(node => node.Id == "playnite-library.filters.source");
        var steamOption = sourceSelect.SelectOptions.Single(option => option.Label == "Steam");
        await widget.OnActionAsync(new(steamOption.ActionId, sourceSelect.Id));

        var sourceStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var sourceRelease = new TaskCompletionSource<WidgetAppLibraryPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        host.QueryHandler = (_, token) =>
        {
            sourceStarted.TrySetResult();
            return new(sourceRelease.Task.WaitAsync(token));
        };
        var sourceSelection = widget.OnActionAsync(new(
            PlayniteLibraryActions.FiltersApply, PlayniteLibraryActions.FiltersApply)).AsTask();
        await Bounded(sourceStarted.Task, "Source Select query admission");
        var pendingSource = Snapshot(widget, 50_304);
        Assert.AreEqual(sourceScope, pendingSource.ActiveInputScopeId,
            "A committed Source option must not create a widget-owned picker scope.");
        Assert.AreEqual("Steam", PageNodes(widget, pendingSource.Root).Single(node =>
            node.Id == "playnite-library.filter-summary.source").Text);

        sourceRelease.TrySetResult(new(
            [items[0]], null, "cursor.after", "steam") { Sources = sources });
        await sourceSelection;
        await Bounded(widget.WhenLibraryIdleAsync(), "Source Select query completion");
        var sourceResult = Snapshot(widget, 50_305);
        Assert.AreEqual(PlayniteLibraryActions.FiltersOpen,
            sourceResult.InitialFocusId);
        var alternateScrollId = BrowseScroll(sourceResult).Id;
        Assert.AreEqual(initialScrollId, alternateScrollId,
            "A semantic source change keeps the viewport identity and resets through cursor metadata.");
        Assert.IsNull(host.Queries[^1].Cursor,
            "A semantic source change must restart on the first provider page.");
        AssertBrowseComposition(sourceResult);

        host.QueryHandler = (_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new WidgetAppLibraryPage(
                [items[0]], "cursor.before", null, "steam-next")
                { Sources = sources });
        };
        await widget.OnActionAsync(new(
            "playnite-library.browse.cursor.after", alternateScrollId));
        await Bounded(widget.WhenLibraryIdleAsync(), "alternate Browse pagination");
        Assert.IsNull(host.Queries[^1].Cursor,
            "Indexed Browse ignores retired cursor pagination actions.");
        var paged = Snapshot(widget, 50_306);
        Assert.AreEqual(alternateScrollId, BrowseScroll(paged).Id);

        var sortScope = paged.ActiveInputScopeId;
        var sortSelect = PageNodes(widget, paged.Root).Single(node =>
            node.Id == PlayniteLibraryActions.SortFilter);
        Assert.AreEqual(ViewNodeKind.Select, sortSelect.Kind);
        Assert.IsTrue(sortSelect.SelectOptions.Any(option =>
            option.ActionId == PlayniteLibraryActions.SortDisplayNameDescending));
        var sortStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var sortRelease = new TaskCompletionSource<WidgetAppLibraryPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        host.QueryHandler = (_, token) =>
        {
            sortStarted.TrySetResult();
            return new(sortRelease.Task.WaitAsync(token));
        };
        var sortSelection = widget.OnActionAsync(new(
            PlayniteLibraryActions.SortDisplayNameDescending,
            PlayniteLibraryActions.SortFilter)).AsTask();
        await Bounded(sortStarted.Task, "Sort Select query admission");
        var pendingSort = Snapshot(widget, 50_308);
        Assert.AreEqual(sortScope, pendingSort.ActiveInputScopeId,
            "A committed Sort option must not create a widget-owned picker scope.");
        Assert.IsTrue(PageNodes(widget, pendingSort.Root).Single(node =>
                node.Id == PlayniteLibraryActions.SortFilter).SelectOptions
            .Single(option => option.ActionId ==
                PlayniteLibraryActions.SortDisplayNameDescending).IsSelected);

        sortRelease.TrySetResult(new([], null, null, "empty") { Sources = sources });
        await sortSelection;
        await Bounded(widget.WhenLibraryIdleAsync(), "Sort Select empty completion");
        var empty = Snapshot(widget, 50_309);
        Assert.AreEqual(PlayniteLibraryActions.SortFilter, empty.InitialFocusId,
            "A no-results query must restore the exact Sort opener.");
        Assert.AreEqual("No matching games", PageNodes(widget, empty.Root).Single(node =>
            node.Id == "playnite-library.browse.empty.title").Text);
        Assert.IsNotNull(widget.RenderState.Value.IndexedBrowse.Publication,
            "An empty committed query retains its logical owner.");
        await Background(widget);

        static ViewNode BrowseScroll(ViewSnapshot snapshot) =>
            Nodes(snapshot.Root).Single(node =>
                node.Id is PlayniteLibraryPresentation.ScrollId);

        static void AssertBrowseComposition(ViewSnapshot snapshot)
        {
            var query = Nodes(snapshot.Root).Single(node =>
                node.Id == "playnite-library.query");
            Assert.IsNull(query.InitialChildFocusId,
                "Browse must preserve the baseline native Select composition without a widget picker owner.");
            Assert.IsTrue(Nodes(query).Any(node =>
                node.Id == "playnite-library.search"));

            var grid = Nodes(snapshot.Root).Single(node =>
                node.Id == PlayniteLibraryPresentation.ScrollId);
            Assert.IsNull(grid.InitialChildFocusId,
                "Mutable Browse results must not retain native remembered-child authority.");

            var actions = Nodes(snapshot.Root).Single(node =>
                node.Id == "playnite-library.collection.hints");
            Assert.IsNull(actions.InitialChildFocusId);
            Assert.IsFalse(Nodes(actions).Any(node => node.IsFocusable));
        }
    }

    [TestMethod, Timeout(30_000)]
    public async Task BrowseNavigationEntersGamesInsteadOfRestoringDisabledFilterFocus()
    {
        var host = new FakeHost(3);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        await widget.OnActionAsync(new("playnite-library.browse.open",
            "playnite-library.library.menu"));
        const string disabledTarget = "playnite-library.filter.favorites";
        var browse = Snapshot(widget, 50_101);
        Assert.IsTrue(PageNodes(widget, browse.Root).Single(node => node.Id == disabledTarget).IsDisabled,
            "The empty Favorites filter is the deterministic disabled-but-focusable target.");

        var disabledReturn = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, disabledTarget),
            "A disabled-but-focusable target must be retained through navigator Back.");
        await Bounded(disabledReturn, "disabled Browse return invalidation");
        await Bounded(widget.WhenLibraryIdleAsync(), "seed disabled Browse return focus");
        _ = Snapshot(widget, 50_102);
        await widget.OnActionAsync(new("playnite-library.browse.open",
            "playnite-library.library.menu"));
        var reopened = Snapshot(widget, 50_103);
        Assert.IsNotNull(reopened.FocusGroupEntryRequest);
        var reentryGroup = PageNodes(widget, reopened.Root).Single(node => node.Id == reopened.FocusGroupEntryRequest.GroupId);
        Assert.IsFalse(Nodes(reentryGroup).Any(node => node.Id == disabledTarget));
        Assert.AreEqual(ViewNodeKind.IndexedCollection, reentryGroup.Kind, "Explicit navigation enters the logical games collection.");
        Assert.AreEqual(reentryGroup.Id, reopened.InitialFocusId);
        await widget.OnActionAsync(new WidgetActionEvent(
            "playnite-library.search.commit", "playnite-library.search")
            { CommittedText = "Game" });
        await Bounded(widget.WhenLibraryIdleAsync(), "retire Browse content preference");

        var restored = Snapshot(widget, 50_104);
        var errors = ViewSnapshotValidator.Validate(restored);
        Assert.AreEqual(0, errors.Count, string.Join(Environment.NewLine,
            errors.Select(error => $"{error.Path}: {error.Code}: {error.Message}")));
        Assert.AreEqual("playnite-library.search", restored.InitialFocusId,
            "A new search supersedes remembered navigation focus, including disabled targets.");
        var restoredTarget = PageNodes(widget, restored.Root).Single(node => node.Id == disabledTarget);
        Assert.IsTrue(restoredTarget.IsFocusable);
        Assert.IsTrue(restoredTarget.IsDisabled);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task ScopedBrowseHiddenAndCategoryQueriesSurviveLifecycleReactivation()
    {
        var displays = Enumerable.Range(0, 3).Select(index =>
            new PlayniteLibraryDisplayItem(
                $"saved-{index:D5}", $"Game {index:D5}", "Steam")).ToArray();
        var category = new PlayniteLibraryCategory(
            PlayniteLibraryCategoryPolicy.NewId(), "Lifecycle", [displays[1].SavedId]);
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, displays)
        {
            FavoriteSavedIds = [displays[0].SavedId],
            ExcludedSavedIds = [displays[2].SavedId],
            Categories = [category],
        };
        var host = new FakeHost(3, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        await widget.OnActionAsync(new("playnite-library.filter.favorites",
            "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "favorite Browse load");
        CollectionAssert.AreEqual(new[] { displays[0].SavedId },
            host.Queries[^1].Query.FavoriteSavedIds.ToArray());
        Assert.AreEqual(PlayniteLibraryQueryScope.Library, host.QueryContexts[^1].Scope);
        Assert.AreEqual(1, BrowseNodes(widget).Count(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen));

        var browseQueries = host.Queries.Count;
        await Background(widget);
        await Visible(widget);
        Assert.AreEqual(browseQueries, host.Queries.Count,
            "Reopening Browse must retain its scoped results without refreshing.");
        await Bounded(widget.WhenLibraryIdleAsync(), "favorite Browse reactivation");
        await Interactive(widget);
        CollectionAssert.AreEqual(new[] { displays[0].SavedId },
            host.Queries[^1].Query.FavoriteSavedIds.ToArray(),
            "Browse Favorites must remain an exact scoped query after reactivation.");

        var favoriteBrowse = Snapshot(widget, 40_103);
        var favoriteReturn = NextInvalidation(widget);
        Assert.IsTrue(await NavigateHome(widget, favoriteBrowse.InitialFocusId!),
            "Selecting Home leaves the Library root destination.");
        await Bounded(favoriteReturn, "favorite Browse return invalidation");
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse return");
        var hiddenQueryCount = host.Queries.Count;
        await widget.OnActionAsync(new("playnite-library.hidden.open",
            "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Hidden route publication");
        Assert.AreEqual(hiddenQueryCount, host.Queries.Count,
            "Hidden must project route-owned rows without replacing the Home cursor.");
        Assert.IsTrue(PageNodes(widget, Snapshot(widget, 40_102).Root).Any(node =>
            node.ActionId == "playnite-library.restore"));

        await Background(widget);
        await Visible(widget);
        await Bounded(widget.WhenWarmStateIdleAsync(), "Hidden reactivation");
        await Interactive(widget);
        Assert.AreEqual(hiddenQueryCount, host.Queries.Count,
            "Hidden reactivation must not reload or replace the retained Home cursor.");
        Assert.IsTrue(PageNodes(widget, Snapshot(widget, 40_103).Root).Any(node =>
            node.ActionId == "playnite-library.restore"));

        await widget.OnActionAsync(new("playnite-library.hidden.back",
            "playnite-library.hidden.back"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Hidden return");
        await widget.OnActionAsync(new("playnite-library.categories.open",
            "playnite-library.library.menu"));
        await widget.OnActionAsync(new("playnite-library.category.open." + category.Id,
            "playnite-library.category.open-button." + category.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "Category load");
        Assert.AreEqual(PlayniteLibraryQueryScope.Category, host.QueryContexts[^1].Scope);
        Assert.AreEqual(category.Name, host.QueryContexts[^1].CategoryName);
        CollectionAssert.AreEqual(new[] { displays[1].SavedId },
            host.Queries[^1].Query.FavoriteSavedIds.ToArray());

        var categoryQueries = host.Queries.Count;
        await Background(widget);
        await Visible(widget);
        Assert.AreEqual(categoryQueries, host.Queries.Count,
            "Reopening a category must retain its scoped results without refreshing.");
        await Bounded(widget.WhenLibraryIdleAsync(), "Category reactivation");
        await Interactive(widget);
        Assert.AreEqual(PlayniteLibraryQueryScope.Category, host.QueryContexts[^1].Scope);
        Assert.AreEqual(category.Name, host.QueryContexts[^1].CategoryName);
        Assert.IsTrue(BrowseNodes(widget).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen && node.IsDisabled != true));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task CreatedEmptyCategoryPublishesBeforeMembershipAndKeepsItsIdentity()
    {
        var host = new FakeHost(2);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        host.RetainPublishedCategoriesOnNextQuery = true;

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoriesOpen,
            "playnite-library.library.menu"));
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryCreate,
            "playnite-library.category.create")
        {
            CommittedText = "Strategy",
        });
        await Bounded(widget.WhenLibraryIdleAsync(), "created category refresh");

        var category = host.ProviderCategories.Single();
        Assert.AreEqual("Strategy", category.Name);
        Assert.IsEmpty(category.SavedIds,
            "The fresh provider catalog must publish an empty category before membership.");
        Assert.IsEmpty(host.Authority.Categories,
            "The first post-create query deliberately retains stale last-good authority.");
        var categories = Snapshot(widget, 40_099);
        Assert.AreEqual("playnite-library.category.create", categories.InitialFocusId,
            "The refresh must retain category-entry focus.");
        Assert.AreEqual("Created category Strategy", PageNodes(widget, categories.Root).Single(node =>
            node.Id == "playnite-library.category.feedback.message").Text);
        Assert.IsTrue(PageNodes(widget, categories.Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.CategoryOpen(category.Id)));

        host.RetainPublishedCategoriesOnNextQuery = true;
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryCreate,
            "playnite-library.category.create")
        {
            CommittedText = "Adventure",
        });
        await Bounded(widget.WhenLibraryIdleAsync(), "second created category refresh");
        var adventure = host.ProviderCategories.Single(value =>
            value.Name == "Adventure");
        var categoriesAfterSecondCreate = Snapshot(widget, 40_100);
        Assert.IsTrue(PageNodes(widget, categoriesAfterSecondCreate.Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.CategoryOpen(category.Id)));
        Assert.IsTrue(PageNodes(widget, categoriesAfterSecondCreate.Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.CategoryOpen(adventure.Id)),
            "Two exact successful creates must survive one transient category-list outage.");

        var queryCountBeforeReturn = host.Queries.Count;
        host.RetainPublishedCategoriesOnNextQuery = true;
        await widget.OnActionAsync(new(
            "playnite-library.navigation.back",
            categoriesAfterSecondCreate.InitialFocusId ?? "playnite-library.category.create")
        {
            InputScopeId = categoriesAfterSecondCreate.ActiveInputScopeId,
        });
        await Bounded(widget.WhenLibraryIdleAsync(), "created category Home return");
        var homeAfterCreate = Snapshot(widget, 40_101);
        Assert.AreEqual(queryCountBeforeReturn + 1, host.Queries.Count,
            "Returning from Categories may reload Home through the ordinary query owner.");
        Assert.IsEmpty(host.Authority.Categories,
            "A repeated stale last-good refresh must not be mistaken for provider reconciliation.");
        Assert.IsTrue(PageNodes(widget, homeAfterCreate.Root).Where(node =>
                node.ActionId == PlayniteLibraryActions.DetailsOpen).Any(node =>
                node.ContextActions.Any(action => action.ActionId ==
                    PlayniteLibraryActions.CategoryMembership(category.Id))),
            "The exact successful create must immediately reach current tile actions.");
        Assert.IsTrue(PageNodes(widget, homeAfterCreate.Root).Where(node =>
                node.ActionId == PlayniteLibraryActions.DetailsOpen).Any(node =>
                node.ContextActions.Any(action => action.ActionId ==
                    PlayniteLibraryActions.CategoryMembership(adventure.Id))),
            "Every bounded pending create must reach current tile actions.");

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoriesOpen,
            "playnite-library.library.menu"));

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryOpen(category.Id),
            "playnite-library.category.open-button." + category.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "empty category Browse filter");
        Assert.AreEqual(2, host.Authority.Categories.Count,
            "The later provider observation must reconcile both created categories.");
        Assert.AreEqual(category.Id, host.Authority.Categories.Single(value =>
                value.Name == "Strategy").Id,
            "A later ordinary query must retry and reconcile provider authority.");
        Assert.AreEqual(PlayniteLibraryQueryScope.Category,
            host.QueryContexts[^1].Scope);
        Assert.AreEqual("Strategy", host.QueryContexts[^1].CategoryName);
        var emptyBrowse = Snapshot(widget, 40_102);
        Assert.IsFalse(PageNodes(widget, emptyBrowse.Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen),
            "An authoritative empty category must publish a valid empty Browse page.");

        var emptyBrowseFocus = emptyBrowse.InitialFocusId ??
            throw new AssertFailedException("Empty Browse must retain a current focus owner.");
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.HomeOpen, emptyBrowseFocus)
        {
            InputScopeId = emptyBrowse.ActiveInputScopeId,
        });
        await Bounded(widget.WhenLibraryIdleAsync(), "empty category return");
        var home = Snapshot(widget, 40_103);
        var tile = PageNodes(widget, home.Root).First(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen);
        Assert.IsTrue(tile.ContextActions.Any(action =>
            action.ActionId == PlayniteLibraryActions.CategoryMembership(category.Id) &&
            action.Label == "Add to Strategy"),
            "The empty category query must retain live authority for later membership.");

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryMembership(category.Id), tile.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "category membership refresh");
        var assigned = host.Authority.Categories.Single(value =>
            value.Id == category.Id);
        Assert.AreEqual(category.Id, assigned.Id,
            "Membership refresh must preserve the provider-derived category identity.");
        CollectionAssert.AreEqual(new[] { "saved-00000" }, assigned.SavedIds.ToArray());

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.BrowseOpen, "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Browse publication");
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryOpen(category.Id),
            PlayniteLibraryActions.CategoryFilter));
        await Bounded(widget.WhenLibraryIdleAsync(), "assigned category Browse filter");
        Assert.IsTrue(BrowseNodes(widget).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen && node.Id == tile.Id));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task ActionFeedbackIsLatestWinsAndExactRouteOwned()
    {
        var clock = new ManualTimerTimeProvider();
        var host = new FakeHost(1);
        var widget = Create(host, clock);
        await Interactive(widget);
        await Ready(widget, host);
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoriesOpen,
            "playnite-library.library.menu"));

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryCreate,
            "playnite-library.category.create") { CommittedText = "" });
        Assert.IsNotNull(PageNodes(widget, Snapshot(widget, 40_110).Root).SingleOrDefault(node =>
            node.Id == "playnite-library.category.feedback"));

        clock.Advance(TimeSpan.FromSeconds(4));
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryCreate,
            "playnite-library.category.create") { CommittedText = " " });
        var modelGate = ModelGate(widget);
        var expiry = PrivateField<WidgetTimedMutation>(
            widget, "_actionFeedbackExpiry");
        Monitor.Enter(modelGate);
        try
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.IsTrue(SpinWait.SpinUntil(() => !expiry.IsScheduled, 1_000),
                "The due category expiry did not reach its author callback.");
            InvokePrivate(widget, "ShowActionFeedback",
                "Concurrent replacement", true);
        }
        finally
        {
            Monitor.Exit(modelGate);
        }
        await Task.Yield();
        Assert.IsNotNull(PageNodes(widget, Snapshot(widget, 40_111).Root).SingleOrDefault(node =>
            node.Id == "playnite-library.category.feedback"),
            "A due category expiry cleared a concurrently published replacement.");

        clock.Advance(TimeSpan.FromSeconds(5));
        await Bounded(widget.WhenActionFeedbackIdleAsync(), "category feedback expiry");
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 40_112).Root).Any(node =>
            node.Id == "playnite-library.category.feedback"));

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryCreate,
            "playnite-library.category.create") { CommittedText = "" });
        clock.Advance(TimeSpan.FromSeconds(4));
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryCreate,
            "playnite-library.category.create") { CommittedText = "" });
        clock.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.IsNotNull(PageNodes(widget, Snapshot(widget, 40_112_1).Root).SingleOrDefault(node =>
            node.Id == "playnite-library.category.feedback"),
            "Identical category feedback did not receive a fresh full duration.");
        clock.Advance(TimeSpan.FromSeconds(4));
        await Bounded(widget.WhenActionFeedbackIdleAsync(),
            "identical category feedback expiry");
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 40_112_2).Root).Any(node =>
            node.Id == "playnite-library.category.feedback"),
            "Identical repeated category feedback remained after its expiry.");

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryCreate,
            "playnite-library.category.create") { CommittedText = "" });
        var categories = Snapshot(widget, 40_113);
        await widget.OnActionAsync(new(
            "playnite-library.navigation.back",
            categories.InitialFocusId ?? "playnite-library.category.create")
        {
            InputScopeId = categories.ActiveInputScopeId,
        });
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 40_114).Root).Any(node =>
            node.Id == "playnite-library.category.feedback"),
            "Route exit did not retire its feedback presentation.");
        clock.Advance(TimeSpan.FromSeconds(10));
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoriesOpen,
            "playnite-library.library.menu"));
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 40_115).Root).Any(node =>
            node.Id == "playnite-library.category.feedback"),
            "Returning to Categories resurrected stale route feedback.");

        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryCreate,
            "playnite-library.category.create") { CommittedText = "" });
        await Background(widget);
        Assert.IsNull(widget.RenderState.Value.ActionFeedback,
            "Deactivation retained canceled category feedback in the model.");
    }

    [TestMethod, Timeout(30_000)]
    public async Task PlayniteFeedbackExpiresLatestAndRetiresWithItsRoute()
    {
        var clock = new ManualTimerTimeProvider();
        var connection = new FakeConnectionClient();
        var host = new FakeHost(1);
        var widget = Create(host, clock, connection);
        await Interactive(widget);
        await Ready(widget, host);
        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteOpenActionId,
            "playnite-library.library.menu"));

        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteRefreshActionId,
            "playnite-library.playnite.refresh"));
        Assert.IsNotNull(PageNodes(widget, Snapshot(widget, 40_116).Root).SingleOrDefault(node =>
            node.Id == "playnite-library.playnite.feedback"));

        var modelGate = ModelGate(widget);
        var expiry = PrivateField<WidgetTimedMutation>(
            widget, "_playniteFeedbackExpiry");
        Monitor.Enter(modelGate);
        try
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.IsTrue(SpinWait.SpinUntil(() => !expiry.IsScheduled, 1_000),
                "The due connection expiry did not reach its author callback.");
            InvokePrivate(widget, "ShowPlayniteFeedback",
                new PlayniteLibraryConnectionFeedback(
                    "Replacement", "Concurrent replacement", ToastTone.Success));
        }
        finally
        {
            Monitor.Exit(modelGate);
        }
        await Task.Yield();
        Assert.IsNotNull(PageNodes(widget, Snapshot(widget, 40_117).Root).SingleOrDefault(node =>
            node.Id == "playnite-library.playnite.feedback"),
            "A due connection expiry cleared a concurrently published replacement.");

        clock.Advance(TimeSpan.FromSeconds(4));
        connection.Result = new(
            PlayniteBridgeConnectionKind.Connected, "connected");
        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteRefreshActionId,
            "playnite-library.playnite.refresh"));
        clock.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.IsNotNull(PageNodes(widget, Snapshot(widget, 40_117).Root).SingleOrDefault(node =>
            node.Id == "playnite-library.playnite.feedback"),
            "A stale connection-feedback expiry cleared its replacement.");

        clock.Advance(TimeSpan.FromSeconds(4));
        await Bounded(widget.WhenPlayniteFeedbackIdleAsync(),
            "Playnite feedback expiry");
        var expired = Snapshot(widget, 40_118);
        Assert.IsFalse(PageNodes(widget, expired.Root).Any(node =>
            node.Id == "playnite-library.playnite.feedback"));
        Assert.IsNotNull(PageNodes(widget, expired.Root).SingleOrDefault(node =>
            node.Id == "playnite-library.playnite.status"),
            "Transient expiry removed the authoritative connection status alert.");

        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteRefreshActionId,
            "playnite-library.playnite.refresh"));
        clock.Advance(TimeSpan.FromSeconds(4));
        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteRefreshActionId,
            "playnite-library.playnite.refresh"));
        clock.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.IsNotNull(PageNodes(widget, Snapshot(widget, 40_118_1).Root).SingleOrDefault(node =>
            node.Id == "playnite-library.playnite.feedback"),
            "Identical connection feedback did not receive a fresh full duration.");
        clock.Advance(TimeSpan.FromSeconds(4));
        await Bounded(widget.WhenPlayniteFeedbackIdleAsync(),
            "identical Playnite feedback expiry");
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 40_118_2).Root).Any(node =>
            node.Id == "playnite-library.playnite.feedback"),
            "Identical repeated connection feedback remained after its expiry.");

        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteRefreshActionId,
            "playnite-library.playnite.refresh"));
        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteBackActionId,
            "playnite-library.playnite.back"));
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 40_119).Root).Any(node =>
            node.Id == "playnite-library.playnite.feedback"),
            "Connection feedback escaped onto the catalog route.");
        clock.Advance(TimeSpan.FromSeconds(10));
        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteOpenActionId,
            "playnite-library.library.menu"));
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 40_120).Root).Any(node =>
            node.Id == "playnite-library.playnite.feedback"),
            "Returning to the Connection route resurrected stale feedback.");

        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteRefreshActionId,
            "playnite-library.playnite.refresh"));
        connection.AllowCredentialMutation = true;
        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteSaveActionId,
            "playnite-library.playnite.token") { CommittedText = "fixture-token" });
        Assert.AreEqual(1, connection.SaveCalls);
        Assert.IsNull(widget.RenderState.Value.PlayniteFeedback,
            "Successful credential save retained pre-reset transient feedback.");
        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.Yield();
        Assert.IsNull(widget.RenderState.Value.PlayniteFeedback,
            "Retired pre-save feedback resurrected after connection reset.");

        await widget.OnActionAsync(new(
            LauncherWidget.PlayniteRefreshActionId,
            "playnite-library.playnite.refresh"));
        await Background(widget);
        Assert.IsNull(widget.RenderState.Value.PlayniteFeedback,
            "Deactivation retained canceled connection feedback in the model.");
    }

    [TestMethod, Timeout(30_000)]
    public async Task CategoryReplacementUsesExactGameMembershipNotBoundedProjection()
    {
        const string targetId = "category.11111111111111111111111111111111";
        const string keepId = "category.22222222222222222222222222222222";
        var host = new FakeHost(1);
        host.AddProviderCategory(new(targetId, "Target", []));
        host.AddProviderCategory(new(keepId, "Keep", ["saved-00000"]));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        host.OmitPublishedMembership(keepId, "saved-00000");

        var home = Snapshot(widget, 40_103);
        var tile = PageNodes(widget, home.Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(
            PlayniteLibraryActions.CategoryMembership(targetId), tile.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "lossless category replacement");

        CollectionAssert.AreEqual(
            new[] { ("saved-00000", "Target", true) },
            host.MembershipRequests.ToArray(),
            "The widget must emit one semantic desired-state membership command.");
        Assert.IsTrue(host.Authority.Categories.Single(category =>
                category.Id == targetId).SavedIds.Contains(
                "saved-00000", StringComparer.Ordinal),
            "The post-mutation refresh must publish the requested membership.");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task LifecycleRetirementBarrierDrainsStaleQueryBeforeCurrentAdmission()
    {
        var host = new FakeHost(2);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        var retiredStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var retiredRelease = new TaskCompletionSource<WidgetAppLibraryPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var currentStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var currentRelease = new TaskCompletionSource<WidgetAppLibraryPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;
        host.QueryHandler = (_, token) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                retiredStarted.TrySetResult();
                return new(retiredRelease.Task);
            }
            currentStarted.TrySetResult();
            return new(currentRelease.Task.WaitAsync(token));
        };

        await widget.OnActionAsync(new("playnite-library.refresh",
            "playnite-library.refresh"));
        await Bounded(retiredStarted.Task, "retired query admission");
        var backgroundTransition = WidgetTestHost.SetLifecycleStateAsync(
            widget, WidgetLifecycleState.Background).AsTask();
        await Task.Yield();
        Assert.IsFalse(currentStarted.Task.IsCompleted,
            "WidgetOperations.RunLatest must not overlap a current cursor query with its " +
            "cancellation-ignoring predecessor.");
        retiredRelease.TrySetResult(new([Item(99)], null, null, "retired"));
        await Bounded(backgroundTransition, "retired query lifecycle drain");
        CollectionAssert.AreEqual(new[] { "saved-00000", "saved-00001" },
            CurrentItems(widget).Select(item => item.Value.SavedId).ToArray(),
            "The lifecycle-retired result must not publish into retained presentation.");
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 40_105).Root).Any(node =>
            (node.AccessibilityLabel ?? string.Empty).Contains(
                "Game 00099", StringComparison.Ordinal)));

        await Visible(widget);
        await Bounded(currentStarted.Task, "post-barrier current query admission");
        CollectionAssert.AreEqual(new[] { "saved-00000", "saved-00001" },
            CurrentItems(widget).Select(item => item.Value.SavedId).ToArray(),
            "Visible must retain the last-good page until its current successor publishes.");
        currentRelease.TrySetResult(new([Item(1)], null, null, "current"));
        await Bounded(widget.WhenLibraryIdleAsync(), "current query publication");
        CollectionAssert.AreEqual(new[] { "saved-00001" },
            CurrentItems(widget).Select(item => item.Value.SavedId).ToArray(),
            "Only the post-retirement current query may replace presentation.");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CapturedHomeRefreshCannotRegressNewerOrganizationAuthority(bool changeCategory)
    {
        var category = new PlayniteLibraryCategory(PlayniteLibraryCategoryPolicy.NewId(), "Race", []);
        var persisted = PlayniteLibraryPrivateState.Empty with { Categories = [category] };
        var host = new FakeHost(65, new WidgetTestPrivateState(JsonSerializer.Serialize(persisted), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var source = PlayniteLibraryIdentity.FocusId("grid", PlayniteLibraryIdentity.Key("saved-00000"));
        var persistStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var persistRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.StateWriteHandler = async (request, token) =>
        {
            persistStarted.TrySetResult();
            await persistRelease.Task.WaitAsync(token);
            return await host.State.WriteAsync(request, token);
        };
        try
        {
            await widget.OnActionAsync(new(PlayniteLibraryActions.Refresh, PlayniteLibraryActions.Refresh));
            await Bounded(persistStarted.Task, "captured query waiting on persistence");
            await widget.OnActionAsync(new(PlayniteLibraryActions.Favorite, source));
            var categoryChange = changeCategory
                ? widget.OnActionAsync(new(PlayniteLibraryActions.CategoryMembership(category.Id), source)).AsTask()
                : Task.CompletedTask;
            persistRelease.TrySetResult();
            await Bounded(categoryChange, "category replacement refresh");
            await widget.WhenLibraryIdleAsync();
            var retained = PageNodes(widget, Snapshot(widget, 40_203).Root).Single(node => node.Id == source);
            CollectionAssert.Contains(retained.ContextActions.Select(action => action.Label).ToArray(), "Remove favorite");
            CollectionAssert.Contains(retained.ContextActions.Select(action => action.Label).ToArray(),
                changeCategory ? "Remove from Race" : "Add to Race");
            Assert.AreEqual(65, HomeItems(widget).Count);
        }
        finally { persistRelease.TrySetResult(); await Background(widget); }
    }

    private static void AssertIdenticalSourceObservationsDoNotReviseOrInvalidateTheModel()
    {
        WidgetAppLibrarySource[] sources =
        [
            new("source-steam", "Steam", WidgetAppLibrarySourceHealth.Healthy,
                3, "connected"),
        ];
        var widget = new SourceObservationProbe(sources);
        var invalidations = 0;
        widget.Invalidated += (_, _) => invalidations++;
        var before = widget.Snapshot;

        var unchanged = widget.Publish(sources.ToArray());

        Assert.IsFalse(unchanged.Changed,
            "Sequence-identical source observations must reuse the model-owned value.");
        Assert.AreEqual(before.Revision, widget.Snapshot.Revision);
        Assert.AreSame(before.Value, widget.Snapshot.Value);
        Assert.AreEqual(0, invalidations,
            "A semantic source no-op must not publish a render invalidation.");

        var changed = widget.Publish(
        [
            sources[0] with { Revision = 4 },
        ]);
        Assert.IsTrue(changed.Changed);
        Assert.AreEqual(before.Revision + 1, widget.Snapshot.Revision);
        Assert.AreEqual(1, invalidations);
    }

    [TestMethod]
    public void RenderStateHasOneModelOwnerAndNoRetiredScalarOwners()
    {
        var fields = typeof(LauncherWidget).GetFields(
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic);
        var models = fields.Where(field => field.FieldType.IsGenericType &&
            field.FieldType.GetGenericTypeDefinition() == typeof(WidgetModel<>)).ToArray();

        Assert.AreEqual(1, models.Length,
            "Render-facing state must have one WidgetModel owner.");
        Assert.AreEqual(typeof(PlayniteLibraryRenderState),
            models[0].FieldType.GetGenericArguments()[0]);
        CollectionAssert.AreEquivalent(new[]
        {
            "_application", "_setupService", "_gate", "_launchGeneration", "_launchStateRecency",
            "_launchStates", "_indexedHome", "_indexedBrowse", "homePosts", "homeRecentActivity", "homeCaptures",
            "gameSuggestions", "achievementBrowse", "achievementRows", "_hiddenRows", "_model", "_navigation", "_organization",
            "progressPin", "progressData", "playingNews", "playingDetails", "playingAwards", "playingCaptures", "playingAuthority",
            "discordDemand", // Identifies the subscription visit. The visible roster and modal are model-owned.
            // SDK resource/collection owners and their immutable publication cache; controls live in the model.
            "achievementHub", "achievementGames", "recentAchievements", "publishedAchievementOverview", "publishedAchievementFilter",
            "captureSetup", "relatedCaptures", "capturePicker", "sessionRows", "captureGames", "gameChoiceRows", "gameLinkFeedback", "timelineRows", "timelineCaptures", "sessionHistoryRows", "sessionAnalysis",
            "_actionFeedbackExpiry", "_playniteFeedbackExpiry",
            "_createdCategoriesPendingReconciliation", "_browseReloadAttempt",
            "_livePlayniteAuthority", "_presentationAuthority", "_homeQueryAuthorityGeneration",
            "_browseQueryAuthorityGeneration",
            "_authorityRevision", "_hasLivePlayniteAuthority", "_playniteClient",
            "_playniteConnection", "_detailsAchievements", "_detailsActivity", "storeMedia",
            "_stateGate", "_stateRevision",
        }, fields.Select(field => field.Name).ToArray(),
            "A mutable presentation owner was added outside the model boundary.");
        AssertIdenticalSourceObservationsDoNotReviseOrInvalidateTheModel();
    }

    [TestMethod]
    public void RenderStateNamedDefaultsAndTypedPersistenceDiagnosticsStayBounded()
    {
        var query = new WidgetAppLibraryQuery(InstalledOnly: true);
        var state = PlayniteLibraryRenderState.Initial(query);

        Assert.AreEqual(query, state.Collection.Query);
        Assert.AreEqual(query with { InstalledOnly = false }, state.BrowseCollection.Query);
        Assert.AreEqual(query, state.HiddenQuery);
        Assert.AreSame(PlayniteLibraryFixedRows.Empty, state.FixedRows);
        Assert.AreEqual(0, state.SourceObservations.Count);
        Assert.AreEqual(PlayniteBridgeConnectionKind.NotConfigured, state.PlayniteKind);
        Assert.AreEqual("credential_missing", state.PlayniteCode);
        Assert.AreEqual("Organization change was not saved",
            LauncherWidget.PersistenceDiagnostic(
                PlayniteLibraryPersistenceResult.PolicyRejected,
                "Organization change was not saved"));
        Assert.AreEqual("Organization changed elsewhere; try again",
            LauncherWidget.PersistenceDiagnostic(
                new(PlayniteLibraryPersistenceOutcome.CapabilityFailure, "state_conflict"),
                "ignored"));
        Assert.AreEqual("Organization could not be saved",
            LauncherWidget.PersistenceDiagnostic(
                PlayniteLibraryPersistenceResult.UnexpectedFailure,
                "ignored"));
    }

    [TestMethod, Timeout(30_000)]
    public async Task ActionIdsComposeParseAndUnknownOrWrongPrefixesAreNoOps()
    {
        var categoryId = PlayniteLibraryCategoryPolicy.NewId();
        var membership = PlayniteLibraryActions.CategoryMembership(categoryId);
        var open = PlayniteLibraryActions.CategoryOpen(categoryId);
        Assert.IsTrue(PlayniteLibraryActions.TryParseCategoryMembership(
            membership, out var parsedMembership));
        Assert.AreEqual(categoryId, parsedMembership);
        Assert.IsTrue(PlayniteLibraryActions.TryParseCategoryOpen(open, out var parsedOpen));
        Assert.AreEqual(categoryId, parsedOpen);
        Assert.IsFalse(PlayniteLibraryActions.TryParseCategoryMembership(
            "playnite-library.category.openish." + categoryId, out _));
        Assert.IsFalse(PlayniteLibraryActions.TryParseCategoryOpen(
            "playnite-library.categories.open." + categoryId, out _));

        var host = new FakeHost(2);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var before = widget.RenderState;
        var queryCount = host.Queries.Count;
        var launchCount = host.Launches.Count;

        await widget.OnActionAsync(new(
            "playnite-library.category.openish." + categoryId, "unknown"));
        await widget.OnActionAsync(new("playnite-library.unknown", "unknown"));

        Assert.AreSame(before.Value, widget.RenderState.Value);
        Assert.AreEqual(before.Revision, widget.RenderState.Revision);
        Assert.AreEqual(queryCount, host.Queries.Count);
        Assert.AreEqual(launchCount, host.Launches.Count);
        await Background(widget);
    }


    [TestMethod, Timeout(30_000)]
    [DataRow(2_000)]
    [DataRow(10_000)]
    public async Task LargeLibrariesUseBoundedRandomAccessRanges(int total)
    {
        var host = new FakeHost(total);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        using var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "large-home");
        var declaration = Nodes(indexed.CurrentSnapshot.Root).Single(node => node.Kind == ViewNodeKind.IndexedCollection);
        Assert.AreEqual(total, declaration.IndexedCollection!.Count);
        Assert.AreEqual(0, declaration.Children.Count);
        foreach (var start in new[] { total - 5, 0, total / 2, total - 5, 1 })
        {
            using var lease = await indexed.AcquireAsync(declaration.Id, start, 4);
            Assert.AreEqual(4, lease.Range.Items.Count);
            for (var offset = 0; offset < 4; offset++)
                Assert.AreEqual(PlayniteLibraryIdentity.Key($"saved-{start + offset:D5}").Value, lease.Range.Items[offset].Key);
        }
        Assert.AreEqual(1, host.Queries.Count, "Random range demand is independent of provider pagination.");
        Assert.AreEqual(0, widget.RetainedCursorCount);
        await Background(widget);
    }



    [TestMethod, Timeout(30_000)]
    public async Task WarmProjectionIsVisibleButCannotAuthorizeLaunch()
    {
        var warm = new PlayniteLibraryPrivateState(PlayniteLibraryPrivateState.CurrentVersion,
            [new("saved-warm", "Warm game", "Steam")]);
        var state = new WidgetTestPrivateState(JsonSerializer.Serialize(warm), 1);
        var pending = new TaskCompletionSource<WidgetAppLibraryPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeHost(0, state)
        {
            QueryHandler = (_, token) => new ValueTask<WidgetAppLibraryPage>(
                pending.Task.WaitAsync(token)),
        };
        var widget = Create(host);
        await Visible(widget);
        await Bounded(host.FirstQueryStarted.Task, "warm projection query admission");
        await Bounded(widget.WhenWarmStateIdleAsync(), "warm state load");
        Assert.AreEqual(1, widget.WarmItems.Count);

        var snapshot = Snapshot(widget, 1);
        var tile = PageNodes(widget, snapshot.Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen);
        Assert.IsTrue(tile.IsDisabled);
        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));
        Assert.AreEqual(0, host.Launches.Count);

        await Background(widget);
        pending.TrySetResult(new([], null, null, "rev-1"));
    }

    [TestMethod]
    public void PrivateProjectionIsBoundedAndContainsNoLaunchAuthority()
    {
        var items = Enumerable.Range(0, 128)
            .Select(index => new PlayniteLibraryDisplayItem(
                $"saved-{index:D3}-" + new string('s', 114),
                new string((char)('a' + index % 26), 96),
                new string((char)('A' + index % 26), 64)))
            .ToArray();
        var organized = items.Take(PlayniteLibraryPrivateState.MaximumOrganizedItems).ToArray();
        var groups = organized.Chunk(PlayniteLibraryPrivateState.MaximumVariantsPerGroup)
            .Select((members, index) => new PlayniteLibraryVariantGroup(
                "variant." + index.ToString("x20"),
                members.Select(item => item.SavedId).ToArray(),
                members[^1].SavedId)).ToArray();
        var state = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, items)
        {
            FavoriteSavedIds = organized.Select(item => item.SavedId).ToArray(),
            VariantGroups = groups,
            RecentSavedIds = items.Skip(PlayniteLibraryPrivateState.MaximumOrganizedItems)
                .Take(PlayniteLibraryPrivateState.MaximumRecentItems)
                .Reverse().Select(item => item.SavedId).ToArray(),
            ManualSavedIds = items.Skip(PlayniteLibraryPrivateState.MaximumOrganizedItems +
                    PlayniteLibraryPrivateState.MaximumRecentItems)
                .Take(PlayniteLibraryPrivateState.MaximumManualItems)
                .Select(item => item.SavedId).ToArray(),
            ExcludedSavedIds = items.Skip(PlayniteLibraryPrivateState.MaximumOrganizedItems +
                    PlayniteLibraryPrivateState.MaximumRecentItems +
                    PlayniteLibraryPrivateState.MaximumManualItems)
                .Take(PlayniteLibraryPrivateState.MaximumExcludedItems)
                .Select(item => item.SavedId).ToArray(),
            Categories = Enumerable.Range(0, PlayniteLibraryPrivateState.MaximumCategories)
                .Select(index => new PlayniteLibraryCategory(
                    "category." + index.ToString("x32"),
                    new string((char)('A' + index),
                        PlayniteLibraryPrivateState.MaximumCategoryNameLength),
                    items.Skip(index * 2).Take(2)
                        .Select(item => item.SavedId).ToArray()))
                .ToArray(),
            ProvenSources = Enumerable.Range(
                    0, PlayniteLibraryPrivateState.MaximumProvenSources)
                .Select(index => $"Source {index:D2} " + new string('S', 54))
                .ToArray(),
        };
        var normalizedState = PlayniteLibraryOrganizationPolicy.Normalize(state);
        var json = JsonSerializer.SerializeToUtf8Bytes(normalizedState);
        var baseBytes = JsonSerializer.SerializeToUtf8Bytes(state with { Categories = [] });

        Assert.IsLessThanOrEqualTo(64 * 1024, json.Length,
            $"Base={baseBytes.Length}, categories={json.Length - baseBytes.Length}");
        Assert.AreEqual(0, normalizedState.Categories.Count,
            "Over-budget categories were not reset atomically.");
        Assert.AreEqual(items.Length, normalizedState.Items.Count);
        Assert.AreEqual(PlayniteLibraryPrivateState.MaximumProvenSources,
            normalizedState.ProvenSources.Count,
            "Removing retired local recent history should retain a bounded source catalog when the normalized state fits.");
        var maximumSources = state.ProvenSources;
        var sourcesOnly = PlayniteLibraryOrganizationPolicy.Normalize(
            PlayniteLibraryPrivateState.Empty with { ProvenSources = maximumSources });
        Assert.AreEqual(PlayniteLibraryPrivateState.MaximumProvenSources,
            sourcesOnly.ProvenSources.Count);
        Assert.IsLessThanOrEqualTo(64 * 1024,
            JsonSerializer.SerializeToUtf8Bytes(sourcesOnly).Length);
        var invalidSources = PlayniteLibraryOrganizationPolicy.Normalize(state with
        {
            Categories = [],
            ProvenSources = Enumerable.Range(
                    0, PlayniteLibraryPrivateState.MaximumProvenSources + 1)
                .Select(index => $"Source {index:D2}").ToArray(),
        });
        Assert.AreEqual(0, invalidSources.ProvenSources.Count,
            "Invalid source evidence was not reset as one affected field.");
        Assert.AreEqual(items.Length, invalidSources.Items.Count,
            "Invalid source evidence reset unrelated organization state.");
        var validationOverflow = Enumerable.Range(
                0, PlayniteLibraryPrivateState.MaximumItems + 1)
            .Select(index => new PlayniteLibraryDisplayItem(
                $"saved-validation-{index:D4}", $"Game {index:D4}", "Local"))
            .ToArray();
        Assert.AreEqual(0, PlayniteLibraryOrganizationPolicy.Normalize(
            PlayniteLibraryPrivateState.Empty with { Items = validationOverflow }).Items.Count);
        var text = System.Text.Encoding.UTF8.GetString(json);
        Assert.IsFalse(text.Contains("AppId", StringComparison.Ordinal));
        Assert.IsFalse(text.Contains("Artwork", StringComparison.Ordinal));
    }

    [TestMethod, Timeout(30_000)]
    public async Task HideSurvivesRestartAndRestoreNeverAuthorizesLaunch()
    {
        var privateState = new WidgetTestPrivateState();
        var host = new FakeHost(3, privateState);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var first = PageNodes(widget, Snapshot(widget, 301).Root).First(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new("playnite-library.favorite", first.Id));
        await widget.OnActionAsync(new("playnite-library.hide", first.Id));
        await Bounded(widget.WhenLibraryIdleAsync(), "hidden library refresh");
        CollectionAssert.AreEqual(new[] { "saved-00000" },
            host.Authority.HiddenGameIds.ToArray());
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 302).Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen && node.Id == first.Id));
        var afterHide = Snapshot(widget, 3021);
        Assert.IsNotNull(afterHide.InitialFocusId);
        Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, afterHide.InitialFocusId);
        Assert.IsTrue(PageNodes(widget, afterHide.Root).Any(node => node.ActionId == PlayniteLibraryActions.DetailsOpen && node.IsDisabled is not true));
        await Background(widget);

        var restartedHost = new FakeHost(3, privateState);
        var restarted = Create(restartedHost);
        await Interactive(restarted);
        await Ready(restarted, restartedHost);
        Assert.IsFalse(PageNodes(restarted, Snapshot(restarted, 303).Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen && node.Id == first.Id));
        var retainedHome = restarted.Collection;
        var retainedQueryCount = restartedHost.Queries.Count;
        await restarted.OnActionAsync(new(
            "playnite-library.hidden.open", "playnite-library.hidden.open"));
        await Bounded(restarted.WhenLibraryIdleAsync(), "hidden route publication");
        await Bounded(restarted.WhenHiddenRowsIdleAsync(), "hidden row resolution");
        Assert.AreEqual(retainedQueryCount, restartedHost.Queries.Count,
            "Hidden must not issue a replacement provider query.");
        var hidden = PageNodes(restarted, Snapshot(restarted, 304).Root).Single(node =>
            node.ActionId == "playnite-library.restore");
        StringAssert.Contains(hidden.AccessibilityLabel!, "Hidden · Restore");
        await restarted.OnActionAsync(new WidgetActionEvent(
            "playnite-library.search.commit", "playnite-library.search")
            { CommittedText = "No such hidden game" });
        await Bounded(restarted.WhenLibraryIdleAsync(), "hidden query filter");
        Assert.AreEqual(retainedQueryCount, restartedHost.Queries.Count,
            "Hidden search must remain route-local and must not replace Home data.");
        Assert.IsTrue(PageNodes(restarted, Snapshot(restarted, 3041).Root).Any(node =>
            node.Id == "playnite-library.hidden.empty.action"));
        await restarted.OnActionAsync(new(
            "playnite-library.query.clear", "playnite-library.query.clear"));
        await Bounded(restarted.WhenLibraryIdleAsync(), "hidden query clear");
        Assert.AreEqual(retainedQueryCount, restartedHost.Queries.Count,
            "Clearing Hidden search must not replace Home data.");
        hidden = PageNodes(restarted, Snapshot(restarted, 3042).Root).Single(node =>
            node.ActionId == "playnite-library.restore");
        await restarted.OnActionAsync(new("playnite-library.launch", hidden.Id));
        Assert.AreEqual(0, restartedHost.Launches.Count,
            "A display-only hidden row must not authorize launch.");
        await restarted.OnActionAsync(new("playnite-library.restore", hidden.Id));
        Assert.AreEqual(0, restartedHost.Authority.HiddenGameIds.Count);
        CollectionAssert.AreEqual(new[] { "saved-00000" },
            restartedHost.Authority.FavoriteGameIds.ToArray());
        Assert.IsTrue(PageNodes(restarted, Snapshot(restarted, 305).Root).Any(node =>
            node.Id == "playnite-library.hidden.empty.action"));
        await restarted.OnActionAsync(new(
            "playnite-library.hidden.back", "playnite-library.hidden.empty.action"));
        var restoredLibrary = Snapshot(restarted, 306);
        Assert.IsGreaterThan(retainedHome.Revision, restarted.Collection.Revision,
            "Hidden B must refresh Home with the restored game.");
        Assert.IsTrue(PageNodes(restarted, restoredLibrary.Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen && node.Id == first.Id));
        await restarted.OnActionAsync(new(
            "playnite-library.refresh", "playnite-library.refresh"));
        await Bounded(restarted.WhenLibraryIdleAsync(), "restored Home refresh");
        Assert.IsTrue(PageNodes(restarted, Snapshot(restarted, 3061).Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen && node.Id == first.Id &&
            node.IsDisabled is not true));
        await Background(restarted);
    }

    [TestMethod, Timeout(30_000)]
    public async Task HiddenRestoreRetainsHomeUntilBackRefreshesIt()
    {
        var display = new PlayniteLibraryDisplayItem("saved-00000", "Game 00000", "Steam");
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [display])
        {
            ExcludedSavedIds = [display.SavedId],
        };
        var host = new FakeHost(2, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var readyCollection = widget.Collection;
        var queryCount = host.Queries.Count;

        await widget.OnActionAsync(new(
            "playnite-library.hidden.open", "playnite-library.hidden.open"));
        await Bounded(widget.WhenHiddenRowsIdleAsync(), "hidden row resolution");
        Assert.AreEqual(queryCount, host.Queries.Count,
            "Hidden must be projected without replacing the ready Home cursor.");
        Assert.AreEqual(readyCollection, widget.Collection);
        var hidden = PageNodes(widget, Snapshot(widget, 307).Root).Single(node =>
            node.ActionId == "playnite-library.restore");
        await widget.OnActionAsync(new("playnite-library.restore", hidden.Id));
        Assert.AreEqual(queryCount, host.Queries.Count,
            "Restore must update route-owned Hidden state without replacing Home data.");
        Assert.AreEqual(readyCollection, widget.Collection);
        Assert.IsTrue(PageNodes(widget, Snapshot(widget, 3071).Root).Any(node =>
            node.Id == "playnite-library.hidden.empty.action"));

        using var canceledRoute = new CancellationTokenSource();
        canceledRoute.Cancel();
        await widget.OnActionAsync(new(
            "playnite-library.hidden.back", "playnite-library.hidden.empty.action"),
            canceledRoute.Token);
        var current = Snapshot(widget, 308);
        Assert.IsGreaterThan(readyCollection.Revision, widget.Collection.Revision,
            "B must refresh Home after restoring a hidden game.");
        Assert.AreEqual(queryCount + 1, host.Queries.Count);
        Assert.IsTrue(PageNodes(widget, current.Root).Any(node =>
                node.ActionId == PlayniteLibraryActions.DetailsOpen &&
                (node.AccessibilityLabel ?? string.Empty).Contains(
                    display.DisplayName, StringComparison.Ordinal)),
            "Home activation must fetch the restored row through the provider.");
        Assert.IsNotNull(current.InitialFocusId);
        Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, current.InitialFocusId);

        await widget.OnActionAsync(new(
            "playnite-library.refresh", "playnite-library.refresh"));
        await Bounded(widget.WhenLibraryIdleAsync(), "restored Home refresh");
        var refreshed = Snapshot(widget, 309);
        var launch = PageNodes(widget, refreshed.Root).Single(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen &&
            (node.AccessibilityLabel ?? string.Empty).Contains(
                display.DisplayName, StringComparison.Ordinal));
        Assert.IsTrue(launch.IsDisabled is not true);

        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task MissingAndReplacementRowsRemainIndependentFromHiddenIdentity()
    {
        var hidden = new PlayniteLibraryDisplayItem("saved-00000", "Shared title", "Steam");
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [hidden])
        {
            ExcludedSavedIds = [hidden.SavedId],
        };
        var privateState = new WidgetTestPrivateState(JsonSerializer.Serialize(persisted), 1);
        var host = new FakeHost(1, privateState)
        {
            ItemFactory = _ => WithPresentation(Item(1), displayName: hidden.DisplayName),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var library = PageNodes(widget, Snapshot(widget, 311).Root).Where(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();
        Assert.AreEqual(1, library.Length);
        StringAssert.Contains(library[0].AccessibilityLabel!, hidden.DisplayName);
        await widget.OnActionAsync(new(
            "playnite-library.hidden.open", "playnite-library.hidden.open"));
        await Bounded(widget.WhenHiddenRowsIdleAsync(), "missing hidden route");
        CollectionAssert.AreEqual(new[] { hidden.SavedId }, host.ResolveRequests.Single().ToArray(),
            "Hidden must resolve the saved identity rather than match the replacement by title.");
        var missingHidden = Snapshot(widget, 312);
        Assert.IsFalse(PageNodes(widget, missingHidden.Root).Any(node =>
            node.ActionId == "playnite-library.restore"),
            "Cached hidden metadata must not recreate a row absent from the current provider query.");
        CollectionAssert.Contains(host.Authority.HiddenGameIds.ToArray(), hidden.SavedId,
            "A replacement with the same display title must not clear the original hidden identity.");
        Assert.IsFalse(host.Authority.HiddenGameIds.Contains("saved-00001", StringComparer.Ordinal),
            "The replacement must not inherit hidden state by display title.");
        await Background(widget);

        var reclassifiedHost = new FakeHost(1, privateState)
        {
            ItemFactory = _ => WithPresentation(
                Item(0), kind: WidgetAppLibraryKind.Application),
        };
        var reclassified = Create(reclassifiedHost);
        await Interactive(reclassified);
        await Ready(reclassified, reclassifiedHost);
        Assert.IsFalse(PageNodes(reclassified, Snapshot(reclassified, 313).Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen));
        await reclassified.OnActionAsync(new(
            "playnite-library.hidden.open", "playnite-library.hidden.open"));
        await Bounded(reclassified.WhenHiddenRowsIdleAsync(), "reclassified hidden route");
        var reclassifiedHidden = Snapshot(reclassified, 314);
        Assert.IsFalse(PageNodes(reclassified, reclassifiedHidden.Root).Any(node =>
            node.ActionId is "playnite-library.restore" or "playnite-library.launch"),
            "A current non-game must not inherit a cached game's hidden presentation or launch authority.");
        CollectionAssert.Contains(reclassifiedHost.Authority.HiddenGameIds.ToArray(), hidden.SavedId);
        await Background(reclassified);
    }

    [TestMethod]
    public async Task HiddenBoundAndCasReplayPreserveConcurrentOrganization()
    {
        var displays = Enumerable.Range(0, PlayniteLibraryPrivateState.MaximumExcludedItems + 2)
            .Select(index => new PlayniteLibraryDisplayItem(
                $"saved-{index:D5}", $"Game {index}", "Steam"))
            .ToArray();
        var state = PlayniteLibraryPrivateState.Empty;
        for (var index = 0; index < PlayniteLibraryPrivateState.MaximumExcludedItems; index++)
        {
            var mutation = PlayniteLibraryOrganizationPolicy.SetExcluded(
                state, displays[index], excluded: true);
            Assert.IsTrue(mutation.Accepted);
            state = mutation.State;
        }
        var overflow = PlayniteLibraryOrganizationPolicy.SetExcluded(
            state, displays[^1], excluded: true);
        Assert.IsFalse(overflow.Accepted);
        Assert.AreEqual(PlayniteLibraryPrivateState.MaximumExcludedItems,
            overflow.State.ExcludedSavedIds.Count);

        var concurrent = state with
        {
            Items = [displays[^2], .. state.Items],
            FavoriteSavedIds = [displays[^2].SavedId],
            VariantGroups =
            [
                new(PlayniteLibraryIdentity.GroupId(
                        displays[^2].SavedId, displays[31].SavedId),
                    [displays[^2].SavedId, displays[31].SavedId],
                    displays[^2].SavedId),
            ],
            RecentSavedIds = [displays[^2].SavedId],
            ManualSavedIds = [displays[^2].SavedId],
        };
        PlayniteLibraryPrivateState? written = null;
        var attempts = 0;
        var restored = displays[0];
        var result = await PlayniteLibraryStateStore.SaveAsync(
            current => PlayniteLibraryOrganizationPolicy.SetExcluded(
                current, restored, excluded: false),
            (candidate, _, _) =>
            {
                if (attempts++ == 0)
                    return ValueTask.FromException<WidgetPrivateStateMutation>(
                        new WidgetCapabilityException("state_conflict", "fixture"));
                written = candidate;
                return ValueTask.FromResult(new WidgetPrivateStateMutation(3));
            },
            _ => ValueTask.FromResult(new WidgetPrivateStateValue<PlayniteLibraryPrivateState>(
                true, concurrent, 2)), state, 1, CancellationToken.None);
        Assert.IsTrue(result.Saved);
        Assert.IsFalse(written!.ExcludedSavedIds.Contains(restored.SavedId));
        Assert.AreEqual(PlayniteLibraryPrivateState.MaximumExcludedItems - 1,
            written.ExcludedSavedIds.Count);
        CollectionAssert.AreEqual(new[] { displays[^2].SavedId },
            written.FavoriteSavedIds.ToArray());
        Assert.AreEqual(0, written.RecentSavedIds.Count,
            "CAS replay must drain retired widget-local recent history.");
        CollectionAssert.AreEqual(new[] { displays[^2].SavedId },
            written.ManualSavedIds.ToArray());
        Assert.AreEqual(displays[^2].SavedId,
            written.VariantGroups.Single().PreferredSavedId);

        await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await PlayniteLibraryStateStore.SaveAsync(
                current => PlayniteLibraryOrganizationPolicy.SetExcluded(
                    current, displays[1], excluded: false),
                (_, _, _) => ValueTask.FromException<WidgetPrivateStateMutation>(
                    new IOException("fixture")),
                _ => ValueTask.FromResult(new WidgetPrivateStateValue<PlayniteLibraryPrivateState>(
                    true, state, 1)), state, 1, CancellationToken.None));
        Assert.IsTrue(state.ExcludedSavedIds.Contains(displays[1].SavedId));
    }

    [TestMethod, Timeout(30_000)]
    public async Task FavoritesPersistWhileVariantActionsRemainUnpublished()
    {
        var state = new WidgetTestPrivateState();
        var host = new FakeHost(2, state)
        {
            ItemFactory = index => WithPresentation(Item(index), displayName: "Shared title"),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var tiles = PageNodes(widget, Snapshot(widget, 10).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();

        await widget.OnActionAsync(new("playnite-library.favorite", tiles[0].Id));
        await widget.OnActionAsync(new("playnite-library.variant", tiles[0].Id));
        await widget.OnActionAsync(new("playnite-library.variant", tiles[1].Id));
        await widget.OnActionAsync(new("playnite-library.prefer", tiles[1].Id));
        Assert.IsTrue(host.Authority.FavoriteGameIds.Contains("saved-00000"));
        Assert.AreEqual(0, widget.Organization.VariantGroups.Count);
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 10).Root).Any(node =>
            node.ActionId is "playnite-library.variant" or "playnite-library.prefer"));
        await Background(widget);

        var missingHost = new FakeHost(0, state);
        var missing = Create(missingHost);
        await Interactive(missing);
        await Ready(missing, missingHost);
        var missingSnapshot = Snapshot(missing, 11);
        Assert.IsFalse(PageNodes(missing, missingSnapshot.Root).Any(node =>
            (node.AccessibilityLabel ?? string.Empty).Contains(
                "variant", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(0, missing.Organization.VariantGroups.Count);
        await Background(missing);

        var restoredHost = new FakeHost(2, state);
        var restored = Create(restoredHost);
        await Interactive(restored);
        await Ready(restored, restoredHost);
        Assert.IsFalse(PageNodes(restored, Snapshot(restored, 12).Root).Any(node =>
            node.ActionId is "playnite-library.variant" or "playnite-library.prefer"));
        var restoredTiles = PageNodes(restored, Snapshot(restored, 13).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();
        await restored.OnActionAsync(new("playnite-library.variant", restoredTiles[0].Id));
        await restored.OnActionAsync(new("playnite-library.prefer", restoredTiles[1].Id));
        Assert.AreEqual(0, restored.Organization.VariantGroups.Count);
        Assert.IsTrue(restoredHost.Authority.FavoriteGameIds.Contains("saved-00000"));
        await restored.OnActionAsync(new(
            "playnite-library.organization.reset", "playnite-library.organization.reset"));
        Assert.IsTrue(restoredHost.Authority.FavoriteGameIds.Contains("saved-00000"));
        Assert.IsTrue(PageNodes(restored, Snapshot(restored, 14).Root).Any(node =>
            node.ActionId == PlayniteLibraryActions.DetailsOpen &&
            (node.AccessibilityLabel ?? string.Empty).Contains(
                "Favorite", StringComparison.Ordinal)));
        await Background(restored);
    }

    [TestMethod]
    public async Task CasConflictReappliesOnlyRequestedFavoriteDelta()
    {
        var a = new PlayniteLibraryDisplayItem("saved-a", "A", "Steam");
        var b = new PlayniteLibraryDisplayItem("saved-b", "B", "Steam");
        var c = new PlayniteLibraryDisplayItem("saved-c", "C", "Windows");
        var d = new PlayniteLibraryDisplayItem("saved-d", "D", "Windows");
        var baseline = new PlayniteLibraryPrivateState(PlayniteLibraryPrivateState.CurrentVersion,
            [a, b, c, d])
        {
            FavoriteSavedIds = [a.SavedId],
        };
        var latest = baseline with
        {
            FavoriteSavedIds = [a.SavedId, c.SavedId],
            VariantGroups =
            [
                new(PlayniteLibraryIdentity.GroupId(c.SavedId, d.SavedId),
                    [c.SavedId, d.SavedId], d.SavedId),
            ],
        };
        PlayniteLibraryPrivateState? written = null;
        var writes = 0;

        var result = await PlayniteLibraryStateStore.SaveAsync(
            state => PlayniteLibraryOrganizationPolicy.SetFavorite(state, b, favorite: true),
            (state, _, _) =>
            {
                if (writes++ == 0)
                    return ValueTask.FromException<WidgetPrivateStateMutation>(
                        new WidgetCapabilityException("state_conflict", "conflict"));
                written = state;
                return ValueTask.FromResult(new WidgetPrivateStateMutation(3));
            },
            _ => ValueTask.FromResult(new WidgetPrivateStateValue<PlayniteLibraryPrivateState>(
                true, latest, 2)),
            baseline, 1, CancellationToken.None);

        Assert.IsTrue(result.Saved);
        CollectionAssert.AreEqual(
            new[] { a.SavedId, c.SavedId, b.SavedId },
            written!.FavoriteSavedIds.ToArray());
        Assert.AreEqual(1, written.VariantGroups.Count);
        CollectionAssert.AreEqual(new[] { c.SavedId, d.SavedId },
            written.VariantGroups[0].SavedIds.ToArray());
    }

    [TestMethod]
    public void SourceRevisionReplacementUsesOnlyExactSavedIdentity()
    {
        var old = new PlayniteLibraryDisplayItem("saved-a", "Old title", "Steam");
        var state = new PlayniteLibraryPrivateState(PlayniteLibraryPrivateState.CurrentVersion, [old])
        {
            FavoriteSavedIds = [old.SavedId],
        };
        var sameIdentity = PlayniteLibraryItem.From(InstalledItem(
            "app-new", old.SavedId, "Updated title", WidgetAppLibraryKind.Game,
            "source-steam", "Steam"));
        var refreshed = PlayniteLibraryOrganizationPolicy.ProjectPage(state, [sameIdentity]);
        Assert.AreEqual("Updated title",
            refreshed.Items.Single(item => item.SavedId == old.SavedId).DisplayName);
        Assert.IsTrue(refreshed.FavoriteSavedIds.Contains(old.SavedId));

        var replacement = PlayniteLibraryItem.From(InstalledItem(
            "app-replacement", "saved-replacement", "Updated title",
            WidgetAppLibraryKind.Game, "source-steam", "Steam"));
        var replaced = PlayniteLibraryOrganizationPolicy.ProjectPage(refreshed, [replacement]);
        Assert.IsTrue(replaced.FavoriteSavedIds.Contains(old.SavedId));
        Assert.IsFalse(replaced.FavoriteSavedIds.Contains("saved-replacement"));
        Assert.IsTrue(replaced.Items.Any(item => item.SavedId == old.SavedId));
        Assert.IsTrue(replaced.Items.Any(item => item.SavedId == "saved-replacement"));
    }

    [TestMethod, Timeout(30_000)]
    public async Task IncompatibleStateResetsWholeSchemaBeforeReconciliation()
    {
        var legacyJson = """
            {"Version":4,"Items":[{"SavedId":"saved-stale","DisplayName":"Stale","SourceAttribution":"Old"}],"FavoriteSavedIds":["saved-stale"],"RecentSavedIds":["saved-stale"],"ManualSavedIds":["saved-stale"],"ExcludedSavedIds":["saved-stale"]}
            """;
        var state = new WidgetTestPrivateState(legacyJson, 1);
        var page = new TaskCompletionSource<WidgetAppLibraryPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeHost(1, state)
        {
            QueryHandler = (_, token) => new(page.Task.WaitAsync(token)),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Bounded(host.FirstQueryStarted.Task, "legacy reset query admission");
        await Bounded(widget.WhenWarmStateIdleAsync(), "legacy whole-state reset");

        var reset = JsonSerializer.Deserialize<PlayniteLibraryPrivateState>(state.Json!);
        Assert.AreEqual(PlayniteLibraryPrivateState.CurrentVersion, reset!.Version);
        Assert.AreEqual(0, reset.Items.Count);
        Assert.AreEqual(0, reset.FavoriteSavedIds.Count);
        Assert.AreEqual(0, reset.RecentSavedIds.Count);
        Assert.AreEqual(0, reset.ManualSavedIds.Count);
        Assert.AreEqual(0, reset.ExcludedSavedIds.Count);
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 13).Root).Any(node =>
            (node.Text ?? string.Empty).Contains("Stale", StringComparison.Ordinal)));

        page.SetResult(new([Item(0)], null, null, "revision-1"));
        await Bounded(widget.WhenLibraryIdleAsync(), "authoritative reconciliation");

        Assert.AreEqual(PlayniteLibraryPrivateState.CurrentVersion, widget.Organization.Version);
        Assert.IsFalse(widget.Organization.Items.Any(item => item.SavedId == "saved-stale"));
        Assert.AreEqual(0, widget.Organization.FavoriteSavedIds.Count);
        Assert.AreEqual(0, widget.Organization.VariantGroups.Count);
        Assert.AreEqual(0, widget.Organization.RecentSavedIds.Count);
        Assert.AreEqual(0, widget.Organization.ManualSavedIds.Count);
        Assert.AreEqual(0, widget.Organization.ExcludedSavedIds.Count);
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 14).Root).Any(node =>
            (node.Text ?? string.Empty).Contains("Stale", StringComparison.Ordinal)));
        await Background(widget);
    }

    [TestMethod]
    public async Task FailedPersistenceLeavesCommittedOrganizationUnchanged()
    {
        var display = new PlayniteLibraryDisplayItem("saved-a", "A", "Steam");
        var baseline = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [display]);
        await Assert.ThrowsExactlyAsync<IOException>(async () =>
            await PlayniteLibraryStateStore.SaveAsync(
                state => PlayniteLibraryOrganizationPolicy.SetFavorite(
                    state, display, favorite: true),
                (_, _, _) => ValueTask.FromException<WidgetPrivateStateMutation>(
                    new IOException("fixture")),
                _ => ValueTask.FromResult(new WidgetPrivateStateValue<PlayniteLibraryPrivateState>(
                    true, baseline, 1)),
                baseline, 1, CancellationToken.None));
        Assert.AreEqual(0, baseline.FavoriteSavedIds.Count);
    }






    [TestMethod, Timeout(30_000)]
    public async Task LegacyRecentIdsDoNotInfluenceThePlayniteRecentlyPlayedQuery()
    {
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion,
            [
                new("saved-00100", "Legacy launch", "Steam"),
                new("saved-00101", "Second game", "Steam"),
            ])
        {
            FavoriteSavedIds = ["saved-00100"],
            RecentSavedIds = ["saved-00100"],
            ExcludedSavedIds = ["saved-00101"],
            VariantGroups = [new(PlayniteLibraryIdentity.GroupId(
                "saved-00100", "saved-00101"),
                ["saved-00100", "saved-00101"], "saved-00100")],
            Categories = [new(PlayniteLibraryCategoryPolicy.NewId(), "Keep",
                ["saved-00100"])],
            TitleOverrides = [new("saved-00100", "Renamed")],
            ProvenSources = ["Steam"],
        };
        var concurrentItem = new PlayniteLibraryDisplayItem(
            "saved-00102", "Concurrent game", "GOG");
        var concurrent = persisted with
        {
            Items = persisted.Items.Concat([concurrentItem]).ToArray(),
            FavoriteSavedIds = ["saved-00100", concurrentItem.SavedId],
            Categories = persisted.Categories.Concat([
                new PlayniteLibraryCategory(PlayniteLibraryCategoryPolicy.NewId(),
                    "Concurrent", [concurrentItem.SavedId]),
            ]).ToArray(),
            TitleOverrides = persisted.TitleOverrides.Concat([
                new PlayniteLibraryTitleOverride(concurrentItem.SavedId,
                    "Concurrent title"),
            ]).ToArray(),
            ProvenSources = ["Steam", "GOG"],
        };
        var host = new FakeHost(256, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        host.SourceObservations =
        [
            new("source-steam", "Steam", WidgetAppLibrarySourceHealth.Healthy,
                1, "connected"),
            new("source-gog", "GOG", WidgetAppLibrarySourceHealth.Healthy,
                1, "connected"),
            new("source-windows", "Windows", WidgetAppLibrarySourceHealth.Healthy,
                1, "connected"),
        ];
        var migrationWrites = 0;
        host.StateWriteHandler = (request, token) =>
        {
            if (migrationWrites++ == 0)
            {
                host.State.SimulateExternalWriteJson(JsonSerializer.Serialize(
                    concurrent));
                return ValueTask.FromException<WidgetPrivateStateTransportMutation>(
                    new WidgetCapabilityException("state_conflict", "fixture"));
            }
            return host.WriteState(request, token);
        };
        host.ItemFactory = index => WithLastPlayed(Item(index),
            index == 100 ? 10_000 : null);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var migrated = JsonSerializer.Deserialize<PlayniteLibraryPrivateState>(
            host.State.Json!)!;
        Assert.IsGreaterThanOrEqualTo(2, migrationWrites,
            "Warm migration must re-read and retry one exact-revision conflict.");
        Assert.AreEqual(0, migrated.RecentSavedIds.Count);
        CollectionAssert.AreEqual(new[] { "saved-00100", concurrentItem.SavedId },
            migrated.FavoriteSavedIds.ToArray());
        Assert.AreEqual(0, migrated.ManualSavedIds.Count);
        CollectionAssert.AreEqual(new[] { "saved-00101" },
            migrated.ExcludedSavedIds.ToArray());
        CollectionAssert.AreEquivalent(new[] { "Keep", "Concurrent" },
            migrated.Categories.Select(category => category.Name).ToArray());
        Assert.AreEqual("Concurrent title", migrated.TitleOverrides.Single(value =>
            value.SavedId == concurrentItem.SavedId).Title);
        Assert.IsTrue(migrated.Items.Any(item =>
            item.SavedId == concurrentItem.SavedId &&
            item.DisplayName == host.ItemFactory(102).Presentation.DisplayName &&
            item.SourceAttribution == host.ItemFactory(102).Presentation.Source.DisplayName));
        CollectionAssert.Contains(migrated.ProvenSources.ToArray(), "Steam");
        CollectionAssert.Contains(migrated.ProvenSources.ToArray(), "GOG");
        var laterId = PlayniteLibraryIdentity.FocusId(
            "grid", PlayniteLibraryIdentity.Key("saved-00100"));
        await widget.OnActionAsync(new(
            "playnite-library.filter.recent", "playnite-library.filter.recent"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Playnite recently played query");
        Assert.AreEqual(PlayniteLibraryQueryScope.RecentlyPlayed,
            host.QueryContexts[^1].Scope);
        Assert.AreEqual(0, host.Queries[^1].Query.FavoriteSavedIds.Count,
            "Legacy widget-local RecentSavedIds must not become a provider subset.");
        Assert.AreEqual(laterId, BrowseNodes(widget)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).Id);
        await Background(widget);
    }


    [TestMethod]
    public async Task ManualCasReplayPreservesFavoritesAndDrainsLegacyRecentIds()
    {
        var a = new PlayniteLibraryDisplayItem("saved-a", "A", "Steam");
        var b = new PlayniteLibraryDisplayItem("saved-b", "B", "Windows");
        var c = new PlayniteLibraryDisplayItem("saved-c", "C", "Xbox");
        var baseline = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [a, b])
        {
            FavoriteSavedIds = [a.SavedId],
            RecentSavedIds = [b.SavedId],
        };
        var latest = baseline with
        {
            Items = [c, a, b],
            RecentSavedIds = [c.SavedId, b.SavedId],
        };
        PlayniteLibraryPrivateState? written = null;
        var attempt = 0;
        await PlayniteLibraryStateStore.SaveAsync(
            state => PlayniteLibraryOrganizationPolicy.SetManual(state, a, true),
            (value, _, _) =>
            {
                if (attempt++ == 0)
                    return ValueTask.FromException<WidgetPrivateStateMutation>(
                        new WidgetCapabilityException("state_conflict", "fixture"));
                written = value;
                return ValueTask.FromResult(new WidgetPrivateStateMutation(3));
            },
            _ => ValueTask.FromResult(new WidgetPrivateStateValue<PlayniteLibraryPrivateState>(
                true, latest, 2)), baseline, 1, CancellationToken.None);

        CollectionAssert.AreEqual(new[] { a.SavedId }, written!.ManualSavedIds.ToArray());
        CollectionAssert.AreEqual(new[] { a.SavedId }, written.FavoriteSavedIds.ToArray());
        Assert.AreEqual(0, written.RecentSavedIds.Count);
    }


    [TestMethod, Timeout(30_000)]
    public async Task RunningGameConfirmationUsesTheCurrentPromptAndTheOriginalTarget()
    {
        var host = new FakeHost(1);
        var widget = Create(host, out var application);
        var token = Guid.NewGuid().ToString("N");
        var launches = new List<string>();
        application.GuardedLaunch = (app, approval) =>
        {
            if (approval is null) return new(new(WidgetAppLaunchObservationState.Ended, false, false),
                Conflict: new(token, "Running game", 1));
            Assert.AreEqual(token, approval);
            launches.Add(app);
            return new(new(WidgetAppLaunchObservationState.RequestAccepted, false, false));
        };
        await Interactive(widget);
        await Ready(widget, host);
        var tile = PageNodes(widget, Snapshot(widget, 2).Root).Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.Launch, tile.Id));
        var original = Snapshot(widget, 3);
        var cancel = Nodes(original.Root).Single(node => node.ActionId?.EndsWith(".cancel") == true);
        var stale = Nodes(original.Root).Single(node => node.ActionId?.EndsWith(".confirm") == true);
        await widget.OnActionAsync(new(cancel.ActionId!, cancel.Id));
        Assert.AreEqual(0, launches.Count);
        await widget.OnActionAsync(new(PlayniteLibraryActions.Launch, tile.Id));
        await widget.OnActionAsync(new(stale.ActionId!, stale.Id));
        Assert.AreEqual(0, launches.Count);
        var confirm = Nodes(Snapshot(widget, 4).Root).Single(node => node.ActionId?.EndsWith(".confirm") == true);
        await widget.OnActionAsync(new(confirm.ActionId!, confirm.Id));
        await widget.OnActionAsync(new(confirm.ActionId!, confirm.Id));
        Assert.AreEqual(1, launches.Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task ExactLaunchRevalidatesSavedIdentity()
    {
        var host = new FakeHost(1)
        {
            ResolveHandler = request =>
                [Item(0) with { AppId = "app-current" }],
            LaunchHandler = (_, _) => ValueTask.FromResult(new WidgetAppLaunchObservation(
                WidgetAppLaunchObservationState.LauncherStarted, false, false)),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var tile = PageNodes(widget, widget.RenderSnapshot("launcher.test", 2).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);

        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));

        CollectionAssert.AreEqual(new[] { "saved-00000" }, host.ResolveRequests[^1].ToArray());
        CollectionAssert.AreEqual(new[] { "app-current" }, host.Launches.ToArray());
        Assert.AreEqual(0, widget.Organization.RecentSavedIds.Count,
            "A launch must not create widget-local recent history.");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task AcceptedLaunchDoesNotMutatePlayniteRecentlyPlayedAuthority()
    {
        var host = new FakeHost(4)
        {
            ItemFactory = index => WithLastPlayed(Item(index), index switch
            {
                0 => 1_000,
                2 => 3_000,
                3 => 3_000,
                _ => null,
            }),
            LaunchHandler = (_, _) => ValueTask.FromResult(new WidgetAppLaunchObservation(
                WidgetAppLaunchObservationState.LauncherStarted, false, false)),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);

        var neverPlayed = PlayniteLibraryIdentity.FocusId("grid",
            PlayniteLibraryIdentity.Key("saved-00001"));
        await widget.OnActionAsync(new("playnite-library.launch", neverPlayed));
        Assert.AreEqual(0, widget.Organization.RecentSavedIds.Count);

        await widget.OnActionAsync(new("playnite-library.filter.recent",
            "playnite-library.filter.recent"));
        await Bounded(widget.WhenLibraryIdleAsync(), "recent collection reload");
        CollectionAssert.AreEqual(
            new[] { 2, 3, 0 }.Select(index => PlayniteLibraryIdentity.FocusId(
                "grid", PlayniteLibraryIdentity.Key($"saved-{index:D5}"))).ToArray(),
            BrowseNodes(widget)
                .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen)
                .Select(node => node.Id).ToArray(),
            "Recently played must use provider activity order and exclude the local launch.");
        Assert.AreEqual(PlayniteLibraryQueryScope.RecentlyPlayed,
            host.QueryContexts[^1].Scope);
        Assert.AreEqual(0, host.Queries[^1].Query.FavoriteSavedIds.Count);

        await widget.OnActionAsync(new("playnite-library.filter.recent",
            "playnite-library.filter.recent"));
        await Bounded(widget.WhenLibraryIdleAsync(), "all collection reload");
        Assert.AreEqual(0, host.Queries[^1].Query.FavoriteSavedIds.Count);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task LaunchNeverPromotesAnItemIntoTheRecentlyPlayedResult()
    {
        const string artwork = "library.art.0123456789abcdef0123456789abcdef";
        var host = new FakeHost(3)
        {
            ItemFactory = index => WithLastPlayed(WithPresentation(Item(index),
                displayName: $"Current game {index}", source: "Current catalog",
                artworkHandle: artwork), index == 0 ? 1_000 : null),
            LaunchHandler = (_, _) => ValueTask.FromResult(new WidgetAppLaunchObservation(
                WidgetAppLaunchObservationState.LauncherStarted, false, false)),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var launchedId = PlayniteLibraryIdentity.FocusId(
            "grid", PlayniteLibraryIdentity.Key("saved-00001"));
        await widget.OnActionAsync(new("playnite-library.launch", launchedId));
        await widget.OnActionAsync(new(
            "playnite-library.filter.recent", "playnite-library.filter.recent"));
        await Bounded(widget.WhenLibraryIdleAsync(), "provider recent reload");
        var launchTiles = BrowseNodes(widget)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();
        Assert.AreEqual(1, launchTiles.Length);
        Assert.AreEqual(PlayniteLibraryIdentity.FocusId("grid",
            PlayniteLibraryIdentity.Key("saved-00000")), launchTiles[0].Id);
        Assert.IsFalse(launchTiles.Any(node => node.Id == launchedId),
            "A local launch cannot manufacture Playnite last-activity authority.");
        Assert.AreEqual(0, widget.Organization.RecentSavedIds.Count);
        await Background(widget);
    }





    [TestMethod, Timeout(30_000)]
    [DataRow("credential_missing", "Set up connection")]
    [DataRow("authentication_required", "Update token")]
    public async Task CredentialFailureOffersDirectSetupAndReturnsToLibrary(string code, string actionLabel)
    {
        var host = new FakeHost(1)
        {
            QueryHandler = (_, _) => ValueTask.FromException<WidgetAppLibraryPage>(
                new WidgetCapabilityException(code, "private credential detail")),
        };
        var connection = new FakeConnectionClient
        {
            AllowCredentialMutation = true,
            Result = new(code == "credential_missing" ? PlayniteBridgeConnectionKind.NotConfigured :
                PlayniteBridgeConnectionKind.AuthenticationRequired, code),
        };
        var widget = Create(host, TimeProvider.System, connection);
        await Interactive(widget);
        await Bounded(widget.WhenLibraryIdleAsync(), "credential failure");
        var home = Snapshot(widget, 90_100);
        var setup = PageNodes(widget, home.Root).Single(node => node.Id == "playnite-library.connection-required.action");
        Assert.AreEqual(actionLabel, setup.Text);
        Assert.AreEqual(LauncherWidget.PlayniteOpenActionId, setup.ActionId);
        Assert.AreEqual(setup.Id, home.InitialFocusId);
        Assert.IsTrue(PageNodes(widget, home.Root).Any(node => (node.Text ?? "").Contains("WidgetRail for Playnite", StringComparison.Ordinal)));
        Assert.IsFalse(PageNodes(widget, home.Root).Any(node => node.ActionId == PlayniteLibraryActions.Retry));
        Assert.IsFalse(Encoding.UTF8.GetString(SnapshotJson.Serialize(home)).Contains("private credential detail", StringComparison.Ordinal));
        Assert.AreEqual(0, connection.ProbeCalls, "Rendering setup should not add a connection probe.");

        await widget.OnActionAsync(new(setup.ActionId!, setup.Id));
        var entry = Snapshot(widget, 90_101);
        Assert.IsTrue(PageNodes(widget, entry.Root).Any(node => node.Id == "playnite-library.playnite.token"));
        Assert.AreEqual(1, connection.ProbeCalls);
        connection.Result = new(PlayniteBridgeConnectionKind.Connected, "connected");
        host.QueryHandler = null;
        await widget.OnActionAsync(new(LauncherWidget.PlayniteSaveActionId, "playnite-library.playnite.token")
            { CommittedText = "fixture-token" });
        Assert.AreEqual(1, connection.SaveCalls);
        await widget.OnActionAsync(new(LauncherWidget.PlayniteBackActionId, LauncherWidget.PlayniteBackActionId));
        await Bounded(widget.WhenLibraryIdleAsync(), "library after setup");
        Assert.AreEqual(WidgetPagedResourceStatus.Ready, widget.Collection.Status);
        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 90_102).Root).Any(node => node.Id == setup.Id));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task PermissionDeniedIsNotRenderedAsEmptyOrOffline()
    {
        var host = new FakeHost(0)
        {
            QueryHandler = (_, _) => ValueTask.FromException<WidgetAppLibraryPage>(
                new WidgetCapabilityException("permission_denied", "private")),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Bounded(widget.WhenLibraryIdleAsync(), "permission-denied load");
        var denied = Snapshot(widget, 653);
        Assert.IsTrue(PageNodes(widget, denied.Root).Any(node =>
            (node.Text ?? string.Empty).Contains("permission denied",
                StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(PageNodes(widget, denied.Root).Any(node =>
            node.ActionId == "playnite-library.retry"));
        Assert.IsFalse(PageNodes(widget, denied.Root).Any(node => node.Id == "playnite-library.empty"));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task CasReplayDrainsLegacyRecentIdsWithoutLosingOrganization()
    {
        var a = new PlayniteLibraryDisplayItem("saved-a", "A", "Steam");
        var b = new PlayniteLibraryDisplayItem("saved-b", "B", "Steam");
        var c = new PlayniteLibraryDisplayItem("saved-c", "C", "Windows");
        var d = new PlayniteLibraryDisplayItem("saved-d", "D", "Windows");
        var e = new PlayniteLibraryDisplayItem("saved-e", "E", "Xbox");
        var baseline = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [a, b, c, d])
        {
            FavoriteSavedIds = [c.SavedId],
            VariantGroups =
            [
                new(PlayniteLibraryIdentity.GroupId(c.SavedId, d.SavedId),
                    [c.SavedId, d.SavedId], d.SavedId),
            ],
            RecentSavedIds = [a.SavedId, b.SavedId],
        };
        var latest = baseline with
        {
            Items = [e, a, b, c, d],
            RecentSavedIds = [e.SavedId, a.SavedId, b.SavedId],
        };
        PlayniteLibraryPrivateState? written = null;
        var attempts = 0;

        var result = await PlayniteLibraryStateStore.SaveAsync(
            state => PlayniteLibraryOrganizationPolicy.SetManual(state, b, true),
            (state, _, _) =>
            {
                if (attempts++ == 0)
                    return ValueTask.FromException<WidgetPrivateStateMutation>(
                        new WidgetCapabilityException("state_conflict", "fixture"));
                written = state;
                return ValueTask.FromResult(new WidgetPrivateStateMutation(3));
            },
            _ => ValueTask.FromResult(new WidgetPrivateStateValue<PlayniteLibraryPrivateState>(
                true, latest, 2)), baseline, 1, CancellationToken.None);

        Assert.IsTrue(result.Saved);
        Assert.AreEqual(0, written!.RecentSavedIds.Count);
        CollectionAssert.AreEqual(new[] { b.SavedId },
            written.ManualSavedIds.ToArray());
        CollectionAssert.AreEqual(new[] { c.SavedId },
            written.FavoriteSavedIds.ToArray());
        Assert.AreEqual(d.SavedId, written.VariantGroups.Single().PreferredSavedId);
    }

    [TestMethod, Timeout(30_000)]
    public async Task LegacyRecentHistoryIsNotPublishedOrUsedAsQueryAuthority()
    {
        var persisted = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion,
            [new("saved-00000", "Game 00000", "Steam")])
        {
            FavoriteSavedIds = ["saved-00000"],
            RecentSavedIds = ["saved-00000"],
        };
        var host = new FakeHost(2, new WidgetTestPrivateState(
            JsonSerializer.Serialize(persisted), 1));
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var home = Snapshot(widget, 63);
        Assert.IsFalse(PageNodes(widget, home.Root).Any(node =>
                node.ActionId == "playnite-library.recent.clear"),
            "The widget-local recent-history action must not be published.");
        await widget.OnActionAsync(new("playnite-library.filter.recent",
            "playnite-library.library.menu"));
        await Bounded(widget.WhenLibraryIdleAsync(), "Playnite recent query");
        Assert.AreEqual(PlayniteLibraryQueryScope.RecentlyPlayed,
            host.QueryContexts[^1].Scope);
        Assert.AreEqual(0, host.Queries[^1].Query.FavoriteSavedIds.Count,
            "Legacy RecentSavedIds must not be sent as query authority.");
        CollectionAssert.AreEqual(new[] { "saved-00000" },
            host.Authority.FavoriteGameIds.ToArray(),
            "Retiring local recent history must not disturb Playnite favorites.");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task FailedStaleAndCanceledLaunchesNeverRecordRecentHistory()
    {
        var missing = new FakeHost(1) { ResolveHandler = _ => [] };
        var missingWidget = Create(missing);
        await Interactive(missingWidget);
        await Ready(missingWidget, missing);
        var missingTile = PageNodes(missingWidget, Snapshot(missingWidget, 61).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await missingWidget.OnActionAsync(new("playnite-library.launch", missingTile.Id));
        Assert.AreEqual(0, missingWidget.Organization.RecentSavedIds.Count);
        await Background(missingWidget);

        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<WidgetAppLaunchObservation>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var stale = new FakeHost(1)
        {
            LaunchHandler = (_, _) =>
            {
                admitted.TrySetResult();
                return new ValueTask<WidgetAppLaunchObservation>(release.Task);
            },
        };
        var staleWidget = Create(stale);
        await Interactive(staleWidget);
        await Ready(staleWidget, stale);
        var staleTile = PageNodes(staleWidget, Snapshot(staleWidget, 62).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        var launch = staleWidget.OnActionAsync(
            new("playnite-library.launch", staleTile.Id)).AsTask();
        await Bounded(admitted.Task, "stale recent admission");
        await staleWidget.OnActionAsync(new("playnite-library.refresh", "playnite-library.refresh"));
        await Bounded(staleWidget.WhenLibraryIdleAsync(), "stale recent replacement");
        release.TrySetResult(new(WidgetAppLaunchObservationState.Running, true, false));
        await Bounded(launch, "stale recent completion");
        Assert.AreEqual(0, staleWidget.Organization.RecentSavedIds.Count);
        await Background(staleWidget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task PendingLaunchRejectsBacklogAndNextLaunchStartsAfterTerminal()
    {
        var firstStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<WidgetAppLaunchObservation>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeHost(2)
        {
            LaunchHandler = (request, token) =>
            {
                if (request.AppId.EndsWith("0", StringComparison.Ordinal))
                {
                    firstStarted.TrySetResult();
                    return new(releaseFirst.Task);
                }
                token.ThrowIfCancellationRequested();
                secondStarted.TrySetResult();
                return ValueTask.FromResult(new WidgetAppLaunchObservation(
                    WidgetAppLaunchObservationState.LauncherStarted, false, false));
            },
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var tiles = PageNodes(widget, Snapshot(widget, 64).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();

        var first = widget.OnActionAsync(new("playnite-library.launch", tiles[0].Id)).AsTask();
        await Bounded(firstStarted.Task, "first launch admission");
        await widget.OnActionAsync(new("playnite-library.launch", tiles[1].Id));
        Assert.IsFalse(secondStarted.Task.IsCompleted,
            "Single-flight launch authority must reject a queued replacement.");
        Assert.AreEqual(1, host.Launches.Count);
        releaseFirst.TrySetResult(new(
            WidgetAppLaunchObservationState.Running, true, false));
        await Bounded(first, "first launch completion");

        var second = widget.OnActionAsync(new("playnite-library.launch", tiles[1].Id)).AsTask();
        await Bounded(secondStarted.Task, "next launch admission");
        await Bounded(second, "next launch completion");

        Assert.AreEqual(0, widget.Organization.RecentSavedIds.Count);
        if (host.State.Json is { } json)
        {
            var durable = JsonSerializer.Deserialize<PlayniteLibraryPrivateState>(json)!;
            Assert.AreEqual(0, durable.RecentSavedIds.Count,
                "Launch completion must not write widget-local recent history.");
        }
        var rendered = PageNodes(widget, Snapshot(widget, 65).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();
        StringAssert.Contains(rendered[0].AccessibilityLabel!, "Running");
        StringAssert.Contains(rendered[1].AccessibilityLabel!, "Launcher started");
        await Background(widget);
    }

    [TestMethod]
    public void RejectedLaunchAdmissionCannotReserveGeneration()
    {
        var coordinator = new PlayniteLibraryLaunchGenerationOwner();
        foreach (var admission in new[]
                 {
                     WidgetOperationAdmission.RejectedInactive,
                     WidgetOperationAdmission.RejectedCapacity,
                     WidgetOperationAdmission.Joined,
                 })
        {
            var ready = new TaskCompletionSource<long>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var handle = new WidgetOperationHandle(admission,
                Task.FromResult(new WidgetOperationResult(
                    WidgetOperationStatus.Rejected)));

            Assert.IsFalse(coordinator.CompleteAdmission(handle, ready));
            Assert.AreEqual(0L, coordinator.CurrentGeneration,
                $"{admission} invalidated the active launch generation.");
            Assert.IsTrue(ready.Task.IsCanceled);
        }
    }

    [TestMethod]
    public async Task LaunchGenerationOwnerRejectsLateTerminalAfterInvalidation()
    {
        var coordinator = new PlayniteLibraryLaunchGenerationOwner();
        var ready = new TaskCompletionSource<long>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = new WidgetOperationHandle(
            WidgetOperationAdmission.Started,
            Task.FromResult(new WidgetOperationResult(WidgetOperationStatus.Succeeded)));
        Assert.IsTrue(coordinator.CompleteAdmission(handle, ready));
        var generation = await ready.Task;
        Assert.IsTrue(coordinator.IsCurrent(generation));
        coordinator.Invalidate();
        Assert.IsFalse(coordinator.IsCurrent(generation),
            "A late terminal must not retain authority after invalidation.");
    }

    [TestMethod, Timeout(30_000)]
    public async Task FailedLaunchRestoresExactFocusAndRetriesSameGame()
    {
        var attempts = 0;
        var host = new FakeHost(1)
        {
            LaunchHandler = (_, _) => ++attempts == 1
                ? ValueTask.FromException<WidgetAppLaunchObservation>(
                    new WidgetCapabilityException("launch_failed", "fixture"))
                : ValueTask.FromResult(new WidgetAppLaunchObservation(
                    WidgetAppLaunchObservationState.LauncherStarted, false, false)),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var tile = PageNodes(widget, Snapshot(widget, 66).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);

        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));
        var failed = Snapshot(widget, 67);
        Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, failed.InitialFocusId, "The native rail retains exact focus through content updates.");
        StringAssert.Contains(PageNodes(widget, failed.Root).Single(node => node.Id == tile.Id)
            .AccessibilityLabel!, "Failed");
        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));
        var retried = Snapshot(widget, 68);
        Assert.AreEqual(PlayniteLibraryPresentation.HomeRailId, retried.InitialFocusId);
        StringAssert.Contains(PageNodes(widget, retried.Root).Single(node => node.Id == tile.Id)
            .AccessibilityLabel!, "Launcher started");
        Assert.AreEqual(0, widget.Organization.RecentSavedIds.Count,
            "A successful retry must not create widget-local recent history.");
        await Background(widget);
    }

    [TestMethod]
    public void MissingAndReplacementIdentitiesDoNotInheritRecentHistory()
    {
        var old = new PlayniteLibraryDisplayItem("saved-old", "Game", "Steam");
        var state = new PlayniteLibraryPrivateState(
            PlayniteLibraryPrivateState.CurrentVersion, [old])
        {
            RecentSavedIds = [old.SavedId],
        };
        var replacement = PlayniteLibraryItem.From(WithPresentation(
            Item(0) with { SavedId = "saved-new" }, displayName: old.DisplayName));

        var projected = PlayniteLibraryOrganizationPolicy.ProjectPage(state, [replacement]);

        Assert.AreEqual(0, projected.RecentSavedIds.Count);
        Assert.IsFalse(projected.Items.Any(item => item.SavedId == old.SavedId),
            "Legacy recent history must not retain a missing identity in projection.");
        Assert.IsTrue(projected.Items.Any(item => item.SavedId == "saved-new"));
    }

    [TestMethod, Timeout(30_000)]
    public async Task AdapterEvidenceProjectsExactLifecyclePerSavedIdentity()
    {
        var host = new FakeHost(3)
        {
            LaunchHandler = (request, token) =>
            {
                token.ThrowIfCancellationRequested();
                var state = request.AppId.EndsWith("0", StringComparison.Ordinal)
                    ? WidgetAppLaunchObservationState.Running
                    : request.AppId.EndsWith("1", StringComparison.Ordinal)
                        ? WidgetAppLaunchObservationState.Ended
                        : WidgetAppLaunchObservationState.LauncherStarted;
                return ValueTask.FromResult(new WidgetAppLaunchObservation(
                    state, SupportsRunning: true, SupportsEnded: true));
            },
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var first = PageNodes(widget, Snapshot(widget, 20).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();

        await widget.OnActionAsync(new("playnite-library.launch", first[0].Id));
        await widget.OnActionAsync(new("playnite-library.launch", first[1].Id));
        await widget.OnActionAsync(new("playnite-library.launch", first[2].Id));

        var tiles = PageNodes(widget, Snapshot(widget, 21).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();
        StringAssert.Contains(tiles[0].AccessibilityLabel!, "Running");
        StringAssert.Contains(tiles[1].AccessibilityLabel!, "Ended");
        StringAssert.Contains(tiles[2].AccessibilityLabel!, "Launcher started");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task UnsupportedAdapterUsesRequestAcceptedAndDoesNotClaimRunning()
    {
        var host = new FakeHost(1);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var tile = PageNodes(widget, Snapshot(widget, 22).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);

        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));

        var rendered = PageNodes(widget, Snapshot(widget, 23).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        StringAssert.Contains(rendered.AccessibilityLabel!, "Request accepted");
        Assert.IsFalse(rendered.AccessibilityLabel!.Contains("Running", StringComparison.Ordinal));
        Assert.AreEqual(0, widget.Organization.RecentSavedIds.Count);
        await Background(widget);
    }


    [TestMethod, Timeout(30_000)]
    public async Task RefreshGenerationRejectsLateLaunchEvidence()
    {
        var admitted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<WidgetAppLaunchObservation>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeHost(1)
        {
            LaunchHandler = (_, _) =>
            {
                admitted.TrySetResult();
                return new ValueTask<WidgetAppLaunchObservation>(release.Task);
            },
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var tile = PageNodes(widget, Snapshot(widget, 28).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        var launch = widget.OnActionAsync(new("playnite-library.launch", tile.Id)).AsTask();
        await Bounded(admitted.Task, "stale launch admission");

        var revision = widget.Collection.Revision;
        await widget.OnActionAsync(new("playnite-library.refresh", "playnite-library.refresh"));
        await Bounded(widget.WhenLibraryIdleAsync(), "collection refresh");
        Assert.IsGreaterThan(revision, widget.Collection.Revision);
        release.TrySetResult(new(WidgetAppLaunchObservationState.Running, true, false));
        await Bounded(launch, "stale launch completion");

        Assert.IsFalse(PageNodes(widget, Snapshot(widget, 29).Root).Any(node =>
            node.AccessibilityLabel?.Contains("Running", StringComparison.Ordinal) == true));
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task MissingCurrentIdentityCannotLaunch()
    {
        var host = new FakeHost(1) { ResolveHandler = _ => [] };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var tile = PageNodes(widget, widget.RenderSnapshot("launcher.test", 3).Root)
            .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);

        await widget.OnActionAsync(new("playnite-library.launch", tile.Id));

        Assert.AreEqual(0, host.Launches.Count);
        Assert.AreEqual("Failed · The selected game is no longer installed",
            widget.RenderState.Value.Status);
        StringAssert.Contains(
            PageNodes(widget, widget.RenderSnapshot("launcher.test", 5).Root)
                .Single(node => node.ActionId == PlayniteLibraryActions.DetailsOpen)
                .AccessibilityLabel!, "Failed");
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task LaunchStateRetentionIsBounded()
    {
        var host = new FakeHost(LauncherWidget.MaximumRetainedLaunchStates + 4);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        while (CurrentItems(widget).Count <= LauncherWidget.MaximumRetainedLaunchStates)
        {
            await widget.OnActionAsync(new("playnite-library.library.cursor.after",
                PlayniteLibraryPresentation.HomeRailId));
            await Bounded(widget.WhenLibraryIdleAsync(), "launch-state fixture page load");
        }
        var tiles = PageNodes(widget, Snapshot(widget, 27).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();

        foreach (var tile in tiles)
            await widget.OnActionAsync(new("playnite-library.launch", tile.Id));

        Assert.AreEqual(LauncherWidget.MaximumRetainedLaunchStates,
            widget.RetainedLaunchStateCount);
        await Background(widget);
    }

    [TestMethod, Timeout(30_000)]
    public async Task SameTitleVariantsKeepDistinctIdentityAndExactRouting()
    {
        var host = new FakeHost(2)
        {
            ItemFactory = index => WithPresentation(Item(index),
                displayName: "Shared title", source: index == 0 ? "Steam" : "Windows"),
        };
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var tiles = PageNodes(widget, Snapshot(widget, 5).Root)
            .Where(node => node.ActionId == PlayniteLibraryActions.DetailsOpen).ToArray();

        Assert.AreEqual(2, tiles.Length);
        Assert.AreEqual(0, widget.Organization.VariantGroups.Count);
        Assert.AreNotEqual(tiles[0].Id, tiles[1].Id);
        StringAssert.Contains(tiles[0].AccessibilityLabel ?? string.Empty, "Steam");
        StringAssert.Contains(tiles[1].AccessibilityLabel ?? string.Empty, "Windows");
        await widget.OnActionAsync(new("playnite-library.launch", tiles[1].Id));
        CollectionAssert.AreEqual(new[] { "saved-00001" },
            host.ResolveRequests[^1].ToArray());
        CollectionAssert.AreEqual(new[] { "app-00001" }, host.Launches.ToArray());
        await Background(widget);
    }














    [TestMethod, Timeout(30_000)]
    public async Task FailedHomeRefreshRetainsQueryableLastGoodMembership()
    {
        var host = new FakeHost(300);
        var widget = Create(host);
        await Interactive(widget);
        await Ready(widget, host);
        var owner = widget.RenderState.Value.IndexedHome.Publication!.QueryOwner;
        host.FailAfterOffset = 0;
        await widget.OnActionAsync(new(PlayniteLibraryActions.Refresh, PlayniteLibraryActions.Refresh));
        await widget.WhenLibraryIdleAsync();
        Assert.AreSame(owner, widget.RenderState.Value.IndexedHome.Publication!.QueryOwner);
        Assert.AreEqual(300, HomeItems(widget).Count);
        Assert.IsNotNull(widget.Collection.Error);
        Assert.IsTrue(Nodes(Snapshot(widget, 5).Root).Any(node => node.Id == "playnite-library.retained-error"));
        using (var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "failed-home-refresh"))
        using (var lease = await indexed.AcquireAsync(PlayniteLibraryPresentation.HomeRailId, 250, 1))
            Assert.AreEqual(PlayniteLibraryIdentity.Key("saved-00250").Value, lease.Range.Items[0].Key);
        await Background(widget);
    }



    [TestMethod, Timeout(30_000)]
    public async Task DeactivationDrainsCancellationIgnoringPage()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<WidgetAppLibraryPage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new FakeHost(0)
        {
            QueryHandler = async (_, token) =>
            {
                started.TrySetResult();
                return await release.Task.ConfigureAwait(false);
            },
        };
        var widget = Create(host);
        await Visible(widget);
        await Bounded(started.Task, "cancellation-ignoring query admission");
        var transition = WidgetTestHost.SetLifecycleStateAsync(
            widget, WidgetLifecycleState.Background).AsTask();
        release.TrySetResult(new([Item(0)], null, null, "late"));
        await Bounded(transition, "cancellation-ignoring lifecycle drain");

        Assert.AreEqual(0, CurrentItems(widget).Count);
        Assert.AreEqual(WidgetPagedResourceStatus.NotLoaded, widget.Collection.Status);
    }

    private static LauncherWidget Create(FakeHost host) => Create(host, out _);

    private static LauncherWidget Create(FakeHost host, TimeProvider timeProvider)
    {
        var services = host.Services();
        var application = new TestApplicationService(services, host);
        return WidgetTestHost.Attach(
            new LauncherWidget(application, timeProvider: timeProvider), services);
    }

    private static LauncherWidget Create(
        FakeHost host,
        TimeProvider timeProvider,
        IPlayniteBridgeClient playniteClient)
    {
        var services = host.Services();
        var application = new TestApplicationService(services, host);
        return WidgetTestHost.Attach(new LauncherWidget(
            application, playniteClient, timeProvider), services);
    }

    private static T PrivateField<T>(object owner, string name) where T : class =>
        (T)owner.GetType().GetField(name,
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.GetValue(owner)!;

    private static object ModelGate(LauncherWidget widget)
    {
        var model = PrivateField<WidgetModel<PlayniteLibraryRenderState>>(
            widget, "_model");
        return typeof(WidgetModel<PlayniteLibraryRenderState>).GetField("_gate",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.GetValue(model)!;
    }

    private static void InvokePrivate(object owner, string name, params object[] arguments) =>
        owner.GetType().GetMethod(name,
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic)!.Invoke(owner, arguments);

    private static LauncherWidget Create(
        FakeHost host,
        out TestApplicationService application)
    {
        var services = host.Services();
        application = new TestApplicationService(services, host);
        return WidgetTestHost.Attach(new LauncherWidget(application), services);
    }

    private static Task Visible(LauncherWidget widget) => Bounded(
        WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible).AsTask(),
        "visible lifecycle");

    private static Task Interactive(LauncherWidget widget) => Bounded(
        WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive).AsTask(),
        "interactive lifecycle");

    private static Task Background(LauncherWidget widget) => Bounded(
        WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background).AsTask(),
        "background lifecycle");

    private static async Task Ready(LauncherWidget widget, FakeHost host)
    {
        await Bounded(host.FirstQueryStarted.Task, "first provider query");
        await Bounded(widget.WhenLibraryIdleAsync(), "initial page drain");
        Assert.AreEqual(WidgetPagedResourceStatus.Ready, widget.Collection.Status);
    }

    private static async Task Bounded(Task task, string phase)
    {
        try { await task.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException exception)
        {
            throw new TimeoutException($"Timed out during {phase}.", exception);
        }
    }

    private static Task NextInvalidation(Widget widget)
    {
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<WidgetInvalidatedEventArgs>? handler = null;
        handler = (_, _) =>
        {
            widget.Invalidated -= handler;
            completion.TrySetResult();
        };
        widget.Invalidated += handler;
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    private static Task BrowseReturnPublication(LauncherWidget widget)
    {
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<WidgetInvalidatedEventArgs>? handler = null;
        handler = (_, _) =>
        {
            if (!IsBrowseRoute())
                return;
            widget.Invalidated -= handler;
            completion.TrySetResult();
        };
        widget.Invalidated += handler;
        if (IsBrowseRoute())
        {
            widget.Invalidated -= handler;
            completion.TrySetResult();
        }
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(3));

        bool IsBrowseRoute() => Nodes(widget.Render().CreateSnapshot("route-probe", 1).Root).Any(node => node.StyleClasses.Contains("playnite-library-browse-surface"));
    }

    private static async Task WaitFor(Func<bool> ready, string label)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(1, timeout.Token);
        Assert.IsTrue(ready(), label);
    }

    private static async ValueTask<bool> NavigateHome(LauncherWidget widget, string focus)
    {
        var snapshot = Snapshot(widget, 200_000);
        var home = PageNodes(widget, snapshot.Root).Single(node => node.ActionId == PlayniteLibraryActions.HomeOpen);
        var handled = await Route(widget, snapshot, ControllerButton.A, home.Id);
        await WaitFor(() => Nodes(widget.Render().CreateSnapshot("navigation-probe", 1).Root)
            .Any(node => node.ActionId == PlayniteLibraryActions.HomeOpen && node.IsSelected == true), "Home navigation");
        return handled;
    }

    private static async ValueTask<bool> Route(
        LauncherWidget widget, ViewSnapshot snapshot, ControllerButton button, string focusedElementId,
        ControllerEventPhase phase = ControllerEventPhase.Pressed)
    {
        if (snapshot.Root.Kind != ViewNodeKind.ModalLayer && Nodes(snapshot.Root).Any(node => node.Kind == ViewNodeKind.IndexedCollection) &&
            focusedElementId.StartsWith("playnite-library.item.grid.", StringComparison.Ordinal))
        {
            using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "home-input-test");
            var collection = Nodes(host.CurrentSnapshot.Root).SingleOrDefault(node => node.Kind == ViewNodeKind.IndexedCollection);
            if (collection?.IndexedCollection is { } source)
                for (var start = 0; start < source.Count; start += 64)
                {
                    using var lease = await host.AcquireAsync(collection.Id, start, Math.Min(64, source.Count - start));
                    var row = lease.Range.Items.FirstOrDefault(item => item.Root.Id == focusedElementId);
                    if (row is not null) return lease.RouteAction(row.Key, button, phase) is not null;
                }
        }
        return await widget.OnControllerInputAsync(new ControllerInputEvent(button, phase,
            ControllerInputContext.OpenWidget, FocusedElementId: focusedElementId, Sequence: snapshot.Sequence,
            ActiveInputScopeId: snapshot.ActiveInputScopeId, SnapshotSequence: snapshot.Sequence));
    }

    private sealed class SourceObservationProbe : Widget
    {
        private readonly WidgetModel<IReadOnlyList<WidgetAppLibrarySource>> _model;

        internal SourceObservationProbe(IReadOnlyList<WidgetAppLibrarySource> initial) =>
            _model = CreateModel(initial);

        internal WidgetModelSnapshot<IReadOnlyList<WidgetAppLibrarySource>> Snapshot =>
            _model.Snapshot;

        internal WidgetModelUpdate<IReadOnlyList<WidgetAppLibrarySource>> Publish(
            IReadOnlyList<WidgetAppLibrarySource> incoming) =>
            _model.Update(current =>
                PlayniteLibrarySourceCatalog.RetainObservations(current, incoming));

        public override WidgetView Render() => new(UI.Stack("source-observation.root"));
    }

    private static void AssertValidCollectionAnchor(ViewSnapshot snapshot)
    {
        var scroll = Nodes(snapshot.Root).SingleOrDefault(node =>
            node.Id is PlayniteLibraryPresentation.ScrollId);
        if (scroll is null) return;
        var keys = Nodes(scroll).Where(node => node.CollectionItemKey is not null)
            .Select(node => node.CollectionItemKey!).ToHashSet(StringComparer.Ordinal);
        if (keys.Count == 0)
            Assert.IsNull(scroll.CollectionAnchorKey);
        else
            Assert.IsTrue(keys.Contains(scroll.CollectionAnchorKey ?? string.Empty),
                "The collection anchor must identify one currently rendered keyed row.");
    }

    private static IEnumerable<ViewNode> Nodes(ViewNode root)
    {
        yield return root;
        foreach (var child in root.Children)
        foreach (var node in Nodes(child)) yield return node;
    }

    private static ViewSnapshot Snapshot(LauncherWidget widget, long sequence)
    {
        try { return widget.RenderSnapshot("launcher.test", sequence); }
        catch (ProtocolValidationException exception)
        {
            Assert.Fail(string.Join(Environment.NewLine, exception.Errors.Select(error =>
                $"{error.Path}: {error.Code}: {error.Message}")));
            throw;
        }
    }

    private sealed class FakeConnectionClient : IPlayniteBridgeClient
    {
        internal int ProbeCalls { get; private set; }
        internal int SaveCalls { get; private set; }
        internal bool AllowCredentialMutation { get; set; }
        internal PlayniteBridgeConnectionResult Result { get; set; } = new(
            PlayniteBridgeConnectionKind.NotConfigured, "credential_missing");

        public ValueTask<PlayniteBridgeConnectionResult> ProbeAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProbeCalls++;
            return ValueTask.FromResult(Result);
        }

        public ValueTask SaveCredentialAsync(
            string token, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!AllowCredentialMutation)
                throw new InvalidOperationException(
                    "Credential mutation is outside this fixture.");
            SaveCalls++;
            return ValueTask.CompletedTask;
        }

        public ValueTask DeleteCredentialAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Credential mutation is outside this fixture.");

        public void Dispose() { }
    }

    private static WidgetAppLibraryItem Item(int index) =>
        InstalledItem(
            $"app-{index:D5}", $"saved-{index:D5}", $"Game {index:D5}",
            WidgetAppLibraryKind.Game,
            index % 2 == 0 ? "source-steam" : "source-windows",
            index % 2 == 0 ? "Steam" : "Windows");

    private static WidgetAppLibraryItem InstalledItem(
        string appId,
        string savedId,
        string displayName,
        WidgetAppLibraryKind kind,
        string sourceId,
        string sourceDisplayName) =>
        new(appId, savedId, new(
            displayName,
            kind,
            new(sourceId, sourceDisplayName),
            new(WidgetAppLibraryAvailabilityState.Installed, true, "installed"),
            new([]),
            Metadata: null,
            new([WidgetAppLibraryAction.Launch]),
            ActiveOperation: null));

    private static WidgetAppLibraryItem WithPresentation(
        WidgetAppLibraryItem item,
        string? displayName = null,
        WidgetAppLibraryKind? kind = null,
        string? source = null,
        string? artworkHandle = null)
    {
        var presentation = item.Presentation;
        var updatedKind = kind ?? presentation.Kind;
        WidgetAppLibraryArtworkSet artwork = artworkHandle is null
            ? presentation.Artwork
            : new([
                new(WidgetAppLibraryArtworkRole.Tile, artworkHandle, "fixture",
                    updatedKind == WidgetAppLibraryKind.Game
                        ? WidgetAppLibraryArtworkFallback.Game
                        : WidgetAppLibraryArtworkFallback.Application),
                new(WidgetAppLibraryArtworkRole.Hero, artworkHandle, "fixture",
                    updatedKind == WidgetAppLibraryKind.Game
                        ? WidgetAppLibraryArtworkFallback.Game
                        : WidgetAppLibraryArtworkFallback.Application),
            ]);
        return item with
        {
            Presentation = presentation with
            {
                DisplayName = displayName ?? presentation.DisplayName,
                Kind = updatedKind,
                Source = source is null ? presentation.Source :
                    presentation.Source with { DisplayName = source },
                Artwork = artwork,
            },
        };
    }

    private static WidgetAppLibraryItem WithLastPlayed(
        WidgetAppLibraryItem item,
        long? lastPlayedAtUnixMilliseconds) => item with
    {
        Presentation = item.Presentation with
        {
            Metadata = new WidgetAppLibraryMetadata(
                "fixture-metadata",
                new("fixture", "fixture-record", "fixture", 1))
            {
                LastPlayedAtUnixMilliseconds = lastPlayedAtUnixMilliseconds,
            },
        },
    };

    private sealed class TestApplicationService(
        WidgetHostServices services,
        FakeHost host) :
        IPlayniteLibraryApplicationService
    {
        internal bool RejectCompletionChanges { get; set; }
        public async ValueTask<PlayniteLibraryCapturedQuery> CaptureQueryAsync(WidgetAppLibraryQuery query,
            PlayniteLibraryQueryContext context, bool refresh, CancellationToken token)
        {
            var result = await host.QueryWithCurrentAuthorityAsync(query, context, null, null, 10_000, refresh, token);
            var items = result.Page.Items.ToDictionary(item => item.SavedId, StringComparer.Ordinal);
            var games = result.Page.Items.Select(item => new PlayniteBridgeGame(item.SavedId,
                item.Presentation.DisplayName, item.Presentation.Source.DisplayName,
                item.Presentation.Availability.State == WidgetAppLibraryAvailabilityState.Installed,
                false, false, null, [], [], [], 0, item.Presentation.Metadata?.LastPlayedAtUnixMilliseconds)).ToArray();
            return new(query, context, games, result.Authority, result.Page.Sources, result.Page.Revision,
                0, result.RetainedLastGood, game => PlayniteLibraryItem.From(items[game.Id]),
                (_, _, _) => ValueTask.FromResult<WidgetEncodedArtwork?>(null))
                { RecentCaptureGames = PlayniteLibraryCapturedQuery.SelectRecentCaptureGames(games) };
        }
        internal List<(string Id, string Status)> CompletionRequests { get; } = [];
        internal Func<CancellationToken, ValueTask<IReadOnlyList<string>>>? CompletionStatusesHandler { get; set; }
        internal Func<string, CancellationToken, ValueTask<PlayniteGameDetails?>>? DetailsHandler { get; set; }
        internal Func<uint, CancellationToken, ValueTask<SteamAnnouncements>>? NewsHandler { get; set; }
        public ValueTask<SteamAnnouncements> GetAnnouncementsAsync(uint appId, CancellationToken token) =>
            NewsHandler?.Invoke(appId, token) ?? ValueTask.FromResult(new SteamAnnouncements(appId, []));
        internal Func<uint, CancellationToken, ValueTask<SteamStoreMedia>>? StoreHandler { get; set; }
        public ValueTask<SteamStoreMedia> GetStoreMediaAsync(PlayniteStoreLookup lookup, CancellationToken token) =>
            lookup.AppId is uint appId && StoreHandler is not null ? StoreHandler(appId, token) :
                ValueTask.FromResult(SteamStoreMedia.Empty with { PublisherTrailerId = lookup.LinkedTrailer });
        internal Func<string, bool, CancellationToken, ValueTask<bool>>? InstallationHandler { get; set; }
        public async ValueTask<PlayniteGameDetails?> GetGameDetailsAsync(string gameId, CancellationToken token)
        {
            if (DetailsHandler is not null) return await DetailsHandler(gameId, token);
            var items = await ResolveSavedAsync([gameId], token);
            var item = items.FirstOrDefault(value => value.SavedId == gameId);
            return item is null ? null : new(item);
        }

        internal Func<CancellationToken, ValueTask<PlayniteAchievementOverview>>? OverviewHandler { get; set; }
        internal Func<CancellationToken, ValueTask<PlayniteRecentActivity>>? RecentActivityHandler { get; set; }
        public ValueTask<PlayniteRecentActivity> GetRecentActivityAsync(CancellationToken token) =>
            RecentActivityHandler?.Invoke(token) ?? ValueTask.FromResult(PlayniteRecentActivity.Empty);
        internal Func<CancellationToken, ValueTask<PlayniteCaptureSettings>>? CaptureSettingsHandler { get; set; }
        internal Func<PlayniteCaptureSettings,IReadOnlyDictionary<string,System.Text.Json.JsonElement>,CancellationToken,ValueTask<PlayniteCaptureSettings>>? CaptureUpdateHandler { get; set; }
        internal Func<CancellationToken, ValueTask<PlayniteCaptureIntegration?>>? CaptureIntegrationHandler { get; set; }
        public ValueTask<PlayniteCaptureSettings> GetCaptureSettingsAsync(CancellationToken token)=>CaptureSettingsHandler?.Invoke(token)??ValueTask.FromResult(PlayniteCaptureSettings.Unavailable);
        public ValueTask<PlayniteCaptureSettings> UpdateCaptureSettingsAsync(PlayniteCaptureSettings current,IReadOnlyDictionary<string,System.Text.Json.JsonElement> patch,CancellationToken token)=>CaptureUpdateHandler?.Invoke(current,patch,token)??ValueTask.FromException<PlayniteCaptureSettings>(new NotSupportedException());
        public ValueTask<PlayniteCaptureIntegration?> GetCaptureIntegrationAsync(CancellationToken token, string? gameId = null)=>CaptureIntegrationHandler?.Invoke(token)??ValueTask.FromResult<PlayniteCaptureIntegration?>(null);
        public ValueTask<PlayniteAchievementOverview> GetAchievementOverviewAsync(CancellationToken token) =>
            OverviewHandler?.Invoke(token) ?? ValueTask.FromResult(PlayniteAchievementOverview.Unavailable);
        internal Func<string, CancellationToken, ValueTask<PlayniteAchievements>>? AchievementsHandler { get; set; }
        internal Func<string, CancellationToken, ValueTask<PlayniteProviderRefreshResult>>? ProviderRefreshHandler { get; set; }
        internal Func<long, CancellationToken, ValueTask<PlayniteEventBatch?>>? EventsHandler { get; set; }
        public ValueTask<PlayniteProviderRefreshResult> RefreshAchievementsAsync(string gameId, CancellationToken token) =>
            ProviderRefreshHandler?.Invoke(gameId, token) ?? ValueTask.FromResult(PlayniteProviderRefreshResult.Unavailable);
        public ValueTask<PlayniteEventBatch?> ReadEventsAsync(long after, CancellationToken token) =>
            EventsHandler?.Invoke(after, token) ?? ValueTask.FromResult<PlayniteEventBatch?>(null);
        internal Func<string, CancellationToken, ValueTask<PlayniteActivity>>? ActivityHandler { get; set; }
        internal List<(string Id, bool Install)> InstallationRequests { get; } = [];

        public ValueTask<PlayniteAchievements> GetAchievementsAsync(string gameId, CancellationToken token) =>
            AchievementsHandler?.Invoke(gameId, token) ?? ValueTask.FromResult(PlayniteAchievements.Unavailable);
        public ValueTask<PlayniteActivity> GetActivityAsync(string gameId, CancellationToken token) =>
            ActivityHandler?.Invoke(gameId, token) ?? ValueTask.FromResult(PlayniteActivity.Unavailable);
        public ValueTask<bool> ChangeInstallationAsync(string gameId, bool install, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            InstallationRequests.Add((gameId, install));
            return InstallationHandler?.Invoke(gameId, install, token) ?? ValueTask.FromResult(true);
        }

        public bool OwnsArtworkContent => false;
        internal string[] LastPinnedArtworkHandles { get; private set; } = [];

        public void PinArtworkHandles(IReadOnlyList<string> handles) =>
            LastPinnedArtworkHandles = handles.ToArray();

        public ValueTask<WidgetAppLibraryPage> QueryAsync(
            WidgetAppLibraryQuery query, WidgetCollectionCursor? cursor,
            WidgetCursorDirection? direction, int limit, bool refresh,
            CancellationToken cancellationToken) => services.AppLibrary.QueryAsync(
                query, cursor, direction, limit, refresh, cancellationToken);

        public async ValueTask<PlayniteLibraryQueryResult> QueryWithAuthorityAsync(
            WidgetAppLibraryQuery query,
            PlayniteLibraryQueryContext context,
            WidgetCollectionCursor? cursor,
            WidgetCursorDirection? direction,
            int limit,
            bool refresh,
            CancellationToken cancellationToken)
        {
            return await host.QueryWithCurrentAuthorityAsync(
                query, context, cursor, direction, limit, refresh, cancellationToken);
        }

        public ValueTask<IReadOnlyList<WidgetAppLibraryItem>> ResolveSavedAsync(
            IReadOnlyList<string> savedIds, CancellationToken cancellationToken) =>
            services.AppLibrary.ResolveSavedAsync(savedIds, cancellationToken);

        public ValueTask<WidgetRunningAppObservation> ObserveRunningAsync(
            CancellationToken cancellationToken) =>
            services.AppLibrary.ObserveRunningAsync(cancellationToken);

        public ValueTask<WidgetAppLibraryItem?> ConfirmRunningAsync(
            string savedId, string revision, CancellationToken cancellationToken) =>
            services.AppLibrary.ConfirmRunningAsync(
                savedId, revision, cancellationToken);

        internal Func<string, string?, PlayniteWidgetLaunchResult>? GuardedLaunch { get; set; }
        internal List<string> ReturnedGames { get; } = [];
        public ValueTask<PlayniteWidgetLaunchResult> ReturnToGameAsync(string appId, WidgetHostServices host,
            Func<bool> current, CancellationToken token)
        {
            Assert.IsTrue(current());
            ReturnedGames.Add(appId);
            return ValueTask.FromResult(new PlayniteWidgetLaunchResult(new(WidgetAppLaunchObservationState.Running, true, false)));
        }
        public async ValueTask<PlayniteWidgetLaunchResult> LaunchFromWidgetAsync(string appId, WidgetHostServices host,
            Func<bool> current, CancellationToken token, string? approval, Action admitted) =>
            GuardedLaunch?.Invoke(appId, approval) ?? new(await LaunchObservedAsync(appId,
                WidgetAppLaunchOverlayBehavior.CloseOnConfirmedSuccess, token));

        public ValueTask<WidgetAppLaunchObservation> LaunchObservedAsync(
            string appId, WidgetAppLaunchOverlayBehavior overlayBehavior,
            CancellationToken cancellationToken) =>
            services.AppLibrary.LaunchObservedAsync(
                appId, overlayBehavior, cancellationToken);

        public ValueTask<WidgetEncodedArtwork?> ResolveArtworkAsync(
            WidgetArtworkHandle handle, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<WidgetEncodedArtwork?>(null);
        }

        public async ValueTask<WidgetAppLibraryItem?> SetFavoriteAsync(
            string gameId, bool favorite, CancellationToken cancellationToken)
        {
            if (host.FavoriteCompletion is { } completion && !await completion.WaitAsync(cancellationToken))
                return null;
            host.SetFavorite(gameId, favorite);
            return (await ResolveSavedAsync([gameId], cancellationToken)).SingleOrDefault();
        }

        public async ValueTask<WidgetAppLibraryItem?> SetHiddenAsync(
            string gameId, bool hidden, CancellationToken cancellationToken)
        {
            host.SetHidden(gameId, hidden);
            return (await ResolveSavedAsync([gameId], cancellationToken)).SingleOrDefault();
        }

        public async ValueTask<WidgetAppLibraryItem?> SetCategoryMembershipAsync(
            string gameId, string categoryName, bool included,
            CancellationToken cancellationToken)
        {
            host.SetCategoryMembership(gameId, categoryName, included);
            return (await ResolveSavedAsync([gameId], cancellationToken)).SingleOrDefault();
        }

        public async ValueTask<WidgetAppLibraryItem?> SetCompletionStatusAsync(
            string gameId, string completionStatus, CancellationToken cancellationToken)
        {
            CompletionRequests.Add((gameId, completionStatus));
            if (RejectCompletionChanges) return null;
            host.SetCompletionStatus(gameId, completionStatus);
            return (await ResolveSavedAsync([gameId], cancellationToken)).SingleOrDefault();
        }

        public ValueTask<PlayniteLibraryCategory?> CreateCategoryAsync(
            string name, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(host.CreateCategory(name));
        }

        public ValueTask<IReadOnlyList<string>> GetCompletionStatusesAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CompletionStatusesHandler?.Invoke(cancellationToken) ?? ValueTask.FromResult<IReadOnlyList<string>>(
                ["Not Played", "Playing", "Completed"]);
        }

        public ValueTask<WidgetPrivateStateValue<PlayniteLibraryPrivateState>> ReadStateAsync(
            CancellationToken cancellationToken) =>
            services.PrivateState.ReadAsync<PlayniteLibraryPrivateState>(
                cancellationToken: cancellationToken);

        public ValueTask<WidgetPrivateStateMutation> WriteStateAsync(
            PlayniteLibraryPrivateState state, long? expectedRevision,
            CancellationToken cancellationToken) => services.PrivateState.WriteAsync(
                state, expectedRevision, cancellationToken: cancellationToken);

        internal int DisposeCalls { get; private set; }
        public ValueTask DisposeAsync() { DisposeCalls++; return ValueTask.CompletedTask; }
    }

    private sealed class FakeHost
    {
        internal Action<WidgetTestHostServicesBuilder>? ConfigureServices { get; set; }
        internal bool YieldQueries { get; init; }
        internal Task<bool>? FavoriteCompletion { get; init; }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
            WidgetTestPrivateState, AuthorityBox> Authorities = new();
        private readonly int _count;
        private readonly WidgetTestPrivateState _state;
        private readonly AuthorityBox _authority;
        private readonly List<PlayniteLibraryCategory> _providerCategories;
        internal WidgetTestPrivateState State => _state;
        internal ValueTask<WidgetPrivateStateTransportMutation> WriteState(
            WriteWidgetPrivateStateTransportRequest request,
            CancellationToken cancellationToken) => _state.WriteAsync(request, cancellationToken);
        internal PlayniteLibraryAuthorityProjection Authority => _authority.Value;
        internal int MaximumObservedIndex { get; private set; } = -1;
        internal int MaximumRequestedLimit { get; private set; }
        internal int RunningObservationCount { get; private set; }
        internal int? FailAfterOffset { get; set; }
        internal bool RetainPublishedCategoriesOnNextQuery { get; set; }
        internal IReadOnlyList<PlayniteLibraryCategory> ProviderCategories =>
            _providerCategories;
        internal Func<int, WidgetAppLibraryItem> ItemFactory { get; set; } = Item;
        internal Func<WidgetAppLibraryCursorRequest, CancellationToken,
            ValueTask<WidgetAppLibraryPage>>? QueryHandler { get; set; }
        internal Func<ResolveSavedWidgetAppLibraryItemsRequest,
            IReadOnlyList<WidgetAppLibraryItem>>? ResolveHandler { get; set; }
        internal List<IReadOnlyList<string>> ResolveRequests { get; } = [];
        internal List<string> Launches { get; } = [];
        internal List<WidgetAppLibraryCursorRequest> Queries { get; } = [];
        internal List<PlayniteLibraryQueryContext> QueryContexts { get; } = [];
        internal List<(string GameId, string CategoryName, bool Included)>
            MembershipRequests { get; } = [];
        internal IReadOnlyList<WidgetAppLibrarySource> SourceObservations { get; set; } = [];
        internal Func<LaunchWidgetAppLibraryItemRequest, CancellationToken,
            ValueTask<WidgetAppLaunchObservation>>? LaunchHandler { get; set; }
        internal Func<WriteWidgetPrivateStateTransportRequest, CancellationToken,
            ValueTask<WidgetPrivateStateTransportMutation>>? StateWriteHandler { get; set; }
        internal WidgetRunningAppObservation RunningObservation { get; set; } =
            new([], "running-empty");
        internal Func<ConfirmWidgetRunningAppRequest, WidgetAppLibraryItem?>?
            ConfirmRunningHandler { get; set; }
        internal List<ConfirmWidgetRunningAppRequest> RunningConfirmations { get; } = [];
        internal TaskCompletionSource FirstQueryStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource? NextQueryStarted { get; set; }

        internal FakeHost(int count, WidgetTestPrivateState? state = null)
        {
            _count = count;
            _state = state ?? new WidgetTestPrivateState();
            _authority = Authorities.GetValue(_state, CreateAuthority);
            _providerCategories = _authority.Value.Categories.Select(category =>
                category with { SavedIds = category.SavedIds.ToArray() }).ToList();
        }

        internal async ValueTask<PlayniteLibraryQueryResult> QueryWithCurrentAuthorityAsync(
            WidgetAppLibraryQuery query,
            PlayniteLibraryQueryContext context,
            WidgetCollectionCursor? cursor,
            WidgetCursorDirection? direction,
            int limit,
            bool refresh,
            CancellationToken cancellationToken)
        {
            if (YieldQueries) await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            var retainedLastGood = RetainPublishedCategoriesOnNextQuery;
            if (RetainPublishedCategoriesOnNextQuery)
                RetainPublishedCategoriesOnNextQuery = false;
            else
                PublishProviderCategories();
            var request = new WidgetAppLibraryCursorRequest(
                query, cursor?.Value, direction, limit, refresh);
            QueryContexts.Add(context);
            if (QueryHandler is not null)
            {
                var custom = await Query(request, cancellationToken);
                return new(FilterPage(custom, query, context), _authority.Value,
                    retainedLastGood);
            }

            FirstQueryStarted.TrySetResult();
            Queries.Add(request);
            NextQueryStarted?.TrySetResult();
            var source = Enumerable.Range(0, _count)
                .Select(index => (Index: index, Item: ItemFactory(index))).ToArray();
            var authority = _authority.Value with
            {
                GameTitles = source.Select(value => (value.Item.SavedId, value.Item.Presentation.DisplayName)).ToArray(),
            };
            var values = Filter(source, query, context, authority).ToArray();
            var offset = request.Cursor is null ? 0 : int.Parse(
                request.Cursor.AsSpan(request.Cursor.LastIndexOf('.') + 1),
                System.Globalization.CultureInfo.InvariantCulture);
            if (FailAfterOffset == offset)
                throw new WidgetCapabilityException("platform_unavailable", "private");
            MaximumRequestedLimit = Math.Max(MaximumRequestedLimit, limit);
            var pageValues = values.Skip(offset).Take(limit).ToArray();
            if (pageValues.Length != 0)
                MaximumObservedIndex = Math.Max(
                    MaximumObservedIndex, pageValues.Max(value => value.Index));
            var before = offset == 0 ? null :
                $"cursor.{Math.Max(0, offset - limit)}";
            var after = offset + pageValues.Length < values.Length
                ? $"cursor.{offset + pageValues.Length}"
                : null;
            var page = new WidgetAppLibraryPage(
                pageValues.Select(value => value.Item).ToArray(),
                before, after, "revision-1")
            {
                Sources = SourceObservations,
            };
            return new(page, authority, retainedLastGood) { MatchingGameCount = values.Length };
        }

        private WidgetAppLibraryPage FilterPage(
            WidgetAppLibraryPage page,
            WidgetAppLibraryQuery query,
            PlayniteLibraryQueryContext context)
        {
            var indexed = page.Items.Select((item, index) => (Index: index, Item: item));
            var filtered = Filter(indexed, query, context, _authority.Value)
                .Select(value => value.Item).ToArray();
            return new(filtered, page.Before, page.After, page.Revision)
            {
                Sources = page.Sources,
            };
        }

        private static IEnumerable<(int Index, WidgetAppLibraryItem Item)> Filter(
            IEnumerable<(int Index, WidgetAppLibraryItem Item)> source,
            WidgetAppLibraryQuery query,
            PlayniteLibraryQueryContext context,
            PlayniteLibraryAuthorityProjection authority)
        {
            var items = source;
            if (context.Scope == PlayniteLibraryQueryScope.Hidden)
                items = items.Where(value => authority.HiddenGameIds.Contains(
                    value.Item.SavedId, StringComparer.Ordinal));
            else
                items = items.Where(value => !authority.HiddenGameIds.Contains(
                    value.Item.SavedId, StringComparer.Ordinal));
            if (!string.IsNullOrWhiteSpace(query.SearchText))
                items = items.Where(value => value.Item.Presentation.DisplayName.Contains(
                    query.SearchText, StringComparison.OrdinalIgnoreCase));
            if (context.Scope == PlayniteLibraryQueryScope.Category)
            {
                var members = authority.Categories.FirstOrDefault(category =>
                    string.Equals(category.Name, context.CategoryName,
                        StringComparison.OrdinalIgnoreCase))?.SavedIds ?? [];
                items = items.Where(value => members.Contains(
                    value.Item.SavedId, StringComparer.Ordinal));
            }
            if (query.FavoriteSavedIds.Count != 0)
                items = items.Where(value => query.FavoriteSavedIds.Contains(
                    value.Item.SavedId, StringComparer.Ordinal));
            if (context.Scope == PlayniteLibraryQueryScope.RecentlyPlayed)
                items = items
                    .Where(value => value.Item.Presentation.Metadata?
                        .LastPlayedAtUnixMilliseconds is not null)
                    .OrderByDescending(value => value.Item.Presentation.Metadata!
                        .LastPlayedAtUnixMilliseconds)
                    .ThenBy(value => value.Item.Presentation.DisplayName,
                        StringComparer.OrdinalIgnoreCase)
                    .ThenBy(value => value.Item.SavedId, StringComparer.Ordinal)
                    .Take(PlayniteLibraryPrivateState.MaximumRecentItems);
            return items;
        }

        internal void SetFavorite(string gameId, bool favorite)
        {
            var values = _authority.Value.FavoriteGameIds
                .Where(value => value != gameId).ToList();
            if (favorite) values.Add(gameId);
            _authority.Value = _authority.Value with { FavoriteGameIds = values };
        }

        internal void SetHidden(string gameId, bool hidden)
        {
            var values = _authority.Value.HiddenGameIds
                .Where(value => value != gameId).ToList();
            if (hidden) values.Add(gameId);
            _authority.Value = _authority.Value with { HiddenGameIds = values };
        }

        internal void SetCategoryMembership(
            string gameId, string categoryName, bool included)
        {
            MembershipRequests.Add((gameId, categoryName, included));
            for (var index = 0; index < _providerCategories.Count; index++)
            {
                var category = _providerCategories[index];
                if (!string.Equals(category.Name, categoryName,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                _providerCategories[index] = _providerCategories[index] with
                {
                    SavedIds = included
                        ? category.SavedIds.Append(gameId)
                            .Distinct(StringComparer.Ordinal).ToArray()
                        : category.SavedIds
                            .Where(value => value != gameId).ToArray(),
                };
            }
        }

        internal IEnumerable<string> ProviderCategoryNames(string gameId) =>
            _providerCategories
                .Where(category => category.SavedIds.Contains(
                    gameId, StringComparer.Ordinal))
                .Select(category => category.Name);

        internal void AddProviderCategory(PlayniteLibraryCategory category) =>
            _providerCategories.Add(category with
            {
                SavedIds = category.SavedIds.ToArray(),
            });

        internal void OmitPublishedMembership(string categoryId, string gameId)
        {
            _authority.Value = _authority.Value with
            {
                Categories = _authority.Value.Categories.Select(category =>
                    string.Equals(category.Id, categoryId, StringComparison.Ordinal)
                        ? category with
                        {
                            SavedIds = category.SavedIds.Where(value =>
                                !string.Equals(value, gameId, StringComparison.Ordinal)).ToArray(),
                        }
                        : category).ToArray(),
            };
        }

        internal void SetCompletionStatus(string gameId, string completionStatus)
        {
            var values = new Dictionary<string, string?>(
                _authority.Value.CompletionStatuses, StringComparer.Ordinal)
            {
                [gameId] = completionStatus,
            };
            _authority.Value = _authority.Value with { CompletionStatuses = values };
        }

        internal PlayniteLibraryCategory? CreateCategory(string name)
        {
            if (_providerCategories.Any(category => string.Equals(
                    category.Name, name, StringComparison.OrdinalIgnoreCase))) return null;
            var created = new PlayniteLibraryCategory(
                "category." + (_providerCategories.Count + 1).ToString("x32"),
                name, []);
            _providerCategories.Add(created);
            return created;
        }

        private void PublishProviderCategories() =>
            _authority.Value = _authority.Value with
            {
                Categories = _providerCategories.Select(category => category with
                    { SavedIds = category.SavedIds.ToArray() }).ToArray(),
            };

        private static AuthorityBox CreateAuthority(WidgetTestPrivateState state)
        {
            PlayniteLibraryPrivateState? persisted = null;
            if (state.Json is { } json)
                try { persisted = JsonSerializer.Deserialize<PlayniteLibraryPrivateState>(json); }
                catch (JsonException) { }
            persisted = PlayniteLibraryOrganizationPolicy.Normalize(persisted);
            return new(new(
                persisted.FavoriteSavedIds.ToArray(),
                persisted.ExcludedSavedIds.ToArray(),
                persisted.Categories.ToArray(),
                new Dictionary<string, string?>(StringComparer.Ordinal)));
        }

        private sealed class AuthorityBox(PlayniteLibraryAuthorityProjection value)
        {
            internal PlayniteLibraryAuthorityProjection Value { get; set; } = value;
        }

        internal WidgetHostServices Services()
        {
            var builder = new WidgetTestHostServicesBuilder()
            .WithHandler(WidgetPinningCapabilities.Open, (request, token) =>
            { token.ThrowIfCancellationRequested(); return ValueTask.FromResult(new WidgetPinReceipt(true)); })
            .WithHandler(WidgetAppLibraryCapabilities.GetPage, Query)
            .WithHandler(WidgetAppLibraryCapabilities.ResolveSaved, Resolve)
            .WithHandler(WidgetAppLibraryCapabilities.Launch, Launch)
            .WithHandler(WidgetAppLibraryCapabilities.LaunchObserved, LaunchObserved)
            .WithHandler(WidgetAppLibraryCapabilities.ObserveRunning,
                (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    RunningObservationCount++;
                    return ValueTask.FromResult(RunningObservation);
                })
            .WithHandler(WidgetAppLibraryCapabilities.ConfirmRunning,
                (request, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    RunningConfirmations.Add(request);
                    return ValueTask.FromResult(new ConfirmWidgetRunningAppResponse(
                        ConfirmRunningHandler?.Invoke(request)));
                })
            .WithHandler(WidgetPrivateStateCapabilities.Read, _state.ReadAsync)
            .WithHandler(WidgetPrivateStateCapabilities.Write,
                (request, token) => StateWriteHandler is null
                    ? _state.WriteAsync(request, token)
                    : StateWriteHandler(request, token))
            .WithHandler(WidgetPrivateStateCapabilities.Clear, _state.ClearAsync);
            ConfigureServices?.Invoke(builder);
            return builder.Build();
        }

        private ValueTask<WidgetAppLibraryPage> Query(
            WidgetAppLibraryCursorRequest request,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            FirstQueryStarted.TrySetResult();
            Queries.Add(request);
            NextQueryStarted?.TrySetResult();
            if (QueryHandler is not null) return QueryHandler(request, token);
            var offset = request.Cursor is null ? 0 : int.Parse(
                request.Cursor.AsSpan(request.Cursor.LastIndexOf('.') + 1),
                System.Globalization.CultureInfo.InvariantCulture);
            if (FailAfterOffset == offset)
                return ValueTask.FromException<WidgetAppLibraryPage>(
                    new WidgetCapabilityException("platform_unavailable", "private"));
            MaximumRequestedLimit = Math.Max(MaximumRequestedLimit, request.Limit);
            var count = Math.Min(request.Limit, Math.Max(0, _count - offset));
            if (count != 0) MaximumObservedIndex = Math.Max(MaximumObservedIndex, offset + count - 1);
            var items = Enumerable.Range(offset, count).Select(ItemFactory).ToArray();
            var before = offset == 0 ? null : $"cursor.{Math.Max(0, offset - request.Limit)}";
            var after = offset + count < _count ? $"cursor.{offset + count}" : null;
            return ValueTask.FromResult(new WidgetAppLibraryPage(items, before, after, "revision-1"));
        }

        private ValueTask<ResolveSavedWidgetAppLibraryItemsResponse> Resolve(
            ResolveSavedWidgetAppLibraryItemsRequest request,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ResolveRequests.Add(request.SavedIds.ToArray());
            var values = ResolveHandler?.Invoke(request) ?? request.SavedIds.Select(saved =>
            {
                var index = int.Parse(saved.AsSpan(saved.LastIndexOf('-') + 1),
                    System.Globalization.CultureInfo.InvariantCulture);
                return ItemFactory(index);
            }).ToArray();
            return ValueTask.FromResult(new ResolveSavedWidgetAppLibraryItemsResponse(values));
        }

        private ValueTask<WidgetCapabilityAcknowledgement> Launch(
            LaunchWidgetAppLibraryItemRequest request,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Launches.Add(request.AppId);
            return ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));
        }

        private ValueTask<WidgetAppLaunchObservation> LaunchObserved(
            LaunchWidgetAppLibraryItemRequest request,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Launches.Add(request.AppId);
            return LaunchHandler?.Invoke(request, token) ??
                ValueTask.FromResult(new WidgetAppLaunchObservation(
                    WidgetAppLaunchObservationState.RequestAccepted, false, false));
        }
    }
}

file sealed class ManualTimerTimeProvider : TimeProvider
{
    private readonly List<Timer> _timers = [];
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => _now;
    public override long GetTimestamp() => _now.Ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(
        TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state, dueTime, period);
        lock (_timers) _timers.Add(timer);
        return timer;
    }

    internal void Advance(TimeSpan duration)
    {
        List<(TimerCallback Callback, object? State)> callbacks = [];
        lock (_timers)
        {
            _now += duration;
            foreach (var timer in _timers.ToArray())
                if (timer.TryFire(_now, out var callback)) callbacks.Add(callback);
        }
        foreach (var callback in callbacks) callback.Callback(callback.State);
    }

    private sealed class Timer : ITimer
    {
        private readonly ManualTimerTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private DateTimeOffset? _dueAt;
        private TimeSpan _period;
        private bool _disposed;

        internal Timer(ManualTimerTimeProvider owner, TimerCallback callback,
            object? state, TimeSpan dueTime, TimeSpan period)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
            Change(dueTime, period);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (_disposed) return false;
            _period = period;
            _dueAt = dueTime == Timeout.InfiniteTimeSpan
                ? null
                : _owner.GetUtcNow() + dueTime;
            return true;
        }

        internal bool TryFire(DateTimeOffset now,
            out (TimerCallback Callback, object? State) callback)
        {
            callback = default;
            if (_disposed || _dueAt is null || _dueAt > now) return false;
            callback = (_callback, _state);
            _dueAt = _period == Timeout.InfiniteTimeSpan ? null : now + _period;
            return true;
        }

        public void Dispose() => _disposed = true;
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
