using System.Security.Cryptography;
using WidgetRail.PlatformSettings;
using WidgetRail.Samples.SpotifyWidget;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetStyling;

internal static class SpotifyDockFixture
{
    internal static SpotifyWidget CreateWidget() => new(new Service());

    internal static async Task ServeAsync(string pipe, string settingsRoot)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "fixture/spotify");
        var manifest = ManifestJson.Deserialize(await File.ReadAllBytesAsync(Path.Combine(root, "manifest.json")));
        var files = manifest.IconAssets.Values.Select(asset => asset.Path).Distinct(StringComparer.Ordinal)
            .ToDictionary(path => path, path =>
            {
                var bytes = File.ReadAllBytes(Path.Combine(root, path));
                return new VerifiedPackageFile(path, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            }, StringComparer.Ordinal);
        var paths = new PlatformSettingsPaths(Path.GetFullPath(settingsRoot));
        var catalog = new ThemeCatalog(paths);
        var styles = WrssPackageLoader.LoadFile(Path.Combine(root, "default.wrss"));
        var compiled = ThemeLayerCompiler.Compile(catalog.BuiltInDefault.Package, styles,
            catalog.Load(ThemeIdentity.BuiltInNeonCircuit, ThemeIdentity.BuiltInNeonCircuitVersion).Package);
        var widget = new ConfiguredWidget
        {
            Id = "indexed-owned", Name = "Spotify dock fixture", InstanceId = "spotify-dock.fixture",
            PackageId = "dev.spotify-dock", PublisherId = "dev", WorkerExecutable = Environment.ProcessPath!,
            WorkerFingerprint = new('a', 64), CatalogFingerprint = new('a', 64),
            CompiledTheme = compiled.Theme ?? throw new InvalidOperationException("Invalid Spotify fixture theme."),
            StylePackage = styles, Icon = manifest.Presentation.Icon, PackageIcon = manifest.Presentation.PackageIcon,
            PackageRoot = root, VerifiedPackageFiles = files,
            PackageIconAssets = PackageIconAssetResolver.LoadMetadata(root, manifest, files),
            DeclaredPackageIconAssetIds = manifest.IconAssets.Keys.ToHashSet(StringComparer.Ordinal),
            PinningSupported = manifest.PinningSupported, DockPanels = manifest.Presentation.DockPanels,
            TrayActions = manifest.TrayActions,
        };
        await using var appearance = new PlatformAppearanceService(paths,
            new ThemeManager(new PlatformSettingsStore(paths), catalog));
        await appearance.StartAsync();
        await using var server = new WidgetBridgeServer(pipe, new([widget]), appearance: appearance);
        await server.RunAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
    }

    // Model a Connect device. Only the application service is substituted. No
    // client, sign-in flow, network transport, local audio or disk cache is used.
    private sealed class Service : ISpotifyApplicationService
    {
        private const string Device = "fixture-speakers";
        private const int Selection = 10;
        private readonly object gate = new();
        private readonly SpotifyMediaItemSummary[] tracks = Enumerable.Range(0, SpotifyApplicationContract.MaximumQueueItems + 1)
            .Select(i => i == Selection ? 2 : i) // Two occurrences of the same track in the preview.
            .Select(i => new SpotifyMediaItemSummary(SpotifyPlaybackItemType.Track, $"Track {i}", "Fixture artist",
                180000, null, $"spotify:track:{i:D22}", $"https://example.invalid/track/{i}", true)).ToArray();
        private int current;
        private bool playing = true;

        public ValueTask<SpotifyPlaybackSummary> GetPlaybackAsync(CancellationToken token)
        {
            lock (gate)
            {
                var item = tracks[current];
                return ValueTask.FromResult(new SpotifyPlaybackSummary(true, playing, 15000, item.DurationMilliseconds,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), SpotifyRepeatState.Off, false,
                    new(item.ItemType, item.Title, item.Subtitle, null, null, item.Uri),
                    new(false, false, false, false, false, false, false, false), "Spotify")
                    { DeviceId = Device, VolumePercent = 40 });
            }
        }

        public ValueTask<SpotifyQueueSummary> GetQueueAsync(CancellationToken token)
        {
            lock (gate)
                return ValueTask.FromResult(new SpotifyQueueSummary(tracks[current], tracks[(current + 1)..], false));
        }

        public ValueTask StartPlaybackAsync(StartSpotifyPlaybackRequest request, CancellationToken token)
        {
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                // Distinguish a click on the second copy from matching the first by URI.
                // The suffix includes all items beyond the ten-row preview as well.
                if (current != 0 || request.ItemUris == null ||
                    !request.ItemUris.SequenceEqual(tracks.Skip(Selection).Select(track => track.Uri)))
                    throw new InvalidOperationException("Expected the queue suffix starting at the tenth occurrence.");
                current = Selection;
                playing = true;
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask ControlPlaybackAsync(SpotifyPlaybackCommand command, CancellationToken token)
        {
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                switch (command.Operation)
                {
                    case SpotifyPlaybackOperation.Play: playing = true; break;
                    case SpotifyPlaybackOperation.Pause: playing = false; break;
                    case SpotifyPlaybackOperation.Next when current < tracks.Length - 1: ++current; break;
                    default: throw new NotSupportedException(command.Operation.ToString());
                }
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask<SpotifyConfigurationSummary> GetConfigurationAsync(CancellationToken token) =>
            ValueTask.FromResult(new SpotifyConfigurationSummary(true, SpotifyApplicationContract.ExactRedirectUri));
        public ValueTask<SpotifyAuthorizationSummary> GetAuthorizationAsync(CancellationToken token) =>
            ValueTask.FromResult(new SpotifyAuthorizationSummary(SpotifyAuthorizationState.Connected, [],
                SpotifyApplicationContract.RequiredAuthorizationScopes, null, "0123456789abcdef0123456789abcdef"));
        public ValueTask<SpotifyDevicesSummary> GetDevicesAsync(CancellationToken token) =>
            ValueTask.FromResult(new SpotifyDevicesSummary([new(Device, "Fixture speakers", "Computer", true, false, true, 40, false)]));
        public ValueTask<SpotifyLocalPlaybackSummary> GetLocalPlaybackAsync(CancellationToken token) =>
            ValueTask.FromResult(new SpotifyLocalPlaybackSummary(SpotifyLocalPlaybackState.Disabled, "Local", null, null));
        public ValueTask<IReadOnlyList<bool>> GetSavedItemsAsync(IReadOnlyList<string> uris, CancellationToken token) =>
            ValueTask.FromResult<IReadOnlyList<bool>>(new bool[uris.Count]);
        public ValueTask<SpotifyAuthorizationSummary> ConnectAsync(IReadOnlyCollection<SpotifyAuthorizationScope> scopes, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<SpotifyAuthorizationSummary> DisconnectAsync(CancellationToken token) => throw new NotSupportedException();
        public ValueTask TransferPlaybackAsync(string deviceId, bool continuePlaying, CancellationToken token) => throw new NotSupportedException();
        public ValueTask AddToQueueAsync(string uri, string? deviceId, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<SpotifyLocalPlaybackSummary> ControlLocalPlaybackAsync(SpotifyLocalPlaybackCommand command, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<SpotifyPlaylistPageSummary> GetPlaylistsAsync(int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<SpotifyPlaylistSummary> GetPlaylistAsync(string playlistId, CancellationToken token) => throw new NotSupportedException();
        public ValueTask<SpotifyPlaylistItemsPageSummary> GetPlaylistItemsAsync(string playlistId, int offset, int limit, CancellationToken token) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
