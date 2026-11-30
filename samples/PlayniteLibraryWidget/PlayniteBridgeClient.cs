using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.PlayniteLibrary;

internal enum PlayniteBridgeConnectionKind
{
    NotConfigured,
    Connected,
    Unavailable,
    AuthenticationRequired,
    Incompatible,
    Malformed,
}

internal sealed record PlayniteBridgeConnectionResult(
    PlayniteBridgeConnectionKind Kind,
    string Code);

internal enum PlayniteBridgeCommandKind
{
    Probe,
    QueryGames,
    ResolveGame,
    Achievements,
    Activity,
    Install,
    Uninstall,
    ResolveArtwork,
    ResolveArtworkPaths,
    Launch,
    LaunchStatus,
    SetFavorite,
    SetHidden,
    SetCategories,
    SetCompletionStatus,
    ListCategories,
    CreateCategory,
    ListCompletionStatuses,
    AchievementOverview,
    IntegrationEvents,
    RefreshAchievements,
    OperationStatus,
    CaptureSettings,
    UpdateCaptureSettings,
    CaptureIntegration,
    ConfigureCaptureIntegration,
    RecentActivity,
    SetGameWindow,
}

internal sealed record PlayniteBridgeCommand(
    PlayniteBridgeCommandKind Kind,
    string? GameId = null,
    PlayniteBridgeGameQuery? Query = null,
    string? JsonBody = null,
    PlayniteBridgeArtworkKind? ArtworkKind = null)
{
    internal int OverviewOffset { get; init; }
    internal int ArtworkOffset { get; init; }
    internal int ArtworkLimit { get; init; } = 128;
    internal string? Revision { get; init; }
    internal long AfterSequence { get; init; }
    internal int WaitMilliseconds { get; init; } = 25000;
    internal string? OperationId { get; init; }
    internal bool ReturnOnly { get; init; }
    internal string? RunningApproval { get; init; }
    internal string? CommandId { get; init; }
    internal string? ExpectedConnectionId { get; init; }
    internal IReadOnlyList<string> ActivityGameIds { get; init; } = [];
}

internal sealed record PlayniteBridgeResponse(
    int StatusCode,
    byte[] Body,
    string? ContentType = null)
{
    internal string? ConnectionId { get; init; }
    internal PlayniteBridgeResponse(int statusCode, string jsonBody)
        : this(statusCode, Encoding.UTF8.GetBytes(jsonBody), "application/json") { }

    internal string JsonBody
    {
        get
        {
            try { return new UTF8Encoding(false, true).GetString(Body); }
            catch (DecoderFallbackException exception)
            {
                throw new PlayniteBridgeTransportException(isMalformed: true, exception);
            }
        }
    }
}

internal enum PlayniteBridgeArtworkKind { Cover, Background, Icon, Logo }

internal sealed record PlayniteBridgeArtworkResult(
    WidgetEncodedArtwork? Artwork,
    string Code,
    string SizeClass);

internal sealed record PlayniteBridgeGameQuery(
    int Offset,
    int Limit,
    bool InstalledOnly,
    bool FavoriteOnly = false,
    bool IncludeHidden = false,
    string? SearchText = null,
    string? Source = null,
    string? Category = null,
    string? CompletionStatus = null)
{
    internal string? Revision { get; init; }
}

internal sealed record PlayniteBridgeGame(
    string Id,
    string Name,
    string Source,
    bool IsInstalled,
    bool Favorite,
    bool Hidden,
    string? CompletionStatus,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Platforms,
    long PlaytimeSeconds,
    long? LastActivityUnixMilliseconds)
{
    internal string? Description { get; init; }
    internal string? Notes { get; init; }
    internal IReadOnlyList<string> Developers { get; init; } = [];
    internal IReadOnlyList<string> Publishers { get; init; } = [];
    internal IReadOnlyList<string> Features { get; init; } = [];
    internal IReadOnlyList<string> Tags { get; init; } = [];
    internal IReadOnlyList<string> Series { get; init; } = [];
    internal IReadOnlyList<string> AgeRatings { get; init; } = [];
    internal IReadOnlyList<PlayniteGameLink> Links { get; init; } = [];
    internal uint? SteamAppId { get; init; }
    internal PlayniteLocalGameMedia? LocalMedia { get; init; }
    internal PlayniteWindowBinding? GameWindow { get; init; }
    internal string? ReleaseDate { get; init; }
    internal long? InstallSize { get; init; }
    internal long? PlayCount { get; init; }
    internal int? CommunityScore { get; init; }
    internal int? CriticScore { get; init; }
    internal int? UserScore { get; init; }
    internal string? Version { get; init; }
}

internal sealed record PlayniteBridgeGamePage(
    int Total,
    int Offset,
    int Limit,
    IReadOnlyList<PlayniteBridgeGame> Games)
{
    internal string? Revision { get; init; }
}

internal sealed record PlayniteBridgeNamedItem(string Id, string Name);

internal interface IPlayniteBridgeTransport : IDisposable
{
    ValueTask<PlayniteBridgeResponse> SendAsync(
        PlayniteBridgeCommand command,
        string bearerToken,
        CancellationToken cancellationToken);
}

internal interface IPlayniteCredentialStore
{
    ValueTask<string?> ReadAsync(CancellationToken cancellationToken);
    ValueTask SaveAsync(string token, CancellationToken cancellationToken);
    ValueTask DeleteAsync(CancellationToken cancellationToken);
}

internal interface IPlayniteBridgeClient : IDisposable
{
    ValueTask<PlayniteBridgeConnectionResult> ProbeAsync(CancellationToken cancellationToken);
    ValueTask SaveCredentialAsync(string token, CancellationToken cancellationToken);
    ValueTask DeleteCredentialAsync(CancellationToken cancellationToken);
}

internal interface IPlayniteLibraryBridgeClient : IAsyncDisposable
{
    bool SupportsLocalGameMedia => false;
    ValueTask<bool> SetGameWindowAsync(string gameId, PlayniteWindowBinding run, string match, CancellationToken token) => ValueTask.FromResult(false);
    ValueTask<PlayniteCaptureSettings> GetCaptureSettingsAsync(CancellationToken token) => ValueTask.FromResult(PlayniteCaptureSettings.Unavailable);
    async ValueTask<PlayniteCaptureSettings> GetCaptureSettingsForConnectionAsync(string connectionId,CancellationToken token)
    {var value=await GetCaptureSettingsAsync(token);return value.ConnectionId==connectionId?value:throw new PlayniteBridgeDataException("capture_connection_changed");}
    ValueTask<PlayniteCaptureSettings> UpdateCaptureSettingsAsync(PlayniteCaptureSettings current, IReadOnlyDictionary<string, System.Text.Json.JsonElement> patch, CancellationToken token) => ValueTask.FromException<PlayniteCaptureSettings>(new NotSupportedException());
    ValueTask<PlayniteCaptureIntegration?> GetCaptureIntegrationAsync(CancellationToken token, string? gameId = null) => ValueTask.FromResult<PlayniteCaptureIntegration?>(null);
    ValueTask<PlayniteCaptureIntegration> ConfigureCaptureIntegrationAsync(PlayniteCaptureIntegration current, string path, bool enabled, CancellationToken token) => ValueTask.FromException<PlayniteCaptureIntegration>(new NotSupportedException());
    ValueTask<PlayniteProviderRefreshResult> RefreshAchievementsAsync(string gameId, CancellationToken token) =>
        ValueTask.FromResult(PlayniteProviderRefreshResult.Unavailable);
    ValueTask<PlayniteEventBatch?> ReadEventsAsync(long after, CancellationToken token) => ValueTask.FromResult<PlayniteEventBatch?>(null);
    ValueTask<WidgetFileArtwork?> ResolveArtworkFileAsync(string gameId, PlayniteBridgeArtworkKind kind,
        CancellationToken cancellationToken) => ValueTask.FromResult<WidgetFileArtwork?>(null);
    ValueTask<PlayniteBridgeGamePage> QueryGamesAsync(
        PlayniteBridgeGameQuery query,
        CancellationToken cancellationToken);
    ValueTask<PlayniteBridgeGame?> ResolveGameAsync(
        string gameId,
        CancellationToken cancellationToken);
    ValueTask<PlayniteBridgeArtworkResult> ResolveArtworkAsync(
        string gameId,
        PlayniteBridgeArtworkKind kind,
        CancellationToken cancellationToken);
    ValueTask<bool> LaunchAsync(string gameId, CancellationToken cancellationToken);
    async ValueTask<PlayniteLaunchReceipt?> BeginObservedGameAsync(string gameId, CancellationToken token, string? approval = null, bool returnOnly = false) =>
        !returnOnly && await LaunchAsync(gameId, token).ConfigureAwait(false) ? new(null, null) : null;
    ValueTask<PlayniteLaunchProgress> GetLaunchStatusAsync(string gameId, PlayniteLaunchReceipt receipt, CancellationToken token) =>
        ValueTask.FromResult(new PlayniteLaunchProgress("unconfirmed", 0, 0));
    ValueTask<PlayniteAchievementOverview> GetAchievementOverviewAsync(CancellationToken token) => ValueTask.FromResult(PlayniteAchievementOverview.Unavailable);
    ValueTask<PlayniteAchievements> GetAchievementsAsync(string gameId, CancellationToken token) => ValueTask.FromResult(PlayniteAchievements.Unavailable);
    ValueTask<PlayniteActivity> GetActivityAsync(string gameId, CancellationToken token) => ValueTask.FromResult(PlayniteActivity.Unavailable);
    ValueTask<PlayniteRecentActivity> GetRecentActivityAsync(IReadOnlyList<string> games, CancellationToken token) =>
        ValueTask.FromResult(PlayniteRecentActivity.Empty);
    ValueTask<bool> ChangeInstallationAsync(string gameId, bool install, CancellationToken token) => ValueTask.FromResult(false);
    ValueTask<PlayniteBridgeGame?> SetFavoriteAsync(
        string gameId, bool favorite, CancellationToken cancellationToken);
    ValueTask<PlayniteBridgeGame?> SetHiddenAsync(
        string gameId, bool hidden, CancellationToken cancellationToken);
    ValueTask<PlayniteBridgeGame?> SetCategoriesAsync(
        string gameId, IReadOnlyList<string> categories,
        CancellationToken cancellationToken);
    ValueTask<PlayniteBridgeGame?> SetCompletionStatusAsync(
        string gameId, string completionStatus, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<PlayniteBridgeNamedItem>> ListCategoriesAsync(
        CancellationToken cancellationToken);
    ValueTask<PlayniteBridgeNamedItem?> CreateCategoryAsync(
        string name, CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<PlayniteBridgeNamedItem>> ListCompletionStatusesAsync(
        CancellationToken cancellationToken);
}

/// <summary>
/// Bounded client for the package-owned Playnite connection and library workflow.
/// No caller can provide a URI, HTTP header, or arbitrary HTTP method.
/// </summary>
internal sealed partial class PlayniteBridgeClient(
    IPlayniteBridgeTransport transport,
    IPlayniteCredentialStore credentials,
    bool preferLocalArtwork = false) : IPlayniteBridgeClient, IPlayniteLibraryBridgeClient
{
    internal const string CompatibilityPath = "/v1/connection";
    internal const int MaximumTokenCharacters = 512;
    internal const int MaximumGames = 10_000;
    internal const int MaximumPageSize = 64;
    internal const int MaximumNameCharacters = 256;
    internal const int MaximumFilterCharacters = 96;
    internal const int MaximumCategoriesPerGame = 64;
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        SkipValidation = false,
    };
    private readonly IPlayniteBridgeTransport _transport = transport ??
        throw new ArgumentNullException(nameof(transport));
    private readonly IPlayniteCredentialStore _credentials = credentials ??
        throw new ArgumentNullException(nameof(credentials));
    public bool SupportsLocalGameMedia => UsesLocalConnection;
    private bool UsesLocalConnection => _transport is IPlayniteConnectedTransport { UsesProfileConnection: true };
    internal void ResetConnection()
    {
        if (_transport is IPlayniteConnectedTransport connected) connected.ResetConnection();
        ResetArtworkPathCache();
    }

    internal static PlayniteBridgeClient CreateUnconfigured() => new(new UnconfiguredTransport(), new UnconfiguredCredentials());
    private sealed class UnconfiguredTransport : IPlayniteBridgeTransport
    {
        public ValueTask<PlayniteBridgeResponse> SendAsync(PlayniteBridgeCommand command, string bearer, CancellationToken token) =>
            throw new InvalidOperationException("A Playnite profile has not been selected.");
        public void Dispose() { }
    }
    private sealed class UnconfiguredCredentials : IPlayniteCredentialStore
    {
        public ValueTask<string?> ReadAsync(CancellationToken token) => ValueTask.FromResult<string?>(null);
        public ValueTask SaveAsync(string value, CancellationToken token) => throw new PlayniteCredentialException();
        public ValueTask DeleteAsync(CancellationToken token) => ValueTask.CompletedTask;
    }
    internal static PlayniteBridgeClient CreateLocal(IPlayniteLocalConnectionSource source, IPlayniteCredentialStore credentials) =>
        new(new PlayniteBridgeHttpTransport(source), credentials, preferLocalArtwork: true);

    public async ValueTask<PlayniteBridgeConnectionResult> ProbeAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await SendAuthenticatedAsync(
                    new(PlayniteBridgeCommandKind.Probe), cancellationToken)
                .ConfigureAwait(false);
            if (response is null)
                return new(PlayniteBridgeConnectionKind.NotConfigured, "credential_missing");
            if (response.StatusCode == 401)
            {
                if (!UsesLocalConnection) await _credentials.DeleteAsync(cancellationToken).ConfigureAwait(false);
                return new(PlayniteBridgeConnectionKind.AuthenticationRequired,
                    "authentication_required");
            }
            if (response.StatusCode == 403)
                return new(PlayniteBridgeConnectionKind.AuthenticationRequired,
                    "authentication_required");
            if (response.StatusCode is 404 or 405)
                return new(PlayniteBridgeConnectionKind.Incompatible, "api_incompatible");
            if (response.StatusCode is < 200 or > 299)
                return new(PlayniteBridgeConnectionKind.Unavailable, "service_unavailable");
            if (UsesLocalConnection) return new(PlayniteBridgeConnectionKind.Connected, "connected");
            return TryParsePage(response, expectedOffset: 0, expectedLimit: 1, out _)
                ? new(PlayniteBridgeConnectionKind.Connected, "connected")
                : new(PlayniteBridgeConnectionKind.Malformed, "malformed_response");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (PlayniteBridgeTransportException exception)
        {
            return new(
                exception.IsMalformed
                    ? PlayniteBridgeConnectionKind.Malformed
                    : PlayniteBridgeConnectionKind.Unavailable,
                exception.IsMalformed ? "malformed_response" : "service_unavailable");
        }
        catch (PlayniteCredentialException)
        {
            return new(PlayniteBridgeConnectionKind.Unavailable,
                "secret_store_unavailable");
        }
    }

    public ValueTask SaveCredentialAsync(string token, CancellationToken cancellationToken)
    {
        ValidateToken(token);
        return _credentials.SaveAsync(token, cancellationToken);
    }

    public ValueTask DeleteCredentialAsync(CancellationToken cancellationToken) =>
        _credentials.DeleteAsync(cancellationToken);

    public async ValueTask<PlayniteBridgeGamePage> QueryGamesAsync(
        PlayniteBridgeGameQuery query,
        CancellationToken cancellationToken)
    {
        ValidateQuery(query);
        var response = await SendRequiredAsync(
                new(PlayniteBridgeCommandKind.QueryGames, Query: query), cancellationToken)
            .ConfigureAwait(false);
        EnsureSuccess(response);
        if (!TryParsePage(response, query.Offset, query.Limit, out var page) ||
            UsesLocalConnection && page!.Revision is null || query.Revision is not null && query.Revision != page!.Revision)
            throw new PlayniteBridgeDataException("invalid_playnite_data");
        if (preferLocalArtwork && query.Offset == 0)
            await LocalArtworkPathsAsync(cancellationToken).ConfigureAwait(false);
        return page!;
    }

    public async ValueTask<PlayniteBridgeGame?> ResolveGameAsync(
        string gameId,
        CancellationToken cancellationToken)
    {
        var id = CanonicalGameId(gameId);
        var response = await SendRequiredAsync(
                new(PlayniteBridgeCommandKind.ResolveGame, id), cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode == 404) return null;
        EnsureSuccess(response);
        return TryParseGameDocument(response, out var game, UsesLocalConnection) && game!.Id == id
            ? game
            : throw new PlayniteBridgeDataException("invalid_playnite_data");
    }

    public async ValueTask<PlayniteBridgeArtworkResult> ResolveArtworkAsync(
        string gameId,
        PlayniteBridgeArtworkKind kind,
        CancellationToken cancellationToken)
    {
        var id = CanonicalGameId(gameId);
        if (preferLocalArtwork &&
            await ReadLocalArtworkAsync(id, kind, cancellationToken).ConfigureAwait(false) is { } local)
            return local;
        var response = await SendRequiredAsync(new(
                PlayniteBridgeCommandKind.ResolveArtwork,
                id, ArtworkKind: kind), cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode == 404)
            return new(null, "not-found", "none");
        EnsureSuccess(response);
        var sizeClass = ArtworkSizeClass(response.Body.Length);
        var contentType = ClassifyArtworkContentType(response.Body);
        if (contentType is null)
            return new(null, "unsupported-encoded-artwork", sizeClass);
        return new(new WidgetEncodedArtwork(contentType.Value, response.Body),
            "resolved", sizeClass);
    }

    internal static WidgetArtworkContentType? ClassifyArtworkContentType(
        ReadOnlySpan<byte> bytes)
    {
        if (HasValidArtworkEnvelope(WidgetArtworkContentType.Png, bytes))
            return WidgetArtworkContentType.Png;
        if (HasValidArtworkEnvelope(WidgetArtworkContentType.Jpeg, bytes))
            return WidgetArtworkContentType.Jpeg;
        if (HasValidWebPEnvelope(bytes))
            return WidgetArtworkContentType.WebP;
        return null;
    }

    private static bool HasValidArtworkEnvelope(
        WidgetArtworkContentType contentType,
        ReadOnlySpan<byte> bytes) => contentType switch
        {
            WidgetArtworkContentType.Png => bytes.Length >= 24 &&
                bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
            WidgetArtworkContentType.Jpeg => bytes.Length >= 4 &&
                bytes[0] == 0xff && bytes[1] == 0xd8 &&
                bytes[^2] == 0xff && bytes[^1] == 0xd9,
            _ => false,
        };

    private static bool HasValidWebPEnvelope(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 20 || !bytes[..4].SequenceEqual("RIFF"u8) ||
            !bytes.Slice(8, 4).SequenceEqual("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(4, 4)) != bytes.Length - 8)
            return false;

        var extended = false;
        var animated = false;
        var animationHeader = false;
        var animationFrame = false;
        var imagePayload = false;
        var offset = 12;
        while (bytes.Length - offset >= 8)
        {
            var encodedLength = BinaryPrimitives.ReadUInt32LittleEndian(
                bytes.Slice(offset + 4, 4));
            if (encodedLength > int.MaxValue) return false;
            var length = (int)encodedLength;
            var data = offset + 8;
            if (length > bytes.Length - data) return false;
            var end = data + length;
            var chunk = bytes.Slice(offset, 4);
            if (chunk.SequenceEqual("VP8 "u8))
            {
                if (length < 10 || !bytes.Slice(data + 3, 3)
                        .SequenceEqual(new byte[] { 0x9d, 0x01, 0x2a }))
                    return false;
                imagePayload = true;
            }
            else if (chunk.SequenceEqual("VP8L"u8))
            {
                if (length < 5 || bytes[data] != 0x2f) return false;
                imagePayload = true;
            }
            else if (chunk.SequenceEqual("VP8X"u8))
            {
                if (extended || length != 10 || (bytes[data] & 0xc1) != 0) return false;
                extended = true;
                animated = (bytes[data] & 0x02) != 0;
            }
            else if (chunk.SequenceEqual("ANIM"u8))
            {
                if (!extended || !animated || length != 6) return false;
                animationHeader = true;
            }
            else if (chunk.SequenceEqual("ANMF"u8))
            {
                if (!extended || !animated || length < 24 ||
                    !ContainsWebPImageChunk(bytes, data + 16, end))
                    return false;
                animationFrame = true;
            }
            var padded = length + (length & 1);
            if (padded > bytes.Length - data) return false;
            offset = data + padded;
        }
        return offset == bytes.Length &&
            (animated ? animationHeader && animationFrame : imagePayload);
    }

    private static bool ContainsWebPImageChunk(
        ReadOnlySpan<byte> bytes,
        int offset,
        int end)
    {
        var imagePayload = false;
        while (end - offset >= 8)
        {
            var encodedLength = BinaryPrimitives.ReadUInt32LittleEndian(
                bytes.Slice(offset + 4, 4));
            if (encodedLength > int.MaxValue) return false;
            var length = (int)encodedLength;
            var data = offset + 8;
            if (length > end - data) return false;
            var chunk = bytes.Slice(offset, 4);
            if (chunk.SequenceEqual("VP8 "u8))
            {
                if (length < 10 || !bytes.Slice(data + 3, 3)
                        .SequenceEqual(new byte[] { 0x9d, 0x01, 0x2a }))
                    return false;
                imagePayload = true;
            }
            else if (chunk.SequenceEqual("VP8L"u8))
            {
                if (length < 5 || bytes[data] != 0x2f) return false;
                imagePayload = true;
            }
            var padded = length + (length & 1);
            if (padded > end - data) return false;
            offset = data + padded;
        }
        return offset == end && imagePayload;
    }

    internal static string ArtworkSizeClass(int length) => length switch
    {
        <= 0 => "none",
        <= 16 * 1024 => "small",
        <= 64 * 1024 => "medium",
        <= PlayniteBridgeHttpTransport.MaximumArtworkBytes => "large",
        _ => "over-budget",
    };

    public async ValueTask<bool> LaunchAsync(
        string gameId,
        CancellationToken cancellationToken)
    {
        var response = await SendRequiredAsync(
                new(PlayniteBridgeCommandKind.Launch, CanonicalGameId(gameId)),
                cancellationToken)
            .ConfigureAwait(false);
        if (response.StatusCode == 404) return false;
        EnsureSuccess(response);
        return true;
    }

    public ValueTask<PlayniteBridgeGame?> SetFavoriteAsync(
        string gameId, bool favorite, CancellationToken cancellationToken) =>
        MutateAndResolveAsync(new(PlayniteBridgeCommandKind.SetFavorite,
            CanonicalGameId(gameId), JsonBody: BooleanBody("favorite", favorite)),
            cancellationToken);

    public ValueTask<PlayniteBridgeGame?> SetHiddenAsync(
        string gameId, bool hidden, CancellationToken cancellationToken) =>
        MutateAndResolveAsync(new(PlayniteBridgeCommandKind.SetHidden,
            CanonicalGameId(gameId), JsonBody: BooleanBody("hidden", hidden)),
            cancellationToken);

    public ValueTask<PlayniteBridgeGame?> SetCategoriesAsync(
        string gameId,
        IReadOnlyList<string> categories,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeNames(categories, MaximumCategoriesPerGame);
        return MutateAndResolveAsync(new(PlayniteBridgeCommandKind.SetCategories,
            CanonicalGameId(gameId), JsonBody: NamesBody("categories", normalized)),
            cancellationToken);
    }

    public ValueTask<PlayniteBridgeGame?> SetCompletionStatusAsync(
        string gameId,
        string completionStatus,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeName(completionStatus, MaximumFilterCharacters) ??
            throw new ArgumentException("Completion status is invalid.",
                nameof(completionStatus));
        return MutateAndResolveAsync(new(PlayniteBridgeCommandKind.SetCompletionStatus,
            CanonicalGameId(gameId), JsonBody: StringBody("status", normalized)),
            cancellationToken);
    }

    public ValueTask<IReadOnlyList<PlayniteBridgeNamedItem>> ListCategoriesAsync(
        CancellationToken cancellationToken) => ListNamedAsync(
            PlayniteBridgeCommandKind.ListCategories, cancellationToken);

    public ValueTask<IReadOnlyList<PlayniteBridgeNamedItem>> ListCompletionStatusesAsync(
        CancellationToken cancellationToken) => ListNamedAsync(
            PlayniteBridgeCommandKind.ListCompletionStatuses, cancellationToken);

    public async ValueTask<PlayniteBridgeNamedItem?> CreateCategoryAsync(
        string name,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeName(name, MaximumFilterCharacters) ??
            throw new ArgumentException("Category is invalid.", nameof(name));
        var response = await SendRequiredAsync(new(
                PlayniteBridgeCommandKind.CreateCategory,
                JsonBody: StringBody("name", normalized)), cancellationToken)
            .ConfigureAwait(false);
        EnsureSuccess(response);
        return TryParseNamed(response, out var value)
            ? value
            : throw new PlayniteBridgeDataException("invalid_playnite_data");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _artworkLifetime.Cancel();
        _transport.Dispose();
        _artworkLifetime.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    internal static void ValidateToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        int bytes;
        try { bytes = new UTF8Encoding(false, true).GetByteCount(token); }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException("The WidgetRail for Playnite token is invalid.",
                nameof(token), exception);
        }
        if (token.Length is < 16 or > MaximumTokenCharacters || bytes > MaximumTokenCharacters ||
            token.Any(character => character > 0x7e || character < 0x21 ||
                char.IsWhiteSpace(character)))
            throw new ArgumentException("The WidgetRail for Playnite token is invalid.", nameof(token));
    }

    internal static string CanonicalGameId(string value) =>
        Guid.TryParseExact(value, "D", out var parsed)
            ? parsed.ToString("D")
            : throw new ArgumentException("The Playnite game identifier is invalid.",
                nameof(value));

    private async ValueTask<PlayniteBridgeResponse?> SendAuthenticatedAsync(
        PlayniteBridgeCommand command,
        CancellationToken cancellationToken)
    {
        if (_transport is IPlayniteConnectedTransport { UsesProfileConnection: true } connected)
            return await connected.SendConnectedAsync(command, cancellationToken).ConfigureAwait(false);
        var token = await _credentials.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (token is null) return null;
        try
        {
            return await _transport.SendAsync(command, token, cancellationToken)
                .ConfigureAwait(false);
        }
        finally { token = null; }
    }

    private async ValueTask<PlayniteBridgeResponse> SendRequiredAsync(
        PlayniteBridgeCommand command,
        CancellationToken cancellationToken)
    {
        var response = await SendAuthenticatedAsync(command, cancellationToken)
            .ConfigureAwait(false);
        return response ?? throw new PlayniteBridgeDataException("credential_missing");
    }

    private async ValueTask<PlayniteBridgeGame?> MutateAndResolveAsync(
        PlayniteBridgeCommand command,
        CancellationToken cancellationToken)
    {
        var response = await SendRequiredAsync(command, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == 404) return null;
        EnsureSuccess(response);
        return await ResolveGameAsync(command.GameId!, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<IReadOnlyList<PlayniteBridgeNamedItem>> ListNamedAsync(
        PlayniteBridgeCommandKind kind,
        CancellationToken cancellationToken)
    {
        var response = await SendRequiredAsync(new(kind), cancellationToken)
            .ConfigureAwait(false);
        EnsureSuccess(response);
        try
        {
            using var document = ParseJson(response);
            if (document.RootElement.ValueKind != JsonValueKind.Array ||
                document.RootElement.GetArrayLength() > 256)
                throw new PlayniteBridgeDataException("invalid_playnite_data");
            var values = new List<PlayniteBridgeNamedItem>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (!TryParseNamed(element, out var value) || !ids.Add(value!.Id))
                    throw new PlayniteBridgeDataException("invalid_playnite_data");
                values.Add(value);
            }
            return values.OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (JsonException exception)
        {
            throw new PlayniteBridgeDataException("invalid_playnite_data", exception);
        }
    }

    private static void ValidateQuery(PlayniteBridgeGameQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Offset is < 0 or > MaximumGames ||
            query.Limit is < 1 or > MaximumPageSize)
            throw new ArgumentOutOfRangeException(nameof(query));
        _ = NormalizeOptional(query.SearchText, MaximumFilterCharacters, nameof(query));
        _ = NormalizeOptional(query.Source, MaximumFilterCharacters, nameof(query));
        _ = NormalizeOptional(query.Category, MaximumFilterCharacters, nameof(query));
        _ = NormalizeOptional(query.CompletionStatus, MaximumFilterCharacters, nameof(query));
        if (query.Revision?.Length > 80) throw new ArgumentOutOfRangeException(nameof(query));
    }

    private static void EnsureSuccess(PlayniteBridgeResponse response)
    {
        if (response.StatusCode is >= 200 and <= 299) return;
        throw new PlayniteBridgeDataException(response.StatusCode switch
        {
            401 or 403 => "authentication_required",
            404 => "game_not_found",
            _ => "playnite_unavailable",
        });
    }

    private static bool TryParsePage(
        PlayniteBridgeResponse response,
        int expectedOffset,
        int expectedLimit,
        out PlayniteBridgeGamePage? page)
    {
        page = null;
        try
        {
            using var document = ParseJson(response);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryNonNegativeInteger(root, "total", out var total) || total > MaximumGames ||
                !TryNonNegativeInteger(root, "offset", out var offset) ||
                offset != expectedOffset ||
                !TryNonNegativeInteger(root, "limit", out var limit) ||
                limit != expectedLimit ||
                !root.TryGetProperty("games", out var games) ||
                games.ValueKind != JsonValueKind.Array || games.GetArrayLength() > expectedLimit)
                return false;
            var values = new List<PlayniteBridgeGame>(games.GetArrayLength());
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in games.EnumerateArray())
            {
                if (!TryParseGame(element, out var game) || !ids.Add(game!.Id)) return false;
                values.Add(game);
            }
            if (offset > total || offset + values.Count > total) return false;
            page = new(total, offset, limit, values) { Revision = OptionalString(root, "revision", 80) };
            return true;
        }
        catch (JsonException) { return false; }
        catch (PlayniteBridgeTransportException) { return false; }
    }

    private static bool TryParseGameDocument(
        PlayniteBridgeResponse response,
        out PlayniteBridgeGame? game, bool allowLocalMedia = false)
    {
        game = null;
        try
        {
            using var document = ParseJson(response);
            if (!TryParseGame(document.RootElement, out game)) return false;
            if (allowLocalMedia && document.RootElement.TryGetProperty("localMedia", out var media) && media.ValueKind == JsonValueKind.Object)
                game = game! with { LocalMedia = PlayniteLocalGameMedia.Read(media, game!.Id) };
            if (allowLocalMedia && response.ConnectionId is { } connection && document.RootElement.TryGetProperty("gameWindow", out var window) &&
                window.ValueKind == JsonValueKind.Object && Guid.TryParseExact(OptionalString(window, "session", 32), "N", out var run) &&
                window.TryGetProperty("remembered", out var remembered) && remembered.ValueKind is JsonValueKind.True or JsonValueKind.False)
                game = game! with { GameWindow = new(run, connection, remembered.GetBoolean()) };
            return true;
        }
        catch (JsonException) { return false; }
        catch (PlayniteBridgeTransportException) { return false; }
    }

    private static bool TryParseGame(JsonElement value, out PlayniteBridgeGame? game)
    {
        game = null;
        if (value.ValueKind != JsonValueKind.Object ||
            !TryString(value, "id", 36, out var rawId) ||
            !Guid.TryParseExact(rawId, "D", out var id) ||
            !TryString(value, "name", MaximumNameCharacters, out var name) ||
            !TryRequiredBoolean(value, "isInstalled", out var installed) ||
            !TryRequiredBoolean(value, "favorite", out var favorite) ||
            !TryRequiredBoolean(value, "hidden", out var hidden) ||
            !TryStrings(value, "categories", 64, out var categories) ||
            !TryStrings(value, "genres", 64, out var genres) ||
            !TryStrings(value, "platforms", 64, out var platforms) ||
            !TryNonNegativeLong(value, "playtime", out var playtime))
            return false;
        var source = OptionalString(value, "source", MaximumFilterCharacters) ?? "Playnite";
        var completion = OptionalString(value, "completionStatus", MaximumFilterCharacters);
        long? lastActivity = null;
        var rawActivity = OptionalString(value, "lastActivity", 64);
        if (rawActivity is not null)
        {
            if (!DateTimeOffset.TryParse(rawActivity, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var parsed)) return false;
            lastActivity = parsed.ToUnixTimeMilliseconds();
        }
        game = new(
            id.ToString("D"), name!, source, installed, favorite, hidden,
            completion, categories!, genres!, platforms!, playtime, lastActivity)
        {
            Description = value.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String
                ? PlayniteDescriptionText.Normalize(description.GetString()) : null,
            Version = OptionalString(value, "version", 128),
            Notes = value.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.String
                ? PlayniteDescriptionText.Normalize(notes.GetString()) : null,
            Developers = OptionalNames(value, "developers"), Publishers = OptionalNames(value, "publishers"),
            Tags = OptionalNames(value, "tags"), Features = OptionalNames(value, "features"),
            Series = OptionalNames(value, "series"), AgeRatings = OptionalNames(value, "ageRatings"),
            Links = ParseLinks(value), SteamAppId = ParseSteamAppId(value), ReleaseDate = OptionalString(value, "releaseDate", 32),
            InstallSize = OptionalCount(value, "installSize"), PlayCount = OptionalCount(value, "playCount"),
            CommunityScore = OptionalScore(value, "communityScore"), CriticScore = OptionalScore(value, "criticScore"),
            UserScore = OptionalScore(value, "userScore"),
        };
        return true;
    }

    private static bool TryParseNamed(
        PlayniteBridgeResponse response,
        out PlayniteBridgeNamedItem? value)
    {
        value = null;
        try
        {
            using var document = ParseJson(response);
            return TryParseNamed(document.RootElement, out value);
        }
        catch (JsonException) { return false; }
    }

    private static bool TryParseNamed(JsonElement element, out PlayniteBridgeNamedItem? value)
    {
        value = null;
        if (element.ValueKind != JsonValueKind.Object ||
            !TryString(element, "id", 128, out var id) ||
            !TryString(element, "name", MaximumFilterCharacters, out var name))
            return false;
        value = new(id!, name!);
        return true;
    }

    private static JsonDocument ParseJson(PlayniteBridgeResponse response, int maximumBytes = PlayniteBridgeHttpTransport.MaximumJsonBytes)
    {
        if (response.Body.Length > maximumBytes)
            throw new PlayniteBridgeTransportException(isMalformed: true);
        return JsonDocument.Parse(response.Body, new JsonDocumentOptions
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 32,
        });
    }

    private static bool TryNonNegativeInteger(
        JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt32(out value) && value >= 0;
    }

    private static bool TryNonNegativeLong(
        JsonElement root, string name, out long value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt64(out value) && value >= 0;
    }

    private static bool TryRequiredBoolean(
        JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out var property) ||
            property.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        value = property.GetBoolean();
        return true;
    }

    private static bool TryString(
        JsonElement root, string name, int maximum, out string? value)
    {
        value = OptionalString(root, name, maximum);
        return value is not null;
    }

    private static string? OptionalString(JsonElement root, string name, int maximum)
    {
        if (!root.TryGetProperty(name, out var property) ||
            property.ValueKind == JsonValueKind.Null) return null;
        if (property.ValueKind != JsonValueKind.String) return null;
        return NormalizeName(property.GetString(), maximum);
    }

    private static bool TryStrings(
        JsonElement root,
        string name,
        int maximumCount,
        out IReadOnlyList<string>? values)
    {
        values = null;
        if (!root.TryGetProperty(name, out var property) ||
            property.ValueKind != JsonValueKind.Array ||
            property.GetArrayLength() > maximumCount) return false;
        var result = new List<string>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in property.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String ||
                NormalizeName(element.GetString(), MaximumFilterCharacters) is not { } value ||
                !unique.Add(value)) return false;
            result.Add(value);
        }
        values = result;
        return true;
    }

    private static IReadOnlyList<string> NormalizeNames(
        IReadOnlyList<string> values, int maximumCount)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count > maximumCount)
            throw new ArgumentOutOfRangeException(nameof(values));
        var normalized = new List<string>();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            var item = NormalizeName(value, MaximumFilterCharacters) ??
                throw new ArgumentException("A Playnite name is invalid.", nameof(values));
            if (!unique.Add(item))
                throw new ArgumentException("Playnite names must be unique.", nameof(values));
            normalized.Add(item);
        }
        return normalized;
    }

    private static string? NormalizeOptional(string? value, int maximum, string parameter)
    {
        if (value is null) return null;
        return NormalizeName(value, maximum) ??
            throw new ArgumentException("A Playnite filter is invalid.", parameter);
    }

    private static string? NormalizeName(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = string.Join(' ', value.Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return normalized.Length is > 0 && normalized.Length <= maximum &&
            !normalized.Any(char.IsControl) ? normalized : null;
    }

    private static string BooleanBody(string name, bool value) =>
        $"{{\"{name}\":{(value ? "true" : "false")}}}";

    private static string StringBody(string name, string value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString(name, value);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string NamesBody(string name, IReadOnlyList<string> values)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteStartArray(name);
            foreach (var value in values) writer.WriteStringValue(value);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}

internal sealed partial class PlayniteBridgeHttpTransport : IPlayniteBridgeTransport, IPlayniteConnectedTransport
{
    internal const int MaximumJsonBytes = 96 * 1024;
    internal const int MaximumLibraryPageBytes = 4 * 1024 * 1024;
    internal const int MaximumDetailBytes = 2 * 1024 * 1024;
    internal const int MaximumArtworkBytes =
        WidgetRail.WidgetProtocol.ProtocolConstants.MaximumEncodedArtworkBytes;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private readonly HttpClient _http;

    internal static HttpClientHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        Proxy = null,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        PreAuthenticate = false,
        Credentials = null,
        MaxConnectionsPerServer = 1,
        MaxResponseHeadersLength = 16,
    };

    public ValueTask<PlayniteBridgeResponse> SendAsync(PlayniteBridgeCommand command, string bearerToken, CancellationToken token) =>
        throw new InvalidOperationException("Use the selected profile connection; bearer tokens cannot be routed independently.");

    public void Dispose() { DisposeConnection(); _http.Dispose(); }

    private static string QueryPath(PlayniteBridgeGameQuery query, string path = "v1/games")
    {
        var parts = new List<string>
        {
            "limit=" + query.Limit.ToString(CultureInfo.InvariantCulture),
            "offset=" + query.Offset.ToString(CultureInfo.InvariantCulture),
        };
        if (query.InstalledOnly) parts.Insert(0, "installed=true");
        if (query.FavoriteOnly) parts.Add("favorite=true");
        if (query.IncludeHidden) parts.Add("hidden=true");
        Add("q", query.SearchText);
        Add("source", query.Source);
        Add("category", query.Category);
        Add("completionStatus", query.CompletionStatus);
        Add("revision", query.Revision);
        return path + "?" + string.Join('&', parts);

        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parts.Add(name + "=" + Uri.EscapeDataString(value));
        }
    }

    internal static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is { } length && length > maximumBytes)
            throw new PlayniteBridgeTransportException(
                isMalformed: true, isOverBudget: true);
        await using var stream = await content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        if (content.Headers.ContentLength is { } exactLength)
        {
            if (exactLength < 0 || exactLength > int.MaxValue)
                throw new PlayniteBridgeTransportException(
                    isMalformed: true, isOverBudget: true);
            var exact = GC.AllocateUninitializedArray<byte>((int)exactLength);
            try
            {
                await stream.ReadExactlyAsync(exact, cancellationToken).ConfigureAwait(false);
            }
            catch (EndOfStreamException exception)
            {
                throw new PlayniteBridgeTransportException(
                    isMalformed: true, exception);
            }
            var trailing = new byte[1];
            if (await stream.ReadAsync(trailing, cancellationToken).ConfigureAwait(false) != 0)
                throw new PlayniteBridgeTransportException(
                    isMalformed: true,
                    isOverBudget: exactLength >= maximumBytes);
            return exact;
        }

        const int segmentBytes = 64 * 1024;
        var segments = new List<(byte[] Bytes, int Count)>();
        var total = 0;
        while (true)
        {
            var capacity = Math.Min(segmentBytes, maximumBytes - total + 1);
            var segment = new byte[capacity];
            var count = 0;
            while (count < segment.Length)
            {
                var read = await stream.ReadAsync(
                        segment.AsMemory(count), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0) break;
                count += read;
            }
            if (count == 0) break;
            total += count;
            if (total > maximumBytes)
                throw new PlayniteBridgeTransportException(
                    isMalformed: true, isOverBudget: true);
            segments.Add((segment, count));
            if (count < segment.Length) break;
        }

        var result = GC.AllocateUninitializedArray<byte>(total);
        var offset = 0;
        foreach (var (bytes, count) in segments)
        {
            bytes.AsSpan(0, count).CopyTo(result.AsSpan(offset));
            offset += count;
        }
        return result;
    }
}

internal sealed class WindowsCredentialPlayniteTokenStore : IPlayniteCredentialStore
{
    private readonly string target;
    internal WindowsCredentialPlayniteTokenStore(string target = Target) => this.target = target;
    private const int GenericCredential = 1;
    private const int LocalMachinePersistence = 2;
    private const int NotFound = 1168;
    internal const string Target =
        "WidgetRail/PlayniteLibrary/PlayniteBridge/v1/widgetrail.samples.playnite-library";

    public ValueTask<string?> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!NativeMethods.CredRead(target, GenericCredential, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == NotFound) return ValueTask.FromResult<string?>(null);
            throw new PlayniteCredentialException(error);
        }
        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
            if (credential.CredentialBlobSize is < 1 or >
                    PlayniteBridgeClient.MaximumTokenCharacters ||
                credential.CredentialBlob == IntPtr.Zero)
                throw new PlayniteCredentialException();
            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            try
            {
                var token = new UTF8Encoding(false, true).GetString(bytes);
                PlayniteBridgeClient.ValidateToken(token);
                return ValueTask.FromResult<string?>(token);
            }
            catch (DecoderFallbackException exception)
            {
                throw new PlayniteCredentialException(exception);
            }
            catch (ArgumentException exception)
            {
                throw new PlayniteCredentialException(exception);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { NativeMethods.CredFree(pointer); }
    }

    public ValueTask SaveAsync(string token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlayniteBridgeClient.ValidateToken(token);
        var bytes = Encoding.UTF8.GetBytes(token);
        var blob = Marshal.AllocCoTaskMem(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new NativeCredential
            {
                Type = GenericCredential,
                TargetName = target,
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = LocalMachinePersistence,
                UserName = "WidgetRail Playnite Library",
            };
            if (!NativeMethods.CredWrite(ref credential, 0))
                throw new PlayniteCredentialException(Marshal.GetLastWin32Error());
            return ValueTask.CompletedTask;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            for (var index = 0; index < bytes.Length; index++) Marshal.WriteByte(blob, index, 0);
            Marshal.FreeCoTaskMem(blob);
        }
    }

    public ValueTask DeleteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!NativeMethods.CredDelete(target, GenericCredential, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != NotFound) throw new PlayniteCredentialException(error);
        }
        return ValueTask.CompletedTask;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public int Flags;
        public int Type;
        public string? TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    private static class NativeMethods
    {
        [DllImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true,
            CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredRead(
            string target, int type, int flags, out IntPtr credential);

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true,
            CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredWrite(ref NativeCredential credential, int flags);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true,
            CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CredDelete(string target, int type, int flags);

        [DllImport("advapi32.dll")]
        internal static extern void CredFree(IntPtr credential);
    }
}

internal sealed class PlayniteBridgeTransportException : Exception
{
    internal PlayniteBridgeTransportException(
        bool isMalformed,
        Exception? inner = null,
        bool isOverBudget = false)
        : base("The bounded WidgetRail for Playnite transport failed.", inner)
    {
        IsMalformed = isMalformed;
        IsOverBudget = isOverBudget;
    }

    internal bool IsMalformed { get; }
    internal bool IsOverBudget { get; }
}

internal sealed class PlayniteBridgeDataException : Exception
{
    internal PlayniteBridgeDataException(string code, Exception? inner = null)
        : base("The bounded WidgetRail for Playnite data operation failed.", inner) => Code = code;

    internal string Code { get; }
}

internal sealed class PlayniteCredentialException : Exception
{
    internal PlayniteCredentialException() : base("The Playnite credential store failed.") { }
    internal PlayniteCredentialException(int error)
        : base($"The Playnite credential store failed with Windows error {error}.") { }
    internal PlayniteCredentialException(Exception inner)
        : base("The Playnite credential store failed.", inner) { }
}
