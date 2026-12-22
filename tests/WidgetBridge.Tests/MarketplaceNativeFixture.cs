using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;

// Used only by the test executable. Core workers, package admission, catalogue
// monitoring, consent, intents and installation are real; HTTP and clock are local.
internal static class MarketplaceNativeFixture
{
    private sealed record Configuration(string ReleaseRoot,string ProfileRoot,string PackagesDirectory,string ControlPath,string RequestLog,
        string? ThemeIndexDirectory = null, string? ThemePackagePath = null);
    private sealed record Control(string Version="1.0.0",string? FailPackage=null,int AdvanceSeconds=0,int DownloadDelayMs=0,
        bool ThemeFeedOffline = false);
    private sealed record Package(string Path,WidgetManifest Manifest);
    private static readonly JsonSerializerOptions Json=new(){PropertyNameCaseInsensitive=true};

    internal static async Task ServeAsync(string pipe,string root)
    {
        var config=JsonSerializer.Deserialize<Configuration>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"catalogue-native-fixture.json")),Json)!;
        root=Path.GetFullPath(root);
        if(root!=Path.GetFullPath(config.ProfileRoot)||root==PlatformSettingsPaths.CreateDefault().RootDirectory)
            throw new InvalidOperationException("Native catalogue fixture requires its exact isolated profile.");
        var examples = Path.Combine(root, "example-games.json");
        string[] ids = File.Exists(examples)
            ? ["widgetrail.firstparty.games-apps"]
            : ["widgetrail.firstparty.performance-monitor", "widgetrail.firstparty.audio-mixer"];
        var packages=ids.Select(id=>
        {
            var path=Path.Combine(config.PackagesDirectory,id+".wrwidget");
            using var archive=ZipFile.OpenRead(path);
            using var stream=archive.GetEntry("manifest.json")!.Open();using var bytes=new MemoryStream();stream.CopyTo(bytes);
            var manifest=ManifestJson.Deserialize(bytes.ToArray());
            if(manifest.Id!=id||manifest.Publisher!="widgetrail.firstparty")throw new InvalidDataException("Unexpected local acceptance package.");
            return new Package(path,manifest);
        }).ToArray();
        var catalogPath=Path.Combine(config.ReleaseRoot,"widget-catalog.json");
        var worker=Path.Combine(config.ReleaseRoot,"runtime","WidgetWorkerHost","WidgetWorkerHost.exe");
        var installed=Path.Combine(root,WidgetPackagePolicy.CatalogFolder);
        var paths=new PlatformSettingsPaths(root);var store=new PlatformSettingsStore(paths);
        var initial=await BridgeCatalog.LoadWithInstalledObservedAsync(catalogPath,installed,worker,default);
        if(initial.Warnings.Count!=0)throw new InvalidDataException(string.Join("; ",initial.Warnings));
        await using var monitor=new BridgeCatalogMonitor(catalogPath,installed,worker,initial.Catalog,initial.Warnings,
            installedCatalogPending:false,loadCatalog:async token=>
            {
                var load=await BridgeCatalog.LoadWithInstalledObservedAsync(catalogPath,installed,worker,token);
                return load with{Catalog=load.Catalog.WithWidgetSettings((await store.LoadAsync(token)).BuiltInWidgets)
                    .WithStoppedWidgets(await new WidgetStopStateStore(paths).LoadAsync(token))};
            },settingsFilePath:paths.SettingsFile);
        await using var appearance=new PlatformAppearanceService(paths,new ThemeManager(store,new ThemeCatalog(paths)));
        await appearance.StartAsync();
        var consent=new ConsentStore(Path.Combine(root,"consent"));
        await initial.Catalog.EnsureBundledPermissionDefaultsAsync(consent,default);
        var clock=new Clock(config.ControlPath);
        using var http=new Transport(config,packages);
        var sources=new BridgeMarketplaceSources(packages.Select(p=>new CuratedWidget(p.Manifest.Id,p.Manifest.Publisher,
            p.Manifest.Name,"Local acceptance package. Uses the normal review, permissions and update workflow.",[],
            ["This fixture serves verified local widget archives; it makes no GitHub requests."])).ToArray(),http,clock);
        var simulator = new SimulatedPlatformBrokerBackend();
        simulator.SetAudioSessions([new("game", "Test game", .8, false, true), new("music", "Test music", .35, false, true)]);
        simulator.SetAudioDevices([new("headphones", "Headphones", AudioDeviceDirection.Output, true),
            new("mic", "Headset microphone", AudioDeviceDirection.Input, true)]);
        if (File.Exists(examples))
        {
            // A disposable list of public titles and provider-produced icons.
            // No installed software is enumerated and the simulator cannot launch apps.
            var games = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(examples))!;
            var icons = games.Select((item, i) => (Id: $"example-{i}", item.Key, item.Value)).ToArray();
            simulator.SetAppLibraryBackend(icons.Select(game =>
                new AppLibraryBackendItemSummary(game.Id, game.Id, game.Key, AppLibraryKind.Game,
                    "example", "Steam") { SourceIdentity = "source-steam" }));
            simulator.AppLibraryIconHandler = (id, _) =>
                Task.FromResult(new AppLibraryIconSummary(icons.FirstOrDefault(game => game.Id == id).Value));
        }
        await using var server=new WidgetBridgeServer(pipe,initial.Catalog,256*1024,appearance,consent,
            simulator,monitor,residencyBudget:null,capabilityDiagnosticSink:null,
            settingsStore:store,marketplaceSources:sources);
        monitor.Start();
        await server.RunAsync(TimeSpan.FromSeconds(30),default);
    }

    private static Control ReadControl(string path)
    {
        var value=File.Exists(path)?JsonSerializer.Deserialize<Control>(File.ReadAllText(path),Json)??new():new();
        if(value.Version is not ("1.0.0" or "2.0.0")||value.AdvanceSeconds is <0 or >86400||value.DownloadDelayMs is <0 or >10000)
            throw new InvalidDataException("Invalid native acceptance control.");
        return value;
    }
    private sealed class Clock(string path):TimeProvider
    {public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UtcNow.AddSeconds(ReadControl(path).AdvanceSeconds);}
    private sealed class Transport(Configuration config,Package[] packages):HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string,byte[]> archives=new();
        private readonly object logGate=new();
        // Release-policy tests must advertise the original version and serve the exact signed bytes.
        private static string Version(Package package, Control state) =>
            WidgetPackagePolicy.ReleaseFingerprint is null ? state.Version : package.Manifest.Version;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var state=ReadControl(config.ControlPath);var uri=request.RequestUri!;
            lock(logGate)File.AppendAllText(config.RequestLog,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,path=uri.AbsolutePath,version=state.Version})+Environment.NewLine);
            if (config.ThemeIndexDirectory is { } themeIndexes && uri.AbsoluteUri == ThemeCataloguePublication.Origin + "index.json")
            {
                if (state.ThemeFeedOffline) return new(HttpStatusCode.ServiceUnavailable);
                var indexBytes = await File.ReadAllBytesAsync(Path.Combine(themeIndexes, state.Version + ".json"), token);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(indexBytes), Headers = { ETag = new($"\"{state.Version}\"") } };
            }
            if (config.ThemePackagePath is { } themePackage &&
                uri.AbsoluteUri == ThemeCataloguePublication.Origin + "packages/" + Path.GetFileName(themePackage))
            {
                await Task.Delay(state.DownloadDelayMs, token);
                var themeBytes = await File.ReadAllBytesAsync(themePackage, token);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(themeBytes) };
            }
            if(uri.Host=="api.github.com")
            {
                if(!uri.AbsolutePath.Contains("/releases",StringComparison.Ordinal))throw new InvalidOperationException("Unexpected metadata request.");
                return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new[]{new{
                    draft=false,prerelease=false,tag_name="native-fixture-"+state.Version,
                    assets=packages.Select(p=>new{name=p.Manifest.Id+"-"+Version(p,state)+".wrwidget",size=Archive(p,Version(p,state)).Length,
                        digest="sha256:"+Convert.ToHexString(SHA256.HashData(Archive(p,Version(p,state))))}).ToArray()}}))};
            }
            if(uri.Host!="github.com")throw new InvalidOperationException("The native fixture never falls back to external HTTP.");
            var package=packages.Single(p=>uri.AbsolutePath.EndsWith(p.Manifest.Id+"-"+Version(p,state)+".wrwidget",StringComparison.Ordinal));
            await Task.Delay(state.DownloadDelayMs,token);
            return state.FailPackage==package.Manifest.Id?new(HttpStatusCode.ServiceUnavailable):new(HttpStatusCode.OK){Content=new ByteArrayContent(Archive(package,Version(package,state)))};
        }
        private byte[] Archive(Package package,string version)=>archives.GetOrAdd(package.Manifest.Id+":"+version,_=>
        {
            if (WidgetPackagePolicy.ReleaseFingerprint is not null) return File.ReadAllBytes(package.Path);
            using var original=ZipFile.OpenRead(package.Path);using var buffer=new MemoryStream();
            using(var output=new ZipArchive(buffer,ZipArchiveMode.Create,leaveOpen:true))
            foreach(var entry in original.Entries)
            {
                var copy=output.CreateEntry(entry.FullName,CompressionLevel.Fastest);copy.LastWriteTime=entry.LastWriteTime;
                using var destination=copy.Open();
                if(entry.FullName=="manifest.json")destination.Write(ManifestJson.Serialize(package.Manifest with{Version=version}));
                else{using var source=entry.Open();source.CopyTo(destination);}
            }
            return buffer.ToArray();
        });
    }
}
