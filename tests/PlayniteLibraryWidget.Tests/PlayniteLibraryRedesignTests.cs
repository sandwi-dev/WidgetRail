using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.Samples.PlayniteLibrary;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Tests.PlayniteLibrary;

public sealed partial class PlayniteLibraryTests
{
    [TestMethod]
    [DataRow("empty")]
    [DataRow("unavailable")]
    [DataRow("populated")]
    [DataRow("failure")]
    [DataRow("loading")]
    public async Task DetailsBumpersKeepStableFocusAncestryAcrossEveryOptionalState(string scenario)
    {
        var provider = new FakeHost(1);
        var widget = Create(provider, out TestApplicationService application);
        var pending = new TaskCompletionSource<PlayniteAchievements>(TaskCreationOptions.RunContinuationsAsynchronously);
        application.AchievementsHandler = (_, token) => scenario switch
        {
            "loading" => new(pending.Task.WaitAsync(token)),
            "failure" => throw new InvalidOperationException("Fixture unavailable"),
            "unavailable" => ValueTask.FromResult(PlayniteAchievements.Unavailable),
            "populated" => ValueTask.FromResult(new PlayniteAchievements(true, 1, 1,
                [new("Achievement", "Description", true, null, null, null, false)])),
            _ => ValueTask.FromResult(new PlayniteAchievements(true, 0, 0, [])),
        };
        await Interactive(widget);
        await Ready(widget, provider);
        var game = PageNodes(widget, Snapshot(widget, 160_000).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        if (scenario != "loading") await Bounded(widget.WhenDetailsIdleAsync(), "initial details");
        var initial = Snapshot(widget, 160_001);
        var ancestry = Path(initial.Root, PlayniteLibraryDetailsPresentation.PlayId);
        long sequence = 160_002;
        foreach (var direction in new[] { ControllerButton.RightBumper, ControllerButton.LeftBumper })
        {
            foreach (var expected in direction == ControllerButton.RightBumper
                ? new[] { PlayniteDetailsTab.Information, PlayniteDetailsTab.Achievements, PlayniteDetailsTab.Captures, PlayniteDetailsTab.Activity, PlayniteDetailsTab.Links, PlayniteDetailsTab.Description }
                : new[] { PlayniteDetailsTab.Links, PlayniteDetailsTab.Activity, PlayniteDetailsTab.Captures, PlayniteDetailsTab.Achievements, PlayniteDetailsTab.Information, PlayniteDetailsTab.Description })
            {
                var before = Snapshot(widget, sequence++);
                var leavingAchievements = widget.RenderState.Value.DetailsExtras.Tab == PlayniteDetailsTab.Achievements;
                Assert.IsTrue(await Route(widget, before, direction, PlayniteLibraryDetailsPresentation.PlayId),
                    scenario + ": the bumper must route from retained Play focus");
                await WaitFor(() => widget.RenderState.Value.DetailsExtras.Tab == expected, "bumper navigates to " + expected);
                if (leavingAchievements) pending.TrySetResult(new(true, 0, 0, []));
                if (scenario != "loading" || pending.Task.IsCompleted)
                    await Bounded(widget.WhenDetailsIdleAsync(), "details " + expected);
                var after = Snapshot(widget, sequence++);
                Assert.AreEqual(initial.ActiveInputScopeId, after.ActiveInputScopeId);
                var play = Nodes(after.Root).Single(node => node.Id == PlayniteLibraryDetailsPresentation.PlayId);
                var tabGroup = Nodes(after.Root).Single(node => node.Id == play.Focus?.Down);
                var tab = Nodes(tabGroup).Single(node => node.Id == tabGroup.InitialChildFocusId);
                Assert.AreEqual(DetailAction + "tab." + expected.ToString().ToLowerInvariant(), tab.ActionId,
                    "Down from Play returns to the active tab across content changes.");
                CollectionAssert.AreEqual(ancestry, Path(after.Root, PlayniteLibraryDetailsPresentation.PlayId),
                    "Optional results must never reparent retained native focus.");
                Assert.AreEqual(0, ViewSnapshotValidator.Validate(after).Count);
            }
        }
        await Background(widget);

        static string[] Path(ViewNode node, string target)
        {
            if (node.Id == target) return [node.Kind + ":" + node.Id];
            foreach (var child in node.Children)
            {
                var path = Path(child, target);
                if (path.Length != 0) return [node.Kind + ":" + node.Id, .. path];
            }
            return [];
        }
    }

    [TestMethod]
    public async Task LibrarySuggestionsUseAllVisibleGamesBeforeAndAfterSearching()
    {
        var provider = new FakeHost(1100)
        {
            ItemFactory = index => index switch
            {
                0 => WithPresentation(Item(index), displayName: "First game"),
                1 => WithPresentation(Item(index), displayName: "Hidden game"),
                1099 => WithPresentation(Item(index), displayName: "Zebra Quest"),
                _ => Item(index),
            },
        };
        provider.SetHidden(Item(1).SavedId, true);
        var widget = Create(provider);
        await Interactive(widget);
        await Ready(widget, provider);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "library"));
        await Bounded(widget.WhenLibraryIdleAsync(), "initial library");
        var sequence = 151_000;
        async Task<string[]> Suggest(string text)
        {
            var field = PageNodes(widget, Snapshot(widget, ++sequence).Root)
                .Single(node => node.Id == "playnite-library.search");
            var reads = provider.Queries.Count;
            var result = await widget.OnSuggestTextAsync(new(field.Id, field.TextEntrySuggestions!.Key,
                Guid.NewGuid().ToString("N"), 1, text, MaximumValueLength: WidgetAppLibraryQuery.MaximumSearchTextLength),
                CancellationToken.None);
            Assert.IsFalse(result.Unavailable);
            Assert.AreEqual(reads, provider.Queries.Count);
            return result.Items.Select(item => item.Value).ToArray();
        }

        CollectionAssert.AreEqual(new[] { "Zebra Quest" }, await Suggest("zeb"));
        Assert.AreEqual(0, (await Suggest("hidden")).Length);
        await widget.OnActionAsync(new(PlayniteLibraryActions.SearchCommit, "playnite-library.search")
            { CommittedText = "Zebra" });
        await Bounded(widget.WhenLibraryIdleAsync(), "filtered library");
        Assert.AreEqual(1, widget.RenderState.Value.IndexedBrowse.Publication!.Query.Count);
        CollectionAssert.AreEqual(new[] { "First game" }, await Suggest("first"));
        Assert.AreEqual(0, (await Suggest("hidden")).Length);
        await Background(widget);
    }

    [TestMethod]
    public async Task LocalTitleSuggestionsAreBoundedDeduplicatedAndDoNotQueryProvider()
    {
        var provider = new FakeHost(4)
        {
            ItemFactory = index => WithPresentation(Item(index), displayName: index switch
            {
                0 => "Alpha",
                1 => "ALPHA",
                2 => "The Alpha Story",
                _ => new string('a', 94) + "\U0001F3AE Saga",
            }),
        };
        var widget = Create(provider);
        await Interactive(widget);
        await Ready(widget, provider);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "library"));
        await Bounded(widget.WhenLibraryIdleAsync(), "browse suggestions");
        var field = PageNodes(widget, Snapshot(widget, 150_001).Root).Single(node => node.Id == "playnite-library.search");
        var reads = provider.Queries.Count;
        var query = new TextSuggestionQuery(field.Id, field.TextEntrySuggestions!.Key,
            Guid.NewGuid().ToString("N"), 1, "Alp", 2, 120);
        var result = await widget.OnSuggestTextAsync(query, CancellationToken.None);
        Assert.AreEqual(2, result.Items.Count);
        Assert.IsTrue(result.Items[0].Value.Equals("Alpha", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual("The Alpha Story", result.Items[1].Value);
        Assert.AreEqual(reads, provider.Queries.Count);
        Assert.IsTrue(TextSuggestionContract.IsValid(result, 2, 120));
        var longTitle = await widget.OnSuggestTextAsync(query with { Text = "aaaa" }, CancellationToken.None);
        Assert.AreEqual(1, longTitle.Items.Count);
        Assert.IsTrue(TextSuggestionContract.IsValid(longTitle, 2, 120), "Truncation must preserve UTF-16 surrogate pairs.");
        Assert.IsTrue((await widget.OnSuggestTextAsync(query with { SourceKey = "retired" }, CancellationToken.None)).Unavailable);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await widget.OnSuggestTextAsync(query, cancelled.Token));
        await widget.OnActionAsync(new(PlayniteLibraryActions.HomeOpen, "home"));
        Assert.IsTrue((await widget.OnSuggestTextAsync(query, CancellationToken.None)).Unavailable);
        await Background(widget);
    }

    [TestMethod]
    public async Task FilterDraftCancelsWithoutQueryAndAppliesCombinedChangesOnce()
    {
        var provider = new FakeHost(8);
        var widget = Create(provider);
        await Interactive(widget);
        await Ready(widget, provider);
        await widget.OnActionAsync(new(PlayniteLibraryActions.BrowseOpen, "library"));
        await Bounded(widget.WhenLibraryIdleAsync(), "browse filters");
        var before = provider.Queries.Count;
        var owner = widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner;
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersOpen, PlayniteLibraryActions.FiltersOpen));
        Assert.IsTrue(Snapshot(widget, 150_000).Root.AnchoredPresentation?.SizeToContentHeight,
            "The filter dialog should fit its controls instead of reserving its maximum height.");
        await widget.OnActionAsync(new("playnite-library.filters.installed", "installed"));
        await widget.OnActionAsync(new("playnite-library.filters.recent", "recent"));
        Assert.AreEqual(before, provider.Queries.Count);
        Assert.IsFalse(widget.RenderState.Value.BrowseCollection.Query.InstalledOnly);
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersCancel, "cancel"));
        Assert.IsNull(widget.RenderState.Value.FilterDraft);
        Assert.AreSame(owner, widget.RenderState.Value.IndexedBrowse.Publication!.QueryOwner);
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersOpen, PlayniteLibraryActions.FiltersOpen));
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersApply, PlayniteLibraryActions.FiltersApply));
        Assert.AreEqual(before, provider.Queries.Count, "Applying an unchanged draft preserves the query.");
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersOpen, PlayniteLibraryActions.FiltersOpen));
        await widget.OnActionAsync(new("playnite-library.filters.installed", "installed"));
        await widget.OnActionAsync(new("playnite-library.filters.recent", "recent"));
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersApply, PlayniteLibraryActions.FiltersApply));
        await Bounded(widget.WhenLibraryIdleAsync(), "combined filters");
        Assert.AreEqual(before + 1, provider.Queries.Count);
        Assert.IsTrue(widget.RenderState.Value.BrowseCollection.Query.InstalledOnly);
        Assert.IsTrue(widget.RenderState.Value.BrowseCollection.RecentlyPlayed);
        Assert.AreEqual(PlayniteLibraryActions.FiltersOpen, Snapshot(widget, 150_002).InitialFocusId);
        await widget.OnActionAsync(new(PlayniteLibraryActions.FiltersOpen, PlayniteLibraryActions.FiltersOpen));
        await widget.OnActionAsync(new(PlayniteLibraryActions.HomeOpen, "home"));
        Assert.IsNull(widget.RenderState.Value.FilterDraft);
        await Background(widget);
    }

    [TestMethod]
    public async Task QuickPlayUsesExactIndexedGameWithoutAddingFocusJumpShortcuts()
    {
        var provider = new FakeHost(80);
        var widget = Create(provider);
        await Interactive(widget);
        await Ready(widget, provider);
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "quick-play");
        using var row = await host.AcquireAsync(PlayniteLibraryPresentation.HomeRailId, 63, 1);
        var item = row.Range.Items.Single();
        Assert.IsTrue(item.Root.Shortcuts.Any(shortcut =>
            shortcut.Button == ControllerButton.Y && shortcut.ActionId == PlayniteLibraryActions.QuickPlay));
        Assert.IsFalse(PageNodes(widget, host.CurrentSnapshot.Root).Any(node =>
            node.Shortcuts.Any(shortcut => shortcut.Button == ControllerButton.LeftStick)));
        Assert.AreEqual(WidgetOperationAdmission.Enqueued, row.RouteAction(item.Key, ControllerButton.Y));
        await WaitIndexed(() => provider.Launches.Count == 1);
        Assert.AreEqual("app-00063", provider.Launches.Single());
        await Background(widget);
    }

    [TestMethod]
    public async Task AchievementRowsDoNotRevealSecretsAndHaveNoPreview()
    {
        var provider = new FakeHost(1);
        var widget = Create(provider, out TestApplicationService application);
        application.AchievementsHandler = (_, _) => ValueTask.FromResult(new PlayniteAchievements(true, 1, 0,
            [new("Secret name", "Secret description", false, null, null, null, true)
                { Icon = @"C:\cache\secret.png", Progress = new(3, 10) }]));
        await Interactive(widget);
        await Ready(widget, provider);
        var game = PageNodes(widget, Snapshot(widget, 150_003).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "achievements");
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "achievement-preview");
        await widget.OnActionAsync(new(DetailAction + "achievement.search", "search") { CommittedText = "description" });
        host.PublishSnapshot();
        Assert.AreEqual(1, Nodes(host.CurrentSnapshot.Root).Single(node => node.Id == PlayniteAchievementBrowse.ListId).IndexedCollection!.Count,
            "Searching a secret's actual description must find its concealed row.");
        Assert.IsFalse(Nodes(host.CurrentSnapshot.Root).Any(node => node.Id == DetailAction + "preview-surface"));
        var entry = new PlayniteAchievementBrowse(widget.RenderState.Value.DetailsGeneration, widget.RenderState.Value.DetailsExtras).Rows[0];
        var rowSnapshot = new WidgetView(PlayniteAchievementPresentation.Row(entry, "test-row")).CreateSnapshot("test-row", 1);
        Assert.AreEqual(0, ViewSnapshotValidator.Validate(rowSnapshot).Count,
            string.Join("; ", ViewSnapshotValidator.Validate(rowSnapshot).Select(error => error.Path + ": " + error.Message)));
        using var preview = await host.AcquireAsync(PlayniteAchievementBrowse.ListId, 0, 1);
        var nodes = Nodes(preview.Range.Items.Single().Root).ToArray();
        Assert.IsFalse(nodes.Any(node => node.Text is "Secret name" or "Secret description"));
        Assert.IsTrue(nodes.Any(node => node.Text == "Secret achievement"));
        Assert.IsTrue(nodes[0].IsFocusable);
        Assert.IsFalse(nodes.Any(node => node.ArtworkHandle is not null || node.ImageSource is not null || node.Kind == ViewNodeKind.Progress));
        Assert.IsNull(await preview.ResolveArtworkSourceAsync(preview.Range.Items.Single().Key,
            PlayniteAchievementBrowse.IconHandle(PlayniteAchievementEntry.KeyFor(widget.RenderState.Value.DetailsExtras.Achievements!.Items[0]))));
        var field = Nodes(host.CurrentSnapshot.Root).Single(node => node.Id == PlayniteAchievementBrowse.SearchId);
        var query = new TextSuggestionQuery(field.Id, field.TextEntrySuggestions!.Key, Guid.NewGuid().ToString("N"), 1, "Secret");
        Assert.AreEqual(0, (await widget.OnSuggestTextAsync(query, default)).Items.Count);
        var key = preview.Range.Items.Single().Key;
        Assert.AreEqual(WidgetOperationAdmission.Enqueued, preview.RouteAction(key, ControllerButton.A));
        await WaitIndexed(() => widget.RenderState.Value.DetailsExtras.RevealedAchievements.Contains(key));
        host.PublishSnapshot();
        Assert.IsTrue((await widget.OnSuggestTextAsync(query, default)).Unavailable, "A retired suggestion source cannot leak into a newer editor.");
        using var revealed = await host.AcquireAsync(PlayniteAchievementBrowse.ListId, 0, 1);
        Assert.IsNull(revealed.Range.Items.Single().Root.ActionId);
        Assert.IsTrue(Nodes(revealed.Range.Items.Single().Root).Any(node => node.Text == "Secret description"));
        field = Nodes(host.CurrentSnapshot.Root).Single(node => node.Id == PlayniteAchievementBrowse.SearchId);
        Assert.AreEqual("Secret name", (await widget.OnSuggestTextAsync(query with { SourceKey = field.TextEntrySuggestions!.Key }, default)).Items.Single().Value);
        await Background(widget);
    }

    [TestMethod]
    public async Task AchievementReadingRowOwnsItsIconAndShowsDescriptionAndProgress()
    {
        var provider = new FakeHost(1);
        var widget = Create(provider, out TestApplicationService application);
        application.AchievementsHandler = (_, _) => ValueTask.FromResult(new PlayniteAchievements(true, 1, 0,
            [new("Steps", "Complete ten steps", false, null, 12.5, 20, false)
                { Icon = @"C:\cache\steps.png", Progress = new(3, 10) }])
                { Provider = PlayniteAchievementProvider.PlayniteAchievements });
        await Interactive(widget);
        await Ready(widget, provider);
        var game = PageNodes(widget, Snapshot(widget, 150_010).Root).First(node => node.ActionId == PlayniteLibraryActions.DetailsOpen);
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsOpen, game.Id));
        await widget.OnActionAsync(new(DetailAction + "tab.achievements", "tab"));
        await Bounded(widget.WhenDetailsIdleAsync(), "achievements");
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "achievement-icon");

        Assert.IsTrue(PageNodes(widget, host.CurrentSnapshot.Root).Any(node => node.Text == "PlayniteAchievements"));
        using var preview = await host.AcquireAsync(PlayniteAchievementBrowse.ListId, 0, 1);
        var row = preview.Range.Items.Single();
        var nodes = Nodes(row.Root).ToArray();
        var handle = PlayniteAchievementBrowse.IconHandle(PlayniteAchievementEntry.KeyFor(widget.RenderState.Value.DetailsExtras.Achievements!.Items[0]));
        Assert.IsTrue(nodes.Any(node => node.ArtworkHandle == handle.Value));
        Assert.IsTrue(nodes.Any(node => node.Kind == ViewNodeKind.Progress));
        Assert.IsNull(row.Root.ActionId);
        Assert.IsTrue(nodes.Any(node => node.Text == "Complete ten steps"));
        Assert.IsFalse(nodes.Any(node => node.ImageSource?.Contains("C:") == true || node.FocusPreviewKey is not null));
        var artwork = await preview.ResolveArtworkSourceAsync(row.Key, handle) as WidgetFileArtwork;
        Assert.IsNotNull(artwork);
        Assert.AreEqual(@"C:\cache\steps.png", artwork.Path);
        Assert.IsNull(await preview.ResolveArtworkSourceAsync(row.Key, new WidgetArtworkHandle("forged-icon")));
        await widget.OnActionAsync(new(PlayniteLibraryActions.DetailsClose, "close"));
        host.PublishSnapshot();
        Assert.IsNull(await preview.ResolveArtworkSourceAsync(row.Key, handle));
        await Background(widget);
    }
}
