using WidgetRail.WindowsSpotifyProvider;
using WidgetRail.Samples.Shared;

namespace WidgetRail.Samples.SpotifyWidget;

internal sealed class SpotifyApplicationService(
    WindowsSpotifyPlatformBackend backend,
    SpotifyIntegrationIdentity identity,
    ISpotifySetupActions? setupActions = null) :
    ISpotifyApplicationService, ISpotifyLocalTransport, IMusicExportSource
{
    private async Task<string> ExportAccountAsync(CancellationToken token)
    {
        var auth = await GetAuthorizationAsync(token).ConfigureAwait(false);
        if (auth.State != SpotifyAuthorizationState.Connected || string.IsNullOrEmpty(auth.CachePartitionId))
            throw new TransferProblem("Close this window, sign in to Spotify, then return to Music Library to import.");
        return auth.CachePartitionId;
    }

    async Task<ExportMenu> IMusicExportSource.CollectionsAsync(CancellationToken token) =>
        await _backend.ExportApi.CollectionsAsync(_identity, await ExportAccountAsync(token), token).ConfigureAwait(false);
    async Task<MusicTransfer> IMusicExportSource.ReadCollectionAsync(ExportMenu menu, ExportChoice choice, CancellationToken token)
    {
        if (await ExportAccountAsync(token) != menu.Account) throw new TransferProblem("The Spotify account changed. Choose again.");
        return await _backend.ExportApi.ReadAsync(_identity, menu, choice, token).ConfigureAwait(false);
    }
    async Task<bool> IMusicExportSource.IsExportAccountAsync(string account, CancellationToken token)
        => (await GetAuthorizationAsync(token).ConfigureAwait(false)).CachePartitionId == account;

    public event EventHandler? LocalTransportChanged
    {
        add => _backend.LocalTransportChanged += value;
        remove => _backend.LocalTransportChanged -= value;
    }
    public SpotifyLocalTransportObservation? GetLocalTransport() =>
        _backend.GetLocalTransport(_identity);

    public ValueTask<bool> ControlLocalPlayerAsync(WidgetRail.WidgetProtocol.WidgetPlayerRequest request, CancellationToken token) =>
        _backend.ControlLocalPlayerAsync(_identity, request, token);

    private readonly WindowsSpotifyPlatformBackend _backend = backend ??
        throw new ArgumentNullException(nameof(backend));
    private readonly SpotifyIntegrationIdentity _identity = identity;
    private readonly ISpotifySetupActions _setupActions = setupActions ??
        new SpotifyWindowsSetupActions();

    public ValueTask<SpotifyConfigurationSummary> ConfigureClientAsync(
        string clientId,
        CancellationToken cancellationToken = default) => new(
        _backend.ConfigureSpotifyClientAsync(
            _identity, new ConfigureSpotifyClientRequest(clientId), cancellationToken));

    public ValueTask CopyRedirectUriAsync(
        CancellationToken cancellationToken = default) =>
        _setupActions.CopyRedirectUriAsync(cancellationToken);

    public ValueTask<SpotifyConfigurationSummary> GetConfigurationAsync(
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyConfigurationAsync(_identity, cancellationToken));

    public ValueTask<SpotifyAuthorizationSummary> GetAuthorizationAsync(
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyAuthorizationAsync(
            _identity, SpotifyApplicationContract.RequiredAuthorizationScopes,
            cancellationToken));

    public ValueTask<SpotifyAuthorizationSummary> ConnectAsync(
        IReadOnlyCollection<SpotifyAuthorizationScope> requestedScopes,
        CancellationToken cancellationToken = default) => new(
        _backend.ConnectSpotifyAsync(_identity,
            new ConnectSpotifyRequest(requestedScopes.ToArray()), cancellationToken));

    public ValueTask<SpotifyAuthorizationSummary> DisconnectAsync(
        CancellationToken cancellationToken = default) => new(
        _backend.DisconnectSpotifyAsync(_identity, cancellationToken));

    public ValueTask<SpotifyPlaybackSummary> GetPlaybackAsync(
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyPlaybackAsync(_identity, cancellationToken));

    public ValueTask ControlPlaybackAsync(
        SpotifyPlaybackCommand command,
        CancellationToken cancellationToken = default) => new(
        _backend.ControlSpotifyPlaybackAsync(_identity, command, cancellationToken));

    public ValueTask<SpotifyDevicesSummary> GetDevicesAsync(
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyDevicesAsync(_identity, cancellationToken));

    public ValueTask TransferPlaybackAsync(
        string deviceId,
        bool continuePlaying,
        CancellationToken cancellationToken = default) => new(
        _backend.TransferSpotifyPlaybackAsync(_identity,
            new TransferSpotifyPlaybackRequest(deviceId, continuePlaying), cancellationToken));

    public ValueTask<SpotifyQueueSummary> GetQueueAsync(
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyQueueAsync(_identity, cancellationToken));

    public ValueTask<SpotifyPlaylistItemsPageSummary> GetLikedSongsAsync(int offset, int limit, string? expectedAccount,
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyLikedSongsAsync(_identity, offset, limit, expectedAccount, cancellationToken));

    public ValueTask<IReadOnlyList<bool>> GetSavedItemsAsync(IReadOnlyList<string> uris,
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifySavedItemsAsync(_identity, uris, cancellationToken));

    public ValueTask SetSavedItemAsync(string uri, bool saved,
        CancellationToken cancellationToken = default) => new(
        _backend.SetSpotifySavedItemAsync(_identity, uri, saved, cancellationToken));

    public ValueTask AddToQueueAsync(
        string uri,
        string? deviceId = null,
        CancellationToken cancellationToken = default) => new(
        _backend.AddSpotifyQueueItemAsync(_identity,
            new AddSpotifyQueueItemRequest(uri, deviceId), cancellationToken));

    public ValueTask StartPlaybackAsync(
        StartSpotifyPlaybackRequest request,
        CancellationToken cancellationToken = default) => new(
        _backend.StartSpotifyPlaybackAsync(_identity, request, cancellationToken));

    public ValueTask<SpotifyLocalPlaybackSummary> GetLocalPlaybackAsync(
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyLocalPlaybackAsync(_identity, cancellationToken));

    public ValueTask<SpotifyLocalPlaybackSummary> ControlLocalPlaybackAsync(
        SpotifyLocalPlaybackCommand command,
        CancellationToken cancellationToken = default) => new(
        _backend.ControlSpotifyLocalPlaybackAsync(_identity, command, cancellationToken));

    public ValueTask<SpotifyPlaylistPageSummary> GetPlaylistsAsync(
        int offset,
        int limit,
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyPlaylistsAsync(_identity,
            new SpotifyPlaylistPageRequest(offset, limit), cancellationToken));

    public ValueTask<SpotifyPlaylistSummary> GetPlaylistAsync(
        string playlistId,
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyPlaylistAsync(_identity, playlistId, cancellationToken));

    public ValueTask<SpotifyPlaylistItemsPageSummary> GetPlaylistItemsAsync(
        string playlistId,
        int offset,
        int limit,
        CancellationToken cancellationToken = default) => new(
        _backend.GetSpotifyPlaylistItemsAsync(_identity,
            new SpotifyPlaylistItemsRequest(playlistId, offset, limit), cancellationToken));

    public ValueTask DisposeAsync() => _backend.DisposeAsync();
    public ValueTask<SpotifySearchPage> SearchAsync(string query, SpotifySearchKind kind,
        int offset, int limit, CancellationToken cancellationToken = default) => new(
        _backend.SearchSpotifyAsync(_identity, query, kind, offset, limit, cancellationToken));
}
