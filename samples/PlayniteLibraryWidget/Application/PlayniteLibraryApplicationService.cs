using System.Security.Cryptography;
using System.Text;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.PlayniteLibrary;

internal sealed partial class PlayniteLibraryApplicationService(
    IPlayniteLibraryBridgeClient client,
    PlayniteLibraryStateFileStore state,
    IPlayniteLibraryArtworkDiagnostics? artworkDiagnostics = null,
    long artworkCacheBytes = PlayniteArtworkContentCache.MaximumRetainedBytes)
    : IPlayniteLibraryApplicationService
{
    private const int RegisteredArtworkRolesPerGame = 3;
    private const int MaximumArtworkEntries =
        (PlayniteLibraryWidget.MaximumRetainedItems * 2 +
         WidgetAppLibraryService.MaximumSavedItems +
         PlayniteLibraryPrivateState.MaximumExcludedItems) *
        RegisteredArtworkRolesPerGame;
    private const int MaximumArtworkTransitionEntries =
        (WidgetAppLibraryService.MaximumPageSize + WidgetAppLibraryService.MaximumSavedItems) *
        RegisteredArtworkRolesPerGame;
    private const int MaximumCategoryMemberships = PlayniteBridgeClient.MaximumGames;
    private readonly IPlayniteLibraryBridgeClient _client = client ??
        throw new ArgumentNullException(nameof(client));
    private readonly PlayniteLibraryStateFileStore _state = state ??
        throw new ArgumentNullException(nameof(state));
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, ArtworkRegistration> _artwork =
        new(StringComparer.Ordinal);
    private readonly PlayniteArtworkContentCache _artworkContent =
        new(artworkCacheBytes);
    private readonly Queue<string> _artworkOrder = [];
    private readonly object _artworkGate = new();
    private readonly SemaphoreSlim _artworkWork = new(4, 4);
    private readonly CancellationTokenSource _lifetime = new();
    private volatile bool _disposed;
    private readonly object _disposeGate = new();
    private Task? _disposeTask;
    private HashSet<string> _pinnedArtwork = new(StringComparer.Ordinal);
    private Catalog? _lastGood;
    // One active traversal per bounded query scope keeps Home independent of
    // Browse and retires replaced queries without an unbounded snapshot cache.
    private sealed record Traversal(string Id, WidgetAppLibraryQuery Query,
        PlayniteLibraryQueryContext Context, PlayniteBridgeGame[] Items);
    private readonly Dictionary<PlayniteLibraryQueryScope, Traversal> _traversals = [];
    private long _catalogMutationRevision;
    private long _connectionGeneration;
    private readonly object _connectionGate = new();
    private CancellationTokenSource _connectionLifetime = new();
    private CancellationTokenSource ConnectionScope(CancellationToken caller)
    {
        lock (_connectionGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return CancellationTokenSource.CreateLinkedTokenSource(caller, _connectionLifetime.Token, _lifetime.Token);
        }
    }
    private long _lastGoodMutationRevision;
    private readonly IPlayniteLibraryArtworkDiagnostics _artworkDiagnostics =
        artworkDiagnostics ?? PlayniteLibraryArtworkDiagnostics.None;
    private static readonly WidgetEncodedArtwork NeutralArtwork = new(
        WidgetArtworkContentType.Png,
        Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNgYGBgAAAABQAB" +
            "eqhXUAAAAABJRU5ErkJggg=="));

    public bool OwnsArtworkContent => true;
    public async ValueTask ResetConnectionCacheAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Interlocked.Increment(ref _connectionGeneration);
        CancellationTokenSource previous;
        lock (_connectionGate) { previous = _connectionLifetime; _connectionLifetime = new(); }
        previous.Cancel(); previous.Dispose();
        if (_client is PlayniteBridgeClient bridge) bridge.ResetConnection();
        await _gate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        try
        {
            _lastGood = null;
            Interlocked.Exchange(ref lastEventPosition, null);
            _traversals.Clear();
            InvalidateCatalog();
            lock (_artworkGate)
            {
                _artwork.Clear();
                _artworkOrder.Clear();
                _pinnedArtwork.Clear();
                _artworkContent.Clear();
            }
        }
        finally { _gate.Release(); }
    }

    public async ValueTask<WidgetArtworkSource?> ResolveArtworkSourceAsync(WidgetArtworkHandle handle, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArtworkRegistration? registration;
        lock (_artworkGate) _artwork.TryGetValue(handle.Value, out registration);
        if (registration is null) return null;
        return await ResolveArtworkSourceCoreAsync(handle, registration, false, token).ConfigureAwait(false);
    }

    private async ValueTask<WidgetArtworkSource?> ResolveArtworkSourceCoreAsync(
        WidgetArtworkHandle handle, ArtworkRegistration registration, bool captured, CancellationToken token)
    {
        if (registration.ConnectionGeneration != Interlocked.Read(ref _connectionGeneration)) return null;
        if (registration.Kind == PlayniteBridgeArtworkKind.Logo)
            return await ResolveArtworkCoreAsync(handle, registration, captured, token).ConfigureAwait(false);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var file = await _client.ResolveArtworkFileAsync(registration.GameId, registration.Kind, lifetime.Token).ConfigureAwait(false);
        lifetime.Token.ThrowIfCancellationRequested();
        if (registration.ConnectionGeneration != Interlocked.Read(ref _connectionGeneration)) return null;
        if (!captured)
            lock (_artworkGate)
                if (!_artwork.TryGetValue(handle.Value, out var current) || !ReferenceEquals(current, registration)) return null;
        return file is not null ? file :
            await ResolveArtworkCoreAsync(handle, registration, captured, lifetime.Token).ConfigureAwait(false);
    }

    internal long RetainedArtworkBytes
    {
        get { lock (_artworkGate) return _artworkContent.RetainedBytes; }
    }

    internal int RetainedArtworkEntryCount
    {
        get { lock (_artworkGate) return _artworkContent.Count; }
    }

    internal bool IsArtworkContentRetained(string handle)
    {
        lock (_artworkGate) return _artworkContent.Contains(handle);
    }

    public void PinArtworkHandles(IReadOnlyList<string> handles)
    {
        ArgumentNullException.ThrowIfNull(handles);
        var memoryEvents = new List<PlayniteArtworkMemoryEvent>();
        lock (_artworkGate)
        {
            var nextPinnedArtwork = handles.Where(_artwork.ContainsKey)
                .Take(MaximumArtworkEntries)
                .ToHashSet(StringComparer.Ordinal);
            var orderChanged = false;
            foreach (var retiredHandle in _pinnedArtwork.Except(nextPinnedArtwork))
                orderChanged |= RemoveArtworkLocked(retiredHandle, memoryEvents);
            _pinnedArtwork = nextPinnedArtwork;
            if (orderChanged) CompactArtworkOrderLocked();
            TrimArtworkLocked(
                MaximumArtworkEntries + MaximumArtworkTransitionEntries,
                memoryEvents);
        }
        RecordMemory(memoryEvents);
    }

    public async ValueTask<WidgetAppLibraryPage> QueryAsync(
        WidgetAppLibraryQuery query,
        WidgetCollectionCursor? cursor,
        WidgetCursorDirection? direction,
        int limit,
        bool refresh,
        CancellationToken cancellationToken) => (await QueryWithAuthorityAsync(
            query, new(PlayniteLibraryQueryScope.Library), cursor, direction,
            limit, refresh, cancellationToken).ConfigureAwait(false)).Page;

    public async ValueTask<PlayniteLibraryQueryResult> QueryWithAuthorityAsync(
        WidgetAppLibraryQuery query,
        PlayniteLibraryQueryContext context,
        WidgetCollectionCursor? cursor,
        WidgetCursorDirection? direction,
        int limit,
        bool refresh,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(context);
        if (!Enum.IsDefined(context.Scope)) throw new ArgumentOutOfRangeException(nameof(context));
        if (limit is < 1 or > WidgetAppLibraryService.MaximumPageSize)
            throw new ArgumentOutOfRangeException(nameof(limit));
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        cancellationToken = lifetime.Token;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            var (catalog, stale) = await LoadCatalogLockedAsync(refresh, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            Traversal traversal;
            int offset;
            if (direction is null)
            {
                traversal = new(Guid.NewGuid().ToString("N"),
                    query with { FavoriteSavedIds = query.FavoriteSavedIds.ToArray() }, context,
                    ApplyQuery(catalog.Games, query, context).ToArray());
                _traversals[context.Scope] = traversal;
                offset = 0;
            }
            else
            {
                if (!_traversals.TryGetValue(context.Scope, out var existing) ||
                    existing.Context != context || !SameQuery(existing.Query, query))
                    throw new WidgetCapabilityException("invalid_cursor", "Refresh the library to continue browsing.");
                traversal = existing;
                offset = CursorOffset(cursor, traversal);
            }
            var current = catalog.Games.ToDictionary(game => game.Id, StringComparer.Ordinal);
            var pageItems = traversal.Items.Skip(offset).Take(limit)
                .Select(game => current.TryGetValue(game.Id, out var updated)
                    ? Project(updated, stale) : Project(game, stale: true)).ToArray();
            var before = offset == 0 ? null : Cursor(traversal, Math.Max(0, offset - limit));
            var after = offset + pageItems.Length >= traversal.Items.Length
                ? null
                : Cursor(traversal, offset + pageItems.Length);
            var sources = ProjectSources(catalog, stale);
            var page = new WidgetAppLibraryPage(
                pageItems, before, after, catalog.Revision) { Sources = sources };
            return new(page, ProjectAuthority(catalog), stale)
            {
                MatchingGameCount = traversal.Items.Length,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw Safe(exception);
        }
        finally { _gate.Release(); }
    }

    public async ValueTask<IReadOnlyList<WidgetAppLibraryItem>> ResolveSavedAsync(
        IReadOnlyList<string> savedIds,
        CancellationToken cancellationToken)
    {
        using var connection = ConnectionScope(cancellationToken);
        cancellationToken = connection.Token;
        ArgumentNullException.ThrowIfNull(savedIds);
        if (savedIds.Count > WidgetAppLibraryService.MaximumSavedItems)
            throw new ArgumentOutOfRangeException(nameof(savedIds));
        var result = new List<WidgetAppLibraryItem>();
        foreach (var value in savedIds.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlayniteBridgeGame? game;
            try { game = await _client.ResolveGameAsync(value, cancellationToken)
                    .ConfigureAwait(false); }
            catch (PlayniteBridgeDataException exception) when (
                exception.Code == "game_not_found") { continue; }
            if (game is not null) result.Add(Project(game, stale: false));
        }
        return result;
    }

    public ValueTask<WidgetRunningAppObservation> ObserveRunningAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new WidgetRunningAppObservation([], "playnite-unavailable"));
    }

    public ValueTask<WidgetAppLibraryItem?> ConfirmRunningAsync(
        string savedId,
        string revision,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = savedId;
        _ = revision;
        return ValueTask.FromResult<WidgetAppLibraryItem?>(null);
    }

    public async ValueTask<WidgetAppLaunchObservation> LaunchObservedAsync(
        string appId,
        WidgetAppLaunchOverlayBehavior overlayBehavior,
        CancellationToken cancellationToken)
    {
        using var connection = ConnectionScope(cancellationToken);
        cancellationToken = connection.Token;
        _ = overlayBehavior;
        try
        {
            var game = await _client.ResolveGameAsync(appId, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (game is null || !game.IsInstalled)
                throw new PlayniteBridgeDataException("game_not_found");
            if (!await _client.LaunchAsync(game.Id, cancellationToken).ConfigureAwait(false))
                throw new PlayniteBridgeDataException("game_not_found");
            // Callers without a foreground widget action only receive launch admission.
            return new(WidgetAppLaunchObservationState.RequestAccepted,
                SupportsRunning: false, SupportsEnded: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { throw Safe(exception); }
    }

    public ValueTask<WidgetEncodedArtwork?> ResolveArtworkAsync(
        WidgetArtworkHandle handle,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        ArtworkRegistration? registration;
        lock (_artworkGate) _artwork.TryGetValue(handle.Value, out registration);
        if (registration is null)
        {
            _artworkDiagnostics.Record("authority", "unknown-handle", 1, "unknown");
            return ValueTask.FromResult<WidgetEncodedArtwork?>(null);
        }
        return ResolveArtworkCoreAsync(handle, registration, captured: false, cancellationToken);
    }

    private async ValueTask<WidgetEncodedArtwork?> ResolveArtworkCoreAsync(WidgetArtworkHandle handle,
        ArtworkRegistration registration, bool captured, CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = lifetime.Token;
        await _artworkWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            if (registration.ConnectionGeneration != Interlocked.Read(ref _connectionGeneration)) return null;
            WidgetEncodedArtwork? cached;
            lock (_artworkGate)
            {
                if (!captured && (!_artwork.TryGetValue(handle.Value, out var current) || !ReferenceEquals(current, registration)))
                    return null;
                _artworkContent.TryGet(handle.Value, out cached);
            }
            if (cached is not null)
            {
                _artworkDiagnostics.RecordMemory(new(
                    PlayniteArtworkMemoryEventKind.Hit,
                    Role(registration.Kind),
                    cached.Bytes.Length));
                return cached;
            }
            _artworkDiagnostics.RecordMemory(new(
                PlayniteArtworkMemoryEventKind.Miss, Role(registration.Kind)));
            if (registration.Kind == PlayniteBridgeArtworkKind.Logo)
            {
                // Home catalog rows have no local-media details. Only the focused summary
                // requests this handle; resolving a page of posters never reads game details.
                var media = registration.Media;
                if (media == null)
                {
                    var detail = await _client.ResolveGameAsync(registration.GameId, token).ConfigureAwait(false);
                    if (detail?.Id != registration.GameId) return null;
                    media = detail.LocalMedia;
                }
                token.ThrowIfCancellationRequested();
                if (media is not { Logo: { } path, LogoRevision: not null } ||
                    registration.ConnectionGeneration != Interlocked.Read(ref _connectionGeneration)) return null;
                var logo = await ReadWordmarkAsync(path, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (registration.ConnectionGeneration != Interlocked.Read(ref _connectionGeneration)) return null;
                if (logo != null) CacheArtworkIfCurrent(handle.Value, registration, logo, captured);
                return logo;
            }
            var result = await _client.ResolveArtworkAsync(
                    registration.GameId, registration.Kind, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var backgroundNotFound = false;
            if (registration.ConnectionGeneration != Interlocked.Read(ref _connectionGeneration)) return null;
            if (result.Artwork is null && registration.Kind == PlayniteBridgeArtworkKind.Background &&
                result.Code == "not-found")
            {
                // Playnite may not have a separate backdrop. Only that exact,
                // same-game absence may fall back to its cover; malformed and
                // unsupported payloads remain isolated failures.
                backgroundNotFound = true;
                _artworkDiagnostics.RecordMemory(new(
                    PlayniteArtworkMemoryEventKind.BackgroundToCoverFallback,
                    PlayniteArtworkRole.Background));
                result = await _client.ResolveArtworkAsync(
                        registration.GameId, PlayniteBridgeArtworkKind.Cover,
                        token)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
            if (registration.ConnectionGeneration != Interlocked.Read(ref _connectionGeneration)) return null;
            if (backgroundNotFound && result.Artwork is null && result.Code == "not-found")
            {
                CacheArtworkIfCurrent(handle.Value, registration, NeutralArtwork, captured);
                _artworkDiagnostics.Record("resolve", "not-found-neutral", 1, "tiny");
                return NeutralArtwork;
            }
            if (result.Artwork is null)
            {
                _artworkDiagnostics.Record("resolve", result.Code, 1, result.SizeClass);
                return null;
            }
            CacheArtworkIfCurrent(handle.Value, registration, result.Artwork, captured);
            return result.Artwork;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsArtworkFailure(exception))
        {
            _artworkDiagnostics.Record("resolve", ArtworkFailureCode(exception), 1,
                "unknown");
            return null;
        }
        finally { _artworkWork.Release(); }
    }

    private static bool IsArtworkFailure(Exception exception) => exception is
        PlayniteBridgeDataException or PlayniteBridgeTransportException or
        HttpRequestException or IOException or InvalidOperationException;

    internal static string ArtworkFailureCode(Exception exception) => exception switch
    {
        PlayniteBridgeDataException data when data.Code == "game_not_found" => "not-found",
        PlayniteBridgeDataException data when data.Code == "playnite_unavailable" =>
            "provider-unavailable",
        PlayniteBridgeTransportException transport when transport.IsOverBudget =>
            "response-over-budget",
        PlayniteBridgeTransportException transport when transport.IsMalformed =>
            "response-over-budget-or-malformed",
        PlayniteBridgeTransportException transport when
            transport.InnerException is OperationCanceledException => "timeout",
        PlayniteBridgeTransportException => "transport-failure",
        HttpRequestException => "transport-failure",
        IOException => "io-failure",
        _ => "unexpected-failure",
    };

    public ValueTask<WidgetAppLibraryItem?> SetFavoriteAsync(
        string gameId, bool favorite, CancellationToken cancellationToken) =>
        MutateAsync(gameId,
            (id, token) => _client.SetFavoriteAsync(id, favorite, token),
            cancellationToken);

    public ValueTask<WidgetAppLibraryItem?> SetHiddenAsync(
        string gameId, bool hidden, CancellationToken cancellationToken) =>
        MutateAsync(gameId,
            (id, token) => _client.SetHiddenAsync(id, hidden, token),
            cancellationToken);

    public async ValueTask<WidgetAppLibraryItem?> SetCategoryMembershipAsync(
        string gameId,
        string categoryName,
        bool included,
        CancellationToken cancellationToken)
    {
        using var connection = ConnectionScope(cancellationToken);
        cancellationToken = connection.Token;
        try
        {
            var normalizedName = NormalizeProviderCategoryName(categoryName) ??
                throw new ArgumentException("Category is invalid.", nameof(categoryName));
            var current = await _client.ResolveGameAsync(gameId, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current is null) return null;
            var categories = current.Categories
                .Where(name => !string.Equals(
                    name, normalizedName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (included)
            {
                if (categories.Count >= PlayniteBridgeClient.MaximumCategoriesPerGame)
                    return null;
                categories.Add(normalizedName);
            }
            InvalidateCatalog();
            var changed = await _client.SetCategoriesAsync(
                    current.Id, categories, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (changed is null || !string.Equals(
                    changed.Id, current.Id, StringComparison.Ordinal) ||
                changed.Categories.Contains(
                    normalizedName, StringComparer.OrdinalIgnoreCase) != included)
                return null;
            return Project(changed, stale: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { throw Safe(exception); }
    }

    public ValueTask<WidgetAppLibraryItem?> SetCompletionStatusAsync(
        string gameId,
        string completionStatus,
        CancellationToken cancellationToken) => MutateAsync(gameId,
        (id, token) => _client.SetCompletionStatusAsync(id, completionStatus, token),
        cancellationToken);

    public async ValueTask<PlayniteLibraryCategory?> CreateCategoryAsync(
        string name,
        CancellationToken cancellationToken)
    {
        using var connection = ConnectionScope(cancellationToken);
        cancellationToken = connection.Token;
        try
        {
            var requestedName = NormalizeProviderCategoryName(name) ??
                throw new ArgumentException("Category is invalid.", nameof(name));
            InvalidateCatalog();
            var value = await _client.CreateCategoryAsync(requestedName, cancellationToken)
                .ConfigureAwait(false);
            if (value is null || !Guid.TryParse(value.Id, out var id) ||
                NormalizeProviderCategoryName(value.Name) is not { } normalizedName ||
                !string.Equals(normalizedName, value.Name, StringComparison.Ordinal) ||
                !string.Equals(normalizedName, requestedName, StringComparison.Ordinal))
                return null;
            return new(CategoryId(id), normalizedName, []);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { throw Safe(exception); }
    }

    public async ValueTask<IReadOnlyList<string>> GetCompletionStatusesAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return (await _client.ListCompletionStatusesAsync(cancellationToken)
                    .ConfigureAwait(false))
                .Select(value => value.Name).ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { throw Safe(exception); }
    }

    public ValueTask<WidgetPrivateStateValue<PlayniteLibraryPrivateState>> ReadStateAsync(
        CancellationToken cancellationToken) => _state.ReadAsync(cancellationToken);

    public ValueTask<WidgetPrivateStateMutation> WriteStateAsync(
        PlayniteLibraryPrivateState state,
        long? expectedRevision,
        CancellationToken cancellationToken) =>
        _state.WriteAsync(state, expectedRevision, cancellationToken);

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate) return new(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        _disposed = true;
        try { await _lifetime.CancelAsync().ConfigureAwait(false); }
        finally
        {
            try { await Task.WhenAll(storeClient.DisposeAsync().AsTask(), _client.DisposeAsync().AsTask()).ConfigureAwait(false); }
            finally
            {
                // Catalog and artwork waiters use _lifetime and are cancelled.
                // Drain those operations, including providers ignoring cancellation,
                // even if client disposal failed. Legacy mutation/details calls
                // still use their caller lifetime; projection/registration rejects
                // late replies instead of claiming those operations were drained.
                for (var i = 0; i < 4; ++i) await _artworkWork.WaitAsync().ConfigureAwait(false);
                await _gate.WaitAsync().ConfigureAwait(false);
                lock (_artworkGate)
                {
                    _artwork.Clear();
                    _artworkContent.Clear();
                    _artworkOrder.Clear();
                    _pinnedArtwork.Clear();
                }
                _gate.Dispose();
                _artworkWork.Dispose();
                _lifetime.Dispose();
                lock (_connectionGate) _connectionLifetime.Dispose();
            }
        }
    }

    private async ValueTask<WidgetAppLibraryItem?> MutateAsync(
        string gameId,
        Func<string, CancellationToken, ValueTask<PlayniteBridgeGame?>> mutation,
        CancellationToken cancellationToken)
    {
        using var connection = ConnectionScope(cancellationToken);
        cancellationToken = connection.Token;
        try
        {
            var current = await _client.ResolveGameAsync(gameId, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (current is null) return null;
            var changed = await mutation(current.Id, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (changed is null || !string.Equals(changed.Id, current.Id, StringComparison.Ordinal))
                return null;
            InvalidateCatalog();
            return Project(changed, stale: false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException) { throw Safe(exception); }
    }

    private async Task<Catalog> FetchCatalogAsync(CancellationToken cancellationToken)
    {
        var games = new List<PlayniteBridgeGame>();
        int? expectedTotal = null;
        string? snapshotRevision = null;
        for (var offset = 0; ; offset += PlayniteBridgeClient.MaximumPageSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await _client.QueryGamesAsync(new(
                    offset,
                    PlayniteBridgeClient.MaximumPageSize,
                    InstalledOnly: false,
                    IncludeHidden: true) { Revision = snapshotRevision }, cancellationToken)
                .ConfigureAwait(false);
            expectedTotal ??= page.Total;
            if (offset != 0 && page.Revision != snapshotRevision) throw new PlayniteBridgeDataException("invalid_playnite_data");
            snapshotRevision ??= page.Revision;
            if (page.Total != expectedTotal || page.Offset != offset ||
                games.Count + page.Games.Count > PlayniteBridgeClient.MaximumGames)
                throw new PlayniteBridgeDataException("invalid_playnite_data");
            if (offset == 0 && snapshotRevision is { Length: > 0 } &&
                _lastGood is { } cached && cached.ProviderRevision == snapshotRevision && cached.Games.Count == page.Total)
            {
                // Game pages share an immutable process-qualified revision. The
                // named category catalog is separate and can change independently.
                var names = await _client.ListCategoriesAsync(cancellationToken).ConfigureAwait(false);
                if (names.SequenceEqual(cached.NamedCategories))
                    return cached with { RetrievedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
                var updated = ProjectCategories(cached.Games, names);
                var revisionAfterEdit = Revision(cached.Games, updated);
                return cached with { Categories = updated, NamedCategories = names.ToArray(), Revision = revisionAfterEdit,
                    Sequence = cached.Sequence + (revisionAfterEdit == cached.Revision ? 0 : 1),
                    RetrievedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            }
            games.AddRange(page.Games);
            if (games.Count == page.Total) break;
            if (page.Games.Count == 0)
                throw new PlayniteBridgeDataException("invalid_playnite_data");
        }
        if (games.Select(game => game.Id).Distinct(StringComparer.Ordinal).Count() != games.Count)
            throw new PlayniteBridgeDataException("invalid_playnite_data");
        var categoryNames = await _client.ListCategoriesAsync(cancellationToken).ConfigureAwait(false);
        var categories = ProjectCategories(games, categoryNames);
        var revision = Revision(games, categories);
        var sequence = _lastGood is null ? 1 : _lastGood.Sequence +
            (string.Equals(_lastGood.Revision, revision, StringComparison.Ordinal) ? 0 : 1);
        return new(games, categories, revision, sequence,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), snapshotRevision, categoryNames.ToArray());
    }

    private static IEnumerable<PlayniteBridgeGame> ApplyQuery(
        IReadOnlyList<PlayniteBridgeGame> games,
        WidgetAppLibraryQuery query,
        PlayniteLibraryQueryContext context)
    {
        IEnumerable<PlayniteBridgeGame> values = games;
        if (query.InstalledOnly || context.Scope == PlayniteLibraryQueryScope.Home)
            values = values.Where(game => game.IsInstalled);
        if (context.Scope == PlayniteLibraryQueryScope.Hidden)
            values = values.Where(game => game.Hidden);
        else
            values = values.Where(game => !game.Hidden);
        if (context.Scope == PlayniteLibraryQueryScope.Category)
            values = values.Where(game => context.CategoryName is not null &&
                game.Categories.Contains(context.CategoryName,
                    StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(query.SearchText))
            values = values.Where(game => game.Name.Contains(
                query.SearchText, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(query.SourceAttribution))
            values = values.Where(game => string.Equals(
                game.Source, query.SourceAttribution, StringComparison.OrdinalIgnoreCase));
        if (query.FavoriteSavedIds.Count != 0)
            values = values.Where(game => query.FavoriteSavedIds.Contains(
                game.Id, StringComparer.Ordinal));
        if (context.Scope == PlayniteLibraryQueryScope.RecentlyPlayed)
            return values
                .Where(game => game.LastActivityUnixMilliseconds is not null)
                .OrderByDescending(game => game.LastActivityUnixMilliseconds)
                .ThenBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(game => game.Id, StringComparer.Ordinal)
                .Take(PlayniteLibraryPrivateState.MaximumRecentItems);
        if (context.Scope == PlayniteLibraryQueryScope.Home)
            return values
                .OrderBy(game => game.LastActivityUnixMilliseconds is null)
                .ThenByDescending(game => game.LastActivityUnixMilliseconds)
                .ThenBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(game => game.Id, StringComparer.Ordinal);
        return query.Sort switch
        {
            WidgetAppLibrarySortOrder.DisplayNameDescending => values
                .OrderByDescending(game => game.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(game => game.Id, StringComparer.Ordinal),
            WidgetAppLibrarySortOrder.SourceThenDisplayName => values
                .OrderBy(game => game.Source, StringComparer.OrdinalIgnoreCase)
                .ThenBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(game => game.Id, StringComparer.Ordinal),
            _ => values.OrderBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(game => game.Id, StringComparer.Ordinal),
        };
    }

    private WidgetAppLibraryItem Project(PlayniteBridgeGame game, bool stale, bool registerArtwork = true, long? retrievedAt = null, bool discoverLogo = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var revision = GameRevision(game);
        var artwork = ArtworkFor(game, revision, registerArtwork, discoverLogo);
        var installed = game.IsInstalled && !stale;
        var availability = stale
            ? new WidgetAppLibraryAvailability(
                WidgetAppLibraryAvailabilityState.StaleSource, false, "stale_last_good")
            : game.IsInstalled
                ? new WidgetAppLibraryAvailability(
                    WidgetAppLibraryAvailabilityState.Installed, true, "installed")
                : new WidgetAppLibraryAvailability(
                    WidgetAppLibraryAvailabilityState.Unavailable, false, "owned_not_installed");
        var categories = game.Categories.ToList();
        if (!string.IsNullOrWhiteSpace(game.CompletionStatus))
            categories.Add("Status: " + game.CompletionStatus);
        return new(game.Id, game.Id, new WidgetAppLibraryPresentation(
            game.Name,
            WidgetAppLibraryKind.Game,
            new WidgetAppLibrarySourceReference(SourceId(game.Source), game.Source),
            availability,
            artwork,
            new WidgetAppLibraryMetadata(
                revision,
                new WidgetAppLibraryMetadataAttribution(
                    "WidgetRail for Playnite", revision, game.Source,
                    (retrievedAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())))
            {
                Version = game.Version,
                LastPlayedAtUnixMilliseconds = game.LastActivityUnixMilliseconds,
                PlaytimeMinutes = game.PlaytimeSeconds / 60,
                Categories = categories.AsReadOnly(),
                Description = game.Description,
            },
            new WidgetAppLibraryCapabilitySet(Array.AsReadOnly<WidgetAppLibraryAction>(installed
                ? [WidgetAppLibraryAction.Launch]
                : [])),
            ActiveOperation: null));
    }

    private WidgetAppLibraryArtworkSet ArtworkFor(
        PlayniteBridgeGame game,
        string gameRevision, bool register, bool discoverLogo)
    {
        var revision = ArtworkRevision(game);
        var cover = register ? RegisterArtwork(game.Id, revision, PlayniteBridgeArtworkKind.Cover) : ArtworkHandle(game.Id, revision, PlayniteBridgeArtworkKind.Cover);
        var background = register ? RegisterArtwork(game.Id, revision, PlayniteBridgeArtworkKind.Background) : ArtworkHandle(game.Id, revision, PlayniteBridgeArtworkKind.Background);
        var roles = new List<WidgetAppLibraryArtwork>(4)
        {
            new(WidgetAppLibraryArtworkRole.Tile, cover, revision,
                WidgetAppLibraryArtworkFallback.Game),
            new(WidgetAppLibraryArtworkRole.Cover, cover, revision,
                WidgetAppLibraryArtworkFallback.Game),
            new(WidgetAppLibraryArtworkRole.Hero, background, revision,
                WidgetAppLibraryArtworkFallback.Game),
        };
        if (game.LocalMedia is { Logo: not null, LogoRevision: not null } || discoverLogo && _client.SupportsLocalGameMedia)
        {
            var logoRevision = LogoRevision(game, revision);
            var handle = register ? RegisterArtwork(game.Id, logoRevision, PlayniteBridgeArtworkKind.Logo, game.LocalMedia)
                : ArtworkHandle(game.Id, logoRevision, PlayniteBridgeArtworkKind.Logo);
            roles.Add(new(WidgetAppLibraryArtworkRole.Logo, handle, logoRevision, WidgetAppLibraryArtworkFallback.Game));
        }
        return new(roles.AsReadOnly());
    }

    private static string LogoRevision(PlayniteBridgeGame game, string artworkRevision) =>
        game.LocalMedia?.LogoRevision is { } stamp ? ContentId("wordmark", artworkRevision, stamp) : artworkRevision;

    private string RegisterArtwork(
        string gameId,
        string revision,
        PlayniteBridgeArtworkKind kind, PlayniteLocalGameMedia? media = null)
    {
        var handle = ArtworkHandle(gameId, revision, kind);
        var memoryEvents = new List<PlayniteArtworkMemoryEvent>();
        lock (_artworkGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_artwork.ContainsKey(handle))
            {
                _artwork.Add(handle, new(gameId, revision, kind, Interlocked.Read(ref _connectionGeneration), media));
                _artworkOrder.Enqueue(handle);
            }
            TrimArtworkLocked(
                MaximumArtworkEntries + MaximumArtworkTransitionEntries,
                memoryEvents);
        }
        RecordMemory(memoryEvents);
        return handle;
    }

    private void TrimArtworkLocked(
        int maximumEntries,
        ICollection<PlayniteArtworkMemoryEvent> memoryEvents)
    {
        var attempts = _artworkOrder.Count;
        while (_artwork.Count > maximumEntries && attempts-- > 0)
        {
            var candidate = _artworkOrder.Dequeue();
            if (_pinnedArtwork.Contains(candidate))
            {
                _artworkOrder.Enqueue(candidate);
                continue;
            }
            RemoveArtworkLocked(candidate, memoryEvents);
        }
    }

    private bool RemoveArtworkLocked(
        string handle,
        ICollection<PlayniteArtworkMemoryEvent> memoryEvents)
    {
        var registrationRemoved = _artwork.Remove(handle, out var registration);
        if (_artworkContent.Remove(handle) is { } removed)
            memoryEvents.Add(new(
                PlayniteArtworkMemoryEventKind.Eviction,
                !registrationRemoved
                    ? PlayniteArtworkRole.Neutral
                    : Role(registration!.Kind),
                removed.Bytes));
        return registrationRemoved;
    }

    private void CompactArtworkOrderLocked()
    {
        var count = _artworkOrder.Count;
        var retained = new HashSet<string>(StringComparer.Ordinal);
        while (count-- > 0)
        {
            var handle = _artworkOrder.Dequeue();
            if (_artwork.ContainsKey(handle) && retained.Add(handle))
                _artworkOrder.Enqueue(handle);
        }
    }

    private void CacheArtworkIfCurrent(
        string handle,
        ArtworkRegistration registration,
        WidgetEncodedArtwork artwork, bool captured = false)
    {
        var memoryEvents = new List<PlayniteArtworkMemoryEvent>();
        lock (_artworkGate)
        {
            if (!_disposed && registration.ConnectionGeneration == Interlocked.Read(ref _connectionGeneration) &&
                (captured || _artwork.TryGetValue(handle, out var current) &&
                ReferenceEquals(current, registration)))
            {
                var stored = _artworkContent.Store(handle, artwork);
                if (stored.Stored)
                    memoryEvents.Add(new(
                        PlayniteArtworkMemoryEventKind.Store,
                        Role(registration.Kind),
                        artwork.Bytes.Length,
                        stored.PreviousBytes));
                foreach (var eviction in stored.Evictions)
                {
                    var role = _artwork.TryGetValue(eviction.Handle, out var owner)
                        ? Role(owner.Kind)
                        : PlayniteArtworkRole.Neutral;
                    memoryEvents.Add(new(
                        PlayniteArtworkMemoryEventKind.Eviction,
                        role,
                        eviction.Bytes));
                }
            }
        }
        RecordMemory(memoryEvents);
    }

    private void RecordMemory(IEnumerable<PlayniteArtworkMemoryEvent> values)
    {
        foreach (var value in values) _artworkDiagnostics.RecordMemory(value);
    }

    private static PlayniteArtworkRole Role(PlayniteBridgeArtworkKind kind) => kind switch
    {
        PlayniteBridgeArtworkKind.Cover => PlayniteArtworkRole.Cover,
        PlayniteBridgeArtworkKind.Background => PlayniteArtworkRole.Background,
        _ => PlayniteArtworkRole.Neutral,
    };

    private static PlayniteLibraryAuthorityProjection ProjectAuthority(Catalog catalog)
    {
        var games = catalog.Games;
        var favorite = games.Where(game => game.Favorite).Select(game => game.Id).ToArray();
        var hidden = games.Where(game => game.Hidden).Select(game => game.Id).ToArray();
        var completion = games.ToDictionary(
            game => game.Id, game => game.CompletionStatus, StringComparer.Ordinal);
        return new(favorite, hidden, catalog.Categories, completion) { GameTitles = catalog.GameTitles };
    }

    private static IReadOnlyList<PlayniteLibraryCategory> ProjectCategories(
        IReadOnlyList<PlayniteBridgeGame> games,
        IReadOnlyList<PlayniteBridgeNamedItem> catalog)
    {
        if (catalog.Count > PlayniteLibraryPrivateState.MaximumCategories)
            throw new PlayniteBridgeDataException("invalid_playnite_data");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projected = new List<PlayniteLibraryCategory>(catalog.Count);
        foreach (var value in catalog)
        {
            if (!Guid.TryParse(value.Id, out var providerId) ||
                NormalizeProviderCategoryName(value.Name) is not { } name ||
                !string.Equals(name, value.Name, StringComparison.Ordinal) ||
                !ids.Add(CategoryId(providerId)) || !names.Add(name))
                throw new PlayniteBridgeDataException("invalid_playnite_data");
            projected.Add(new(CategoryId(providerId), name, []));
        }

        var byName = projected.ToDictionary(
            category => category.Name,
            category => new List<string>(),
            StringComparer.OrdinalIgnoreCase);
        var memberships = 0;
        foreach (var game in games)
        foreach (var name in game.Categories)
        {
            if (memberships >= MaximumCategoryMemberships) break;
            if (!byName.TryGetValue(name, out var members)) continue;
            members.Add(game.Id);
            memberships++;
        }

        return projected
            .OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(category => category.Id, StringComparer.Ordinal)
            .Select(category => category with
            {
                SavedIds = byName[category.Name]
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray(),
            })
            .ToArray();
    }

    private void InvalidateCatalog() =>
        Interlocked.Increment(ref _catalogMutationRevision);

    private static string? NormalizeProviderCategoryName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = string.Join(' ', value.Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length is > 0 and <= PlayniteBridgeClient.MaximumFilterCharacters &&
            !normalized.Any(char.IsControl) ? normalized : null;
    }

    private static bool SameQuery(WidgetAppLibraryQuery left, WidgetAppLibraryQuery right) =>
        left.InstalledOnly == right.InstalledOnly && left.Kind == right.Kind &&
        left.SourceAttribution == right.SourceAttribution && left.Sort == right.Sort &&
        left.SearchText == right.SearchText &&
        left.FavoriteSavedIds.SequenceEqual(right.FavoriteSavedIds, StringComparer.Ordinal);

    private static string Cursor(Traversal traversal, int offset) =>
        traversal.Id + "." + offset.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static int CursorOffset(WidgetCollectionCursor? cursor, Traversal traversal)
    {
        var prefix = traversal.Id + ".";
        if (cursor is null || !cursor.Value.Value.StartsWith(prefix, StringComparison.Ordinal) ||
            !int.TryParse(cursor.Value.Value.AsSpan(prefix.Length),
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var offset) ||
            offset < 0 || offset >= traversal.Items.Length)
            throw new WidgetCapabilityException("invalid_cursor", "Refresh the library to continue browsing.");
        return offset;
    }

    private static bool CanRetain(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && exception is
            PlayniteBridgeDataException or PlayniteBridgeTransportException or
            PlayniteCredentialException;

    private static string Revision(
        IReadOnlyList<PlayniteBridgeGame> games,
        IReadOnlyList<PlayniteLibraryCategory> categories) => ContentId(
        "catalog", games.OrderBy(game => game.Id, StringComparer.Ordinal)
            .Select(GameRevision)
            .Concat(categories.OrderBy(category => category.Id, StringComparer.Ordinal)
                .Select(category => ContentId(
                    "category", category.Id, category.Name,
                    string.Join('\u001f', category.SavedIds))))
            .ToArray());

    private static string GameRevision(PlayniteBridgeGame game) => ContentId(
        "game", game.Id, game.Name, game.Source, game.IsInstalled.ToString(),
        game.Favorite.ToString(), game.Hidden.ToString(), game.CompletionStatus ?? string.Empty,
        string.Join('\u001f', game.Categories), game.PlaytimeSeconds.ToString(),
        game.LastActivityUnixMilliseconds?.ToString() ?? string.Empty,
        game.Version ?? string.Empty, game.Description ?? string.Empty);

    private static string SourceId(string value) => "source-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 12)).ToLowerInvariant();

    private static string CategoryId(Guid value) => "category." + value.ToString("N");

    private static string ContentId(string kind, params string[] values) =>
        "pl-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            kind + "\0" + string.Join("\0", values))).AsSpan(0, 16)).ToLowerInvariant();

    private static WidgetCapabilityException Safe(Exception exception)
    {
        if (exception is WidgetCapabilityException capability) return capability;
        var code = exception switch
        {
            PlayniteBridgeDataException data when data.Code is
                "credential_missing" or "authentication_required" => data.Code,
            PlayniteBridgeDataException data when data.Code is
                "game_not_found" => "app_not_found",
            PlayniteBridgeDataException data when data.Code is
                "invalid_playnite_data" => "invalid_payload",
            _ => "platform_unavailable",
        };
        return new(code, code switch
        {
            "credential_missing" => "Configure WidgetRail for Playnite before loading the library.",
            "authentication_required" => "The saved WidgetRail for Playnite token was rejected.",
            "app_not_found" => "The selected Playnite game is no longer current.",
            "invalid_payload" => "WidgetRail for Playnite returned malformed library data.",
            _ => "WidgetRail for Playnite is unavailable.",
        });
    }

    private sealed record Catalog(
        IReadOnlyList<PlayniteBridgeGame> Games,
        IReadOnlyList<PlayniteLibraryCategory> Categories,
        string Revision,
        long Sequence,
        long RetrievedAt, string? ProviderRevision, IReadOnlyList<PlayniteBridgeNamedItem> NamedCategories)
    {
        // Share just the identity and title strings across filtered queries and warm catalog checks.
        internal IReadOnlyList<(string Id, string Name)> GameTitles { get; } =
            Array.AsReadOnly(Games.Select(game => (game.Id, game.Name)).ToArray());
    }

    private sealed record ArtworkRegistration(
        string GameId,
        string Revision,
        PlayniteBridgeArtworkKind Kind,
        long ConnectionGeneration, PlayniteLocalGameMedia? Media = null);
}
