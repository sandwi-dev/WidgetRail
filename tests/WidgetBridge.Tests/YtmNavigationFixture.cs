using WidgetRail.Samples.YtMusicWidget.Standalone;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetStyling;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.PlatformBroker;
using System.Security.Cryptography;

internal static class YtmNavigationFixture
{
    internal static async Task ServeAsync(string pipe, string mode, string? settingsRoot = null)
    {
        if (mode is not ("reordered" or "removed" or "ambiguous" or "performance" or "queue" or "queue-last" or "queue-return" or "queue-changing" or "dock" or "wave")) throw new ArgumentException("Unknown navigation case.", nameof(mode));
        if (mode == "wave") ArgumentException.ThrowIfNullOrWhiteSpace(settingsRoot);
        var packageRoot = Path.Combine(AppContext.BaseDirectory, "fixture/ytm");
        var manifestBytes = await File.ReadAllBytesAsync(Path.Combine(packageRoot, "manifest.json"));
        var manifest = ManifestJson.Deserialize(manifestBytes);
        var assets = manifest.IconAssets!.Values.Select(asset => asset.Path);
        if (mode == "wave") assets = assets.Concat(["web/player.html", "web/web-session.js"]);
        var files = assets.Distinct(StringComparer.Ordinal)
            .ToDictionary(path => path, path =>
            {
                var bytes = File.ReadAllBytes(Path.Combine(packageRoot, path));
                return new VerifiedPackageFile(path, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            }, StringComparer.Ordinal);
        var icons = PackageIconAssetResolver.LoadMetadata(packageRoot, manifest, files);
        var styles = WrssPackageLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, "fixture/ytm-default.wrss"));
        var paths = new PlatformSettingsPaths(settingsRoot ?? Path.Combine(Path.GetTempPath(), "wrail-ytm-navigation-themes"));
        var catalog = new ThemeCatalog(paths);
        var theme = ThemeLayerCompiler.Compile(catalog.BuiltInDefault.Package, styles,
            catalog.Load(ThemeIdentity.BuiltInNeonCircuit, ThemeIdentity.BuiltInNeonCircuitVersion).Package).Theme!;
        var configured = new ConfiguredWidget
        {
            Id = "indexed-owned", Name = "YouTube Music navigation fixture", InstanceId = "ytm-navigation-" + mode,
            PackageId = "dev.ytm-navigation", PublisherId = "fixture.publisher", WorkerExecutable = Environment.ProcessPath!,
            ExecutionTrust = mode == "wave" ? WidgetExecutionTrust.FullTrustCurrentUser : WidgetExecutionTrust.Sandboxed,
            WorkerFingerprint = new('a', 64), CatalogFingerprint = new('a', 64), CompiledTheme = theme,
            PackageRoot = packageRoot, VerifiedPackageFiles = files, PackageIconAssets = icons,
            PackageContentDigest = Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant(),
            PackageIcon = manifest.Presentation.PackageIcon, Icon = manifest.Presentation.Icon,
            DeclaredPackageIconAssetIds = manifest.IconAssets.Keys.ToHashSet(StringComparer.Ordinal),
        };
        if (mode is "dock" or "wave")
            configured = configured with
            {
                PinningSupported = manifest.PinningSupported, DockPanels = manifest.Presentation.DockPanels,
                TrayActions = manifest.TrayActions, StylePackage = styles,
            };
        await using var appearance = settingsRoot == null ? null : new PlatformAppearanceService(paths,
            new ThemeManager(new PlatformSettingsStore(paths), catalog));
        if (appearance != null) await appearance.StartAsync();
        await using var server = new WidgetBridgeServer(pipe, new([configured]), appearance:appearance,
            platformBackend: mode == "wave" ? new SimulatedPlatformBrokerBackend() : null,
            consentStore: mode == "wave" ? new ConsentStore(Path.Combine(settingsRoot!, "consent")) : null);
        await server.RunAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
    }

    internal sealed class Service(string mode, WidgetWebSessionService? web = null) : IMusicService
    {
        private int artistReads;
        public MusicState State { get; private set; } = InitialState(mode);
        private static MusicState InitialState(string mode)
        {
            if (mode is not ("queue" or "queue-last" or "queue-return" or "queue-changing" or "dock" or "wave")) return MusicState.Empty with { Connected = true };
            var current = mode == "queue-last" ? 179 : mode == "queue-return" ? 9 : 120;
            var queue = Enumerable.Range(0, 180).Select(i => new MusicItem("song" + i, "song", "Song " + i, "Mock artist")).ToArray();
            if (mode == "wave")
                queue[current] = new("sample", "song", "After the Rain", "Midnight Orchestra", "https://example.invalid/cover.png");
            queue[1] = queue[current];
            if (mode == "dock") queue[current + 10] = queue[current + 1];
            return new(true, queue, current, false, "off",
                new(queue[current].Id, Playing: mode == "queue", Position: 33, Duration: 150));
        }
        public event Action? Changed;
        private WidgetWebSession? session;
        public async Task InitializeAsync(CancellationToken token)
        {
            if (web == null || session != null) return;
            var source = WebSessionSource.Package("web/player.html",
                [new() { Path="web/player.html", ContentType="text/html" },
                 new() { Path="web/web-session.js", ContentType="text/javascript" }]) with { AllowAutoplay=true };
            session = await web.OpenAsync(new("playback", "Synthetic music", source)
            {
                Browser = new() { Chrome=BrowserChrome.OnDemand, Background=BrowserBackgroundMode.KeepAlive }
            }, token);
            playback = ObservePlayerAsync(session, lifetime.Token);
        }

        private async Task ObservePlayerAsync(WidgetWebSession page, CancellationToken token)
        {
            await foreach (var message in page.ReadMessagesAsync(token))
            {
                if (!message.TryGetProperty("state", out var state)) continue;
                State = State with { Player = new("sample", state.GetProperty("playing").GetBoolean(),
                    state.GetProperty("buffering").GetBoolean(), state.GetProperty("position").GetDouble(),
                    state.GetProperty("duration").GetDouble()) };
                Changed?.Invoke();
            }
        }
        public async Task<MusicPage> BrowseAsync(string kind, string value, CancellationToken token)
        {
            await Task.Delay(120, token); // Make loading/restoration cross real worker publications.
            if (mode == "wave" && kind == "search")
            {
                if (value.Length == 0) return new("Search", []);
                if (value != "Tidal Lines") throw new InvalidOperationException("Unexpected fixture search");
                string[] songs = ["After the Rain", "Shoreline", "Golden Hour", "Low Tide", "Wildflowers", "Daybreak"];
                return new("Songs", songs.Select((title, i) => new MusicItem(i == 0 ? "sample" : "song" + i,
                    "song", title, "Midnight Orchestra · Tidal Lines", "https://example.invalid/cover.png")).ToArray());
            }
            if (kind == "home") return new("Artists", Enumerable.Range(0, mode == "performance" ? 10000 : 100).Select(index => new MusicItem("artist" + index, "artist", "Artist " + index)).ToArray());
            if (kind == "library" && mode == "queue-return") return new("Your playlists", Enumerable.Range(0, 20).Select(i => new MusicItem("list" + i, "playlist", "Playlist " + i)).ToArray());
            if (kind == "artist")
            {
                var items = Enumerable.Range(0, 100).Select(index => new MusicItem("album" + index, "album", "Album " + index)).ToArray();
                if (++artistReads > 1)
                {
                    Array.Reverse(items);
                    if (mode == "removed") items[24] = new("replacement", "album", "Replacement album");
                    if (mode == "ambiguous") items[0] = new("album75", "album", "Duplicate album identity");
                }
                return new("Artist albums " + artistReads, items);
            }
            if (kind == "album") return new("Album songs", [new("song", "song", "Synthetic song")]);
            throw new InvalidOperationException("Unexpected browse: " + kind);
        }
        public Task<IReadOnlyList<string>> SearchSuggestionsAsync(string query, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task ReadSongLikeAsync(MusicItem item, CancellationToken token) => Task.CompletedTask;
        private readonly CancellationTokenSource lifetime = new();
        private Task? playback;
        public async ValueTask DisposeAsync()
        {
            lifetime.Cancel();
            if (playback != null)
                try { await playback; } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            if (session != null) await session.DisposeAsync();
            lifetime.Dispose();
        }

        // The flyout sends no navigation or Next request during this change.
        // Keep the queue object stable, like the player's ordinary end event.
        private async Task FinishSongAsync(MusicState start, CancellationToken token)
        {
            await Task.Delay(3500, token);
            if (!ReferenceEquals(State, start)) return;
            var nearEnd = start with { Player = start.Player with { Position = start.Player.Duration - 1 } };
            State = nearEnd;
            Changed?.Invoke();
            await Task.Delay(1200, token);
            if (!ReferenceEquals(State, nearEnd)) return;
            var index = start.Index + 1;
            State = start with { Index = index, Player = new(start.Queue[index].Id, Playing:true, Duration:150) };
            Changed?.Invoke();
        }
        public Task<string> SignInAsync(CancellationToken token) => throw new NotSupportedException();
        public Task CancelSignInAsync(CancellationToken token) => throw new NotSupportedException();
        public Task DisconnectAsync(CancellationToken token) => throw new NotSupportedException();
        public Task PlayAsync(IReadOnlyList<MusicItem> tracks, int index, CancellationToken token) => throw new NotSupportedException();
        public async Task SelectQueueItemAsync(IReadOnlyList<MusicItem> expectedQueue, int index, CancellationToken token)
        {
            if (mode != "dock") throw new NotSupportedException();
            await Task.Delay(65, token);
            if (!ReferenceEquals(State.Queue, expectedQueue)) throw new InvalidOperationException("Unexpected queue replacement");
            State = State with { Index = index, Player = new(State.Queue[index].Id, Playing:true, Duration:150) };
            Changed?.Invoke();
        }
        public Task RemoveQueueItemAsync(IReadOnlyList<MusicItem> expectedQueue, int index, CancellationToken token) => throw new NotSupportedException();
        public Task SetSongLikeAsync(MusicItem item, bool liked, CancellationToken token) => throw new NotSupportedException();
        public Task RadioAsync(MusicItem song, CancellationToken token) => throw new NotSupportedException();
        public Task<PlayNextResult> PlayNextAsync(MusicItem item, CancellationToken token) => throw new NotSupportedException();
        public async Task CommandAsync(string command, double? value, CancellationToken token)
        {
            if (mode == "wave" && session != null && command is "toggle" or "seek")
            {
                await session.RequestAsync<object, System.Text.Json.JsonElement>(command, new { value }, token);
                return;
            }
            if (mode == "dock")
            {
                await Task.Delay(40, token);
                State = State with { Player = command switch
                {
                    "toggle" => State.Player with { Playing = !State.Player.Playing },
                    "seek" when value is not null => State.Player with { Position = value.Value },
                    _ => throw new NotSupportedException(command)
                }};
                if (command == "toggle" && State.Player.Playing && State.Player.Position > 0)
                    playback ??= FinishSongAsync(State, lifetime.Token);
                Changed?.Invoke();
                return;
            }
            if (mode == "queue-changing")
            {
                // Simulate synchronization from another device after a transport
                // request. The host must survive a replacement during entry.
                await Task.Delay(10, token);
                if (command == "next")
                {
                    var reordered = State.Queue.Where((_, index) => index != 120).Reverse().ToArray();
                    State = State with { Queue = reordered, Index = 58, Shuffle = true,
                        Player = new(reordered[58].Id, Playing:true, Position:2, Duration:150) };
                }
                else if (command == "previous")
                {
                    State = MusicState.Empty with { Connected = true };
                }
                else throw new NotSupportedException(command);
                Changed?.Invoke();
                return;
            }
            if (mode is not ("queue" or "queue-last") || command is not ("previous" or "next"))
                throw new NotSupportedException();
            var state = State;
            var index = state.Index + (command == "previous" ? -1 : 1);
            await Task.Delay(150, token);
            State = state with { Index = index, Player = state.Player with { TrackId = state.Queue[index].Id, Position = 0 } };
            Changed?.Invoke();
            await Task.Delay(200, token);
            State = State with { Player = State.Player with { Position = 2 } };
            Changed?.Invoke();
        }
    }
}
