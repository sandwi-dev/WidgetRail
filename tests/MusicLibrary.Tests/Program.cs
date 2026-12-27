using System.Diagnostics;
using System.Text;
using WidgetRail.Samples.MusicLibrary;
using WidgetRail.Shared;
using WidgetRail.Samples.Shared;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

var root = Directory.CreateTempSubdirectory("music-offline-");
try
{
    var styles = Path.Combine(AppContext.BaseDirectory, "styles");
    var theme = WrssThemeCompiler.Compile(WrssPackageLoader.LoadFile(Path.Combine(styles, "default.wrss"), styles));
    Check(theme.IsValid, string.Join("; ", theme.Diagnostics));
    // Package admission runs in the managed host. Exercise its exact reader in
    // the managed run, without pulling that reflection-only reader into the
    // supplementary native worker test executable.
    if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
    {
        var manifest = ManifestJson.Deserialize(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "manifest.json")));
        var errors = WidgetManifestValidator.Validate(manifest);
        Check(errors.Count == 0, string.Join("; ", errors));
        Console.WriteLine("PASS manifest and WRSS");
    }
    else Console.WriteLine("PASS native WRSS (manifest validation requires the managed test run)");
    if (args.Contains("--panel-recovery")) { await PanelRecovery.RunAsync(root.CreateSubdirectory("recovery").FullName); return; }
    if (args.Contains("--late-cover-check")) { await OfflineDuringCoverDelay(); return; }
    if (args.Contains("--upcoming-preparation")) { await Ahead(); return; }
    if (args.Contains("--quality-cache")) { await NetworkQualityReplay(); await Ahead(); return; }
    if (args.Contains("--online-favorite")) { await ConnectedMusic(); return; }
    if (args.Contains("--search-art")) { await RestrictedSearchArtwork(); return; }
    if (args.Contains("--background-art")) { await BackgroundArtwork(); return; }
    if (args.Contains("--public-artist-probe"))
    {
        // Opt-in only. No user library, credentials or provider configuration.
        var catalogue = new EclipseMusic();
        var timer = Stopwatch.StartNew();
        try
        {
            // A second fixed reference distinguishes a busy search for one
            // name from a failure common to all artists. Never retry on 503.
            var queen = args is ["--public-artist-probe", "queen"];
            var name = queen ? "Queen" : "Nirvana";
            var matches = await catalogue.ArtistCreditsAsync(name, null, default);
            Console.WriteLine($"Namesakes {matches.Length} in {timer.ElapsedMilliseconds} ms");
            var identity = Guid.Parse(queen ? "0383dadf-2a4e-4d10-a46a-e9e041da8eb3" :
                "5b11f4ce-a62d-471e-81fc-a69a8278c7da");
            Check(matches.Any(i=>i.Id==identity.ToString("N")),"Reference artist missing");
            var albums = await catalogue.ArtistCreditsAsync(name,identity,default);
            Check(albums.Any(i=>i.Album && (queen
                ? i.Name=="A Night at the Opera" && i.Label.StartsWith("1975",StringComparison.Ordinal)
                : i.Name=="Nevermind" && i.Label=="1991-09-24")) &&
                albums.Any(i=>!i.Album && i.Description=="Band member"),"Release or artist relationship missing");
            Console.WriteLine($"PASS {albums.Count(i=>i.Album)} albums, {albums.Count(i=>!i.Album)} credits in {timer.ElapsedMilliseconds} ms");
        }
        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException)
        {
            Console.WriteLine($"Artist service unavailable in {timer.ElapsedMilliseconds} ms ({e.GetType().Name}, {((e as HttpRequestException)?.StatusCode)}, cooldown {catalogue.Cooldowns.Waiting("musicbrainz.org")})");
            Environment.ExitCode=2;
        }
        return;
    }
    if (args.Contains("--credits")) { await ArtistCredits(); return; }
    if (args.Contains("--artists")) { await ArtistJourney(); return; }
    if (args.Contains("--empty-discover")) { await EmptyDiscover(); await LocalMixJourney(); return; }
    if (args.Contains("--playback-art")) { await PlaybackArtwork(); await CoverIdentity(); return; }
    if (args.Contains("--decoder-alternatives")) { await DecoderAlternatives(); return; }
    if (args.Contains("--offline-clear")) { await OfflineReplay(); return; }
    if (args.Contains("--source-availability")) { await SourceAvailability(); await CollectionJourneys(); return; }
    if (args.Contains("--provider-contracts")) { await ProviderContracts(); await AlbumSiblingPlayback(); return; }
    if (args.Contains("--lyric-picker")) { await LyricPicker(); return; }
    if (args.Contains("--lyric-pin")) { await LyricPin(); return; }
    if (args.Contains("--picked-cover")) { await Picker(true); return; }
#if RENDERER_FIXTURES
    if (args is ["--export-panels" or "--export-queue-states", var output])
    {
        var directory = Directory.CreateDirectory(Path.GetFullPath(output)).FullName;
        var media = Directory.CreateDirectory(Path.Combine(directory, "media")).FullName;
        var names = WidgetRail.Tests.RendererFixtureExporter.SampleTracks;
        var first = Wave(media, names[0]);
        using (var pcm = new BinaryWriter(File.OpenWrite(first)))
        {
            const int samples = 8000 * 60;
            pcm.BaseStream.Position = 4;
            pcm.Write(samples * 2 + 36);
            pcm.BaseStream.Position = 40;
            pcm.Write(samples * 2);
            for (int i = 0; i < samples; i++)
                pcm.Write((short)(Math.Sin(i / 8d) * (4000 + 3800 * Math.Cos(i / 3000d))));
        }
        await File.WriteAllLinesAsync(Path.ChangeExtension(first, ".lrc"),
            ["[00:00.00]After the rain", "[00:05.00]All the lights come on", "[00:11.00]Reflections on the road", "[00:16.00]Carry us home"]);
        foreach (var title in names.Skip(1)) Wave(media, title);
        var files = await LocalMusic.ScanAsync(media, default);
        var source = new Library();
        var tracks = files.Files.Select((f,index) => f with { Tags = f.Tags with
        {
            Title = Path.GetFileNameWithoutExtension(f.Path)!, Artist = "Midnight Orchestra", Album = "Tidal Lines",
            Tagged = true, DurationMs = f.Path == first ? 60000 : 172000 + index * 6000
        }}).ToArray();
        source.Import(tracks);
        var ordered = tracks.OrderBy(i => i.Path != first).Select(i =>
            source.Songs.Values.Single(t => t.Files.Contains(i)).Id).ToArray();
        var transitions = args[0] == "--export-queue-states";
        var queue = Enumerable.Range(0, transitions ? 51 : ordered.Length)
            .Select(i => Occurrence.Create(ordered[i % ordered.Length])).ToArray();
        foreach (var count in transitions ? new[] { 50, 11, 10, 3, 1, 0 } : new[] { ordered.Length - 1 })
            await ExportQueue(count, transitions ? Path.Combine(directory, count.ToString()) : directory);
        return;

        async Task ExportQueue(int count, string destination)
        {
            source.ReplaceQueue(queue.Take(count + 1), 0);
            var storage = root.CreateSubdirectory("export-" + count).FullName;
            await new LibraryStore(storage).SaveAsync(LibraryData.Snapshot(source),default);
            var player = await Create(storage);
            try
            {
                await Act(player, "play.current");
                await Wait(() => Player(player) != null);
                var current = Snapshot(player);
                var wrss = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(styles,"default.wrss");
                foreach (var pin in current.PinnedLayouts)
                    WidgetRail.Tests.RendererFixtureExporter.WritePlayer(destination, pin.Id + "-pin", current, pin.Id, wrss);
                foreach (var layout in new[] { "music.compact", "music.upcoming" })
                {
                    Check(await player.OnControllerInputAsync(new(ControllerButton.View, ControllerEventPhase.Pressed,
                        ControllerInputContext.PinnedLayoutSelection, SnapshotSequence:1)
                        { PinnedLayoutId=layout, IsPinnedLayoutSelected=true, IsDockPanel=true }), "Dock selection declined");
                    WidgetRail.Tests.RendererFixtureExporter.WritePlayer(destination, layout + "-dock", Snapshot(player), layout, wrss);
                }
            }
            finally { await WidgetTestHost.DestroyAsync(player); }
        }
    }
#endif
    if (args.Contains("--early-skip")) { await EarlySkip(); return; }
    if (args.Contains("--panels")) { await PlayerPanels(); return; }
    if (args.Contains("--local-lyrics")) { TimedLyrics(); await Local(); await LyricPicker(); return; }
    if (args.Contains("--cover-format")) { await EmbeddedCovers(); await CacheIntegrity(); return; }
    if (args.Contains("--cache-presets"))
    {
        foreach (var budget in new[] {0,1,4,8}) await Pressure(budget);
        await TorBoxProviderTests.Run();
        return;
    }
    if (args.Contains("--search-cost")) { await Stress(); return; }
    if (args.Contains("--queue-cost")) { await Stress(measureQueue: true); return; }
    if (args is ["--discover-size","650" or "20000"])
    {
        await Pressure(discoverSize: int.Parse(args[1]));
        return;
    }
    if (args.Contains("--performance")) { await Stress(); await Pressure(); return; }
    if (args is ["--refresh-process",var scenario,var size,var run] &&
        scenario is "seed" or "offline" or "online" && size is "253" or "20000" && Guid.TryParseExact(run,"N",out _))
    {
        // Synthetic profiles are isolated even if an argument is mistyped.
        var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WidgetRail-Validation","metadata-"+run);
        int count=int.Parse(size);
        if (scenario=="seed")
        {
            Check(!Directory.Exists(directory),"Use a fresh test ID");
            await RefreshJourney(count,directory);
        }
        else
        {
            Check(File.ReadAllText(Path.Combine(directory,"fixture.txt"))==size,"Unrecognized fixture");
            await VerifyEnrichedProcess(directory,count,scenario=="offline");
        }
        return;
    }
    if (args.Contains("--enrichment-scale")) { await RefreshJourney(20000); return; }
    if (args.Contains("--source-status")) { await AddonPlayback(false); return; }
    if (args.Contains("--slow-source")) { await AddonPlayback(true); return; }
    if (args.Contains("--recovery")) { await AddonPlayback(false); await Delayed(); await Timeout(); return; }
    if (args.Contains("--queue-walk")) { await FailedQueueStep(); await Exports(); return; }
    if (args.Contains("--discovery-errors"))
    {
        await DiscoveryApi.Verify(root.CreateSubdirectory("receipts").FullName);
        await Discovery();
        return;
    }
    if (args.Contains("--search-recovery")) { await SearchRecovery(); await SourceSearchRecovery(); await Discovery(); return; }
    if (args.Contains("--match-review")) { await MatchReview(); await VerifiedCodeReplay(); return; }
    if (args.Contains("--home-layout")) { await HomeLayout(); return; }
    if (args is ["--home-layout-fixture",var stamp, ..] && Guid.TryParseExact(stamp,"N",out _))
    {
        await HomeLayout(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WidgetRail-Validation","home-"+stamp));
        return;
    }
    if (args.Contains("--metadata-throttle")) { await PlaybackCooldown(); await MetadataThrottle(); return; }
    if (args.Contains("--cover-retry")) { await PassiveCoverRetry(); await RefreshPolicy(); return; }
    if (args.Contains("--transfer-guards")) { await LinkedPlaylistActions(); await Transfer(); return; }
    if (args.Contains("--invalid-retry")) { await InvalidReplyRetry(); return; }
    if (args.Contains("--shelf-queue")) { await ShelfQueue(); return; }
    if (args.Contains("--saved-shelves")) { await SavedShelfJourney(); await ShelfPolicies(); return; }
    if (args.Contains("--shelf-policy")) { await ShelfReturn(); await ShelfOwnership(); return; }
    if (args is ["--listening-fixture", var tag] && Guid.TryParseExact(tag,"N",out _))
    {
        var location=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WidgetRail-Validation","home-"+tag);
        if(Directory.Exists(location)) throw new IOException("Use a fresh directory");
        Directory.CreateDirectory(location);
        await ImportedDiscovery(location);
        return;
    }
    if (args is ["--mixed-native-fixture", var destination, ..] &&
        (args.Length is 2 or 3 || args.Length == 4 && args[3] == "--with-archive"))
    {
        if (!Path.IsPathFullyQualified(destination) || Path.Exists(destination))
            throw new IOException("Supply a new absolute directory for the native playback fixture.");
        var archive = args.Length == 4
            ? (await ArchiveMusic.Default.FilesAsync("What_Child_Is_This_piano", default))
                .Single(file => file.Archive?.Path == "DS_20216.mp3")
            : null;
        await MixedPlaybackJourney(Directory.CreateDirectory(destination),
            args.Length >= 3 ? File.ReadAllBytes(args[2]) : null, archive);
        return;
    }
    if (args.Contains("--mixed-playback")) { await MixedPlaybackJourney(); return; }
    if (args.Contains("--sdk-journey")) { await ImportedDiscovery(queueJourney: true); return; }
    if (args.Contains("--imported-discovery")) { await ImportedDiscovery(); return; }
    if (args.Contains("--cover-pressure")) { await MixedCoverPressure(); return; }
    await VerifiedCodeReplay();
    await OfflineOwnership();
    if (args.Contains("--audio-ownership")) return;
    await CoverOwnership();
    if (args.Contains("--cover-ownership")) return;
    await LibraryWrites();
    if (args.Contains("--library-writes")) return;
    await SavedSwitches();
    if(args.Contains("--saved-switch")) return;
    await QueueNextActions();
    if(args.Contains("--play-next")) return;
    await Ahead();
    if(args.Contains("--ahead")) return;
    await DecoderAlternatives();
    await FailedQueueStep();
    await PanelRecovery.RunAsync(root.CreateSubdirectory("recovery").FullName);
    if(args.Contains("--failed-step")) { await QueueSelection(); return; }
    await AddonPlayback(false);
    if (args.Contains("--parallel")) return;
    await CoverDiskPolicy();
    await RefreshPolicy();
    if (args.Contains("--cover-disk")) return;
    await OfflineReplay();
    if (args.Contains("--offline")) return;
    await MatchReview();
    if (args.Contains("--review-match")) return;
    await PlaybackCooldown();
    await OfflineDuringCoverDelay();
    await NetworkQualityReplay();
    await MetadataThrottle();
    await PassiveCoverRetry();
    await PlaybackArtwork();
    await RestrictedSearchArtwork();
    await BackgroundArtwork();
    await AlbumSiblingPlayback();
    await CoverIdentity();
    if (args.Contains("--passive")) return;
    await EmptyDiscover();
    await ArtistJourney();
    await ArtistCredits();
    await HomeLayout();
    await LocalMixJourney();
    await ShelfReturn();
    await ShelfOwnership();
    await SavedShelfJourney();
    await ShelfPolicies();
    await ShelfQueue();
    if (args.Contains("--shelf-return")) return;
    await ImportEnrichment();
    await EmbeddedCovers();
    await CacheIntegrity();
    await RefreshJourney();
    if (args.Contains("--metadata")) return;
    await SearchRecovery();
    await SourceSearchRecovery();
    await SourceAvailability();
    await ProviderContracts();
    await InvalidReplyRetry();
    await ConnectedMusic();
    await ImportedDiscovery();
    await ImportedDiscovery(queueJourney: true);
    await MixedPlaybackJourney();
    await LinkedPlaylistActions();
    await Transfer();
    await CollectionJourneys();
    ServiceExports();
    TimedLyrics();
    await Local();
    await LyricPicker();
    await LyricPin();
    await Providers();
    await CloudResume();
    await TorBoxProviderTests.Run();
    await DiscoveryApi.Verify(root.CreateSubdirectory("receipts").FullName);
    await Discovery();
    await Catalog();
    await Picker();
    await Picker(true);
    await Matched();
    await Delayed();
    await Damaged();
    await Ambiguous();
    await Exports();
    await Suggestions();
    await PlayerPanels();
    await QueueSelection();
    await Large();
    if (args.Contains("--timeout")) await Timeout();
}
finally
{
    // Long-running process fixtures use a separate persistent directory.
    // Windows may have already reclaimed this empty scratch directory.
    try { root.Delete(recursive: true); }
    catch (DirectoryNotFoundException) when (!Directory.Exists(root.FullName)) { }
}

static void Check(bool condition, string reason)
{
    if (!condition) throw new InvalidOperationException(reason);
}
static bool OffersStop(ViewSnapshot screen) => Nodes(screen.Root).Single(n=>n.Id=="current.more")
    .SelectOptions.Any(o=>o.ActionId=="stop" && !o.IsDisabled);
static IEnumerable<ViewNode> Nodes(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(Nodes));
static ViewSnapshot Snapshot(MusicLibraryWidget widget)
{
    try
    {
        var snapshot = widget.RenderSnapshot("library.test", 1);
        var errors = WidgetTestHost.ValidateWinUiPresentation(snapshot);
        Check(errors.Count == 0, string.Join("; ", errors.Select(error => error.Code + " " + error.Message)));
        return snapshot;
    }
    catch (ProtocolValidationException ex) { throw new InvalidOperationException(string.Join(", ", ex.Errors), ex); }
}
static MediaPlayerDefinition? Player(MusicLibraryWidget widget) =>
    Nodes(Snapshot(widget).Root).SingleOrDefault(node => node.Id == "music.main")?.MediaPlayer;

static async Task Wait(Func<bool> ready)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    while (!ready()) await Task.Delay(15, timeout.Token);
}
static async Task<MusicLibraryWidget> Create(string state, ITorBoxLibrary? provider = null,
    Action<WidgetActivity>? report = null, ArchiveMusic? archive = null)
{
    var services = new WidgetTestHostServicesBuilder().WithHandler(WidgetActivityCapabilities.Report,
        (activity, _) =>
        {
            report?.Invoke(activity);
            return ValueTask.FromResult(new WidgetActivityReceipt(true));
        }).Build();
    var widget = WidgetTestHost.Attach(new MusicLibraryWidget(state, provider) { Archive = archive ?? ArchiveMusic.Default }, services);
    await WidgetTestHost.InitializeAsync(widget);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    await Wait(() => Nodes(Snapshot(widget).Root).All(node => node.Id != "opening"));
    return widget;
}
async Task HomeLayout(string? fixture = null)
{
    var db = fixture ?? root.CreateSubdirectory("home-layout").FullName;
    if (fixture != null)
    {
        if (Directory.Exists(db)) throw new InvalidOperationException("Use a new fixture folder");
        Directory.CreateDirectory(db);
    }
    var folder = Directory.CreateDirectory(Path.Combine(db,"songs")).FullName;
    string[] titles = ["First light", "Underneath a sky full of stars", "Sunrise", "Bloom", "Daybreak", "Headwaters"];
    string[] artists = ["River", "Amanda & the Northern Orchestra", "Fable", "Akira", "Blake", "Pia"];
    string[] albums = ["Threshold", "Somewhere beyond the frozen ocean", "Violet", "淡い色", "Change of season", "Into the wild"];
    for(int i=0; i<titles.Length; ++i)
    {
        var path=Wave(folder,"File"+i);
        if (fixture == null) continue;
        // Long, silent fixture keeps the current song stable through manual input.
        using var stream = new BinaryWriter(File.OpenWrite(path));
        const int size = 16000*130;
        stream.Seek(4,SeekOrigin.Begin); stream.Write(36+size);
        stream.Seek(40,SeekOrigin.Begin); stream.Write(size);
        stream.BaseStream.SetLength(size+44);
        if (i == 1 && args.Contains("--signal-layout"))
        {
            // Used with a muted isolated profile. Five seconds of lead-in
            // followed by changing levels and a quiet interval every 8 s.
            stream.Seek(44+16000*5,SeekOrigin.Begin);
            for (int sample=8000*5; sample<size/2; ++sample)
            {
                double t=sample/8000d;
                double level=t%8<2 ? 0 : .035*(1+Math.Sin(t*5));
                stream.Write((short)(level*short.MaxValue*(Math.Sin(2*Math.PI*140*t)+Math.Sin(2*Math.PI*400*t))));
            }
        }
    }
    var library=new Library { Preferences=new(PrepareNext:false,Disabled:["musicbrainz"]) };
    var files=(await LocalMusic.ScanAsync(folder,default)).Files.OrderBy(file=>file.Name).ToArray();
    library.Import(files.Select((file,i)=>file with {Tags=file.Tags with
        {Title=titles[i],Artist=artists[i],Album=albums[i],Tagged=true}}));
    var songs=library.Songs.Values.ToArray();
    var ids=songs.Select(s=>s.Id).ToArray();
    library.Playlists.Add(new(Guid.NewGuid().ToString("N"),"Night drive",ids));
    library.ReplaceQueue(ids.Select(Occurrence.Create),1);
    library.History.AddRange(ids);
    library.PositionMs=120;
    await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(library),default);
    if (fixture != null)
    {
        // Render the connected controls for layout checks. No credentials or real endpoint.
        if (args.Contains("--connected-layout"))
        {
            var provider = new MusicAddon(Guid.NewGuid().ToString("N"),"example","Example","https://music.example",[],["search","stream"],[]);
            new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),provider]);
        }
        return;
    }
    var widget=await Create(db);
    ViewNode Node(string name)=>Nodes(Snapshot(widget).Root).Single(n=>n.Id==name);
    try
    {
        Check(Node("song.artist").Text==artists[1] && Node("song.name").Text==titles[1],"Album displaced song or artist");
        Check(Node("current.source.name").ActionId==null && Node("current.sources").ActionId=="current.sources",
            "Source status must stay independent of the command");
        Check(Node("current.more").IsCommandMenu==true && Node("current.more").Text=="More","Player overflow lacks a visible label");
        Check(Node("start."+ids[1]).IsSelected==true,"Currently selected song missing in Home preview");
        Check(Node("start."+ids[0]+".icon").Glyph==WidgetGlyph.Music,"Song with no artwork repeated the application logo");
        await Act(widget,"home.list");
        Check(Rows(widget)==6 && Player(widget)==null,"Playlist title changed playback");
        await Act(widget,"music.back");
        await Act(widget,"home.start."+ids[1]);
        await Wait(()=>Player(widget)!=null);
        var revision=Player(widget)!.Revision;
        await Observe(widget,revision,NativePlaybackState.Playing);
        Check(Node("start."+ids[1]+".activity").Glyph==WidgetGlyph.Play,"Active song lacks a mark");
        await Observe(widget,revision,NativePlaybackState.Paused);
        Check(Node("start."+ids[1]+".activity").Glyph==WidgetGlyph.Pause &&
            Node("current.sources").AccessibilityLabel?.StartsWith("Change source")==true,"Paused mark or accessible source command missing");
        Check(Node("main.times").Children.First().Id=="main.elapsed" && Node("main.times").Children.Last().Id=="main.duration",
            "Time labels should leave the full width for the seek bar");
        await Act(widget,"favorite.current");
        Check(Player(widget)?.Revision==revision && Node("heart").IsSelected==true,"Favorite replaced the native player");
        await Act(widget,"home.shuffle");
        await Wait(()=>Player(widget)?.Revision!=revision);
        Check(Node("home.list").ActionId=="home.list" && Rows(widget)==6,"Shuffle navigated away from Home");
        var prior=Player(widget)!.Revision;
        await Act(widget,"tab.Discover");
        Check(Node("personal").Text=="Listen again" && Rows(widget)==3,
            "A fully heard six-song collection should offer an honestly labeled mix from the oldest half");
        var openAlbum=Nodes(Snapshot(widget).Root).First(n=>n.ActionId?.StartsWith("discover.album.")==true);
        Check(openAlbum.Children.Any(n=>n.Glyph==WidgetGlyph.ChevronRight),"Album lacks navigation affordance");
        await Act(widget,openAlbum.ActionId!);
        Check(Rows(widget)==1 && Node("collection.summary").Text?.Contains("1 song")==true && Player(widget)!.Revision==prior,
            "Exploring a suggested album interrupted playback");
        await Act(widget,"music.back");
        Check(Node("personal").Text=="Listen again" && Node(openAlbum.Id).ActionId==openAlbum.ActionId &&
            Node("browse.artists").ActionId=="filter.Artists","Lost album or artist links on Back");
        await Act(widget,"tab.Search");
        Check(Node("find.label").Text=="Find an audio file" && Node("search.options").Children.Count==1 &&
            Node("section.header").Children.Any(n=>n.Id=="find"), "File lookup crowds the active source at large text");
        await Act(widget,"tab.Library");
        await Act(widget,"filter.Albums");
        using(var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"home.albums"))
        using(var first=await host.AcquireAsync("music.list.Library",0,1))
        {
            var poster=first.Range.Items.Single().Root;
            Check(poster.StyleClasses.Contains("release") && Nodes(poster).Any(n=>n.StyleClasses.Contains("album-name")),
                "Library albums lost the art grid or caption");
        }
        await Row(widget,0);
        Check(Node("collection.summary").Text?.Contains("1 song")==true && Rows(widget)==1,"Album context missing");
        await Act(widget,"music.back");
        await Act(widget,"filter.Artists");
        await Row(widget,0);
        Check(Node("collection.summary").Text=="1 song in your library","Artist context missing");
        await Act(widget,"music.back");
        await Act(widget,"filter.History");
        Check(Node("history.order").Text?.Contains("Most recent first")==true,"History order unclear");
        await Act(widget,"current.sources");
        Check(Node("source.policy").Text?.StartsWith("Automatic")==true && Node("find.label").Text=="Find an audio file" &&
            !Nodes(Snapshot(widget).Root).Any(n=>n.Id=="auto.source"),"Source policy is ambiguous or has a redundant reset");
        await Act(widget,"music.back");
        await Act(widget,"tab.Now");
        await Act(widget,"lyrics");
        Check(Node("lyrics.file").Text=="Open lyrics file" && !string.IsNullOrWhiteSpace(Node("lyrics.song").Text),
            "Empty lyrics missing track or file action");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS Home identity, title and source hierarchy, favorite, queue actions and time layout");
}

async Task ArtistCredits()
{
    const string id="00000000-0000-0000-0000-000000000002";
    const string page="""
        {"id":"00000000-0000-0000-0000-000000000002","name":"River Echo","release-groups":[
        {"id":"00000000-0000-0000-0000-000000000003","title":"Dawn","primary-type":"Album","first-release-date":"2021"},
        {"id":"00000000-0000-0000-0000-000000000004","title":"Dusk","primary-type":"Album","first-release-date":"2024-02-29"},
        {"id":"00000000-0000-0000-0000-000000000005","title":"Wrong","primary-type":"Album","first-release-date":"2023-02-29"}],
        "relations":[
        {"type":"instrumental supporting musician","direction":"backward","artist":{"id":"00000000-0000-0000-0000-000000000006","name":"Alex"}},
        {"type":"instrumental supporting musician","direction":"backward","artist":{"id":"00000000-0000-0000-0000-000000000006","name":"Alex"}},
        {"type":"tribute","direction":"backward","artist":{"id":"00000000-0000-0000-0000-000000000007","name":"Tribute band"}}]}
        """;
    const string names="""
        {"artists":[{"id":"00000000-0000-0000-0000-000000000001","name":"River Echo","disambiguation":"Folk singer"},
        {"id":"00000000-0000-0000-0000-000000000002","name":"River Echo","disambiguation":"Rock band"},
        {"id":"00000000-0000-0000-0000-000000000007","name":"Other"}]}
        """;
    int unicodeCalls=0;
    var reader = new EclipseMusic { Get=(uri,_)=>{
        ++unicodeCalls;
        Check(Uri.UnescapeDataString(uri.Query).EndsWith("artist:\"밤 \\\"빛\\\"\""),"Artist name changed in query");
        return Task.FromResult<ReadOnlyMemory<byte>>("""{"artists":[]}"""u8.ToArray());
    }};
    await reader.ArtistCreditsAsync("밤 \"빛\"",null,default);
    await reader.ArtistCreditsAsync("밤 \"빛\"",null,default);
    Check(unicodeCalls==1,"Repeated artist search bypassed cache");
    reader.SetMemoryBudget(0);
    await reader.ArtistCreditsAsync("밤 \"빛\"",null,default);
    Check(unicodeCalls==2 && reader.CachedBytes==0,"Disabling cache did not evict the search");
    foreach(var mode in new[]{"normal","retry","disabled","late","hidden","no-services","wrong-id","settings"})
    {
        var db = root.CreateSubdirectory("credit-"+mode).FullName;
        var source = new MusicAddon(Guid.NewGuid().ToString("N"),"catalog","Records","https://records.example",[],["search","album"],[]);
        if(mode!="no-services") new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),source]);
        var library = new Library { Preferences=new(Disabled:mode=="disabled"?["musicbrainz"]:null) };
        library.Add(new Recording(Guid.NewGuid().ToString("N"),new Tags("Private song","River Echo","Dawn"),[]));
        await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(library),default);
        var calls=new System.Collections.Concurrent.ConcurrentQueue<string>();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse=new(){ Get=async (uri,_)=>{
            calls.Enqueue(uri.PathAndQuery);
            if (mode=="retry" && calls.Count==1) throw new HttpRequestException();
            if (mode is "late" or "hidden" or "settings") await release.Task;
            if(uri.AbsolutePath=="/ws/2/artist/") return Encoding.UTF8.GetBytes(names);
            if(uri.AbsolutePath=="/ws/2/artist/"+id) return Encoding.UTF8.GetBytes(mode=="wrong-id" ? page.Replace(id,Guid.Empty.ToString()) : page);
            if(uri.AbsolutePath=="/search")
                return """{"albums":[{"id":"release","artist":"River Echo","title":"Dusk"},{"id":"wrong","artist":"River Echo","title":"Other"}]}"""u8.ToArray();
            throw new IOException();
        }}},new WidgetTestHostServicesBuilder().Build());
        ViewNode? Node(string key)=>Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==key);
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Node("opening")==null);
            await Act(widget,"tab.Discover");
            await Act(widget,Nodes(Snapshot(widget).Root).Single(n=>n.ActionId?.StartsWith("discover.artist.")==true).ActionId!);
            Check(calls.IsEmpty && Rows(widget)==1,"Artist details should be local");
            await Act(widget,"settings");
            Check(Node("prefs.details")!=null,"Settings missing over an artist");
            await Act(widget,"settings.close");
            Check(calls.IsEmpty && Rows(widget)==1,"Leaving settings changed the saved artist page");
            if(mode=="disabled")
            {
                Check(Node("artist.credits")==null,"Disabled MusicBrainz action");
                await Act(widget,"credits."+Library.Id("River Echo"));
                Check(calls.IsEmpty,"Stale action used disabled source");
                continue;
            }
            var lookup=Node("artist.credits")?.ActionId ?? throw new Exception("Artist lookup missing");
            await Act(widget,lookup);
            await Wait(()=>!calls.IsEmpty);
            Check(Uri.UnescapeDataString(calls.First()).EndsWith("query=artist:\"River Echo\""),"Artist lookup leaked more than a name");
            if(mode is "late" or "hidden" or "settings")
            {
                if(mode=="late") await Act(widget,"music.back");
                else if (mode=="settings") await Act(widget,"settings");
                else await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
                release.SetResult();
                await Task.Delay(100);
                if(mode is "hidden" or "settings")
                {
                    if(mode=="settings") await Act(widget,"settings.close");
                    else await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
                    Check(Node("credits.retry")!=null,"No recovery after interrupted request");
                    await Act(widget,"music.back");
                }
                Check(Rows(widget)==1 && calls.Count==1 && Node("artist.credits")!=null,"Cancelled lookup replaced local data");
                continue;
            }
            if(mode=="retry")
            {
                await Wait(()=>Node("credits.retry")!=null);
                await Act(widget,lookup);
            }
            await Wait(()=>Rows(widget)==2);
            await Row(widget,1);
            if(mode=="wrong-id")
            {
                await Wait(()=>Node("credits.retry")!=null);
                Check(Rows(widget)==0,"Mismatched identity reached the list");
                continue;
            }
            await Wait(()=>Rows(widget)==3);
            using(var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"credit.test"))
            using(var lease=await host.AcquireAsync("music.list.Credits",0,3))
            {
                var rows=lease.Range.Items.Select(i=>string.Join(' ',Nodes(i.Root).Select(n=>n.Text))).ToArray();
                Check(rows[0].Contains("Dusk") && rows[0].Contains("2024-02-29") && rows[1].Contains("2021") &&
                    rows[2].Contains("Supporting musician") && !rows[2].Contains("Similar"),"Date accuracy or credit label: "+string.Join("|",rows));
            }
            int before=calls.Count;
            await Act(widget,"settings");
            await Act(widget,"prefs.details");
            await Act(widget,"settings.close");
            Check(Rows(widget)==3 && calls.Count==before,"Settings changed the credits");
            if(mode!="no-services")
            {
                await Row(widget,0);
                await Wait(()=>Rows(widget)==1);
                Check(calls.Last()=="/search?q=River%20Echo%20Dusk","Wrong album search");
                await Act(widget,"music.back");
                before++;
            }
            Check(Rows(widget)==3 && Player(widget)==null,"Return lost the artist directory or played music");
            await Act(widget,"music.back");
            await Row(widget,1);
            await Wait(()=>Rows(widget)==3);
            Check(calls.Count==before,"Revisiting the selected artist repeated requests");
        }
        finally { release.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
    }
    Console.WriteLine("PASS MusicBrainz namesakes, dates, supporting musicians, lookup scope, cache, disabled, outage, cancellation and return");
}

async Task ArtistJourney()
{
    foreach (var mode in new[]{"namesakes","failure","late","tracks-only"})
    {
        var db = root.CreateSubdirectory("artists-"+mode).FullName;
        var service = new MusicAddon(Guid.NewGuid().ToString("N"),"catalog","Records","https://records.example",[],["search","artist","album"],[]);
        new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),service]);
        var library = new Library();
        var tags = new Tags("Original", "River Echo", "Dawn", DurationMs:180000,Isrc:"USABC2000001");
        var saved = new Recording(Guid.NewGuid().ToString("N"),tags,[]);
        library.Add(saved);
        library.History.Add(saved.Id);
        await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(library),default);
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse=new(){ Get=async (uri,_)=>{
            calls.Enqueue(uri.PathAndQuery);
            if (uri.AbsolutePath=="/artist/second")
                return """{"albums":[{"id":"release","title":"New release","artist":"River Echo"}]}"""u8.ToArray();
            if (uri.AbsolutePath=="/album/release")
                return """{"tracks":[{"id":"other","title":"Other","artist":"River Echo"}]}"""u8.ToArray();
            if (mode=="late") await release.Task;
            if (mode=="failure" && calls.Count==1) throw new IOException();
            if (mode=="tracks-only")
                return """{"tracks":[{"id":"second","title":"Fresh track","artist":"River Echo"}]}"""u8.ToArray();
            return """{"artists":[{"id":"first","name":"River Echo"},{"id":"second","name":"River Echo"},{"id":"other","name":"Another Artist"}],"albums":[{"id":"album","title":"Dawn","artist":"River Echo"}],"tracks":[{"id":"original","title":"Original","artist":"River Echo","album":"Dawn","isrc":"USABC2000001","duration":180},{"id":"new","title":"Other","artist":"River Echo"},{"id":"wrong","title":"River Echo","artist":"Another Artist"}]}"""u8.ToArray();
        }}},new WidgetTestHostServicesBuilder().Build());
        ViewNode? Node(string id) => Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==id);
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Node("opening")==null);
            await Act(widget,"tab.Discover");
            var link = Nodes(Snapshot(widget).Root).Single(n=>n.ActionId?.StartsWith("discover.artist.")==true);
            await Act(widget,link.ActionId!);
            var lookup = Node("artist.provider."+service.Key)?.ActionId ?? throw new Exception("No named search");
            Check(calls.IsEmpty && Rows(widget)==1,"Artist navigation leaked a seed or lost the saved song");
            await Act(widget,lookup);
            await Wait(()=>calls.Count>0);
            Check(calls.Single()=="/search?q=River%20Echo","Only the selected artist name should leave the device");
            if (mode=="late")
            {
                await Act(widget,"music.back");
                release.SetResult();
                await Task.Delay(120);
                Check(Node("artist.origin")==null && Rows(widget)==1,"Late results replaced the artist page");
                continue;
            }
            if (mode=="failure")
            {
                await Wait(()=>Node("artist.retry")!=null);
                await Act(widget,lookup);
            }
            if (mode=="tracks-only")
            {
                await Wait(()=>Rows(widget)==1);
                Check(Player(widget)==null && calls.Count==1,"Track-only provider started playback");
                continue;
            }
            await Wait(()=>Rows(widget)==5);
            Check(Node("artist.origin")?.Text?.Contains("Several artists")==true,"Merged namesakes");
            using(var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test"))
            using(var lease=await host.AcquireAsync("music.list.Explore",0,5))
            {
                var labels = lease.Range.Items.Select(i=>string.Join(' ',Nodes(i.Root).Select(n=>n.Text))).ToArray();
                Check(labels[3].Contains("In library") && !labels[4].Contains("In library") &&
                    labels.All(l=>!l.Contains("Another Artist")),"Artist disambiguation or saved marker");
            }
            await Row(widget,1);
            await Wait(()=>Rows(widget)==1);
            await Row(widget,0);
            await Wait(()=>Rows(widget)==1);
            Check(calls.TakeLast(2).SequenceEqual(["/artist/second","/album/release"]),"Wrong artist or album opened");
            await Act(widget,"music.back");
            await Act(widget,"music.back");
            Check(Rows(widget)==5 && Player(widget)==null,"Back lost artist results or started audio");
            await Act(widget,"music.back");
            await Act(widget,"music.back");
            await Act(widget,lookup);
            Check(Node("artist.heading")!=null && calls.Count==(mode=="failure"?4:3),"Stale lookup or Back repeated requests");
        }
        finally { release.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
        Check((await new LibraryStore(db).ReadAsync(null,default)).Songs.Count==1,"Browsing saved a remote collection");
    }
    Console.WriteLine("PASS private artist exploration, namesakes, saved marker, track-only source, retry, Back and cancellation");
}

async Task LocalMixJourney()
{
    var folder = root.CreateSubdirectory("mix-files").FullName;
    var db = root.CreateSubdirectory("mix-state").FullName;
    for (int i=0; i<9; ++i) Wave(folder,"song"+i);
    var input = (await LocalMusic.ScanAsync(folder, default)).Files;
    var library = new Library();
    library.Import(input.Select((file,i) => file with { Tags = file.Tags with
        { Title = "Song " + i, Artist = "Artist " + (i / 3), Album = "Release " + (i % 3), Tagged = true } }));
    var songs = library.Songs.Values.ToArray();
    var favorite = songs.Single(s => s.Tags.Title == "Song 8");
    library.Favorites.Add(favorite.Id);
    await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(library),default);
    var widget = await Create(db);
    async Task<string[]> Keys(string page)
    {
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test");
        using var lease = await host.AcquireAsync("music.list."+page,0,Rows(widget));
        return lease.Range.Items.Select(item=>item.Key).ToArray();
    }
    try
    {
        await Act(widget,"tab.Discover");
        var keys = await Keys("Discover");
        Check(keys.Length==9 && keys[0]==favorite.Id &&
            keys.Take(3).Select(key=>library.Songs[key].Tags.Artist).Distinct().Count()==3,
            "Fresh library lacked a varied, favorite-led mix");
        await Act(widget,"discover.mix");
        Check((await Keys("Mix")).SequenceEqual(keys) && Player(widget)==null,"See all reordered the mix or started playback");
        await Act(widget,"music.back");
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        Check((await Keys("Discover")).SequenceEqual(keys), "Back or reopen reordered the mix");
        await Row(widget,2);
        await Wait(()=>Player(widget)!=null);
        Check(Player(widget)!.Source.Location==library.Songs[keys[2]].Files[0].Path, "Mix played wrong recording");
        await Act(widget,"tab.Now");
        Check(Rows(widget)==9,"Mix lost its queue");
        await Act(widget,"next");
        await Wait(()=>Player(widget)?.Source.Location==library.Songs[keys[3]].Files[0].Path);
        await Act(widget,"tab.Discover");
        Check(!(await Keys("Discover")).Contains(keys[3]),"Current track returned to Discover");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var duplicates = songs.Select((s,i)=>s with { Tags=s.Tags with { Artist="One artist",
        Isrc="USABC230000"+i } }).ToArray();
    var ids = LibraryMix.Build([duplicates[0],duplicates[3],duplicates[6],duplicates[0] with { Id="copy" },
        duplicates[1],duplicates[2]], [], []);
    Check(ids.Length==5 && ids.Take(3).SequenceEqual(duplicates.Take(3).Select(s=>s.Id)),
        "Single-artist mix repeated an album or duplicate recording too early");
    Console.WriteLine("PASS local mix, artist and album rotation, duplicate recording, favorite, See all, Back, reopen and contextual queue");
}

async Task EmptyDiscover()
{
    foreach (var mode in new[] { "new", "disabled", "catalog", "search" })
    {
        var db=root.CreateSubdirectory("empty-discover-"+mode).FullName;
        if (mode!="new")
        {
            var service=new MusicAddon(Guid.NewGuid().ToString("N"),"example","Fixture","https://fixture.example",[],
                [mode=="catalog" ? "catalog" : "search"],[],Enabled:mode!="disabled");
            new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),service]);
        }
        int calls=0;
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse=new(){Get=(_,_)=>{
            Interlocked.Increment(ref calls);
            return Task.FromResult<ReadOnlyMemory<byte>>("""{"tracks":[]}"""u8.ToArray());
        }}},new WidgetTestHostServicesBuilder().Build());
        ViewNode? Item(string key)=>Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==key);
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Item("opening")==null);
            await Act(widget,"tab.Discover");
            bool searchable=mode=="search";
            Check(Item("start.settings")?.ActionId=="settings" && Item("start.add")?.ActionId=="add",
                mode+" missing source setup or import on empty Discover");
            Check(searchable ? Item("explore")?.ActionId=="tab.Search" : Item("explore")==null,
                mode+" offered a search with no results possible or hid a working source");
            await Act(widget,"settings");
            Check(Item("connect")!=null,mode+" missing source entry");
            await Act(widget,"settings.back");
            Check(Item("start.add")!=null&&Item("connect")==null,"Settings lost Discover");
            await Act(widget,"add");
            Check(Item("connect.spotify")!=null && Item("pick")!=null,mode+" missing import action");
            await Act(widget,"music.back");
            Check(Item("start.settings")!=null,"Import lost Discover");
            await Act(widget,"tab.Search");
            Check((Item("start.settings")!=null)==!searchable,"Unexpected empty search guidance");
            Check(calls==0&&Player(widget)==null,"Empty onboarding performed network or playback work");
            await Act(widget,"search","Demo");
            await Task.Delay(600);
            Check(calls==(searchable?1:0)&&Player(widget)==null,"Incorrect eligibility while searching");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    Console.WriteLine("PASS Discover to setup, import and Search from empty, disabled, catalogue-only and searchable libraries");
}

async Task ShelfQueue()
{
    if (!OperatingSystem.IsWindows()) return;
    var db = root.CreateSubdirectory("shelf-queue").FullName;
    var source = new MusicAddon(Guid.NewGuid().ToString("N"), "test", "Records", "https://records.example", [],
        ["catalog","stream"], [new("tracks","New","track")]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),source]);
    var store = new LibraryStore(db);
    await store.SaveAsync(LibraryData.Snapshot(new Library { Preferences = new(PrepareNext:false, ArtworkMiB:0, Disabled:["musicbrainz"]) }),default);
    int catalogs=0, streams=0, other=0;
    Task<ReadOnlyMemory<byte>> Get(Uri uri, CancellationToken token)
    {
        if (uri.AbsolutePath == "/catalog/tracks")
        {
            ++catalogs;
            return Task.FromResult<ReadOnlyMemory<byte>>(
                """{"items":[{"id":"one","title":"One","artist":"Test"},{"id":"two","title":"Two","artist":"Test"},{"id":"three","title":"Three","artist":"Test"}]}"""u8.ToArray());
        }
        if (uri.AbsolutePath == "/stream/two")
        {
            ++streams;
            return Task.FromResult<ReadOnlyMemory<byte>>("""{"url":"https://audio.example/two.mp3"}"""u8.ToArray());
        }
        ++other;
        throw new IOException("Unexpected request");
    }
    var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse = new() { Get=Get },
        PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")))
    }, new WidgetTestHostServicesBuilder().Build());
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
        await Act(widget,"tab.Discover");
        await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="shelf.0"));
        await Act(widget,"shelf.all."+Library.Id(source.Key,"tracks"));
        Check(Rows(widget)==3 && catalogs==1 && streams==0 && other==0,"See all should reuse the catalogue without starting playback");
        await Row(widget,1);
        await Wait(()=>Player(widget)!=null);
        await Act(widget,"tab.Now");
        Check(Rows(widget)==3 && streams==1 && other==0,"Playing a shelf should resolve only the chosen song");
        await Act(widget,"favorite.current");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var restored = await store.ReadAsync(null,default);
    Check(restored.SavedCount==1 && restored.QueueTracks?.Length==2 && restored.Favorites.Count==1 &&
        restored.Current?.Tags.Title=="Two" && restored.Queue.Select(q=>restored.Songs[q.RecordingId].Tags.Title).SequenceEqual(["One","Two","Three"]),
        "The queue should survive separately from the saved favorite");
    var keep = restored.Queue[0].RecordingId;
    Check(restored.Keep([keep]),"Explicit save failed");
    restored.ReplaceQueue([restored.Queue[1]],0);
    Check(restored.Songs.Count==2 && restored.SavedSong(keep) && restored.QueueTracks==null,
        "Replacing the queue should discard only unsaved songs");
}

async Task ShelfPolicies()
{
    if(!OperatingSystem.IsWindows()) return;
    var rootPath=root.CreateSubdirectory("shelf-policy").FullName;
    var row=new MusicShelf("fresh","Fresh","track");
    var service=new MusicAddon(Guid.NewGuid().ToString("N"),"test","Test","https://policy.example/account-1",
        [],["catalog"],[row]);
    var other=service with {BaseUrl="https://policy.example/account-2"};
    var key=ShelfCache.PageKey(service,row);
    var clock=1_800_000_000L;
    var cache=new ShelfCache(rootPath){ Clock=()=>clock };
    cache.Open(1,[service]);
    using var server=new ShelfServer();
    await using var client=new WidgetRail.RemoteMediaTransport.PublicMediaClient(server,new());
    var api=new EclipseMusic{ Transport=client };
    var warm=await api.ShelfAsync(service,row,0,default);
    Check(warm.FreshSeconds is >0 and <=42,"Provider TTL ignored");
    cache.Save(key,warm.Items,warm.More,clock+warm.FreshSeconds,cache.Generation,default);
    Check(cache.Restore(key,cache.Generation)?.Items.Single().Title=="Pulse" &&
        cache.Restore(ShelfCache.PageKey(other,row),cache.Generation)==null,"Cross-account page reuse");
    server.NoStore=true;
    var banned=await api.ShelfAsync(service,row,0,default,revalidate:true);
    cache.Save(key,banned.Items,banned.More,clock+banned.FreshSeconds,cache.Generation,default);
    Check(banned.FreshSeconds==0 && cache.Bytes==0 && server.Requests==2,"No-store kept a stale copy");
    var item=warm.Items.Single();
    cache.Save(key,[item with {Direct="https://stream.example/delivery"}],false,clock+60,cache.Generation,default);
    cache.Save(key,[item with {Id="https://private.example/song"}],false,clock+60,cache.Generation,default);
    Check(cache.Bytes==0,"Persisted a delivery link or URL-shaped identifier");
    int before=cache.Generation;
    cache.Configure(1,clear:true);
    cache.Save(key,[item],false,clock+60,before,default);
    Check(cache.Bytes==0,"A cleared cache accepted a late response");
    cache.Save(key,[item],false,clock+60,cache.Generation,default);
    string folder=Path.Combine(rootPath,"shelves");
    var path=Directory.EnumerateFiles(folder,"*.page").Single();
    var encrypted=File.ReadAllBytes(path);
    encrypted[^1]^=1;
    File.WriteAllBytes(path,encrypted);
    Check(cache.Restore(key,cache.Generation)==null && cache.Bytes==0,"Unrecoverable cache entry survived verification");
    cache.Save(key,[item],false,clock+60,cache.Generation,default);
    clock+=8*86400;
    Check(cache.Restore(key,cache.Generation)==null && cache.Bytes==0,"Stale shelf retained indefinitely");
    var batch=Enumerable.Range(0,100).Select(i=>item with{Id="id"+i,Tags=item.Tags with{Title=new string('x',150)}}).ToArray();
    for(int i=0;i<80;i++)
        cache.Save(ShelfCache.PageKey(service,row with {Id="page"+i}),batch,true,clock+60,cache.Generation,default);
    Check(cache.Bytes is >0 and <=1048576 && Directory.EnumerateFiles(folder).Count()<80,"Exceeded shelf cache budget");
    cache.Configure(0);
    Check(!Directory.EnumerateFiles(folder).Any(),"Turning off browsing left data behind");
    Console.WriteLine("PASS provider TTL, no-store, scoped cache, direct-only, damage, late write, expiry and quota");
}

async Task SavedShelfJourney()
{
    if (!OperatingSystem.IsWindows()) return;
    var db=root.CreateSubdirectory("shelf-cache").FullName;
    var source = new MusicAddon(Guid.NewGuid().ToString("N"),"spotlight","Radio","https://radio.example/private-install",[],
        ["catalog"],[new("spotlight","Spotlight","track")]);
    var registry=new MusicSourceStore(db);
    registry.Save([..MusicAddon.Defaults(false),source]);
    long clock=1_800_000_000;
    var pending=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    bool fail=false, stall=false, denied=false;
    int catalogs=0,images=0,other=0;
    async Task<ReadOnlyMemory<byte>> Get(Uri uri,CancellationToken token)
    {
        if(uri.AbsolutePath=="/cover") { Interlocked.Increment(ref images); return FixtureCover(); }
        if(uri.AbsolutePath!="/private-install/catalog/spotlight") { ++other; throw new IOException(); }
        int version=Interlocked.Increment(ref catalogs);
        if(stall) await pending.Task.WaitAsync(token);
        if(denied) throw new HttpRequestException("no access",null,System.Net.HttpStatusCode.Forbidden);
        if(fail) throw new IOException();
        return Encoding.UTF8.GetBytes($$"""{"items":[{"id":"r1","title":"Pick {{version}}","artist":"Sample","artworkURL":"https://art.example/cover?private-image-token"}]}""");
    }
    async Task<MusicLibraryWidget> Launch()
    {
        var instance=WidgetTestHost.Attach(new MusicLibraryWidget(db){ Eclipse=new(){Get=Get}},new WidgetTestHostServicesBuilder().Build());
        instance.Shelves.Clock=()=>Interlocked.Read(ref clock);
        await WidgetTestHost.InitializeAsync(instance);
        await WidgetTestHost.SetLifecycleStateAsync(instance,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(instance).Root).All(n=>n.Id!="opening"));
        return instance;
    }
    var widget=await Launch();
    bool Has(string id)=>Nodes(Snapshot(widget).Root).Any(n=>n.Id==id);
    async Task CheckRow(int version)
    {
        await Wait(()=>Has("shelf.0"));
        using var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"shelves.ui");
        using var lease=await host.AcquireAsync("shelf.0",0,1);
        var item=lease.Range.Items.Single();
        Check(Nodes(item.Root).Any(n=>n.Text=="Pick "+version),"Wrong saved shelf revision");
        var handle=Nodes(item.Root).Single(n=>n.ArtworkHandle!=null).ArtworkHandle;
        var cover=await lease.ResolveArtworkAsync(item.Key,new(handle!));
        Check(cover?.Bytes.Span.SequenceEqual(FixtureCover())==true,"Expected saved shelf artwork");
    }
    try
    {
        Check(catalogs==0,"Home requested a Discover-only shelf");
        await Act(widget,"tab.Discover");
        await CheckRow(1);
        Check(catalogs==1 && images==1 && widget.Shelves.Bytes>0 && other==0,"Initial read count");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    foreach(var file in Directory.GetFiles(Path.Combine(db,"shelves")))
    {
        var bytes=Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file));
        Check(!bytes.Contains("private-image-token") && !bytes.Contains("private-install") && !bytes.Contains("Pick 1"),
            "Private shelf data in plaintext");
    }
    fail=true;
    widget=await Launch();
    try
    {
        await Act(widget,"tab.Discover");
        await CheckRow(1);
        await Act(widget,"tab.Home"); await Act(widget,"tab.Discover");
        await CheckRow(1);
        Check(catalogs==1 && images==1 && other==0,"Fresh shelf or image refetched after restart");
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
        Interlocked.Add(ref clock,22000);
        await Task.Delay(160);
        Check(catalogs==1,"Hidden discovery refresh");
        stall=true;
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>catalogs==2);
        await CheckRow(1);
        Check(Has("shelf.0.wait"),"Stale data disappeared while revalidating");
        stall=false;
        pending.SetResult();
        await Wait(()=>Has("shelf.0.problem"));
        await CheckRow(1);
        fail=false;
        await Act(widget,"shelf.more."+Library.Id(source.Key,"spotlight"));
        await Wait(()=>!Has("shelf.0.wait") && !Has("shelf.0.problem") && catalogs==3);
        await CheckRow(3);
        Check(catalogs==3 && images==1 && other==0,"Retry fetched unrelated artwork or playback");
        await Act(widget,"tab.Home");
        denied=true;
        Interlocked.Add(ref clock,22000);
        await Act(widget,"tab.Discover");
        await Wait(()=>Has("shelf.0.problem") && catalogs==4);
        Check(!Has("shelf.0") && !Directory.EnumerateFiles(Path.Combine(db,"shelves"),"*.page").Any(),
            "Access refusal retained the old provider page");
        await Act(widget,"settings");
        await Act(widget,"prefs.storage");
        await Act(widget,"cache.clear");
        Check(widget.Shelves.Bytes==0 && !Directory.EnumerateFiles(Path.Combine(db,"shelves")).Any(),
            "Clear did not remove retained browsing files");
    }
    finally { pending.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
    Check(catalogs==4 && other==0,"A hidden source started work during teardown");
    Console.WriteLine("PASS fresh restart and revisit, saved cover bytes, hidden expiry, stale refresh, outage, Retry and clear");
}

async Task ShelfOwnership()
{
    if (!OperatingSystem.IsWindows()) return;
    await VerifyShelfOwnership(false);
    await VerifyShelfOwnership(true);
}

async Task VerifyShelfOwnership(bool cache)
{
    var db = root.CreateSubdirectory("shelf-owner-"+cache).FullName;
    if (!cache) await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(
        new Library {Preferences=new(MemoryMiB:0)}),default);
    var a = new MusicAddon(Guid.NewGuid().ToString("N"),"alpha","Alpha","https://alpha.example",
        [],["catalog"],[new("top","Featured","track",1)]);
    var b = a with { Key=Guid.NewGuid().ToString("N"), Id="beta", Name="Beta", BaseUrl="https://beta.example",
        Shelves=[new("top","Featured","track",2)] };
    var registry=new MusicSourceStore(db);
    registry.Save([..MusicAddon.Defaults(false),a,b]);
    var delayed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int alpha=0,beta=0;
    bool offline=false;
    async Task<ReadOnlyMemory<byte>> Response(Uri uri,CancellationToken ct)
    {
        if(uri.AbsolutePath!="/catalog/top" || offline) throw new IOException();
        bool first=uri.Host=="alpha.example";
        if(first)
        {
            Interlocked.Increment(ref alpha);
            started.TrySetResult();
            await delayed.Task;
        }
        else Interlocked.Increment(ref beta);
        return Encoding.UTF8.GetBytes(first
            ? """{"items":[{"id":"one","title":"Removed","artist":"Alpha"}]}"""
            : """{"items":[{"id":"one","title":"Retained","artist":"Beta"}]}""");
    }
    async Task<MusicLibraryWidget> Launch()
    {
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db){Eclipse=new(){Get=Response}},new WidgetTestHostServicesBuilder().Build());
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        return widget;
    }
    var widget=await Launch();
    bool Has(string id)=>Nodes(Snapshot(widget).Root).Any(n=>n.Id==id);
    try
    {
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Wait(()=>Has("shelf.1"));
        await Act(widget,"settings");
        await Act(widget,"configure."+a.Key);
        await Act(widget,"remove."+a.Key);
        Check(Has("remove.cancel") && Has("remove.confirm") && Has("remove.name"), "Removal skipped review");
        await Act(widget,"settings.back");
        await Act(widget,"remove.confirm."+a.Key);
        Check(Has("remove") && !Has("remove.confirm"), "Cancellation retained removal authority");
        await Act(widget,"remove."+a.Key);
        await Act(widget,"remove.confirm."+b.Key);
        Check(Has("remove.confirm"), "Another source borrowed the confirmation");
        await Act(widget,"remove.confirm."+a.Key);
        await Act(widget,"settings.close");
        await Wait(()=>Has("shelf.0") && !Has("shelf.1"));
        delayed.SetResult();
        await Task.Delay(350);
        using var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test");
        using var lease=await host.AcquireAsync("shelf.0",0,1);
        Check(lease.Range.Items.Single().Key==Library.Id(b.Key,"track","one") &&
            registry.Load().All(p=>p.Key!=a.Key), "Delayed shelf from removed installation displaced the remaining shelf");
        Check(alpha==1 && beta==(cache ? 1 : 2), $"Unexpected provider reads after removal: {alpha} {beta} cache={cache}");
    }
    finally {delayed.TrySetResult(); await WidgetTestHost.DestroyAsync(widget);}
    offline=true;
    widget=await Launch();
    try
    {
        if (cache)
        {
            await Wait(()=>Has("shelf.0") && !Has("shelf.0.wait"));
            Check(!Has("shelf.1") && !Has("shelf.0.more") && alpha==1 && beta==1,
                "Restart refetched a fresh page or displayed a retired source");
            return;
        }
        await Wait(()=>Has("shelf.0.more"));
        Check(!Has("shelf.0") && !Has("shelf.1"),"Offline restart showed an obsolete shelf");
        offline=false;
        await Act(widget,"shelf.more."+Library.Id(b.Key,"top"));
        await Wait(()=>Has("shelf.0"));
        Check(alpha==1 && beta==3,"Retry contacted a removed service");
    }
    finally {await WidgetTestHost.DestroyAsync(widget);}
    Console.WriteLine("PASS late shelf, overlapping provider IDs, removal, offline restart and scoped retry");
}

async Task ShelfReturn()
{
    if (!OperatingSystem.IsWindows()) return;
    var db=root.CreateSubdirectory("shelf-return").FullName;
    var source=new MusicAddon(Guid.NewGuid().ToString("N"),"browse","Fixtures","https://catalog.example",
        [],["catalog"],[new("first","First","album"),new("empty","Empty","album"),new("artists","Performers","artist",1)]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),source]);
    var store=new LibraryStore(db);
    await store.SaveAsync(LibraryData.Snapshot(new Library {Preferences=new(MemoryMiB:0)}),default);
    var requests=new System.Collections.Concurrent.ConcurrentQueue<string>();
    var releaseAlbum=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var delayedOrder = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseOrder = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int pendingOrder = 0;
    var api=new EclipseMusic { Get=async (uri,ct)=>
    {
        requests.Enqueue(uri.PathAndQuery);
        if (uri.AbsolutePath=="/album/record") await releaseAlbum.Task.WaitAsync(ct);
        if (uri.AbsolutePath == "/catalog/first" && Interlocked.Exchange(ref pendingOrder,0) == 1)
        {
            delayedOrder.SetResult();
            await releaseOrder.Task;
            return """{"items":[{"id":"old","title":"Outdated","artist":"Other"}]}"""u8.ToArray();
        }
        var body=uri.AbsolutePath switch
        {
            "/catalog/first" => """{"items":[{"id":"first","title":"First","artist":"Band"}]}""",
            "/catalog/empty" => """{"items":[]}""",
            "/catalog/artists" => """{"items":[{"id":"band","name":"Band"},{"id":"duo","name":"Duo"}]}""",
            "/artist/duo" => """{"topTracks":[{"id":"song","artist":"Duo","title":"Studio"}],"albums":[{"id":"record","artist":"Duo","title":"Debut"}]}""",
            "/album/record" => """{"tracks":[{"id":"live","artist":"Duo","title":"Live"}]}""",
            _ => throw new InvalidOperationException("Unexpected provider request")
        };
        return Encoding.UTF8.GetBytes(body);
    }};
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db){Eclipse=api},new WidgetTestHostServicesBuilder().Build());
    bool Has(string id) => Nodes(Snapshot(widget).Root).Any(n=>n.Id==id);
    async Task<string> Open(string list,int index)
    {
        using var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test");
        using var lease=await host.AcquireAsync(list,index,1);
        var item=lease.Range.Items.Single();
        Check(lease.RouteAction(item.Key,ControllerButton.A)==WidgetOperationAdmission.Enqueued,"Shelf press rejected");
        await WidgetTestHost.WaitForActionsAsync(widget);
        return item.Key;
    }
    void Returned(string list,string key)
    {
        var request=Snapshot(widget).FocusGroupEntryRequest;
        Check(request is { RestoreViewport:true, IndexedItem.Index:1 } && request.IndexedItem.ItemKey==key &&
            request.IndexedItem.CollectionId==list && Has(list),"Back lost "+list+" item or original viewport");
    }
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Has("shelf.0"));
        var key=await Open("shelf.0",1);
        await Wait(()=>Has("music.list.Collection"));
        var before=requests.Count;
        await Act(widget,"music.back");
        Returned("shelf.0",key);
        Check(requests.Count==before,"Back refetched Home");
        await Act(widget,"tab.Discover");
        await Wait(()=>Has("shelf.0") && Has("shelves.next") && !Has("shelf.1.wait"));
        Check(!Has("shelf.1"),"Empty shelf visible");
        await Act(widget,"shelves.next");
        await Wait(()=>Has("shelf.0"));
        key=await Open("shelf.0",1);
        await Wait(()=>Has("music.list.Collection"));
        var albumKey=await Open("music.list.Collection",1);
        await Wait(()=>Has("loading.matches"));
        Check(!Has("empty") && !Has("retry.collection"),"Loading album showed an empty library or retry action");
        releaseAlbum.SetResult();
        await Wait(()=>Has("music.list.ProviderAlbum"));
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="section.name" && n.Text=="Debut"),"Album lost title");
        before=requests.Count;
        await Act(widget,"music.back");
        Returned("music.list.Collection",albumKey);
        await Act(widget,"music.back");
        Returned("shelf.0",key);
        Check(Has("shelves.back") && requests.Count==before,"Returned to first shelf group or refetched details");

        ViewNode Node(string id) => Nodes(Snapshot(widget).Root).Single(n => n.Id == id);
        var artists = Library.Id(source.Key, "artists");
        var first = Library.Id(source.Key, "first");
        var query = Node("shelf.0").IndexedCollection!.QueryGeneration;
        await Act(widget,"shelf.home." + artists);
        Check(Has("shelf.0") && Node("shelf.0.toggle").IsCommandMenu == true &&
            Node("shelf.0.toggle").SelectOptions.Single(o=>o.ActionId=="shelf.home."+artists).Label == "Show on Home" &&
            Node("shelf.0.name").Text!.StartsWith("Performers") &&
            Node("shelf.0").IndexedCollection!.QueryGeneration == query && requests.Count == before,
            "Toggling Home changed the Discover page or discarded its live query");
        await Act(widget,"shelf.home." + artists);
        Check(Node("shelf.0.toggle").SelectOptions.Single(o=>o.ActionId=="shelf.home."+artists).Label == "Hide on Home" && requests.Count == before, "Home toggle refetched Discover");
        await Act(widget,"shelves.back");
        await Wait(()=>Has("shelf.0") && !Has("shelf.1.wait"));
        await Act(widget,"shelf.home." + first);
        await Act(widget,"tab.Home");
        await Wait(()=>Has("shelf.0") && Has("shelf.1"));
        before = requests.Count;
        using var priorHost = WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test");
        using var oldRow = await priorHost.AcquireAsync("shelf.0",0,1);
        await Act(widget,"shelf.first." + first);
        Check(Has("shelf.0") && Has("shelf.1") && Node("shelf.0.name").Text!.StartsWith("First") &&
            Node("shelf.1.name").Text!.StartsWith("Performers") && requests.Count == before,
            "Reordering Home dropped the visible rows or requested the same shelves again");
        using var newHost = WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test");
        using var newRow = await newHost.AcquireAsync("shelf.0",0,1);
        Check(newRow.Range.Items.Single().Key == Library.Id(source.Key,"album","first") &&
            oldRow.Range.Items.Single().Key != newRow.Range.Items.Single().Key,
            "Reordered title retained the old content");
        Check(oldRow.RouteAction(oldRow.Range.Items.Single().Key, ControllerButton.A) == null,
            "An old shelf row stayed actionable after reordering");
        var stored = new MusicSourceStore(db).Load().Single(s=>s.Key == source.Key);
        Check(stored.Shelves[0].Home == 1 && stored.Shelves[2].Home == 2, "Home order lost on disk");
        Check(Player(widget)==null,"Browsing started the player");

        // Move the ready artist shelf ahead of a pending album. The late
        // album response must never take the artist's slot or overwrite a retry.
        await Act(widget, "tab.Library");
        Interlocked.Exchange(ref pendingOrder,1);
        await Act(widget, "tab.Home");
        await delayedOrder.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Wait(() => Has("shelf.1") && Has("shelf.0.wait"));
        before = requests.Count;
        await Act(widget, "shelf.first." + artists);
        await Wait(() => Has("shelf.0") && Has("shelf.1"));
        releaseOrder.SetResult();
        await Task.Delay(300);
        using var home = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test");
        using var artistRows = await home.AcquireAsync("shelf.0",0,1);
        using var albumRows = await home.AcquireAsync("shelf.1",0,1);
        Check(requests.Count == before + 1 && artistRows.Range.Items.Single().Key == Library.Id(source.Key,"artist","band") &&
            albumRows.Range.Items.Single().Key == Library.Id(source.Key,"album","first"),
            "Reordering during a load replayed successful calls or rebound stale rows");
    }
    finally { releaseOrder.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS Home and Discover navigation, nested return, reordering, stale gestures and delayed results without response caching");
}

async Task OfflineReplay()
{
    var profile=root.CreateSubdirectory("saved-audio").FullName;
    const string package="widgetrail.samples.music-library";
    var db=Directory.CreateDirectory(Path.Combine(profile,"applications",package)).FullName;
    var service=new MusicAddon(Guid.NewGuid().ToString("N"),"demo","Demo",
        "https://provider.example",[],["stream","search"],[]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),service]);
    var state = new Library{Preferences=new(ArtworkMiB:0,Disabled:["musicbrainz"])};
    var track = new Recording(Guid.NewGuid().ToString("N"),new Tags("Song","Artist","Edition",DurationMs:90000),[]);
    state.Add(track);
    await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(state),default);
    int searches=0,streams=0,downloads=0;
    var bytes=File.ReadAllBytes(Wave(db,"fixture"));
    Check(OfflineAudio.LimitBytes(4096)==1L<<32 && OfflineAudio.LimitBytes(10240)==10L<<30 &&
        OfflineAudio.LimitBytes(20480)==20L<<30 && !new LibraryPreferences(OfflineMiB:20481).Valid,
        "Large storage presets must stay bounded and use 64-bit arithmetic");
    for (int attempt=0;attempt<3;attempt++)
    {
        var client=new EclipseMusic { Get=(uri,ct)=>
        {
            if (attempt>0) { ++searches; throw new IOException("Offline playback contacted the network"); }
            if (uri.AbsolutePath=="/search")
            {
                ++searches;
                return Task.FromResult<ReadOnlyMemory<byte>>(
                    """{"tracks":[{"id":"demo:opaque/identifier","title":"Song","artist":"Artist","album":"Edition","durationMs":90000}]}"""u8.ToArray());
            }
            ++streams;
            return Task.FromResult<ReadOnlyMemory<byte>>("""{"url":"https://audio.example/test?key=not-for-storage"}"""u8.ToArray());
        }};
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db){ Eclipse=client,
            PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")))
        },new WidgetTestHostServicesBuilder().Build());
        widget.Audio.Download=async (_,output,progress,ct)=>{
            ++downloads;
            await release.Task.WaitAsync(ct);
            await output.WriteAsync(bytes,ct);
            progress(bytes.Length,bytes.Length);
        };
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
            if (attempt==0)
            {
                await Act(widget,"settings");
                await Act(widget,"prefs.storage");
                await Act(widget,"audio.256");
                await Act(widget,"audio.10240");
                Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="audio.size" && n.Text!.Contains("10 GiB")) &&
                    searches==0 && downloads==0 && streams==0 && widget.Audio.Bytes==0, "Choosing a limit started provider work");
                await Act(widget,"settings.close");
                await Act(widget,"tab.Library");
                var section = Nodes(Snapshot(widget).Root).Single(n=>n.Id=="section").Transition;
                foreach (var name in new[]{"Albums","Artists","Playlists","History","Favorites","Songs"})
                {
                    await Act(widget,"filter."+name);
                    var nodes=Nodes(Snapshot(widget).Root).ToArray();
                    Check(nodes.Single(n=>n.Id=="section").Transition==section &&
                        nodes.Where(n=>n.Id.StartsWith("filter.")).All(n=>n.Transition==null) &&
                        nodes.Single(n=>n.Id=="filter."+name).IsSelected==true, "Filter moved the Library pane");
                    if (name=="Favorites") Check(nodes.Any(n=>n.Id=="favorites.browse" && n.ActionId=="filter.Songs") &&
                        nodes.Any(n=>n.Id=="empty" && n.Text!.Contains("star")), "Missing star instructions or song shortcut");
                }
                await Row(widget,0);
            }
            else
            {
                Check((await new LibraryStore(db).ReadAsync(null,default)).Preferences.OfflineMiB ==
                    (attempt==1 ? 10240 : 20480), "Large offline limit lost on restart");
                Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="current.source.name" && n.Text=="Saved offline"),
                    "Restart hid the available offline copy until playback");
                await Act(widget,"play.current");
            }
            await Wait(()=>Player(widget)!=null);
            var src=Player(widget)!.Source;
            if (attempt==0)
            {
                Check(src.Kind==MediaPlayerSourceKind.StreamReference && downloads==0,"Cold play waited for the file");
                await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
                await Wait(()=>downloads==1);
                Check(widget.Audio.Bytes==0 && Player(widget)!.Source==src,"Pending save disturbed playback");
                release.SetResult();
                await Wait(()=>widget.Audio.Bytes==bytes.Length);
                Check(Player(widget)!.Source==src,"Completion replaced the playing decoder");
            }
            else Check(src.Kind==MediaPlayerSourceKind.LocalFile && File.ReadAllBytes(src.Location!).SequenceEqual(bytes),
                "Offline restart did not use complete audio");
            var current = Player(widget)!;
            var visual = Snapshot(widget);
            Check(visual.PinnedLayouts.Count==4, "Offline replay lost a player surface");
            foreach (var surface in visual.PinnedLayouts.Select(p=>p.Root!).Prepend(visual.Root))
            {
                var nodes = Nodes(surface).ToArray();
                var bands = nodes.Where(n=>n.Drawing?.SliderTrack != null).ToArray();
                var owner = nodes.Single(n=>n.MediaPlayer!=null);
                Check(owner.MediaPlayer == current && bands.Length==2 &&
                    bands.All(n=>n.StyleClasses.Contains("stream-ribbon") &&
                        n.PlaybackBinding is { Role: NativeMediaRole.AudioEnvelope } binding &&
                        binding.PlayerId==owner.Id && nodes.Count(s=>s.Id==n.Drawing!.SliderTrack!.SliderId)==1),
                    "Fallback bands must follow this surface's own player and its sole timeline");
            }
            var technical = new NativeAudioDetails("PCM",8000,1,16,128000,attempt==0 ? bytes.Length : 0);
            var playback = new NativePlaybackEvent("music.main",current.Revision,NativePlaybackState.Paused,120,1000)
                { Audio = technical };
            Check(current.Options.ReportAudioDetails && playback.IsWellFormed() &&
                !(playback with { Audio=technical with { Codec="https://secret" } }).IsWellFormed() &&
                !(playback with { Audio=technical with { Channels=999 } }).IsWellFormed() &&
                !(new MediaPlayerOptions { ReportAudioDetails=true }).IsWellFormed(),"Invalid audio observation accepted");
            await widget.OnNativePlaybackAsync(playback);
            await widget.OnNativePlaybackAsync(playback with { Revision=current.Revision+1, Audio=technical with { SampleRate=96000 } });
            await Act(widget,"current.info");
            var info = Nodes(Snapshot(widget).Root).ToArray();
            string? Fact(string id) => info.Single(n=>n.Id=="details."+id).Text;
            Check(Fact("playback")==(attempt==0 ? "Streaming" : "Offline copy") &&
                Fact("channels")=="Mono" && Fact("rate")=="8 kHz" && Fact("duration")=="0:01" &&
                Fact("bits")=="16 bit" && Fact("size")!.EndsWith("KiB") && Fact("bitrate")=="128 kbps" &&
                info.All(n=>n.Id is not ("play.detail" or "resume.detail" or "details.filename")) &&
                info.All(n=>n.Text?.Contains("not-for-storage")!=true && n.Text?.Contains("audio-cache")!=true),
                "Info replaced measured values, leaked a private identifier or offered duplicate playback");
            await Act(widget,"resume.detail");
            Check(Player(widget)?.Revision==current.Revision,"Stale Resume restarted playback");
            await Act(widget,"music.back");
            Check(widget.Audio.Bytes==bytes.Length && searches==1 && downloads==1 && streams==1,"Offline song missed or downloaded twice");
            if (attempt==0) await Act(widget,"stop");
            if (attempt==1)
            {
                await Act(widget,"settings");
                await Act(widget,"prefs.storage");
                var epoch = widget.Audio.Generation;
                await Act(widget,"audio.20480");
                Check(widget.Audio.Generation==epoch && widget.Audio.Bytes==bytes.Length,
                    "Raising a limit invalidated playback or a pending copy");
                await Act(widget,"audio.0");
                Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="audio.warning") && widget.Audio.Bytes==bytes.Length,
                    "Lowering the quota discarded music without confirming");
                await Act(widget,"audio.keep");
                await Act(widget,"audio.reduce.0");
                Check(widget.Audio.Bytes==bytes.Length && widget.Audio.Generation==epoch, "Stale confirmation evicted music");
                await Act(widget,"settings.close");
                await Act(widget,"stop");
            }
            if (attempt==2)
            {
                await Act(widget,"settings");
                await Act(widget,"prefs.storage");
                Directory.CreateDirectory(WidgetRail.Shared.AudioPeakFiles.Folder(profile));
                var peakPath = WidgetRail.Shared.AudioPeakFiles.Location(profile,package,src.Location!);
                File.WriteAllBytes(peakPath,new byte[205]);
                await Act(widget,"audio.clear");
                await Act(widget,"audio.keep");
                Check(widget.Audio.Bytes==bytes.Length && File.Exists(peakPath),"Cancel deleted audio or derived peaks");
                if (OperatingSystem.IsWindows())
                {
                    using var decoder = File.Open(src.Location!, FileMode.Open, FileAccess.Read, FileShare.Read);
                    await Act(widget,"audio.clear");
                    await Act(widget,"audio.confirm");
                    Check(widget.Audio.Bytes==bytes.Length && File.Exists(src.Location) &&
                        Nodes(Snapshot(widget).Root).Any(n => n.Id=="audio.pending" && n.Text?.Contains("try again")==true),
                        "A locked offline song was reported as cleared");
                    Check(!File.Exists(peakPath),"A locked song kept its waveform after Clear");
                    await Act(widget,"settings.close");
                    Check(Player(widget)?.Revision==current.Revision && searches==1 && streams==1 && downloads==1,
                        "Clearing interrupted the active decoder or requested another copy");
                    await Act(widget,"stop");
                    await Act(widget,"settings");
                    await Act(widget,"prefs.storage");
                }
                await Act(widget,"audio.clear");
                await Act(widget,"audio.confirm");
                Check(widget.Audio.Bytes==0 && !File.Exists(src.Location) && !File.Exists(peakPath),"Clear retained songs or waveform");
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    var json=File.ReadAllText(Path.Combine(db,"library.json"));
    Check(!json.Contains("not-for-storage") && !json.Contains("opaque/identifier"),"Delivery URL or opaque item persisted");
    var audio = new OfflineAudio(db);
    var url=new Uri("https://example.org/music");
    var key=OfflineAudio.Key(OfflineAudio.Scope(service,null),"a","1");
    audio.Open(256);
    audio.Download=async (_,output,_,ct)=>await output.WriteAsync(bytes,ct);
    Task<MediaPlayerSource?> Store() => audio.StoreAsync(key,url,audio.Generation,(_,_)=>{},default);
    Check(!OfflineAudio.HasSaveSpace(256L*1048576+OfflineAudio.MaximumFile-1) &&
        OfflineAudio.HasSaveSpace(256L*1048576+OfflineAudio.MaximumFile), "Low-space reserve is incorrect");
    audio.Download=(_,output,_,_) =>
    {
        output.Write("fLaC"u8);
        output.SetLength(OfflineAudio.MaximumFile+1);
        return Task.CompletedTask;
    };
    Check(await Store()==null && audio.Bytes==0 && !audio.Contains(key) &&
        !Directory.EnumerateFiles(Path.Combine(db,"audio-cache"),"*.part").Any(),
        "Oversized FLAC was published or left a partial download");
    audio.Download=async (_,output,_,ct)=>await output.WriteAsync(bytes,ct);
    var first=await Store() ?? throw new InvalidDataException();
    await File.WriteAllBytesAsync(first.Location!,new byte[bytes.Length]);
    Check(await audio.ReadAsync(key,default)==null && audio.Bytes==0,"Corrupt audio replay");
    var second=await Store();
    audio.Configure(256,removeScope:OfflineAudio.Scope(service,null));
    Check(second!=null && !audio.Contains(key) && !File.Exists(second.Location),"Account removal retained audio");
    audio.Download=async (_,output,_,ct)=>{await output.WriteAsync(bytes,ct);audio.Configure(0);};
    Check(await Store()==null && audio.Bytes==0,"Late completion after clearing storage");
    audio.Configure(256);
    audio.Download=async (_,output,_,ct)=>{await output.WriteAsync(bytes,ct);throw new OperationCanceledException();};
    try { await Store(); throw new Exception("Cancellation was ignored"); }
    catch(OperationCanceledException) { }
    Check(!Directory.EnumerateFiles(Path.Combine(db,"audio-cache")).Any(),"Partial download leaked");
    var folder=Path.Combine(db,"audio-cache");
    var abandoned=Path.Combine(folder,Guid.NewGuid().ToString("N")+".part");
    await File.WriteAllBytesAsync(abandoned,[1,2,3]);
    var restarted=new OfflineAudio(db);
    restarted.Open(1);
    Check(!File.Exists(abandoned),"Interrupted transfer survived reopening");
    restarted.Download=async (_,output,_,ct)=>{
        await output.WriteAsync(bytes,ct);
        output.SetLength(600000);
    };
    var other=OfflineAudio.Key(OfflineAudio.Scope(service,null),"b","1");
    var old=await restarted.StoreAsync(key,url,restarted.Generation,(_,_)=>{},default);
    var recent=await restarted.StoreAsync(other,url,restarted.Generation,(_,_)=>{},default);
    Check(old!=null && recent!=null && restarted.Bytes==600000 && !File.Exists(old.Location) &&
        restarted.Contains(other) && File.Exists(recent.Location),"Quota did not retire the older track");
    if (OperatingSystem.IsWindows())
    {
        using (var decoder = File.Open(recent!.Location!, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Check(await restarted.StoreAsync(key,url,restarted.Generation,(_,_)=>{},default)==null &&
                restarted.Bytes==600000 && !restarted.Contains(key), "Locked eviction exceeded quota");
            restarted.Configure(1,clear:true);
            Check(!restarted.Contains(other) && restarted.Bytes==600000, "A pending deletion was playable or unaccounted");
            using var locked = new OfflineAudio(db);
            locked.Open(1);
            Check(!locked.Contains(other) && locked.Bytes==600000, "Locked song reappeared after restart");
            locked.Download=restarted.Download;
            Check(await locked.StoreAsync(key,url,locked.Generation,(_,_)=>{},default)==null && locked.Bytes==600000,
                "Pending deletion incorrectly freed quota");
        }
        using var recovered = new OfflineAudio(db);
        recovered.Open(1);
        Check(!recovered.Contains(other) && recovered.Bytes==0 && !File.Exists(recent.Location),
            "Restart did not finish removing a released offline file");
    }
    restarted.Configure(0);
    Check(restarted.Bytes==0 && !Directory.EnumerateFiles(folder).Any(),"Turning storage off retained offline audio");
    if (OperatingSystem.IsWindows())
    {
        restarted.Configure(1);
        var selected = await restarted.StoreAsync(key,url,restarted.Generation,(_,_)=>{},default);
        using (var reader = File.Open(selected!.Location!,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            restarted.Configure(1,removeScope:OfflineAudio.Scope(service,null));
            Check(!restarted.Contains(key) && restarted.CleanupPending,"Removed provider retained a playable locked item");
        }
        restarted.Dispose();
        Check(!Directory.EnumerateFiles(folder).Any(),"Closing after provider removal left pending audio behind");
    }
    Console.WriteLine("PASS offline replay, one resolution and transfer, restart, clear, corruption, revoke, late write, cancellation, quota and interrupted transfer");
}

async Task VerifiedCodeReplay()
{
    if (!OperatingSystem.IsWindows()) return;
    var source = new MusicAddon(Guid.NewGuid().ToString("N"), "demo", "Fixture", "https://fixture.example",
        [], ["search", "stream"], []);
    foreach (var refreshFirst in new[] { true, false })
    {
        var db = root.CreateSubdirectory("verified-code-" + refreshFirst).FullName;
        new MusicSourceStore(db).Save([..MusicAddon.Defaults(false), source]);
        var library = new Library { Preferences = new(MemoryMiB:0, ArtworkMiB:0, Disabled:["musicbrainz"]) };
        var song = new Recording(Guid.NewGuid().ToString("N"),
            new Tags("Song","Singer","Studio", Isrc:"USAAA2000001", DurationMs:180000), []);
        library.Add(song);
        library.QueueSong(song.Id,true);
        await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(library), default);
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        bool unavailable = false;
        Task<ReadOnlyMemory<byte>> Get(Uri uri, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            requests.Enqueue(uri.AbsolutePath);
            if (unavailable && uri.AbsolutePath == "/stream/confirmed") throw new IOException();
            string json = uri.AbsolutePath switch
            {
                "/search" => """
                    {"tracks":[
                      {"id":"plain","artist":"Singer","title":"Song","album":"Studio","duration":180},
                      {"id":"live","artist":"Singer","title":"Song (Live)","album":"Studio","duration":180,"isrc":"USAAA2000001"},
                      {"id":"confirmed","artist":"Singer","title":"Song","album":"Studio","duration":180,"isrc":"USAAA2000001"}]}
                    """,
                "/stream/confirmed" => """{"url":"https://audio.example/verified.flac"}""",
                _ => throw new InvalidOperationException("Unexpected provider call")
            };
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(json));
        }
        for (int pass=0;pass<(refreshFirst ? 2 : 3);pass++)
        {
            var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db)
            {
                Eclipse = new() { Get=Get },
                PrepareStream = (_,_) => ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference, Guid.NewGuid().ToString("N")))
            }, new WidgetTestHostServicesBuilder().Build());
            bool Has(string id) => Nodes(Snapshot(widget).Root).Any(n => n.Id == id);
            try
            {
                await WidgetTestHost.InitializeAsync(widget);
                await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
                await Wait(() => !Has("opening"));
                if (refreshFirst && pass == 0)
                {
                    await Act(widget,"settings");
                    await Act(widget,"prefs.details");
                    await Act(widget,"enrich.all");
                    await Wait(()=>Has("enrich.report"));
                    Check(requests.SequenceEqual(["/search"]), "Metadata refresh requested playback");
                }
                else if (pass == 2)
                {
                    unavailable = true;
                    await Act(widget,"play.current");
                    await Wait(() => Has("feedback") && Has("continue") && !Has("opening.song"));
                    await Act(widget,"current.sources");
                    await Act(widget,"matches");
                    await Wait(() => Rows(widget)==3 && !Has("loading.matches"));
                    async Task CheckRows(bool failed)
                    {
                        using var index = WidgetTestHost.CreateIndexedCollectionHost(widget,"verify.sources");
                        using var lease = await index.AcquireAsync("music.list.Sources",0,3);
                        var texts = lease.Range.Items.Select(item => string.Join(" ", Nodes(item.Root).Select(n => n.Text))).ToArray();
                        Check(texts.Length == 3 && !texts.Take(2).Any(t => t.Contains("Code match") || t.Contains("Playback failed")) &&
                            texts[2].Contains("Code match") && texts[2].Contains("Playback failed")==failed,
                            "Source rows lost recording evidence or leaked delivery status to another cut");
                    }
                    await CheckRows(true);
                    unavailable = false;
                    await Act(widget,"play.current");
                    await Wait(() => Player(widget)!=null && !Has("feedback"));
                    await CheckRows(false);
                }
                else
                {
                    await Act(widget,"play.current");
                    await Wait(() => Player(widget)!=null || Has("continue") && !Has("opening.song"));
                    Check(Player(widget)!=null,"Verified recording was not playable");
                }
            }
            finally { await WidgetTestHost.DestroyAsync(widget); }
            var saved = (await new LibraryStore(db).ReadAsync(null,default)).Songs[song.Id];
            Check((refreshFirst && pass == 0 ? saved.Details?.Match : saved.Link) is { Item:"confirmed", Manual:false } &&
                saved.Tags.Isrc == song.Tags.Isrc, "Saved the unverified match");
        }
        string[] expected = refreshFirst ? ["/search","/stream/confirmed"] :
            ["/search","/stream/confirmed","/stream/confirmed","/stream/confirmed","/search","/stream/confirmed"];
        Check(requests.SequenceEqual(expected), "Wrong delivery or repeated lookup " + string.Join(",",requests));
    }
    Console.WriteLine("PASS verified code outranks metadata twin, survives refresh and replay with no repeat lookup");
}

async Task MatchReview()
{
    var source = new MusicAddon(Guid.NewGuid().ToString("N"),"demo","Demo",
        "https://provider.example",[],["search","stream"],[]);
    var wanted = new Tags("Example","Artist","The Nth Degree", DurationMs:255000);
    var variant = wanted with { Album="The Nth º",Tagged=true };
    Check(Library.CompareRecording(wanted,variant)==Library.RecordingMatch.Metadata &&
        Library.CompareRecording(wanted,variant with {Album="The Nth °"})==Library.RecordingMatch.Metadata &&
        Library.CompareRecording(wanted,variant with {Album="The Nth º (live)"})==Library.RecordingMatch.Album &&
        Library.CompareRecording(wanted,variant with {Title="Example (piano)"})==Library.RecordingMatch.Title &&
        Library.CompareRecording(wanted,variant with {DurationMs=104000})==Library.RecordingMatch.Duration &&
        Library.CompareRecording(wanted,variant with {DurationMs=0})==Library.RecordingMatch.Sparse &&
        Library.CompareRecording(wanted with {Album="1 Degree"},variant with {Album="1º"})==Library.RecordingMatch.Album,
        "Album typography changed title, duration, ordinal or version safeguards");
    var contraction=new Recording("contraction",new Tags("Don′t Stop","Singer","Don’t Stop",DurationMs:196000),[]);
    var single=new AddonTrack(source,"single",contraction.Tags with {Title="Don’t Stop",Tagged=true},null,null);
    var album=single with {Id="album",Tags=single.Tags with {Album="Album",DurationMs=194000}};
    Check(RecordingConfidence.Best(contraction,[album,single])==single &&
        RecordingConfidence.Score(contraction,single)==100 && RecordingConfidence.Score(contraction,album)==0 &&
        RecordingConfidence.Score(contraction,single with {Tags=single.Tags with { Title="Don't Stop (Live)" }})==0 &&
        Library.Normal("LʼAmour") == Library.Normal("L'Amour") && Library.Normal("5′") != Library.Normal("5'"),
        "Apostrophe normalization changed release or numeric identity");
    var coded = new Recording("code",wanted with { Isrc="USABC2300001" },[]);
    var byText = new AddonTrack(source,"by-text",variant,null,null);
    var byId = byText with { Id="by-id",Tags=variant with { Isrc=coded.Tags.Isrc } };
    var rankedCode = RecordingConfidence.ForPlayback(coded,[byText,byId]);
    var durableCode = RecordingConfidence.Best(coded,[byText,byId]);
    Check(rankedCode == byId && durableCode == byId &&
        RecordingConfidence.ForPlayback(coded,[byId,byText]) == byId &&
        RecordingConfidence.Best(coded,[byId,byText]) == byId,
        $"Equal score must prefer the verified code in either order. Playback {rankedCode?.Id}, metadata {durableCode?.Id ?? "none"}");
    var otherId = byId with { Id="another-code", Tags=byId.Tags with { Isrc="USABC2300002" } };
    var differentCut = byId with { Tags=byId.Tags with { Title="Example (Live)" } };
    Check(RecordingConfidence.ForPlayback(coded,[otherId,differentCut,byText]) == byText &&
        RecordingConfidence.Best(coded,[otherId,differentCut,byText]) == byText &&
        RecordingConfidence.Best(coded,[byId,byId with { Id="alternate",Explicit=true }]) == null &&
        RecordingConfidence.ForPlayback(coded with { Link=TrackLink.From(byText,true) },[byId,byText])==byText,
        "An identifier bypassed edition, ambiguity, or manual-selection checks");
    var uncoded = coded with { Tags=wanted };
    Check(RecordingConfidence.ForPlayback(uncoded,[byText,byId]) == byText &&
        RecordingConfidence.Best(uncoded,[byText,byId]) == null,
        "A code on just one side should not settle an ambiguous match");
    var credited=new Recording("credited",wanted with { Title="Example (feat. Guest Singer)", Album="Single" },[]);
    var duet=new AddonTrack(source,"duet",credited.Tags with {
        Title="Example [feat. Guest Singer]",Artist="Artist, Guest Singer",Tagged=true,DurationMs=254000 },null,null);
    Check(RecordingConfidence.Score(credited,duet)==98 &&
        RecordingConfidence.Best(credited,[duet,duet with {Id="alternate",Tags=duet.Tags with {Album="Compilation"}}])==duet &&
        RecordingConfidence.Best(credited,[duet with { Tags=duet.Tags with {Title="Example"} }])!=null &&
        RecordingConfidence.Best(credited,[duet with { Tags=duet.Tags with {Artist="Artist, Someone Else"} }])==null &&
        RecordingConfidence.Best(credited,[duet with { Tags=duet.Tags with {Title="Example (Remix) [feat. Guest Singer]"} }])==null &&
        RecordingConfidence.Best(credited,[duet with { Tags=duet.Tags with {Title="Example [feat. Someone Else]"} }])==null &&
        RecordingConfidence.Best(credited,[duet with { Tags=duet.Tags with {DurationMs=290000} }])==null,
        "Repeated guest credit was lost or a conflicting edition was accepted");
    var example=new Recording("one",wanted with {Title="The Conversation",Album="The Conversation"},[]);
    var typo=new AddonTrack(source,"typo",example.Tags with {Title="The Conversaton",Tagged=true},null,null);
    var second=typo with { Id="other",Tags=typo.Tags with {Title="The Conversatien"} };
    Check(RecordingConfidence.Score(example,typo)==96 && RecordingConfidence.Best(example,[typo])==typo &&
        RecordingConfidence.Best(example,[typo,second])==null &&
        RecordingConfidence.Best(example,[typo with { Tags=typo.Tags with {DurationMs=254000} }])==null &&
        RecordingConfidence.Best(example,[typo with { Tags=typo.Tags with {Title="The Conversation (Remix)"} }])==null &&
        RecordingConfidence.Best(example with {Explicit=true},[typo with {Explicit=false}])==null,
        "Confidence cutoff, tie or edition protection");
    var manual = example with { Link = TrackLink.From(typo,true) };
    var otherCut = typo with { Tags=typo.Tags with { Title="The Conversation (live)" } };
    Check(RecordingConfidence.Best(manual,[typo])==typo && RecordingConfidence.Best(manual,[second])==null &&
        RecordingConfidence.Best(manual,[otherCut])==null && RecordingConfidence.ForPlayback(manual,[second,otherCut])==otherCut &&
        RecordingConfidence.ForPlayback(manual with { Explicit=false },[otherCut with { Explicit=true }])==null,
        "Manual source must constrain playback without bypassing recording metadata checks");
    var close=typo with {Id="low",Tags=typo.Tags with {DurationMs=254000}};
    var reissue=typo with {Id="reissue",Tags=example.Tags with {Album="Bonus edition",Tagged=true}};
    var sparse=reissue with {Id="unknown",Tags=reissue.Tags with {Album="",DurationMs=0}};
    Check(RecordingConfidence.ForPlayback(example,[close])==close &&
        RecordingConfidence.ForPlayback(example,[close,typo])==typo &&
        RecordingConfidence.ForPlayback(example,[typo,second])==typo &&
        RecordingConfidence.ForPlayback(example,[second,typo])==second &&
        RecordingConfidence.ForPlayback(example,[sparse,reissue])==reissue &&
        RecordingConfidence.Best(example,[sparse,reissue])==null &&
        RecordingConfidence.ForPlayback(example,[sparse with {Tags=sparse.Tags with {Artist="Other"}}])==null &&
        RecordingConfidence.ForPlayback(example,[sparse with {Tags=sparse.Tags with {Title="The Conversation (Live)"}}])==null &&
        RecordingConfidence.ForPlayback(example with {Tags=example.Tags with {Isrc="USABC2300001"}},
            [reissue with {Tags=reissue.Tags with {Isrc="USABC2300002"}}])==null &&
        RecordingConfidence.ForPlayback(example with {Link=TrackLink.From(second,true)},[typo,second])==second,
        "Playback ranking, tie order or incompatible recording guard");
    foreach (var edition in new[] { "(Live)", "[Instrumental]", "- Extended Mix", "(2025 Remaster)",
        "(Remastered 2025)", "(Cover)", "(Explicit)", "(Clean)", "– Acoustic", "(Radio Edit)" })
    {
        var cut = reissue with { Tags = reissue.Tags with { Album = example.Tags.Album + " " + edition } };
        Check(RecordingConfidence.ForPlayback(example,[cut]) == null &&
            RecordingConfidence.ForPlayback(example with { Tags=cut.Tags },[reissue with { Tags=example.Tags with { Tagged=true } }]) == null,
            "Delivery silently changed the album-only recording version " + edition);
        Check(RecordingConfidence.ForPlayback(example with { Link=TrackLink.From(cut,true) },[cut]) == cut,
            "Explicit version selection must still win");
    }
    var remaster = example with { Tags=example.Tags with { Album=example.Tags.Album+" (2025 Remaster)" } };
    var sameRemaster = reissue with { Tags=reissue.Tags with { Album=example.Tags.Album+" - Remastered 2025" } };
    var oldRemaster = sameRemaster with { Tags=sameRemaster.Tags with { Album=example.Tags.Album+" - Remastered 2010" } };
    Check(RecordingConfidence.ForPlayback(remaster,[oldRemaster,sameRemaster])==sameRemaster &&
        RecordingConfidence.ForPlayback(remaster,[oldRemaster])==null,
        "Same remaster with alternate spelling lost or conflicting year won");
    foreach (var release in new[] { "Bonus edition", "Live and Learn", "Cover Story", "The Conversation (Deluxe)", "The Conversation (Disc 2)" })
    {
        var alternate = reissue with { Tags=reissue.Tags with { Album=release } };
        Check(RecordingConfidence.ForPlayback(example,[alternate]) == alternate,
            "Ordinary reissue or unrelated album title rejected " + release);
    }
    var imported = new Recording("english",new Tags("Missing You","G-Dragon, Kim Yuna","One of a Kind",DurationMs:208000),[]);
    var localized = new AddonTrack(source,"translated",new Tags("Missing You (Feat. Kim Yuna)","G-DRAGON, 김윤아",
        "One of a Kind",DurationMs:207000,Tagged:true,Isrc:"KRABC2300001"),null,null,Explicit:false);
    var repeated = localized with { Id="repeat", Tags=localized.Tags with {Artist=imported.Tags.Artist} };
    var directHit = localized with { Id="exact", Tags=imported.Tags with { Tagged=true } };
    Check(RecordingConfidence.ForPlayback(imported,[localized])==localized &&
        RecordingConfidence.ForPlayback(imported,[localized,repeated])==repeated &&
        RecordingConfidence.ForPlayback(imported,[localized,repeated,directHit])==directHit &&
        RecordingConfidence.Best(imported,[localized])==null,
        "Playback lost a featured artist repeated in another script or changed metadata acceptance");
    foreach (var conflict in new[] {
        localized.Tags with { Title="Missing You (Feat. Another Singer)" },
        localized.Tags with { Artist="G-Dragon, Another Singer" },
        localized.Tags with { Artist="Other, 김윤아" },
        localized.Tags with { Title="Missing You (Remix) (Feat. Kim Yuna)" },
        localized.Tags with { Title="Missing You (Feat. Kim Yuna) (Live)" },
        localized.Tags with { Title="Missing You" },
        localized.Tags with { Album="Different edition" },
        localized.Tags with { DurationMs=215000 }
    })
        Check(RecordingConfidence.ForPlayback(imported,[localized with { Tags=conflict }])==null,
            "Incompatible featured recording selected: "+conflict);
    var requests = new List<string>();
    var nebula = new EclipseMusic { Get=(uri,_) =>
    {
        requests.Add(uri.AbsolutePath);
        return Task.FromResult<ReadOnlyMemory<byte>>(uri.AbsolutePath=="/resolve-isrc"
            ? """{"trackId":"translated"}"""u8.ToArray()
            : """{"tracks":[{"id":"translated","title":"Missing You (Feat. Kim Yuna)","artist":"G-DRAGON, 김윤아","album":"One of a Kind","duration":207,"isrc":"KRABC2300001","explicit":false}]}"""u8.ToArray());
    }};
    var supportsCode=source with { Resources=["search","stream","isrc"] };
    Check((await nebula.MatchAsync(supportsCode,imported,default))?.Id=="translated" && requests.SequenceEqual(["/search"]),
        "An import without a code should use the visible search result");
    requests.Clear();
    Check((await nebula.MatchAsync(supportsCode,imported with {Tags=imported.Tags with {Isrc=localized.Tags.Isrc}},default))?.Id=="translated" &&
        requests.SequenceEqual(["/resolve-isrc"]), "An ISRC hit should avoid the name search");
    var ranked=new EclipseMusic { Get=(_,_)=>Task.FromResult<ReadOnlyMemory<byte>>(
        """{"tracks":[{"id":"low","artist":"Artist","title":"The Conversation","album":"Other"},{"id":"winner","artist":"Artist","title":"The Conversaton","album":"The Conversation","durationMs":254000},{"id":"tie","artist":"Artist","title":"The Conversaton","album":"The Conversation","durationMs":254000}]}"""u8.ToArray()) };
    Check((await ranked.MatchAsync(source,example,default))?.Id=="winner","Provider playback still required review");
    var dir=root.CreateSubdirectory("review-matches").FullName;
    new MusicSourceStore(dir).Save([..MusicAddon.Defaults(false),source]);
    var data=new Library { Preferences = new(ArtworkMiB:32,Disabled:["musicbrainz"]) };
    data.Add(new Recording(Guid.NewGuid().ToString("N"),wanted,[]));
    await new LibraryStore(dir).SaveAsync(LibraryData.Snapshot(data),default);
    int streams=0;
    var api = new EclipseMusic{ Get=(uri,ct) =>
    {
        if (uri.AbsolutePath=="/search")
            return Task.FromResult<ReadOnlyMemory<byte>>(
                """{"tracks":[{"id":"alternate","title":"Example (live)","artist":"Artist","album":"The Nth º","durationMs":255000,"isrc":"USABC2300045","artworkURL":"https://images.example/live"}]}"""u8.ToArray());
        if (uri.AbsolutePath=="/live") return Task.FromResult<ReadOnlyMemory<byte>>(FixtureCover());
        if (uri.AbsolutePath=="/stream/alternate") Interlocked.Increment(ref streams);
        throw new IOException();
    }};
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(dir){ Eclipse=api },new WidgetTestHostServicesBuilder().Build());
    ViewNode? Node(string key)=>Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==key);
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Node("opening")==null);
        await Act(widget,"tab.Library");
        await Row(widget,0);
        await Wait(()=>Node("continue")!=null);
        Check(Node("continue")?.Text=="Review matches" && streams==0,"Unmatched song offered a dead retry");
        await Act(widget,"play.current");
        await Wait(()=>Node("music.list.Sources")!=null);
        Check(Node("feedback")?.Text?.Contains("No reliable")==true && streams==0,"Lost reason or resolved before confirmation");
        await Row(widget,0);
        Check(Node("use.match")!=null && streams==0,"Skipped source confirmation");
        Check(Node("review.title")?.Text=="Selected song · Example (live)" && Node("review.name")==null &&
            Node("review.info")?.Text=="Demo · 4:15 · USABC2300045" && Node("match.art")!=null &&
            Node("review.evidence")?.Text?.Contains("version")==true,
            "Provider result mislabeled as a file, provider duplicated, or recording evidence missing");
        await Act(widget,"use.match");
        await Wait(()=>Node("continue")!=null);
        Check(streams==1 && Node("continue")?.Text=="Retry" && Node("feedback")?.Text?.Contains("matched")==true,
            "Stream failure confused with match failure");
        await Act(widget,"play.current");
        await Wait(()=>streams==2 && Node("continue")!=null);
        // Let the ordinary passive cover request settle before forcing metadata work.
        await Act(widget,"tab.Home");
        await Task.Delay(850);
        await Act(widget,"settings");
        await Act(widget,"prefs.details");
        await Act(widget,"enrich.missing");
        await Wait(()=>Node("enrich.report")!=null);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var refreshed = (await new LibraryStore(dir).ReadAsync(null,default)).Songs.Values.Single();
    Check(refreshed.Link is { Manual:true, Item:"alternate" } && refreshed.Tags.Isrc==null &&
        refreshed.Tags.Title==wanted.Title && refreshed.Details?.Match==null && refreshed.Details?.Image==null && streams==2,
        $"Manual playback of a live version must not write its ISRC or verified match into the studio recording " +
        $"(manual={refreshed.Link?.Manual}, saved code={refreshed.Tags.Isrc!=null}, saved match={refreshed.Details?.Match!=null}, streams={streams})");
    Console.WriteLine("PASS album typography, strict versions, no-match review, manual confirmation and real retry");
}

async Task OfflineOwnership()
{
    if (!OperatingSystem.IsWindows()) return;
    foreach (var scenario in new[] { "unreadable", "inaccessible", "interrupted", "locked", "missing", "disabled" })
    {
        var db = root.CreateSubdirectory("audio-" + scenario).FullName;
        var registry = new MusicSourceStore(db);
        var a = new MusicAddon(Guid.NewGuid().ToString("N"), "one", "One", "https://one.example", [], ["stream"], []);
        var b = a with { Key = Guid.NewGuid().ToString("N"), Id = "two", BaseUrl = "https://two.example" };
        var defaults = MusicAddon.Defaults(false);
        registry.Save([.. defaults, a, b]);
        var song = new Recording(Guid.NewGuid().ToString("N"),new Tags("One", "Artist", "Album"),[])
        {
            Link = new(a.Key, Library.Id(a.Key, "track", "one"), null, true)
        };
        var data = new Library { Preferences = new(OfflineMiB:256) };
        data.Add(song);
        await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(data), default);
        var music = File.ReadAllBytes(Wave(db,"test"));
        var keys = new[] { a, b, defaults.Single(p=>p.Key=="torbox"), defaults.Single(p=>p.Key=="archive") }
            .Select(p=>OfflineAudio.Key(OfflineAudio.Scope(p,"unavailable-account"),"one","1")).ToArray();
        using (var cache = new OfflineAudio(db))
        {
            cache.Open(256);
            cache.Download = async (_,output,_,ct)=>await output.WriteAsync(music,ct);
            foreach (var key in keys)
                Check(await cache.StoreAsync(key,new Uri("https://fixture.example/song"),cache.Generation,(_,_)=>{},default)!=null, "Offline seed");
        }
        if (scenario=="interrupted") registry.Save([..defaults,b]);
        if (scenario=="disabled") registry.Save([..defaults,a with { Enabled=false },b]);
        if (scenario=="locked") File.WriteAllBytes(Path.Combine(db,"sources.dat"), [1,2,3]);
        if (scenario=="missing") File.Delete(Path.Combine(db,"sources.dat"));
        if (scenario=="unreadable") File.WriteAllText(Path.Combine(db,"library.json"),"{");
        if (scenario=="inaccessible")
        {
            File.Delete(Path.Combine(db,"library.json"));
            Directory.CreateDirectory(Path.Combine(db,"library.json"));
        }
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db),new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        using var reopened = new OfflineAudio(db);
        reopened.Open(256);
        Check(keys.Skip(1).All(reopened.Contains), scenario+" deleted unrelated offline music");
        Check(reopened.Contains(keys[0])==(scenario!="interrupted"), scenario+" incorrectly handled offline music after restart");
    }
    Console.WriteLine("PASS offline audio ownership across interrupted removal, unreadable library, missing, locked and disabled sources");
}

async Task CoverOwnership()
{
    if (!OperatingSystem.IsWindows()) return;
    foreach (string scenario in new[] { "remove", "interrupted", "locked", "missing", "disabled" })
    {
        var db = root.CreateSubdirectory("covers-" + scenario).FullName;
        var a = new MusicAddon(Guid.NewGuid().ToString("N"), "one", "One", "https://one.example", [], ["search"], []);
        var b = a with { Key = Guid.NewGuid().ToString("N"), Id = "two", Name = "Two", BaseUrl = "https://two.example" };
        var registry = new MusicSourceStore(db);
        registry.Save([..MusicAddon.Defaults(false), a, b]);
        var cache = new SavedArtwork(db);
        cache.Open(32);
        var png = new WidgetEncodedArtwork(WidgetArtworkContentType.Png, FixtureCover());
        var first = await cache.PutAsync(a.Key, png, cache.Generation, default) ?? throw new InvalidDataException();
        var second = await cache.PutAsync(b.Key, png, cache.Generation, default) ?? throw new InvalidDataException();
        var store = new LibraryStore(db);
        var data = new Library { Preferences = new(ArtworkMiB:32, Disabled:["musicbrainz"]) };
        Recording Song(string title, string key, string art)
        {
            var song = new Recording(Guid.NewGuid().ToString("N"), new Tags(title, "Artist", "Edition", DurationMs:90000), []);
            return song with { Details = new(key, RecordingDetails.Revision(song), 100, art) };
        }
        var one = Song("First", a.Key, first);
        var two = Song("Second", b.Key, second);
        data.Add(one);
        data.Add(two);
        data.Playlists.Add(new(Guid.NewGuid().ToString("N"), "Playlist", [one.Id, two.Id]));
        await store.SaveAsync(LibraryData.Snapshot(data), default);
        if (scenario == "interrupted") registry.Save([..MusicAddon.Defaults(false), b]);
        if (scenario == "disabled") registry.Save([..MusicAddon.Defaults(false), a with { Enabled = false }, b]);
        if (scenario == "locked") File.WriteAllBytes(Path.Combine(db,"sources.dat"), [1,2,3]);
        if (scenario == "missing") File.Delete(Path.Combine(db,"sources.dat"));
        int requests = 0;
        var api = new EclipseMusic { Get = (_,_) => { Interlocked.Increment(ref requests); throw new IOException(); } };
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse = api }, new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await Wait(() => Nodes(Snapshot(widget).Root).All(node => node.Id != "opening"));
            if (scenario == "remove")
            {
                await Act(widget, "settings");
                await Act(widget, "configure." + a.Key);
                await Act(widget, "remove." + a.Key);
                await Act(widget, "remove.confirm." + a.Key);
                await Act(widget, "settings.close");
            }
            if (scenario is not ("locked" or "missing"))
            {
                await Act(widget, "tab.Library");
                using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test");
                var declaration = Nodes(host.CurrentSnapshot.Root).Single(n => n.IndexedCollection != null);
                using var rows = await host.AcquireAsync(declaration.Id, 0, 2);
                Check(rows.Range.Items.Count == 2 && rows.Range.Items.All(row =>
                    Nodes(row.Root).Any(n => n.ArtworkHandle == second)), scenario + " dropped the shared cover from a visible row");
            }
            await Task.Delay(650);
            Check(requests == 0, scenario + " refetched a shared cover from a retained edition");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        var saved = await store.ReadAsync(null, default);
        var reopened = new SavedArtwork(db);
        reopened.Open(32);
        bool removed = scenario is "remove" or "interrupted";
        Check(reopened.Contains(second) && saved.Songs[two.Id].Details == two.Details, scenario + " lost a retained source");
        Check(reopened.Contains(first) == !removed, scenario + " retained or purged the wrong cover");
        Check(removed ? saved.Songs[one.Id].Details is { Image:null, Provider:"unknown" } :
            saved.Songs[one.Id].Details == one.Details, scenario + " left invalid provenance or changed a retained recording");
    }
    Console.WriteLine("PASS removal, interrupted removal, locked and disabled sources preserve unrelated shared artwork without requests");
}

async Task RestrictedSearchArtwork()
{
    foreach (var disk in new[] {0,32})
    {
        var folder = root.CreateSubdirectory("restricted-search-"+disk).FullName;
        var provider = new MusicAddon(Guid.NewGuid().ToString("N"),"art","Art","https://art.example",[],["search"],[]);
        new MusicSourceStore(folder).Save([..MusicAddon.Defaults(false),provider]);
        var cloud = new Cloud();
        var data = new Library { Account=cloud.AccountId, Preferences=new(ArtworkMiB:disk,MemoryMiB:0,Disabled:["musicbrainz"],PrepareNext:false) };
        var local = (await LocalMusic.ScanAsync(Wave(folder,"Sample"),default)).Files.Single();
        var saved = MusicFile.Remote(new(cloud.AccountId!,"track","1","Song.flac",4096,"Record","Artist","Song",DurationMs:90000));
        var track = new Recording(Guid.NewGuid().ToString("N"),new("Song","Artist","Record",DurationMs:90000),[local,saved]);
        data.Add(track);
        data.Playlists.Add(new(Guid.NewGuid().ToString("N"),"Artist list",[track.Id,track.Id]));
        await new LibraryStore(folder).SaveAsync(LibraryData.Snapshot(data),default);
        int queries=0,images=0;
        Task<ReadOnlyMemory<byte>> Respond(Uri uri,CancellationToken token)
        {
            if (uri.AbsolutePath == "/cover")
            {
                Interlocked.Increment(ref images);
                return Task.FromResult<ReadOnlyMemory<byte>>(FixtureCover());
            }
            Interlocked.Increment(ref queries);
            return Task.FromResult<ReadOnlyMemory<byte>>("""
                {"tracks":[{"id":"song","title":"Song","artist":"Artist","album":"Record","durationMs":90000,"artworkURL":"https://img.example/cover"}]}
                """u8.ToArray());
        }
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(folder,cloud){Eclipse=new(){Get=Respond}},
            new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Volatile.Read(ref queries)>0);
            await Task.Delay(450);
            await Act(widget,"tab.Search");
            await Act(widget,"type.Songs");
            async Task<bool> RequestCover(string page="Search")
            {
                using var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"restricted.art");
                using var lease = await host.AcquireAsync("music.list."+page,0,1);
                var item = lease.Range.Items.Single();
                var key = Nodes(item.Root).Select(n=>n.ArtworkHandle).FirstOrDefault(k=>k!=null);
                return key!=null && await lease.ResolveArtworkAsync(item.Key,new(key))!=null;
            }
            Check(await RequestCover(),"All sources should resolve the matched release image");
            var baseline = (queries,images);
            foreach (var scope in new[]{"Local","Library","TorBox"})
            {
                await Act(widget,"source."+scope);
                await Act(widget,"search","Artist");
                foreach (var type in new[]{"Songs","Albums","Artists"})
                {
                    await Act(widget,"type."+type);
                    var resolved = await RequestCover();
                    Check((queries,images)==baseline,$"{scope} {type} contacted the add-on after filtering {baseline} -> {(queries,images)}");
                    Check(resolved==(disk!=0),$"{scope} {type} lost a stored image or exposed a remote one");
                    if (type=="Songs") continue;
                    await Row(widget,0);
                    Check(await RequestCover(type=="Albums"?"Album":"Artist")==(disk!=0),scope+" detail artwork mismatch");
                    await Act(widget,"music.back");
                }
                await Act(widget,"type.Playlists");
                await Row(widget,0);
                Check(Rows(widget)==2 && await RequestCover("List")==(disk!=0),scope+" playlist artwork or repeated occurrence lost");
                await Act(widget,"music.back");
            }
            await Task.Delay(350);
            Check((queries,images)==baseline && cloud.Resolves==0,"Restricted search scheduled a delayed provider call");
            // The online hit and the local recording have the same title.
            // Only the local row should carry its changing transport badge.
            await Act(widget,"type.Songs");
            await Act(widget,"source.All");
            await Wait(()=>Rows(widget)==2);
            await Row(widget,1);
            await Wait(()=>Player(widget)!=null);
            var revision = Player(widget)!.Revision;
            async Task CheckBadge(string page, int index, NativePlaybackState status)
            {
                long Generation() => Nodes(Snapshot(widget).Root).Single(n=>n.Id=="music.list."+page).IndexedCollection!.QueryGeneration;
                long generation = Generation();
                await Observe(widget,revision,status);
                Check(Generation()==generation,"Transport reset the "+page+" collection");
                using var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"search.badge");
                using var lease = await host.AcquireAsync("music.list."+page,0,index+1);
                var items = lease.Range.Items;
                Check(items[index].Root.IsSelected==true && Nodes(items[index].Root).Any(n=>n.Text==status.ToString()) &&
                    items.Take(index).All(item=>item.Root.IsSelected!=true),page+" selected the wrong recording on "+status);
            }
            await CheckBadge("Search",1,NativePlaybackState.Playing);
            await CheckBadge("Search",1,NativePlaybackState.Paused);
            var before = queries;
            foreach (var type in new[]{"Album","Artist"})
            {
                await Act(widget,"type."+type+"s");
                await Row(widget,0);
                await CheckBadge(type,0,NativePlaybackState.Playing);
                await CheckBadge(type,0,NativePlaybackState.Paused);
                await Act(widget,"music.back");
            }
            Check(queries==before,"Playback and result-type changes repeated an online search");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    Console.WriteLine("PASS scoped library search keeps local artwork without external image requests");
}

async Task BackgroundArtwork()
{
    foreach (var mode in new[]{"dock","ahead","pending","cover","late"})
    {
        string path=root.CreateSubdirectory("background-art-"+mode).FullName;
        var provider=new MusicAddon(Guid.NewGuid().ToString("N"),"test","Source","https://fixture.example",[],["search","stream"],[]);
        new MusicSourceStore(path).Save([..MusicAddon.Defaults(false),provider]);
        bool ahead=mode is "ahead" or "pending";
        bool hasCover=mode is "cover" or "late";
        var data=new Library { Preferences=new(MemoryMiB:0,ArtworkMiB:32,Disabled:["musicbrainz"],PrepareNext:ahead) };
        var first=Wave(path,"A");
        var file=(await LocalMusic.ScanAsync(first,default)).Files.Single();
        data.Add(new Recording(Guid.NewGuid().ToString("N"),new("A","Artist","",DurationMs:1000),[file]));
        var second=new Recording(Guid.NewGuid().ToString("N"),new("B","Artist","Edition",DurationMs:90000),[]);
        data.Add(second);
        await new LibraryStore(path).SaveAsync(LibraryData.Snapshot(data),default);
        int searches=0,streams=0,images=0;
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ReadOnlyMemory<byte>> Reply(Uri uri,CancellationToken token)
        {
            if(uri.AbsolutePath=="/search")
            {
                Interlocked.Increment(ref searches);
                if(mode is "pending" or "late") await release.Task.WaitAsync(token);
                var image=hasCover?",\"artworkURL\":\"https://image.example/cover\"":"";
                return Encoding.UTF8.GetBytes("{\"tracks\":[{\"id\":\"B\",\"title\":\"B\",\"artist\":\"Artist\",\"album\":\"Edition\",\"durationMs\":90000"+image+"}]}");
            }
            if(uri.AbsolutePath=="/cover"){Interlocked.Increment(ref images);return FixtureCover();}
            if(uri.AbsolutePath!="/stream/B") throw new IOException();
            Interlocked.Increment(ref streams);
            return """{"url":"https://audio.example/second.wav"}"""u8.ToArray();
        }
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(path){Eclipse=new(){Get=Reply},
            PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N"))) },
            new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
            await Act(widget,"tab.Library");
            await Row(widget,0);
            await Wait(()=>Player(widget)?.Source.Location==first);
            await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
            var frame=Snapshot(widget);
            var next=frame.QuickActions.Single(a=>a.TrayOffer?.Id=="next");
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
            if (ahead) await Wait(()=>Volatile.Read(ref searches)>0);
            if (mode=="ahead") await Wait(()=>Volatile.Read(ref streams)>0);
            var move=WidgetTestHost.InvokeTrayActionAsync(widget,frame,next);
            if (mode is "late" or "pending")
            {
                await Wait(()=>Volatile.Read(ref searches)>0);
                release.TrySetResult();
            }
            await move;
            await Wait(()=>Player(widget)?.Source.Kind==MediaPlayerSourceKind.StreamReference);
            await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
            Check(searches==1 && streams==1 && images==0,mode+" unexpected hidden work");
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Task.Delay(850);
            var handle=Nodes(Snapshot(widget).Root).Single(n=>n.Id=="main.art").ArtworkHandle;
            Check(searches==1 && streams==1 && images==(hasCover?1:0) && SavedArtwork.Valid(handle)==hasCover,
                $"{mode} repeated lookup or lost image after return: {searches} searches, {streams} streams, {images} images");
        }
        finally { release.TrySetResult();await WidgetTestHost.DestroyAsync(widget); }
    }
    Console.WriteLine("PASS dock and prepared playback reuse a single cover result on return with no hidden image downloads");
}

async Task PlaybackArtwork()
{
    foreach (var scenario in new[] { "settled-no-art", "late-cover", "id-only", "second-provider", "no-art", "stream-only", "clear-late" })
    {
        var folder=root.CreateSubdirectory("playback-art-"+scenario).FullName;
        var player=new MusicAddon(Guid.NewGuid().ToString("N"),"player","Playback",
            "https://player.example",[],["stream","search"],[]);
        var search=new MusicAddon(Guid.NewGuid().ToString("N"),"art","Artwork",
            "https://art.example",[],["search"],[]);
        var data=new Library {Preferences=new(ArtworkMiB:scenario is "late-cover" or "clear-late"?32:0,MemoryMiB:0,Disabled:["musicbrainz"],PrepareNext:false)};
        var song=new Recording(Guid.NewGuid().ToString("N"),new("Song","Artist","Record",DurationMs:90000),[]);
        if(scenario=="id-only")
            song=song with {Link=TrackLink.From(new(player,"song",song.Tags,null,null),false)};
        data.Add(song);
        if (scenario=="settled-no-art") data.QueueSong(song.Id,true);
        new MusicSourceStore(folder).Save(scenario=="second-provider"
            ? [..MusicAddon.Defaults(false),search,player] : [..MusicAddon.Defaults(false),player]);
        await new LibraryStore(folder).SaveAsync(LibraryData.Snapshot(data),default);
        var requests=new System.Collections.Concurrent.ConcurrentQueue<string>();
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fetching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ReadOnlyMemory<byte>> SlowCover()
        {
            fetching.TrySetResult();
            await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return FixtureCover();
        }
        Task<ReadOnlyMemory<byte>> Respond(Uri uri,CancellationToken token)
        {
            requests.Enqueue(uri.Host+uri.AbsolutePath);
            if(uri.AbsolutePath=="/cover")return SlowCover();
            var cover=scenario is "id-only" or "stream-only" or "late-cover" or "clear-late" || uri.Host=="art.example"
                ? ",\"artworkURL\":\"https://img.example/cover\"" : "";
            var content=uri.AbsolutePath=="/search"
                ? "{\"tracks\":[{\"id\":\"song\",\"title\":\"Song\",\"artist\":\"Artist\",\"album\":\"Record\",\"durationMs\":90000"+cover+"}]}"
                : """{"url":"https://audio.example/fixture"}""";
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(content));
        }
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(folder){ Eclipse=new(){Get=Respond},
            PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N"))) },
            new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
            if (scenario=="settled-no-art")
            {
                await Wait(()=>requests.Contains("player.example/search"));
                await Task.Delay(450);
                Check(requests.Count==1,"A passive lookup must not deliver audio");
            }
            await Act(widget,"tab.Library");
            await Row(widget,0);
            await Wait(()=>Player(widget)!=null);
            await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
            if (scenario is "late-cover" or "clear-late")
                await fetching.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (scenario=="clear-late")
            {
                await Act(widget,"settings");
                await Act(widget,"prefs.storage");
                await Act(widget,"cache.art");
                await Act(widget,"cache.confirm");
            }
            published.TrySetResult();
            if (scenario=="clear-late")
            {
                await Task.Delay(500);
                Check(!Directory.Exists(Path.Combine(folder,"covers")) ||
                    !Directory.EnumerateFiles(Path.Combine(folder,"covers"),"*.art").Any(),"Late cover repopulated cleared artwork");
                continue;
            }
            await Task.Delay(900);
            var frame=Snapshot(widget);
            var handle=Nodes(frame.Root).Single(n=>n.Id=="main.art").ArtworkHandle;
            var urls=string.Join(",",requests);
            Console.WriteLine("Artwork "+scenario+" "+urls+" displayed="+(handle!=null));
            Check(requests.Count(u=>u=="player.example/search")==1 && requests.Count(u=>u=="player.example/stream/song")==1,
                scenario+" repeated the playback lookup: "+urls);
            if(scenario=="late-cover") Check(SavedArtwork.Valid(handle) && requests.Count(r=>r=="img.example/cover")==1,
                "Late image lost its durable handle after playback published the automatic link");
            if (scenario is "no-art" or "settled-no-art") Check(handle==null,"Invented artwork");
            else
            {
                Check(handle!=null && frame.PinnedLayouts.Any(p=>Nodes(p.Root!).Any(n=>n.ArtworkHandle==handle)),
                    scenario+" lost a valid cover during playback: "+urls);
                Check((await widget.OnResolveArtworkAsync(new(handle!)))?.Bytes.Span.SequenceEqual(FixtureCover())==true,
                    scenario+" cover could not be resolved");
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        if (scenario=="late-cover")
        {
            var stored=await new LibraryStore(folder).ReadAsync(null,default);
            var track=stored.Songs[song.Id];
            Check(track.Link is {Manual:false,Item:"song"} && SavedArtwork.Valid(track.Details?.Image),
                "Cover commit lost the player's automatic source or image after restart");
            int before=requests.Count;
            widget=WidgetTestHost.Attach(new MusicLibraryWidget(folder){Eclipse=new(){Get=Respond}},
                new WidgetTestHostServicesBuilder().Build());
            try
            {
                await WidgetTestHost.InitializeAsync(widget);
                await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
                await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
                var art=Nodes(Snapshot(widget).Root).Single(n=>n.Id=="main.art").ArtworkHandle;
                Check(art==track.Details!.Image && (await widget.OnResolveArtworkAsync(new(art!)))?.Bytes.Span.SequenceEqual(FixtureCover())==true,
                    "Restart lost the delayed image");
                await Task.Delay(500);
                Check(requests.Count==before,"Restart refetched a saved cover");
            }
            finally { await WidgetTestHost.DestroyAsync(widget); }
        }
    }
    Console.WriteLine("PASS one playback search, ID-only and independent covers, late save, clear and offline cover restart");
}

async Task CoverIdentity()
{
    if (!OperatingSystem.IsWindows()) return;
    var service = new MusicAddon(Guid.NewGuid().ToString("N"),"demo","Demo",
        "https://fixture.example",[],["stream","search"],[]);
    const string match = """{"id":"good","title":"Song","artist":"Singer","album":"Studio","duration":180,"isrc":"USAAA2000001"}""";
    foreach (var scenario in new[] { "known", "contradiction", "missing-code", "private", "stream-url", "ambiguous", "disabled" })
    {
        var folder = root.CreateSubdirectory("cover-id-"+scenario).FullName;
        var sources = new MusicSourceStore(folder);
        sources.Save([..MusicAddon.Defaults(false), service]);
        var state = new Library { Preferences=new(MemoryMiB:0, ArtworkMiB:0, Disabled:["musicbrainz"]) };
        var song = new Recording(Guid.NewGuid().ToString("N"),new Tags("Song","Singer","Studio",
            DurationMs:180000, Isrc:scenario=="ambiguous" ? null : "USAAA2000001"),[]);
        state.Add(song);
        state.QueueSong(song.Id,true);
        await new LibraryStore(folder).SaveAsync(LibraryData.Snapshot(state),default);
        var candidate = scenario switch
        {
            "contradiction" => match.Replace("USAAA2000001","USAAA2000002"),
            "missing-code" => match.Replace("USAAA2000001",""),
            "private" => match.Replace("good","https://fixture.example/private-token"),
            "stream-url" => match.Replace("\"id\":", "\"streamURL\":\"https://fixture.example/private-token\",\"id\":"),
            "ambiguous" => match + "," + match.Replace("good","other").Replace("USAAA2000001","USAAA2000002"),
            _ => match
        };
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        async Task<MusicLibraryWidget> Open()
        {
            var widget = WidgetTestHost.Attach(new MusicLibraryWidget(folder)
            {
                Eclipse=new EclipseMusic {Get=(uri,ct) =>
                {
                    requests.Enqueue(uri.AbsolutePath);
                    return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(uri.AbsolutePath switch
                    {
                        "/search" => "{\"tracks\":["+candidate+"]}",
                        "/stream/good" => """{"url":"https://audio.example/fixture"}""",
                        _ => throw new IOException()
                    }));
                }},
                PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")))
            }, new WidgetTestHostServicesBuilder().Build());
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
            return widget;
        }
        var w = await Open();
        try
        {
            await Wait(()=>requests.Count>0);
            await Task.Delay(360);
        }
        finally { await WidgetTestHost.DestroyAsync(w); }
        var saved = (await new LibraryStore(folder).ReadAsync(null,default)).Songs[song.Id];
        bool keep = scenario is "known" or "disabled";
        Check(requests.SequenceEqual(["/search"]) && saved.Link==null && saved.Details is { Checked:0, Image:null, CoverRetryAt:>0 } &&
            (keep ? saved.Details.Match is { Item:"good", Manual:false } : saved.Details.Match==null) &&
            !File.ReadAllText(Path.Combine(folder,"library.json")).Contains("private-token"),
            scenario + " passive lookup lost a verified identity or stored an unsafe response");
        if (!keep) continue;
        if (scenario=="disabled") sources.Save([..MusicAddon.Defaults(false),service with { Enabled=false }]);
        w = await Open();
        try
        {
            await Act(w,"play.current");
            if (scenario=="known") await Wait(()=>Player(w)!=null);
            await Task.Delay(330);
            Check(scenario=="known" ? requests.SequenceEqual(["/search","/stream/good"]) :
                requests.Count==1 && Player(w)==null,"Second lookup or disabled source used after restart");
        }
        finally { await WidgetTestHost.DestroyAsync(w); }
    }
    Console.WriteLine("PASS no-cover identity survives restart without caching private links, conflicts or ambiguous results");
}

async Task AlbumSiblingPlayback()
{
    var db = root.CreateSubdirectory("shared-release").FullName;
    var service = new MusicAddon(Guid.NewGuid().ToString("N"),"demo","Demo",
        "https://provider.example",[],["stream","search"],[]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),service]);
    var state = new Library{Preferences=new(MemoryMiB:0,Disabled:["musicbrainz"])};
    foreach (string name in new[]{"Alpha","Bravo"})
    {
        var song=new Recording(Guid.NewGuid().ToString("N"),new Tags(name,"Artist","Edition",DurationMs:90000),[]);
        var link=TrackLink.From(new AddonTrack(service,name,song.Tags,null,null),false);
        state.Add(song with { Details=new(service.Key,RecordingDetails.Revision(song),1,Match:link) });
    }
    state.Playlists.Add(new(Guid.NewGuid().ToString("N"),"Album playlist",state.Songs.Keys.ToArray()));
    await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(state),default);
    var hits=new System.Collections.Concurrent.ConcurrentQueue<string>();
    string? coverTrack=null;
    Task<ReadOnlyMemory<byte>> Response(Uri uri,CancellationToken _)
    {
        hits.Enqueue(uri.AbsolutePath);
        if(uri.AbsolutePath=="/search")
        {
            var name=uri.Query.Contains("Alpha")?"Alpha":"Bravo";
            coverTrack??=name;
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(
                $$"""{"tracks":[{"id":"{{name}}","title":"{{name}}","artist":"Artist","album":"Edition","durationMs":90000,"artworkURL":"https://images.example/album"}]}"""));
        }
        if(uri.AbsolutePath=="/album") return Task.FromResult<ReadOnlyMemory<byte>>(FixtureCover());
        return Task.FromResult<ReadOnlyMemory<byte>>("""{"url":"https://audio.example/fixture"}"""u8.ToArray());
    }
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db){ Eclipse=new(){Get=Response},
        PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")))
    },new WidgetTestHostServicesBuilder().Build());
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
        await Wait(()=>hits.Contains("/album"));
        await Task.Delay(250);
        await Act(widget,"tab.Library");
        await Row(widget,coverTrack=="Alpha"?1:0);
        await Wait(()=>Player(widget)!=null);
        var expected=coverTrack=="Alpha"?"Bravo":"Alpha";
        Check(hits.SequenceEqual(["/search","/album","/stream/"+expected]),
            "A sibling cover displaced the verified track ID: "+string.Join(",",hits));
        Console.WriteLine("PASS two tracks share a cover and use independent saved IDs without a second search");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

async Task PassiveCoverRetry()
{
    var db = root.CreateSubdirectory("passive-retry").FullName;
    var provider = new MusicAddon(Guid.NewGuid().ToString("N"),"covers","Cover fixture",
        "https://provider.example",[],["search"],[]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),provider]);
    var store = new LibraryStore(db);
    var library = new Library { Preferences = new(MemoryMiB:0,Disabled:["musicbrainz"]) };
    var transfer = PlaylistImport.FromService(MusicTransfer.YouTube,
        new MusicTransfer("account","test","Playlist",[new TransferTrack("one","Track","Artist","Album",30000)]),library,_=>true);
    foreach (var song in transfer.Tracks) library.Add(song);
    library.Playlists.Add(new(Guid.NewGuid().ToString("N"),transfer.Name,[transfer.Tracks.Single().Id]));
    await store.SaveAsync(LibraryData.Snapshot(library),default);
    var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
    bool available = false;
    Task<ReadOnlyMemory<byte>> Respond(Uri uri, CancellationToken token)
    {
        requests.Enqueue(uri.AbsolutePath);
        if (available && uri.AbsolutePath=="/unavailable")
            return Task.FromResult<ReadOnlyMemory<byte>>(Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jq1sAAAAASUVORK5CYII="));
        if (uri.AbsolutePath!="/search") throw new IOException();
        return Task.FromResult<ReadOnlyMemory<byte>>(
            """{"tracks":[{"id":"one","title":"Track","album":"Album","artist":"Artist","durationMs":30000,"isrc":"USABC2300012","artworkURL":"https://images.example/unavailable"}]}"""u8.ToArray());
    }
    for (int attempt=0;attempt<2;attempt++)
    {
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db){Eclipse=new(){Get=Respond}},new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
            if (attempt==0) await Wait(()=>requests.Contains("/unavailable"));
            await Task.Delay(550);
            Check(requests.SequenceEqual(["/search","/unavailable"]),
                "Reopening retried a failed cover: "+string.Join(",",requests));
            if (attempt==1)
            {
                await Act(widget,"settings");
                await Act(widget,"prefs.details");
                async Task Fill()
                {
                    await Act(widget,"enrich.missing");
                    await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="enrich.report"));
                }
                await Fill();
                Check(requests.SequenceEqual(["/search","/unavailable","/search"]) &&
                    Nodes(Snapshot(widget).Root).Any(n=>n.Id=="enrich.report" && n.Text!.Contains("1 updated")),
                    "Cover backoff prevented filling a missing ISRC or retried the failed image: "+string.Join(",",requests));
                await Fill();
                Check(requests.Count==3,"Second metadata fill repeated a request during cover backoff");
                available=true;
                await Act(widget,"enrich.artwork");
                await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="enrich.report"));
                Check(requests.Count==5,"Explicit refresh failed to bypass passive retry window");
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    var recovered=(await store.ReadAsync(null,default)).Songs.Values.Single();
    Check(recovered.Details is { Image:not null,RetryAt:0 } details && details.NextCoverCheck()==0 &&
        recovered.Tags.Isrc=="USABC2300012",
        "Explicit retry failed to save a working cover with the recovered ISRC");
    Console.WriteLine("PASS passive artwork failure backed off through restart and explicit retry recovered");
}

async Task ImportEnrichment()
{
    var db = root.CreateSubdirectory("auto-import").FullName;
    var provider = new MusicAddon(Guid.NewGuid().ToString("N"),"auto","Catalogue only",
        "https://metadata.example",[],["search"],[]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),provider]);
    var store = new LibraryStore(db);
    var library = new Library { Preferences = new(Disabled:["musicbrainz"]) };
    await store.SaveAsync(LibraryData.Snapshot(library),default);
    var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var api = new EclipseMusic { Get = (uri,ct) =>
    {
        requests.Enqueue(uri.AbsolutePath);
        if (uri.AbsolutePath!="/search") throw new InvalidDataException();
        return Task.FromResult<ReadOnlyMemory<byte>>(
            """{"tracks":[{"id":"one","title":"Track","album":"Album","artist":"Artist","durationMs":30000,"isrc":"USABC2300012"}]}"""u8.ToArray());
    }};
    var csv=Path.Combine(db,"New.csv");
    await File.WriteAllLinesAsync(csv,["Title,Artist,Album,DurationMs","Track,Artist,Album,30000","Track,Artist,Album,30000"]);
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db){Eclipse=api},new WidgetTestHostServicesBuilder().Build());
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        bool Has(string id)=>Nodes(Snapshot(widget).Root).Any(n=>n.Id==id);
        await Wait(()=>!Has("opening"));
        await Act(widget,"settings");
        await Act(widget,"prefs.details");
        await Act(widget,"enrich.auto");
        await Act(widget,"settings.close");
        for (int i=0;i<2;i++)
        {
            api.ClearResponses();
            await Act(widget,"add");
            await Act(widget,"import",csv);
            await Wait(()=>Has("save.import"));
            Check(requests.Count==i,"Preview unexpectedly queried a provider");
            await Act(widget,"save.import");
            await Act(widget,"settings");
            await Act(widget,"prefs.details");
            await Wait(()=>Has("enrich.report"));
            Check(Has("enrich.scope"),"Playlist scope missing");
            await Act(widget,"settings.close");
        }
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var saved=await store.ReadAsync(null,default);
    Check(requests.Count==1 && saved.Songs.Count==1 && saved.Songs.Values.Single().Tags.Isrc=="USABC2300012" &&
        saved.Playlists.All(p=>p.Entries.Length==2),"Reimport repeated work or lost metadata");
    Console.WriteLine("PASS opt-in import enriches one new recording once across duplicate playlist positions and reimport");
}

async Task OfflineDuringCoverDelay()
{
    await CheckTiming("before-search");
    await CheckTiming("before-image");
    await CheckTiming("online");

    async Task CheckTiming(string stage)
    {
        var db = root.CreateSubdirectory("cover-delay-" + stage).FullName;
        var addon = new MusicAddon(Guid.NewGuid().ToString("N"), "library", "Library", "https://fixture.example",
            [], ["search", "stream"], []);
        new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),addon]);
        var state = new Library { Preferences = new(ArtworkMiB:32,OfflineMiB:256,Disabled:["musicbrainz"]) };
        var tags = new Tags("Song", "Test Artist", "Album", DurationMs:180000);
        var link = TrackLink.From(new AddonTrack(addon, "song", tags, null, null), true);
        var track = new Recording(Guid.NewGuid().ToString("N"), tags, []) { Link = link };
        state.Add(track);
        state.ReplaceQueue([Occurrence.Create(track.Id)], 0);
        await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(state), default);
        var bytes = File.ReadAllBytes(Wave(db, "fixture"));
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db)
        {
            Eclipse = new() { Get = async (uri, ct) =>
            {
                calls.Enqueue(uri.AbsolutePath);
                if (uri.AbsolutePath == "/cover") return FixtureCover();
                if (uri.AbsolutePath != "/search") throw new IOException("Unexpected fixture endpoint");
                started.TrySetResult();
                await release.Task.WaitAsync(ct);
                return """{"tracks":[{"id":"song","title":"Song","artist":"Test Artist","album":"Album","durationMs":180000,"artworkURL":"https://image.example/cover"}]}"""u8.ToArray();
            }}
        }, new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await Wait(() => Nodes(Snapshot(widget).Root).All(n => n.Id != "opening"));
            if (stage != "before-search") await started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            if (stage == "online")
            {
                release.SetResult();
                await Wait(() => calls.Count >= 2);
                Check(calls.SequenceEqual(["/search", "/cover"]), "Available online cover lost");
                return;
            }
            var key = OfflineAudio.Key(OfflineAudio.Scope(addon, null), link.Key, "");
            widget.Audio.Download = async (_,output,_,token) => await output.WriteAsync(bytes,token);
            var local = await widget.Audio.StoreAsync(key, new Uri("https://fixture.example/song"),
                widget.Audio.Generation, (_,_) => {}, default);
            var expectedRequests = stage == "before-search" ? 0 : 1;
            Check(local != null && calls.Count == expectedRequests, "Fixture missed its cache window");
            await Act(widget, "play.current");
            await Wait(() => Player(widget) != null);
            Check(Player(widget)?.Source.Kind == MediaPlayerSourceKind.LocalFile, "Playback was not served from cache");
            release.SetResult();
            await Task.Delay(650);
            Check(calls.Count == expectedRequests, "Stale demand contacted a provider after cached playback: " + string.Join(", ", calls));
        }
        finally { release.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
    }
    Console.WriteLine("PASS no provider lookup when the selected song finishes caching during the cover delay");
}

async Task NetworkQualityReplay()
{
    if (!OperatingSystem.IsWindows()) return;
    string db = root.CreateSubdirectory("quality-cache").FullName;
    var quality = new SourceOption("quality","Quality","flac",["flac","high"],["Lossless","High (320 kbps)"],"select","flac");
    var service = new MusicAddon(Guid.NewGuid().ToString("N"),"demo","Fixture","https://fixture.example",
        [quality],["search","stream"],[]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),service]);
    var data = new Library { Preferences = new(ArtworkMiB:0,OfflineMiB:256,Disabled:["musicbrainz"]) };
    var tags = new Tags("Song","Artist","Album",DurationMs:180000);
    var link = TrackLink.From(new AddonTrack(service,"recording",tags,null,null),true);
    var track = new Recording(Guid.NewGuid().ToString("N"),tags,[]){ Link=link };
    data.Add(track);
    data.ReplaceQueue([Occurrence.Create(track.Id)],0);
    var store = new LibraryStore(db);
    await store.SaveAsync(LibraryData.Snapshot(data),default);
    var wave = File.ReadAllBytes(Wave(db,"source"));
    var high = wave.ToArray();
    high[^1] ^= 1;
    var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
    bool mobile = false;
    bool fail = false;
    int downloads = 0;
    async Task<MusicLibraryWidget> Open()
    {
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db)
        {
            Eclipse = new() { CellularNetwork=()=>mobile, Get=(uri, ct) =>
            {
                requests.Enqueue(uri.AbsolutePath + uri.Query);
                if(fail) throw new IOException("Test delivery failure");
                var kind = uri.Query=="?quality=high" ? "high" : "flac";
                return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(
                    "{\"url\":\"https://media.example/" + kind + "\"}"));
            }},
            PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,
                Guid.NewGuid().ToString("N")))
        },new WidgetTestHostServicesBuilder().Build());
        widget.Audio.Download=async (url,output,_,ct)=>
        {
            Interlocked.Increment(ref downloads);
            await output.WriteAsync(url.AbsolutePath=="/high"?high:wave,ct);
        };
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
        return widget;
    }
    var widget = await Open();
    async Task Quality(string network, int value)
    {
        await Act(widget,"settings");
        await Act(widget,"configure."+service.Key);
        await Act(widget,"option."+service.Key+".0."+network+"."+value);
        await Act(widget,"settings.close");
    }
    async Task Warm(byte[] expected,string step)
    {
        var before = requests.Count;
        await Act(widget,"play.current");
        await Wait(()=>Player(widget)!=null || requests.Count!=before);
        Check(requests.Count==before && Player(widget)?.Source is {Kind:MediaPlayerSourceKind.LocalFile} local &&
            File.ReadAllBytes(local.Location!).SequenceEqual(expected),step+" missed or used the wrong saved audio");
        Check(Player(widget)!.Options.StartPositionMilliseconds==375, "Quality change lost the current position: "+step);
        await Act(widget,"stop");
    }
    async Task Cold(string value,int count)
    {
        await Act(widget,"play.current");
        await Wait(()=>Player(widget)!=null);
        Check(Player(widget)!.Source.Kind==MediaPlayerSourceKind.StreamReference &&
            requests.Last()=="/stream/recording?quality="+value,"Wrong effective quality: "+value);
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
        await Wait(()=>widget.Audio.Bytes==count*wave.Length);
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Paused,375);
        await Act(widget,"stop");
    }
    try
    {
        await Cold("flac",1);
        await Quality("cell",1);
        await Warm(wave,"Changing only the cellular option while on wired");
        mobile=true;
        fail=true;
        for(int i=0;i<2;++i)
        {
            await Act(widget,"play.current");
            await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="continue" && n.Text=="Retry"));
            Check(requests.Count==i+2 && requests.Last()=="/stream/recording?quality=high",$"High attempt {i+1} made unexpected fixture requests: {string.Join(", ", requests)}");
        }
        await Quality("cell",0);
        await Warm(wave,"Restoring the original quality after delivery failure");
        await Quality("cell",1);
        fail=false;
        await Cold("high",2);
        await Quality("default",1);
        await Warm(high,"Changing only wired quality on mobile");
        await Quality("default",0);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    widget=await Open();
    try
    {
        await Warm(high,"Cellular restart");
        mobile=false;
        await Warm(wave,"Wired restart");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var saved = await store.ReadAsync(null,default);
    Check(saved.CurrentId==data.CurrentId && saved.Current?.Link==link && requests.Count==4 && downloads==2,
        "Quality changes reset the queue, changed a manual source, or repeated transfers");
    // Metadata may carry an immediately playable URL for the old network.
    // Retain the recording ID but never relabel those bytes as another tier.
    var split = service with { Options = [quality with { Cellular="high" }] };
    var direct = new EclipseMusic
    {
        CellularNetwork=()=>mobile,
        Get=(uri,_)=>Task.FromResult<ReadOnlyMemory<byte>>(uri.AbsolutePath=="/search" ?
            """{"tracks":[{"id":"recording","artist":"Artist","title":"Song","streamURL":"https://media.example/flac"}]}"""u8.ToArray() :
            """{"url":"https://media.example/high"}"""u8.ToArray())
    };
    var result = (await direct.BrowseAsync(split,"Song",default)).Single();
    var wired = direct.ActiveSource(split);
    Check(result.Provider==split && result.ForPlayback(wired).Direct!=null, "Lost catalogue owner or current direct URL");
    mobile=true;
    var cellular = direct.ActiveSource(split);
    var switched = result.ForPlayback(cellular);
    Check(switched.Direct==null && switched.Key==result.Key &&
        (await direct.ResolveUriAsync(switched,default)).AbsolutePath=="/high" &&
        split.Options.Single() is { Value:"flac", Cellular:"high" }, "Direct URL crossed an effective quality change");
    Console.WriteLine("PASS network-specific quality, no false cache miss, failed rendition and Retry, restore, two files across restart and scoped direct links");
}

async Task PlaybackCooldown()
{
    var db = root.CreateSubdirectory("playback-wait").FullName;
    var service = new MusicAddon(Guid.NewGuid().ToString("N"),"cooldown","Fixture Music",
        "https://fixture.example",[],["search","stream"],[]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),service]);
    var data = new Library { Preferences = new(ArtworkMiB:0,Disabled:["musicbrainz"]) };
    var track = new Recording(Guid.NewGuid().ToString("N"), new Tags("Song","Artist","Edition",DurationMs:90000),[]);
    data.Add(track);
    data.ReplaceQueue([Occurrence.Create(track.Id),Occurrence.Create(track.Id)],0);
    await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(data),default);
    int calls = 0;
    var deadlines = new ProviderCooldowns();
    deadlines.Load(db);
    deadlines.Record("fixture.example",TimeSpan.FromMilliseconds(2000));
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse=new() { Get=(_,_) =>
    {
        Interlocked.Increment(ref calls);
        return Task.FromResult<ReadOnlyMemory<byte>>("""{"tracks":[]}"""u8.ToArray());
    }}},new WidgetTestHostServicesBuilder().Build());
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        ViewNode? Find(string id) => Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==id);
        await Wait(()=>Find("opening")==null);
        Check(Find("playback.wait")?.Text?.Contains("Fixture Music is busy. Try again at")==true &&
            Find("continue")==null && Find("pending.next")!=null && Find("current.sources")!=null,
            "A provider wait looked like a working playback button or hid alternatives");
        await Act(widget,"play.current");
        await Act(widget,"current.sources");
        Check(Find("matches")!=null && calls==0,"Waiting for Retry must leave the source selector accessible");
        await Act(widget,"tab.Library");
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
        await Task.Delay(2200);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        Check(Find("continue")!=null && Find("playback.wait")==null && calls==0,
            "A cooldown replayed automatically or left playback disabled");
        await Act(widget,"play.current");
        await Wait(()=>calls>0);
        Check(calls==1,"Manual play after the deadline did not make one request");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var quality = new SourceOption("quality","Quality","flac",["flac","high"],["Lossless","High (320 kbps)"],"select");
    service = service with { Options = [quality] };
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),service]);
    var server = new PlaybackServer { Mode="limited" };
    await using var http = new WidgetRail.RemoteMediaTransport.PublicMediaClient(server,new());
    var source = new EclipseMusic { Transport=http };
    widget = WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse=source },
        new WidgetTestHostServicesBuilder().Build());
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        ViewNode? Find(string id) => Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==id);
        await Wait(()=>Find("opening")==null);
        async Task SelectQuality(int index)
        {
            await Act(widget,"settings");
            await Act(widget,"configure."+service.Key);
            await Act(widget,"option."+service.Key+".0.default."+index);
            await Act(widget,"settings.close");
        }
        await SelectQuality(1);
        await Act(widget,"play.current");
        await Wait(()=>Find("playback.wait")!=null);
        Check(server.Streams==1 && server.High && Find("continue")==null &&
            source.Cooldowns.Waiting("fixture.example"), "A real 429 after High did not prevent immediate Retry");
        await SelectQuality(0);
        await Act(widget,"play.current");
        Check(server.Streams==1 && Find("playback.wait")!=null &&
            new MusicSourceStore(db).Load().Single(p=>p.Key==service.Key).Options[0].Value=="flac",
            "Changing back to Lossless lost the setting or bypassed an origin wait");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS provider 429 after 320 kbps, restore lossless, restart wait, navigation, hidden expiry and one manual retry");
}

async Task MetadataThrottle()
{
    foreach (var status in new[] { System.Net.HttpStatusCode.TooManyRequests, System.Net.HttpStatusCode.ServiceUnavailable })
    foreach (bool images in new[]{false,true})
    {
        var db = root.CreateSubdirectory($"cooldown-{status}-{images}").FullName;
        var source = new MusicAddon(Guid.NewGuid().ToString("N"),"throttle","Test catalogue",
            "https://catalog.example",[],["search"],[]);
        new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),source]);
        var store = new LibraryStore(db);
        var library = new Library { Preferences = new(ArtworkMiB:images?32:0, Disabled:["musicbrainz"]) };
        if(images)
            library.Add(new(Guid.NewGuid().ToString("N"),new("Song","Artist","Album",DurationMs:60000),[]));
        else
        {
            for(int i=0; i<4; i++)
                library.Add(new(Guid.NewGuid().ToString("N"),new("Song "+i,"Artist","Album "+i,DurationMs:60000),[]));
        }
        await store.SaveAsync(LibraryData.Snapshot(library),default);
        for(int attempt=0;attempt<2;attempt++)
        {
            var server = new CoverServer { Throttle=status, ThrottleImages=images };
            await using var transport = new WidgetRail.RemoteMediaTransport.PublicMediaClient(server,new());
            var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse=new(){ Transport=transport } },
                new WidgetTestHostServicesBuilder().Build());
            try
            {
                await WidgetTestHost.InitializeAsync(widget);
                await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
                await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
                await Act(widget,"settings");
                await Act(widget,"prefs.details");
                await Act(widget,images?"enrich.artwork":"enrich.all");
                await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="enrich.report"));
                var report=Nodes(Snapshot(widget).Root).Single(n=>n.Id=="enrich.report").Text!;
                Check(server.Searches==(images?1:1-attempt) && server.Images==(images?1-attempt:0) && server.Other==0,
                    $"Unexpected request counts for {status}, images={images}, run {attempt}: {server.Searches} searches, {server.Images} images");
                Check(report.Contains(images?"1 waiting for a source":"4 waiting for a source") && report.Contains("0 failed"),
                    $"Suppressed request counted as failure on {status} (run {attempt}): {report}");
            }
            finally { await WidgetTestHost.DestroyAsync(widget); }
        }
    }
    Console.WriteLine("PASS 429 and 503 on catalogue and cover requests, origin cooldown survived restart with zero retries");
}

async Task RefreshPolicy()
{
    var directory=root.CreateSubdirectory("refresh-policy").FullName;
    var service=new MusicAddon(Guid.NewGuid().ToString("N"),"policy","Policy fixture",
        "https://catalog.example",[],["search"],[]);
    new MusicSourceStore(directory).Save([..MusicAddon.Defaults(false),service]);
    var data=new Library { Preferences=new(Disabled:["musicbrainz"]) };
    // Keep automatic cover demand out of this explicit refresh fixture.
    var song=new Recording(Guid.NewGuid().ToString("N"),new("Song","Artist","Album",DurationMs:60000),[]);
    long metadataRetry = DateTimeOffset.UtcNow.ToUnixTimeSeconds()+900;
    data.Add(song with {Details=new("unknown",RecordingDetails.Revision(song),1,RetryAt:metadataRetry)});
    var store=new LibraryStore(directory);
    await store.SaveAsync(LibraryData.Snapshot(data),default);
    var server=new CoverServer();
    await using var transport=new WidgetRail.RemoteMediaTransport.PublicMediaClient(server,new());
    var api=new EclipseMusic { Transport=transport };
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(directory){ Eclipse=api },new WidgetTestHostServicesBuilder().Build());
    bool Has(string name)=>Nodes(Snapshot(widget).Root).Any(n=>n.Id==name);
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>!Has("opening"));
        await api.BrowseAsync(service,"unrelated",default);
        await Act(widget,"settings");
        await Act(widget,"prefs.details");
        async Task Refresh()
        {
            await Act(widget,"enrich.artwork");
            await Wait(()=>Has("enrich.report"));
        }
        await Refresh();
        Check(server.Searches==1 && server.Images==1 && server.Conditionals==0 && server.Bodies==2,
            "Initial response was unexpectedly reused");
        await Refresh();
        Check(server.Searches==2 && server.Images==2 && server.Conditionals==1 && server.Bodies==3,
            "Expected a conditional search and a fresh non-storable image");
        var folder=Path.Combine(directory,"covers");
        Check(!Directory.Exists(folder) || !Directory.EnumerateFiles(folder).Any(),"Non-storable cover written to disk");
        await api.BrowseAsync(service,"unrelated",default);
        Check(server.Unrelated==1,"Manual refresh flushed unrelated catalogue results");
        server.Restricted=false;
        await Refresh();
        Check(server.Searches==3 && server.Images==3 && server.Conditionals==2 &&
            Directory.EnumerateFiles(folder,"*.art").Count()==1,"Eligible replacement cover not saved");
        await Refresh();
        Check(server.Conditionals==4 && server.Bodies==4,"Unchanged album redownloaded full bytes");
        api.ClearResponses();
        await Refresh();
        Check(server.Conditionals==4 && server.Bodies==6,"A validator survived explicit cache clearing");
        Check(server.Other==0,"Artwork refresh tried to open a stream");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var restored=await store.ReadAsync(null,default);
    Check(restored.Songs[song.Id].Details is { Checked:1 } saved && saved.RetryAt==metadataRetry && saved.NextCoverCheck()==0,
        "Artwork refresh erased the metadata retry deadline or kept a stale image deadline");
    Check(restored.Songs[song.Id].Details?.Image!=null && !File.ReadAllText(Path.Combine(directory,"library.json")).Contains("images.example"),
        "Refresh lost a retained image or stored the endpoint");
    Console.WriteLine("PASS conditional search and artwork, no-store, unrelated cache, explicit clear, zero streams");
}

async Task SavedSwitches()
{
    var dir=root.CreateSubdirectory("cached-queue").FullName;
    var service=new MusicAddon(Guid.NewGuid().ToString("N"),"offline","Offline","https://offline.example",[],
        ["search","stream"],[]);
    var sources=new MusicSourceStore(dir);
    sources.Save([..MusicAddon.Defaults(false),service]);
    var data=new Library {Preferences=new(ArtworkMiB:0,OfflineMiB:256,Disabled:["musicbrainz"])};
    foreach(var name in new[]{"A","B"})
    {
        var tags=new Tags(name,"Artist","Album",DurationMs:90000);
        data.Add(new Recording(Guid.NewGuid().ToString("N"),tags,[]));
    }
    var store=new LibraryStore(dir);
    await store.SaveAsync(LibraryData.Snapshot(data),default);
    int lookups=0,streams=0,writes=0;
    var bytes=File.ReadAllBytes(Wave(dir,"fixture"));
    var client=new EclipseMusic {Get=(uri,ct)=>{
        if(uri.AbsolutePath=="/search")
        {
            ++lookups;
            return Task.FromResult<ReadOnlyMemory<byte>>("""{"tracks":[{"id":"a","title":"A","artist":"Artist","album":"Album","durationMs":90000},{"id":"b","title":"B","artist":"Artist","album":"Album","durationMs":90000}]}"""u8.ToArray());
        }
        ++streams;
        return Task.FromResult<ReadOnlyMemory<byte>>("""{"url":"https://delivery.example/test.wav"}"""u8.ToArray());
    }};
    var w=WidgetTestHost.Attach(new MusicLibraryWidget(dir){ Eclipse=client,
        PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")))
    },new WidgetTestHostServicesBuilder().Build());
    w.Audio.Download=async (_,output,_,ct)=> { ++writes; await output.WriteAsync(bytes,ct); };
    async Task Open()
    {
        await WidgetTestHost.InitializeAsync(w);
        await WidgetTestHost.SetLifecycleStateAsync(w,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(w).Root).All(n=>n.Id!="opening"));
        await Act(w,"tab.Library");
    }
    try
    {
        await Open();
        await Row(w,0);
        await Wait(()=>Player(w)!=null);
        await Observe(w,Player(w)!.Revision,NativePlaybackState.Playing);
        await Wait(()=>w.Audio.Bytes==bytes.Length*2);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while ((await store.ReadAsync(null,deadline.Token)).Songs.Values.Any(s=>s.Link==null))
            await Task.Delay(30,deadline.Token);
        Check(streams==2 && writes==2 && lookups>=2,"Lost current or upcoming audio");
    }
    finally { await WidgetTestHost.DestroyAsync(w); }
    var saved=await store.ReadAsync(null,default);
    Check(saved.Songs.Values.All(s=>s.Link!=null),"Upcoming file missing durable identity before first play");
    var other=service with {Name="Other",Key=Guid.NewGuid().ToString("N"),BaseUrl="https://other.example"};
    sources.Save([..MusicAddon.Defaults(false),other,service]);
    int network=0;
    w=WidgetTestHost.Attach(new MusicLibraryWidget(dir){ Eclipse=new EclipseMusic{
        Get=(_,_)=>{Interlocked.Increment(ref network);throw new IOException();}},
        PrepareStream=(_,_)=>{Interlocked.Increment(ref network);throw new IOException();}
    },new WidgetTestHostServicesBuilder().Build());
    try
    {
        await Open();
        await Act(w,"play.current");
        await Wait(()=>Player(w)!=null);
        await Observe(w,Player(w)!.Revision,NativePlaybackState.Playing);
        await Task.Delay(500);
        for(int i=0;i<6;i++)
        {
            var before=Player(w)!.Revision;
            await Act(w,i%2==0?"next":"previous");
            await Wait(()=>Player(w) is {Source.Kind:MediaPlayerSourceKind.LocalFile} current && current.Revision!=before);
            await Observe(w,Player(w)!.Revision,NativePlaybackState.Playing);
        }
        await Task.Delay(450);
        Check(network==0,"Saved track switching contacted a provider: "+network);
    }
    finally { await WidgetTestHost.DestroyAsync(w); }
    Console.WriteLine("PASS restart before prefetched track ever played, 6 local switches with two sources and zero outbound calls");
}

async Task QueueNextActions()
{
    var dir=root.CreateSubdirectory("play-next").FullName;
    var lib=new Library{Preferences=new(ArtworkMiB:0,Disabled:["musicbrainz"])};
    foreach (var title in new[]{"A","B","C"})
        lib.Add(new(Guid.NewGuid().ToString("N"),new(title,"Artist","Release",DurationMs:190000),[]));
    var ids=lib.Songs.Keys.ToArray();
    lib.Playlists.Add(new(Guid.NewGuid().ToString("N"),"Sample",ids));
    var service=new MusicAddon(Guid.NewGuid().ToString("N"),"queue","Queue","https://queue.example",
        [],["search","stream","catalog"],[new("top","Top","track",1)]);
    new MusicSourceStore(dir).Save([..MusicAddon.Defaults(false),service]);
    await new LibraryStore(dir).SaveAsync(LibraryData.Snapshot(lib),default);
    int streamCalls=0;
    var api=new EclipseMusic{Get=(uri,ct)=>{
        if(uri.AbsolutePath=="/catalog/top") return Task.FromResult<ReadOnlyMemory<byte>>(
            """{"items":[{"id":"s","title":"Shelf song","artist":"Tester"}]}"""u8.ToArray());
        if(uri.AbsolutePath=="/search") return Task.FromResult<ReadOnlyMemory<byte>>(
            """{"tracks":[{"id":"r","title":"Search song","artist":"Tester"}]}"""u8.ToArray());
        Interlocked.Increment(ref streamCalls);
        throw new IOException();
    }};
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(dir){Eclipse=api},new WidgetTestHostServicesBuilder().Build());
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="shelf.0"));
        var featured=Nodes(Snapshot(widget).Root).Single(n=>n.Id=="start."+ids[0]);
        Check(featured.ContextActions?.Any(a=>a.ActionId=="home.next."+ids[0])==true,"Home menu missing");
        await Act(widget,"home.next."+ids[0]);
        void CheckToast(string title)
        {
            var root = Snapshot(widget).Root;
            var toast = root.Children.Single(n=>n.Id=="music.notice");
            Check(toast.StyleClasses.Contains("wrail-toast") && Nodes(toast).Any(n=>n.Text==title) &&
                Nodes(toast).All(n=>!n.IsFocusable) && !Nodes(root).Any(n=>n.Id=="feedback"),
                "Queue feedback must float outside the content flow");
        }
        CheckToast("First in queue");
        using(var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test"))
        using(var lease=await host.AcquireAsync("shelf.0",0,1))
        {
            var row=lease.Range.Items.Single();
            Check(lease.RouteAction(row.Key,ControllerButton.A,contextActionId:"play.next",contextActionOwnerId:row.Root.Id)==
                WidgetOperationAdmission.Enqueued,"No Play next on shelf");
            await WidgetTestHost.WaitForActionsAsync(widget);
        }
        await Act(widget,"tab.Search");
        await Act(widget,"search","Search song");
        await Wait(()=>Rows(widget)==1);
        await Row(widget,0,"play.next");
        CheckToast("Playing next");
        await Act(widget,"settings");
        await Act(widget,"prefs.storage");
        await Act(widget,"cache.clear");
        var dialog=Snapshot(widget).Root;
        Check(!Nodes(dialog).Any(n=>n.Id is "music.notice" or "setup.status") &&
            Nodes(dialog.Children[1]).Single(n=>n.Id=="settings.notice").StyleClasses.Contains("wrail-toast"),
            "Settings confirmation escaped its dialog");
        await Act(widget,"settings.close");
        Check(!Nodes(Snapshot(widget).Root).Any(n=>n.StyleClasses.Contains("wrail-toast")),"Notice replayed after closing dialog");
        await Act(widget,"tab.Library");
        await Row(widget,1,"info");
        await Act(widget,"next.detail");
        await Act(widget,"music.back");
        await Row(widget,2,"play.next");
        await Act(widget,"tab.Now");
        Check(Rows(widget)==5 && Player(widget)==null,"Queue actions started playback or lost songs");
        await Row(widget,4,"play.next");
        Check(Rows(widget)==5 && streamCalls==0,"Move duplicated a queue entry or contacted streaming");
    }
    finally {await WidgetTestHost.DestroyAsync(widget);}
    var result=await new LibraryStore(dir).ReadAsync(null,default);
    Check(result.Queue.Select(q=>result.Songs[q.RecordingId].Tags.Title).SequenceEqual(
        new[]{"A","Shelf song","C","B","Search song"}) && result.Index==0,"Queue order after restart");
    var first=Occurrence.Create(ids[0]);
    var duplicate=Occurrence.Create(ids[0]);
    lib.ReplaceQueue([first,Occurrence.Create(ids[1]),duplicate,Occurrence.Create(ids[2])],1);
    var active=lib.CurrentId;
    lib.Shuffle();
    Check(lib.QueueSong(ids[0],true,first.Id)==first && lib.Adjacent(1)==first && lib.CurrentId==active,"Moved wrong copy");
    lib.Shuffle();
    Check(lib.Adjacent(1)==first && lib.Queue.Count==4 && lib.Queue.Contains(duplicate),"Unshuffle lost queued copy");
    lib.ReplaceQueue(Enumerable.Range(0,Library.QueueLimit).Select(_=>Occurrence.Create(ids[0])),0);
    Check(lib.QueueSong(ids[1],true)==null && lib.QueueSong(ids[0],true,lib.Queue[^1].Id)!=null &&
        lib.Queue.Count==Library.QueueLimit,"Full queue admission");
    Console.WriteLine("PASS Play next from Home, add-on shelf, search, details, library, queue, duplicate and shuffled/full queue");
}

async Task Ahead()
{
    foreach (var mode in new[]{ "skip","ended","remove","paused","disabled","clear","promotion","repeat","quality","network-switch","inactive-quality","shuffle","blocked","fallback","expiry","seek","play-next","pin-remove","panel-next","panel-dismiss" })
    {
        var folder=root.CreateSubdirectory("next-"+mode).FullName;
        bool mobile = false;
        var service=new MusicAddon(Guid.NewGuid().ToString("N"),"demo","Test","https://fixture.example",
            [new("quality","Quality","auto",["auto","low"],["Auto","Low"],"select",
                mode == "network-switch" ? "low" : mode == "inactive-quality" ? "auto" : null)],["stream","search"],[]);
        new MusicSourceStore(folder).Save([..MusicAddon.Defaults(false),service]);
        var offline=mode is "promotion" or "clear" or "ended" or "blocked" or "fallback";
        var data=new Library{Preferences=new(ArtworkMiB:0,OfflineMiB:offline?256:0,Disabled:["musicbrainz"])};
        foreach(var name in new[]{"A","B","C"})
        {
            var tags=new Tags(name,"Artist","Album",DurationMs:180000);
            var item=new AddonTrack(service,name,tags,null,null);
            data.Add(new Recording(Guid.NewGuid().ToString("N"),tags,[]){Link=TrackLink.From(item,false)});
        }
        await new LibraryStore(folder).SaveAsync(LibraryData.Snapshot(data),default);
        var second=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls=new System.Collections.Concurrent.ConcurrentQueue<string>();
        int grants=0,downloads=0;
        var bytes=File.ReadAllBytes(Wave(folder,"test"));
        var profiles = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var api=new EclipseMusic {CellularNetwork=()=>mobile, Get=async (uri,ct)=>{
            if(uri.AbsolutePath=="/search") return """{"tracks":[]}"""u8.ToArray(); // Independent visible artwork lookup.
            var code=uri.Segments.Last();
            profiles.Enqueue(uri.Query);
            calls.Enqueue(code);
            if(code=="B" && mode=="expiry" && calls.Count==2)
            {
                second.TrySetResult();
                return Encoding.UTF8.GetBytes("{\"url\":\"https://audio.example/old\",\"expiresAt\":"+
                    (DateTimeOffset.UtcNow.ToUnixTimeSeconds()+2)+"}");
            }
            if(code=="B" && mode is not ("promotion" or "ended" or "clear"))
            {
                second.TrySetResult();
                try { await release.Task.WaitAsync(ct); }
                catch(OperationCanceledException){ cancelled.TrySetResult();throw; }
            }
            return Encoding.UTF8.GetBytes("{\"url\":\"https://audio.example/"+code+"\"}");
        }};
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(folder){
            Eclipse=api,PrepareStream=(url,ct)=>{
                Interlocked.Increment(ref grants);
                return ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")));
            }},new WidgetTestHostServicesBuilder().Build());
        widget.Audio.Download=async (uri,output,progress,ct)=>{
            Interlocked.Increment(ref downloads);
            if(mode=="blocked") throw new IOException("No storage");
            if(uri.AbsolutePath=="/B")
            {
                second.TrySetResult();
                try { await release.Task.WaitAsync(ct); }
                catch(OperationCanceledException){ cancelled.TrySetResult();throw; }
            }
            await output.WriteAsync(bytes,ct);
        };
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
            await Act(widget,"tab.Library");
            if(mode=="disabled")
            {
                await Act(widget,"settings");
                await Act(widget,"source.ahead");
                await Act(widget,"settings.close");
            }
            Check(calls.IsEmpty,"Browsing started a stream");
            await Row(widget,0);
            await Wait(()=>Player(widget)!=null);
            long first=Player(widget)!.Revision;
            async Task At(long position,NativePlaybackState state=NativePlaybackState.Playing) =>
                await widget.OnNativePlaybackAsync(new("music.main",first,state,position,180000));
            if(mode=="fallback")
            {
                Check(downloads==0 && Player(widget)!.Source.Kind==MediaPlayerSourceKind.StreamReference,"Stream was not tried first");
                await At(0,NativePlaybackState.Failed);
                Check(Player(widget)?.Source.Kind==MediaPlayerSourceKind.LocalFile && downloads==1 && grants==1,"No file fallback after rejected stream");
                continue;
            }
            await At(100);
            if(offline && mode!="blocked") await Wait(()=>widget.Audio.Bytes==bytes.Length);
            if(mode=="repeat"){await Act(widget,"repeat");await Act(widget,"repeat");}
            Check(calls.SequenceEqual(["A"]),"Premature source request: "+mode);
            if(mode is "skip" or "ended") await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
            await At(mode=="ended"?89700:91000);
            if(mode is "disabled" or "repeat")
            {
                await Task.Delay(450);
                Check(calls.SequenceEqual(["A"]),"Prefetched while "+mode+": "+string.Join(",",calls));
                continue;
            }
            await second.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Check(calls.SequenceEqual(["A","B"]) && grants==1 && Player(widget)?.Revision==first,"Exceeded one-ahead scope: "+mode);
            if (mode is "network-switch" or "inactive-quality")
            {
                if (mode=="network-switch") mobile = true;
                else
                {
                    await Act(widget,"settings");
                    await Act(widget,"configure."+service.Key);
                    await Act(widget,"option."+service.Key+".0.cell.1");
                    await Act(widget,"settings.close");
                }
                release.TrySetResult();
                await At(180000,NativePlaybackState.Ended);
                Check(Player(widget)!=null && grants==2, mode+" did not start the next song");
                if (mobile)
                    Check(profiles.SequenceEqual(["?quality=auto","?quality=auto","?quality=low"]),
                        "Prepared wired delivery leaked into cellular playback: "+string.Join(",",profiles));
                else
                    Check(profiles.SequenceEqual(["?quality=auto","?quality=auto"]) && cancelled.Task.IsCompleted==false,
                        "Editing an inactive option discarded a valid pending delivery");
                Console.WriteLine("PASS one-ahead "+mode);
                continue;
            }
            if(mode=="expiry")
            {
                release.TrySetResult();
                await At(180000,NativePlaybackState.Ended);
                Check(calls.SequenceEqual(["A","B","B"]) && Player(widget)!=null,"Expired preparation was not renewed");
                continue;
            }
            if (mode is "pin-remove" or "panel-next" or "panel-dismiss")
            {
                var isDock = mode != "pin-remove";
                var select = new ControllerInputEvent(ControllerButton.View, ControllerEventPhase.Pressed,
                    ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: 1)
                    { IsPinnedLayoutSelected = true, PinnedLayoutId = "music.upcoming", IsDockPanel = isDock };
                Check(await widget.OnControllerInputAsync(select), "Up next selection declined");
                ViewNode[] Upcoming() => Nodes(Snapshot(widget).PinnedLayouts.Single(p => p.Id == "music.upcoming").Root!)
                    .Where(n => n.ActionId?.StartsWith("pin.play.") == true).ToArray();
                var rows = Upcoming();
                Check(rows.Length == 2 && calls.SequenceEqual(["A", "B"]) && !cancelled.Task.IsCompleted,
                    "Opening the preview interfered with pending preparation");
                var currentId = rows[0].ActionId!["pin.play.".Length..];
                var laterId = rows[1].ActionId!["pin.play.".Length..];
                if (mode == "panel-dismiss")
                {
                    Check(await widget.OnControllerInputAsync(select with
                    {
                        IsPinnedLayoutSelected = false, PinnedLayoutId = null, IsDockPanel = false
                    }), "Dock dismissal declined");
                    release.TrySetResult();
                    await At(180000, NativePlaybackState.Ended);
                    Check(calls.SequenceEqual(["A", "B"]) && grants == 2 && !cancelled.Task.IsCompleted &&
                        Nodes(Snapshot(widget).Root).Any(n => n.Id == "song.name" && n.Text == "B"),
                        "Dismissal lost or duplicated the pending neighbor");
                }
                else
                {
                    await Act(widget, isDock ? "pin.next." + laterId : "pin.remove." + currentId);
                    await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    await Wait(() => calls.Count >= 3);
                    Check(Upcoming().First().Id == rows[1].Id && calls.SequenceEqual(["A", "B", "C"]) &&
                        Player(widget)?.Revision == first, "Preview edit did not replace exactly the pending neighbor");
                    if (!isDock) await Act(widget, "pin.play." + currentId);
                    Check(Player(widget)?.Revision == first, "A stale preview gesture restarted the removed neighbor");
                    await At(180000, NativePlaybackState.Ended);
                    Check(Nodes(Snapshot(widget).Root).Any(n => n.Id == "song.name" && n.Text == "C") &&
                        calls.Count == 3 && grants == 2, "Automatic advance did not reuse the new neighbor");
                }
                Console.WriteLine("PASS one-ahead " + mode);
                continue;
            }
            if(mode=="play-next")
            {
                await Row(widget,2,"play.next");
                await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await Wait(()=>calls.Count==3);
                Check(calls.SequenceEqual(["A","B","C"]) && Player(widget)?.Revision==first,"Play next did not replace pending preparation");
                await At(180000,NativePlaybackState.Ended);
                Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="song.name" && n.Text=="C") && calls.Count==3,"Play next did not reuse prepared song");
                continue;
            }
            if(mode=="seek") await At(5000);
            else if(mode=="paused") await At(92000,NativePlaybackState.Paused);
            else if(mode=="remove"){await Act(widget,"tab.Now");await Row(widget,1,"remove");}
            else if(mode=="quality")
            {
                await Act(widget,"settings");await Act(widget,"configure."+service.Key);
                await Act(widget,"option."+service.Key+".0.default.1");
            }
            else if(mode=="clear")
            {
                await Act(widget,"settings"); await Act(widget,"prefs.storage");
                await Act(widget,"audio.clear"); await Act(widget,"audio.confirm"); await Act(widget,"settings.close");
            }
            else if(mode=="shuffle")
            {
                await Act(widget,"shuffle");
                await Act(widget,"stop");
            }
            else if(mode=="blocked")
            {
                Check(Player(widget)?.Revision==first && widget.Audio.Bytes==0,"Cache failure stopped playback");
                await Act(widget,"stop");
            }
            else if(mode=="ended")
            {
                release.TrySetResult();
                await Wait(()=>widget.Audio.Bytes==2*bytes.Length);
                await At(180000,NativePlaybackState.Ended);
                Check(Player(widget)?.Source.Kind==MediaPlayerSourceKind.LocalFile && grants==1 && downloads==2,"Did not use prepared audio");
            }
            else
            {
                var snapshot=Snapshot(widget);
                var next=snapshot.QuickActions.Single(a=>a.TrayOffer?.Id=="next");
                var moving=WidgetTestHost.InvokeTrayActionAsync(widget,snapshot,next).AsTask();
                if(mode=="skip")
                {
                    await Task.Delay(80);
                    var waiting=Snapshot(widget);
                    Check(waiting.PinnedLayouts.Count==4 && waiting.PinnedLayouts.All(p=>
                        Nodes(p.Root!).Any(n=>n.Id==p.Id+".loading") &&
                        Nodes(p.Root!).All(n=>n.MediaPlayer==null && n.PlaybackBinding==null && n.ActionId!="stop")) &&
                        Nodes(waiting.Root).All(n=>n.Id!="stop") &&
                        OffersStop(waiting),
                        "Pending skip retired a pin, exposed a cancel control or kept a stale player");
                    release.TrySetResult();
                }
                Check((await moving.WaitAsync(TimeSpan.FromSeconds(3))).Handled,"Skipped gesture lost");
                Check(Player(widget)?.Source.Kind==MediaPlayerSourceKind.StreamReference && grants==2,"Did not stream immediately");
                await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Paused);
                if(mode=="promotion")
                {
                    await widget.OnNativePlaybackAsync(new("music.main",Player(widget)!.Revision,NativePlaybackState.Playing,0,180000));
                    release.TrySetResult();
                    await Wait(()=>widget.Audio.Bytes==2*bytes.Length);
                    Check(downloads==2,"Partial copy was restarted");
                }
            }
            if(mode is "skip" or "promotion" or "ended")
                Check(calls.SequenceEqual(["A","B"]),"Duplicate lookup: "+mode);
            else
            {
                await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
                release.TrySetResult();
                if(mode=="clear") Check(widget.Audio.Bytes==0,"Late copy returned");
            }
            Console.WriteLine("PASS one-ahead "+mode);
        }
        finally {release.TrySetResult();await WidgetTestHost.DestroyAsync(widget);}
        if(mode=="disabled") Check(!(await new LibraryStore(folder).ReadAsync(null,default)).Preferences.PrepareNext,"Setting did not persist");
    }
    Console.WriteLine("PASS one-ahead setting, selection, promotion, offline and cancellation");
}

async Task DecoderAlternatives()
{
    foreach (var scenario in new[] { "paused", "manual", "next", "local-first", "remote-first" })
    {
        var db = root.CreateSubdirectory("decoder-" + scenario).FullName;
        var mixed = scenario is "local-first" or "remote-first";
        var addon = new MusicAddon(Guid.NewGuid().ToString("N"),"example","Remote",
            "https://audio.example",[],["search","stream"],[]);
        if (mixed)
        {
            var defaults = MusicAddon.Defaults(false);
            new MusicSourceStore(db).Save(scenario=="remote-first" ? [addon,..defaults] : [..defaults,addon]);
        }
        foreach (var name in new[] { "A", "B1", "B2", "C" }) Wave(db,name);
        var files = (await LocalMusic.ScanAsync(db,default)).Files.ToDictionary(f=>Path.GetFileNameWithoutExtension(f.Name));
        var data = new Library{Preferences=new(ArtworkMiB:0,Disabled:["musicbrainz"],PrepareNext:false)};
        foreach (var name in new[] { "A", "B", "C" })
        {
            var tags = new Tags(name,"Fixture","",DurationMs:1000);
            MusicFile[] sources = name!="B" ? [files[name]] : mixed ? [files["B1"]] : [files["B1"],files["B2"]];
            var song = new Recording(Guid.NewGuid().ToString("N"),tags,sources,scenario=="manual" && name=="B" ? sources[0].Id : null);
            if (mixed && name=="B") song = song with { Link=TrackLink.From(new(addon,"id",tags,null,null),false) };
            data.Add(song);
        }
        await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(data),default);
        int streams = 0;
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse=new(){Get=(uri,_)=>{
            if (uri.AbsolutePath!="/stream/id") throw new InvalidOperationException("Unexpected network lookup");
            Interlocked.Increment(ref streams);
            return Task.FromResult<ReadOnlyMemory<byte>>("""{"url":"https://audio.example/demo.wav"}"""u8.ToArray());
        }}, PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N"))) },
            new WidgetTestHostServicesBuilder().Build());
        string? Title() => Nodes(Snapshot(widget).Root).Single(n=>n.Id=="song.name").Text;
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
            await Act(widget,"tab.Library");
            await Row(widget,scenario=="next" ? 0 : 1);
            await Wait(()=>Player(widget)!=null);
            if (scenario=="next")
            {
                await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
                await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
                await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Ended,1000);
            }
            var original = Player(widget)!;
            Check(Title()=="B" && (scenario=="remote-first" ? streams==1 : original.Source.Location==files["B1"].Path),
                scenario + " wrong first source");
            if (scenario=="paused") await Observe(widget,original.Revision,NativePlaybackState.Paused,400);
            await Observe(widget,original.Revision,NativePlaybackState.Failed,scenario=="paused" ? 400 : 0);
            if (scenario=="manual")
            {
                Check(Player(widget)==null && Title()=="B","Manual local choice was ignored");
                continue;
            }
            if (scenario=="remote-first")
            {
                Check(streams==2 && Player(widget)?.Source.Kind==MediaPlayerSourceKind.StreamReference,"Expected one renewal");
                await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Failed);
            }
            var alternate = Player(widget);
            Check(Title()=="B" && alternate!=null && (scenario=="local-first"
                    ? alternate.Source.Kind==MediaPlayerSourceKind.StreamReference && streams==1
                    : alternate.Source.Location==files[scenario=="remote-first" ? "B1" : "B2"].Path),
                scenario + " lost another eligible source on decoder failure");
            if (scenario=="paused")
                Check(alternate!.Options is { AutoPlay:false, StartPositionMilliseconds:400 },"Paused fallback lost position or resumed");
            await Observe(widget,original.Revision,NativePlaybackState.Failed);
            Check(Player(widget)?.Revision==alternate!.Revision,"Stale failure displaced alternate");
            await Observe(widget,alternate!.Revision,NativePlaybackState.Failed);
            if (scenario=="local-first")
            {
                Check(streams==2 && Player(widget)?.Source.Kind==MediaPlayerSourceKind.StreamReference,
                    "Local failure consumed the remote renewal");
                await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Failed);
            }
            if (scenario=="next")
                Check(Title()=="C" && Player(widget)?.Source.Location==files["C"].Path,"Hidden advance did not skip after exhaustion");
            else
                Check(Title()=="B" && Player(widget)==null && (!mixed || streams<=2),scenario+" retried exhausted choices or skipped an explicit song");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    Console.WriteLine("PASS decoder alternatives, local and add-on order, pause, hidden advance, manual choice, stale failure and exhaustion");
}

async Task FailedQueueStep()
{
    var folder=root.CreateSubdirectory("failed-step").FullName;
    var svc=new MusicAddon(Guid.NewGuid().ToString("N"),"fixture","Queue","https://fixture.example",[],["stream","search"],[]);
    new MusicSourceStore(folder).Save([..MusicAddon.Defaults(false),svc]);
    var library=new Library{Preferences=new(ArtworkMiB:0,Disabled:["musicbrainz"])};
    foreach(var name in new[]{"A","B","C"})
    {
        var tags=new Tags(name,"Artist","Album",DurationMs:90000);
        var item=new AddonTrack(svc,name,tags,null,null);
        library.Add(new Recording(Guid.NewGuid().ToString("N"),tags,[]){Link=TrackLink.From(item,false)});
    }
    await new LibraryStore(folder).SaveAsync(LibraryData.Snapshot(library),default);
    var notices=new System.Collections.Concurrent.ConcurrentQueue<WidgetNotificationCommand>();
    bool failAll=false, decoder=false, hang=false;
    var editStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var editReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    bool editDuringFailure = false;
    async Task<ReadOnlyMemory<byte>> FailAfterEdit(CancellationToken token)
    {
        editStarted.TrySetResult();
        await editReleased.Task.WaitAsync(token);
        throw new IOException();
    }
    var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task<ReadOnlyMemory<byte>> Slow(CancellationToken token)
    {
        pending.TrySetResult();
        try { await Task.Delay(System.Threading.Timeout.Infinite,token); }
        finally { cancelled.TrySetResult(); }
        throw new IOException();
    }
    var api=new EclipseMusic{Get=(uri,ct)=> editDuringFailure && uri.AbsolutePath=="/stream/B" ? FailAfterEdit(ct) :
        hang && uri.AbsolutePath=="/stream/B" ? Slow(ct) :
        failAll || uri.AbsolutePath=="/stream/B" && !decoder ? throw new IOException() :
        uri.AbsolutePath=="/search" ? Task.FromResult<ReadOnlyMemory<byte>>("""{"tracks":[{"id":"X","title":"Extra","artist":"Artist","durationMs":90000}]}"""u8.ToArray()) :
        Task.FromResult<ReadOnlyMemory<byte>>("""{"url":"https://fixture.example/test.wav"}"""u8.ToArray())};
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(folder){ Eclipse=api,
        PrepareStream=(_,ct)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")))
    },new WidgetTestHostServicesBuilder().WithHandler(WidgetNotificationCapabilities.Publish,(command,_)=>{
        notices.Enqueue(command);
        return ValueTask.FromResult(new WidgetNotificationReceipt(true));
    }).Build());
    string? Title()=>Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id=="song.name")?.Text;
    async Task Step(string id)
    {
        var frame=Snapshot(widget);
        var offer=frame.QuickActions.FirstOrDefault(a=>a.TrayOffer?.Id==id);
        Check(offer!=null,"Missing dock "+id+" on "+Nodes(frame.Root).First(n=>n.Id=="song.name").Text);
        await WidgetTestHost.InvokeTrayActionAsync(widget,frame,offer!);
    }
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
        await Act(widget,"tab.Library");
        await Row(widget,0);
        await Wait(()=>Player(widget)!=null);
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
        var activeRevision = Player(widget)!.Revision;
        var initial=Snapshot(widget);
        var more=Nodes(initial.Root).Single(n=>n.Id=="current.more");
        Check(more.IsCommandMenu==true && more.AccessibilityLabel=="More options" &&
            more.SelectOptions.Select(o=>o.Label).SequenceEqual(["Track information","Add to playlist","Go to album","Go to artist","Stop playback"]) &&
            !Nodes(initial.Root).Any(n=>n.Id is "stop" or "current.info"),"Unexpected player commands");
        await Row(widget,2,"info");
        await Act(widget,"current.add");
        await Act(widget,"playlist.new","From player");
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="details.title" && n.Text=="C") && Player(widget)?.Revision==activeRevision,
            "Adding playing A changed the details of C or replaced its player");
        await Act(widget,"music.back");
        await Act(widget,"current.info");
        Check(!Nodes(Snapshot(widget).Root).Any(n=>n.Id is "play.detail" or "resume.detail"),"Duplicate transport in Info");
        await Act(widget,"play.detail");
        Check(Player(widget)?.Revision==activeRevision,"Stale Play restarted the current track");
        Check(Snapshot(widget).QuickActions.Any(a=>a.TrayOffer?.Id=="next"),"Detail play discarded the queue");
        await Act(widget,"music.back");
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
        await Step("next");
        Check(Title()=="C" && Player(widget)!=null,"Background Next did not skip B");
        Check(!Nodes(Snapshot(widget).Root).Single(n=>n.Id=="current.more").SelectOptions.SequenceEqual(more.SelectOptions),
            "A stale open menu would remain actionable after Next");
        await Wait(()=>notices.Any(n=>n.Notification is {CategoryId:"playback-errors",Retention:WidgetNotificationRetention.BannerOnly} note &&
            note.Body.Contains("B ·") && !note.Body.Contains("https")));
        await Step("previous");
        Check(Title()=="A" && Player(widget)!=null,"Previous skipped B in the wrong direction");
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Ended);
        Check(Title()=="C" && Player(widget)!=null,"Hidden automatic advance stopped at B");
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Act(widget,"tab.Library");
        await Row(widget,1);
        await Wait(()=>Title()=="B" && Nodes(Snapshot(widget).Root).Any(n=>n.Id=="feedback"));
        Check(Player(widget)==null,"Direct selection skipped B");
        await Act(widget,"play.current");
        await Wait(()=>Title()=="B" && Nodes(Snapshot(widget).Root).Any(n=>n.Id=="feedback"));
        Check(Player(widget)==null,"Manual Retry skipped B");
        var failed=Snapshot(widget);
        Check(failed.PinnedLayouts.Count==4 && failed.PinnedLayouts.All(p=>
            Nodes(p.Root!).All(n=>n.MediaPlayer==null && n.PlaybackBinding==null) &&
            Nodes(p.Root!).Any(n=>n.Id==p.Id+".prev") && Nodes(p.Root!).Any(n=>n.Id==p.Id+".next")),
            "Failed song retired the open panel or retained stale player bindings");
        await Step("previous");
        Check(Player(widget)!=null,"Previous failed to return to A");
        await Act(widget,"next");
        await Wait(()=>Player(widget)!=null && Title()=="C");
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="music.notice"),"No visible skip toast");
        decoder=true;
        await Step("previous");
        Check(Title()=="B" && Player(widget)!=null,"No decoding fixture");
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Failed);
        Check(Title()=="B" && Player(widget)!=null,"Did not try renewal before skipping");
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Failed);
        Check(Player(widget)!=null && Title()=="A","Lost direction through decoder renewal");
        decoder=false;
        await Act(widget,"repeat"); // All
        failAll=true;
        await Step("next").WaitAsync(TimeSpan.FromSeconds(6));
        Check(Title()=="A" && Player(widget)==null && Nodes(Snapshot(widget).Root).Any(n=>n.Id=="feedback"),
            "Unplayable repeat-all queue did not stop after one pass");
        failAll=false;
        await Act(widget,"repeat"); // One
        await Act(widget,"repeat"); // Off
        await Step("next");
        Check(Player(widget)!=null && Title()=="C","Next failed to pass B");
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Act(widget,"stop");
        Check(Snapshot(widget).QuickActions.All(a=>a.TrayOffer==null) && Snapshot(widget).PinnedLayouts.Count==0,"Stop left an action or pin active");
        await Act(widget,"tab.Search");
        await Act(widget,"search","Extra");
        await Wait(()=>Rows(widget)>0);
        await Row(widget,0);
        await Wait(()=>Player(widget)!=null);
        await Act(widget,"tab.Now");
        Check(Rows(widget)==4 && Snapshot(widget).QuickActions.Any(a=>a.TrayOffer?.Id=="previous"),
            "Provider search lost the previous queue");
        await Step("previous");
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="song.name" && n.Text=="C"),"Wrong search return track");
        await Act(widget,"tab.Library");
        await Row(widget,0);
        await Wait(()=>Title()=="A" && Player(widget)!=null);
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
        hang=true;
        var move=Observe(widget,Player(widget)!.Revision,NativePlaybackState.Ended).AsTask();
        await pending.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Act(widget,"stop");
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await move.WaitAsync(TimeSpan.FromSeconds(3));
        Check(Player(widget)==null && Snapshot(widget).PinnedLayouts.Count==0 && Title()!="C",
            "Stop allowed a delayed skip to continue playback");
        // A new Play next should replace the original destination even if
        // resolution of the unavailable song has already started.
        hang=false;
        await Row(widget,0);
        await Wait(()=>Title()=="A" && Player(widget)!=null);
        var ended = Player(widget)!.Revision;
        await Observe(widget,ended,NativePlaybackState.Playing);
        editDuringFailure = true;
        var advancing = Observe(widget,ended,NativePlaybackState.Ended).AsTask();
        await editStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Row(widget,0,"play.next");
        editReleased.TrySetResult();
        await advancing.WaitAsync(TimeSpan.FromSeconds(5));
        Check(Title()=="A" && Player(widget) is { } updated && updated.Revision > ended,
            "Unavailability ignored a Play next edit during source resolution");
        var afterEdit = Player(widget)!.Revision;
        await Observe(widget,ended,NativePlaybackState.Failed);
        Check(Player(widget)?.Revision==afterEdit,"A stale failure skipped the inserted recording");
        await Act(widget,"stop");
        editDuringFailure=false;
        hang=true;
        if (args.Contains("--walk-delay"))
        {
            await Row(widget,0);
            await Wait(()=>Title()=="A" && Player(widget)!=null);
            await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
            var elapsed=Stopwatch.StartNew();
            await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Ended).AsTask().WaitAsync(TimeSpan.FromSeconds(23));
            Check(Title()=="C" && Player(widget)!=null,"A timed-out song stalled automatic advance");
            Console.WriteLine($"PASS stalled B followed by C in {elapsed.ElapsedMilliseconds} ms");
        }
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var stored=await new LibraryStore(folder).ReadAsync(null,default);
    Check(stored.Songs[stored.Playlists.Single(p=>p.Name=="From player").Entries.Single()].Tags.Title=="A",
        "Player menu added the browsed track instead of the playing one");
    Console.WriteLine("PASS player commands, hidden advance, both directions, toast, banner, direct selection, Retry, decoder failure, bounded repeat and Stop");
}

async Task AddonPlayback(bool longWait)
{
    if (!OperatingSystem.IsWindows()) return;
    var db=root.CreateSubdirectory("parallel").FullName;
    MusicAddon Service(string name) => new(Guid.NewGuid().ToString("N"),name,name,
        "https://"+name+".example",[],["stream","search"],[]);
    var first=Service("first");
    var second=Service("second");
    var third=Service("third");
    var saved=new MusicSourceStore(db);
    var state=new Library {Preferences=new(ArtworkMiB:0,Disabled:["musicbrainz"])};
    var song=new Recording(Guid.NewGuid().ToString("N"),new Tags("Song","Artist","Edition",DurationMs:90000),[]);
    state.Add(song);
    var file=new LibraryStore(db);
    await file.SaveAsync(LibraryData.Snapshot(state),default);
    var server=new PlaybackServer { Mode=longWait?"slow":"race" };
    await using var http=new WidgetRail.RemoteMediaTransport.PublicMediaClient(server,new(){ OverallTimeout=TimeSpan.FromSeconds(60) });
    var api=new EclipseMusic { Transport=http };
    var prepared=new System.Collections.Concurrent.ConcurrentQueue<string>();
    async Task<MusicLibraryWidget> Open(params MusicAddon[] sources)
    {
        saved.Save([..MusicAddon.Defaults(false),..sources]);
        var w=WidgetTestHost.Attach(new MusicLibraryWidget(db) {
            Eclipse=api, PrepareStream=(url,ct)=>{
                prepared.Enqueue(new Uri(url).Host);
                return ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")));
            }
        },new WidgetTestHostServicesBuilder().Build());
        await WidgetTestHost.InitializeAsync(w);
        await WidgetTestHost.SetLifecycleStateAsync(w,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(w).Root).All(n=>n.Id!="opening"));
        await Act(w,"settings");
        await Act(w,longWait?"source.wait.120":"source.wait.5");
        await Act(w,"settings.close");
        await Act(w,"tab.Library");
        await Row(w,0);
        return w;
    }
    var widget=longWait?await Open(first):await Open(first,second,third);
    string? Problem()=>Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id=="feedback")?.Text;
    try
    {
        if (longWait)
        {
            var watch=Stopwatch.StartNew();
            using var deadline=new CancellationTokenSource(99000);
            while(Player(widget)==null && Problem()==null) await Task.Delay(200,deadline.Token);
            Check(Player(widget)!=null && server.Streams==2 && prepared.Count==1,"Long preparation lost: "+Problem());
            Console.WriteLine($"PASS delayed HTTP 503, 30s wait, FLAC delivery link ready in {watch.ElapsedMilliseconds} ms");
            return;
        }
        await Wait(()=>Player(widget)!=null);
        await server.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(prepared.SequenceEqual(["second.example"]) && server.Streams==2 && !server.Third,"Waited for first or launched an unnecessary third");
        // The first lookup was canceled, not exhausted. If the winning link
        // expires, the slower provider must still be eligible for recovery.
        server.Mode="expired";
        var initial=Player(widget)!;
        await Observe(widget,initial.Revision,NativePlaybackState.Paused,400);
        await Observe(widget,initial.Revision,NativePlaybackState.Failed,400);
        Check(Player(widget) is { Options: { AutoPlay:false, StartPositionMilliseconds:400 } } resumed &&
            resumed.Revision!=initial.Revision && prepared.SequenceEqual(["second.example","first.example"]),
            "Paused stream expiry lost an eligible earlier provider: "+Problem());
        await Act(widget,"stop");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Check((await file.ReadAsync(null,default)).Preferences.SourceSeconds==5,"Lost time limit on restart");

    async Task DecoderRecovery(bool manual)
    {
        api.Forget();
        server.Mode = "race";
        server.Streams = 0;
        prepared.Clear();
        state.Songs[song.Id] = manual
            ? song with { Link = TrackLink.From(new(second,"demo",song.Tags,null,null),true) }
            : song;
        await file.SaveAsync(LibraryData.Snapshot(state),default);
        widget=await Open(first,second);
        try
        {
            await Wait(()=>Player(widget)!=null);
            var firstRevision=Player(widget)!.Revision;
            await Observe(widget,firstRevision,NativePlaybackState.Playing,350);
            await Observe(widget,firstRevision,NativePlaybackState.Failed,400);
            Check(Player(widget) is { Options: {AutoPlay:true, StartPositionMilliseconds:400} } &&
                prepared.SequenceEqual(["second.example","second.example"]),"Missing one renewal of the winning link");
            var renewed=Player(widget)!.Revision;
            server.Mode="expired";
            await Observe(widget,renewed,NativePlaybackState.Failed,400);
            if (manual)
                Check(Player(widget)==null && prepared.Count==2 && server.Streams==2 && Problem()!=null,
                    "A manually selected source fell back to another provider");
            else
            {
                Check(Player(widget) is { Options: {AutoPlay:true, StartPositionMilliseconds:400} } &&
                    prepared.SequenceEqual(["second.example","second.example","first.example"]),
                    "A bad replacement stream suppressed the remaining provider");
                var final=Player(widget)!.Revision;
                await Observe(widget,renewed,NativePlaybackState.Failed);
                Check(Player(widget)?.Revision==final,"Obsolete decoder failure displaced current playback");
                var calls=server.Streams;
                await Observe(widget,final,NativePlaybackState.Failed);
                Check(Player(widget)==null && server.Streams==calls && Problem()!=null,"Exhausted providers looped");
            }
        }
        finally
        {
            await WidgetTestHost.DestroyAsync(widget);
            state.Songs[song.Id]=song;
        }
    }
    await DecoderRecovery(manual:true);
    await DecoderRecovery(manual:false);

    async Task Case(string mode,params MusicAddon[] providers)
    {
        api.Forget();
        server.Mode=mode;
        server.Streams=0;
        prepared.Clear();
        await file.SaveAsync(LibraryData.Snapshot(state),default);
        var watch=Stopwatch.StartNew();
        widget=await Open(providers);
        try
        {
            await Wait(()=>Player(widget)!=null || Problem()!=null);
            if(mode=="hang")
                Check(Player(widget)==null && Problem()?.Contains("5 seconds")==true && Problem()!.Contains("first") &&
                    Problem()!.Contains("second") && !Problem()!.Contains("third") && watch.Elapsed.TotalSeconds is >=4.9 and <7 &&
                    server.Streams==2,"Expected one bounded shared deadline: "+Problem());
            else if(mode=="no-audio")
                Check(Player(widget)==null && Problem()?.Contains("matched this song but returned no playable audio")==true &&
                    !Problem()!.Contains("private") && prepared.IsEmpty && server.Streams==1 &&
                    Nodes(Snapshot(widget).Root).Any(n=>n.Id=="continue" && n.Text=="Retry"),
                    "A matched song without playable audio should not prompt for match review: "+Problem());
            else if(mode=="gateway")
                Check(Player(widget)==null && Problem()?.Contains("playback link (HTTP 502)")==true &&
                    !Problem()!.Contains("private") && prepared.IsEmpty && server.Streams==1,
                    "Gateway failure mislabeled as player failure or retried: "+Problem());
            else if(mode=="already-refused")
            {
                Check(server.Streams==2 && prepared.Single()=="second.example","First provider did not refuse before playback");
                server.Mode="expired";
                await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Failed,400);
                Check(server.Streams==3 && Player(widget)==null && Problem()!=null,
                    "Expiry retried an add-on which had already refused the song");
            }
            else if(mode=="lookup-busy")
                Check(Problem()?.Contains("search right now (HTTP 503)")==true && server.Streams==0 && prepared.IsEmpty &&
                    !Problem()!.Contains("private"),"A failed catalogue request claimed it was preparing audio: "+Problem());
            else if(mode=="denied")
                Check(Problem()?.Contains("first refused the search")==true && server.Streams==0,"Unhelpful provider refusal: "+Problem());
            else
                Check(Player(widget)!=null && prepared.Count==1 && (!mode.Equals("fallback") || prepared.Single()=="second.example"),"Expected one winner: "+mode);
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    await Case("hang",first,second,third);
    await Case("denied",first);
    await Case("lookup-busy",Service("catalogue"));
    await Case("no-audio",first);
    await Case("gateway",first);
    await Case("already-refused",first,second);
    await Case("gateway-fallback",first,second);
    Check(prepared.Single()=="second.example","A stream refusal prevented the second add-on from winning");
    await Case("fallback",first,second);
    await Case("tie",first,second);
    await Case("disabled",first with {Enabled=false},second);
    Check(server.Streams==1 && prepared.Single()=="second.example","Disabled provider participated");
    foreach (var end in new[] {"change","stop","destroy"})
    {
        api.Forget();
        server.Mode="hang";
        server.Streams=0;
        prepared.Clear();
        var cancelled=server.CancelCount;
        await file.SaveAsync(LibraryData.Snapshot(state),default);
        widget=await Open(first,second);
        try
        {
            await Wait(()=>server.Streams==2);
            if(end=="change")
            {
                await Act(widget,"settings");
                await Act(widget,"configure."+first.Key);
                await Act(widget,"toggle."+first.Key);
                await Act(widget,"settings.close");
            }
            if(end=="stop") await Act(widget,"stop");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        await Wait(()=>server.CancelCount>=cancelled+2);
        Check(prepared.IsEmpty,"Cancelled provider committed playback");
    }
    server.Mode="preparing";
    server.Streams=0;
    api.Forget();
    var item=new AddonTrack(first,"demo",song.Tags,null,null);
    var waiting=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var resolving=api.ResolveUriAsync(item,default,()=>waiting.TrySetResult());
    await waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));
    Check((await api.BrowseAsync(first,"unrelated",default)).Length==1,"Song preparation blocked the entire service");
    await resolving.WaitAsync(TimeSpan.FromSeconds(3));
    Check(server.Streams==2,"Did not retry a preparing stream");
    server.Mode="limited";
    try { await api.ResolveUriAsync(item,default); throw new Exception("Expected rate limit"); }
    catch(WidgetRail.RemoteMediaTransport.PublicMediaException ex) when (ex.StatusCode==System.Net.HttpStatusCode.TooManyRequests) { }
    Check(api.Cooldowns.Waiting("first.example") && !api.Cooldowns.Waiting("second.example") && server.Streams==3,"Lost actual throttle");
    Console.WriteLine("PASS parallel add-ons, winner cancellation, deadline, restart, 403, fallback, tie, disabled, 503 and 429 isolation");
}

async Task MixedCoverPressure()
{
    var db = root.CreateSubdirectory("mixed-covers").FullName;
    var provider = new MusicAddon(Guid.NewGuid().ToString("N"),"editions","Editions",
        "https://provider.example",[],["search"],[]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),provider]);
    var store = new LibraryStore(db);
    var data = new Library { Preferences = new(MemoryMiB:0,ArtworkMiB:32,Disabled:["musicbrainz"]) };
    // Two tracks on each clean and explicit edition, sharing the album name and artist.
    const int editions = 36;
    var entries = Enumerable.Range(0,editions*2).Select(i =>
        new TransferTrack("song"+i,"Title"+i.ToString("D3"),"Artist","Release"+(i/4),181000)).ToArray();
    var imported = PlaylistImport.FromService(MusicTransfer.YouTube,
        new MusicTransfer("account","test","Collection",entries),data,_=>true);
    int Number(Recording song) => int.Parse(song.Tags.Title[5..]);
    foreach (var song in imported.Tracks)
        data.Add(song with { Explicit = Number(song)/2%2==1 });
    data.Playlists.Add(new(Guid.NewGuid().ToString("N"),"Collection",[..data.Songs.Keys,..data.Songs.Keys]));
    await store.SaveAsync(LibraryData.Snapshot(data),default);
    var hits = new System.Collections.Concurrent.ConcurrentQueue<string>();
    Task<ReadOnlyMemory<byte>> Respond(Uri uri,CancellationToken token)
    {
        hits.Enqueue(uri.AbsolutePath);
        if(uri.AbsolutePath=="/search")
        {
            var query = Uri.UnescapeDataString(uri.Query);
            int i = int.Parse(query.Substring(query.IndexOf("Title",StringComparison.Ordinal)+5,3));
            string flag = i/2%2==1 ? "true" : "false";
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(
                $$"""{"tracks":[{"id":"song{{i}}","title":"{{entries[i].Title}}","album":"{{entries[i].Album}}","artist":"Artist","duration":181,"explicit":{{flag}},"isrc":"USABC23{{i:D5}}","artworkURL":"https://images.example/cover/{{i/2}}"}]}"""));
        }
        if(!uri.AbsolutePath.StartsWith("/cover/")) throw new IOException();
        // As in CoverDiskPolicy, these are encoded storage markers, not decoder fixtures.
        var bytes = new byte[1048576];
        bytes[0]=bytes[2]=bytes[^2]=255; bytes[1]=216; bytes[^1]=217;
        bytes[32] = byte.Parse(uri.Segments[^1]);
        return Task.FromResult<ReadOnlyMemory<byte>>(bytes);
    }
    async Task Fill(string label, int expectedCovers, bool expand = false)
    {
        hits.Clear();
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db){Eclipse=new(){Get=Respond}},new WidgetTestHostServicesBuilder().Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            bool Has(string id)=>Nodes(Snapshot(widget).Root).Any(n=>n.Id==id);
            await Wait(()=>!Has("opening"));
            await Act(widget,"settings");
            if (expand)
            {
                await Act(widget,"prefs.storage");
                await Act(widget,"disk.128");
                await Act(widget,"settings.back");
            }
            await Act(widget,"prefs.details");
            await Act(widget,"enrich.missing");
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (!Has("enrich.report")) await Task.Delay(50,deadline.Token);
        }
        finally {await WidgetTestHost.DestroyAsync(widget);}
        var recovered = await store.ReadAsync(null,default);
        var retained = Directory.GetFiles(Path.Combine(db,"covers"),"*.art");
        Console.WriteLine($"{label}: {hits.Count(p=>p=="/search")} searches, {hits.Count(p=>p.StartsWith("/cover/"))} images, {retained.Length} MiB");
        Check(retained.Length==expectedCovers && recovered.Songs.Count==entries.Length &&
            recovered.Songs.Values.All(s=>s.Tags.Isrc!=null && s.Details?.Image!=null) &&
            hits.All(p=>p=="/search" || p.StartsWith("/cover/")), "Quota, metadata or unexpected request");
        foreach(var song in recovered.Songs.Values)
        {
            var path=Path.Combine(db,"covers",song.Details!.Image+".art");
            if(!File.Exists(path)) continue;
            using var stream=File.OpenRead(path);
            stream.Position=32;
            Check(stream.ReadByte()==Number(song)/2,"A cover crossed editions");
        }
    }
    await Fill("Initial fill",30);
    Check(hits.Count==entries.Length+editions,"Duplicate cover fetch");
    await Fill("Restart with full cache",30);
    Check(hits.IsEmpty,"Fill cycled through previously evicted covers");
    await Fill("Increased limit",editions,expand:true);
    Check(hits.Count==12 && hits.Count(p=>p.StartsWith("/cover/"))==6,"Expected only six evicted covers to be retrieved");
    var first = (await store.ReadAsync(null,default)).Songs.Values.Single(s=>Number(s)==0);
    File.Delete(Path.Combine(db,"covers",first.Details!.Image+".art"));
    await Fill("One lost cover",editions);
    Check(hits.Count==2 && hits.Contains("/cover/0"),"Missing cover caused unrelated reads");
    await Fill("Warm restart",editions);
    Check(hits.IsEmpty,"Freshly recovered covers refetched");
    Console.WriteLine("PASS mixed-edition fill, restart and disk pressure");
}

async Task CoverDiskPolicy()
{
    var directory=root.CreateSubdirectory("cover-disk").FullName;
    var folder=Directory.CreateDirectory(Path.Combine(directory,"covers")).FullName;
    var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
    var personal=Path.Combine(folder,"leave.tmp");
    await File.WriteAllTextAsync(temp,"interrupted");
    await File.WriteAllTextAsync(personal,"unowned");
    File.SetLastWriteTimeUtc(temp,DateTime.UtcNow.AddDays(-2));
    string provider=Guid.NewGuid().ToString("N");
    var cache=new SavedArtwork(directory);
    cache.Open(2);
    var bytes=new byte[420000];
    bytes[0]=bytes[2]=bytes[^2]=255; bytes[1]=216; bytes[^1]=217;
    var ids=new List<string>();
    for(byte i=0;i<3;i++)
    {
        bytes[1024]=i;
        var next=await cache.PutAsync(provider,new(WidgetArtworkContentType.Jpeg,bytes),cache.Generation,default);
        ids.Add(next ?? throw new Exception("Missing fixture"));
        var old=DateTime.UtcNow.AddDays(-4+i);
        File.SetLastWriteTimeUtc(Path.Combine(folder,next+".art"),old);
        File.SetLastAccessTimeUtc(Path.Combine(folder,next+".art"),old);
    }
    string PathOf(int i)=>Path.Combine(folder,ids[i]+".art");
    var reopen=new SavedArtwork(directory);
    reopen.Open(2);
    var written=File.GetLastWriteTimeUtc(PathOf(0));
    Check(await reopen.ReadAsync(ids[0],default)!=null,"Initial cover unreadable");
    var again=new SavedArtwork(directory);
    again.Open(1);
    Check(again.Contains(ids[0]) && !again.Contains(ids[1]) && again.Contains(ids[2]),
        "Reopening evicted the most recently viewed cover");
    Check(File.GetLastWriteTimeUtc(PathOf(0))==written,"Reading changed the cover content stamp");
    Check(!File.Exists(temp) && File.Exists(personal),"Interrupted write cleanup crossed ownership");
    File.Delete(PathOf(2));
    Check(await again.ReadAsync(ids[2],default)==null && again.Bytes==bytes.Length && again.Contains(ids[0]),
        "Missing file invalidated unrelated artwork");
    Console.WriteLine("PASS warm cover survives restart and quota shrink, interrupted and missing files isolated");
}

async Task EmbeddedCovers()
{
    // Place a complete picture beyond the 64 KiB scan using a padded description.
    // Neither metadata-only pass may allocate a copy or consume the audio body.
    foreach (var flac in new[] { true, false })
    foreach (int padding in new[] { 0, AudioTags.MetadataBytes })
    {
        var picture = FixtureCover();
        var description = Enumerable.Repeat((byte)'a',padding).ToArray();
        byte[] Integer(int value) => [(byte)(value>>24),(byte)(value>>16),(byte)(value>>8),(byte)value];
        byte[] tag;
        if (flac)
        {
            byte[] block = [.. Integer(3), .. Integer(9), .. "image/png"u8, .. Integer(padding), .. description,
                .. Integer(96), .. Integer(96), .. Integer(32), .. Integer(0), .. Integer(picture.Length), .. picture];
            tag = [.. "fLaC"u8, 0,0,0,34, .. new byte[34], 134, .. Integer(block.Length)[1..], .. block];
        }
        else
        {
            byte[] content = [0,.. "image/png"u8,0,3,.. description,0,..picture];
            int size = content.Length+10;
            tag = [.. "ID3"u8,3,0,0,(byte)(size>>21),(byte)(size>>14 & 127),(byte)(size>>7 & 127),(byte)(size & 127),
                .. "APIC"u8,.. Integer(content.Length),0,0,..content];
        }
        var name = flac ? "Test.flac" : "Test.mp3";
        using var input = new MemoryStream(tag);
        var metadata = await AudioTags.ReadAsync(input,name,false,default);
        Check(metadata.Tags.HasArt && metadata.Cover==null && input.Position == Math.Min(tag.Length,AudioTags.MetadataBytes),
            "Picture demand lost or scan read beyond metadata budget: "+name);
        input.Position=0;
        var full=await AudioTags.ReadAsync(input,name,true,default);
        Check(full.Cover!=null && full.Cover.Bytes.Span.SequenceEqual(picture),"Complete cover unreadable: "+name);
        // The same partial header without a backing payload cannot be resolved.
        Check(!AudioTags.Decode(tag.AsSpan(0,Math.Min(tag.Length-1,AudioTags.MetadataBytes)),name,false).Tags.HasArt,
            "Truncated picture hid fallback: "+name);
        tag[^picture.Length]=0;
        var damaged=AudioTags.Decode(tag,name,true);
        Check(!damaged.Tags.HasArt && damaged.Cover==null,"Malformed embedded cover admitted: "+name);
    }
    Console.WriteLine("PASS bounded MP3 and FLAC scans, lazy demand past 64 KiB, invalid and truncated pictures");
}

async Task CacheIntegrity()
{
    var directory=root.CreateSubdirectory("cover-integrity").FullName;
    var cache=new SavedArtwork(directory);
    cache.Open(1);
    string provider=Guid.NewGuid().ToString("N");
    var bytes=new byte[600000];
    bytes[0]=bytes[2]=bytes[^2]=255; bytes[1]=216; bytes[^1]=217;
    var first=new WidgetEncodedArtwork(WidgetArtworkContentType.Jpeg,bytes);
    string key=await cache.PutAsync(provider,first,cache.Generation,default) ?? throw new InvalidOperationException("Failed save");
    // Refresh may download the same cover before the UI has tried to read it.
    // An index hit alone must not report a successful repair.
    var original = Path.Combine(directory, "covers", key + ".art");
    var damaged = first.Bytes.ToArray();
    damaged[42] ^= 1;
    foreach (var replacement in new[] { damaged, damaged[..80], Array.Empty<byte>() })
    {
        if (replacement.Length == 0) File.Delete(original);
        else File.WriteAllBytes(original, replacement);
        Check(await cache.PutAsync(provider, first, cache.Generation, default) == key &&
            File.Exists(original) && File.ReadAllBytes(original).AsSpan().SequenceEqual(first.Bytes.Span) &&
            cache.Bytes == first.Bytes.Length, "Refresh claimed success with missing or damaged cached artwork");
    }
    var stamp = File.GetLastWriteTimeUtc(original);
    await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => cache.PutAsync(provider, first, cache.Generation, default)));
    Check(File.GetLastWriteTimeUtc(original) == stamp && cache.Bytes == first.Bytes.Length,
        "Unchanged cover refresh must not replace or double-count a good file");
    byte[] noImage = [.. "RIFF"u8, 12,0,0,0, .. "WEBP"u8, .. "JUNK"u8, 0,0,0,0];
    Check(await cache.PutAsync(provider,new(WidgetArtworkContentType.WebP,noImage),cache.Generation,default)==null &&
        cache.Bytes==bytes.Length && cache.Contains(key), "WebP with no image payload admitted to disk");
    foreach (var invalid in new[] {noImage, FixtureCover()[..28], bytes[..128]})
    {
        var source = new EclipseMusic { Get=(_,_)=>Task.FromResult<ReadOnlyMemory<byte>>(invalid) };
        Check(await source.ArtworkAsync("https://fixture.example/cover",default)==null,
            "Undeliverable cover escaped into a row or pin");
    }
    Check(await cache.PutAsync(provider,first,cache.Generation,default)==key && cache.Bytes==bytes.Length,"Duplicate retained twice");
    bytes[1024]=9;
    var second=new WidgetEncodedArtwork(WidgetArtworkContentType.Jpeg,bytes);
    var updated=await cache.PutAsync(provider,second,cache.Generation,default);
    Check(updated!=null && updated!=key && !cache.Contains(key) && cache.Bytes==bytes.Length,"Disk limit exceeded");
    File.WriteAllBytes(Path.Combine(directory,"covers",updated+".art"),first.Bytes.ToArray());
    Check(await cache.ReadAsync(updated!,default)==null && cache.Bytes==0,"Corrupt bytes returned");
    var epoch=cache.Generation;
    cache.Configure(1,clear:true);
    Check(await cache.PutAsync(provider,first,epoch,default)==null && cache.Bytes==0,"Late image reappeared");
    var other=Guid.NewGuid().ToString("N");
    cache.Configure(32);
    await cache.PutAsync(provider,first,cache.Generation,default);
    var retained=await cache.PutAsync(other,first,cache.Generation,default);
    cache.Configure(32,removeScope:provider);
    Check(cache.Bytes==bytes.Length && cache.Contains(retained!) && !cache.Contains(key),"Cross-account artwork");
    var pause=new ProviderCooldowns();
    pause.Load(directory);
    pause.Record("example.org",TimeSpan.FromSeconds(60));
    var again=new ProviderCooldowns();
    again.Load(directory);
    Check(again.Waiting("example.org") && !again.Waiting("other.example.org"),"Retry-After lost across restart");
    var hold=new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
    var running=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var client=new EclipseMusic {Get=(_,ct)=>{running.TrySetResult();return hold.Task;}};
    var request=client.ArtworkAsync("https://files.example/img",default);
    await running.Task.WaitAsync(TimeSpan.FromSeconds(3));
    client.ClearResponses();
    hold.SetResult(bytes);
    Check(await request!=null,"Clear interrupted current image read");
    Check(client.CachedBytes==0,"In-flight clear refilled response cache");
    var reference=new Recording(Library.Id("one"),new("Name","Artist"),[]);
    var merge=RecordingDetails.MergeImport(reference,new("Name","Artist","Studio",DurationMs:30000));
    Check(merge.Tags.Album=="Studio" && merge.Tags.DurationMs==30000 &&
        RecordingDetails.MergeImport(merge,new("Name","Artist","Live",DurationMs:30000))==merge,
        "Refresh lost corrections or changed edition");
    Console.WriteLine("PASS artwork resize, integrity, late completions, account removal, throttle restart and metadata merge");
}

async Task LibraryWrites()
{
    var dir = root.CreateSubdirectory("writes").FullName;
    var path = Path.Combine(dir,"library.json");
    var store = new LibraryStore(dir);
    var original = new Library();
    var id = Guid.NewGuid().ToString("N");
    original.Add(new Recording(id,new Tags("A","Artist","Album"),[]));
    original.Playlists.Add(new(Guid.NewGuid().ToString("N"),"Playlist",[id,id]));
    original.QueueSong(id,true);
    await store.SaveAsync(LibraryData.Snapshot(original),default);
    var reader = new LibraryStore(dir);
    var data = await reader.ReadAsync(null,default);
    var saved = File.GetLastWriteTimeUtc(path);
    await Task.Delay(30);
    await reader.SaveAsync(LibraryData.Snapshot(data),default);
    Check(File.GetLastWriteTimeUtc(path)==saved,"Reopening an unchanged library replaced it");
    data.Favorites.Add(id);
    await reader.SaveAsync(LibraryData.Snapshot(data),default);
    Check((await new LibraryStore(dir).ReadAsync(null,default)).Favorites.Contains(id),"Favorite not saved");
    data.Playlists[0] = data.Playlists[0] with { Entries = [id] };
    await reader.SaveAsync(LibraryData.Snapshot(data),default);
    Check((await new LibraryStore(dir).ReadAsync(null,default)).Playlists.Single().Entries.Length==1,"Playlist edit lost");
    data.Positions[id] = 234;
    await reader.SaveAsync(LibraryData.Snapshot(data),default);
    Check((await new LibraryStore(dir).ReadAsync(null,default)).Positions[id]==234,"Position edit lost");
    data.Songs[id] = data.Songs[id] with { Tags = data.Songs[id].Tags with { Title="B" } };
    data.Job = new MetadataJob(MetadataMode.All,[id],Paused:true);
    if (OperatingSystem.IsWindows())
    {
        using var locked = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            await reader.SaveAsync(LibraryData.Snapshot(data),default);
            throw new InvalidOperationException("Replacement of locked file succeeded");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    await reader.SaveAsync(LibraryData.Snapshot(data),default);
    var restored = await new LibraryStore(dir).ReadAsync(null,default);
    Check(restored.Songs[id].Tags.Title=="B" && restored.Job?.Paused==true,"Failed save suppressed a retry");
    saved = File.GetLastWriteTimeUtc(path);
    await Task.Delay(30);
    await reader.SaveAsync(LibraryData.Snapshot(data),default);
    Check(File.GetLastWriteTimeUtc(path)==saved,"Recording state was rewritten without changes");
    File.Delete(path);
    await reader.SaveAsync(LibraryData.Snapshot(data),default);
    Check(File.Exists(path),"Deleted library was never written back");
    Console.WriteLine("PASS unchanged writes, favorite, playlist, position, metadata checkpoint, locked retry and deletion");
}

async Task VerifyEnrichedProcess(string directory,int count,bool offline)
{
    var path = Path.Combine(directory,"library.json");
    var saved = File.GetLastWriteTimeUtc(path);
    int calls=0;
    var elapsed=Stopwatch.StartNew();
    var api=new EclipseMusic { Get=(_,_)=>{
        Interlocked.Increment(ref calls);
        if(offline) throw new IOException("Fixture offline");
        return Task.FromResult<ReadOnlyMemory<byte>>("{}"u8.ToArray());
    }};
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(directory) { Eclipse=api },new WidgetTestHostServicesBuilder().Build());
    bool Has(string id)=>Nodes(Snapshot(widget).Root).Any(n=>n.Id==id);
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>!Has("opening"));
        long ready=elapsed.ElapsedMilliseconds;
        var state=await new LibraryStore(directory).ReadAsync(null,default);
        Check(state.Songs.Count==count && state.Songs.Values.All(s=>s.Details?.Image!=null && s.Tags.Isrc!=null),
            "Fresh process lost metadata");
        foreach(string id in state.Songs.Values.Select(s=>s.Details!.Image!).Distinct())
        {
            var image=await widget.OnResolveArtworkAsync(new(id));
            Check(image!=null && image.Bytes.Span.SequenceEqual(FixtureCover()),"Fresh process lost cover bytes");
        }
        for(int i=0;i<2;i++)
            foreach(var action in new[]{"tab.Library","filter.Albums","filter.Artists","filter.Songs","tab.Home"})
                await Act(widget,action);
        await Act(widget,"settings");
        await Act(widget,"prefs.details");
        await Act(widget,"enrich.missing");
        await Wait(()=>Has("enrich.report"));
        await Act(widget,"settings.close");
        await Task.Delay(450);
        Check(calls==0 && api.CachedBytes==0,"Fresh process contacted a provider");
        Console.WriteLine($"PASS PID={Environment.ProcessId} offline={offline} songs={count} requests={calls} ready={ready}ms total={elapsed.ElapsedMilliseconds}ms private={Process.GetCurrentProcess().PrivateMemorySize64/1048576}MiB");
    }
    finally {await WidgetTestHost.DestroyAsync(widget);}
    Check(File.GetLastWriteTimeUtc(path)==saved,"Complete metadata was rewritten during recheck or shutdown");
}

// Solid #17D79D, shared with the native --native-cover-pixels assertion.
static byte[] FixtureCover() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAGAAAABgCAYAAADimHc4AAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAADsSURBVHhe7dEhAQAgAMAwWpCeXMQBTwBuJmZuP+Zeh854A38ZEDMgZkDMgJgBMQNiBsQMiBkQMyBmQMyAmAExA2IGxAyIGRAzIGZAzICYATEDYgbEDIgZEDMgZkDMgJgBMQNiBsQMiBkQMyBmQMyAmAExA2IGxAyIGRAzIGZAzICYATEDYgbEDIgZEDMgZkDMgJgBMQNiBsQMiBkQMyBmQMyAmAExA2IGxAyIGRAzIGZAzICYATEDYgbEDIgZEDMgZkDMgJgBMQNiBsQMiBkQMyBmQMyAmAExA2IGxAyIGRAzIGZAzICYATEDYhfoN21WYe3irgAAAABJRU5ErkJggg==");

async Task RefreshJourney(int count = 253,string? fixtureDirectory=null)
{
    var db = fixtureDirectory ?? root.CreateSubdirectory("enrichment").FullName;
    var source = new MusicAddon(Guid.NewGuid().ToString("N"),"fixture","Test catalogue",
        "https://provider.example",[],["search","catalog","stream"],[]);
    new MusicSourceStore(db).Save([.. MusicAddon.Defaults(false),source]);
    var store = new LibraryStore(db);
    var data = new Library { Preferences = new(MemoryMiB:0,Disabled:["musicbrainz"]) };
    var songs = Enumerable.Range(0,count).Select(i=>new TransferTrack("s"+i,"Title "+i,"Artist","Album"+(i/64),181000)).ToArray();
    var imported = PlaylistImport.FromService(MusicTransfer.YouTube,
        new MusicTransfer("account","test","A playlist",songs),data,_=>true);
    foreach(var track in imported.Tracks) data.Add(track);
    data.Playlists.Add(new(Guid.NewGuid().ToString("N"),imported.Name,
        imported.Tracks.Select(song=>song.Id).Append(imported.Tracks[0].Id).Take(Library.Capacity).ToArray()));
    await store.SaveAsync(LibraryData.Snapshot(data),default);
    var hits=new System.Collections.Concurrent.ConcurrentQueue<string>();
    var png=FixtureCover();
    bool offline=false;
    var waitFor = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    bool hold=false;
    bool fail=false, brokenImage=false, malformedCover=false;
    async Task<ReadOnlyMemory<byte>> Respond(Uri uri,CancellationToken ct)
    {
        var path = uri.AbsolutePath;
        hits.Enqueue(path);
        if(offline || fail) throw new IOException();
        if(hold) await waitFor.Task.WaitAsync(ct);
        if(path.StartsWith("/cover"))
        {
            if (brokenImage && path=="/cover0") throw new IOException();
            if (malformedCover && path=="/cover0")
                return new byte[] { 82,73,70,70,12,0,0,0,87,69,66,80,74,85,78,75,0,0,0,0 };
            return png;
        }
        if(path=="/search")
        {
            var query=Uri.UnescapeDataString(uri.Query);
            if (query.Contains("Album") && int.TryParse(query.Split("Album")[^1],out var index))
                return Encoding.UTF8.GetBytes($$"""{"albums":[{"id":"{{index}}","title":"Album{{index}}","artist":"Artist","artworkURL":"https://images.example/cover{{index}}"}]}""");
            return Encoding.UTF8.GetBytes("""{"tracks":[{"id":"remote","title":"Unique","artist":"Fixture"}],"artists":[{"id":"artist","name":"Fixture"}]}""");
        }
        if(path.StartsWith("/album/"))
        {
            int group=int.Parse(path.Split('/')[^1]);
            var tracks=songs.Skip(group*64).Take(64).Select((s,i)=>
                $$"""{"id":"{{s.Id}}","title":"{{s.Title}}","artist":"Artist","duration":181,"isrc":"USABC23{{group*64+i:D5}}"}""");
            return Encoding.UTF8.GetBytes("{\"tracks\":["+string.Join(",",tracks)+"]}");
        }
        throw new InvalidDataException("Unexpected request");
    }
    async Task<MusicLibraryWidget> Open()
    {
        var w=WidgetTestHost.Attach(new MusicLibraryWidget(db){ Eclipse=new(){ Get=Respond } },
            new WidgetTestHostServicesBuilder().Build());
        await WidgetTestHost.InitializeAsync(w);
        await WidgetTestHost.SetLifecycleStateAsync(w,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(w).Root).All(n=>n.Id!="opening"));
        return w;
    }
    var timer=Stopwatch.StartNew();
    var widget=await Open();
    bool Has(string id)=>Nodes(Snapshot(widget).Root).Any(n=>n.Id==id);
    async Task Completed()
    {
        if (count==253) { await Wait(()=>Has("enrich.report")); return; }
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        while(!Has("enrich.report")) await Task.Delay(350,deadline.Token);
    }
    async Task Settings(string page)
    {
        await Act(widget,"settings");
        await Act(widget,page);
    }
    try
    {
        await Settings("prefs.details");
        Check(Has("enrich.missing"),"Metadata page inaccessible");
        await Act(widget,"enrich.missing");
        await Completed();
        int albums=(count+63)/64;
        Check(hits.Count(p=>p=="/search")==albums && hits.Count(p=>p.StartsWith("/album/"))==albums &&
            hits.Count(p=>p.StartsWith("/cover"))==albums && hits.Count==3*albums,
            $"Expected {albums} album searches, detail and image reads. Got {hits.Count} "+string.Join(",",hits.Take(22)));
        Console.WriteLine($"Enriched {count} songs in {timer.ElapsedMilliseconds} ms, {hits.Count} requests, {Process.GetCurrentProcess().PrivateMemorySize64/1048576} MiB private (fixture included)");
        await Act(widget,"settings.back");
        await Act(widget,"prefs.storage");
        await Act(widget,"memory.1");
        await Act(widget,"cache.clear");
        await Act(widget,"settings.close");
        Check(hits.Count==3*albums,"Clear triggered fetch");
    }
    finally {await WidgetTestHost.DestroyAsync(widget);}
    var restored=await store.ReadAsync(null,default);
    Check(restored.Preferences.MemoryMiB==1 && restored.Songs.Values.All(s=>s.Details?.Image!=null && s.Tags.Isrc!=null)
        && restored.Playlists.Single().Entries.Length==Math.Min(count+1,Library.Capacity),"Saved enrichment or duplicate row missing");
    Check(!File.ReadAllText(Path.Combine(db,"library.json")).Contains("images.example"),"URL in library");
    if (fixtureDirectory!=null)
    {
        File.WriteAllText(Path.Combine(db,"fixture.txt"),count.ToString());
        Console.WriteLine($"PASS PID={Environment.ProcessId} fixture={count} searches={hits.Count(p=>p=="/search")} albums={hits.Count(p=>p.StartsWith("/album/"))} covers={hits.Count(p=>p.StartsWith("/cover"))} streams=0");
        return;
    }
    var handle = restored.Songs.Values.First().Details!.Image!;
    hits.Clear();
    foreach(bool disconnected in new[]{true,false})
    {
        offline=disconnected;
        timer.Restart();
        widget=await Open();
        var readyMs=timer.ElapsedMilliseconds;
        try
        {
            var cover=await widget.OnResolveArtworkAsync(new(handle));
            Check(cover!=null && cover.Bytes.Span.SequenceEqual(png),"Saved image did not survive process restart");
            foreach(var action in new[]{"tab.Library","filter.Albums","filter.Artists","filter.Songs","tab.Home"})
                await Act(widget,action);
            await Settings("prefs.details");
            await Act(widget,"enrich.missing");
            await Completed();
            Console.WriteLine($"Restart offline={offline}, ready={readyMs} ms, browse+recheck={timer.ElapsedMilliseconds} ms, state={new FileInfo(Path.Combine(db,"library.json")).Length} B");
            await Act(widget,"settings.close");
            await Task.Delay(400);
            Check(hits.Count==0,"Unchanged songs fetched after restart");
        }
        finally {await WidgetTestHost.DestroyAsync(widget);}
    }
    if (count==20000) { Console.WriteLine("PASS 20k persisted, no repeat transfers"); return; }
    // Simulate an interrupted manual refresh. Resume only the last album.
    var pending=restored.Songs.Keys.ToArray();
    restored.Job=new MetadataJob(MetadataMode.All,pending,192);
    await store.SaveAsync(LibraryData.Snapshot(restored),default);
    widget=await Open();
    try
    {
        await Settings("prefs.details");
        await Completed();
        Check(hits.Count==2 && hits.Contains("/album/3"),"Restart repeated finished albums or artwork");
        await Act(widget,"enrich.auto");
        await Act(widget,"settings.close");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Check((await store.ReadAsync(null,default)).Preferences.AfterImport,"Automatic enrichment preference lost");
    hits.Clear();
    widget=await Open();
    try
    {
        await Act(widget,"tab.Search");
        await Act(widget,"source.Library");
        await Act(widget,"search","Album1");
        var section = Nodes(Snapshot(widget).Root).Single(n=>n.Id=="section").Transition;
        await Act(widget,"type.Albums");
        Check(Rows(widget)==1 && hits.IsEmpty,"Album filter or restricted search");
        await Act(widget,"type.Songs");
        Check(Rows(widget)==64,"Song filter");
        await Act(widget,"search","A playlist");
        await Act(widget,"type.Playlists");
        Check(Rows(widget)==1,"Playlist filter");
        await Act(widget,"search","Fixture");
        await Act(widget,"source."+source.Key);
        await Act(widget,"type.Artists");
        await Wait(()=>Rows(widget)==1);
        await Act(widget,"type.All");
        Check(Rows(widget)==2 && hits.Count==1,"Result type made another request");
        var filtered = Nodes(Snapshot(widget).Root).ToArray();
        Check(section != null && filtered.Single(n=>n.Id=="section").Transition==section &&
            filtered.Where(n=>n.Id.StartsWith("type.")).All(n=>n.Transition==null) &&
            filtered.Single(n=>n.Id=="type.All").IsSelected==true,"Filtering animated the search controls");
        await Settings("prefs.details");
        hold=true;
        await Act(widget,"enrich.all");
        await Wait(()=>hits.Count>1);
        await Act(widget,"enrich.pause");
        Check(Has("enrich.resume"),"Pause not available");
    }
    finally {await WidgetTestHost.DestroyAsync(widget);}
    widget=await Open();
    try
    {
        await Settings("prefs.details");
        Check(Has("enrich.resume"),"Lost paused refresh");
        await Act(widget,"enrich.resume");
        await Act(widget,"enrich.cancel");
        hold=false;
        waitFor.SetResult();
        Check(Has("enrich.missing"),"Cancel did not restore actions");
        hits.Clear();
        brokenImage=true;
        await Act(widget,"enrich.artwork");
        await Wait(()=>Has("enrich.report") || hits.Count(p=>p=="/cover0")>1);
        Check(hits.Count(p=>p=="/cover0")==1 && hits.Count==12 && await widget.OnResolveArtworkAsync(new(handle))!=null,
            "Unavailable cover fetched repeatedly or discarded good copy: "+hits.Count(p=>p=="/cover0"));
        brokenImage=false;
        hits.Clear();
        malformedCover=true;
        await Act(widget,"enrich.artwork");
        await Completed();
        await Wait(()=>Directory.GetFiles(Path.Combine(db,"covers"),"*.art").Length == 1);
        Check(hits.Count(p=>p=="/cover0")==1 && hits.Count==12 &&
              (await widget.OnResolveArtworkAsync(new(handle)))?.Bytes.Span.SequenceEqual(png)==true &&
              Directory.GetFiles(Path.Combine(db,"covers"),"*.art").Single().EndsWith(handle+".art",StringComparison.Ordinal),
              "Malformed provider reply replaced the good cached cover or retried its whole album");
        malformedCover=false;
        // The same content ID may already be indexed when Windows loses the file.
        // Repair it in Settings before any view has requested those missing bytes.
        var coverPath = Path.Combine(db, "covers", handle + ".art");
        foreach (bool deleted in new[] { false, true })
        {
            if (deleted) File.Delete(coverPath);
            else
            {
                var corrupt = png.ToArray();
                corrupt[corrupt.Length / 2] ^= 1;
                File.WriteAllBytes(coverPath, corrupt);
            }
            hits.Clear();
            await Act(widget,"enrich.artwork");
            await Completed();
            Check(hits.Count == 12 && hits.Count(p => p.StartsWith("/cover")) == 4 &&
                File.Exists(coverPath) && File.ReadAllBytes(coverPath).AsSpan().SequenceEqual(png),
                "Refresh did not restore the indexed artwork within one request per album");
            offline = true;
            Check((await widget.OnResolveArtworkAsync(new(handle)))?.Bytes.Span.SequenceEqual(png) == true &&
                hits.Count == 12, "Reading repaired artwork required another provider request");
            offline = false;
        }
        hits.Clear();
        fail=true;
        await Act(widget,"enrich.all");
        await Completed();
        Check(hits.Count==1 && await widget.OnResolveArtworkAsync(new(handle))!=null,"Outage flooded provider or lost art");
        var report=Nodes(Snapshot(widget).Root).Single(n=>n.Id=="enrich.report").Text!;
        Check(report.Contains("252 waiting for a source") && report.Contains("1 failed"),
            "Suppressed requests were reported as failures: "+report);
        await Act(widget,"settings.back");
        await Act(widget,"prefs.storage");
        await Act(widget,"cache.art");
        await Act(widget,"cache.keep");
        Check(await widget.OnResolveArtworkAsync(new(handle))!=null,"Canceled deletion lost art");
        await Act(widget,"cache.art");
        await Act(widget,"cache.confirm");
        Check(await widget.OnResolveArtworkAsync(new(handle))==null,"Clear retained files");
    }
    finally {await WidgetTestHost.DestroyAsync(widget);}
    Check((await store.ReadAsync(null,default)).Songs.Values.All(s=>s.Tags.Isrc!=null),"Clearing covers cleared tags");
    Console.WriteLine("PASS 253 songs, 254 positions, 12 requests, zero streams, offline + online restart with zero repeat reads, search and cache controls");
}

static async Task ProviderContracts()
{
    string json="";
    int count=0;
    EclipseMusic Fake()=>new(){Get=(uri,ct)=>{
        count++;
        return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(json));
    }};
    foreach(var invalid in new[]{"{}","[]","null","{", """{"name":"Unsupported","id":"test","resources":["video"]}""",
        """{"name":"Bad","id":"test","resources":["search"],"contentType":"book"}"""})
    {
        json=invalid;
        try {await Fake().InspectAsync("https://music.example/manifest.json",default);throw new Exception("Bad manifest was admitted");}
        catch(Exception e) when(e is InvalidDataException or System.Text.Json.JsonException or InvalidOperationException){}
    }
    json="""{"name":"Discover","id":"test","resources":["search"]}""";
    var discovery=await Fake().InspectAsync("https://catalog.example/manifest.json",default);
    Check(!discovery.Plays && discovery.Shelves.Length==0,"Search only");
    var source=discovery with{Resources=["search","stream","isrc","resolve"]};
    var tags=new Tags("Song","Singer","Edition",DurationMs:50000,Isrc:"USAAA2000001",Tagged:true);
    var wanted=new Recording(Guid.NewGuid().ToString("N"),tags,[]);
    json="""{"trackId":"abc"}""";
    var track=await Fake().MatchAsync(source,wanted,default);
    Check(track?.Id=="abc","ISRC lookup");
    var byCode = source with { Resources=["isrc","stream"] };
    json="""{"trackId":"rich","title":"Song","artist":"Singer","album":"Edition","durationMs":50000,"isrc":"USAAA2000001"}""";
    Check((await Fake().MatchAsync(byCode,wanted,default))?.Id=="rich","ISRC with trackId and metadata");
    json="""{"trackId":"short","title":"Song","artist":"Singer"}""";
    Check((await Fake().MatchAsync(byCode,wanted,default))?.Id=="short","Sparse corroborating ISRC evidence");
    foreach(var contradictory in new[]{
        """{"trackId":"wrong","explicit":true}""",
        """{"trackId":"wrong","artist":"Someone else"}""",
        """{"trackId":"wrong","title":"Song (Live)"}""",
        """{"trackId":"wrong","type":"album"}""",
        """{"trackId":"wrong","album":"Another edition"}""",
        """{"trackId":"wrong","duration":140}""",
        """{"trackId":"wrong","isrc":"USAAA2000002"}"""})
    {
        json=contradictory;
        Check(await Fake().MatchAsync(byCode,wanted with {Explicit=false},default)==null,"Contradictory ISRC evidence: "+json);
    }
    json="""{"item":{"id":"new","title":"Song","artist":"Singer","album":"Edition","durationMs":50000}}""";
    var byName=await Fake().MatchAsync(source,wanted with { Tags=tags with { Isrc=null } },default);
    Check(byName?.Id=="new","Resolve by full recording metadata");
    json="""{"item":{"id":"new","title":"Song (Live)","artist":"Singer","album":"Edition","durationMs":50000}}""";
    Check(await Fake().MatchAsync(source,wanted with { Tags=tags with { Isrc=null } },default)==null,"Edition mismatch");
    foreach(var bad in new[]{"""{"url":"http://unsafe.example/"}""","""{"url":"https://127.0.0.1/test"}""",
        """{"url":"https://example.org/audio.flac","expiresAt":1}""",
        """{"url":"https://example.org/video","encrypted":true}""",
        """{"url":"https://example.org/manifest.m3u8"}""",
        """{"url":"https://example.org/file","manifest":"dash"}"""})
    {
        json=bad;
        try {await Fake().ResolveAsync(track!,(_,_)=>throw new Exception("unsafe stream reached host"),default);
            throw new Exception("accepted unsafe stream");}
        catch(InvalidDataException){}
    }
    var api=Fake();
    json="""{"tracks":[{"id":"ok","artist":"Singer","title":"Song"},{"id":"..","artist":"x","title":"x"},{"id":"ok","artist":"x","title":"x"}]}""";
    Check((await api.BrowseAsync(source,"Song",default)).Length==1,"Duplicate or malformed song");
    var before=count;
    await api.BrowseAsync(source,"Song",default);
    Check(count==before,"Missing query cache");
    api.Forget();
    await api.BrowseAsync(source,"Song",default);
    Check(count==before+1,"Removed source retained search response");
    using var body=System.Text.Json.JsonDocument.Parse("""{"recordings":[{"title":"Song","length":50000,"artist-credit":[{"name":"Singer"}],"isrcs":["USAAA2000001"],"releases":[{"title":"Edition"}]}]}""");
    Check(RecordingMetadata.Enrich(body.RootElement,tags with { Isrc=null })==tags &&
        RecordingMetadata.Enrich(body.RootElement,tags with { Album="Live" })==null,"Recording enrichment overwrote trusted details");
    Console.WriteLine("PASS search-only, invalid manifests, ISRC, resolve, wrong edition, malformed or expired delivery, cache withdrawal and enrichment");
}

// Produce a disposable restart fixture through the regular import, play,
// queue and offline-save handlers. The native pass needs no credentials.
async Task PrepareOfflineJourney(string db, Playlist list)
{
    var addon = new MusicAddon(Guid.NewGuid().ToString("N"),"demo","Offline fixture",
        "https://provider.example",[],["search","stream"],[]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false),addon]);
    var payload = Encoding.UTF8.GetBytes("{\"tracks\":["+string.Join(",",Enumerable.Range(0,3).Select(i=>
        $"{{\"id\":\"track-{i}\",\"title\":\"Song {i}\",\"artist\":\"Artist\",\"album\":\"Edition 0\",\"durationMs\":181000}}"))+"]}");
    var dir=root.CreateSubdirectory("listening").FullName;
    var bytes=File.ReadAllBytes(Wave(dir,"silent"));
    const int size=16000*181;
    Array.Resize(ref bytes,size+44);
    BitConverter.GetBytes(size+36).CopyTo(bytes,4);
    BitConverter.GetBytes(size).CopyTo(bytes,40);
    int requests=0, downloads=0;
    var offline=false;
    var api=new EclipseMusic {Get=(uri,_)=>{
        Interlocked.Increment(ref requests);
        if (offline) throw new InvalidOperationException("Offline network access");
        return Task.FromResult<ReadOnlyMemory<byte>>(uri.AbsolutePath=="/search" ? payload :
            """{"url":"https://audio.example/fixture"}"""u8.ToArray());
    }};
    async Task<MusicLibraryWidget> Open()
    {
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse=api,
            PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,
                Guid.NewGuid().ToString("N"))) },new WidgetTestHostServicesBuilder().Build());
        widget.Audio.Download=async (_,output,progress,ct)=>{
            Interlocked.Increment(ref downloads);
            await output.WriteAsync(bytes,ct);
            progress(bytes.Length,bytes.Length);
        };
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
        return widget;
    }
    var widget=await Open();
    try
    {
        await Act(widget,"settings");
        await Act(widget,"source.ahead");
        await Act(widget,"prefs.storage");
        await Act(widget,"audio.256");
        await Act(widget,"settings.close");
        await Act(widget,"home.list");
        Check(Rows(widget)==253,"Did not open the imported playlist");
        await Row(widget,1);
        async Task SaveTrack(int index,int count)
        {
            await Wait(()=>Player(widget)!=null && Nodes(Snapshot(widget).Root).Any(n=>n.Id=="song.name"&&n.Text=="Song "+index));
            var player=Player(widget)!;
            Check(player.Source.Kind==MediaPlayerSourceKind.StreamReference,"Expected a stream before saving");
            await widget.OnNativePlaybackAsync(new("music.main",player.Revision,NativePlaybackState.Playing,300,181000));
            await Wait(()=>widget.Audio.Bytes==count*bytes.Length);
        }
        await SaveTrack(1,1);
        await Row(widget,0,"play.next");
        await Act(widget,"next");
        await SaveTrack(0,2);
        await Act(widget,"next");
        await SaveTrack(2,3);
        await Act(widget,"previous");
        await Wait(()=>Player(widget)?.Source.Kind==MediaPlayerSourceKind.LocalFile);
        Check(downloads==3,"Saved tracks were redownloaded");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var result=await new LibraryStore(db).ReadAsync(null,default);
    Check(result.Index==2 && result.Current?.Id==list.Entries[0] && result.Queue[3].RecordingId==list.Entries[2],
        "Queue insertion or selected occurrence lost on restart");
    offline=true;
    int before=requests;
    api.ClearResponses();
    widget=await Open();
    try
    {
        await Act(widget,"play.current");
        await Wait(()=>Player(widget)?.Source.Kind==MediaPlayerSourceKind.LocalFile);
        await Act(widget,"next");
        await Wait(()=>Player(widget)?.Source.Kind==MediaPlayerSourceKind.LocalFile &&
            Nodes(Snapshot(widget).Root).Any(n=>n.Id=="song.name"&&n.Text=="Song 2"));
        await Act(widget,"previous");
        await Wait(()=>Player(widget)?.Source.Kind==MediaPlayerSourceKind.LocalFile &&
            Nodes(Snapshot(widget).Root).Any(n=>n.Id=="song.name"&&n.Text=="Song 0"));
        Check(downloads==3 && requests==before,"Offline navigation contacted a provider");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS 253-song import, non-first playback, Play next, three downloads, restart and offline navigation");
}

async Task MixedPlaybackJourney(DirectoryInfo? native = null, byte[]? generatedAudio = null, MusicFile? archive = null)
{
    if (!OperatingSystem.IsWindows()) return;
    var staging = native ?? root;
    var wav = Wave(staging.CreateSubdirectory("mixed-audio").FullName, "Local");
    // Embed actual RIFF INFO tags so the import can match it without relying on its filename.
    using (var writer = new BinaryWriter(File.OpenWrite(wav)))
    {
        var file = writer.BaseStream;
        file.Position = file.Length;
        writer.Write("LIST"u8);
        long length = file.Position;
        writer.Write(0);
        writer.Write("INFO"u8);
        foreach (var (field, text) in new[] { ("INAM","First Light"), ("IART","Orchestra"), ("IPRD","Dawn") })
        {
            writer.Write(Encoding.ASCII.GetBytes(field));
            writer.Write(text.Length);
            writer.Write(Encoding.ASCII.GetBytes(text));
            if ((text.Length & 1) != 0) writer.Write((byte)0);
        }
        file.Position = length;
        writer.Write((int)(file.Length - length - 4));
        file.Position = 4;
        writer.Write((int)file.Length - 8);
    }
    // One second of silence encoded by Windows MediaTranscoder. A fixture with
    // a real stream lets the offline store identify the format from the bytes.
    byte[] flac = Convert.FromBase64String("ZkxhQwAAACIQABAAAAALAAANCsRA8AAArD+hd0vIgLfGewGVp1NRCKqMAwAAEgAAAAAAAAAAAAAAAAAAAAAQAIQAACggAAAAcmVmZXJlbmNlIGxpYkZMQUMgMS41LjAgMjAyNTAyMTEAAAAA//jJCACVAAAAIb3/+MkIAZIAAABNxf/4yQgCmwAAAPlN//jJCAOcAAAAlTX/+MkIBIkAAAAQWP/4yQgFjgAAAHwg//jJCAaHAAAAyKj/+MkIB4AAAACk0P/4yQgIrQAAAEJ3//jJCAmqAAAALg//+HkICgw+oAAAAOfU");
    Check(AudioTags.Decode(flac, "test", false).Tags is { Format: "FLAC", DurationMs: >= 990 and <= 1000 },
        "Missing fixture audio");
    // The real decoder needs enough time to publish its session before the
    // track ends. Use a generated 75-second test FLAC for the native scenario.
    if (generatedAudio != null)
    {
        Check(AudioTags.Decode(generatedAudio, "fixture", false).Tags is { Format: "FLAC", DurationMs: >= 74999 and <= 75000 },
            "Expected the generated 75-second FLAC");
        flac = generatedAudio;
    }
    int lengthMs = generatedAudio is null ? 1000 : 75000;
    foreach (var provider in new[] { MusicTransfer.Spotify, MusicTransfer.YouTube })
    {
        var directory = staging.CreateSubdirectory("mixed-" + provider).FullName;
        var store = new LibraryStore(directory);
        Check((await store.ReadAsync(null, default)).Songs.Count == 0, "Expected an empty library");
        var studio = new TransferTrack("studio", "Silver", "Orchestra", "Dawn", lengthMs);
        TransferTrack[] songs = [new("local", "First Light", "Orchestra", "Dawn", 1000), studio, studio,
            new("live", "Silver (Live)", "Orchestra", "Dawn", lengthMs), new("sparse", "Unknown Session"),
            ..Enumerable.Range(5,249).Select(i => new TransferTrack("track" + i, "Title " + i, "Singer", "Set " + i / 10, 180000))];
        if (archive != null)
        {
            songs[5] = songs[4];
            songs[4] = new("archive", archive.Tags.Title, archive.Tags.Artist, archive.Tags.Album, 96000);
        }
        var transfer = new MusicTransfer("fixture", "collection", "Collected", songs).Encode();
        var grant = new WidgetFileReference(Guid.NewGuid().ToString("N"), "collection-00.gz",
            "application/vnd.widgetrail.music+gzip", transfer.Length, long.MaxValue);
        var files = new WidgetTestHostServicesBuilder()
            .WithHandler(WidgetFileCapabilities.Accept, (_,_) => ValueTask.FromResult(new WidgetFileSelection([grant])))
            .WithHandler(WidgetFileCapabilities.Get, (_,_) => ValueTask.FromResult(grant))
            .WithHandler(WidgetFileCapabilities.Read, (r,_) => ValueTask.FromResult(new WidgetFileReadChunk(
                r.Offset, transfer.AsSpan((int)r.Offset,r.Count).ToArray(), r.Offset+r.Count==transfer.Length)));
        var streams = new System.Collections.Concurrent.ConcurrentQueue<string>();
        int releases = 0, grants = 0, downloads = 0, requests = 0;
        bool offline = false;
        files.WithHandler(WidgetFileCapabilities.Release, (_,_) =>
        {
            Interlocked.Increment(ref releases);
            return ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));
        });
        Task<ReadOnlyMemory<byte>> Reply(Uri uri, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref requests);
            if (offline) throw new IOException("Unexpected lookup after restart");
            var live = Uri.UnescapeDataString(uri.Query).Contains("Silver (Live)", StringComparison.Ordinal);
            string result = uri.AbsolutePath switch
            {
                "/manifest.json" => """{"id":"mixed","name":"Test audio","resources":["resolve","stream"]}""",
                "/resolve" when live => $$$"""{"item":{"id":"live","title":"Silver (Live)","artist":"Orchestra","album":"Dawn","durationMs":{{{lengthMs}}}}}""",
                "/resolve" => $$$"""{"item":{"id":"studio","title":"Silver","artist":"Orchestra","album":"Dawn","durationMs":{{{lengthMs}}}}}""",
                "/stream/studio" or "/stream/live" => """{"url":"https://delivery.invalid/file.flac"}""",
                _ => throw new IOException("Unexpected endpoint")
            };
            if (uri.AbsolutePath.StartsWith("/stream/",StringComparison.Ordinal)) streams.Enqueue(uri.AbsolutePath);
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(result));
        }
        async Task<MusicLibraryWidget> Open()
        {
            var app = WidgetTestHost.Attach(new MusicLibraryWidget(directory)
            {
                Eclipse = new() { Get = Reply },
                PrepareStream = (_,_) =>
                {
                    Interlocked.Increment(ref grants);
                    return ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference, Guid.NewGuid().ToString("N")));
                }
            }, files.Build());
            app.Audio.Download = async (_, output, progress, token) =>
            {
                Interlocked.Increment(ref downloads);
                await output.WriteAsync(flac, token);
                progress(flac.Length, flac.Length);
            };
            await WidgetTestHost.InitializeAsync(app);
            await WidgetTestHost.SetLifecycleStateAsync(app, WidgetLifecycleState.Interactive);
            await Wait(() => Nodes(Snapshot(app).Root).All(n => n.Id != "opening"));
            return app;
        }
        var widget = await Open();
        ViewNode? Node(string id) => Nodes(Snapshot(widget).Root).SingleOrDefault(n => n.Id == id);
        async Task<MediaPlayerDefinition> Expect(string title, MediaPlayerSourceKind kind)
        {
            await Wait(() => Node("song.name")?.Text == title && Player(widget) != null);
            var active = Player(widget)!;
            Check(active.Source.Kind == kind, $"{title} used {active.Source.Kind} instead of {kind}");
            var pin = Snapshot(widget).PinnedLayouts.Single(p => p.Id == "music.cover");
            Check(Nodes(pin.Root!).Any(n => n.Id == "music.cover.art" && n.Drawing != null), "Missing artwork fallback");
            return active;
        }
        async Task ConfirmSave(MediaPlayerDefinition active, int count)
        {
            Check(downloads == count - 1, "Storage started before playback");
            await widget.OnNativePlaybackAsync(new("music.main", active.Revision, NativePlaybackState.Playing, 100, lengthMs));
            await Wait(() => widget.Audio.Bytes == count * flac.Length);
            await widget.OnNativePlaybackAsync(new("music.main", active.Revision, NativePlaybackState.Paused, 350, lengthMs));
        }
        async Task Handoff(MediaPlayerDefinition active, bool favorite)
        {
            int before = requests;
            foreach (var (layout,dock) in new[] { ("music.compact",true), ("music.cover",false),
                ("music.upcoming",true), ("music.compact",false) })
            {
                var input = new ControllerInputEvent(ControllerButton.View,ControllerEventPhase.Pressed,
                    ControllerInputContext.PinnedLayoutSelection,SnapshotSequence:Snapshot(widget).Sequence)
                    { IsPinnedLayoutSelected=true, PinnedLayoutId=layout, IsDockPanel=dock };
                Check(await widget.OnControllerInputAsync(input), "Panel activation " + layout);
                var frame = Snapshot(widget);
                var panel = frame.PinnedLayouts.Single(p => p.Id == layout);
                Check((panel.Dock?.Active == true) == dock && Nodes(panel.Root!).Single(n => n.MediaPlayer != null)
                    .MediaPlayer == active, "Panel lost the active player " + layout);
                if (favorite && layout == "music.compact" && dock)
                {
                    Check(await widget.OnControllerInputAsync(new(ControllerButton.A,ControllerEventPhase.Pressed,
                        ControllerInputContext.PinnedSurface, layout+".star", ActiveInputScopeId: panel.ActiveInputScopeId,
                        SnapshotSequence: frame.Sequence) { PinnedLayoutId=layout }), "Failed to star stream");
                    await WidgetTestHost.WaitForActionsAsync(widget);
                }
                if (layout == "music.cover")
                    Check((Nodes(panel.Root!).Single(n => n.Id == "music.cover.star").IsSelected == true) == favorite,
                        "Different edition inherited the favorite or pin lost it");
                Check(await widget.OnControllerInputAsync(input with { IsPinnedLayoutSelected=false, IsDockPanel=false }),
                    "Panel release " + layout);
            }
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            await widget.OnNativePlaybackAsync(new("music.main", active.Revision, NativePlaybackState.Playing, 400, lengthMs));
            await widget.OnNativePlaybackAsync(new("music.main", active.Revision, NativePlaybackState.Paused, 450, lengthMs));
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            Check(Player(widget) == active && requests == before, "Handoff or pause/resume re-resolved a song");
        }
        string? studioPath;
        try
        {
            await Act(widget,"import",wav);
            await Wait(() => Rows(widget) == 1);
            await Act(widget,"add");
            var request = WidgetIntentRequest.Create(WidgetIntentContracts.AddressedFiles,
                MusicTransfer.Address(provider,Guid.NewGuid().ToString("N")), WidgetIntentPresentation.OpenWidget);
            Check(await widget.OnIntentAsync(request) == WidgetIntentResult.InteractionRequired &&
                releases == 1 && Rows(widget) == songs.Length, "Review lost a grant or position");
            await Act(widget,"save.import");
            Check(Rows(widget) == songs.Length && Player(widget) == null && requests == 0, "Import resolved audio");
            await Act(widget,"settings");
            if (archive != null) await Act(widget,"streaming");
            await Act(widget,"connect","https://fixture.invalid/manifest.json");
            await Wait(() => Node("approve") != null);
            await Act(widget,Node("approve")!.ActionId!);
            await Act(widget,"source.ahead");
            await Act(widget,"prefs.storage");
            await Act(widget,"audio.256");
            await Act(widget,"settings.close");
            await Row(widget,0);
            var local = await Expect("First Light", MediaPlayerSourceKind.LocalFile);
            Check(local.Source.Location == wav && streams.IsEmpty && requests == 1, "Lost the local match or fetched a remote copy");
            await Act(widget,"next");
            var remote = await Expect("Silver", MediaPlayerSourceKind.StreamReference);
            await ConfirmSave(remote,1);
            await Handoff(remote,true);
            Check(requests == 3 && Node("heart")?.IsSelected == true, "Unexpected resolution or stream star missing");
            var host = WidgetTestHost.CreatePinnedLayoutHost(widget,"library.test");
            Check(await host.SelectAsync("music.upcoming"), "Open queue pin");
            var next = Nodes((await host.ReplaceSnapshotAsync()).PinnedLayouts.Single(p => p.Id == "music.upcoming").Root!)
                .First(n => n.ActionId?.StartsWith("pin.play.", StringComparison.Ordinal) == true);
            Check(await host.RouteActionAsync(ControllerButton.A, next.Id), "Second occurrence was unavailable");
            await WidgetTestHost.WaitForActionsAsync(widget);
            Check(await host.RevokeAsync(), "Release queue pin after selecting the duplicate");
            var duplicate = await Expect("Silver", MediaPlayerSourceKind.LocalFile);
            studioPath = duplicate.Source.Location;
            Check(studioPath?.EndsWith(".flac") == true && File.ReadAllBytes(studioPath).SequenceEqual(flac) &&
                duplicate.Revision > remote.Revision && streams.Count == 1 && grants == 1 && requests == 3, "Duplicate refetched or used the wrong audio");
            await widget.OnNativePlaybackAsync(new("music.main",remote.Revision,NativePlaybackState.Ended,1000,1000));
            Check(Player(widget)?.Revision == duplicate.Revision, "Stale stream completion advanced the cached song");
            await Act(widget,"next");
            await ConfirmSave(await Expect("Silver (Live)", MediaPlayerSourceKind.StreamReference),2);
            Check(streams.SequenceEqual(["/stream/studio","/stream/live"]) && grants == 2 && downloads == 2 && requests == 5,
                "Alternate version collided with the studio recording");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        var saved = await store.ReadAsync(null, default);
        var list = saved.Playlists.Single();
        Check(saved.Songs.Count == 253 && saved.Queue.Count == 254 && saved.Queue[1].Id != saved.Queue[2].Id &&
            saved.Queue.Select(q => q.RecordingId).SequenceEqual(list.Entries) && list.Entries[1] == list.Entries[2] &&
            list.Entries[2] != list.Entries[3] && saved.Index == 3 && saved.Favorites.SetEquals([list.Entries[1]]) &&
            saved.Songs[list.Entries[archive == null ? 4 : 5]].Tags is
                { Title:"Unknown Session", Artist:"", Album:"", DurationMs:0, HasArt:false }, "Playlist or sparse metadata corrupted");
        if (archive != null)
        {
            // Equivalent to accepting the Archive recording in the source picker.
            Check(saved.Streaming, "Archive toggle was not persisted");
            saved.Import([archive]);
            saved.SelectSource(list.Entries[4], archive.Id);
            Check(saved.Selected(saved.Songs[list.Entries[4]]) == archive, "Imported recording lost the chosen source");
            await store.SaveAsync(LibraryData.Snapshot(saved), default);
        }
        offline = true;
        var before = requests;
        widget = await Open();
        try
        {
            Check(Player(widget) == null, "Restart autoplay");
            await Act(widget,"play.current");
            var live = await Expect("Silver (Live)", MediaPlayerSourceKind.LocalFile);
            Check(live.Source.Location != studioPath && live.Options.StartPositionMilliseconds == 350,
                "Cached alternate version lost position or reused the studio file");
            await Handoff(live,false);
            for (int i=0; i<2; ++i)
            {
                await Act(widget,"previous");
                var next = await Expect("Silver", MediaPlayerSourceKind.LocalFile);
                Check(next.Source.Location == studioPath, "Lost duplicate cache identity");
            }
            await Act(widget,"previous");
            Check((await Expect("First Light", MediaPlayerSourceKind.LocalFile)).Source.Location == wav &&
                requests == before && grants == 2 && downloads == 2, "Offline traversal contacted a provider");
            // Keep the local WAV selected for a real Windows player to resume.
            // The normal regression also checks the subsequent missing track.
            if (native != null)
            {
                Console.WriteLine($"Native fixture ready for {provider}, WAV followed by three cached positions");
                continue;
            }
            await Act(widget, "tab.Now");
            await Row(widget, 4);
            await Wait(() => Node("song.name")?.Text == "Unknown Session" &&
                Node("continue")?.Text is "Review matches" or "Find a source");
            Check(Player(widget) == null && requests == before && grants == 2 && downloads == 2,
                "Sparse entry borrowed a cached edition or requested an unidentified stream");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        Console.WriteLine($"PASS {provider} from empty: local WAV, 254 playlist entries, 253 recordings, " +
            $"{before} mock requests, {grants} grants, {downloads} FLAC saves, cold replay and local return with zero requests");
    }
}

async Task ImportedDiscovery(string? fixture=null, bool queueJourney=false)
{
    if (!OperatingSystem.IsWindows()) return;
    foreach (var provider in new[] { MusicTransfer.Spotify, MusicTransfer.YouTube })
    {
        var db = fixture ?? root.CreateSubdirectory("imported-" + Guid.NewGuid().ToString("N")).FullName;
        var tracks = Enumerable.Range(0,253).Select(i => new TransferTrack(
            "id" + i, "Song " + i, "Artist", "Edition " + i / 10, 181000)).ToArray();
        if (queueJourney) tracks = [.. tracks[..200], tracks[199], .. tracks[200..]];
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delay = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pauseLookup = 0;
        int lookups = 0;
        var payload = new MusicTransfer("account", "selection", "One playlist", tracks).Encode();
        var grant = new WidgetFileReference(Guid.NewGuid().ToString("N"), "collection-00.gz",
            "application/vnd.widgetrail.music+gzip", payload.Length, long.MaxValue);
        int released = 0, streams = 0, prepared = 0, offlineRequests = 0;
        var offline = false;
        var store = new LibraryStore(db);
        var registry = new MusicSourceStore(db);
        const string track = """{"id":"service-item","title":"Song 199","artist":"Artist","album":"Edition 19","duration":181}""";
        var timer = Stopwatch.StartNew();
        Task<ReadOnlyMemory<byte>> Answer(Uri uri, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (offline)
            {
                Interlocked.Increment(ref offlineRequests);
                throw new IOException();
            }
            if (Volatile.Read(ref pauseLookup) != 0 && uri.AbsolutePath == "/search")
            {
                Interlocked.Increment(ref lookups);
                waiting.TrySetResult();
                return delay.Task; // Deliberately ignore route cancellation.
            }
            var result = uri.AbsolutePath switch
            {
                "/manifest.json" when uri.Host == "catalog.example" =>
                    """{"id":"catalog","name":"Catalog","resources":["catalog"],"catalogs":[{"id":"top","type":"artist","name":"Artists"}]}""",
                "/manifest.json" => """{"id":"player","name":"Player","resources":["search","stream"]}""",
                "/catalog/top" => """{"items":[{"id":"artist","name":"Artist","type":"artist"}]}""",
                "/artist/artist" => "{\"topTracks\":[" + track + "]}",
                "/search" => "{\"tracks\":[" + track + "]}",
                _ when uri.Host == "player.example" && uri.AbsolutePath.Contains("/stream/") => Stream(),
                _ => throw new IOException("Unexpected endpoint " + uri.AbsolutePath)
            };
            return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(result));
        }
        string Stream()
        {
            Interlocked.Increment(ref streams);
            return """{"url":"https://delivery.example/audio"}""";
        }
        async Task<MusicLibraryWidget> Open()
        {
            var services = new WidgetTestHostServicesBuilder()
                .WithHandler(WidgetFileCapabilities.Accept, (_,_) => ValueTask.FromResult(new WidgetFileSelection([grant])))
                .WithHandler(WidgetFileCapabilities.Get, (_,_) => ValueTask.FromResult(grant))
                .WithHandler(WidgetFileCapabilities.Read, (r,_) => ValueTask.FromResult(new WidgetFileReadChunk(
                    r.Offset, payload.AsSpan((int)r.Offset,r.Count).ToArray(), r.Offset + r.Count == payload.Length)))
                .WithHandler(WidgetFileCapabilities.Release, (_,_) =>
                {
                    Interlocked.Increment(ref released);
                    return ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));
                });
            var instance = WidgetTestHost.Attach(new MusicLibraryWidget(db)
            {
                Eclipse = new() { Get = Answer },
                PrepareStream = (_,_) =>
                {
                    Interlocked.Increment(ref prepared);
                    return ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference, Guid.NewGuid().ToString("N")));
                }
            }, services.Build());
            await WidgetTestHost.InitializeAsync(instance);
            await WidgetTestHost.SetLifecycleStateAsync(instance, WidgetLifecycleState.Interactive);
            await Wait(() => Nodes(Snapshot(instance).Root).All(n => n.Id != "opening"));
            return instance;
        }
        var widget = await Open();
        var cold = timer.ElapsedMilliseconds;
        bool Has(string id) => Nodes(Snapshot(widget).Root).Any(n => n.Id == id);
        try
        {
            var request = WidgetIntentRequest.Create(WidgetIntentContracts.AddressedFiles,
                MusicTransfer.Address(provider, Guid.NewGuid().ToString("N")), WidgetIntentPresentation.OpenWidget);
            Check(await widget.OnIntentAsync(request) == WidgetIntentResult.InteractionRequired &&
                released == 1 && Rows(widget) == tracks.Length, "Incoming collection lost positions or a grant");
            await Act(widget,"save.import");
            Check(Rows(widget) == tracks.Length && Player(widget) == null, "Import began playback");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        var imported = await store.ReadAsync(null,default);
        var playlist = imported.Playlists.Single();
        if (fixture!=null)
        {
            await PrepareOfflineJourney(db,playlist);
            return;
        }
        var wanted = playlist.Entries[199];
        Check(imported.Songs.Count == 253 && imported.Songs.Values.All(s => s.Files.Length == 0 &&
            s.Tags.Isrc == null && s.Tags.DurationMs == 181000), "Expected metadata only");
        widget = await Open();
        var closed = false;
        try
        {
            await Act(widget,"settings");
            foreach (var source in new[] {"catalog", "player"})
            {
                await Act(widget, "connect", "https://" + source + ".example/manifest.json");
                await Wait(() => Has("approve"));
                await Act(widget, Nodes(Snapshot(widget).Root).Single(n => n.Id == "approve").ActionId!);
            }
            await Act(widget, "settings.close");
            if (queueJourney)
            {
                await Act(widget, "tab.Library");
                await Act(widget, "filter.Playlists");
                await Row(widget, 0);
                Check(Rows(widget) == 254 && playlist.Entries[199] == playlist.Entries[200], "Duplicate import lost a position");
                await Row(widget, 199);
                await Wait(() => Player(widget) != null);
                long initial = Player(widget)!.Revision;
                async Task<ViewNode> SelectPreview(bool dock)
                {
                    var input = new ControllerInputEvent(ControllerButton.View, ControllerEventPhase.Pressed,
                        ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: 1)
                        { IsPinnedLayoutSelected = true, PinnedLayoutId = "music.upcoming", IsDockPanel = dock };
                    Check(await widget.OnControllerInputAsync(input), "Selection was not admitted");
                    var layout = Snapshot(widget).PinnedLayouts.Single(p => p.Id == "music.upcoming");
                    Check(layout.Dock?.Active == dock, "Wrong preview surface");
                    var rows = Nodes(layout.Root!).Where(n => n.ActionId?.StartsWith("pin.play.") == true).ToArray();
                    Check(rows.Length == 10, "Wrong preview window");
                    return rows[0];
                }
                var pinned = await SelectPreview(false);
                var dock = await SelectPreview(true);
                Check(pinned.Id == dock.Id && pinned.ActionId != dock.ActionId, "Selection reused command authority");
                await Act(widget, "tab.Search");
                Volatile.Write(ref pauseLookup, 1);
                await Act(widget, "search", "Interruption");
                await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
                try
                {
                    await Act(widget, "tab.Home");
                    await Act(widget, pinned.ActionId!);
                    Check(Player(widget)?.Revision == initial, "Retired pin changed playback");
                    Volatile.Write(ref pauseLookup, 0);
                    await Act(widget, dock.ActionId!);
                    await Wait(() => Player(widget)?.Revision > initial);
                    await Act(widget, "tab.Now");
                    Check(Rows(widget) == tracks.Length, "Returning to the queue lost occurrences");
                }
                finally { delay.TrySetResult(Encoding.UTF8.GetBytes("""{"tracks":[]}""")); }
                await WidgetTestHost.DestroyAsync(widget);
                closed = true;
                var saved = await store.ReadAsync(null, default);
                Check(saved.Queue[200].Id == saved.CurrentId && saved.Queue[199].Id != saved.CurrentId &&
                    lookups == 1 && streams == 2 && prepared == 2, "Stale reply replaced the selected occurrence or duplicated work");
                Console.WriteLine($"PASS {provider} duplicate import, pin, dock, interrupted lookup and queue return, streams={streams}, prepares={prepared}");
                continue;
            }
            await Act(widget, "tab.Discover");
            await Wait(() => Has("shelf.0"));
            using (var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test"))
            using (var rows = await host.AcquireAsync("shelf.0",0,1))
            {
                Check(rows.RouteAction(rows.Range.Items.Single().Key, ControllerButton.A) == WidgetOperationAdmission.Enqueued,
                    "Artist row not actionable");
                await WidgetTestHost.WaitForActionsAsync(widget);
            }
            await Wait(() => Has("music.list.Collection"));
            Check(streams == 0 && prepared == 0, "Browsing resolved streams");
            await Row(widget,0);
            await Wait(() => Player(widget) != null);
            var revision = Player(widget)!.Revision;
            await widget.OnNativePlaybackAsync(new("music.main",revision,NativePlaybackState.Paused,34700,181000));
            await Act(widget,"favorite.current");
            var sources = registry.Load();
            await Act(widget,"settings");
            await Act(widget,"configure." + sources[4].Key);
            await Act(widget,"raise." + sources[4].Key);
            Check(registry.Load()[3].Key == sources[4].Key, "New order was not saved");
            await Act(widget,"settings.back");
            await Act(widget,"configure." + sources[3].Key);
            await Act(widget,"remove." + sources[3].Key);
            await Act(widget,"remove.confirm." + sources[3].Key);
            await Act(widget,"settings.close");
            Check(Player(widget)?.Revision == revision && prepared == 1 && streams == 1,
                "Removing the catalogue interrupted the independent player");
        }
        finally { if (!closed) await WidgetTestHost.DestroyAsync(widget); }
        var prior = await store.ReadAsync(null,default);
        Check(prior.Songs.Count == 253 && prior.Current?.Id == wanted && prior.Favorites.Contains(wanted) &&
            prior.PositionMs == 34700 && registry.Load().Length == 4, "Lost identity, favorite or position after removal");
        offline = true;
        timer.Restart();
        widget = await Open();
        var warm = timer.ElapsedMilliseconds;
        try
        {
            Check(Player(widget) == null && streams == 1, "Offline restart autoplay");
            await Act(widget,"play.current");
            await Wait(() => Volatile.Read(ref offlineRequests) > 0 &&
                Nodes(Snapshot(widget).Root).Any(n => n.Id == "continue" && n.Text == "Retry"));
            Check(Player(widget) == null && prepared == 1, "Unavailable audio prepared a player");
            offline = false;
            await Act(widget,"play.current");
            await Wait(() => Player(widget) != null);
            Check(Player(widget)!.Options.StartPositionMilliseconds == 34700 && streams == 2 && prepared == 2,
                "Retry lost the saved position or prepared more than once");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
        var final = await store.ReadAsync(null,default);
        var list = final.Playlists.Single();
        Check(final.Songs.Count == 253 && list.Id == playlist.Id && list.Entries.SequenceEqual(playlist.Entries) &&
            final.Favorites.Contains(wanted) && final.CurrentId == prior.CurrentId && prior.Queue.SequenceEqual(final.Queue),
            "Reconnection changed the playlist or queue occurrence");
        Console.WriteLine($"PASS {provider} import 253, catalog to player, source removal, offline restart and resume " +
            $"cold={cold}ms warm={warm}ms private={Process.GetCurrentProcess().PrivateMemorySize64/1048576}MiB dynamic={System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported}");
    }
}

async Task InvalidReplyRetry()
{
    if (!OperatingSystem.IsWindows()) return;
    var db = root.CreateSubdirectory("invalid-replies").FullName;
    var provider = new MusicAddon(Guid.NewGuid().ToString("N"), "discovery", "Discovery",
        "https://catalog.example", [], ["catalog","search"],
        [new("working","First","track",1), new("broken","Second","track",2)]);
    new MusicSourceStore(db).Save([..MusicAddon.Defaults(false), provider]);
    int working = 0, broken = 0, searches = 0;
    const string page = """{"items":[{"id":"one","title":"One","artist":"Singer"}]}""";
    var eclipse = new EclipseMusic { Get = (uri, _) =>
    {
        if (uri.AbsolutePath == "/catalog/working") Interlocked.Increment(ref working);
        var response = uri.AbsolutePath switch
        {
            "/catalog/working" => page,
            "/catalog/broken" => Interlocked.Increment(ref broken) switch
            {
                1 => """{"items":{}}""",
                2 => "<temporary failure>",
                _ => page
            },
            "/search" => Interlocked.Increment(ref searches) == 1 ? "{" : """{"tracks":[{"id":"two","title":"Two","artist":"Singer"}]}""",
            _ => throw new InvalidOperationException("Unexpected request")
        };
        return Task.FromResult<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(response));
    }};
    var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db) { Eclipse = eclipse }, new WidgetTestHostServicesBuilder().Build());
    bool Has(string id) => Nodes(Snapshot(widget).Root).Any(n => n.Id == id);
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(() => Has("shelf.0") && Has("shelf.1.more"));
        Check(eclipse.CachedBytes == Encoding.UTF8.GetByteCount(page), "Invalid catalogue bytes retained");
        for (int attempt = 2; attempt <= 3; attempt++)
        {
            await Act(widget, "shelf.more." + Library.Id(provider.Key,"broken"));
            await Wait(() => Has("shelf.1.more") || Has("shelf.1"));
            Check(working == 1 && broken == attempt && Has("shelf.0"), $"Retry recycled an invalid reply or refetched the working shelf ({working}/{broken})");
        }
        Check(Has("shelf.1"), "The repaired shelf is still missing");
        await Act(widget, "tab.Search");
        await Act(widget, "search", "Two");
        await Wait(() => !Has("loading.matches"));
        Check(searches == 1 && Has("retry.search"), "Invalid JSON must offer Retry");
        await Act(widget, "retry.search");
        await Wait(() => !Has("loading.matches"));
        Check(searches == 2 && Rows(widget) == 1 && !Has("retry.search"), "Retry reused invalid JSON");
        await Act(widget, "tab.Home");
        await Wait(() => Has("shelf.0") && Has("shelf.1"));
        Check(working == 1 && broken == 3, "Search recovery evicted a valid reply");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS malformed replies retry independently, valid catalogue pages remain cached");
}

async Task ConnectedMusic()
{
    if (!OperatingSystem.IsWindows()) return;
    const string token = "privateTokenNeverPersistInPlaintext";
    const string track = """{"id":"abc","title":"One","artist":"Artist","album":"Album","duration":181,"artworkURL":"https://example.org/a.jpg","explicit":false}""";
    const string catalog = """{"name":"Discovery","id":"recommend","resources":["catalog"],"catalogs":[{"id":"top","name":"Top songs","type":"track"},{"id":"new","type":"artist","name":"Artists"}]}""";
    const string service = """{"name":"Playback","id":"listen","resources":["stream","search","isrc","settings"],"settings":[{"key":"quality","type":"select","label":"Quality","perNetwork":true,"default":"auto","options":[{"value":"auto","label":"Automatic"},{"value":"high","label":"High"}]}]}""";
    var db = root.CreateSubdirectory("connected").FullName;
    var started = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var source = new MusicSourceStore(db);
    bool offline = false;
    int attempts = 0;
    // This fixture exercises the fallback after the first provider fails.
    // Both searches can run concurrently and reach Stream in either order.
    var firstFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    bool onCellular = false;
    var eclipse = new EclipseMusic { CellularNetwork = () => onCellular, Get = async (uri,ct) =>
    {
        ct.ThrowIfCancellationRequested();
        if (offline) throw new IOException();
        var path = uri.AbsolutePath;
        if (uri.Host == "second.example" && path.Contains("/stream/"))
            await firstFailed.Task.WaitAsync(TimeSpan.FromSeconds(3),ct);
        var response = path switch
        {
            _ when path.EndsWith("manifest.json") => uri.Host == "catalog.example" ? catalog : service,
            _ when path.Contains("catalog/top") => "{\"items\":[" +track+"]}",
            _ when path.Contains("catalog/new") && ++attempts == 1 => throw new IOException(),
            _ when path.Contains("catalog/new") => """{"items":[{"id":"band","name":"Artist","type":"artist"}]}""",
            _ when path.Contains("artist/band") => "{\"topTracks\":[" +track+"]}",
            _ when path.Contains("/search") => "{\"tracks\":["+track+"]}",
            _ when path.Contains("/stream/") => Stream(),
            _ => throw new IOException()
        };
        return Encoding.UTF8.GetBytes(response);
        string Stream()
        {
            started.Enqueue(uri.Host);
            if(uri.Host=="first.example")
            {
                firstFailed.TrySetResult();
                throw new IOException();
            }
            return """{"url":"https://example.org/song?session=neverSaveStreamSecrets"}""";
        }
    }};
    async Task<MusicLibraryWidget> Open()
    {
        var widget = WidgetTestHost.Attach(new MusicLibraryWidget(db)
        {
            Eclipse = eclipse,
            PrepareStream = (url,ct) => ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference, Guid.NewGuid().ToString("N")))
        }, new WidgetTestHostServicesBuilder().Build());
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
        return widget;
    }
    var reference = new AddonTrack(MusicAddon.Defaults(false)[0],"id1",
        new("Song","Singer","Release",DurationMs:30000,Isrc:"USABC2300001",Tagged:true),null,null,Explicit:false);
    var alias = reference with { Id="id2" };
    Check(EclipseMusic.UniqueRecording([alias,reference])==reference &&
        EclipseMusic.UniqueRecording([reference,alias with { Explicit=true }])==null &&
        EclipseMusic.UniqueRecording([reference,alias with { Tags=reference.Tags with { DurationMs=30100 } }])==null &&
        EclipseMusic.UniqueRecording([reference,alias with { Tags=reference.Tags with { Isrc=null } }])==null &&
        EclipseMusic.UniqueRecording([reference,alias with { Tags=reference.Tags with { Album="Different edition" } }])==null,
        "Delivery aliases must agree on the same edition, duration, explicit flag and recording code");
    var legacy=new Library { Streaming=true };
    await new LibraryStore(db).SaveAsync(LibraryData.Snapshot(legacy),default);
    var widget = await Open();
    bool Has(string id) => Nodes(Snapshot(widget).Root).Any(n=>n.Id==id);
    try
    {
        await Act(widget,"settings");
        foreach(var domain in new[]{"catalog","first","second"})
        {
            await Act(widget,"connect","https://"+domain+".example/"+token+"/manifest.json");
            await Wait(()=>Has("approve"));
            Check(!Encoding.UTF8.GetString(SnapshotJson.Serialize(Snapshot(widget))).Contains(token),"Secret in preview");
            var approve = Nodes(Snapshot(widget).Root).Single(n=>n.Id=="approve");
            await Act(widget,approve.ActionId!);
        }
        await Act(widget,"settings.close");
        var installed = source.Load();
        Check(installed.Single(a=>a.Key=="archive").Enabled && installed.Take(3).All(a=>a.Native),"Archive preference changed or secretly enabled an online provider");
        Check(installed.Length == 6 && !Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(db,"sources.dat"))).Contains(token),"Unprotected sources");
        await Act(widget,"tab.Discover");
        await Wait(()=>Has("shelf.0") && Has("shelf.1.more"));
        Check(started.IsEmpty && attempts == 1,"Eager stream or repeated failed shelf");
        var chart = installed[3];
        await Act(widget,"shelf.more."+Library.Id(chart.Key,"new"));
        await Wait(()=>Has("shelf.1"));
        Check(attempts==2 && started.IsEmpty,"Failed row retry");
        await Act(widget,"shelf.home."+Library.Id(chart.Key,"top"));
        await Act(widget,"tab.Home");
        await Wait(()=>Has("shelf.0"));
        await Act(widget,"tab.Discover");
        await Wait(()=>Has("shelf.1"));
        using(var artistHost=WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test"))
        using(var artistLease=await artistHost.AcquireAsync("shelf.1",0,1))
        {
            var artist=artistLease.Range.Items.Single();
            Check(artistLease.RouteAction(artist.Key,ControllerButton.A)==WidgetOperationAdmission.Enqueued,"Artist admission");
            await WidgetTestHost.WaitForActionsAsync(widget);
        }
        await Wait(()=>Has("music.list.Collection"));
        Check(started.IsEmpty,"Artist details prepared audio");
        await Row(widget,0);
        await Wait(()=>Player(widget)!=null);
        Check(started.SequenceEqual(new[]{"first.example","second.example"}),"Saved order / fallback");
        var beforeStar = Player(widget);
        async Task CheckRemoteFavorite(bool expected)
        {
            using var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test");
            using var lease = await host.AcquireAsync("music.list.Collection",0,1);
            var tile = lease.Range.Items.Single().Root;
            Check(tile.ContextActions.Any(command => command.ActionId == (expected ? "unfavorite" : "favorite")) &&
                Nodes(tile).Any(n=>n.Id.EndsWith(".star")) == expected,
                "Provider result lost its favorite command or star beside the cover");
            Check(Player(widget)==beforeStar && started.Count == 2, "Toggling a favorite replaced playback");
        }
        await CheckRemoteFavorite(false);
        await Row(widget,0,"favorite");
        await CheckRemoteFavorite(true);
        await Row(widget,0,"unfavorite");
        await CheckRemoteFavorite(false);
        await Act(widget,"favorite.current");
        await CheckRemoteFavorite(true);
        await Act(widget,"tab.Now");
        await Act(widget,"queue.save","Saved playlist");
        await Act(widget,"settings");
        var second=installed[5];
        await Act(widget,"configure."+second.Key);
        Check(Has("option."+second.Key+".0.cell"),"Cellular preference");
        await Act(widget,"option."+second.Key+".0.default.1");
        Check(source.Load().Last().Options[0] is {Value:"high",Cellular:"auto"},"Network-specific choice failed");
        Check(Has("prefs.navigation") && Has("settings.back") && Has("prefs.close"),"Settings header lacks a return path");
        onCellular=false;
        await Act(widget,"settings.back");
        string ShownQuality() => Nodes(Snapshot(widget).Root).Single(n=>n.Id=="provider."+second.Key+".value").Text!;
        Check(ShownQuality().Contains("High") && Has("prefs.storage.value") && Has("prefs.details.value") &&
              Has("order.home") && !Has("prefs.navigation"), "Current order, network quality or storage is missing");
        onCellular=true;
        Check(ShownQuality().Contains("Automatic") && ShownQuality().Contains("Cellular"), "Cellular quality missing");
        onCellular=false;
        await Act(widget,"prefs.details");
        string[] MetadataSequence() => Nodes(Snapshot(widget).Root).Where(n=>n.Id.StartsWith("enrich.toggle.",StringComparison.Ordinal)).Select(n=>n.Id).ToArray();
        var beforeOrder=MetadataSequence();
        Check(beforeOrder.Contains("enrich.toggle."+second.Key) && beforeOrder.Contains("enrich.toggle."+installed[4].Key),
            "Both playback providers must participate in metadata lookup for this case");
        await Act(widget,"settings.back");
        await Act(widget,"configure."+second.Key);
        await Act(widget,"raise."+second.Key);
        Check(source.Load()[4].Key==second.Key && Player(widget)!=null,"Priority interrupted playback");
        await Act(widget,"settings.back");
        await Act(widget,"prefs.details");
        Check(MetadataSequence().SequenceEqual(beforeOrder),"Changing playback order also changed metadata order");
        await Act(widget,"settings.back");
        await Act(widget,"configure."+second.Key);
        await Act(widget,"toggle."+second.Key);
        Check(Player(widget)==null,"Disabled source retained its decoder");
        await Act(widget,"toggle."+second.Key);
        await Act(widget,"settings.back");
        await Act(widget,"configure."+installed[4].Key);
        await Act(widget,"remove."+installed[4].Key);
        await Act(widget,"remove.confirm."+installed[4].Key);
        await Act(widget,"settings.close");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var bytes = await File.ReadAllTextAsync(Path.Combine(db,"library.json"));
    Check(!bytes.Contains(token) && !bytes.Contains("neverSaveStreamSecrets") && !bytes.Contains("https://"),"Secret in library");
    var restored = await new LibraryStore(db).ReadAsync(null,default);
    Check(restored.Queue.Count==1 && restored.Favorites.Contains(restored.Current!.Id) && source.Load().Length==5,"Lost song after removal");
    var occurrence=restored.Queue.Single();
    Check(restored.Playlists.Single().Entries.Single()==occurrence.RecordingId,"Playlist changed with source");
    offline=true;
    eclipse.Forget();
    widget = await Open();
    try
    {
        Check(Player(widget)==null && started.Count==2,"Restart autoplay");
        await Act(widget,"tab.Library");
        using (var collection = WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test"))
        using (var lease = await collection.AcquireAsync("music.list.Library",0,1))
        {
            var texts = Nodes(lease.Range.Items.Single().Root).Select(n=>n.Text);
            Check(texts.Contains("3:01") && !texts.Any(v=>v=="Music" || v?.StartsWith("Music · ")==true),
                "Duration should remain without a generic Music subtitle");
        }
        await Act(widget,"play.current");
        await Wait(()=>Has("continue") && !Has("opening.song"));
        Check(Player(widget)==null && started.Count==2,"Unavailable provider created a session");
        offline=false;
        await Act(widget,"play.current");
        await Wait(()=>Player(widget)!=null);
        Check(started.Count==3 && started.Last()=="second.example","Saved order not restored");
        await Act(widget,"current.sources");
        await Act(widget,"matches");
        await Wait(()=>Has("music.list.Sources"));
        await Row(widget,0);
        Check(Has("use.match") && started.Count==3,"No match review or premature playback");
        await Act(widget,"use.match");
        await Wait(()=>Player(widget)!=null && started.Count==4);
        await Act(widget,"current.sources");
        await Act(widget,"auto.source");
        await Wait(()=>Player(widget)!=null && started.Count==5);
        await Act(widget,"stop");
        await Act(widget,"tab.Search");
        await Act(widget,"search","Artist One");
        await Wait(()=>Rows(widget)>0);
        await Row(widget,0);
        await Wait(()=>Player(widget)!=null);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var final=await new LibraryStore(db).ReadAsync(null,default);
    Check(final.Songs.Count==1 && final.Playlists.Single().Entries.Single()==occurrence.RecordingId &&
        final.Favorites.Contains(occurrence.RecordingId),"Source correction or reconnect split library identity");
    foreach(var bad in new[]{"http://example.org","https://127.0.0.1/","https://user@example.org/","https://example.org/?key=secret"})
    {
        try { await eclipse.InspectAsync(bad,default); throw new Exception("Unsafe address accepted"); }
        catch(InvalidDataException) {}
    }
    Console.WriteLine("PASS Eclipse protected setup, shelves, outage recovery, playback priority, disable, removal and restart");
}

void TimedLyrics()
{
    var sheet = LyricSheet.Parse(["[00:01.20][00:03.450]Chorus","[00:02.2]Verse","Plain text","[offset:+200]"]);
    Check(sheet.Lines.SequenceEqual(["Chorus","Verse","Plain text"]) && sheet.Cues.Length==3,"Mixed timestamp parsing");
    var binding = new NativeMediaBinding("player",NativeMediaRole.TimedText){ Cues=sheet.Cues };
    Check(binding.TextAt(999)==null && binding.TextAt(1000)=="Chorus" && binding.TextAt(2000)=="Verse" &&
        binding.TextAt(3250)=="Chorus" && binding.TextAt(2100)=="Verse","Host timed text seek");
    Check(LyricSheet.Parse(["[offset:-100]","[00:00.1]A"]).Cues.Single().StartMilliseconds==200 &&
        LyricSheet.Parse(["[99:88.01]Plain"]).Cues.Length==0,"Negative offset or invalid timestamp");
    var instrumental = LyricSheet.Parse(["[ar: Artist]", "[Instrumental]"]);
    Check(instrumental.Cues.Length==0 && instrumental.Lines.SequenceEqual(["[Instrumental]"]),
        "Explicit instrumental marker should be retained without inventing timing");
    Check(LyricSheet.Parse(["[ti: Track]", "[ar: Artist]"]).Lines.Length==0,
        "Metadata alone must not label a song instrumental");
    var song = new Tags("My Song", "Player", Tagged:true, DurationMs:60000);
    string[] lines = ["[ar: Player]", "[ti:my song]", "[al: Album]", "[by: Author]", "[00:01]Verse", "[01:02.10]End", "[offset:+100]"];
    var tagged = LyricSheet.Parse(lines, song);
    Check(tagged.Lines.SequenceEqual(["Verse", "End"]) && tagged.CueRows.SequenceEqual([0,1]) &&
          tagged.Cues[^1].StartMilliseconds == 62000, "Credit rows or offset tolerance");
    Check(LyricSheet.Parse(lines, song with { DurationMs = 59999 }).Lines.Length == 0 &&
          LyricSheet.Parse(lines, song with { Title = "My Song (Live)" }).Lines.Length == 0 &&
          LyricSheet.Parse(lines, song with { Artist = "Cover artist" }).Lines.Length == 0,
          "Conflicting automatic lyrics were accepted");
    Check(LyricSheet.Parse(lines, song with { Title = "01 Audio", Tagged = false }).Cues.Length == 2 &&
          LyricSheet.Parse(["[ar: Artist]", "Text"]).Lines.SequenceEqual(["Text"]) &&
          LyricSheet.Parse(["[00:01]", "[offset:50]"]).Cues.Length == 0,
          "Filename-only metadata, empty cues or plain text");
    Console.WriteLine("PASS repeated timestamps, offsets, credits, recording checks, plain text, exact boundaries and backward seek");
}

void ServiceExports()
{
    static (string, byte[]) FileData(string name, string s) => (name, Encoding.UTF8.GetBytes(s));
    var libraryCsv = FileData("music library songs.csv","\ufeffVideo Id,Song Title,Album Title,Artist Name 1\r\naBC12345678,\"Two, \"\"quoted\"\"\",Album,宇宙\r\n");
    var playlist = FileData("Favorites-videos.csv", "Video ID,Time Added\n" +
        string.Concat(Enumerable.Repeat("aBC12345678,2025-06-12\n",1100)) + "missing1234,2024\n");
    var saved = FileData("YourLibrary.json","""{"tracks":[{"track":"Song","artist":"Artist","album":"Album","uri":"spotify:track:A2"}]}""");
    var lists = FileData("Playlist1.json","""{"playlists":[{"name":"Tests","items":[{"track":{"trackUri":"spotify:track:AZ","trackName":"Music","artistName":"A"}},{"track":null,"episode":{}}]}]}""");
    var parsed = ServiceExport.Parse([playlist,libraryCsv,saved,lists],default);
    var entries = parsed[0].Collection.Tracks;
    Check(parsed.Length == 4 && entries.Length == 1101 && entries[0] == entries[1099] && entries[^1].Unavailable &&
        entries[0].Title == "Two, \"quoted\"" && entries[0].Artist == "宇宙" && parsed[2].Collection.Tracks[0].Id == "A2" &&
        parsed[3].Collection.Tracks[1].Unavailable, "Service exports lost metadata, placeholders or positions");
    Check(ServiceExport.Parse([playlist],default)[0].Collection.Tracks.All(t=>t.Unavailable), "Guessed ID-only metadata");
    var big = FileData("Large.csv","Video ID,Song Title,Artist Name\n" + string.Concat(Enumerable.Repeat("videoID1234," + new string('z',120) + ",Jane\n",5000)));
    Check(big.Item2.Length > 524288 && ServiceExport.Parse([big],default)[0].Collection.Tracks.Length == 5000,"Truncated large export");
    foreach (var bad in new[] {FileData("bad.csv","Video ID,Time Added\nx,\"open"),FileData("bad.json","{}"),
        FileData("bad.csv","Video ID,Song Title\nhttp://abc,x"), FileData("bad.json","{\"tracks\":[{}]}")})
    {
        try { ServiceExport.Parse([saved,bad],default); throw new Exception("Partial export accepted"); }
        catch (InvalidDataException) { }
    }
    try { ServiceExport.Parse([big],new CancellationToken(true));throw new Exception("Canceled export accepted"); }
    catch (OperationCanceledException) { }
    Console.WriteLine("PASS service exports, ID joins, Unicode, gaps, cancellation and size boundaries");
}

async Task CollectionJourneys()
{
    TransferTrack studio = new("one", "First", "Artist", "Album", 30000, "USABC2300001");
    var set = new MusicTransfer("account", "collection", "Six",
        [studio, new("two","First (Live)","Artist","Album"), studio, new("three","First"),
         new("four","Unavailable",Unavailable:true), new("five","Unknown")]);
    var csv = "Video ID,Song Title,Artist Name,Album Title\none,First,Artist,Album\ntwo,First (Live),Artist,Album\none,First,Artist,Album\nthree,First,,\nfour,,,\nfive,Unknown,,";
    var json = """
        {"playlists":[{"name":"Six","items":[
        {"track":{"trackUri":"spotify:track:one","trackName":"First","artistName":"Artist","albumName":"Album"}},
        {"track":{"trackUri":"spotify:track:two","trackName":"First (Live)","artistName":"Artist","albumName":"Album"}},
        {"track":{"trackUri":"spotify:track:one","trackName":"First","artistName":"Artist","albumName":"Album"}},
        {"track":{"trackUri":"spotify:track:three","trackName":"First"}},
        {"track":null},{"track":{"trackUri":"spotify:track:five","trackName":"Unknown"}}]}]}
        """;
    var sources = ServiceExport.Parse([("Playlist.json",Encoding.UTF8.GetBytes(json)),
        ("Six.csv",Encoding.UTF8.GetBytes(csv))],default).ToList();
    foreach (string sender in new[] { MusicTransfer.Spotify, MusicTransfer.YouTube })
        sources.Add(new(sender,MusicTransfer.Decode(set.Encode())));
    foreach (var export in sources)
    {
        var state = root.CreateSubdirectory("journey-" + sources.IndexOf(export)).FullName;
        var store = new LibraryStore(state);
        var library = new Library();
        PlaylistImport Review(MusicTransfer list) => PlaylistImport.FromService(export.Provider,list,library,_=>true);
        var original = Review(export.Collection);
        Check(original.States!.SequenceEqual(["Missing","Missing","Missing","Missing","Unavailable","Missing"]) &&
            original.Tracks[0].Id == original.Tracks[2].Id && original.Tracks.DistinctBy(song=>song.Id).Count()==5 &&
            library.Songs.Count == 0, "Review substituted a source or modified an empty library");
        foreach (var song in original.Tracks.DistinctBy(song=>song.Id)) library.Add(song);
        string[] ids = original.Tracks.Select(song=>song.Id).ToArray();
        library.Playlists.Add(new(original.PlaylistId!,original.Name,ids,original.Link));
        await store.SaveAsync(LibraryData.Snapshot(library),default);
        library = await store.ReadAsync(null,default);
        Check(library.Playlists.Single().Entries.SequenceEqual(ids) &&
            library.Songs.Values.All(song=>library.Selected(song)==null),"Offline reopen changed a list");
        var file = (await LocalMusic.ScanAsync(Wave(state,"Studio"),default)).Files.Single();
        library.Import([file]);
        library.SelectSource(ids[0],file.Id);
        library.Favorites.Add(ids[0]);
        library.History.Add(ids[0]);
        library.ReplaceQueue(ids.Select(Occurrence.Create),2);
        await store.SaveAsync(LibraryData.Snapshot(library),default);
        library = await store.ReadAsync(null,default);
        Check(library.Selected(library.Songs[ids[0]])?.Id == file.Id &&
            ids.Where(id=>id!=ids[0]).All(id=>library.Selected(library.Songs[id])==null) &&
            library.Queue[0].Id != library.Queue[2].Id && library.Index == 2,"Incorrect source identity or queue position");
        var changed = export.Collection with { Tracks=[.. export.Collection.Tracks.Reverse(),new("six","New")] };
        var refreshed = Review(changed);
        Check(refreshed.Replacing && refreshed.Summary!.Contains("1 added, 0 removed") &&
            refreshed.States!.Count(label=>label=="Local")==2 && refreshed.Tracks[4].Files.Length==0 &&
            library.Playlists.Count==1 && library.Favorites.Contains(ids[0]) && library.History.Contains(ids[0]),
            "Review of reordered list lost manual match or crossed editions");
        var manual = new TrackLink(Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"),null,true);
        library.Songs[ids[0]] = library.Songs[ids[0]] with { Preferred=null,Link=manual };
        await store.SaveAsync(LibraryData.Snapshot(library),default);
        library = await store.ReadAsync(null,default);
        var linked = Review(changed);
        Check(linked.States!.Count(label=>label=="Saved choice")==2 &&
            linked.Tracks.Count(item=>item.Link==manual)==2 && linked.Summary!.Contains("2 saved choices") &&
            linked.Summary.Contains("4 missing") && linked.Summary.Contains("1 unavailable"),
            "Playlist refresh reported saved add-on choices as missing: "+linked.Summary);
    }
    Tags tagged = new("First","Artist","Album",DurationMs:30000,Tagged:true,Isrc:studio.Isrc);
    Check(Library.CompareRecording(tagged, tagged) == Library.RecordingMatch.Identifier &&
        Library.CompareRecording(tagged, tagged with { Isrc=null }) == Library.RecordingMatch.Metadata &&
        Library.CompareRecording(tagged, tagged with { Title="First (Live)" }) == Library.RecordingMatch.Title &&
        Library.CompareRecording(tagged, tagged with { DurationMs=35200 }) == Library.RecordingMatch.Duration &&
        Library.CompareRecording(tagged, tagged with { Isrc="USABC2300002" }) == Library.RecordingMatch.ConflictingId &&
        Library.CompareRecording(tagged, tagged with { Tagged=false }) == Library.RecordingMatch.Sparse,
        "Source comparison must distinguish a metadata match from an edition conflict or filename");
    foreach (var conflict in new[] { tagged with { Isrc="USABC2300002" }, tagged with { DurationMs=36000 },
        tagged with { Isrc=null,DurationMs=0 }, tagged with { Title="First (Remaster)" },
        tagged with { Album="Album (Clean)" }, tagged with { Title="First (Explicit)" },
        tagged with { Artist="Another artist" }, tagged with { Tagged=false } })
        Check(!Library.SameRecording(tagged,conflict),"Conflicting or insufficient metadata crossed editions");
    Console.WriteLine("PASS six-position Spotify, YouTube Music, JSON and CSV reviews, offline restore, edition and manual source isolation");
}

async Task LinkedPlaylistActions()
{
    var folder = root.CreateSubdirectory("unlink-review").FullName;
    var store = new LibraryStore(folder);
    var data = new Library();
    var track = new Recording(Guid.NewGuid().ToString("N"),new("Track","Singer"),[]);
    data.Add(track);
    var playlist = new Playlist(Guid.NewGuid().ToString("N"),"Daily list",[track.Id,track.Id],
        new("Spotify","ABCDEF12",DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    data.Playlists.Add(playlist);
    data.ReplaceQueue([Occurrence.Create(track.Id),Occurrence.Create(track.Id)],1);
    await store.SaveAsync(LibraryData.Snapshot(data),default);
    var widget=await Create(folder);
    try
    {
        ViewNode? Item(string id)=>Nodes(Snapshot(widget).Root).FirstOrDefault(node=>node.Id==id);
        await Act(widget,"tab.Now");
        Check(Nodes(Item("section.header")!).Any(n=>n.Id=="save.queue" && n.ActionId=="queue.save"),
            "Save queue should open the naming dialog from the heading");
        await Act(widget,"queue.save","Saved twice");
        await Act(widget,"filter.Playlists");
        await Row(widget,0);
        Check(Item("linked")?.Text?.Contains("2 songs")==true && Item("refresh.link")!=null,"Missing refresh information");
        string ask="unlink."+playlist.Id, confirm="unlink.confirm."+playlist.Id;
        await Act(widget,ask);
        Check(Item("unlink.name")?.Text==playlist.Name && Item("unlink.cancel")!=null &&
            Item("unlink.confirm")?.ActionId==confirm,"Unlink requires confirmation");
        await Act(widget,"unlink.cancel");
        await Act(widget,confirm);
        Check(Item("refresh.link")!=null && Item("unlink.confirm")==null,"A canceled command unlinked a playlist");
        await Act(widget,ask);
        await Act(widget,"unlink.confirm."+Guid.NewGuid().ToString("N"));
        Check(Item("unlink.confirm")!=null,"Unrelated confirmation removed the link");
        await Act(widget,confirm);
        Check(Item("refresh.link")==null && Item("unlink.confirm")==null && Rows(widget)==2,"Lost detached list");
        await Act(widget,"queue.save","Late action");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var after=await store.ReadAsync(null,default);
    Check(after.Playlists.Count==2 && after.Playlists.All(p=>p.Link==null && p.Entries.SequenceEqual(playlist.Entries)) &&
        after.Playlists[0].Id!=playlist.Id && after.CurrentId==data.CurrentId && after.Queue.SequenceEqual(data.Queue),
        "Unlink or Save queue changed duplicate occurrences, lost tracks or accepted an obsolete action");
    Console.WriteLine("PASS compact Save queue, confirmation, cancel, stale action, unlink and durable duplicate positions");
}

async Task Transfer()
{
    var state = root.CreateSubdirectory("transfer").FullName;
    var tracks = Enumerable.Range(0, 2400).Select(i =>
        new TransferTrack(Guid.NewGuid().ToString("N"),"Title " + i,"Test Artist","Test Album")).ToArray();
    tracks[2] = tracks[0];
    tracks[4] = new("gap", "Unavailable", Unavailable:true);
    var data = new MusicTransfer("account","list-id","Test list",tracks);
    var compressed = data.Encode();
    Check(compressed.Length > 65536 && MusicTransfer.Decode(compressed).Tracks.SequenceEqual(tracks), "Multi-part round trip");
    var files = new Dictionary<string, (WidgetFileReference File,byte[] Bytes)>();
    int released = 0;
    TaskCompletionSource? hold = null;
    var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var services = new WidgetTestHostServicesBuilder()
        .WithHandler(WidgetFileCapabilities.Accept, (_,_) => ValueTask.FromResult(new WidgetFileSelection(files.Values.Select(f=>f.File).ToArray())))
        .WithHandler(WidgetFileCapabilities.Get,(request,_) => ValueTask.FromResult(files[request.Id].File))
        .WithHandler(WidgetFileCapabilities.Read,async (request,token) =>
        {
            if (hold != null)
            {
                reading.TrySetResult();
                await hold.Task.WaitAsync(token);
            }
            var bytes = files[request.Id].Bytes;
            return new WidgetFileReadChunk(request.Offset,
                bytes.AsSpan((int)request.Offset,request.Count).ToArray(),request.Offset+request.Count==bytes.Length);
        })
        .WithHandler(WidgetFileCapabilities.Release,(_,_) => {released++;return ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));});
    var widget = WidgetTestHost.Attach(new MusicLibraryWidget(state),services.Build());
    await WidgetTestHost.InitializeAsync(widget);
    try
    {
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        await Wait(() => Nodes(Snapshot(widget).Root).All(n => n.Id != "opening"));
        async Task Send(MusicTransfer incoming,string provider)
        {
            files.Clear();released=0;
            foreach(var part in incoming.Encode().Chunk(65536))
            {
                var id=Guid.NewGuid().ToString("N");
                files[id]=(new(id,$"collection-{files.Count:D2}.gz","application/vnd.widgetrail.music+gzip",part.Length,long.MaxValue),part);
            }
            var request = WidgetIntentRequest.Create(WidgetIntentContracts.AddressedFiles,
                MusicTransfer.Address(provider,Guid.NewGuid().ToString("N")),WidgetIntentPresentation.OpenWidget);
            Check(await widget.OnIntentAsync(request)==WidgetIntentResult.InteractionRequired && released == files.Count,
                "Import review was not admitted or grants leaked");
            Check(Rows(widget)==incoming.Tracks.Length && Player(widget)==null,"Preview lost positions or began playback");
        }
        await Send(data,MusicTransfer.Spotify);
        await Act(widget,"music.back");
        var retry = WidgetIntentRequest.Create(WidgetIntentContracts.AddressedFiles,
            MusicTransfer.Address(MusicTransfer.Spotify,Guid.NewGuid().ToString("N")),WidgetIntentPresentation.OpenWidget);
        released = 0;
        hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = widget.OnIntentAsync(retry);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Act(widget,"tab.Search");
        hold.SetResult();
        Check(await pending == WidgetIntentResult.Rejected && released == files.Count &&
            Nodes(Snapshot(widget).Root).Any(n=>n.Id=="search"),"Late transfer stole the active tab or leaked grants");
        await Act(widget,"tab.Home");
        released = 0;
        hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var failing = widget.OnIntentAsync(retry);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Act(widget, "tab.Search");
        hold.SetException(new IOException("Late file failure"));
        Check(await failing == WidgetIntentResult.Rejected && released == files.Count &&
            Nodes(Snapshot(widget).Root).All(n => n.Id != "feedback"), "A failed transfer posted an error to the new tab");
        await Act(widget,"tab.Home");
        released = 0;
        hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var cancel = new CancellationTokenSource())
        {
            var canceled = widget.OnIntentAsync(retry,cancel.Token);
            cancel.Cancel();
            try { await canceled; throw new Exception("Canceled transfer was admitted"); }
            catch (OperationCanceledException) { }
            Check(released == files.Count,"Canceled transfer leaked grants");
        }
        hold = null;
        foreach (var sender in new[] { MusicTransfer.Spotify, MusicTransfer.YouTube })
        {
            var choose = WidgetIntentRequest.Create(MusicTransfer.Choose(sender),MusicTransfer.Blank,WidgetIntentPresentation.OpenWidget);
            await widget.OnIntentCompletedAsync(new("missing",choose,WidgetIntentStatus.Unavailable));
            Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="feedback" && n.Text!.Contains("downloaded export")),
                "Missing provider left no import alternative");
        }
        await Act(widget,"filter.Playlists");
        Check(Rows(widget)==0,"Cancel committed data");
        await Act(widget,"add");
        await Send(data,MusicTransfer.Spotify);
        await Act(widget,"settings");
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="settings.streaming"), "Settings missing during import review");
        await Act(widget,"settings.close");
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="save.import"), "Settings discarded the import preview");
        await Act(widget,"save.import");
        Check(Rows(widget)==tracks.Length,"Truncated long playlist");
        Check(Nodes(Snapshot(widget).Root).All(n=>n.Id!="play.all"),
            "Unplayable collection offered immediate playback");
        await Act(widget,"settings");
        await Act(widget,"settings.close");
        Check(Rows(widget)==tracks.Length,"Settings lost the imported playlist");
        await Row(widget,0);
        Check(Player(widget)==null && Nodes(Snapshot(widget).Root).Any(n=>n.Id=="find") &&
            Nodes(Snapshot(widget).Root).All(n=>n.Id!="continue"),"Missing first song replaced the queue or offered a useless retry");
        await Act(widget,"music.back");
        await Row(widget,2);
        var missing = Nodes(Snapshot(widget).Root).ToArray();
        Check(Player(widget)==null && missing.Any(n=>n.Id=="source.title" && n.Text==tracks[2].Title) &&
            missing.Any(n=>n.Id=="find") && missing.All(n=>n.Id is not ("lookup" or "auto.source")),
            "Missing track lost its identity, launched playback or offered an empty file search");
        await Act(widget,"tab.Home");
        await Act(widget,"add");
        var revised=tracks.ToArray();
        revised[1]=revised[1] with { DurationMs=30000, Isrc="USABC2300001" };
        await Send(data with { Tracks = revised.Reverse().ToArray() },MusicTransfer.Spotify);
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Text=="Update playlist"),"Repeat created another playlist");
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="review.count" && n.Text?.Contains("Order changed")==true),
            "Reordered playlist looked unchanged in review");
        await Act(widget,"save.import");
        await Act(widget,"add");
        await Send(data with { Account="other" },MusicTransfer.Spotify);
        await Act(widget,"save.import");
        await Act(widget,"add");
        await Send(data,MusicTransfer.YouTube);
        await Act(widget,"save.import");
        await Act(widget,"add");
        await Send(data with { ReportedCount = tracks.Length + 3 },MusicTransfer.YouTube);
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Text=="Save playlist") &&
            Nodes(Snapshot(widget).Root).Any(n=>n.Text?.Contains("separate copy")==true), "Incomplete list could replace original");
        await Act(widget,"music.back");
        await Send(data with { Tracks = tracks[..2], ReportedCount = tracks.Length },MusicTransfer.YouTube);
        await Act(widget,"save.import");
        Check(Rows(widget) == 2 && Nodes(Snapshot(widget).Root).All(n=>n.Id != "refresh.link"),
            "The partial copy retained a live link");
        await Act(widget,"add");
        await Send(data with { Tracks = tracks[..2], ReportedCount = tracks.Length },MusicTransfer.YouTube);
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Text=="Open saved copy") &&
            Nodes(Snapshot(widget).Root).Any(n=>n.Id=="review.count" && n.Text?.Contains("already saved")==true),
            "Identical partial transfer offered to save another copy");
        await Act(widget,"save.import");
        Check(Rows(widget)==2 && Nodes(Snapshot(widget).Root).All(n=>n.Id!="refresh.link"),
            "Retry did not reopen the unlinked partial playlist");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var restored=await new LibraryStore(state).ReadAsync(null,default);
    Check(restored.Songs[restored.Playlists[0].Entries[^2]].Tags is {DurationMs:30000,Isrc:"USABC2300001"} &&
        restored.Songs[restored.Playlists[1].Entries[1]].Tags.Isrc==null,"Linked update failed to fill missing details within account");
    Check(restored.Playlists.Count==4 && restored.Playlists[2].Entries.Length == 2400 &&
        restored.Playlists[2].Link?.Service == "YouTube Music" && restored.Playlists[3].Link == null &&
        restored.Playlists[3].Entries.SequenceEqual(restored.Playlists[2].Entries.Take(2)) &&
        restored.Playlists[0].Entries.Length==2400 &&
        restored.Playlists[0].Entries[^1]==restored.Playlists[0].Entries[^3] &&
        restored.Playlists[0].Entries[^1]!=restored.Playlists[1].Entries[0] &&
        restored.Queue.Count==0 && restored.Songs.Values.All(s=>s.Files.Length==0),
        "Account boundary, repeated position, missing status or restart failed");
    var copy=restored.Playlists[3];
    var shortList=data with { Tracks=tracks[..2], ReportedCount=tracks.Length };
    PlaylistImport ReviewCopy(MusicTransfer input) => PlaylistImport.FromService(MusicTransfer.YouTube,input,restored,_=>true);
    Check(ReviewCopy(shortList).ExistingCopy==copy.Id &&
        PlaylistImport.FromService(MusicTransfer.Spotify,shortList,restored,_=>true).ExistingCopy==null &&
        ReviewCopy(shortList with { Name="New name" }).ExistingCopy==null &&
        ReviewCopy(shortList with { Account="other" }).ExistingCopy==null &&
        ReviewCopy(shortList with { Collection="another" }).ExistingCopy==null &&
        ReviewCopy(shortList with { Tracks=[tracks[1],tracks[0]] }).ExistingCopy==null &&
        ReviewCopy(shortList with { ReportedCount=tracks.Length+1 }).ExistingCopy==null,
        "A partial copy crossed a restart, owner, collection, count or order boundary");
    restored.Playlists[3]=copy with { Entries=[copy.Entries[0]] };
    Check(ReviewCopy(shortList).ExistingCopy==null && restored.Playlists[3].Entries.Length==1,
        "Retry targeted an edited copy");
    var reorder=ReviewCopy(data with { Tracks=tracks.Reverse().ToArray() });
    Check(reorder.Replacing && reorder.Summary!.Contains("Order changed") &&
        ReviewCopy(data).Summary?.Contains("Order changed")==false,
        "A pure reorder must be distinguishable from an unchanged playlist");
    Console.WriteLine("PASS addressed collection transfer, 2400 positions, cancel, refresh, missing source and account isolation");
}

static async Task Act(MusicLibraryWidget widget, string action, string? text = null)
{
    var view = Snapshot(widget);
    var input = new WidgetActionEvent(action, action, InputScopeId: view.ActiveInputScopeId) { CommittedText = text };
    if (action == "search" && text != null || action is "source.ahead" or "source.waveform" or "source.visualize")
    {
        var admission = action == "search" ? WidgetTestHost.EnterText(widget, view, action, text!) :
            WidgetTestHost.AdmitAction(widget, input);
        Check(admission == WidgetOperationAdmission.Enqueued, "Input rejected: " + action);
        await WidgetTestHost.WaitForActionsAsync(widget);
    }
    else await widget.OnActionAsync(input);
    Snapshot(widget);
}
static async Task Row(MusicLibraryWidget widget, int index, string? context = null)
{
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test");
    var declaration = Nodes(host.CurrentSnapshot.Root).Single(n => n.IndexedCollection != null);
    using var lease = await host.AcquireAsync(declaration.Id, index, 1);
    var item = lease.Range.Items.Single();
    var admission = context == null ? lease.RouteAction(item.Key, ControllerButton.A) :
        lease.RouteAction(item.Key, ControllerButton.A, contextActionId: context, contextActionOwnerId: item.Root.Id);
    Check(admission == WidgetOperationAdmission.Enqueued, $"Admission {context} {admission}");
    await WidgetTestHost.WaitForActionsAsync(widget);
    Snapshot(widget);
}
static ValueTask Observe(MusicLibraryWidget widget, long revision, NativePlaybackState state, long position = 0) =>
    widget.OnNativePlaybackAsync(new("music.main", revision, state, position, 1000));
static int Rows(MusicLibraryWidget widget) =>
    Nodes(Snapshot(widget).Root).SingleOrDefault(node => node.IndexedCollection != null)?.IndexedCollection?.Count ?? 0;

static string Wave(string folder, string name)
{
    var path = Path.Combine(folder, name + ".wav");
    using var output = new BinaryWriter(File.Create(path));
    output.Write("RIFF"u8); output.Write(16036); output.Write("WAVEfmt "u8);
    output.Write(16); output.Write((short)1); output.Write((short)1); output.Write(8000); output.Write(16000);
    output.Write((short)2); output.Write((short)16); output.Write("data"u8); output.Write(16000); output.Write(new byte[16000]);
    return path;
}

async Task SourceAvailability()
{
    var folder=root.CreateSubdirectory("availability").FullName;
    var registry=new MusicSourceStore(folder);
    var chosen=new MusicAddon(Guid.NewGuid().ToString("N"),"selected","Selected source","https://selected.example",[],["stream","search"],[]);
    var codes=new MusicAddon(Guid.NewGuid().ToString("N"),"codes","Codes only","https://codes.example",[],["stream","isrc"],[]);
    var state=new Library{Preferences=new(ArtworkMiB:0,Disabled:["musicbrainz"],PrepareNext:false)};
    var path=Wave(folder,"owned");
    var file=(await LocalMusic.ScanAsync(folder,default)).Files.Single();
    var tags=new Tags("Alpha","Artist","",DurationMs:1000);
    var song=new Recording(Guid.NewGuid().ToString("N"),tags,[file])
        {Link=TrackLink.From(new(chosen,"album-cut",tags,null,null),true)};
    state.Add(song);
    state.Add(new Recording(Guid.NewGuid().ToString("N"),tags with { Title="Beta" },[]));
    state.Add(new Recording(Guid.NewGuid().ToString("N"),tags with { Title="Gamma",Isrc="USABC2300001" },[]));
    await new LibraryStore(folder).SaveAsync(LibraryData.Snapshot(state),default);
    var calls=new System.Collections.Concurrent.ConcurrentQueue<string>();
    foreach (var enabled in new[]{true,false})
    {
        registry.Save([..MusicAddon.Defaults(false),chosen with { Enabled=enabled },codes]);
        var widget=WidgetTestHost.Attach(new MusicLibraryWidget(folder){ Eclipse=new(){Get=(uri,_)=>{
            calls.Enqueue(uri.AbsolutePath);
            return Task.FromResult<ReadOnlyMemory<byte>>("""{"url":"https://audio.example/test"}"""u8.ToArray());
        }}, PrepareStream=(_,_)=>ValueTask.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N"))) },
            new WidgetTestHostServicesBuilder().Build());
        ViewNode? Node(string id)=>Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==id);
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
            await Wait(()=>Node("opening")==null);
            await Act(widget,"tab.Library");
            using (var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"availability"))
            using (var lease=await host.AcquireAsync("music.list.Library",0,3))
            {
                string Badge(int i)=>string.Join(" ",Nodes(lease.Range.Items[i].Root).Select(n=>n.Text));
                Check(!Badge(0).Contains("Local") && Badge(0).Contains(enabled?"Selected source":"Unavailable"),
                    "Manual source misreported on library row: "+Badge(0));
                if(!enabled) Check(Badge(1).Contains("Needs a source") && !Badge(2).Contains("Needs a source"),
                    "Code-only player claimed songs without recording codes");
            }
            await Row(widget,0,"info");
            Check(Node("details.source")?.Text?.Contains(enabled?"Selected source":"unavailable",StringComparison.OrdinalIgnoreCase)==true &&
                Node("details.filename")==null && Node("play.detail")?.Text==(enabled?"Play song":"Find a source"),
                "Details showed the unused local file instead of the selected provider");
            Check(calls.IsEmpty,"Showing source status contacted a provider");
            await Act(widget,"music.back");
            await Row(widget,0);
            if(enabled)
            {
                await Wait(()=>Player(widget)!=null);
                Check(calls.SequenceEqual(["/stream/album-cut"]),"Manual playback selected the wrong recording");
                calls.Clear();
            }
            else
            {
                Check(Node("source.title")!=null && calls.IsEmpty && Player(widget)==null,"Disabled manual source fell back silently");
                await Act(widget,"auto.source");
                await Row(widget,0);
                await Wait(()=>Player(widget)!=null);
                Check(Player(widget)!.Source.Location==path && calls.IsEmpty,"Automatic did not restore the local recording");
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    Console.WriteLine("PASS chosen add-on vs local, unavailable choice, ISRC-only player, actual source and automatic reset");
}

async Task SourceSearchRecovery()
{
    var folder=root.CreateSubdirectory("source-search").FullName;
    MusicAddon Addon(string name, params string[] resources) =>
        new(Guid.NewGuid().ToString("N"),name,name,"https://"+name+".example",[],resources,[]);
    var first=Addon("First","search","stream");
    var second=Addon("Second","search","stream");
    var resolver=Addon("ByCode","stream","isrc");
    var catalogue=Addon("Catalogue","search");
    var store=new MusicSourceStore(folder);
    store.Save([..MusicAddon.Defaults(false),first,second,resolver,catalogue]);
    var state=new Library { Preferences=new(MemoryMiB:0,ArtworkMiB:0,Disabled:["musicbrainz"]) };
    state.Add(new Recording(Guid.NewGuid().ToString("N"),new Tags("Original","Artist","Edition",DurationMs:90000),[]){ Explicit=false });
    await new LibraryStore(folder).SaveAsync(LibraryData.Snapshot(state),default);
    var calls=new System.Collections.Concurrent.ConcurrentQueue<Uri>();
    var stale=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var finishStale=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var arrived=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int secondCalls=0;
    async Task<ReadOnlyMemory<byte>> Query(Uri uri,CancellationToken token)
    {
        calls.Enqueue(uri);
        if (uri.Query.Contains("unlisted")) return "{}"u8.ToArray();
        if (uri.Query.Contains("abandoned"))
        {
            stale.TrySetResult();
            await finishStale.Task;
            throw new IOException("private late error");
        }
        if (uri.Host=="second.example")
        {
            if (Interlocked.Increment(ref secondCalls)==1) throw new IOException("private error body");
            arrived.TrySetResult();
            await release.Task.WaitAsync(token);
        }
        return """{"tracks":[{"id":"song","title":"Original","artist":"Artist","album":"Edition","duration":90,"explicit":true}]}"""u8.ToArray();
    }
    MusicLibraryWidget Attach()=>WidgetTestHost.Attach(new MusicLibraryWidget(folder){ Eclipse=new(){ Get=Query } },
        new WidgetTestHostServicesBuilder().Build());
    var widget=Attach();
    ViewNode? Node(string id)=>Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==id);
    async Task Choose()
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Node("opening")==null);
        await Act(widget,"tab.Library");
        await Row(widget,0,"sources");
    }
    try
    {
        await Choose();
        Check(Node("empty")?.Text?.StartsWith("Search connected sources")==true && calls.IsEmpty,
            "The chooser claimed a miss before checking playback providers");
        await Act(widget,"lookup","unlisted");
        await Wait(()=>Node("loading.matches")==null);
        Check(calls.Count==2 && Node("empty")?.Text?.Contains("No match")==true && Node("search.problem")==null,
            "Successful empty search must be distinct from the initial state and an error");
        calls.Clear();
        await Act(widget,"lookup","alternate spelling");
        await Wait(()=>Node("loading.matches")==null);
        Check(calls.Count==2 && Rows(widget)==1 && Node("search.problem")?.Text?.Contains("Second")==true &&
            Node("matches")?.Text?.Contains("Retry")==true,"Choose a source offers no partial retry");
        await Act(widget,"retry.matches");
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Check(Rows(widget)==1 && Node("loading.matches")!=null,"Retry removed a successful match");
        await Act(widget,"retry.matches");
        release.TrySetResult();
        await Wait(()=>Node("loading.matches")==null);
        Check(calls.Count==3 && secondCalls==2 && calls.All(uri=>uri.AbsolutePath=="/search" &&
            Uri.UnescapeDataString(uri.Query).Contains("alternate spelling")) && Node("search.problem")==null &&
            Rows(widget)==2 && Player(widget)==null,"Nested retry repeated the good provider, changed the query or requested a stream");
        await Row(widget,0);
        Check(Node("review.evidence")?.Text?.Contains("marked explicit")==true && Node("use.match")!=null &&
            Player(widget)==null && calls.Count==3,"Conflicting explicitness described as a verified match");
        await Act(widget,"music.back");
        await Act(widget,"music.back");
        await Act(widget,"retry.matches");
        await Act(widget,"matches");
        await Task.Delay(350);
        Check(calls.Count==3,"An obsolete source action leaked the previous song");
        await Row(widget,0,"sources");
        await Act(widget,"lookup","abandoned");
        await stale.Task.WaitAsync(TimeSpan.FromSeconds(4));
        await Act(widget,"music.back");
        finishStale.TrySetResult();
        await Row(widget,0,"sources");
        await Task.Delay(350);
        Check(Node("search.problem")==null && Node("loading.matches")==null && Rows(widget)==0 &&
            Node("matches")?.Text=="Search connected sources","An old error appeared on reentry");
        calls.Clear();
    }
    finally { release.TrySetResult(); finishStale.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
    store.Save([..MusicAddon.Defaults(false),resolver,catalogue]);
    widget=Attach();
    try
    {
        await Choose();
        Check(Node("matches")==null && Node("find")!=null && Node("source.help")!=null,
            "Catalogue-only and recording-code sources cannot search for playable audio by title");
        Check(calls.IsEmpty && Player(widget)==null,"Unnecessary query from an unsearchable source");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS source chooser partial retry, custom query, stale actions and resolver-only providers");
}

async Task SearchRecovery()
{
    if (!OperatingSystem.IsWindows()) return;
    string folder=root.CreateSubdirectory("search-recovery").FullName;
    MusicAddon Addon(string name)=>new(Guid.NewGuid().ToString("N"),name,name,"https://"+name+".example",[],["stream","search"],[]);
    var first=Addon("First");
    var second=Addon("Second");
    new MusicSourceStore(folder).Save([..MusicAddon.Defaults(false),first,second]);
    var state=new Library { Preferences=new(MemoryMiB:0,ArtworkMiB:0,Disabled:["musicbrainz"]) };
    state.Add(new Recording(Guid.NewGuid().ToString("N"),new Tags("Original","Artist","Edition",DurationMs:90000),[]));
    await new LibraryStore(folder).SaveAsync(LibraryData.Snapshot(state),default);
    int calls=0;
    bool recovered=false;
    var waitingForSearch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var parentReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task<ReadOnlyMemory<byte>> Query(Uri uri,CancellationToken token)
    {
        Interlocked.Increment(ref calls);
        if (uri.AbsolutePath!="/search") throw new InvalidOperationException("Unexpected delivery");
        if (uri.Query.Contains("Origina") && !uri.Query.Contains("Original") && uri.Host=="first.example")
        {
            waitingForSearch.TrySetResult();
            await parentReady.Task.WaitAsync(token);
        }
        if (uri.Query.Contains("late"))
        {
            held.TrySetResult();
            await release.Task;
            throw new IOException("private failure");
        }
        if (uri.Query.Contains("offline")) throw new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.NetworkDown);
        if (uri.Query.Contains("outage") && !recovered || uri.Query.Contains("partial") && uri.Host=="second.example")
            throw new IOException("private error body");
        if (uri.Query.Contains("nothing") || uri.Host=="second.example") return "{}"u8.ToArray();
        if (uri.Query.Contains("Artist"))
            return """{"tracks":[{"id":"alternative","title":"Live version","artist":"Different performer","durationMs":240000}]}"""u8.ToArray();
        return """{"tracks":[{"id":"remote","title":"Original remote","artist":"Artist"}]}"""u8.ToArray();
    }
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(folder){ Eclipse=new EclipseMusic{Get=Query} },
        new WidgetTestHostServicesBuilder().Build());
    ViewNode? Node(string id)=>Nodes(Snapshot(widget).Root).FirstOrDefault(n=>n.Id==id);
    async Task Search(string text)
    {
        await Act(widget,"search",text);
        await Wait(()=>Node("loading.matches")==null);
    }
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Node("opening")==null);
        await Act(widget,"tab.Search");
        await Act(widget,"type.Songs");
        await Search("Original");
        Check(Rows(widget)==2 && calls==2,"Expected saved and connected songs");
        await Row(widget,1,"sources");
        await Act(widget,"matches");
        await Wait(()=>Rows(widget)==1 && Node("loading.matches")==null);
        await Row(widget,0);
        Check(Node("review.evidence")?.Text?.Contains("differ")==true && Player(widget)==null,"Missing conflict review");
        await Act(widget,"music.back");
        await Act(widget,"music.back");
        Check(Node("tab.Search")?.IsSelected==true && Node("type.Songs")?.IsSelected==true &&
            Rows(widget)==2 && calls==4,"Choose source destroyed or refetched the original search");
        using(var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"search.recovery"))
        using(var lease=await host.AcquireAsync("music.list.Search",0,1))
            Check(Nodes(lease.Range.Items.Single().Root).Any(n=>n.Text=="Original remote"),"Match leaked into main results");
        await Search("outage");
        Check(Node("empty")==null && Node("search.problem")!=null && Node("retry.search")!=null,
            "Provider outage was presented as an empty successful search");
        await Act(widget,"type.Albums");
        Check(Node("search.problem")!=null && calls==6,"Filtering lost the failure or repeated the query");
        recovered=true;
        await Act(widget,"type.Songs");
        await Act(widget,"retry.search");
        await Wait(()=>Rows(widget)==1 && Node("loading.matches")==null);
        Check(Node("search.problem")==null,"Retry kept the old error");
        await Search("nothing");
        Check(Node("empty")!=null && Node("search.problem")==null,"Empty results treated as an outage");
        await Search("offline");
        Check(Node("search.problem")?.Text?.Contains("offline")==true && Node("empty")==null,
            "Network outage hidden by no results");
        await Search("partial");
        Check(Rows(widget)==1 && Node("search.problem")?.Text?.Contains("Second")==true &&
            !Encoding.UTF8.GetString(SnapshotJson.Serialize(Snapshot(widget))).Contains("private"),"Partial results or privacy lost");
        int priorCalls=calls;
        await Act(widget,"retry.search");
        await Wait(()=>Node("loading.matches")==null);
        Check(Rows(widget)==1 && calls==priorCalls+1,"Partial retry discarded or requested successful results again");
        // Select the immediately available local recording while the parent
        // search is still busy. The two independent responses must not compete.
        await Act(widget,"search","Origina");
        await waitingForSearch.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Row(widget,0,"sources");
        await Act(widget,"matches");
        await Wait(()=>Rows(widget)==1 && Node("loading.matches")==null);
        parentReady.TrySetResult();
        await Act(widget,"music.back");
        await Wait(()=>Node("loading.matches")==null);
        Check(Rows(widget)==2 && Node("search.problem")==null,"Nested lookup canceled the pending parent search");
        await Act(widget,"search","late");
        await held.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Act(widget,"source.Library");
        int before=calls;
        release.TrySetResult();
        await Search("Original");
        await Task.Delay(450);
        Check(Rows(widget)==1 && Node("search.problem")==null && calls==before && Player(widget)==null,
            "Stale reply affected the local query or disclosed it");
        Console.WriteLine("PASS Search and matching isolation, Back, conflict, empty, partial, retry and late failures");
    }
    finally {parentReady.TrySetResult();release.TrySetResult();await WidgetTestHost.DestroyAsync(widget);}
}

async Task Discovery()
{
    var state = root.CreateSubdirectory("external").FullName;
    var api = new DiscoveryApi();
    using var client = new HttpClient(api);
    var widget = await Create(state,api.Provider(client),archive:new ArchiveMusic(client));
    bool Has(string id) => Nodes(Snapshot(widget).Root).Any(n => n.Id == id);
    try
    {
        await Act(widget,"tab.Search");
        await Act(widget,"search","Allegro");
        await Act(widget,"find");
        await Act(widget,"find.artist","Piano");
        Check(!Has("find.album") && Has("find.details.header"),"Optional edition should start collapsed");
        await Act(widget,"find.expand");
        await Act(widget,"find.album","Sonata");
        await Act(widget,"find.edition","Live");
        await Act(widget,"find.collapse");
        Check(!Has("find.edition") && Nodes(Snapshot(widget).Root).Any(n=>n.Id=="find.details.header" &&
            n.Text!.Contains("Sonata") && n.Text.Contains("Live")), "Collapsed search concealed active terms");
        async Task Failure(string expected)
        {
            api.LastSearch = null;
            await Act(widget,"find.torbox");
            await Wait(() => api.LastSearch != null && !Has("finding"));
            var response = Snapshot(widget);
            var feedback = Nodes(response.Root).SingleOrDefault(n => n.Id == "feedback")?.Text;
            Check(feedback?.Contains(expected) == true && !Has("music.list.Results"),
                $"Expected {expected}, got {feedback}");
            Check(api.LastSearch!.EndsWith("query=Allegro Piano Sonata Live", StringComparison.Ordinal) &&
                !Encoding.UTF8.GetString(SnapshotJson.Serialize(response)).Contains("private account"),
                "Wrong search scope or leaked diagnostics");
        }
        api.Status = System.Net.HttpStatusCode.Forbidden;
        await Failure("refused");
        api.Status = System.Net.HttpStatusCode.Unauthorized;
        await Failure("refused");
        api.Status = System.Net.HttpStatusCode.ServiceUnavailable;
        await Failure("temporarily unavailable");
        api.Status = System.Net.HttpStatusCode.OK;
        await Failure("verify the results");
        api.Status = null;
        api.Failure = new HttpRequestException("private account error",
            new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.NetworkUnreachable));
        await Failure("offline");
        api.Failure = new TaskCanceledException("private account timeout");
        await Failure("too long");
        api.Failure = null;
        api.Limit=true;
        await Act(widget,"find.torbox");
        await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="feedback" && n.Text?.Contains("TorBox is busy")==true));
        api.Limit=false;
        await Act(widget,"find.title","Missing");
        await Act(widget,"find.torbox");
        await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="feedback" && n.Text?.Contains("No audio")==true));
        await Act(widget,"find.title","Allegro");
        await Act(widget,"find.torbox");
        await Wait(()=>Has("music.list.Results"));
        await Row(widget,0);
        Check(Has("source.accept") && !Has("streaming") && Has("review.name") && Has("review.info") && !Has("review.evidence"),
            "Standalone account search must show the file without assuming a target");
        await Act(widget,"music.back");
        await Act(widget,"music.back");
        Check(!Has("cache.hash"),"Hash import leaked into normal search");
        await Act(widget,"add");
        Check(Has("advanced.sources.header") && !Has("cache.open") && Has("export.title") && Has("local.title"),
            "Add music must separate exports, local files and advanced sources");
        await Act(widget,"advanced.show");
        Check(Has("cache.open"),"Expanded sources omitted TorBox");
        await Act(widget,"advanced.hide");
        Check(!Has("cache.open"),"Collapsed sources left the hash action visible");
        await Act(widget,"advanced.show");
        await Act(widget,"cache.open");
        Check(Has("cache.hash"),"Missing manual cache review");
        await Act(widget,"cache.hash",DiscoveryApi.Hash);
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.BeforeCacheReply = async token =>
        {
            checking.TrySetResult();
            await failCheck.Task.WaitAsync(token);
            throw new HttpRequestException("private lookup failure");
        };
        await Act(widget,"cache.check");
        await checking.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var replacement = new string('b',40);
        await Act(widget,"cache.hash",replacement);
        failCheck.TrySetResult();
        await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="cache.check" && n.IsDisabled!=true));
        Check(!Has("feedback") && !Has("cache.state") && !Has("cache.submit"),
            "The old lookup overwrote the new hash with a failure");
        // The fake returns the original hash, deliberately mismatching the new request.
        api.BeforeCacheReply = null;
        await Act(widget,"cache.check");
        await Wait(()=>Nodes(Snapshot(widget).Root).Any(n=>n.Id=="feedback" && n.Text?.Contains("unknown")==true));
        Check(!Has("cache.submit") && !Has("cache.state"),"An unknown listing appeared cached");
        await Act(widget,"cache.hash",DiscoveryApi.Hash);
        await Act(widget,"cache.check");
        await Wait(()=>Has("cache.submit"));
        Check(api.Posts==0,"Lookup submitted an import");
        await Act(widget,"music.back");
        await Act(widget,"music.back");
        await Act(widget,"find.archive");
        await Wait(()=>Has("music.list.Results"));
        await Row(widget,0);
        await Wait(()=>Has("music.list.Files"));
        await Row(widget,0);
        Check(Has("streaming") && !Has("source.accept"),"Automatic streaming enabled by default");
        var archiveReview = Nodes(Snapshot(widget).Root).Where(n=>n.Id is "stream.help" or "review.info").ToDictionary(n=>n.Id!, n=>n.Text);
        Check(archiveReview["stream.help"]?.Contains("without saving") == true &&
            archiveReview["review.info"] is { } info && info.Contains("MP3") && info.Contains("10 KiB") && info.Contains("1:22"),
            "Review should show file type, size, duration and offline behavior");
        await Act(widget,"streaming");
        await Act(widget,"source.accept");
        Check(Has("play.detail") && api.Posts==0 && api.Reads==0,"Discovery mutated provider or preloaded audio");
        await Act(widget,"play.detail");
        await Wait(()=>Player(widget)!=null);
        Check(api.Reads==1,"Unexpected number of archive resolutions");
        await Act(widget,"settings");
        Check(Has("settings.streaming") && Player(widget)!=null, "Opening Settings interrupted playback");
        await Act(widget,"streaming");
        await Act(widget,"settings.close");
        Check(Player(widget)==null,"Disabling streaming did not stop playback");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var saved=await new LibraryStore(state).ReadAsync(null,default);
    Check(!saved.Streaming && saved.Songs.Count==1 && saved.Selected(saved.Songs.Values.Single())==null,
        "Stream policy lost on restart");
    Console.WriteLine("PASS account and external discovery, cache review, explicit streaming mode, native playback binding, persisted preference");
}

async Task Local()
{
    var music = root.CreateSubdirectory("Album").FullName;
    var first = Wave(music, "One");
    using (var pcm = File.OpenWrite(first))
    {
        // Give all 500 cues a real position inside the WAV.
        const int bytes = 501 * 16000;
        pcm.SetLength(44 + bytes);
        pcm.Position = 4;
        pcm.Write(BitConverter.GetBytes(bytes + 36));
        pcm.Position = 40;
        pcm.Write(BitConverter.GetBytes(bytes));
        pcm.Position = 44;
        for (var i = 0; i < 8000; ++i) pcm.Write(BitConverter.GetBytes((short)(Math.Sin(i / 12d) * i)));
    }
    var second = Wave(music, "Two");
    await File.WriteAllLinesAsync(Path.ChangeExtension(second, ".lrc"), ["[00:00.10]Other edition", "[03:45.00]Outro"]);
    await File.WriteAllLinesAsync(Path.ChangeExtension(first, ".lrc"),
        Enumerable.Range(1, 520).Select(i => $"[{i/60:D2}:{i%60:D2}.10]Line {i}"));
    var state = root.CreateSubdirectory("local-state").FullName;
    var activity = new System.Collections.Concurrent.ConcurrentQueue<WidgetActivity>();
    var widget = await Create(state, report: activity.Enqueue);
    try
    {
        Check(Player(widget) == null, "Unexpected autoplay");
        await Act(widget, "import", music);
        await Wait(() => Rows(widget) == 2);
        await Act(widget, "tab.Home");
        Check(Rows(widget) == 1, "Album grouping");
        await Row(widget, 0);
        Check(Rows(widget) == 2, "Open album");
        await Row(widget, 0, "favorite");
        await Row(widget, 0);
        await Wait(() => Player(widget) != null);
        var loaded = Player(widget)!;
        Check(loaded.Source.Location == first && loaded.Options is { ReportPlayback: true, AutoPlay: true } &&
            loaded.SystemTitle == "Music Library", "Selected local playback");
        await widget.OnNativePlaybackAsync(new("music.main",loaded.Revision,NativePlaybackState.Playing,0,501000));
        await Wait(() => activity.Any(item => item.LocalAudio && item.Icon != null));
        var view = Snapshot(widget);
        Check(view.PinnedLayouts.Count == 4 && view.PinnedLayouts.All(pin =>
            Nodes(pin.Root!).Single(node => node.MediaPlayer != null).MediaPlayer == loaded), "Pin session mismatch");
        var activeIcon = activity.Last(item=>item.LocalAudio && item.Icon != null).Icon!;
        static int Signals(ViewNode? root,long revision) => root == null ? 0 : Nodes(root).Count(n=>
            n.Drawing is {UsesAudio:true} d && d.RailPlaybackRevision==revision);
        Check(activeIcon.IsValid() && Signals(activeIcon.Root,loaded.Revision)==1 &&
            Signals(activeIcon.WideRoot,loaded.Revision)==1 && Signals(activeIcon.TallRoot,loaded.Revision)==1 &&
            view.PinnedLayouts.All(p=>Nodes(p.Root!).Any(n=>n.Drawing?.UsesAudio==true)) &&
            Nodes(view.Root).Any(n=>n.Id=="main.spectrum" && n.Drawing?.UsesAudio==true),
            "Bind compact and expanded waveforms to their playback revision");
        Console.WriteLine($"Host waveform snapshot {SnapshotJson.Serialize(view).Length} bytes");
        static void CheckSeekRoute(ViewNode root, string prefix)
        {
            var status = Nodes(root).Single(n => n.Id == prefix+".progress");
            Check(status.Children.Last().MediaPlayer != null, "Native playback errors must paint above the timeline");
            var seek = Nodes(root).Single(n => n.Id == prefix+".seek");
            var play = Nodes(root).Single(n => n.Id == prefix+".play");
            var bands = Nodes(root).Where(n=>n.Drawing?.SliderTrack?.SliderId==seek.Id).ToArray();
            Check(bands.Length == 2 && bands.Count(n=>n.Drawing!.SliderTrack!.Remaining)==1 &&
                bands.All(n=>n.PlaybackBinding?.Role==NativeMediaRole.AudioEnvelope && n.StyleClasses.Contains("stream-ribbon")),
                 "Both fallback bands must request their native timeline envelope in "+prefix);
            Check(seek.Focus?.Down == play.Id && play.Focus?.Up == seek.Id,
                "Seeking must return to Play instead of skipping a song in "+prefix);
        }
        CheckSeekRoute(view.Root,"main");
        foreach (var pin in view.PinnedLayouts) CheckSeekRoute(pin.Root!,pin.Id);
        await Act(widget, "tab.Now");
        await Act(widget, "lyrics");
        Check(Rows(widget)==0 && Nodes(Snapshot(widget).Root).Count(n=>n.Id=="lyrics.current")==1,
            "Synchronized lyrics also mounted the static copy");
        await Act(widget,"lyrics.follow");
        Check(Rows(widget) == 500, "Lyrics limit");
        using (var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test"))
        {
            using var main = await host.AcquireAsync("music.list.Lyrics", 499, 1);
            var timedPin = Snapshot(widget).PinnedLayouts.Single(pin => pin.Id == "music.lyrics");
            Check(!Nodes(timedPin.Root!).Any(n=>n.IndexedCollection != null), "Timed pin duplicates reading view");
            await Act(widget,"pin.lyrics."+loaded.Revision);
            using var pinHost = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test");
            using var pin = await pinHost.AcquireAsync("music.lyrics.lines", 499, 1, "music.lyrics");
            Check(main.Range.Items.Single().Key == pin.Range.Items.Single().Key &&
                Nodes(pin.Range.Items.Single().Root).Any(node => node.Text == "Line 500"), "Pinned lyrics");
            Check(!Nodes(Snapshot(widget).Root).Any(n=>n.Id=="lyrics.current"), "Reading mode repeated the active line");
            await Act(widget,"pin.lyrics."+loaded.Revision);
            await Act(widget,"lyrics.sync");
            var timed = Snapshot(widget);
            var roundTrip = SnapshotJson.Deserialize(SnapshotJson.Serialize(timed));
            Check(Rows(widget)==0 && Nodes(roundTrip.Root).Single(n=>n.Id=="lyrics.before").PlaybackBinding?.TextAt(2100)=="Line 1" &&
                Nodes(roundTrip.Root).Single(n=>n.Id=="lyrics.after").PlaybackBinding?.TextAt(2100)=="Line 3",
                "Follow song did not resume synchronized context");
            Check(timed.ProtocolVersion==ProtocolConstants.CurrentVersion && timed.ProtocolVersion>=ProtocolConstants.NativeAudioDetailsVersion && Nodes(roundTrip.Root).Any(n=>n.PlaybackBinding?.TextAt(1100)=="Line 1") &&
                Nodes(roundTrip.PinnedLayouts.Single(p=>p.Id=="music.lyrics").Root!).Any(n=>n.PlaybackBinding?.TextAt(500100)=="Line 500"),
                "Timed text did not cross the widget and pin snapshot");
        }
        await Act(widget, "music.back");
        await Row(widget, 1, "earlier");
        await Row(widget, 0, "later");
        await Act(widget, "queue.save", "Saved mix");
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        var changes = activity.Count;
        await Observe(widget, loaded.Revision, NativePlaybackState.Ended);
        var next = Player(widget)!;
        Check(next.Revision > loaded.Revision && next.Source.Location!.EndsWith("Two.wav"), "Hidden auto advance");
        var nextPin = Snapshot(widget).PinnedLayouts.Single(p => p.Id == "music.lyrics").Root!;
        Check(!Nodes(nextPin).Any(n => n.PlaybackBinding?.Role == NativeMediaRole.TimedText || n.IndexedCollection != null),
            "Out-of-duration sidecar bound to the next recording");
        await Observe(widget, loaded.Revision, NativePlaybackState.Ended);
        Check(Player(widget) == next, "Duplicate completion");
        var frame = Snapshot(widget);
        var previous = frame.QuickActions.Single(q => q.TrayOffer?.Id == "previous");
        Check((await WidgetTestHost.InvokeTrayActionAsync(widget, frame, previous)).Handled &&
            Player(widget)?.Source.Location == first, "Previous in background");
        Check(!(await WidgetTestHost.InvokeTrayActionAsync(widget, frame, previous)).Handled, "Stale tray target");
        frame = Snapshot(widget);
        Check((await WidgetTestHost.InvokeTrayActionAsync(widget, frame,
            frame.QuickActions.Single(q => q.TrayOffer?.Id == "next"))).Handled, "Next in background");
        var beforePause = activity.Count;
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Paused, 400);
        await Wait(() => activity.Skip(beforePause).Any(item => !item.LocalAudio && item.Icon?.AccessibleName.EndsWith("Paused") == true));
        var pausedIcon = activity.Last(item=>item.Icon?.AccessibleName.EndsWith("Paused")==true).Icon!;
        Check(pausedIcon.TallRoot != null && Nodes(pausedIcon.TallRoot).All(n=>n.Drawing?.UsesAudio!=true && n.Graph==null) &&
            pausedIcon.WideRoot!=null && Nodes(pausedIcon.WideRoot).All(n=>n.Drawing?.UsesAudio!=true && n.Graph==null) && pausedIcon.WideWidth==activeIcon.WideWidth, "Paused tile motion or size");
        Check(activity.Skip(changes).All(item => item.Icon != null), "Queue skip withdrew live tile");
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        await Act(widget,"stop");
        await Wait(()=>activity.LastOrDefault() is { LocalAudio:false, Icon:null });
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var reopened = await Create(state);
    try
    {
        Check(Player(reopened) == null, "Restart started playback");
        await Act(reopened, "play.current");
        await Wait(() => Player(reopened) != null);
        Check(Player(reopened)!.Options.StartPositionMilliseconds == 400, "Resume position");
        await Act(reopened, "filter.Favorites");
        Check(Rows(reopened) == 1, "Favorites");
        var beforeStar = Player(reopened);
        using (var host = WidgetTestHost.CreateIndexedCollectionHost(reopened,"library.test"))
        using (var row = await host.AcquireAsync("music.list.Library",0,1))
            Check(Nodes(row.Range.Items.Single().Root).Any(n=>n.Id.EndsWith(".star")),
                "Favorite marker lost in the library");
        await Row(reopened,0,"favorite");
        Check(Rows(reopened)==0 && Player(reopened)==beforeStar &&
            Nodes(Snapshot(reopened).Root).Any(n=>n.Id=="favorites.browse"),
            "Removing the last favorite replaced playback or lost the way back to songs");
        await Act(reopened, "filter.Playlists");
        await Row(reopened, 0);
        Check(Rows(reopened) == 2, "Saved playlist");
        await Act(reopened, "stop");
        File.Delete(first);
        await Row(reopened, 0);
        await Wait(() => Nodes(Snapshot(reopened).Root).Any(n => n.Text?.Contains("changed or is unavailable") == true));
        Check(Player(reopened) == null, "Missing file reused");
    }
    finally { await WidgetTestHost.DestroyAsync(reopened); }
    Console.WriteLine("PASS folder, album, queue, background completion, four pins, lyrics, resume and stale file");
}

async Task Providers()
{
    var provider = new Cloud();
    var state = root.CreateSubdirectory("remote-state").FullName;
    var widget = await Create(state, provider);
    try
    {
        await Act(widget, "sync");
        await Wait(() => Rows(widget) > 0);
        await Act(widget, "tab.Library");
        Check(Rows(widget) == 2 && provider.Resolves == 0, "Paged metadata, no automatic requests");
        await Row(widget, 0);
        await Wait(() => Player(widget) != null);
        var stream = Player(widget)!;
        Check(stream.Source.Kind == MediaPlayerSourceKind.StreamReference && provider.Resolves == 1, "Opaque stream");
        await Observe(widget, stream.Revision, NativePlaybackState.Paused, 400);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        await Observe(widget, stream.Revision, NativePlaybackState.Failed, 400);
        var replacement = Player(widget)!;
        Check(provider.Renewals == 1 && provider.Resolves == 2 && replacement.Revision != stream.Revision &&
            replacement.Options is { AutoPlay: false, StartPositionMilliseconds: 400 }, "One paused renewal");
        await Observe(widget, replacement.Revision, NativePlaybackState.Failed, 450);
        Check(Player(widget) == null && provider.Resolves == 2, "Retry loop");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var content = await File.ReadAllTextAsync(Path.Combine(state, "library.json"));
    Check(!content.Contains(Cloud.Reference), "Live reference persisted");
    Console.WriteLine("PASS synthetic TorBox pagination, lazy resolution, one-shot renewal and paused recovery");
}

async Task CloudResume()
{
    var state = root.CreateSubdirectory("remote-resume").FullName;
    var widget = await Create(state, new Cloud());
    try
    {
        await Act(widget, "sync");
        await Wait(() => Rows(widget) > 0);
        await Act(widget, "tab.Library");
        await Row(widget, 1);
        await Wait(() => Player(widget) != null);
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Paused, 620);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }

    var wrong = new Cloud { AccountId = "different-account" };
    var other = await Create(state, wrong);
    try
    {
        await Act(other, "tab.Library");
        Check(Rows(other) == 0 && Nodes(Snapshot(other).Root).All(n => n.Id != "continue"), "Other account metadata exposed");
        await Act(other, "play.current");
        Check(wrong.Resolves == 0 && Player(other) == null, "Other account resumed cached track");
    }
    finally { await WidgetTestHost.DestroyAsync(other); }

    var same = new Cloud();
    var reopened = await Create(state, same);
    try
    {
        Check(same.Resolves == 0 && Player(reopened) == null &&
            Nodes(Snapshot(reopened).Root).Any(n => n.Text == "Continue listening"), "Restart requested a link before consent");
        await Act(reopened, "play.current");
        await Wait(() => Player(reopened) != null);
        Check(same.Resolves == 1 && same.LastFile is { Id: "next", Revision: "1", AccountId: "synthetic-account" } &&
            Player(reopened)!.Options.StartPositionMilliseconds == 620, "Same account failed to resume the same file");
    }
    finally { await WidgetTestHost.DestroyAsync(reopened); }

    var store = new LibraryStore(state);
    var data = await store.ReadAsync(same.AccountId, default);
    data.Import([], file => file.Cloud != null);
    await store.SaveAsync(LibraryData.Snapshot(data), default);
    var removed = await store.ReadAsync(same.AccountId, default);
    Check(removed.Selected(removed.Current) == null, "Known withdrawn file returned after restart");
    Console.WriteLine("PASS same-account cloud resume, cross-account isolation and durable withdrawal");
}

async Task Catalog()
{
    var library = new Library { Account = "test" };
    var tags = new Tags("Track", "Artist", "Record", Isrc: "USABC2300001", DurationMs: 30000, Tagged: true);
    Check(!Library.SameRecording(tags, tags with { Title = "Track (Live)" }) &&
        !Library.SameRecording(tags, tags with { DurationMs = 39000 }) &&
        !Library.SameRecording(tags, tags with { Tagged = false }) &&
        !Library.SameRecording(tags, tags with { Isrc = "USABC2300002" }), "Unsafe match");
    var path = Wave(root.FullName, "Sample");
    var file = (await LocalMusic.ScanAsync(path, default)).Files.Single();
    Check(file.Tags is { Format: "WAVE", DurationMs: 1000, Bits: 16, SampleRate: 8000 }, "Technical metadata");
    byte[] flac = new byte[42];
    "fLaC"u8.CopyTo(flac);
    flac[4] = 128;
    flac[7] = 34;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(flac.AsSpan(18),
        (44100UL << 44) | (1UL << 41) | (23UL << 36) | 88200UL);
    Check(AudioTags.Decode(flac, "audio.bin", false).Tags is { Format: "FLAC", DurationMs: 2000, SampleRate: 44100, Bits: 24 } &&
        AudioTags.Decode(flac.AsSpan(0, 28), "Untitled.flac", false).Tags is { Format: "", Tagged: false },
        "Technical header and malformed fallback");
    var remote = MusicFile.Remote(new("test", "id", "1", "Song.flac", 1000, "Record", "Artist", "Track", tags.Isrc, 30000));
    library.Import([remote, file with { Tags = tags }]);
    var track = library.Songs.Values.Single();
    Check(library.Selected(track)?.Id == file.Id, "Prefer local file");
    library.SelectSource(track.Id, remote.Id);
    library.Account = "other";
    Check(library.Selected(library.Songs[track.Id]) == null, "Changed accounts retained preferred file");
    library.ReplaceQueue(Enumerable.Repeat(track.Id,3).Select(Occurrence.Create), 1);
    var selected = library.CurrentId;
    library.Shuffle();
    library.Shuffle();
    Check(library.CurrentId == selected && library.Queue.DistinctBy(q => q.Id).Count() == 3, "Duplicate occurrence integrity");
    library.Repeat = RepeatMode.One;
    Check(library.Adjacent(1, true)?.Id == selected && library.Adjacent(1)?.Id != selected, "Repeat one versus manual skip");
    library.CurrentId = library.Queue.Last().Id;
    library.Repeat = RepeatMode.All;
    Check(library.Adjacent(1, true)?.Id == library.Queue[0].Id, "Repeat all wrap");
    Console.WriteLine("PASS technical metadata, conservative matching, account boundary and duplicate queue");
}

async Task LyricPin()
{
    const string layout = "music.lyrics";
    var folder = root.CreateSubdirectory("lyric-pin").FullName;
    var first = Wave(folder, "A");
    var plain = Wave(folder, "B");
    Wave(folder, "C");
    await File.WriteAllLinesAsync(Path.ChangeExtension(first, ".lrc"),
        ["[00:00.10]Morning", "[00:00.10]Mañana", "[00:00.45]Light", "[00:00.45]Luz", "[00:00.85]End"]);
    await File.WriteAllLinesAsync(Path.ChangeExtension(plain, ".lrc"), ["Verse", "Second line"]);
    var state = root.CreateSubdirectory("lyric-pin-state").FullName;
    var library = new Library();
    library.Import((await LocalMusic.ScanAsync(folder,default)).Files);
    library.ReplaceQueue(library.Songs.Values.OrderBy(s => s.Files[0].Path)
        .Select(song => Occurrence.Create(song.Id)), 0);
    await new LibraryStore(state).SaveAsync(LibraryData.Snapshot(library), default);
    var widget = await Create(state);
    try
    {
        await Act(widget, "play.current");
        await Wait(() => Player(widget) != null);
        var track = Player(widget)!;
        await widget.OnNativePlaybackAsync(new("music.main", track.Revision, NativePlaybackState.Paused, 510, 1000));
        await Act(widget, "tab.Now");
        await Act(widget, "lyrics");
        var pin = WidgetTestHost.CreatePinnedLayoutHost(widget, "library.test");
        Check(await pin.SelectAsync(layout), "Select lyrics pin");
        async Task<ViewNode[]> Read()
        {
            var snapshot = await pin.ReplaceSnapshotAsync();
            var rendered = snapshot.PinnedLayouts.Single(p => p.Id == layout);
            Check(rendered.InitialFocusId == "music.lyrics.play" &&
                rendered.Surface is { PreferredWidth:400, PreferredHeight:364, MinimumWidth:320, MinimumHeight:364 },
                "Lyric pin identity, focus or dimensions changed");
            var nodes = Nodes(rendered.Root!).ToArray();
            Check(nodes.Count(n => n.MediaPlayer != null) == 1 && nodes.Any(n => n.Id == "music.lyrics.seek") &&
                nodes.Any(n => n.Id == "music.lyrics.play"), "Lyrics displaced playback controls");
            return nodes;
        }
        async Task Toggle(bool reading)
        {
            await Read();
            Check(await pin.RouteActionAsync(ControllerButton.A, "music.lyrics.mode"), "Activate lyric mode");
            await Wait(() => Nodes(Snapshot(widget).PinnedLayouts.Single(p => p.Id == layout).Root!)
                .Any(n => n.Id == (reading ? "music.lyrics.lines" : "music.lyrics.current")));
        }
        var initial = await Read();
        var oldToggle = initial.Single(n => n.Id == "music.lyrics.mode").ActionId!;
        var current = initial.Single(n => n.Id == "music.lyrics.current").PlaybackBinding!;
        Check(current.TextAt(0) == null && current.TextAt(510) == "Light  ·  Luz" &&
            current.TextAt(870) == "End" && current.TextAt(110) == "Morning  ·  Mañana" &&
            initial.Single(n => n.Id == "music.lyrics.before").PlaybackBinding?.TextAt(510) == "Morning  ·  Mañana" &&
            initial.Single(n => n.Id == "music.lyrics.after").PlaybackBinding?.TextAt(510) == "End",
            "Translated cue order, adjacent lines or rewind lost");
        Check(initial.Single(n => n.Id == "music.lyrics.earlier").PlaybackBinding?.CueTarget(510) == 100 &&
            initial.Single(n => n.Id == "music.lyrics.later").PlaybackBinding?.CueTarget(510) == 850,
            "Translation must share the same cue and seek target");
        await Toggle(true);
        var manual = await Read();
        Check(manual.All(n => n.PlaybackBinding?.Role != NativeMediaRole.TimedText) &&
            manual.Single(n => n.Id == "music.lyrics.lines").IndexedCollection?.Count == 5 &&
            Nodes(pin.CurrentSnapshot.Root).Any(n => n.Id == "lyrics.current"),
            "Pin reading mode duplicated current text or changed the main player");
        using (var rows = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test"))
        {
            using var range = await rows.AcquireAsync("music.lyrics.lines", 0, 5, layout);
            Check(range.Range.Items.SelectMany(item => Nodes(item.Root)).Where(n => n.Kind == ViewNodeKind.Text)
                .Select(n => n.Text).SequenceEqual(["Morning","Mañana","Light","Luz","End"]),
                "Manual reading lost an original or translation");
        }
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        await widget.OnNativePlaybackAsync(new("music.main", track.Revision, NativePlaybackState.Paused, 120, 1000));
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        Check((await Read()).Any(n => n.Id == "music.lyrics.lines") && Player(widget)!.Revision == track.Revision,
            "Hiding the main surface lost pin reading mode or restarted playback");
        await Toggle(false);
        await Toggle(true);
        await Read();
        Check(await pin.RevokeAsync() && await pin.RestoreAsync(layout) &&
            (await Read()).Any(n => n.Id == "music.lyrics.current"), "Stale reading state survived pin replacement");
        Check(await pin.RouteActionAsync(ControllerButton.RightBumper, "music.lyrics.play"), "Next from lyric pin");
        await Wait(() => Player(widget)?.Revision > track.Revision);
        var second = Player(widget)!;
        var text = await Read();
        Check(text.Single(n => n.Id == "music.lyrics.lines").IndexedCollection?.Count == 2 &&
            text.All(n => n.Id is not ("music.lyrics.mode" or "music.lyrics.earlier" or "music.lyrics.later") &&
                n.PlaybackBinding?.Role != NativeMediaRole.TimedText), "Untimed lyrics invented time or retained old cues");
        await Act(widget, oldToggle);
        Check((await Read()).Any(n => n.Id == "music.lyrics.lines") && Player(widget)!.Revision == second.Revision,
            "Old lyric action affected the new song");
        await Read();
        Check(await pin.RouteActionAsync(ControllerButton.RightBumper, "music.lyrics.seek"), "Next after plain lyrics");
        await Wait(() => Player(widget)?.Revision > second.Revision);
        var absent = await Read();
        Check(absent.Any(n => n.Id == "music.lyrics.empty") && absent.All(n => n.IndexedCollection == null &&
            n.PlaybackBinding?.Role is not (NativeMediaRole.PreviousCue or NativeMediaRole.NextCue or NativeMediaRole.TimedText)),
            "Missing lyrics leaked rows or stale cue commands");
        Check(await pin.RevokeAsync(), "Release lyrics pin");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS lyric pin selection, translations, reading, follow, pause, rewind, lifecycle, plain and absent song changes");
}

async Task LyricPicker()
{
    var folder = root.CreateSubdirectory("lyrics-choice").FullName;
    Wave(folder,"One");
    Wave(folder,"Two");
    var bytes = Encoding.UTF8.GetBytes("[00:00.20]First line\n[00:03.20]Last line");
    WidgetFileReference Grant() => new(Guid.NewGuid().ToString("N"), "Song.lrc", "text/plain", bytes.Length,
        DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeMilliseconds());
    var file = Grant();
    var released = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var hold = false;
    var services = new WidgetTestHostServicesBuilder()
        .WithHandler(WidgetFileCapabilities.Choose, (request, _) => ValueTask.FromResult(new WidgetFileSelection([file])))
        .WithHandler(WidgetFileCapabilities.Get, (_, _) => ValueTask.FromResult(file))
        .WithHandler(WidgetFileCapabilities.Read, async (request, token) =>
        {
            if (hold)
            {
                reading.TrySetResult();
                await finish.Task.WaitAsync(token);
            }
            return new WidgetFileReadChunk(request.Offset,bytes.AsSpan((int)request.Offset,request.Count).ToArray(),true);
        })
        .WithHandler(WidgetFileCapabilities.Release, (request, _) =>
        {
            released.Enqueue(request.Id);
            return ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));
        });
    var widget = WidgetTestHost.Attach(new MusicLibraryWidget(root.CreateSubdirectory("lyrics-state").FullName), services.Build());
    bool HasLyrics() => Nodes(Snapshot(widget).Root).Any(n=>n.Id=="lyrics.current");
    bool Ready() => released.Contains(file.Id) && Nodes(Snapshot(widget).Root).Any(n=>n.Id=="lyrics.file" && n.IsDisabled!=true);
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Nodes(Snapshot(widget).Root).All(n=>n.Id!="opening"));
        await Act(widget,"import",folder);
        await Wait(()=>Rows(widget)==2);
        await Row(widget,0);
        await Wait(()=>Player(widget)!=null);
        var revision = Player(widget)!.Revision;
        await widget.OnNativePlaybackAsync(new("music.main",revision,NativePlaybackState.Paused,0,4000));
        await Act(widget,"tab.Now");
        await Act(widget,"lyrics");
        await Act(widget,"lyrics.file");
        await Wait(Ready);
        Check(HasLyrics(), "Picker did not honor the decoder duration");
        ViewNode[] LyricsPin() => Nodes(Snapshot(widget).PinnedLayouts.Single(p=>p.Id=="music.lyrics").Root!).ToArray();
        var previousMode = LyricsPin().Single(n=>n.Id=="music.lyrics.mode").ActionId!;
        await Act(widget, previousMode);
        Check(LyricsPin().Any(n=>n.Id=="music.lyrics.lines"),"Manual lyrics missing before replacement");
        bytes = Encoding.UTF8.GetBytes("[00:00.20]Alternate opening\n[00:03.20]Alternate end");
        file = Grant();
        await Act(widget,"lyrics.file");
        await Wait(Ready);
        Check(HasLyrics() && LyricsPin().Any(n => n.Id == "music.lyrics.current" &&
            n.PlaybackBinding?.TextAt(3500) == "Alternate end") && Player(widget)?.Revision == revision,
            "The pin stayed in manual mode after replacing the lyric sheet on the same track");
        await widget.OnNativePlaybackAsync(new("music.main",revision,NativePlaybackState.Paused,3500,4000));
        await Act(widget,"lyrics.follow");
        Check(Snapshot(widget).FocusGroupEntryRequest?.IndexedItem?.Index == 1,
            "Current line used the tag duration instead of the paused decoder position");
        Check(!HasLyrics() && Rows(widget)>0 && Nodes(Snapshot(widget).Root).Any(n=>n.ActionId=="lyrics.sync"),
            "Manual reading mode still drew the current line");
        await Act(widget,"lyrics.sync");
        Check(HasLyrics() && Rows(widget)==0 && Snapshot(widget).FocusGroupEntryRequest?.IndexedItem==null,
            "Follow song retained a stale scroll target");
        await widget.OnNativePlaybackAsync(new("music.main",revision,NativePlaybackState.Paused,0,1000));
        Check(!HasLyrics() && Rows(widget)==0 && Player(widget)?.Revision==revision,
            "Late duration did not retire mismatched cues independently");
        file = Grant();
        await Act(widget,"lyrics.file");
        await Wait(Ready);
        Check(!HasLyrics() && Nodes(Snapshot(widget).Root).Any(n=>n.Text?.Contains("matching UTF-8")==true),
            "Invalid timing silently replaced the current lyrics");
        bytes = Encoding.UTF8.GetBytes("[00:00.1]Late reply");
        file = Grant();
        hold = true;
        await Act(widget,"lyrics.file");
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(4));
        await Act(widget,"next");
        await Wait(()=>Player(widget)?.Revision>revision);
        finish.TrySetResult();
        await Wait(()=>released.Contains(file.Id));
        Check(released.Distinct().Count()==4 && !HasLyrics() &&
            !Nodes(Snapshot(widget).PinnedLayouts.Single(p=>p.Id=="music.lyrics").Root!)
                .Any(n=>n.PlaybackBinding?.Role==NativeMediaRole.TimedText),
            "Old file selection followed a newer song or leaked a grant");
    }
    finally { finish.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS lyric file grants, decoder duration correction, paused state and stale selection after Next");
}

async Task Picker(bool artwork = false)
{
    var path = root.CreateSubdirectory(artwork ? "file-cover" : "file-choice").FullName;
    var bytes = await File.ReadAllBytesAsync(Wave(root.FullName, "Chosen"));
    if (artwork)
    {
        byte[] picture = [0,.. "image/png"u8,0,3,0,.. FixtureCover()];
        int size = 10 + picture.Length;
        bytes = [.. "ID3"u8,3,0,0,0,0,(byte)(size>>7),(byte)(size&127),
            .. "APIC"u8,0,0,(byte)(picture.Length>>8),(byte)picture.Length,0,0,..picture];
    }
    int reads = 0;
    var expired = false;
    var file = new WidgetFileReference(new string('b', 32), artwork ? "Chosen.mp3" : "Chosen.wav",
        artwork ? "audio/mpeg" : "audio/wav", bytes.Length,
        DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeMilliseconds());
    var rejected = file with { Name = "Image.png", Id = new string('c', 32) };
    var released = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var services = new WidgetTestHostServicesBuilder().WithHandler(WidgetFileCapabilities.Choose, (request, _) =>
    {
        Check(request.Multiple && request.Filter == WidgetFileFilter.Audio, "Wrong picker");
        return ValueTask.FromResult(new WidgetFileSelection([file, rejected]));
    }).WithHandler(WidgetFileCapabilities.Get, (_,_) =>
    {
        Interlocked.Increment(ref reads);
        if (expired) throw new IOException("Expired grant");
        return ValueTask.FromResult(file);
    }).WithHandler(WidgetFileCapabilities.Read, (request, _) =>
    {
        Check(request.Id == file.Id && request.Count <= WidgetFileContract.ChunkBytes, "Unbounded read");
        return ValueTask.FromResult(new WidgetFileReadChunk(request.Offset,
            bytes.AsSpan((int)request.Offset, request.Count).ToArray(), request.Offset + request.Count == bytes.Length));
    }).WithHandler(WidgetFileCapabilities.Release, (request, _) =>
    {
        released.Enqueue(request.Id);
        return ValueTask.FromResult(new WidgetCapabilityAcknowledgement(true));
    });
    var widget = WidgetTestHost.Attach(new MusicLibraryWidget(path), services.Build());
    await WidgetTestHost.InitializeAsync(widget);
    try
    {
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        await Wait(() => Nodes(Snapshot(widget).Root).Any(n => n.Id == "pick"));
        await Act(widget, "pick");
        await Wait(() => Rows(widget) == 1 && released.Contains(rejected.Id));
        await Row(widget, 0);
        await Wait(() => Player(widget) != null);
        Check(Player(widget)!.Source == MediaPlayerSource.PickedFile(file), "Original chooser authority");
        if (artwork)
        {
            var view = Snapshot(widget);
            var key = Nodes(view.Root).Single(n=>n.Id=="main.art").ArtworkHandle;
            Check(key != null && Nodes(view.PinnedLayouts.Single(p=>p.Id=="music.cover").Root!)
                .Any(n=>n.ArtworkHandle==key),"Pin lost active file cover");
            int before = reads;
            var results = await Task.WhenAll(Enumerable.Range(0,8)
                .Select(_=>widget.OnResolveArtworkAsync(new(key!)).AsTask()));
            expired = true;
            var late = await widget.OnResolveArtworkAsync(new(key!));
            Check(reads==before+1 && late!=null && results.All(result=>result==late) &&
                late.Bytes.Span.SequenceEqual(FixtureCover()), "Playback cover was reopened after expiry");
            await Act(widget,"stop");
            Check(await widget.OnResolveArtworkAsync(new(key!))==null, "Retired playback kept the cover alive");
        }
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Check(released.Contains(file.Id), "Retired chooser grant");
    Check(!(await File.ReadAllTextAsync(Path.Combine(path, "library.json"))).Contains(file.Id), "Grant persisted");
    Console.WriteLine("PASS picker, bounded read, rejected grant release, teardown, no persisted grant");
}

async Task Matched()
{
    var state = root.CreateSubdirectory("matches").FullName;
    var folder = root.CreateSubdirectory("Tagged").FullName;
    var path = Path.Combine(folder, "demo.mp3");
    using (var data = new BinaryWriter(File.Create(path)))
    {
        var fields = new[] { ("TIT2","Morning"), ("TPE1","Artist"), ("TALB","Album"), ("TLEN","30000"), ("TSRC","USABC2300001") };
        data.Write("ID3"u8);
        data.Write(new byte[] { 3, 0, 0, 0, 0, 0, (byte)fields.Sum(f => 11 + f.Item2.Length) });
        foreach (var (id, value) in fields)
        {
            data.Write(Encoding.ASCII.GetBytes(id));
            data.Write(new byte[] { 0, 0, 0, (byte)(value.Length + 1), 0, 0, 0 });
            data.Write(Encoding.ASCII.GetBytes(value));
        }
    }
    var provider = new Cloud { Matched = true };
    var widget = await Create(state, provider);
    try
    {
        await Act(widget, "import", folder);
        await Wait(() => Rows(widget) == 1);
        await Act(widget, "sync");
        await Wait(() => Snapshot(widget).Root.Children.Any(n => n.Id=="music.notice" &&
            n.StyleClasses.Contains("wrail-toast") && Nodes(n).Any(part => part.Text=="TorBox updated")));
        Check(Rows(widget) == 1, "Tagged source matching duplicated the recording");
        await Row(widget, 0);
        await Wait(() => Player(widget)?.Source.Kind == MediaPlayerSourceKind.LocalFile);
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Paused, 300);
        await Act(widget, "current.sources");
        Check(Rows(widget) == 2, "Missing alternative");
        await Row(widget, 1);
        await Wait(() => Player(widget)?.Source.Kind == MediaPlayerSourceKind.StreamReference);
        Check(Player(widget)!.Options is { AutoPlay: false, StartPositionMilliseconds: 300 }, "Switch lost pause or position");
        await Act(widget, "favorite.current");
        await Act(widget, "current.sources");
        await Act(widget, "auto.source");
        await Wait(() => Player(widget)?.Source.Kind == MediaPlayerSourceKind.LocalFile);
        await Act(widget, "filter.Favorites");
        Check(Rows(widget) == 1, "Source switch lost favorite");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS ID3, one recording with two sources, paused provider swap, saved favorite");
}

async Task Delayed()
{
    var provider = new Cloud { Hold = new(TaskCreationOptions.RunContinuationsAsynchronously) };
    var reports = new System.Collections.Concurrent.ConcurrentQueue<WidgetActivity>();
    var widget = await Create(root.CreateSubdirectory("delayed").FullName, provider, reports.Enqueue);
    try
    {
        await Act(widget, "sync");
        await Wait(() => Rows(widget) > 0);
        await Act(widget, "tab.Library");
        await Row(widget, 0);
        await Wait(() => provider.Resolves == 1);
        await Act(widget, "next");
        provider.Hold.SetResult(new(MediaPlayerSourceKind.StreamReference, Cloud.Reference));
        await Wait(() => Player(widget) != null);
        Check(provider.Resolves == 2 && Nodes(Snapshot(widget).Root).Single(n => n.Id == "song.name").Text == "Two",
            "Late resolver overrode skip");
        var interrupted = Player(widget)!;
        await Observe(widget, interrupted.Revision, NativePlaybackState.Playing, 250);
        await Wait(() => reports.Any(item => item.LocalAudio && item.Icon != null));
        var late = provider.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Observe(widget, interrupted.Revision, NativePlaybackState.Failed, 300);
        await Wait(() => provider.Resolves == 3);
        await Wait(() => reports.LastOrDefault()?.Icon?.AccessibleName.EndsWith("Loading…") == true);
        var preparing = reports.Last().Icon!;
        Check(preparing.IsValid() && !Nodes(preparing.ToSnapshot().Root.DefaultFocusPresentation!)
            .Any(node => node.Drawing?.UsesAudio == true), "Loading leaked the previous waveform");
        await Act(widget, "tab.Search");
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="tab.Search" && n.IsSelected==true),
            "Renewal blocked navigation");
        await Act(widget, "tab.Library");
        provider.Hold=null;
        await Act(widget, "previous");
        await Wait(()=>Player(widget)!=null);
        var before = Player(widget)!;
        late.SetResult(new(MediaPlayerSourceKind.StreamReference, "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"));
        await pending;
        Check(Player(widget)?.Revision==before.Revision && before.Source.Location==Cloud.Reference &&
            provider.LastFile?.Name=="One.mp3" && Rows(widget)==2 &&
            Nodes(Snapshot(widget).Root).Single(n=>n.Id=="song.name").Text=="One",
            "Late renewal replaced the new song or changed the library");
        provider.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = Observe(widget, before.Revision, NativePlaybackState.Failed, 300);
        await Wait(() => provider.Resolves == 5);
        await Act(widget, "stop");
        provider.Hold.SetResult(new(MediaPlayerSourceKind.StreamReference, Cloud.Reference));
        await retry;
        Check(Player(widget) == null, "Renewal reopened stopped playback");
        provider.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Act(widget, "play.current");
        await Wait(() => provider.Resolves == 6);
        provider.AccountId = "other";
        provider.Hold.SetResult(new(MediaPlayerSourceKind.StreamReference, Cloud.Reference));
        await Wait(() => Nodes(Snapshot(widget).Root).Any(n => n.Text?.Contains("account changed") == true));
        Check(Player(widget) == null && Rows(widget) == 0, "Account isolation");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS skip during resolution and renewal, navigation, renewal after stop and account switch");
}

async Task Damaged()
{
    var state = root.CreateSubdirectory("damaged").FullName;
    var library = new Library();
    library.Import([MusicFile.Remote(new("sample", "id", "1", "Song.flac", 1000))]);
    var song = library.Songs.Values.Single();
    library.Songs[song.Id] = song with { Tags = song.Tags with { Title = "" } };
    await new LibraryStore(state).SaveAsync(LibraryData.Snapshot(library), default);
    var path = Path.Combine(state, "library.json");
    var before = await File.ReadAllTextAsync(path);
    var widget = await Create(state);
    try
    {
        Check(Nodes(Snapshot(widget).Root).Any(n => n.Text?.Contains("protect the original") == true), "Damaged state ignored");
        await Act(widget, "import", Wave(root.FullName, "Temporary"));
        await Wait(() => Rows(widget) == 1);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Check(await File.ReadAllTextAsync(path) == before, "Overwrote damaged state");
    Console.WriteLine("PASS corrupt state left untouched during import and teardown");
}

async Task Ambiguous()
{
    var state = root.CreateSubdirectory("ambiguous").FullName;
    var cloud = new Cloud { Partial = true };
    var widget = await Create(state, cloud);
    try
    {
        await Act(widget, "import", Wave(root.FullName, "One"));
        await Wait(() => Rows(widget) == 1);
        await Act(widget, "sync");
        await Wait(() => Nodes(Snapshot(widget).Root).Any(n => n.Text?.Contains("Partial TorBox") == true));
        Check(Rows(widget) == 2, "Filename-only auto-match");
        await Row(widget, 0, "sources");
        await Row(widget, 1);
        Check(cloud.Resolves == 0 && Nodes(Snapshot(widget).Root).Any(n => n.Id == "confirm.source"), "Review omitted");
        Check(Nodes(Snapshot(widget).Root).Any(n => n.Id == "review.evidence" && n.Text!.Contains("Not enough metadata")),
            "Filename-only choice did not explain why it needs confirmation");
        await Act(widget, "confirm.source");
        await Row(widget, 0);
        await Wait(() => Player(widget)?.Source.Kind == MediaPlayerSourceKind.StreamReference);
        await Act(widget, "stop");
        cloud.Partial = false;
        await Act(widget, "sync");
        await Wait(() => Rows(widget) == 3);
        cloud.Partial = true;
        await Act(widget, "sync");
        await Wait(() => Nodes(Snapshot(widget).Root).Any(n => n.Text?.Contains("Partial TorBox") == true));
        await Act(widget, "tab.Search");
        await Act(widget, "source.TorBox");
        Check(Rows(widget) == 2, "Partial refresh wrongly withdrew last complete page");
        cloud.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        cloud.Hold.SetResult(MediaPlayerSource.LocalFile(Wave(root.FullName, "Wrong authority")));
        await Act(widget, "play.current");
        await Wait(() => Nodes(Snapshot(widget).Root).Any(n => n.Id=="feedback" && n.Text?.Contains("Couldn’t open audio from TorBox") == true));
        Check(Player(widget) == null, "Accepted wrong authority");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS explicit filename-only match, partial refresh, rejected invalid source authority");
}

async Task Exports()
{
    var folder = root.CreateSubdirectory("exports").FullName;
    Wave(folder, "Track");
    var state = root.CreateSubdirectory("export-state").FullName;
    var cloud = new Cloud();
    var m3u = Path.Combine(folder, "Mixtape.m3u8");
    await File.WriteAllLinesAsync(m3u, ["#EXTM3U", "Track.wav", "Missing.wav", "Track.wav",
        "https://example.invalid/track?secret123", @"\\example.invalid\music\track.wav"]);
    var csv = Path.Combine(folder, "From CSV.csv");
    await File.WriteAllLinesAsync(csv, ["Title,Artist,Album,DurationMs,ISRC", "\"One, two\",Artist,Album,1000,USABC2300001",
        "\"One, two\",Artist,Album,1000,USABC2300001"]);
    var widget = await Create(state, cloud);
    try
    {
        await Act(widget, "import", folder);
        await Wait(() => Rows(widget) == 1);
        await Act(widget, "add");
        await Act(widget, "import", m3u);
        await Wait(() => Rows(widget) == 5);
        Check(Nodes(Snapshot(widget).Root).Any(n => n.Id == "review.count" && n.Text!.Contains("3 need")), "Gaps");
        await Act(widget, "music.back");
        await Act(widget, "filter.Playlists");
        Check(Rows(widget) == 0, "Review changed collection");
        await Act(widget, "add");
        await Act(widget, "import", m3u);
        await Wait(() => Rows(widget) == 5);
        await Act(widget, "save.import");
        Check(Rows(widget) == 5 && Player(widget) == null && cloud.Resolves == 0, "Saving started playback");
        await Row(widget, 2);
        await Wait(() => Player(widget) != null);
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Paused, 350);
        var reachable=Snapshot(widget);
        Check(reachable.QuickActions.Single(action=>action.TrayOffer!=null).TrayOffer!.Id=="previous" &&
            Nodes(reachable.Root).Single(n=>n.Id=="main.next").IsDisabled==true,
            "Only Previous has a playable occurrence beyond the missing neighbor");
        var paused = Player(widget)!.Revision;
        await Act(widget,"next");
        Check(Player(widget)?.Revision==paused, "Next discarded playback for a known empty tail");
        await CheckOccurrence(widget);
        await Act(widget,"tab.Now");
        await Row(widget,2,"later");
        await Act(widget,"filter.Playlists");
        await Row(widget,0);
        await CheckOccurrence(widget);
        await Act(widget,"stop");
        Check(Snapshot(widget).QuickActions.All(action=>action.TrayOffer==null),
            "A saved queue exposed background controls after Stop");
        await Row(widget, 1);
        Check(Nodes(Snapshot(widget).Root).Any(n => n.Id == "lookup"), "Gap silently substituted");
        await Act(widget, "tab.Library");
        await Act(widget, "add");
        await Act(widget, "import", csv);
        await Wait(() => Rows(widget) == 2);
        await Act(widget, "save.import");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var library = await new LibraryStore(state).ReadAsync(cloud.AccountId, default);
    var mix = library.Playlists[0].Entries;
    var imported = library.Playlists[1].Entries;
    Check(mix.Length == 5 && mix[0] == mix[2] && library.Songs[mix[1]].Files.Length == 0 &&
        imported[0] == imported[1] && library.Songs[imported[0]].Tags.Title == "One, two", "Saved occurrences");
    Check(!(await File.ReadAllTextAsync(Path.Combine(state, "library.json"))).Contains("example.invalid"), "Export URL leaked");
    Console.WriteLine("PASS M3U and quoted CSV review, cancellation, missing songs, duplicate order, no URL storage");

    static async Task CheckOccurrence(MusicLibraryWidget widget)
    {
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test");
        var list = Nodes(host.CurrentSnapshot.Root).Single(n => n.IndexedCollection != null);
        using var lease = await host.AcquireAsync(list.Id,0,5);
        var badges = lease.Range.Items.Select(item=>Nodes(item.Root).Single(n=>n.Id.EndsWith(".state")).Text).ToArray();
        Check(badges[2] == "Paused" && badges.Count(text=>text=="Paused")==1,
            "Duplicate playlist status: " + string.Join(" | ",badges));
    }
}

async Task Suggestions()
{
    var folder = root.CreateSubdirectory("artist").FullName;
    Wave(folder, "A");
    Wave(folder, "B");
    var state = root.CreateSubdirectory("suggestions").FullName;
    var library = new Library();
    var files = (await LocalMusic.ScanAsync(folder, default)).Files;
    library.Import(files.Select(file => file with { Tags = file.Tags with { Artist = "Artist", Tagged = true } }));
    await new LibraryStore(state).SaveAsync(LibraryData.Snapshot(library), default);
    var widget = await Create(state);
    try
    {
        await Act(widget, "tab.Library");
        await Row(widget, 0);
        await Wait(() => Player(widget) != null);
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Playing);
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Paused, 225);
        await Act(widget, "tab.Home");
        Check(Nodes(Snapshot(widget).Root).Any(n => n.Id == "tab.Discover"), "No offline suggestions");
        await Act(widget, "tab.Discover");
        Check(Rows(widget) == 1, "Already heard track included");
        await Row(widget, 0);
        await Wait(() => Player(widget)?.Source.Location == files[1].Path);
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Paused, 700);
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var reopened = await Create(state);
    try
    {
        await Act(reopened, "tab.Library");
        await Row(reopened, 0, "info");
        Check(Nodes(Snapshot(reopened).Root).Any(n => n.Id == "resume.detail"), "Missing resume command");
        await Act(reopened, "resume.detail");
        await Wait(() => Player(reopened) != null);
        Check(Player(reopened)!.Options.StartPositionMilliseconds == 225, "Other recording replaced saved position");
    }
    finally { await WidgetTestHost.DestroyAsync(reopened); }
    Console.WriteLine("PASS offline artist suggestions and separate per-recording resume after restart");
}

async Task PlayerPanels()
{
    var levels = new byte[AudioEnvelope.WindowCount];
    Check(AudioEnvelope.Contours(levels) is null && AudioEnvelope.Contours(levels.AsSpan(1)) is null,
        "Silence and malformed peaks use native progress");
    Array.Fill(levels, (byte)204);
    Check(AudioEnvelope.Contours(levels) is null, "Constant amplitude does not become a rectangle");
    foreach (var baseline in new byte[]{ 3, 200 })
    {
        Array.Fill(levels, baseline);
        levels[117] = (byte)(baseline + 47);
        var shape = AudioEnvelope.Contours(levels)!;
        Check(shape.IsWellFormed() && shape.FixedStroke && shape.Layers.Count == 2 &&
            shape.Layers.All(l => l.Fill is null && l.Stroke != null && l.Commands?.Count == levels.Length &&
                l.Commands[117].X == 234 && Math.Abs(l.Commands[117].Y-16) == 13 &&
                Math.Abs(l.Commands[116].Y-16) == 1),
            "Both contours keep the transient at the measured time on quiet and loud passages");
    }
    var music = root.CreateSubdirectory("panels").FullName;
    var file = (await LocalMusic.ScanAsync(Wave(music, "Repeat"),default)).Files.Single();
    // Long metadata must not drop the entire report, including the compact waveform.
    // Place a surrogate pair across the visual truncation boundary.
    var longTitle = new string('a', 94) + "\U0001F3B5 extended edition";
    var artist = new string('b', 96) + " orchestra";
    var railState = root.CreateSubdirectory("long-rail").FullName;
    var tracks = new Library();
    tracks.Import([file with { Tags = file.Tags with { Title = longTitle, Artist = artist } }]);
    tracks.ReplaceQueue([Occurrence.Create(tracks.Songs.Keys.Single())], 0);
    await new LibraryStore(railState).SaveAsync(LibraryData.Snapshot(tracks), default);
    var reports = new System.Collections.Concurrent.ConcurrentQueue<WidgetActivity>();
    var rail = await Create(railState, report: reports.Enqueue);
    try
    {
        await Act(rail, "play.current");
        await Wait(() => Player(rail) != null);
        var revision = Player(rail)!.Revision;
        await rail.OnNativePlaybackAsync(new("music.main", revision, NativePlaybackState.Playing, 0, 180000));
        await Wait(() => reports.Any(item => item.LocalAudio && item.Icon != null));
        var icon = reports.Last(item => item.LocalAudio && item.Icon != null).Icon!;
        Check(icon.IsValid() && icon.AccessibleName == longTitle + " · " + artist &&
            Nodes(icon.WideRoot!).Single(n => n.Id == "rail.name").Text == new string('a', 94) + "…" &&
            Nodes(icon.TallRoot!).Single(n => n.Id == "dock.credit").Text == new string('b', 95) + "…" &&
            Nodes(icon.Root).Any(n => n.Drawing?.RailPlaybackRevision == revision),
            "Long titles and credits must keep the spoken detail and current rail signal");
    }
    finally { await WidgetTestHost.DestroyAsync(rail); }
    foreach (int ahead in new[] { 0, 1, 3, 10, 11, Library.QueueLimit - 1 })
    {
        var state = root.CreateSubdirectory("panel-state-" + ahead).FullName;
        var library = new Library();
        library.Import([file]);
        library.ReplaceQueue(Enumerable.Repeat(library.Songs.Keys.Single(), ahead + 1).Select(Occurrence.Create),0);
        await new LibraryStore(state).SaveAsync(LibraryData.Snapshot(library),default);
        var widget = await Create(state);
        try
        {
            await Act(widget,"play.current");
            await Wait(() => Player(widget) != null);
            var original = Player(widget)!;
            var watch = Stopwatch.StartNew();
            var idle = Snapshot(widget);
            var pin = idle.PinnedLayouts.Single(p => p.Id == "music.upcoming");
            ViewNode[] Upcoming(ViewSnapshot view) => Nodes(view.PinnedLayouts.Single(p=>p.Id=="music.upcoming").Root!)
                .Where(n=>n.ActionId?.StartsWith("pin.play.")==true).ToArray();
            Check(Upcoming(idle).Length == Math.Min(ahead,10) && pin.Dock?.Active == false, "Wrong pinned preview length");
            async Task<ViewSnapshot> Select(string id)
            {
                var input = new ControllerInputEvent(ControllerButton.View, ControllerEventPhase.Pressed,
                    ControllerInputContext.PinnedLayoutSelection,SnapshotSequence:1)
                    { IsPinnedLayoutSelected=true, PinnedLayoutId=id, IsDockPanel=true };
                Check(await widget.OnControllerInputAsync(input),"Dock selection declined");
                var view = Snapshot(widget);
                Check(view.PinnedLayouts.Single(p => p.Id == id).Dock?.Active == true, "Dock body was not published");
                return view;
            }
            var player = await Select("music.compact");
            var body = player.PinnedLayouts.Single(p=>p.Id=="music.compact").Root!;
            Check(Nodes(body).Any(n=>n.Id=="music.compact.gain") && Nodes(body).Any(n=>n.Id=="music.compact.shuffle")
                && Nodes(body).Any(n=>n.Id=="music.compact.star") && Nodes(body).Single(n=>n.MediaPlayer!=null).MediaPlayer==original,
                "Playback flyout did not keep its controls or decoder");
            if (ahead == 0)
            {
                Check(Nodes(body).Single(n => n.Id == "music.compact.prev").IsDisabled == true &&
                    Nodes(body).Single(n => n.Id == "music.compact.next").IsDisabled == true,
                    "A single song must not offer unavailable neighbors");
            }
            var queue = await Select("music.upcoming");
            var rows=Upcoming(queue);
            Check(rows.Length==Math.Min(10,ahead) && rows.Select(n=>n.Id).Distinct().Count()==rows.Length,
                "Wrong dock preview length or duplicate identity");
            watch.Stop();
            Console.WriteLine($"Queue {ahead+1}, two panel selections including snapshot validation {watch.ElapsedMilliseconds} ms, {SnapshotJson.Serialize(queue).Length} bytes");
            if (ahead == Library.QueueLimit - 1 && args.Contains("--panel-cost"))
            {
                var dismiss = new ControllerInputEvent(ControllerButton.View, ControllerEventPhase.Pressed,
                    ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: 1) { IsPinnedLayoutSelected = false };
                var times = new List<double>();
                for (int pass = 0; pass < 3; pass++)
                {
                    times.Clear();
                    long allocated = GC.GetTotalAllocatedBytes(true);
                    for (int i = 0; i < 40; i++)
                    {
                        var start = Stopwatch.GetTimestamp();
                        Check(await widget.OnControllerInputAsync(dismiss), "Dismissal rejected");
                        var opened = await Select("music.upcoming");
                        Check(Upcoming(opened).Length == 10 && Player(widget) == original,
                            "Repeated panel selection changed player or lost rows");
                        times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    }
                    times.Sort();
                    long per = (GC.GetTotalAllocatedBytes(true) - allocated) / 40 / 1024;
                    Console.WriteLine($"PERF reopen-panel pass={pass} n=40 p50={times[19]:F2} p95={times[37]:F2} alloc={per}KiB " +
                        $"retained={GC.GetTotalMemory(true)/1024}KiB private={Process.GetCurrentProcess().PrivateMemorySize64/1048576}MiB");
                }
            }
            if (ahead == 10)
            {
                var ordered = rows.Select(row => row.Id).ToArray();
                await Act(widget,"shuffle");
                var shuffled = Upcoming(Snapshot(widget)).Select(row => row.Id).ToArray();
                Check(shuffled.Length == 10 && ordered.ToHashSet().SetEquals(shuffled),
                    "Shuffle lost or duplicated an upcoming occurrence");
                var moved = Array.FindIndex(ordered, value => shuffled[Array.IndexOf(ordered, value)] != value);
                if (moved >= 0)
                {
                    await Act(widget, rows[moved].ActionId!);
                    Check(Upcoming(Snapshot(widget)).Select(row => row.Id).SequenceEqual(shuffled) &&
                        Player(widget) == original, "Stale occurrence or position changed playback after shuffle");
                }
                await Act(widget,"shuffle");
                Check(Upcoming(Snapshot(widget)).Select(row => row.Id).SequenceEqual(ordered),
                    "Disabling shuffle did not restore preview order");
            }
            if(ahead==11)
            {
                var stale = rows[3].ActionId!;
                await Select("music.compact");
                await Act(widget, stale);
                Check(Upcoming(Snapshot(widget)).First().Id == rows[0].Id, "Retired Up next panel changed the song");
                rows=Upcoming(await Select("music.upcoming"));
                await Act(widget, stale);
                Check(Upcoming(Snapshot(widget)).First().Id == rows[0].Id, "Previous Up next selection survived reopening");
                var target=library.Queue[10].Id;
                Check(rows[9].Id=="upcoming."+target,"Wrong duplicate at preview boundary");
                await Act(widget,rows[9].ActionId!);
                await Wait(()=>Player(widget)?.Revision > original.Revision);
                Check(Upcoming(Snapshot(widget)).Single().Id=="upcoming."+library.Queue[11].Id,"Row eleven did not advance");
                var current=Player(widget)!;
                await Act(widget,rows[0].ActionId!);
                Check(Player(widget)==current,"Stale row restarted playback");
                await Act(widget,"pin.star."+target);
                Check(Nodes(Snapshot(widget).PinnedLayouts.Single(p=>p.Id=="music.cover").Root!).Single(n=>n.Id=="music.cover.star").IsSelected==true,
                    "Star not shared between panels");
                await Act(widget,"repeat");
                Check(Upcoming(Snapshot(widget)).Length==10,"Wrap did not fill preview");
                var beforeMove = Upcoming(Snapshot(widget)).Single(row => row.Id == "upcoming." + library.Queue[3].Id);
                var priorRemove = beforeMove.ContextActions.Single(item => item.ActionId.StartsWith("pin.remove.")).ActionId;
                await Act(widget, beforeMove.ContextActions.Single(item => item.ActionId.StartsWith("pin.next.")).ActionId);
                var promoted = Upcoming(Snapshot(widget))[0];
                Check(promoted.Id==beforeMove.Id,"Play next selected wrong occurrence");
                await Act(widget, priorRemove);
                Check(Upcoming(Snapshot(widget))[0].Id==promoted.Id,"Stale menu removed a reordered song");
                var result = Snapshot(widget);
                Check(Nodes(result.PinnedLayouts.Single(pin => pin.Id == "music.upcoming").Root!).Any(n=>n.Id=="queue.feedback") &&
                    Nodes(result.Root).All(n=>n.Id!="queue.feedback"), "Play next toast escaped its scope");
                await Act(widget, promoted.ContextActions.Single(item => item.ActionId.StartsWith("pin.remove.")).ActionId);
                Check(Upcoming(Snapshot(widget)).All(n=>n.Id!="upcoming."+library.Queue[3].Id),"Removed row persisted");
                await Act(widget,"repeat");
                Check(Upcoming(Snapshot(widget)).Single().Id == "upcoming." + library.Queue[11].Id && Player(widget)==current,
                    "Repeat one should keep the manual neighbor without wrapping or switching playback");
                await Act(widget,"settings");
                await Act(widget,"source.waveform");
                await Act(widget,"settings.close");
                var plain=Snapshot(widget);
                Check(plain.PinnedLayouts.All(layout=>!Nodes(layout.Root!).Any(n=>n.Drawing?.SliderTrack!=null)) &&
                    Nodes(plain.Root).Any(n=>n.Drawing?.SliderTrack!=null),"Pin waveform setting affected main player");
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    {
        var state = root.CreateSubdirectory("panel-no-source").FullName;
        var library = new Library();
        library.Import([file]);
        var current = Occurrence.Create(library.Songs.Keys.Single());
        var missing = new Recording(Guid.NewGuid().ToString("N"), new Tags("No source","Artist","Release"), []);
        library.Add(missing);
        var entry = Occurrence.Create(missing.Id);
        library.ReplaceQueue([current, entry], 0);
        await new LibraryStore(state).SaveAsync(LibraryData.Snapshot(library),default);
        var widget = await Create(state);
        try
        {
            await Act(widget, "play.current");
            await Wait(() => Player(widget) != null);
            var playing = Player(widget)!;
            Check(await widget.OnControllerInputAsync(new ControllerInputEvent(ControllerButton.View, ControllerEventPhase.Pressed,
                ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: 1)
                { IsPinnedLayoutSelected = true, PinnedLayoutId = "music.upcoming" }), "Up next pin selection declined");
            var panel = Snapshot(widget).PinnedLayouts.Single(p => p.Id == "music.upcoming").Root!;
            var remove = Nodes(panel).Single(n => n.Id == "upcoming." + entry.Id + ".remove").ActionId!;
            Check(remove.StartsWith("pin.remove.") && !Nodes(panel).Any(n => n.ActionId?.StartsWith("pin.play.") == true),
                "Missing source row has the wrong commands");
            await Act(widget,remove.Replace("pin.remove.", "pin.play."));
            await Act(widget,remove);
            Check(Player(widget) == playing && Nodes(Snapshot(widget).PinnedLayouts.Single(p =>
                p.Id == "music.upcoming").Root!).Any(n => n.Id == "music.upcoming.end"),
                "Missing source must be removable without interrupting playback");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
    Console.WriteLine("PASS bounded player pin and dock controls, duplicate, wrap, stale selection, missing source and shared preferences");
}

async Task QueueSelection()
{
    var folder = root.CreateSubdirectory("queue-playback").FullName;
    var path = Wave(folder, "Quiet");
    var file = (await LocalMusic.ScanAsync(path, default)).Files.Single();
    var state = root.CreateSubdirectory("queue-playback-state").FullName;
    var library = new Library();
    library.Import([file]);
    library.ReplaceQueue(Enumerable.Repeat(library.Songs.Keys.Single(), 80).Select(Occurrence.Create), 78);
    await new LibraryStore(state).SaveAsync(LibraryData.Snapshot(library), default);
    var widget = await Create(state);
    try
    {
        var scope = Snapshot(widget).ActiveInputScopeId;
        foreach (var tab in new[] { "Library", "Discover", "Home", "Search", "Now", "Library" })
        {
            await Act(widget, "tab." + tab);
            var screen = Snapshot(widget);
            var tabs = Nodes(screen.Root).Single(n => n.Id == "tabs").Children;
            Check(screen.ActiveInputScopeId == scope &&
                tabs.Single(n => n.IsSelected == true).Id == "tab." + tab &&
                tabs[0].Focus?.Left == "tab.Now" && tabs[^1].Focus?.Right == "tab.Home",
                "Root switch replaced the tab scope, lost selection or broke D-pad wrap: " + tab);
        }
        await Row(widget,0,"play.next");
        await Act(widget, "tab.Now");
        Check(Rows(widget)==81,"Play next did not insert into the existing queue");
        await Row(widget,79,"remove");
        Check(Rows(widget)==80,"Removing the inserted occurrence changed the original queue");
        var view = Snapshot(widget);
        Check(!OffersStop(view) && !Nodes(view.Root).Any(node => node.Id == "stop") &&
            Nodes(view.Root).Single(n => n.Id == "tab.Now").IsSelected == true &&
            view.ScrollRevealRequest?.IndexedItem is { Index: 78 } first && first.ItemKey == library.Queue[78].Id,
            "Missing current occurrence reveal or inactive controls");
        // Return focus intentionally takes priority over the now-playing
        // reveal after leaving Details. Re-enter the tab for the reveal check.
        await Row(widget,23,"info");
        await Act(widget,"play.detail");
        await Wait(()=>Player(widget)!=null);
        await Act(widget,"music.back");
        await Act(widget,"tab.Library");
        await Act(widget,"tab.Now");
        Check(Rows(widget)==80 && Snapshot(widget).ScrollRevealRequest?.IndexedItem?.ItemKey==library.Queue[23].Id,
            "Details did not select the exact duplicate");
        await Row(widget,78,"info");
        Check(Nodes(Snapshot(widget).Root).Any(n=>n.Id=="play.detail"),"Distinct queue occurrence lost Play");
        await Act(widget,"play.detail");
        await Wait(()=>Player(widget)!=null);
        await Act(widget,"music.back");
        await Act(widget,"tab.Library");
        await Act(widget,"tab.Now");
        Check(Rows(widget)==80 && Snapshot(widget).ScrollRevealRequest?.IndexedItem?.ItemKey==library.Queue[78].Id,
            "Opening a duplicate by its details replaced the queue");
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Ended);
        var last = Snapshot(widget);
        Check(last.ScrollRevealRequest?.IndexedItem is { Index: 79 } next && next.ItemKey == library.Queue[79].Id &&
            OffersStop(last) && Player(widget)!=null, "Next duplicate occurrence did not become current with Stop in its menu");
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Ended);
        var ended = Snapshot(widget);
        Check(ended.ScrollRevealRequest?.IndexedItem?.Index == 79 && !OffersStop(ended) && Player(widget)==null,
            "Lost current entry or retained Stop at queue end");
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test");
        using var lease = await host.AcquireAsync("music.list.Now", 78, 2);
        Check(lease.Range.Items[0].Root.IsSelected != true && lease.Range.Items[1].Root.IsSelected == true,
            "Stopped selection highlighted the wrong duplicate");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    Console.WriteLine("PASS normalized quiet waveform, native tab state, duplicate queue reveal and stopped selection");
}

async Task EarlySkip()
{
    var local = await Create(root.CreateSubdirectory("first-failure").FullName);
    try
    {
        var folder = root.CreateSubdirectory("one-local-song").FullName;
        Wave(folder, "First");
        await Act(local, "import", folder);
        await Wait(() => Rows(local) > 0);
        await Act(local, "tab.Library");
        await Row(local, 0);
        await Wait(() => Player(local) != null);
        var original = Player(local)!;
        Check(Snapshot(local).PinnedLayouts.Count == 4, "No player before first decoder event");
        await Observe(local, original.Revision, NativePlaybackState.Failed);
        var failed = Snapshot(local);
        Check(failed.PinnedLayouts.Count == 4 && failed.PinnedLayouts.All(pin =>
            pin.InitialFocusId == pin.Id + ".play" &&
            Nodes(pin.Root!).Any(n => n.Text == "Couldn’t play this local file.") &&
            Nodes(pin.Root!).Any(n => n.Id == pin.InitialFocusId && n.Glyph == WidgetGlyph.Refresh &&
                n.ActionId?.StartsWith("pin.retry.") == true)),
            "First decoder failure withdrew an already published pin");
        var retryCommand = Nodes(failed.PinnedLayouts[0].Root!).Single(n => n.Glyph == WidgetGlyph.Refresh).ActionId!;
        await Act(local, retryCommand);
        await Wait(() => Player(local) is { } retry && retry.Revision > original.Revision);
        await Observe(local, original.Revision, NativePlaybackState.Failed);
        Check(Player(local)?.Source.Location == original.Source.Location, "Stale failure replaced the retry");
        await Observe(local, Player(local)!.Revision, NativePlaybackState.Failed);
        await Act(local, retryCommand);
        Check(Player(local) == null && Snapshot(local).PinnedLayouts.Count == 4 && Snapshot(local).PinnedLayouts.All(pin =>
            Nodes(pin.Root!).Any(n => n.Glyph == WidgetGlyph.Refresh && n.ActionId != retryCommand)),
            "Old Retry targeted a different failed attempt");
        await Act(local, "stop");
        Check(Snapshot(local).PinnedLayouts.Count == 0, "Stop kept a failed session alive");
    }
    finally { await WidgetTestHost.DestroyAsync(local); }
    var cloud = new Cloud();
    var widget = await Create(root.CreateSubdirectory("early-skip").FullName, cloud);
    try
    {
        await Act(widget, "sync");
        await Wait(() => Rows(widget) > 0);
        await Act(widget, "tab.Library");
        await Row(widget, 0);
        await Wait(() => Player(widget) != null);
        var first = Player(widget)!.Revision;
        Check(Snapshot(widget).PinnedLayouts.Count == 4, "No player before skip");
        // A user can change songs as soon as the transport appears, before
        // the asynchronous first Playing / Paused report reaches the widget.
        cloud.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Act(widget, "next");
        await Wait(() => cloud.Resolves >= 2);
        await Observe(widget, first, NativePlaybackState.Playing);
        var loading = Snapshot(widget);
        Check(loading.PinnedLayouts.Count == 4, "Early skip retired the pins");
        foreach (var pin in loading.PinnedLayouts)
        {
            var nodes = Nodes(pin.Root!).ToArray();
            Check(nodes.All(n => n.MediaPlayer == null && n.PlaybackBinding == null), "Stale playback binding");
            Check(nodes.Any(n => n.Id == pin.Id + ".play" && n.IsBusy == true && n.IsDisabled != true),
                "Loading replaced the focused play action in " + pin.Id);
            if (pin.Id == "music.cover")
                Check(nodes.Any(n => n.Id == "music.cover.volume"), "Volume row collapsed on skip");
        }
        cloud.Hold.SetResult(new(MediaPlayerSourceKind.StreamReference, Cloud.Reference));
        await Wait(() => Player(widget)?.Revision > first);
        Check(Snapshot(widget).PinnedLayouts.All(pin => Nodes(pin.Root!).Any(n =>
            n.Id == pin.Id + ".play" && n.PlaybackBinding != null && n.IsBusy != true)), "Play binding did not return");
        Console.WriteLine("PASS early skip keeps four layouts, stable play focus target and volume space without stale bindings");
    }
    finally
    {
        cloud.Hold?.TrySetCanceled();
        await WidgetTestHost.DestroyAsync(widget);
    }
}

async Task Timeout()
{
    var cloud = new Cloud();
    var widget = await Create(root.CreateSubdirectory("timeout").FullName, cloud);
    try
    {
        await Act(widget, "sync");
        await Wait(() => Rows(widget) > 0);
        await Act(widget, "tab.Library");
        await Row(widget, 0);
        await Wait(() => Player(widget) != null);
        await Observe(widget,Player(widget)!.Revision,NativePlaybackState.Playing);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        cloud.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var watch = Stopwatch.StartNew();
        await Observe(widget, Player(widget)!.Revision, NativePlaybackState.Ended).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
        var timedOut = Snapshot(widget);
        Check(Player(widget) == null && Nodes(timedOut.Root).Any(n => n.Text?.Contains("timed out") == true && n.Text.Contains("TorBox")) &&
            timedOut.PinnedLayouts.Count == 4 && timedOut.PinnedLayouts.All(p =>
                Nodes(p.Root!).Any(n => n.Id == p.Id+".unavailable" && n.Text?.Contains("TorBox")==true) &&
                Nodes(p.Root!).Any(n => n.Id == p.Id+".play" && n.Glyph == WidgetGlyph.Refresh) &&
                Nodes(p.Root!).All(n => n.MediaPlayer==null && n.PlaybackBinding==null)),
            "Hidden stream timeout lost the source, exposed stale controls or failed to offer retry");
        cloud.Hold.SetResult(new(MediaPlayerSourceKind.StreamReference, Cloud.Reference));
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        Check(Player(widget) == null, "Late timeout reply reopened playback");
        await Act(widget, "play.current");
        await Wait(() => Player(widget) != null);
        Console.WriteLine($"PASS non-cooperative hidden resolver timeout and explicit retry in {watch.ElapsedMilliseconds} ms");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

async Task Stress(bool measureQueue = false)
{
    var state=root.CreateSubdirectory("scale").FullName;
    var library=new Library { Account="synthetic-account" };
    library.Import(Enumerable.Range(0,Library.Capacity).Select(i=> MusicFile.Remote(
        new("synthetic-account",i.ToString(),"1",$"Recording {i:D5}.flac",4096,
            $"Album {i/10:D4}",$"Artist {i/100:D3}",$"Recording {i:D5}",DurationMs:180000))));
    string[] ids=library.Songs.Keys.ToArray();
    for (int i=0;i<5;i++)
        library.Playlists.Add(new(Guid.NewGuid().ToString("N"),"List "+i,ids.ToArray()));
    library.ReplaceQueue(ids.Take(1000).Select(Occurrence.Create),0);
    var store=new LibraryStore(state);
    await store.SaveAsync(LibraryData.Snapshot(library),default);
    Check(ids.Length==20000 && library.Playlists.Sum(p=>p.Entries.Length)==100000,"Wrong fixture");
    string Memory() => $"managed={GC.GetTotalMemory(false)/1048576}MiB private={Process.GetCurrentProcess().PrivateMemorySize64/1048576}MiB";
    long invalidations = 0;
    async Task Measure(string name,int count,Func<int,Task> test)
    {
        long before = Interlocked.Read(ref invalidations);
        var times=new List<(double Elapsed,double Pause)>(count);
        int collections=GC.CollectionCount(0);
        long allocated=GC.GetTotalAllocatedBytes(true);
        for(int i=0;i<count;i++)
        {
            var startPause=GC.GetTotalPauseDuration();
            var start=Stopwatch.GetTimestamp();
            await test(i);
            times.Add((Stopwatch.GetElapsedTime(start).TotalMilliseconds,(GC.GetTotalPauseDuration()-startPause).TotalMilliseconds));
        }
        var per=(GC.GetTotalAllocatedBytes(true)-allocated)/count/1024;
        int collected=GC.CollectionCount(0)-collections;
        times.Sort();
        var p95=times[(int)Math.Ceiling(count*.95)-1];
        Console.WriteLine($"PERF {name} n={count} invalidations={Interlocked.Read(ref invalidations)-before} median={times[count/2].Elapsed:F1}ms p95={p95.Elapsed:F1}ms alloc={per}KiB {Memory()} " +
            $"collections={collected} p95samplePause={p95.Pause:F1}ms max={times[^1].Elapsed:F1}ms maxSamplePause={times[^1].Pause:F1}ms");
    }
    const int iterations=100;
    var provider=new Cloud();
    MusicLibraryWidget widget=null!;
    await Measure("first-open",1,async _=>widget=await Create(state,provider));
    widget.Invalidated += (_, _) => Interlocked.Increment(ref invalidations);
    try
    {
        await Measure("library",1,_=>Act(widget,"tab.Library"));
        Check(Rows(widget)==20000 && Nodes(Snapshot(widget).Root).Count()<125,"Unbounded row realization");
        using(var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"library.test"))
            await Measure("viewport",25,async i=>{
                using var lease=await host.AcquireAsync("music.list.Library",i%2==0 ? 19990 : i*571,10);
                Check(lease.Range.Items.Count==10,"Wrong tail window");
            });
        await Act(widget,"tab.Search");
        await Measure("selective",18,async i=>{await Act(widget,"search",$"{19999-i:D5}");Check(Rows(widget)==1,"Wrong selective result");});
        // All combines the matching groups with recordings. Preserve the original song-only performance case, too.
        await Act(widget,"search","Artist");
        Check(Rows(widget)==20200,"All should include 200 artists and 20,000 recordings");
        await Act(widget,"type.Songs");
        Check(Rows(widget)==20000,"Song filter dropped matches");
        await Measure("broad",10,async i=>{await Act(widget,"search",i%2==0?"Recording":"Artist");Check(Rows(widget)==20000,"Wrong broad result");});
        await Measure("albums",5,async i=>{await Act(widget,"filter.Albums");Check(Rows(widget)==2000,"Album count");});
        await Act(widget,"filter.Playlists");
        await Measure("playlist",1,async _=>{await Row(widget,0);Check(Rows(widget)==20000,"Wrong long playlist");});
        Check(provider.Resolves==0,"Browsing opened remote files");
        await Measure("select-middle",1,async _=>{await Row(widget,10000);await Wait(()=>Player(widget)!=null);});
        await Act(widget,"tab.Now");
        Check(Rows(widget)==20000,"Selection truncated the 20,000-song queue");
        await Measure("next",12,async _=>{var previous=Player(widget)!.Revision;await Act(widget,"next");await Wait(()=>Player(widget)?.Revision>previous);});
        Check(provider.Resolves==13,"Queue prefetch or duplicate playback");
        if (args.Contains("--search-cost"))
        {
            await Act(widget,"tab.Search");
            await Act(widget,"search","Artist");
            await Act(widget,"type.Songs");
            await Act(widget,"source.TorBox");
            var revision = Player(widget)!.Revision;
            await Observe(widget,revision,NativePlaybackState.Playing);
            void CheckCount() => Check(Rows(widget)==20000 && provider.Resolves==13,"A state change altered search membership or resolved audio");
            CheckCount();
            await Measure("search-playback",32,i=>Observe(widget,revision,
                i%2==0?NativePlaybackState.Paused:NativePlaybackState.Playing).AsTask());
            CheckCount();
            using var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"search.cost");
            using var lease = await host.AcquireAsync("music.list.Search",10011,3);
            Check(lease.Range.Items.Select(x=>x.Root.IsSelected==true).SequenceEqual(new[]{false,true,false}) &&
                Nodes(lease.Range.Items[1].Root).Any(n=>n.Text=="Playing"),"Playing indicator drifted in search");
        }
        if (measureQueue)
        {
            // Isolate the harness overhead. The usual Next check builds and
            // validates four snapshots per press. Also measure a single worker
            // presentation and validate its resulting revision after each step.
            await Measure("snapshot-checked",iterations,_=>{ Snapshot(widget); return Task.CompletedTask; });
            await Measure("snapshot-render",iterations,_=>{ widget.RenderSnapshot("library.test",1); return Task.CompletedTask; });
            await Measure("next-checked",iterations,async _=>{
                var previous=Player(widget)!.Revision;
                await Act(widget,"next");
                await Wait(()=>Player(widget)?.Revision>previous);
            });
            var last=Snapshot(widget);
            await Measure("next-once",iterations,async _=>{
                var previous=Nodes(last.Root).Single(n=>n.Id=="music.main").MediaPlayer!.Revision;
                await widget.OnActionAsync(new("next","next",InputScopeId:last.ActiveInputScopeId));
                last=Snapshot(widget);
                Check(Nodes(last.Root).SingleOrDefault(n=>n.Id=="music.main")?.MediaPlayer?.Revision>previous,
                    "The immediate test source did not complete in one presentation");
            });
            Check(provider.Resolves==13+iterations*2,"Unexpected provider work during timed switches");
        }
    }
    finally {await WidgetTestHost.DestroyAsync(widget);}
    await Measure("reopen",1,async _=>widget=await Create(state,provider));
    Check(Player(widget)==null && provider.Resolves==13+(measureQueue ? iterations*2 : 0),"Unexpected reopen playback");
    await WidgetTestHost.DestroyAsync(widget);
    Console.WriteLine("PASS full-scale library, five 20k playlists, queue, demand, teardown");
    var folder=root.CreateSubdirectory("real-scan").FullName;
    var payload=new byte[AudioTags.MetadataBytes+8192];
    for(int i=0;i<1000;i++) File.WriteAllBytes(Path.Combine(folder,$"Song {i:D4}.flac"),payload);
    var local = new Library();
    await Measure("scan-1k-files",1,async _=>{
        var first=await LocalMusic.ScanAsync(folder,default);
        Check(first.TagsRead==1000 && !first.Partial && first.Files.Count==1000,"Incomplete initial folder scan");
        local.Import(first.Files);
    });
    var known=local.Songs.Values.ToArray();
    await Measure("rescan-1k-files",3,async _=>{
        var again=await LocalMusic.ScanAsync(folder,default,known);
        Check(again.TagsRead==0 && again.Files.Count==1000,"Rescan reopened unchanged files");
    });
    File.AppendAllText(Path.Combine(folder,"Song 0010.flac"),"edited");
    File.Delete(Path.Combine(folder,"Song 0999.flac"));
    var update=await LocalMusic.ScanAsync(folder,default,known);
    Check(update.TagsRead==1 && update.Files.Count==999,"Wrong delta scan");
    local.Import(update.Files,f=>f.Folder==folder);
    var reopened=LibraryData.Snapshot(local).Restore(null);
    Check(reopened.Songs.Values.Count(song=>reopened.Selected(song)!=null)==999,"Stale file came back");
    Console.WriteLine("PASS rescan of 1,000 real files read one changed header and retained a removed file as unavailable");
}

async Task Pressure(int budget=4, int? discoverSize=null)
{
    if (!OperatingSystem.IsWindows()) return;
    var data=root.CreateSubdirectory("pressure"+budget).FullName;
    var service=new MusicAddon(Guid.NewGuid().ToString("N"),"test","Test","https://test.example/a",[],
        ["stream","search","catalog"],[new("new","New","track")]);
    new MusicSourceStore(data).Save([..MusicAddon.Defaults(false),service,service with
        {Key=Guid.NewGuid().ToString("N"),BaseUrl="https://test.example/b"}]);
    var library=new Library { Preferences=new(MemoryMiB:budget) };
    for(int i=0;i<(discoverSize ?? 20000);i++)
        library.Add(new(Guid.NewGuid().ToString("N"),new("Song "+i,"Artist","Record "+(i/10),DurationMs:180000),[]));
    library.Playlists.Add(new(Guid.NewGuid().ToString("N"),"Imported",library.Songs.Keys.ToArray()));
    await new LibraryStore(data).SaveAsync(LibraryData.Snapshot(library),default);
    int metadata=0,stream=0,catalog=0,active=0,peak=0;
    bool holdPlayback=false;
    var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    List<long> clock=[];
    var api = new EclipseMusic { Get=async (url,ct)=>{
        lock(clock)
        {
            clock.Add(Environment.TickCount64);
            peak=Math.Max(peak,++active);
        }
        try
        {
            if (url.AbsolutePath.Contains("/stream/"))
            {
                Interlocked.Increment(ref stream);
                if(holdPlayback) { pending.TrySetResult(); await late.Task; }
                return """{"url":"https://audio.example/stream"}"""u8.ToArray();
            }
            if(url.AbsolutePath.Contains("/catalog/"))
            {
                Interlocked.Increment(ref catalog);
                return Encoding.UTF8.GetBytes("{\"items\":["+string.Join(',',Enumerable.Range(0,100).Select(
                    i=>"{\"id\":\""+i+"\",\"title\":\"Page\",\"artist\":\"Test\"}"))+"]}");
            }
            Interlocked.Increment(ref metadata);
            await Task.Delay(420,ct);
            var text=Uri.UnescapeDataString(url.Query);
            var number=text.StartsWith("?q=Artist Song ") && int.TryParse(text[15..],out var n) ? n : 0;
            return Encoding.UTF8.GetBytes("{\"tracks\":[{\"id\":\""+number+"\",\"title\":\"Song "+number+
                "\",\"artist\":\"Artist\",\"duration\":180,\"album\":\"Record "+(number/10)+"\"}]}");
        }
        finally {lock(clock)active--;}
    }};
    var widget=WidgetTestHost.Attach(new MusicLibraryWidget(data){Eclipse=api,PrepareStream=(_,_)=>ValueTask.FromResult(
        new MediaPlayerSource(MediaPlayerSourceKind.StreamReference,Guid.NewGuid().ToString("N")))},new WidgetTestHostServicesBuilder().Build());
    bool Has(string key)=>Nodes(Snapshot(widget).Root).Any(n=>n.Id==key);
    try
    {
        var ready=Stopwatch.StartNew();
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        await Wait(()=>Has("intro.play"));
        var first=ready.ElapsedMilliseconds;
        await Task.Delay(2800);
        Check(metadata==5 && stream==0 && catalog==0,"Expected one lookup per featured edition, no account fan-out: "+metadata);
        if (discoverSize is int size)
        {
            using var process=Process.GetCurrentProcess();
            var initial=process.PrivateMemorySize64;
            ready.Restart();
            await Act(widget,"tab.Discover");
            Check(Has("mix.all"),"No visible local mix");
            var local=ready.ElapsedMilliseconds;
            await Wait(()=>Has("shelf.0") && Has("shelf.1"));
            var both=ready.ElapsedMilliseconds;
            await Act(widget,"discover.mix");
            Check(Rows(widget)==40,"Missing Discover songs");
            var windows=new List<double>();
            using(var host=WidgetTestHost.CreateIndexedCollectionHost(widget,"discover.size"))
            {
                for(int i=0;i<20;i++)
                {
                    var tick=Stopwatch.GetTimestamp();
                    using var lease=await host.AcquireAsync("music.list.Mix",i%4*10,10);
                    Check(lease.Range.Items.Count==10,"Discover viewport missing records");
                    windows.Add(Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
                }
            }
            await Act(widget,"music.back");
            Check(Has("mix.all") && Has("shelf.1") && catalog==2 && metadata==5 && stream==0,
                "Discover returned to the wrong list or issued redundant requests");
            windows.Sort();
            process.Refresh();
            var bytes=new DirectoryInfo(data).EnumerateFiles("*",SearchOption.AllDirectories).Sum(f=>f.Length);
            Console.WriteLine($"Discover {size} ready={first}ms mix={local}ms both={both}ms windows median={windows[10]:F2}ms p95={windows[18]:F2}ms private={process.PrivateMemorySize64/1048576d:F1}MiB delta={(process.PrivateMemorySize64-initial)/1048576d:F1}MiB disk={bytes}B catalog={catalog} stream={stream}");
            return;
        }
        for(int i=0;i<5;i++)
        {
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
            await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        }
        await Task.Delay(800);
        Check(metadata==5 && stream==0,"Reopen refetched missing artwork");
        await Act(widget,"tab.Search");
        for (int i=0;i<25;i++) await Act(widget,"search","NoSuchSong"+i);
        await Wait(()=>Rows(widget)==2);
        for (int i=0;i<8;i++) await Act(widget,"search","NoSuchSong24");
        await Task.Delay(800);
        Check(metadata==(budget==0 ? 9 : 7) && stream==0,"Search was not coalesced: "+metadata);
        int beforeMix = metadata;
        var discover = Stopwatch.StartNew();
        await Act(widget,"tab.Discover");
        long openMix = discover.ElapsedMilliseconds;
        Check(Has("mix.all"),"20k first import has no local mix");
        await Wait(()=>Has("shelf.0") && Has("shelf.1"));
        discover.Restart();
        await Act(widget,"discover.mix");
        Check(Rows(widget)==40 && metadata==beforeMix && stream==0,"20k expanded mix changed size or contacted a song source");
        await Act(widget,"music.back");
        Check(Has("mix.all") && Has("shelf.1") && catalog==2,"Back repeated shelf work or lost the mix");
        Console.WriteLine($"Discover 20k open {openMix} ms, See all and Back {discover.ElapsedMilliseconds} ms, zero song lookups");
        await Act(widget,"shelf.more."+Library.Id(service.Key,"new"));
        await Wait(()=>catalog==3 && !Has("shelf.0.more"));
        Check(stream==0 && catalog==3,"Repeated page kept growing or fetched audio");
        await Act(widget,"tab.Home");
        await Act(widget,"home.play");
        await Wait(()=>Player(widget)!=null);
        Check(stream==1,"Starting playlist resolved more than the current occurrence");
        for(int i=0;i<20;i++) await Act(widget,"next");
        await Wait(()=>Player(widget)!=null);
        await Act(widget,"stop");
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Background);
        await Task.Delay(700);
        var settled=clock.Count;
        await Task.Delay(1000);
        Check(clock.Count==settled && active==0,"Hidden worker kept fetching");
        Check(stream<=3 && metadata<=13,"Skip burst flooded playback or metadata: "+stream+"/"+metadata);
        var spacing=clock.Zip(clock.Skip(1),(a,b)=>b-a).Min();
        Check(spacing>=265 && peak<=4,"Rate/concurrency limit violated: "+spacing+"ms "+peak);
        await WidgetTestHost.SetLifecycleStateAsync(widget,WidgetLifecycleState.Interactive);
        holdPlayback=true;
        await Act(widget,"play.current");
        await pending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        int initialCalls = stream;
        var waiting = Snapshot(widget);
        Check(Has("main.next") && Has("main.prev") && Has("main.volume") && Has("main.progress") &&
            Has("preparing.name") && OffersStop(waiting) && Nodes(waiting.Root).All(n=>n.ActionId!="stop"),
            "Hung provider displaced the transport or exposed Stop outside More options");
        await Act(widget,"play.current");
        Check(initialCalls==stream,"Repeated play request duplicated preparation");
        holdPlayback=false;
        await Act(widget,"next");
        await Wait(()=>Player(widget)!=null);
        var winner=Player(widget)!.Revision;
        late.SetResult();
        await Task.Delay(400);
        Check(Player(widget)?.Revision==winner && stream==initialCalls+1,"Late preparation replaced winner or triggered another request");
        await Act(widget,"stop");
        Console.WriteLine($"Budget {budget} MiB, cached {api.CachedBytes} bytes, managed {GC.GetTotalMemory(false)/1048576} MiB, private {Process.GetCurrentProcess().PrivateMemorySize64/1048576} MiB");
        Console.WriteLine($"PASS pressure 20k imports, 5 reopens, 33 searches, 20 rapid skips. metadata={metadata} shelf={catalog} stream={stream} (includes 2 slow-provider tests) peak={peak} minSpacing={spacing}ms hidden=0");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    int calls=0;
    var covers=new EclipseMusic {Get=async (_,ct)=>{
        Interlocked.Increment(ref calls);
        await Task.Delay(50,ct);
        var bytes=new byte[1024*1024];bytes[0]=255;bytes[1]=216;bytes[2]=255;bytes[^2]=255;bytes[^1]=217;
        return bytes;
    }};
    covers.SetMemoryBudget(budget * 1048576);
    var results=await Task.WhenAll(Enumerable.Range(0,24).Select(_=>covers.ArtworkAsync("https://cdn.example/1",default)));
    Check(calls==1 && results.All(r=>r!=null),"Cover requests not shared");
    for(int i=2;i<=8;i++) await covers.ArtworkAsync("https://cdn.example/"+i,default);
    Check(covers.CachedBytes==budget*1048576,"Artwork cache not bounded");
    covers.Forget();
    Check(covers.CachedBytes==0,"Source change retained cached replies");
    Console.WriteLine($"PASS 24 identical covers shared a single request. Cache bounded at {budget} MiB and cleared on reset.");
}

async Task Large()
{
    var state = root.CreateSubdirectory("large").FullName;
    var library = new Library();
    library.Import(Enumerable.Range(0, 10000).Select(i => MusicFile.Remote(
        new("synthetic-account", i.ToString(), "1", $"Track {i:D5}.flac", 4096, Album: "Fixture"))));
    await new LibraryStore(state).SaveAsync(LibraryData.Snapshot(library), default);
    var watch = Stopwatch.StartNew();
    var widget = await Create(state, new Cloud());
    try
    {
        var open = watch.ElapsedMilliseconds;
        watch.Restart();
        await Act(widget, "tab.Library");
        var count = Rows(widget);
        Check(count == 10000 && Nodes(Snapshot(widget).Root).Count() < 100, "Eager library realization");
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "library.test");
        using var lease = await host.AcquireAsync("music.list.Library", count - 10, 10);
        Check(lease.Range.Items.Count == 10, "Tail paging");
        var browse = watch.ElapsedMilliseconds;
        watch.Restart();
        await Act(widget, "tab.Search");
        await Act(widget, "search", "09999");
        Check(Rows(widget) == 1, "Search");
        Console.WriteLine($"PASS 10k fixture, open {open} ms, switch + tail {browse} ms, search + tab {watch.ElapsedMilliseconds} ms");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

file sealed class PlaybackServer : HttpMessageHandler
{
    public string Mode="";
    public int Streams;
    public bool Third;
    public bool High;
    public int CancelCount;
    public TaskCompletionSource Cancelled=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource refused=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource both=new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var uri=request.RequestUri!;
        if(uri.Host=="third.example") Third=true;
        if(uri.AbsolutePath=="/search")
        {
            if(Mode=="lookup-busy")
            {
                var response = new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
                    { Content = new StringContent("private service error") };
                response.Headers.RetryAfter = new(DateTimeOffset.UtcNow.AddMinutes(2));
                return response;
            }
            if(Mode is "denied" or "fallback" && uri.Host=="first.example") return new(System.Net.HttpStatusCode.Forbidden);
            return new() { Content=new StringContent("""{"tracks":[{"id":"demo","title":"Song","artist":"Artist","album":"Edition","durationMs":90000}]}""") };
        }
        if(uri.AbsolutePath!="/stream/demo") throw new IOException();
        High |= uri.Query.Contains("quality=high",StringComparison.Ordinal);
        var count=Interlocked.Increment(ref Streams);
        if(count==2) both.TrySetResult();
        if(Mode=="already-refused")
        {
            if(uri.Host=="first.example")
            {
                refused.TrySetResult();
                return new(System.Net.HttpStatusCode.Forbidden);
            }
            await refused.Task.WaitAsync(ct);
            await Task.Delay(100,ct);
        }
        if(Mode=="expired" && uri.Host!="first.example") return new(System.Net.HttpStatusCode.Gone);
        if(Mode=="no-audio") return new(System.Net.HttpStatusCode.NotFound) { Content=new StringContent("private error") };
        if(Mode is "gateway" or "gateway-fallback" && uri.Host=="first.example")
            return new(System.Net.HttpStatusCode.BadGateway) { Content=new StringContent("private error") };
        // Only the winner waits for both requests. Cancellation can otherwise
        // end the losing request at the barrier, before its observer is armed.
        if(Mode=="hang" || Mode=="race" && uri.Host=="first.example")
        {
            try { await Task.Delay(System.Threading.Timeout.Infinite,ct); }
            finally { Interlocked.Increment(ref CancelCount); Cancelled.TrySetResult(); }
        }
        if(Mode=="race") await both.Task.WaitAsync(ct);
        if(Mode=="slow") await Task.Delay(count==1?19800:31000,ct);
        if(Mode=="limited" || Mode is "preparing" or "slow" && count==1)
        {
            var reply=new HttpResponseMessage(Mode=="limited"?System.Net.HttpStatusCode.TooManyRequests:System.Net.HttpStatusCode.ServiceUnavailable);
            reply.Headers.RetryAfter=new(TimeSpan.FromSeconds(Mode=="preparing"?1:30));
            return reply;
        }
        return new() { Content=new StringContent("{\"url\":\"https://"+uri.Host+"/audio.flac\"}") };
    }
}

file sealed class ShelfServer : HttpMessageHandler
{
    internal bool NoStore;
    internal int Requests;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
    {
        ++Requests;
        var result=new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content=new StringContent("""{"items":[{"id":"r","title":"Pulse","artist":"Test artist"}]}""") };
        result.Headers.CacheControl=new(){MaxAge=TimeSpan.FromSeconds(42), NoStore=NoStore};
        return Task.FromResult(result);
    }
}

file sealed class CoverServer : HttpMessageHandler
{
    internal System.Net.HttpStatusCode? Throttle;
    internal bool ThrottleImages;
    internal bool Restricted=true;
    internal int Searches,Images,Unrelated,Conditionals,Bodies,Other;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
    {
        var uri=request.RequestUri!;
        if (uri.Query.Contains("unrelated"))
        {
            ++Unrelated;
            return Task.FromResult(new HttpResponseMessage {Content=new StringContent("{}")});
        }
        bool image=uri.AbsolutePath=="/cover";
        if (image) ++Images;
        else if (uri.AbsolutePath=="/search") ++Searches;
        else {++Other;throw new IOException();}
        if(Throttle is { } status && image == ThrottleImages)
        {
            var retry=new HttpResponseMessage(status);
            retry.Headers.RetryAfter=new(TimeSpan.FromSeconds(120));
            return Task.FromResult(retry);
        }
        var version=new System.Net.Http.Headers.EntityTagHeaderValue(image?"\"cover-1\"":"\"track-1\"");
        var unchanged=request.Headers.IfNoneMatch.Contains(version);
        var response=new HttpResponseMessage(unchanged?System.Net.HttpStatusCode.NotModified:System.Net.HttpStatusCode.OK);
        if (unchanged) ++Conditionals;
        else
        {
            ++Bodies;
            response.Content=image
                ? new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jq1sAAAAASUVORK5CYII="))
                : new StringContent("""{"tracks":[{"id":"s1","artist":"Artist","title":"Song","album":"Album","durationMs":60000,"artworkURL":"https://images.example/cover"}]}""");
        }
        response.Headers.ETag=version;
        response.Headers.CacheControl=new(){NoStore=image && Restricted};
        return Task.FromResult(response);
    }
}

file sealed class Cloud : ITorBoxLibrary
{
    public const string Reference = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public string? AccountId { get; set; } = "synthetic-account";
    public TaskCompletionSource<MediaPlayerSource>? Hold;
    public bool Matched, Partial;
    public int Resolves, Renewals;
    public TorBoxFile? LastFile;
    public Task<TorBoxPage> ListAsync(string? cursor, CancellationToken token) =>
        Partial && cursor != null ? Task.FromException<TorBoxPage>(new IOException()) :
        Matched ? Task.FromResult(new TorBoxPage([new(AccountId!, "track", "1", "Morning.flac", 300,
            "Album", "Artist", "Morning", "USABC2300001", 30000)], null)) :
        Task.FromResult(new TorBoxPage([new(AccountId!, cursor ?? "first", "1", cursor == null ? "One.mp3" : "Two.mp3", 10)],
            cursor == null ? "next" : null));
    public Task<MediaPlayerSource> ResolveAsync(TorBoxFile file, bool renew, CancellationToken token)
    {
        Resolves++;
        LastFile = file;
        if (renew) Renewals++;
        if (Hold != null) return Hold.Task; // Deliberately ignore cancellation.
        return Task.FromResult(new MediaPlayerSource(MediaPlayerSourceKind.StreamReference, Reference));
    }
}
