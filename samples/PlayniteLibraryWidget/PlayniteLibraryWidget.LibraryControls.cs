using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.PlayniteLibrary;

public sealed partial class PlayniteLibraryWidget
{
    private GameSuggestionSource? gameSuggestions;

    private sealed class GameSuggestionSource(
        IReadOnlyList<(string Id, string Name)> titles,
        IReadOnlyList<string> hiddenIds,
        IReadOnlyList<PlayniteLibraryTitleOverride> overrides)
    {
        private TextSuggestionCatalog? catalog;
        internal string Key { get; } = "playnite.games." + Guid.NewGuid().ToString("N");
        internal TextSuggestionCatalog Catalog => LazyInitializer.EnsureInitialized(ref catalog, Build);

        internal bool Matches(PlayniteLibraryAuthorityProjection authority, PlayniteLibraryPrivateState organization) =>
            ReferenceEquals(titles, authority.GameTitles) &&
            (ReferenceEquals(hiddenIds, authority.HiddenGameIds) || hiddenIds.SequenceEqual(authority.HiddenGameIds)) &&
            (ReferenceEquals(overrides, organization.TitleOverrides) || overrides.SequenceEqual(organization.TitleOverrides));

        private TextSuggestionCatalog Build()
        {
            var hidden = hiddenIds.ToHashSet(StringComparer.Ordinal);
            var renamed = overrides.ToDictionary(item => item.SavedId, item => item.Title, StringComparer.Ordinal);
            const int limit = WidgetAppLibraryQuery.MaximumSearchTextLength;
            var entries = titles.Where(game => !hidden.Contains(game.Id))
                .Select(game => (game.Id, Title: PlayniteLibraryOrganizationPolicy.BoundedDisplay(
                    renamed.GetValueOrDefault(game.Id, game.Name), limit)))
                .DistinctBy(game => game.Title, StringComparer.OrdinalIgnoreCase)
                .Select(game => new TextSuggestion(PlayniteLibraryIdentity.Key(game.Id).Value, game.Title, game.Title))
                .Where(item => TextSuggestionContract.IsValid(new([item]), 1, limit));
            return new(entries, TextSuggestionMatchField.Value);
        }
    }

    private string PrepareGameSuggestions()
    {
        if (gameSuggestions?.Matches(_presentationAuthority, _organization) != true)
            gameSuggestions = new(_presentationAuthority.GameTitles, _presentationAuthority.HiddenGameIds, _organization.TitleOverrides);
        return gameSuggestions.Key;
    }

    public override ValueTask<TextSuggestionResult> OnSuggestTextAsync(TextSuggestionQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (query.FieldId == GameSearchField) return SuggestCaptureGames(query, cancellationToken);
        if (query.FieldId == Hub + ".search") return SuggestHubGames(query, cancellationToken);
        if (query.FieldId == PlayniteAchievementBrowse.SearchId) return SuggestAchievements(query, cancellationToken);
        bool Current(GameSuggestionSource source) =>
            LifecycleState == WidgetLifecycleState.Interactive && _navigation.Value.Route == PlayniteLibraryRoute.Browse &&
            _model.Value.DetailsItem is null && _model.Value.FilterDraft is null &&
            query.FieldId == "playnite-library.search" && query.SourceKey == source.Key &&
            ReferenceEquals(source, gameSuggestions) && source.Matches(_presentationAuthority, _organization);

        GameSuggestionSource source;
        lock (_gate)
        {
            if (gameSuggestions is not { } active || !Current(active))
                return ValueTask.FromResult(TextSuggestionResult.NotAvailable);
            source = active;
        }

        var result = string.IsNullOrWhiteSpace(query.Text) ? TextSuggestionResult.Empty :
            source.Catalog.Search(query, cancellationToken);
        lock (_gate)
            return ValueTask.FromResult(Current(source) ? result : TextSuggestionResult.NotAvailable);
    }

    private bool TryHandleLibraryControls(WidgetActionEvent action)
    {
        lock (_gate) return HandleLibraryControlsCore(action);
    }
    private bool HandleLibraryControlsCore(WidgetActionEvent action)
    {
        if (!action.ActionId.StartsWith("playnite-library.filters.", StringComparison.Ordinal)) return false;
        if (LifecycleState != WidgetLifecycleState.Interactive || _navigation.Value.Route != PlayniteLibraryRoute.Browse) return true;
        var local = _model.Value;
        if (action.ActionId == PlayniteLibraryActions.FiltersOpen)
        {
            _model.Update(state => state with { FilterDraft = new(state.BrowseCollection, state.ActiveCategoryId) });
            return true;
        }
        if (action.ActionId == PlayniteLibraryActions.FiltersCancel)
        {
            _model.Update(state => state with { FilterDraft = null });
            return true;
        }
        if (action.ActionId == PlayniteLibraryActions.AllGames)
        {
            ApplyBrowseFilters(new(new(local.BrowseCollection.Query with { InstalledOnly = false, SourceAttribution = null }), null));
            return true;
        }
        if (local.FilterDraft is not { } draft) return true;
        if (action.ActionId == PlayniteLibraryActions.FiltersApply) { ApplyBrowseFilters(draft); return true; }
        var next = action.ActionId switch
        {
            "playnite-library.filters.installed" => draft with { Collection = draft.Collection with
                { Query = draft.Collection.Query with { InstalledOnly = !draft.Collection.Query.InstalledOnly } } },
            "playnite-library.filters.favorites" => draft with { Collection = draft.Collection.ToggleFavorites(BrowseGames) },
            "playnite-library.filters.recent" => draft with { Collection = draft.Collection with
                { Selected = null, RecentlyPlayedOnly = !draft.Collection.RecentlyPlayed } },
            "playnite-library.filters.reset" => new(new(local.BrowseCollection.Query with { InstalledOnly = false, SourceAttribution = null }), null),
            _ => draft,
        };
        const string prefix = "playnite-library.filters.draft.";
        if (action.ActionId.StartsWith(prefix, StringComparison.Ordinal))
        {
            var selected = action.ActionId[prefix.Length..];
            if (selected == PlayniteLibraryActions.CategoryAll) next = draft with { CategoryId = null };
            else if (PlayniteLibraryActions.TryParseCategoryOpen(selected, out var category) &&
                     PresentationOrganizationLocked().Categories.Any(item => item.Id == category))
                next = draft with { CategoryId = category };
            else if (selected.StartsWith(PlayniteLibraryActions.SourceOptionPrefix, StringComparison.Ordinal))
            {
                var sources = PlayniteLibrarySourceCatalog.SelectOptions(_organization.ProvenSources, local.SourceObservations, draft.Collection.Query.SourceAttribution);
                var source = sources.FirstOrDefault(value => PlayniteLibraryActions.SourceOption(value) == selected);
                if (selected == PlayniteLibraryActions.SourceAll || source is not null)
                    next = draft with { Collection = draft.Collection with { Query = draft.Collection.Query with { SourceAttribution = source } } };
            }
        }
        _model.Update(state => state with { FilterDraft = next });
        return true;
    }

    private void ApplyBrowseFilters(PlayniteLibraryFilterDraft draft)
    {
        var current = _model.Value;
        if (draft.CategoryId is not null && !PresentationOrganizationLocked().Categories.Any(category => category.Id == draft.CategoryId))
            draft = draft with { CategoryId = null };
        var changed = !SameCollectionQuery(current.BrowseCollection, draft.Collection) || current.ActiveCategoryId != draft.CategoryId;
        var reload = changed ? CreateBrowseReload() : null;
        _model.Update(state => state with { FilterDraft = null, BrowseCollection = draft.Collection,
            ActiveCategoryId = draft.CategoryId, ActiveBrowseReload = reload ?? state.ActiveBrowseReload,
            BrowseInitialFocusId = changed ? PlayniteLibraryActions.FiltersOpen : state.BrowseInitialFocusId });
        if (changed) ReloadQuery(retainCurrentItems: false);
    }
}
