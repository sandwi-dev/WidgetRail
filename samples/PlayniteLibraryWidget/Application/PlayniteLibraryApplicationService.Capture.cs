using System.Collections.ObjectModel;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.PlayniteLibrary;

internal sealed partial class PlayniteLibraryApplicationService
{
    public async ValueTask<PlayniteLibraryCapturedQuery> CaptureQueryAsync(WidgetAppLibraryQuery query,
        PlayniteLibraryQueryContext context, bool refresh, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(context);
        if (!Enum.IsDefined(context.Scope)) throw new ArgumentOutOfRangeException(nameof(context));
        token.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        token = lifetime.Token;
        // Copy mutable list members before awaiting provider work.
        query = query with { FavoriteSavedIds = Array.AsReadOnly(query.FavoriteSavedIds.ToArray()) };
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var (catalog, stale) = await LoadCatalogLockedAsync(refresh, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var games = Array.AsReadOnly(ApplyQuery(catalog.Games, query, context).Select(FreezeGame).ToArray());
            var authority = ProjectAuthority(catalog.Games, catalog.Categories);
            authority = authority with
            {
                FavoriteGameIds = Array.AsReadOnly(authority.FavoriteGameIds.ToArray()),
                HiddenGameIds = Array.AsReadOnly(authority.HiddenGameIds.ToArray()),
                Categories = Array.AsReadOnly(authority.Categories.Select(category => category with
                    { SavedIds = Array.AsReadOnly(category.SavedIds.ToArray()) }).ToArray()),
                CompletionStatuses = new ReadOnlyDictionary<string, string?>(
                    authority.CompletionStatuses.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)),
            };
            var retrievedAt = catalog.RetrievedAt;
            var generation = Interlocked.Read(ref _connectionGeneration);
            var mutationRevision = Interlocked.Read(ref _lastGoodMutationRevision);
            var revision = catalog.Revision;
            var providerRevision = catalog.ProviderRevision;
            return new(query, context, games, authority, Array.AsReadOnly(ProjectSources(catalog, stale)),
                catalog.Revision, retrievedAt, stale,
                game =>
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (generation != Interlocked.Read(ref _connectionGeneration))
                        throw new WidgetCapabilityException("invalid_cursor", "The Playnite connection changed. Refresh the library.");
                    return PlayniteLibraryItem.From(Project(game, stale, registerArtwork: false, retrievedAt,
                        discoverLogo: !stale && context.Scope is (PlayniteLibraryQueryScope.Home or PlayniteLibraryQueryScope.RecentlyPlayed)));
                }, (game, handle, cancellation) => ResolveCapturedArtworkAsync(game, handle, generation, cancellation),
                (game, handle, cancellation) => ResolveCapturedArtworkSourceAsync(game, handle, generation, cancellation))
            {
                RecentCaptureGames = !stale && context.Scope is (PlayniteLibraryQueryScope.Home or PlayniteLibraryQueryScope.RecentlyPlayed)
                    ? PlayniteLibraryCapturedQuery.SelectRecentCaptureGames(catalog.Games) : [],
                CanReuseOnTabEntry = () => !stale && !_disposed && providerRevision is not null &&
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - retrievedAt is >= 0 and < 30_000 &&
                    generation == Interlocked.Read(ref _connectionGeneration) &&
                    mutationRevision == Interlocked.Read(ref _catalogMutationRevision) &&
                    Volatile.Read(ref _lastGood) is { } latest &&
                    latest.ProviderRevision == providerRevision && latest.Revision == revision,
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (ObjectDisposedException) { throw; }
        catch (Exception error) { throw Safe(error); }
        finally { _gate.Release(); }
    }

    // Caller owns _gate. Publication is atomic; a failed refresh cannot expose
    // a partially fetched catalog to either cursor or captured query consumers.
    private async ValueTask<(Catalog Catalog, bool Stale)> LoadCatalogLockedAsync(bool refresh, CancellationToken token)
    {
        var generation = Interlocked.Read(ref _connectionGeneration);
        try
        {
            var mutationRevision = Interlocked.Read(ref _catalogMutationRevision);
            if (refresh || _lastGood is null || Interlocked.Read(ref _lastGoodMutationRevision) != mutationRevision)
            {
                var catalog = await FetchCatalogAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (generation != Interlocked.Read(ref _connectionGeneration))
                    throw new WidgetCapabilityException("invalid_cursor", "The Playnite connection changed. Refresh the library.");
                _lastGood = catalog;
                Interlocked.Exchange(ref _lastGoodMutationRevision, mutationRevision);
            }
            return (_lastGood, false);
        }
        catch (Exception error) when (generation == Interlocked.Read(ref _connectionGeneration) && CanRetain(error, token) && _lastGood is not null)
        { return (_lastGood, true); }
    }

    private static WidgetAppLibrarySource[] ProjectSources(Catalog catalog, bool stale) => catalog.Games
        .Select(game => game.Source).Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
        .Take(PlayniteLibraryPrivateState.MaximumProvenSources)
        .Select(value => new WidgetAppLibrarySource(SourceId(value), value,
            stale ? WidgetAppLibrarySourceHealth.Degraded : WidgetAppLibrarySourceHealth.Healthy,
            catalog.Sequence, stale ? "stale_last_good" : "connected")
        {
            AccountState = WidgetAppLibrarySourceAccountState.NotApplicable,
            LastSuccessfulRefreshAtUnixMilliseconds = catalog.RetrievedAt,
        }).ToArray();

    private static PlayniteBridgeGame FreezeGame(PlayniteBridgeGame game) => game with
    {
        Categories = Array.AsReadOnly(game.Categories.ToArray()),
        Genres = Array.AsReadOnly(game.Genres.ToArray()), Platforms = Array.AsReadOnly(game.Platforms.ToArray()),
        Developers = Array.AsReadOnly(game.Developers.ToArray()), Publishers = Array.AsReadOnly(game.Publishers.ToArray()),
        Features = Array.AsReadOnly(game.Features.ToArray()), Tags = Array.AsReadOnly(game.Tags.ToArray()),
        Series = Array.AsReadOnly(game.Series.ToArray()), AgeRatings = Array.AsReadOnly(game.AgeRatings.ToArray()),
        Links = Array.AsReadOnly(game.Links.ToArray()),
    };

    private static string ArtworkHandle(string gameId, string revision, PlayniteBridgeArtworkKind kind) =>
        kind == PlayniteBridgeArtworkKind.Logo
            ? "playnite.logo." + ContentId("wordmark-handle", gameId, revision)
            : ContentId("artwork-handle", gameId, revision, kind.ToString());

    private string ArtworkRevision(PlayniteBridgeGame game) => ContentId("artwork-revision", game.Id,
        GameRevision(game), Interlocked.Read(ref _connectionGeneration).ToString(System.Globalization.CultureInfo.InvariantCulture));

    private ValueTask<WidgetArtworkSource?> ResolveCapturedArtworkSourceAsync(PlayniteBridgeGame game,
        WidgetArtworkHandle handle, long generation, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        if (generation != Interlocked.Read(ref _connectionGeneration)) return ValueTask.FromResult<WidgetArtworkSource?>(null);
        var revision = ArtworkRevision(game);
        if (handle.Value.StartsWith("playnite.logo.", StringComparison.Ordinal))
        {
            // The captured query already verified the handle against the published row.
            return ResolveArtworkSourceCoreAsync(handle, new(game.Id, LogoRevision(game, revision), PlayniteBridgeArtworkKind.Logo, generation, game.LocalMedia),
                captured: true, token);
        }
        foreach (var kind in new[] { PlayniteBridgeArtworkKind.Cover, PlayniteBridgeArtworkKind.Background })
            if (string.Equals(handle.Value, ArtworkHandle(game.Id, revision, kind), StringComparison.Ordinal))
                return ResolveArtworkSourceCoreAsync(handle, new(game.Id, revision, kind, generation), captured: true, token);
        return ValueTask.FromResult<WidgetArtworkSource?>(null);
    }

    private ValueTask<WidgetEncodedArtwork?> ResolveCapturedArtworkAsync(PlayniteBridgeGame game,
        WidgetArtworkHandle handle, long generation, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        if (generation != Interlocked.Read(ref _connectionGeneration)) return ValueTask.FromResult<WidgetEncodedArtwork?>(null);
        var revision = ArtworkRevision(game);
        if (handle.Value.StartsWith("playnite.logo.", StringComparison.Ordinal))
        {
            // The captured query already verified the handle against the published row.
            return ResolveArtworkCoreAsync(handle, new(game.Id, LogoRevision(game, revision), PlayniteBridgeArtworkKind.Logo, generation, game.LocalMedia),
                captured: true, token);
        }
        foreach (var kind in new[] { PlayniteBridgeArtworkKind.Cover, PlayniteBridgeArtworkKind.Background })
            if (string.Equals(handle.Value, ArtworkHandle(game.Id, revision, kind), StringComparison.Ordinal))
                return ResolveArtworkCoreAsync(handle, new(game.Id, revision, kind, generation), captured: true, token);
        return ValueTask.FromResult<WidgetEncodedArtwork?>(null);
    }
}
