using WidgetRail.Samples.YtMusicWidget.Standalone;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

if (args is ["--export-panels" or "--export-matched-panels" or "--export-queue-states", var outputDirectory])
{
    var (playerWidget, harness) = await Start();
    try
    {
        var matched = args[0] == "--export-matched-panels";
        var songs = WidgetRail.Tests.RendererFixtureExporter.SampleTracks.Select((title, index) =>
            new MusicItem("song" + (index + 1), "song", title, "Midnight Orchestra",
            matched && index == 0 ? "https://example.invalid/comparison.png" : "")).ToArray();
        harness.SetPlayback(true, "song1");
        harness.ReplaceQueue(songs);
        if (matched) harness.PauseForComparison();
        var wrss = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(AppContext.BaseDirectory, "standalone.wrss", matched);
        WidgetRail.Tests.RendererFixtureExporter.WritePlayer(outputDirectory, "ytmusic-pin", playerWidget.RenderSnapshot("music",1), "music.compact", wrss);
        Check(await playerWidget.OnControllerInputAsync(new(ControllerButton.View, ControllerEventPhase.Pressed,
            ControllerInputContext.PinnedLayoutSelection, SnapshotSequence:1)
            { PinnedLayoutId="music.compact", IsPinnedLayoutSelected=true, IsDockPanel=true }), "Dock selection declined");
        WidgetRail.Tests.RendererFixtureExporter.WritePlayer(outputDirectory, "ytmusic-dock", playerWidget.RenderSnapshot("music",2), "music.compact", wrss);
        if (args[0] == "--export-queue-states")
        {
            long sequence = 2;
            foreach (var remaining in new[] { 50, 11, 10, 3, 1, 0 })
            {
                harness.ReplaceQueue(Enumerable.Range(0, remaining + 1).Select(i => songs[i % songs.Length]).ToArray());
                WidgetRail.Tests.RendererFixtureExporter.WritePlayer(Path.Combine(outputDirectory, remaining.ToString()),
                    "ytmusic-dock", playerWidget.RenderSnapshot("music", ++sequence), "music.compact", wrss);
            }
        }
    }
    finally { await WidgetTestHost.DestroyAsync(playerWidget); }
    return 0;
}

if (args is ["--export-queue-layout", var queueDirectory])
{
    Directory.CreateDirectory(queueDirectory);
    var (widget, service) = await Start();
    try
    {
        service.SetPlayback(true, "queue-current");
        service.ReplaceQueue(Enumerable.Range(0, 16).Select(index => new MusicItem(
            index is 7 or 12 ? "duplicate" : "queue-" + index, "song",
            index is 7 or 12 ? "The same song appears twice" : index == 2 ? "An intentionally long song title with a live performance, remastered edition and several featured artists" : "Queue song " + index,
            index == 2 ? "A long artist name with collaborators and an extended album title" : "Fixture artist",
            "https://example.invalid/fixture.png")).ToArray());
        service.SelectCurrent(6);
        await widget.OnActionAsync(new("tab.queue", "test"));
        await Until(() => BrowseScroll(widget).IndexedCollection?.Count == 16);
        using var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "queue-layout");
        var declaration = Nodes(indexed.CurrentSnapshot.Root).Single(node => node.IndexedCollection is not null);
        using var lease = await indexed.AcquireAsync(declaration.Id, 0, 16);
        Check(lease.Range.Items.Select(item => item.Key).Distinct().Count() == 16, "Queue export collapsed duplicate occurrences");
        Check(lease.Range.Items.Count(item => item.Root.IsSelected == true) == 1, "Queue export lost current occurrence");
        Check(lease.Range.Items[6].Root.IsSelected == true, "Queue export selected a different occurrence");
        using var snapshot = System.Text.Json.JsonDocument.Parse(SnapshotJson.Serialize(indexed.CurrentSnapshot));
        await File.WriteAllTextAsync(Path.Combine(queueDirectory, "YouTubeMusic.queue.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            snapshot = snapshot.RootElement, collectionId = declaration.Id,
            rows = lease.Range.Items, currentInRows = true, duplicateIndexes = new[] { 7, 12 },
        }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
        { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase) } }));
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    return 0;
}

if (args is ["--export-layout", var directory])
{
    Directory.CreateDirectory(directory);
    var (widget, service) = await Start();
    try
    {
        foreach (var playing in new[] { false, true })
        {
            service.SetPlayback(playing);
            await File.WriteAllBytesAsync(Path.Combine(directory, playing ? "playing.snapshot.json" : "empty.snapshot.json"),
                SnapshotJson.Serialize(widget.Render().CreateSnapshot("layout", 1)));
            if (playing)
            {
                var snapshot = widget.Render().CreateSnapshot("layout", 2);
                var pin = snapshot.PinnedLayouts.Single();
                await File.WriteAllBytesAsync(Path.Combine(directory, "pinned-player.snapshot.json"), SnapshotJson.Serialize(snapshot with
                { Root = pin.Root!, Surface = pin.Surface, InitialFocusId = pin.InitialFocusId, ActiveInputScopeId = pin.ActiveInputScopeId!,
                    PinnedLayouts = [], FocusGroupEntryRequest = null }));
            }
        }
        await RowAction(widget, "next.0");
        await Until(() => Nodes(widget.Render().CreateSnapshot("layout", 2).Root)
            .Any(n => n.Text == "Added to play next"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "status-short.snapshot.json"),
            SnapshotJson.Serialize(widget.Render().CreateSnapshot("layout", 2)));
        service.SetPlayerError("Playback is temporarily unavailable. Reconnect your account or try another song. " +
            "This deliberately long status must stay inside the header without moving the player or browsing panels.");
        await File.WriteAllBytesAsync(Path.Combine(directory, "status-long.snapshot.json"),
            SnapshotJson.Serialize(widget.Render().CreateSnapshot("layout", 3)));
        service.SetPlayerError(null);
        service.PageOverride = new("Your playlists", Enumerable.Range(0, 30).Select(i => new MusicItem("PL" + i, "playlist", "Playlist " + i)).ToArray());
        await widget.OnActionAsync(new("tab.library", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null && Nodes(widget.Render().CreateSnapshot("layout", 1).Root).Any(n => n.Text == "Your playlists"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "library.snapshot.json"), SnapshotJson.Serialize(widget.Render().CreateSnapshot("layout", 1)));
        service.PageOverride = new("Home", Enumerable.Range(0, 6).Select(i => new MusicItem("song" + i, "song", "Home song " + i, Artwork: "https://example.invalid/fixture.png", Section: i < 4 ? "Quick picks" : "For you")).ToArray());
        await widget.OnActionAsync(new("tab.home", "test"));
        await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => BrowseScroll(widget).IndexedGroups?.Any(group => group.Header == "For you") == true);
        await File.WriteAllBytesAsync(Path.Combine(directory, "home.snapshot.json"), SnapshotJson.Serialize(widget.Render().CreateSnapshot("layout", 1)));
        await widget.OnActionAsync(new("tab.library", "test"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "library-return.snapshot.json"), SnapshotJson.Serialize(widget.Render().CreateSnapshot("layout", 2)));
        service.PageOverride = new("Your playlists", Enumerable.Range(0, 30).Select(i => new MusicItem("NEW" + i, "playlist", "Updated playlist " + i)).ToArray());
        await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        await File.WriteAllBytesAsync(Path.Combine(directory, "library-refresh.snapshot.json"), SnapshotJson.Serialize(widget.Render().CreateSnapshot("layout", 3)));
        await widget.OnActionAsync(new("tab.search", "test"));
        await File.WriteAllBytesAsync(Path.Combine(directory, "search.snapshot.json"), SnapshotJson.Serialize(widget.Render().CreateSnapshot("layout", 4)));
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
    var fixtureTheme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(AppContext.BaseDirectory, "standalone.wrss");
    foreach (var path in Directory.EnumerateFiles(directory, "*.snapshot.json"))
        WidgetRail.Tests.RendererFixtureExporter.Write(path.Replace(".snapshot.json", ".renderer.json", StringComparison.Ordinal),
            SnapshotJson.Deserialize(await File.ReadAllBytesAsync(path)), fixtureTheme);
    return 0;
}

var tests = new List<(string, Func<Task>)>
{
    ("Background track changes publish buffering covers without reporting audio", async () =>
    {
        var activity = new System.Collections.Concurrent.ConcurrentQueue<WidgetActivity>();
        var service = new FakeService();
        var widget = WidgetTestHost.Attach(new StandaloneMusicWidget(service), new WidgetTestHostServicesBuilder()
            .WithHandler(WidgetActivityCapabilities.Report, (value, _) =>
            {
                activity.Enqueue(value);
                return ValueTask.FromResult(new WidgetActivityReceipt(true));
            }).Build());
        await WidgetTestHost.InitializeAsync(widget);
        try
        {
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
            service.SetPlayback(true);
            await Until(() => activity.Any(a => a.LocalAudio && a.Icon?.ImageNode()?.ImageIsPublicMedia == true &&
                a.Icon.IsValid() && a.Icon.ProgressTimestamp == null &&
                a.Icon.Root.Children.SelectMany(n => n.Children).Count(n => n.Graph != null) == 2 &&
                a.Icon.WideRoot?.Children.SelectMany(n => n.Children).Count(n => n.Graph != null) == 2 &&
                a.Icon.AccessibleName == "A song title by Artist name" && a.Icon.ToolTip == "A song title — Artist name"));
            Check(activity.All(a => !a.LocalAudio || a.Icon?.TallRoot != null),
                "The first playing report includes the whole live tile");
            var snapshot = activity.First(a => a.LocalAudio && a.Icon != null).Icon!.ToSnapshot();
            var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(AppContext.BaseDirectory, "standalone.wrss");
            var styles = WidgetRail.WidgetBridge.BridgeRenderStyleResolver.Resolve(snapshot, theme);
            foreach (var variant in new[] { "track", "cover" })
                Check(styles[variant + ".bass.curve"].Animation?.Name == "wave-roll" &&
                    styles[variant + ".lead.curve"].Animation?.Name == "wave-return" &&
                    styles[variant + ".bass.curve"].Base["graph-curve"].Text == "periodic" &&
                    styles[variant + ".lead.curve"].Base["graph-curve"].Text == "periodic" &&
                    styles[variant + ".bass"].Base["animation-input"].Text == "playback 0" &&
                    styles[variant + ".lead"].Base["animation-input"].Text == "playback 3",
                    "Both music layouts need continuous travel and audio-driven height");
            if (Environment.GetEnvironmentVariable("WRAIL_MUSIC_ICON_OUTPUT") is { Length: > 0 } output)
                WidgetRail.Tests.RendererFixtureExporter.Write(output, snapshot, theme);
            service.Buffer();
            await Until(() => activity.Any(a => !a.LocalAudio && a.Icon is { ProgressTimestamp: null } icon &&
                icon.WideRoot?.Children.All(n => n.Kind == ViewNodeKind.Text) == true &&
                icon.AccessibleName == "Buffering. Next by Artist" && icon.ToolTip == "Next — Artist" &&
                icon.WideWidth == 172 && icon.WideRoot?.Children.Any(n => n.Text == "Buffering…") == true &&
                icon.ImageNode()?.ImageSource == "https://example.org/next.png"));
            service.SetPlayback(false);
            await Until(() => activity.LastOrDefault() == new WidgetActivity());
            Check(activity.All(a => a.Icon == null || a.LocalAudio || a.Icon.AccessibleName.StartsWith("Buffering.")),
                "No intermediate paused playback report retains the previous playing visual");
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }),
    ("Navigation icons identify their destinations and repeat-one is distinct", async () =>
    {
        var (widget, service) = await Start();
        try
        {
            service.SetPlayback(true);
            foreach (var repeat in new[] { "off", "all", "one" })
            {
                service.SetRepeat(repeat);
                var snapshot = widget.Render().CreateSnapshot("icons", 1);
                var nodes = Nodes(snapshot.Root).ToArray();
                Check(nodes.Single(node => node.Id == "player.main.repeat").Glyph ==
                    (repeat == "one" ? WidgetGlyph.RepeatOne : WidgetGlyph.Repeat), "Repeat state glyph");
                foreach (var tab in new[] { "home", "search", "library", "queue" })
                {
                    var navigation = nodes.Where(node => node.ActionId == "tab." + tab).ToArray();
                    Check(navigation.Length > 0 && navigation.All(node => node.PackageIcon?.AssetId == "ytmusic." + tab),
                        "Distinct navigation glyph for " + tab);
                }
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }),
    ("Song banners opt in during setup and publish only track changes", MusicNotificationTests.Run),
    ("Playback recovery refreshes, skips, stops and rejects stale events", PlaybackRecoveryTests.Run),
    ("Restart restores a paused queue, exact duplicates, playback controls and shuffle order", PlaybackRestoreTests.RoundTrip),
    ("Damaged playback state, expired art and failed writes cannot block playback", PlaybackRestoreTests.Damaged),
    ("Volume preference survives restart and rejects provider defaults", VolumePreferenceTests.Run),
    ("Published music targets one account, player generation and queue occurrence", PublishedPlayerTests.Run),
    ("Removing next and using the background tray targets the replacement", QueueRemovalTests.BackgroundNextAfterRemoval),
    ("Queue removal preserves occurrence, shuffle, paused state and repeat semantics", QueueRemovalTests.Run),
    ("Song likes acknowledge writes, coalesce and reject old account responses", SongLikeTests.Run),
    ("Delayed playlist album and radio results cannot mutate another account queue", QueueAccountRaceTests.Run),
    ("Compact pin declares artwork and admits the same transport shortcuts as the main player", PinnedPlayer),
    ("Section content and navigation share motion identity without moving the player", async () =>
    {
        var (widget, service) = await Start();
        try
        {
            foreach (var section in new[] { "home", "library", "queue" })
            {
                await widget.OnActionAsync(new("tab." + section, "test"));
                var snapshot = widget.Render().CreateSnapshot("motion", 1);
                var nodes = Nodes(snapshot.Root).ToArray();
                var motions = nodes.Where(node => node.Transition is not null).Select(node => node.Transition!).ToArray();
                Check(motions.Count(motion => motion.Kind == WidgetTransitionKind.Content) == 1, "one browsing transition");
                Check(motions.All(motion => motion.GroupId == "music.nav" && motion.Key == section), "shared section clock");
                service.SetPlayback(true);
                var updated = widget.Render().CreateSnapshot("motion", 2);
                Check(Nodes(updated.Root).Where(node => node.Transition is not null).All(node => node.Transition!.Key == section), "playback retains section identity");
                Check(nodes.Where(node => node.Id.Contains("player", StringComparison.Ordinal)).All(node => node.Transition is null), "player stays stationary");
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }),
    ("Indexed rows preserve duplicate occurrences and reject replaced query actions", IndexedAuthority),
    ("Queue ends, repeats one only on automatic end, and wraps only with repeat all", QueuePolicy),
    ("Play next inserts after the current song and preserves the remaining queue", QueueInsertion),
    ("Playlist insertion preserves order and current occurrences within the queue limit", PlaylistInsertion),
    ("Playlist Play next remains responsive and reports limits and failures", () => CollectionNextAction("playlist", "PLtest")),
    ("Album Play next remains responsive and reports limits and failures", () => CollectionNextAction("album", "MPRE_test")),
    ("Song menus expose Play next and dispatch without starting radio", PlayNextAction),
    ("Shuffle preserves current and played entries and retains every occurrence", ShufflePolicy),
    ("All pages and pinned layout produce valid bounded snapshots", Snapshots),
    ("Radio selection acknowledges immediately and leaves transport enabled", RadioDoesNotBlock),
    ("A late search response cannot replace a newer page", StalePage),
    ("Rejected page reads settle loading and can retry", RejectedPageRead),
    ("Sign-in survives closing the overlay", AuthLifetime),
    ("Background actions cannot start playback", BackgroundInput),
    ("Protocol rejects oversized and incomplete messages", BoundedProtocol),
    ("Theme compiles without unsupported declarations", Theme),
    ("Empty setup has one clear primary action and no empty playback controls", CompactSetup),
    ("Browsing uses four horizontal tabs and one focus target per song", ControllerRows),
    ("Controller Y opens settings, B returns, and X works from a song", ControllerRouting),
    ("Indexed browsing reads deep items directly and restores exact occurrence", CursorTraversal),
    ("Nested detail Back restores the opener after provider reorder", NestedDetailReturn),
    ("Sections retain indexed query identity and focus groups until an explicit refresh", RetainedSections),
    ("Library filters wait on the selected filter then enter results without remembering toolbar focus", LibraryFilterFocus),
    ("New searches reset results while a late search cannot replace a retained section", RetainedSearch),
    ("Reconnect and disconnect invalidate retained account pages", AccountPages),
    ("Library controls stay in one row, Home keeps sections, and player hides scrollbar", BrowsePresentation),
    ("Queue refreshes after background changes without resetting on playback ticks", QueueRefresh),
    ("Queue membership preserves surviving row identities and exposes occurrence removal", QueueContinuity),
    ("Shared playlist links open through the catalogue without leaking share parameters", SharedPlaylistLinks),
    ("Music suggestions retain loaded names and recent searches as fallback without browsing", LocalSuggestions),
    ("Provider search suggestions preserve ranking, fall back, and reject cancelled or retired requests", RemoteSuggestions),
    ("Suggestion adapter binds account identity, rejects late replies and permits timeout fallback", SearchSuggestionTests.Run),
    ("Queue entry reveals the playing occurrence once with exact row focus", QueueEntryReveal),
    ("Dock previews ten upcoming queue occurrences independently", DockQueuePreview),
    ("A paused player shares its actual queue across dock and tabs without refetching", QueueRemovalTests.DockJourney),
    ("Song liking uses existing menus and updates every occurrence after acknowledgement", SongLikePresentation),
    ("Scrubber commands convert milliseconds to player seconds", SeekUnits),
    ("Sign-in can be canceled from the controller without waiting for its timeout", CancelAuth),
};
if (args.Length == 2 && args[0] == "--package-root")
{
    tests.Add(("Production Python launch prevents late-import writes", () => LateImportDoesNotWrite(args[1])));
    tests.Add(("Packaged helper persists the maximum queue across cold starts", () => PlaybackRestoreTests.Packaged(args[1])));
}
var failures = 0;
foreach (var (name, run) in tests)
{
    try { await run(); Console.WriteLine("PASS " + name); }
    catch (Exception e) { failures++; Console.WriteLine("FAIL " + name + ": " + e); }
}
Console.WriteLine($"{tests.Count - failures}/{tests.Count} passed");
return failures == 0 ? 0 : 1;

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static Task QueuePolicy()
{
    Check(MusicQueue.Next(0, -1, "all", true) == -1, "Empty queue");
    Check(MusicQueue.Next(3, 2, "off", true) == -1, "End must stop");
    Check(MusicQueue.Next(3, 2, "all", true) == 0, "Repeat all");
    Check(MusicQueue.Next(3, 1, "one", true) == 1, "Repeat one on ended");
    Check(MusicQueue.Next(3, 1, "one", false) == 2, "Explicit next escapes repeat one");
    return Task.CompletedTask;
}
static MusicState QueueState(IReadOnlyList<MusicItem> queue, int index, bool shuffle = false) =>
    new(true, queue, index, shuffle, "off", new("playing", true));

static Task QueueInsertion()
{
    var songs = Enumerable.Range(0, 4).Select(i => new MusicItem(i.ToString(), "song", "Song " + i)).ToArray();
    var added = new MusicItem("added", "song", "Added");
    var next = MusicQueue.AddNext(QueueState(songs, 1), songs, [added]);
    Check(next.State.Queue.SequenceEqual(new[] { songs[0], songs[1], added, songs[2], songs[3] }) && next.State.Index == 1,
        "Play next reordered or replaced the existing queue");
    Check(MusicQueue.AddNext(MusicState.Empty, [], [added]).State.Queue.SequenceEqual(new[] { added }), "Empty queue insertion failed");
    var full = Enumerable.Range(0, MusicQueue.MaximumItems).Select(i => new MusicItem(i.ToString(), "song", "Song " + i)).ToArray();
    foreach (var index in new[] { 0, 250, 498, 499 })
    {
        var insertion = MusicQueue.AddNext(QueueState(full, index), full, [added]).State;
        var removed = index == full.Length - 1 ? full[0] : full[^1];
        Check(insertion.Queue.Count == MusicQueue.MaximumItems && ReferenceEquals(insertion.Current, full[index]),
            "Full queue lost its bound or current song");
        Check(insertion.Queue[insertion.Index + 1] == added && !insertion.Queue.Any(item => ReferenceEquals(item, removed)),
            "Full queue removed the wrong tail entry or lost the added song");
        Check(insertion.Queue.Where(item => item.Id != added.Id).SequenceEqual(full.Where(item => !ReferenceEquals(item, removed))),
            "Tail replacement reordered the retained songs");
    }
    return Task.CompletedTask;
}

static Task PlaylistInsertion()
{
    var original = Enumerable.Range(0, 500).Select(i => new MusicItem("same-id", "song", "Occurrence " + i)).ToArray();
    foreach (var queueSize in new[] { 0, 4, 500 })
    foreach (var count in new[] { 1, 3, 499, 500, 700 })
    foreach (var shuffle in new[] { false, true })
    {
        var queue = original.Take(queueSize).ToArray();
        var playlist = Enumerable.Range(0, count).Select(i => new MusicItem("playlist-" + i, "song", "Playlist song " + i)).ToArray();
        foreach (var index in queueSize == 0 ? new[] { -1 } : new[] { 0, queueSize / 2, queueSize - 1 })
        {
            var active = shuffle ? MusicQueue.Shuffled(queue, index, new Random(13)) : queue;
            var state = QueueState(active, index, shuffle);
            var result = MusicQueue.AddNext(state, queue, playlist);
            var next = result.State;
            var added = Math.Min(count, queueSize == 0 ? 500 : 499);
            Check(result.Result.AddedCount == added && next.Queue.Count <= 500, "Oversized playlist did not respect insertion capacity");
            Check(result.Result.QueueLimitReached == (next.Queue.Count == 500), "Queue capacity feedback is wrong");
            Check(next.Player == state.Player && next.Shuffle == state.Shuffle, "Queue edit changed playback or shuffle state");
            var start = queueSize == 0 ? 0 : next.Index + 1;
            Check(next.Queue.Skip(start).Take(added).SequenceEqual(playlist.Take(added)), "Playlist order was reversed, shuffled or truncated at the wrong end");
            if (queueSize != 0) Check(ReferenceEquals(next.Current, state.Current), "Playlist insertion removed the current occurrence");
            else Check(next.Index == 0, "Empty queue did not select the playlist's first song");
            var originalIndex = queueSize == 0 ? -1 : Array.FindIndex(result.OriginalQueue, item => ReferenceEquals(item, state.Current));
            Check(result.OriginalQueue.Skip(originalIndex + 1).Take(added).SequenceEqual(playlist.Take(added)), "Turning shuffle off would lose playlist placement");
            Check(new HashSet<MusicItem>(next.Queue, ReferenceEqualityComparer.Instance).SetEquals(result.OriginalQueue),
                "Shuffled and original orders retained different occurrences");
            var retained = next.Queue.Where(item => item.Id == "same-id").ToArray();
            Check(retained.SequenceEqual(active.Where(item => retained.Any(kept => ReferenceEquals(item, kept)))), "Eviction reordered retained entries");
            var evicted = active.Length + added - next.Queue.Count;
            var tail = Math.Min(evicted, active.Length - index - 1);
            var expectedRetained = active.Skip(evicted - tail).Take(active.Length - evicted);
            Check(retained.SequenceEqual(expectedRetained), "Eviction did not trim the tail then the oldest played entries");
        }
    }
    var duplicate = original[0];
    var repeated = MusicQueue.AddNext(QueueState([duplicate], 0), [duplicate], [duplicate, duplicate]);
    Check(repeated.State.Queue.Distinct(ReferenceEqualityComparer.Instance).Count() == 3,
        "Repeated song insertion reused occurrence identities");
    try { MusicQueue.AddNext(MusicState.Empty, [], []); throw new Exception("Empty playlist accepted"); }
    catch (ArgumentException) { }
    return Task.CompletedTask;
}

static async Task CollectionNextAction(string kind, string id)
{
    var (widget, service) = await Start();
    try
    {
        service.PageOverride = new("Collections", [new(id, kind, "Test collection"), new("UCartist", "artist", "Artist")]);
        await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        var view = widget.Render().CreateSnapshot("playlist-next", 1);
        var collection = (await Rows(widget)).Single(n => n.Id == "item.0");
        Check(collection.ContextActions.Any(action => action.ActionId == "next.0") && !collection.ContextActions.Any(action => action.ActionId == "radio.0"),
            "Collection menu has missing Play next or unsupported radio");
        Check(!(await Rows(widget)).Single(n => n.Id == "item.1").ContextActions.Any(), "Artist menu was expanded unintentionally");
        service.PendingNext = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await RowAction(widget, "next.0");
        await Until(() => service.NextSongs.Count == 1);
        await widget.OnActionAsync(new("player.toggle", "test"));
        await Until(() => service.Commands.Contains("toggle"));
        Check(service.NextSongs.Single().Id == id && service.NextSongs.Single().Kind == kind && service.RadioCalls == 0, "Wrong collection action dispatched");
        service.PendingNext.SetResult(new(499, true));
        await Until(() => Nodes(widget.Render().CreateSnapshot("playlist-next", 2).Root).Any(n => n.Text == "Added 499 songs to play next (500-song queue limit)"));
        service.PendingNext = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await RowAction(widget, "next.0");
        await Until(() => service.NextSongs.Count == 2);
        service.PendingNext.SetException(new IOException("empty_collection"));
        await Until(() => Nodes(widget.Render().CreateSnapshot("playlist-next", 3).Root).Any(n => n.Text?.StartsWith($"Could not add this {kind}", StringComparison.Ordinal) == true));
    }
    finally { service.PendingNext?.TrySetCanceled(); await WidgetTestHost.DestroyAsync(widget); }
}

static async Task PlayNextAction()
{
    var (widget, service) = await Start();
    try
    {
        service.ReplaceQueue(Enumerable.Range(0, MusicQueue.MaximumItems).Select(i => new MusicItem(i.ToString(), "song", "Full queue song " + i)).ToArray());
        var first = (await Rows(widget)).Single(n => n.Id == "item.0");
        Check(first.ContextActions.Any(action => action.ActionId == "next.0" && action.Label == "Play next"), "Play next is missing from song options");
        await RowAction(widget, "next.0");
        await Until(() => service.NextSongs.Count == 1);
        Check(service.NextSongs.Single().Title == "Song 0" && service.RadioCalls == 0, "Play next started radio or selected another song");
        await widget.OnActionAsync(new("tab.queue", "test"));
        await Until(() => BrowseScroll(widget).IndexedCollection is { Count: > 0 });
        var playing = (await Rows(widget))[0];
        Check(playing.IsSelected == true && Nodes(playing).Any(n => n.Text == "Now playing"), "Queue lost its persistent current-item state");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static Task ShufflePolicy()
{
    var items = Enumerable.Range(0, 100).Select(i => new MusicItem(i.ToString(), "song", "Song")).ToArray();
    var result = MusicQueue.Shuffled(items, 20, new Random(23));
    Check(result.Take(21).SequenceEqual(items.Take(21)), "Played prefix changed");
    Check(result.Select(i => i.Id).Order().SequenceEqual(items.Select(i => i.Id).Order()), "Lost or duplicated tracks");
    Check(!result.SequenceEqual(items), "Remaining queue was not shuffled");
    return Task.CompletedTask;
}
static async Task<(StandaloneMusicWidget, FakeService)> Start()
{
    var service = new FakeService();
    var widget = new StandaloneMusicWidget(service);
    await WidgetTestHost.InitializeAsync(widget);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    await Until(() => widget.Render().FocusGroupEntryRequest is not null && BrowseScroll(widget).IndexedCollection is { Count: > 0 });
    return (widget, service);
}
static IEnumerable<ViewNode> Nodes(ViewNode root) => new[] { root }.Concat(root.Children.SelectMany(Nodes));
static async Task<IReadOnlyList<ViewNode>> Rows(StandaloneMusicWidget widget, int start = 0, int? count = null)
{
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "rows");
    var declaration = Nodes(host.CurrentSnapshot.Root).Single(node => node.IndexedCollection is not null);
    using var lease = await host.AcquireAsync(declaration.Id, start, Math.Min(count ?? declaration.IndexedCollection!.Count, 64));
    return lease.Range.Items.Select(item => item.Root).ToArray();
}
static async Task RowAction(StandaloneMusicWidget widget, string action, ControllerButton button = ControllerButton.A)
{
    var index = int.Parse(action[(action.IndexOf('.') + 1)..]);
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "action");
    var declaration = Nodes(host.CurrentSnapshot.Root).Single(node => node.IndexedCollection is not null);
    using var lease = await host.AcquireAsync(declaration.Id, index, 1);
    var item = lease.Range.Items[0];
    var admission = action.StartsWith("item.", StringComparison.Ordinal)
        ? lease.RouteAction(item.Key, button)
        : lease.RouteAction(item.Key, button, contextActionOwnerId: item.Root.Id, contextActionId: action);
    Check(admission == WidgetOperationAdmission.Enqueued, "Indexed row action was not admitted");
}
static async Task Until(Func<bool> condition)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    while (!condition()) await Task.Delay(10, deadline.Token);
}
static async Task PinnedPlayer()
{
    var (widget, service) = await Start();
    try
    {
        service.SetPlayback(true);
        var host = WidgetTestHost.CreatePinnedLayoutHost(widget, "music.pin");
        var snapshot = host.CurrentSnapshot;
        Check(snapshot.Surface is { Appearance: WidgetSurfaceAppearance.DesktopAcrylic, PreferredWidth: 840, PreferredHeight: 580 }, "Main player proportions changed unexpectedly");
        var pin = snapshot.PinnedLayouts.Single();
        Check(pin.Surface is { Appearance: WidgetSurfaceAppearance.DesktopAcrylic, PreferredWidth: 360, PreferredHeight: 440, MinimumWidth: 320, MinimumHeight: 300 }, "Pin must default to room for artwork while preserving smaller saved sizes");
        Check(pin.InitialFocusId == "player.pinned.toggle", "Pin entry should focus the play control");
        Check(Nodes(pin.Root!).Any(node => node.Id == "player.pinned.artwork" && node.Kind == ViewNodeKind.Image &&
            node.ImageSource == "https://example.invalid/fixture.png"), "Pinned artwork must be declared, not omitted");
        Check(await host.SelectAsync(pin.Id), "Pin selection was rejected");
        foreach (var (button, action) in new[] { (ControllerButton.X, "toggle"), (ControllerButton.LeftBumper, "previous"), (ControllerButton.RightBumper, "next") })
        {
            Check(pin.Root!.Shortcuts.Any(shortcut => shortcut.Button == button && shortcut.ActionId == "player." + action), "Missing pinned transport shortcut");
            Check(await host.RouteActionAsync(button, pin.InitialFocusId!), "Pinned shortcut was not admitted");
            await Until(() => service.Commands.Contains(action));
        }
        Check(await host.RevokeAsync(), "Pin selection did not revoke");
        Check(!await host.RouteActionAsync(ControllerButton.X, pin.InitialFocusId!), "Retired pin accepted a shortcut");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task Snapshots()
{
    var (widget, service) = await Start();
    try
    {
        foreach (var tab in new[] { "search", "library", "queue", "setup", "home" })
        {
            await widget.OnActionAsync(new("tab." + tab, "test"));
            var snapshot = widget.Render().CreateSnapshot("test", 1);
            Check(snapshot.PinnedLayouts.Count == 1, "Missing pinned player");
            Check(snapshot.Surface?.Appearance == WidgetSurfaceAppearance.DesktopAcrylic,
                $"The {tab} page lost its host acrylic base");
            Check(snapshot.ProtocolVersion >= ProtocolConstants.DesktopAcrylicVersion,
                "Desktop acrylic must advertise its protocol requirement");
            Check(ViewSnapshotValidator.Validate(snapshot with { ProtocolVersion = ProtocolConstants.DesktopAcrylicVersion - 1 })
                .Any(error => error.Path == "$.surface" && error.Code == "feature_requires_version"),
                "Older protocols must reject the desktop acrylic declaration");
            var roundTrip = SnapshotJson.Deserialize(SnapshotJson.Serialize(snapshot));
            Check(roundTrip.Surface?.Appearance == WidgetSurfaceAppearance.DesktopAcrylic &&
                roundTrip.PinnedLayouts.Single().Surface.Appearance == WidgetSurfaceAppearance.DesktopAcrylic,
                "Serialization lost the main or compact music material");
            var animated = Nodes(snapshot.Root).Where(n => n.Transition?.Motion != null).ToArray();
            Check(tab == "setup" ? animated.Length == 0 :
                animated.Length == 1 && animated[0].Transition is { Key: var selected, Kind: WidgetTransitionKind.Content, Motion.Incoming: "music-tab" } && selected == tab,
                "Only the selected browse panel gets the music entrance");
            Check(ViewSnapshotValidator.Validate(snapshot).Count == 0, "Invalid parent snapshot");
            Check(Nodes(snapshot.Root).Count() < 140, "Rows expanded into the ordinary page");
        }
        await Until(() => BrowseScroll(widget).IndexedCollection is { Count: 30 });
        Check((await Rows(widget, 29, 1))[0].ActionId == "item.29", "Final item cannot be demanded directly");
        service.PageOverride = new("Album list", [new("MPRE.test", "album", "Test album")]);
        await widget.OnActionAsync(new("refresh", "refresh"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        await RowAction(widget, "item.0");
        await Until(() => service.BrowseCalls.Contains("album:MPRE.test"));
        var detail = widget.RenderSnapshot("test", 4);
        Check(!Nodes(detail.Root).Any(n => n.Kind == ViewNodeKind.Button && n.ActionId == "back"), "Playlist still has a visible Back button");
        Check(await widget.OnControllerInputAsync(new(ControllerButton.B, ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget, detail.InitialFocusId, ActiveInputScopeId: detail.ActiveInputScopeId, SnapshotSequence: detail.Sequence)), "Controller Back no longer returns");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task RadioDoesNotBlock()
{
    var (widget, service) = await Start();
    try
    {
        service.PendingRadio = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await RowAction(widget, "radio.0");
        await Until(() => service.RadioCalls == 1);
        await widget.OnActionAsync(new("player.toggle", "player.main.toggle"));
        await Until(() => service.Commands.Contains("toggle"));
        var toggle = Nodes(widget.Render().CreateSnapshot("test", 1).Root).Single(n => n.Id == "player.main.toggle");
        Check(toggle.IsDisabled != true && toggle.IsBusy != true, "Transport blocked by catalogue work");
        service.PendingRadio.TrySetResult();
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}
static async Task StalePage()
{
    var (widget, service) = await Start();
    try
    {
        service.PendingSearch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await widget.OnActionAsync(new("tab.search", "test"));
        await widget.OnActionAsync(new("search", "search") { CommittedText = "old query" });
        await Until(() => service.SearchCalls == 1);
        await widget.OnActionAsync(new("tab.library", "test"));
        service.PendingSearch.SetResult(new("Stale search", [new("old", "song", "Stale search song")]));
        // The SDK drains the superseded operation before starting its replacement.
        await Until(() => Nodes(widget.Render().CreateSnapshot("test", 1).Root).Any(n => n.Text == "Library result"));
        Check(!Nodes(widget.Render().CreateSnapshot("test", 2).Root).Any(n => n.Text?.Contains("Stale search", StringComparison.Ordinal) == true), "Late result overwrote library");
    }
    finally { service.PendingSearch?.TrySetResult(new("Canceled", [])); await WidgetTestHost.DestroyAsync(widget); }
}
static async Task RejectedPageRead()
{
    var (widget, _) = await Start();
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    try
    {
        var operations = (WidgetOperations)typeof(Widget).GetProperty("Operations",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(widget)!;
        var held = new List<WidgetOperationHandle>();
        for (var index = 0; index <= WidgetOperations.MaximumTrackedKeys; ++index)
        {
            var handle = operations.RunLatest("test.capacity." + index,
                async context => await release.Task.WaitAsync(context.CancellationToken), WidgetOperationLifetime.Widget);
            if (!handle.IsAccepted) break;
            held.Add(handle);
        }
        await widget.OnActionAsync(new("tab.library", "test"));
        var snapshot = widget.Render().CreateSnapshot("test", 1);
        Check(Nodes(snapshot.Root).Any(node => node.Text == "This page could not load. Retry, or reconnect in Setup."),
            "Rejected page read left its loading presentation active.");
        release.SetResult();
        await Task.WhenAll(held.Select(handle => handle.Completion));
        await widget.OnActionAsync(new("refresh", "refresh"));
        await Until(() => Nodes(widget.Render().CreateSnapshot("test", 2).Root).Any(node => node.Text == "Library result"));
    }
    finally { release.TrySetResult(); await WidgetTestHost.DestroyAsync(widget); }
}
static async Task AuthLifetime()
{
    var (widget, service) = await Start();
    try
    {
        service.PendingAuth = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await widget.OnActionAsync(new("signin", "signin"));
        await Until(() => service.AuthCalls == 1);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        Check(!service.AuthToken.IsCancellationRequested, "Closing overlay cancelled sign-in");
        service.PendingAuth.SetResult("Connected");
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        await Until(() => Nodes(widget.Render().CreateSnapshot("test", 1).Root).Any(n => n.Text == "Connected"));
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}
static async Task BackgroundInput()
{
    var (widget, service) = await Start();
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    await widget.OnActionAsync(new("radio.0", "radio.0"));
    Check(service.RadioCalls == 0, "Hidden widget accepted radio action");
    await WidgetTestHost.DestroyAsync(widget);
    Check(service.Disposed, "Service was not disposed");
}
static async Task BoundedProtocol()
{
    Check(await JsonProcess.ReadLineAsync(new StringReader("abc\r\n"), default) == "abc", "Line framing");
    foreach (var value in new[] { "truncated", new string('a', JsonProcess.MaximumLine + 1) + "\n" })
    {
        try { await JsonProcess.ReadLineAsync(new StringReader(value), default); throw new Exception("Invalid frame accepted"); }
        catch (IOException) { }
    }
}
static Task Theme()
{
    var parsed = WrssParser.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "standalone.wrss")), "standalone.wrss");
    Check(parsed.IsValid, string.Join("\n", parsed.Diagnostics));
    Check(WinUiStyleDiagnostics.Analyze(parsed.Document).Count == 0, "Sample relies on unmapped WinUI layout declarations");
    var compiled = WrssThemeCompiler.Compile([parsed.Document]);
    Check(compiled.IsValid, string.Join("\n", compiled.Diagnostics));
    foreach (var rootClasses in new[] { new[] { "music-root" }, new[] { "music-root", "music-pinned-root" } })
        Check(compiled.Theme!.Resolve(new WrssElement("stack", StyleClasses: new HashSet<string>(rootClasses)))
            .Get("background")?.Text == "transparent", "The authored root obscures the host acrylic base");
    foreach (var panel in new[] { "music-body", "music-player", "music-setup-card" })
        Check(compiled.Theme!.Resolve(new WrssElement("stack", StyleClasses: new HashSet<string> { panel }))
            .Get("background")?.Text is not null and not "transparent", $"The {panel} content fill must be preserved");
    var classes = new HashSet<string> { "music-track" };
    var idle = compiled.Theme!.Resolve(new WrssElement("actionSurface", StyleClasses: classes));
    var current = compiled.Theme.Resolve(new WrssElement("actionSurface", StyleClasses: classes,
        PseudoStates: new HashSet<WrssPseudoState> { WrssPseudoState.Selected }));
    Check(idle.Get("background")?.Text != current.Get("background")?.Text && current.Get("border-width")?.Text == "2px",
        "Current queue item has no persistent visual highlight");
    return Task.CompletedTask;
}

static async Task CompactSetup()
{
    var service = new FakeService();
    await service.DisconnectAsync(default);
    var widget = new StandaloneMusicWidget(service);
    try
    {
        await WidgetTestHost.InitializeAsync(widget);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        await Until(() => Nodes(widget.Render().CreateSnapshot("setup", 1).Root).Any(n => n.Id == "setup.primary"));
        var view = widget.Render().CreateSnapshot("setup", 2);
        Check(view.Surface!.PreferredHeight <= 440, "Setup uses the full browsing height");
        Check(view.InitialFocusId == "setup.primary", "Setup starts away from its primary action");
        Check(!Nodes(view.Root).Any(n => n.Kind == ViewNodeKind.Slider || n.ActionId?.StartsWith("player.", StringComparison.Ordinal) == true), "Empty playback controls still rendered");
        Check(!Nodes(view.Root).Any(n => n.ActionId == "disconnect"), "Disconnected account exposes an unusable disconnect control");
        Check(!Nodes(view.Root).Any(n => n.Id == "music.nav.compact"), "Setup still contains the browsing navigation");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task ControllerRows()
{
    var (widget, service) = await Start();
    try
    {
        var view = widget.Render().CreateSnapshot("test", 1);
        var rows = await Rows(widget);
        Check(rows.Count == 30 && rows.All(row => row.Kind == ViewNodeKind.ActionSurface && Nodes(row).Count(node => node.IsFocusable) == 1), "Each song must have one action target");
        Check(rows.All(row => row.Focus?.Left is null), "Home posters override horizontal grid navigation");
        Check(BrowseScroll(widget).CollectionLayout?.Kind == CollectionLayoutKind.AdaptiveGrid, "Home is not a native indexed grid");
        Check(view.FocusGroupEntryRequest?.GroupId == BrowseScroll(widget).Id, "Loaded content did not enter its indexed group");
        Check(Nodes(view.Root).Count(node => node.ActionId?.StartsWith("tab.") == true) >= 4, "Section tabs missing");
        Check(Nodes(view.Root).Single(node => node.Id == "music.panes").Children.Count == 2, "Player and browse columns missing");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task ControllerRouting()
{
    var (widget, service) = await Start();
    try
    {
        await RowAction(widget, "item.0", ControllerButton.X);
        await Until(() => service.Commands.Contains("toggle"));
        await RowAction(widget, "item.0", ControllerButton.Y);
        await Until(() => Nodes(widget.Render().CreateSnapshot("controller", 12).Root).Any(n => n.Id == "setup.primary"));
        var view = widget.RenderSnapshot("controller", 13);
        Check(await widget.OnControllerInputAsync(new(ControllerButton.B, ControllerEventPhase.Pressed,
            ControllerInputContext.OpenWidget, "setup.primary", ActiveInputScopeId: view.ActiveInputScopeId, SnapshotSequence: view.Sequence)), "B did not return from settings");
        // The admitted Back action may still be queued when the first snapshot is read.
        await Until(() => Nodes(widget.Render().CreateSnapshot("controller", 14).Root)
            .SingleOrDefault(n => n.Id.StartsWith("music.scroll.", StringComparison.Ordinal))
            ?.IndexedCollection is { Count: > 0 });
        Check(widget.Render().FocusGroupEntryRequest?.GroupId == BrowseScroll(widget).Id, "Settings return lost logical content focus");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task IndexedAuthority()
{
    var (widget, service) = await Start();
    try
    {
        service.PageOverride = new("Duplicates", [new("same", "song", "First occurrence"), new("same", "song", "Second occurrence")]);
        await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "authority");
        var declaration = Nodes(host.CurrentSnapshot.Root).Single(node => node.IndexedCollection is not null);
        using var old = await host.AcquireAsync(declaration.Id, 0, 2);
        Check(old.Range.Items[0].Key != old.Range.Items[1].Key, "Duplicate songs share occurrence identity");
        var second = old.Range.Items[1];
        Check(old.RouteAction(second.Key, ControllerButton.A, contextActionOwnerId: second.Root.Id, contextActionId: "next.1") == WidgetOperationAdmission.Enqueued, "Second occurrence action rejected");
        await Until(() => service.NextSongs.Count == 1);
        Check(service.NextSongs.Single().Title == "Second occurrence", "Index action resolved wrong duplicate");
        service.PlaybackTick(); host.PublishSnapshot();
        using var tick = await host.AcquireAsync(declaration.Id, 1, 1);
        Check(tick.Range.Items[0].Key == second.Key && tick.Range.Source == old.Range.Source, "Playback tick retired unchanged items");
        service.PageOverride = new("Replacement", [new("new", "song", "Replacement song")]);
        await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        host.PublishSnapshot();
        Check(old.RouteAction(second.Key, ControllerButton.A) is null, "Old query invoked a replacement row");
        await widget.OnActionAsync(new("next.0", "item.0"));
        Check(service.NextSongs.Count == 1, "Parent-only action invented indexed row authority");
        using var current = await host.AcquireAsync(declaration.Id, 0, 1);
        var row = current.Range.Items[0];
        Check(current.RouteAction(row.Key, ControllerButton.A, contextActionOwnerId: row.Root.Id, contextActionId: "next.0") == WidgetOperationAdmission.Enqueued, "Replacement unavailable");
        await Until(() => service.NextSongs.Count == 2);
        Check(service.NextSongs.Any(item => item.Title == "Replacement song"), "Replacement action resolved wrong captured data");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task CursorTraversal()
{
    var (widget, service) = await Start();
    try
    {
        service.PageOverride = new("Many albums", Enumerable.Range(0, 500).Select(i => new MusicItem("album" + i, "album", "Album " + i)).ToArray());
        await widget.OnActionAsync(new("refresh", "refresh"));
        await Until(() => BrowseScroll(widget).IndexedCollection is { Count: 500 });
        var before = BrowseScroll(widget).IndexedCollection;
        using (var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "large-styles"))
        {
            var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(AppContext.BaseDirectory, "standalone.wrss");
            _ = WidgetRail.WidgetBridge.BridgeRenderStyleResolver.Resolve(host.CurrentSnapshot, theme);
            using var page = await host.AcquireAsync(BrowseScroll(widget).Id, 0, 32);
            _ = WidgetRail.WidgetBridge.BridgeRenderStyleResolver.ResolveRange(page.Range, theme);
        }
        foreach (var index in new[] { 0, 499, 120, 2, 250 })
            Check((await Rows(widget, index, 1))[0].ActionId == "item." + index, "Direct random access returned wrong occurrence");
        Check(BrowseScroll(widget).Children.Count == 0 && BrowseScroll(widget).ScrollNearEndActionId is null, "Legacy cursor/tree still present");
        await RowAction(widget, "item.499");
        await Until(() => service.BrowseCalls.Contains("album:album499") && widget.Render().FocusGroupEntryRequest is not null);
        await widget.OnActionAsync(new("back", "test"));
        Check(widget.Render().FocusGroupEntryRequest?.IndexedItem is { Index: 499 }, "Deep Back lost exact occurrence");
        Check(BrowseScroll(widget).IndexedCollection == before, "Back replaced retained query");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task NestedDetailReturn()
{
    foreach (var mode in new[] { "reordered", "removed", "ambiguous" })
    {
        var (widget, service) = await Start();
        try
        {
            var artistReads = 0;
            service.BrowseHandler = (kind, value, _) => Task.FromResult(kind switch
            {
                "home" => new MusicPage("Artists", [new("artist", "artist", "Artist")]),
                "artist" => new MusicPage("Artist albums", ++artistReads == 1
                    ? [new("other", "album", "Other"), new("selected", "album", "Selected"), new("last", "album", "Last")]
                    : [new(mode == "ambiguous" ? "selected" : "last", "album", "Last"), new("other", "album", "Other"),
                        new(mode == "removed" ? "replacement" : "selected", "album", "Selected updated")]),
                _ => new MusicPage("Album songs", [new("song", "song", "Song")]),
            });
            await widget.OnActionAsync(new("refresh", "refresh"));
            await Until(() => BrowseScroll(widget).IndexedCollection is { Count: 1 } && widget.Render().FocusGroupEntryRequest is not null);
            await RowAction(widget, "item.0");
            await Until(() => artistReads == 1 && BrowseScroll(widget).IndexedCollection is { Count: 3 } && widget.Render().FocusGroupEntryRequest is not null);
            await RowAction(widget, "item.1");
            await Until(() => service.BrowseCalls.Contains("album:selected") && BrowseScroll(widget).IndexedCollection is { Count: 1 } && widget.Render().FocusGroupEntryRequest is not null);
            await widget.OnActionAsync(new("back", "back"));
            await Until(() => artistReads == 2 && BrowseScroll(widget).IndexedCollection is { Count: 3 } && widget.Render().FocusGroupEntryRequest is not null);
            var target = widget.Render().FocusGroupEntryRequest?.IndexedItem;
            Check(mode == "reordered" ? target is { Index: 2 } : target is null,
                "Back reused a stale or ambiguous row identity: " + mode);
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
}

static ViewNode BrowseScroll(StandaloneMusicWidget widget) => Nodes(widget.Render().CreateSnapshot("focus", 1).Root)
    .Single(n => n.Id.StartsWith("music.scroll.", StringComparison.Ordinal));

static async Task RetainedSections()
{
    var (widget, service) = await Start();
    try
    {
        service.PageOverride = new("Saved playlists", Enumerable.Range(0, 150).Select(i => new MusicItem("PL" + i, "playlist", "Playlist " + i)).ToArray());
        await widget.OnActionAsync(new("tab.library", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        var before = BrowseScroll(widget);
        var last = (await Rows(widget, 149, 1))[0];
        var calls = service.BrowseCalls.Count;
        foreach (var destination in new[] { "home", "search", "queue" })
        {
            await widget.OnActionAsync(new("tab." + destination, "test"));
            await Until(() => widget.Render().FocusGroupEntryRequest is not null);
            Check(BrowseScroll(widget).Id != before.Id, "Independent sections share collection identity");
            await widget.OnActionAsync(new("tab.library", "test"));
            Check(BrowseScroll(widget).IndexedCollection == before.IndexedCollection, "Section switch reset query");
            Check((await Rows(widget, 149, 1))[0].CollectionItemKey == last.CollectionItemKey, "Section switch changed occurrence");
        }
        Check(service.BrowseCalls.Count == calls, "Loaded sections refetched data");
        await widget.OnActionAsync(new("library.songs", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        var songs = BrowseScroll(widget);
        await widget.OnActionAsync(new("tab.home", "test")); await widget.OnActionAsync(new("tab.library", "test"));
        Check(BrowseScroll(widget).Id == songs.Id && BrowseScroll(widget).IndexedCollection == songs.IndexedCollection, "Library lost last filter");
        await widget.OnActionAsync(new("library.playlists", "test"));
        Check(BrowseScroll(widget).IndexedCollection == before.IndexedCollection, "Filter switch lost query");
        await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        Check(BrowseScroll(widget).IndexedCollection!.QueryGeneration > before.IndexedCollection!.QueryGeneration, "Refresh did not retire query");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task LibraryFilterFocus()
{
    var (widget, service) = await Start();
    try
    {
        await widget.OnActionAsync(new("tab.library", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        service.PendingLibrary = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await widget.OnActionAsync(new("library.songs", "library.songs"));
        await Until(() => service.BrowseCalls.Contains("library:songs"));
        var loading = widget.Render().CreateSnapshot("filters", 1);
        Check(loading.InitialFocusId == "library.songs", "Loading Songs moved focus to another filter");
        Check(loading.FocusGroupEntryRequest is null, "Loading entered the toolbar as if it were results");
        Check(!Nodes(loading.Root).Any(n => n.InitialChildFocusId?.StartsWith("library.", StringComparison.Ordinal) == true),
            "A loading list remembers Library toolbar focus");
        service.PendingLibrary.SetResult(new("Saved songs", [new("song", "song", "Saved song")]));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        var loaded = widget.Render().CreateSnapshot("filters", 2);
        var group = Nodes(loaded.Root).Single(n => n.Id == loaded.FocusGroupEntryRequest!.GroupId);
        Check(group.Kind == ViewNodeKind.IndexedCollection && loaded.InitialFocusId == group.Id,
            "Loaded Songs did not enter its first result");
        Check(!Nodes(group).Any(n => n.Id.StartsWith("library.", StringComparison.Ordinal)), "Filter controls remain in list focus memory");
        Check((await Rows(widget, 0, 1))[0].Focus?.Up == "library.songs", "Up from Songs returns to the wrong filter");
        await widget.OnActionAsync(new("library.albums", "library.albums"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        await widget.OnActionAsync(new("library.songs", "library.songs"));
        Check(widget.Render().FocusGroupEntryRequest!.GroupId == group.Id, "Revisiting Songs lost its list focus group");
        service.PendingLibrary = null;
        service.PageOverride = new("Empty songs", []);
        await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        var empty = widget.Render().CreateSnapshot("filters", 3);
        Check(empty.InitialFocusId == "empty.search" && Nodes(empty.Root).Single(n => n.Id == empty.FocusGroupEntryRequest!.GroupId).InitialChildFocusId == "empty.search",
            "Empty Library results lack a valid focus target");
    }
    finally { service.PendingLibrary?.TrySetResult(new("Canceled", [])); await WidgetTestHost.DestroyAsync(widget); }
}

static async Task SharedPlaylistLinks()
{
    var (widget, service) = await Start();
    try
    {
        await widget.OnActionAsync(new("tab.search", "test"));
        const string canonical = "https://music.youtube.com/playlist?list=PL_shared-123";
        var input = "https://www.youtube.com/playlist?si=" + new string('a', 64) + "&list=PL_shared-123#share";
        var field = Nodes(widget.Render().CreateSnapshot("links", 1).Root).Single(n => n.Id == "search");
        Check(field.TextEntryMaximumLength >= input.Length, "Shared link could be truncated");
        service.Suggestions = (_, _) => throw new InvalidOperationException("Link leaked to suggestions");
        var query = new TextSuggestionQuery("search", field.TextEntrySuggestions!.Key, "11111111111111111111111111111111", 1, input);
        Check((await widget.OnSuggestTextAsync(query, default)).Unavailable, "Suggestions enabled for link");

        var calls = service.BrowseCalls.Count;
        foreach (var invalid in new[] { canonical + "&list=other", canonical + "%26x", canonical + new string('x', 129),
            "https://music.youtube.com.example.test/playlist?list=PL123", "https://user@youtube.com/playlist?list=PL123",
            "http://youtube.com/playlist?list=PL123", "https://youtube.com/playlist?list=", "https://youtube.com/watch?v=test" })
        {
            await widget.OnActionAsync(new("search", "search") { CommittedText = invalid });
            Check(Nodes(widget.Render().CreateSnapshot("links", 2).Root).Any(n => n.Id == "music.status" &&
                n.Text?.Contains("playlist link", StringComparison.Ordinal) == true), "Invalid link lacked feedback");
        }
        await widget.OnActionAsync(new("search", "search") { CommittedText = input });
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        Check(service.BrowseCalls.Count == calls + 1 && service.BrowseCalls.Contains("playlist:PL_shared-123"),
            "Expected one playlist request using only the ID");
        var normalized = Nodes(widget.Render().CreateSnapshot("links", 3).Root).Single(n => n.Id == "search");
        Check(normalized.TextEntryValue == canonical, "Search field retained share parameters");
        var before = BrowseScroll(widget).IndexedCollection;
        await widget.OnActionAsync(new("tab.home", "test"));
        await widget.OnActionAsync(new("tab.search", "test"));
        Check(before != null && BrowseScroll(widget).IndexedCollection == before && service.BrowseCalls.Count == calls + 1,
            "Tab change lost the shared playlist");
        await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => service.BrowseCalls.Count(call => call == "playlist:PL_shared-123") == 2);
        await widget.OnActionAsync(new("search", "search") { CommittedText = "new song" });
        await Until(() => service.BrowseCalls.Contains("search:new song"));
        Check(service.SearchCalls == 1, "Playlist was submitted as a keyword search");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task RetainedSearch()
{
    var (widget, service) = await Start();
    try
    {
        await widget.OnActionAsync(new("tab.search", "test"));
        await widget.OnActionAsync(new("search", "search") { CommittedText = "first query" });
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        var before = BrowseScroll(widget);
        await widget.OnActionAsync(new("tab.home", "test"));
        var home = BrowseScroll(widget);
        await widget.OnActionAsync(new("tab.search", "test"));
        Check(service.SearchCalls == 1 && BrowseScroll(widget).IndexedCollection == before.IndexedCollection, "Returning to Search refreshed its cursor");
        await widget.OnActionAsync(new("search", "search") { CommittedText = "new query" });
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        Check(service.SearchCalls == 2 && BrowseScroll(widget).IndexedCollection?.QueryGeneration != before.IndexedCollection?.QueryGeneration, "New query did not reset old results");
        service.PendingSearch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await widget.OnActionAsync(new("search", "search") { CommittedText = "slow query" });
        await Until(() => service.SearchCalls == 3);
        await widget.OnActionAsync(new("tab.home", "test"));
        service.PendingSearch.SetResult(new("Stale results", [new("old", "song", "Stale song")]));
        service.PendingSearch = null;
        // A completed replacement drains the old page operation before we inspect Home again.
        await widget.OnActionAsync(new("tab.search", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        await widget.OnActionAsync(new("tab.home", "test"));
        Check(BrowseScroll(widget).IndexedCollection == home.IndexedCollection &&
            !Nodes(widget.Render().CreateSnapshot("test", 1).Root).Any(n => n.Text == "Stale song"), "Late search replaced retained Home");
    }
    finally { service.PendingSearch?.TrySetResult(new("Canceled", [])); await WidgetTestHost.DestroyAsync(widget); }
}

static async Task AccountPages()
{
    var (widget, service) = await Start();
    try
    {
        service.PageOverride = new("Old account", [new("old", "playlist", "Old account playlist")]);
        await widget.OnActionAsync(new("tab.library", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        var before = BrowseScroll(widget);
        await widget.OnActionAsync(new("tab.home", "test"));
        service.PageOverride = new("New account", [new("new", "playlist", "New account playlist")]);
        await widget.OnActionAsync(new("signin", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null && service.BrowseCalls.Count(call => call.StartsWith("home:")) >= 2);
        await widget.OnActionAsync(new("tab.library", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        Check(BrowseScroll(widget).IndexedCollection?.QueryGeneration != before.IndexedCollection?.QueryGeneration &&
            !(await Rows(widget)).SelectMany(Nodes).Any(n => n.Text == "Old account playlist"), "Reconnect reused old account results");
        service.PageOverride = new("Signed out", []);
        await widget.OnActionAsync(new("disconnect", "test"));
        await Until(() => !service.State.Connected && widget.Render().FocusGroupEntryRequest is not null);
        await widget.OnActionAsync(new("tab.home", "test"));
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        Check(BrowseScroll(widget).IndexedCollection is null, "Disconnect retained private Home results");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task BrowsePresentation()
{
    var (widget, service) = await Start();
    try
    {
        service.PageOverride = new("Library result", [new("PL.fixture", "playlist", "Fixture playlist")]);
        await widget.OnActionAsync(new("tab.library", "test"));
        await Until(() => BrowseScroll(widget).IndexedCollection is { Count: > 0 });
        var view = widget.Render().CreateSnapshot("ui", 2);
        var toolbar = Nodes(view.Root).Single(n => n.Id == "library.toolbar");
        Check(BrowseScroll(widget).CollectionLayout is { Kind: CollectionLayoutKind.List }, "Library must declare native rows");
        Check((await Rows(widget)).All(row => row.CollectionItemKey is not null && row.Kind == ViewNodeKind.ActionSurface), "Logical rows lost key/action");
        Check(toolbar.Kind == ViewNodeKind.Row && toolbar.Children[0].Id == "library.filters" && toolbar.Children[1].Id == "refresh", "Refresh not beside filters");
        var filters = toolbar.Children[0];
        Check(filters.Kind == ViewNodeKind.Grid && filters.GridMinimumColumnWidth == 72 && filters.GridMaximumColumns == 4,
            "Library filters must reflow through a native responsive grid");
        Check(filters.Children.Select(node => node.Id).SequenceEqual(new[] { "library.playlists", "library.songs", "library.albums", "library.artists" }) &&
            filters.Children.All(node => node.ActionId == node.Id), "Responsive filters changed their stable focus/action identities");
        Check(filters.Children.Single(node => node.IsSelected == true).Id == "library.playlists", "Selected library filter was lost");
        Check(Nodes(view.Root).Single(n => n.Id == "player.main.scroll").ShowScrollbar == false, "Player scrollbar returned");
        service.PageOverride = new("Home", [new("a", "song", "First", Section: "Quick picks"), new("b", "song", "Second", Section: "Quick picks"), new("c", "playlist", "Mix", Section: "For you")]);
        await widget.OnActionAsync(new("tab.home", "test")); await widget.OnActionAsync(new("refresh", "test"));
        await Until(() => BrowseScroll(widget).IndexedGroups?.Count == 2);
        Check(BrowseScroll(widget).IndexedGroups!.Select(group => group.Header).SequenceEqual(new[] { "Quick picks", "For you" }), "Home section order changed");
        Check(BrowseScroll(widget).IndexedGroups!.Select(group => group.Count).SequenceEqual(new[] { 2, 1 }), "Home group membership changed");
        Check((await Rows(widget)).All(row => row.ActionSurfacePresentation == ActionSurfacePresentation.Poster), "Home lost posters");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task QueueRefresh()
{
    var (widget, service) = await Start();
    try
    {
        await widget.OnActionAsync(new("tab.queue", "test"));
        var before = BrowseScroll(widget).IndexedCollection;
        var original = (await Rows(widget))[0].CollectionItemKey;
        service.PlaybackTick();
        Check(before == BrowseScroll(widget).IndexedCollection && (await Rows(widget))[0].CollectionItemKey == original,
            "Progress tick changed query/content or occurrence");
        await RowAction(widget, "item.0");
        await Until(() => service.Commands.Contains("queue"));
        Check(service.LastValue == 0, "Queue selection lost its captured index");
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        service.ReplaceQueue([new("new", "song", "New queue song")]);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        Check(BrowseScroll(widget).IndexedCollection!.QueryGeneration > before!.QueryGeneration, "Background queue replacement not published");
        Check(Nodes((await Rows(widget))[0]).Any(node => node.Text == "New queue song"), "Old queue retained");
        await using var realService = new MusicService(AppContext.BaseDirectory);
        await realService.SelectQueueItemAsync([new("stale", "song", "Stale queue")], 0, default);
        Check(realService.State.Current is null, "Stale queue selection started playback or changed current item");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task QueueContinuity()
{
    var (widget, service) = await Start();
    try
    {
        var first = new MusicItem("same", "song", "First duplicate");
        var second = new MusicItem("same", "song", "Second duplicate",
            Artwork: "https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg");
        service.ReplaceQueue([first, second]);
        await widget.OnActionAsync(new("tab.queue", "test"));
        var rows = await Rows(widget);
        var keys = rows.Select(row => row.CollectionItemKey).ToArray();
        var secondRowId = rows[1].Id;
        var secondArtworkId = Nodes(rows[1]).Single(node => node.Kind == ViewNodeKind.Image).Id;
        Check(keys[0] != keys[1], "Duplicate occurrences share keys");
        service.ReplaceQueue([new("inserted", "song", "New"), first, second]);
        rows = await Rows(widget);
        Check(rows[1].CollectionItemKey == keys[0] && rows[2].CollectionItemKey == keys[1], "Insertion changes surviving keys");
        Check(rows[2].Id == secondRowId && rows[2].ActionId == "item.2", "Shifted row changes artwork identity or keeps a stale action");
        await RowAction(widget, "remove.1");
        await Until(() => service.Commands.Contains("remove"));
        rows = await Rows(widget);
        Check(rows.Count == 2 && rows[1].CollectionItemKey == keys[1] && ReferenceEquals(service.State.Queue[1], second),
            "Remove did not preserve the remaining duplicate");
        Check(rows[1].Id == secondRowId && rows[1].ActionId == "item.1" &&
            Nodes(rows[1]).Single(node => node.Kind == ViewNodeKind.Image).Id == secondArtworkId,
            "Removal recreates surviving artwork or keeps a stale action");
        var source = BrowseScroll(widget).IndexedCollection!;
        service.ReplaceQueue(service.State.Queue.ToArray());
        Check(BrowseScroll(widget).IndexedCollection!.QueryGeneration == source.QueryGeneration, "Equivalent queue republished membership");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task RemoteSuggestions()
{
    var (widget, service) = await Start();
    try
    {
        await widget.OnActionAsync(new("tab.search", "test"));
        var field = Nodes(widget.Render().CreateSnapshot("suggest", 1).Root).Single(node => node.Id == "search");
        var source = field.TextEntrySuggestions!;
        Check(source.MinimumLength == 2 && source.DebounceMilliseconds == 500 && source.MinimumRequestIntervalMilliseconds == 1000,
            "Provider requests lack typing delay or spacing");
        var query = new TextSuggestionQuery("search", source.Key, "11111111111111111111111111111111", 1, "Song", 6, 96);
        service.Suggestions = (_, _) => Task.FromResult<IReadOnlyList<string>>(["Corrected query", "Song artist", "Song artist", "bad\nvalue"]);
        var result = await widget.OnSuggestTextAsync(query, default);
        Check(result.Items.Select(item => item.Value).SequenceEqual(new[] { "Corrected query", "Song artist" }), "Provider ordering, correction or sanitization lost");
        service.Suggestions = (_, _) => throw new IOException("Offline");
        Check((await widget.OnSuggestTextAsync(query, default)).Items.Count > 0, "Offline provider lost local fallback");
        var pending = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Suggestions = (_, _) => pending.Task;
        using var cancel = new CancellationTokenSource();
        var canceled = widget.OnSuggestTextAsync(query, cancel.Token).AsTask();
        cancel.Cancel();pending.SetResult(["Late result"]);
        try { await canceled; throw new Exception("Canceled suggestion returned"); } catch (OperationCanceledException) { }
        pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var retired = widget.OnSuggestTextAsync(query, default).AsTask();
        await widget.OnActionAsync(new("tab.queue", "test"));
        pending.SetResult(["Late result"]);
        Check((await retired).Unavailable, "Provider result outlived search page");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task LocalSuggestions()
{
    var (widget, service) = await Start();
    try
    {
        await widget.OnActionAsync(new("tab.search", "test"));
        string Source() => Nodes(widget.Render().CreateSnapshot("suggest", 1).Root).Single(node => node.Id == "search").TextEntrySuggestions!.Key;
        var source = Source();
        var calls = service.BrowseCalls.Count;
        var result = await widget.OnSuggestTextAsync(new("search", source, "11111111111111111111111111111111", 1, "Song 2", 6, 96), default);
        Check(result.Items.Any(item => item.Value == "Song 2") && result.Items.Count <= 6, "Loaded names unavailable or unbounded");
        for (var i = 0; i < 30; i++) await widget.OnSuggestTextAsync(new("search", source, "11111111111111111111111111111111", i + 2, "Song", 6, 96), default);
        Check(service.BrowseCalls.Count == calls, "Typing performs provider requests");
        await widget.OnActionAsync(new("search", "search") { CommittedText = "An unusual phrase" });
        await Until(() => widget.Render().FocusGroupEntryRequest is not null);
        result = await widget.OnSuggestTextAsync(new("search", Source(), "11111111111111111111111111111111", 33, "An unusual", 6, 96), default);
        Check(result.Items.Any(item => item.Value == "An unusual phrase"), "Recent search missing whole-entry completion");
        Check((await widget.OnSuggestTextAsync(new("search", source, "11111111111111111111111111111111", 34, "Song"), default)).Unavailable, "Old source accepted");
        await widget.OnActionAsync(new("tab.queue", "test"));
        Check((await widget.OnSuggestTextAsync(new("search", source, "11111111111111111111111111111111", 35, "Song"), default)).Unavailable, "Suggestions outlive search page");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task DockQueuePreview()
{
    var (widget, service) = await Start();
    try
    {
        var repeated = new MusicItem("same", "song", "Repeated");
        service.ReplaceQueue(Enumerable.Repeat(repeated, 15).ToArray());
        var view = widget.RenderSnapshot("dock", 1);
        Check(await widget.OnControllerInputAsync(new(ControllerButton.View, ControllerEventPhase.Pressed,
            ControllerInputContext.PinnedLayoutSelection, SnapshotSequence: view.Sequence)
            { PinnedLayoutId = "music.compact", IsPinnedLayoutSelected = true, IsDockPanel = true }), "Dock selection rejected");
        ViewNode[] Preview()
        {
            var panel = widget.RenderSnapshot("dock", 2);
            foreach (var error in ViewSnapshotValidator.Validate(panel)) throw new Exception(error.ToString());
            return Nodes(panel.PinnedLayouts.Single().Root!).Where(n => n.ActionId?.StartsWith("dock.play.") == true).ToArray();
        }
        foreach (int upcoming in new[] { 0, 1, 3, 10, 11, MusicQueue.MaximumItems - 1 })
        {
            service.ReplaceQueue(Enumerable.Repeat(repeated, upcoming + 1).ToArray());
            Check(Preview().Length == Math.Min(upcoming, 10), "Preview size " + upcoming);
        }
        service.ReplaceQueue([repeated, repeated, repeated]);
        service.SelectCurrent(2);
        service.SetRepeat("one");
        Check(Preview().Length == 0, "Repeat one should not add the current track");
        service.SetRepeat("all");
        Check(Preview().Length == 2, "Repeat all should wrap only once");
        service.SetRepeat("off");
        service.ReplaceQueue(Enumerable.Repeat(repeated, 15).ToArray());
        var snapshot = widget.RenderSnapshot("dock", 2);
        foreach (var error in ViewSnapshotValidator.Validate(snapshot)) throw new Exception(error.ToString());
        var layout = snapshot.PinnedLayouts.Single();
        var rows = Nodes(layout.Root!).Where(n => n.ActionId?.StartsWith("dock.play.") == true).ToArray();
        Check(layout.Dock?.Active == true && rows.Length == 10 && rows.Select(n => n.Id).Distinct().Count() == 10, "Dock queue preview missing");
        await widget.OnActionAsync(new(rows[9].ActionId!, rows[9].Id));
        await Until(() => service.Commands.Contains("queue"));
        Check(service.LastValue == 10, "Wrong duplicate selected");
        service.SelectCurrent(10);
        Check(Preview().Length == 4 && Preview()[0].Id.EndsWith(".11", StringComparison.Ordinal), "Eleventh item missing");
        await widget.OnActionAsync(new(rows[9].ActionId!, rows[9].Id));
        Check(service.Commands.Count(x => x == "queue") == 1, "Current item restarted by a stale gesture");
        service.ReplaceQueue([repeated]);
        await widget.OnActionAsync(new(rows[9].ActionId!, rows[9].Id));
        Check(service.Commands.Count(x => x == "queue") == 1, "Retired queue accepted");
        Check(Nodes(widget.RenderSnapshot("dock", 3).PinnedLayouts.Single().Root!).Any(n => n.Id == "music.dock.end"), "Empty queue hint missing");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task QueueEntryReveal()
{
    var (widget, service) = await Start();
    try
    {
        service.ReplaceQueue(Enumerable.Range(0, 180).Select(index => new MusicItem("song" + index, "song", "Song " + index)).ToArray());
        service.SelectCurrent(120);
        await widget.OnActionAsync(new("tab.queue", "test"));
        var view = widget.Render();
        var request = view.FocusGroupEntryRequest!;
        Check(request.IndexedItem?.Index == 120 && view.ScrollRevealRequest is null &&
            view.InitialFocusId == "music.scroll.queue", "Queue entry moves focus or reveals wrong occurrence");
        foreach (var error in ViewSnapshotValidator.Validate(view.CreateSnapshot("entry", 1))) throw new Exception(error.ToString());
        service.PlaybackTick(); service.SelectCurrent(121);
        Check(widget.Render().FocusGroupEntryRequest == request, "Playback change requests another reveal");
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        Check(widget.Render().FocusGroupEntryRequest == request, "Hide/reopen creates another reveal");
        service.ReplaceQueue(service.State.Queue.Skip(1).ToArray());
        Check(widget.Render().FocusGroupEntryRequest?.IndexedItem is null, "Membership change reissues stale reveal");
        await widget.OnActionAsync(new("tab.home", "test"));
        await widget.OnActionAsync(new("tab.queue", "test"));
        Check(widget.Render().FocusGroupEntryRequest!.RequestId > request.RequestId, "Queue reentry did not create a new request");
        await widget.OnActionAsync(new("tab.home", "test"));
        service.SetPlayback(false);
        await widget.OnActionAsync(new("tab.queue", "test"));
        Check(widget.Render().FocusGroupEntryRequest?.IndexedItem is null, "Empty entry invents playing target");
        service.ReplaceQueue([new("late", "song", "Late")]);
        Check(widget.Render().FocusGroupEntryRequest?.IndexedItem is null, "Late data takes over scrolling after empty entry");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task SongLikePresentation()
{
    var (widget, service) = await Start();
    try
    {
        service.ReplaceQueue([new("same", "song", "First"), new("same", "song", "Second")]);
        await widget.OnActionAsync(new("tab.queue", "test"));
        var before = BrowseScroll(widget).IndexedCollection!;
        service.SetLikePending(true);
        var busyLike = Nodes(widget.Render().CreateSnapshot("like.busy", 1).Root).Single(node => node.ActionId == "song.like");
        Check(busyLike.IsBusy == true && busyLike.IsDisabled != true && busyLike.IsFocusable, "Pending like removes focus eligibility");
        Check(busyLike.PackageIcon?.AssetId=="ytmusic.liked.outline"&&string.IsNullOrEmpty(busyLike.Text),
            "Like uses a themed heart rather than an extra text button row");
        var seekRow=Nodes(widget.Render().CreateSnapshot("like.controls",1).Root).Single(node=>node.Id=="player.main.seek.row");
        Check(Nodes(seekRow).Any(node=>node.Id==busyLike.Id)&&busyLike.Focus?.Left=="player.main.seek.slider"&&
            Nodes(seekRow).Single(node=>node.Id=="player.main.seek.slider").Focus?.Right==busyLike.Id,
            "Like shares the seek row and keeps reciprocal controller navigation");
        service.SetLikePending(false);
        await RowAction(widget, "like.1");
        await Until(() => service.Commands.Contains("like"));
        var after = BrowseScroll(widget).IndexedCollection!;
        Check(before.QueryGeneration == after.QueryGeneration && after.ContentRevision > before.ContentRevision,
            "Rating write resets membership instead of updating content");
        Check(Nodes(widget.Render().CreateSnapshot("like", 1).Root).Any(node => node.AccessibilityLabel == "Unlike song"&&node.PackageIcon?.AssetId=="ytmusic.liked.filled"), "Player state did not show acknowledged like");
        await RowAction(widget, "like.0");
        await Until(() => service.State.LikeFor(service.State.Current!) == false);
        Check(Nodes(widget.Render().CreateSnapshot("like", 2).Root).Any(node => node.AccessibilityLabel == "Like song"&&node.PackageIcon?.AssetId=="ytmusic.liked.outline"), "Unlike did not update current duplicate");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task SeekUnits()
{
    var (widget, service) = await Start();
    try
    {
        service.SetPlayback(true);
        var initial = widget.Render().CreateSnapshot("seek", 1);
        var bands = Nodes(initial.Root).Where(n => n.Drawing?.SliderTrack != null).ToArray();
        Check(bands.Length == 4 && bands.Count(n => n.Drawing!.SliderTrack!.Remaining) == 2 &&
            bands.All(n => n.Drawing!.SliderTrack!.SliderId == "player.main.seek.slider" && n.StyleClasses.Contains("moving")),
            "Seek uses one native slider and a pair of split waveform bands");
        var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(AppContext.BaseDirectory,"standalone.wrss");
        var styles = WidgetRail.WidgetBridge.BridgeRenderStyleResolver.Resolve(initial,theme);
        Check(styles["player.main.seek.wave.bass"].Base["animation-input"].Text == "playback 0" &&
            styles["player.main.seek.wave.lead"].Base["animation-input"].Text == "playback 3",
            "The main scrubber must receive the playback session bass and energy channels.");
        var pin = initial.PinnedLayouts.Single().Root!;
        var compact = Nodes(pin).Where(n => n.Drawing?.SliderTrack != null).ToArray();
        Check(compact.Length == 4 && compact.Count(n => n.Drawing!.SliderTrack!.Remaining) == 2 &&
            compact.All(n => n.Drawing!.SliderTrack!.SliderId == "player.pinned.seek.slider" && n.StyleClasses.Contains("moving")),
            "Pin and flyout use the compact waveform and their own slider");
        Check(Nodes(pin).Single(n => n.Id == "player.pinned.seek.slider").ValueChangedActionId == "player.seek",
            "Pinned scrubber keeps its seek action");
        service.PlaybackTick();
        var tick = widget.Render().CreateSnapshot("seek", 2);
        Check(bands.All(b => Nodes(tick.Root).Single(n => n.Id == b.Id).Drawing == b.Drawing), "Tick rebuilt waveform");
        await widget.OnActionAsync(new("player.seek", "player.main.seek.slider") { RequestedValue = 12500 });
        await Until(() => service.Commands.Contains("seek"));
        Check(service.LastValue == 12.5, "Scrubber milliseconds were not converted to player seconds");
        await widget.OnActionAsync(new("player.volume", "player.main.volume") { RequestedValue = .35 });
        await Until(() => service.Commands.Contains("volume"));
        Check(service.LastValue == .35, "Volume was incorrectly scaled");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task CancelAuth()
{
    var (widget, service) = await Start();
    try
    {
        service.PendingAuth = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await widget.OnActionAsync(new("tab.setup", "settings.open"));
        await widget.OnActionAsync(new("signin", "setup.primary"));
        await Until(() => service.AuthCalls == 1);
        var primary = Nodes(widget.Render().CreateSnapshot("cancel", 1).Root).Single(n => n.Id == "setup.primary");
        Check(primary.ActionId == "signin.cancel" && primary.IsDisabled != true, "Waiting for sign-in leaves no usable primary control");
        await widget.OnActionAsync(new("signin.cancel", "setup.primary"));
        await Until(() => service.CancelCalls == 1 && service.AuthToken.IsCancellationRequested);
        await Until(() => Nodes(widget.Render().CreateSnapshot("cancel", 2).Root).Single(n => n.Id == "setup.primary").ActionId != "signin.cancel");
    }
    finally { service.PendingAuth?.TrySetResult("Canceled"); await WidgetTestHost.DestroyAsync(widget); }
}

static SortedDictionary<string, string> PackageHashes(string root) => new(
    Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToDictionary(
        file => Path.GetRelativePath(root, file),
        file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))),
    StringComparer.Ordinal);

static async Task LateImportDoesNotWrite(string root)
{
    // Exercise the production launch with an offline service fixture. Fresh source
    // modules intentionally have no pycache, including the lazily imported solver.
    var temporary = Path.Combine(Path.GetTempPath(), "WidgetRail-YtMusic-import-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temporary);
    try
    {
        var source = Path.Combine(root, "payload", "python");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (file.Contains("__pycache__", StringComparison.Ordinal) || file.EndsWith(".pyc", StringComparison.Ordinal)) continue;
            var target = Path.Combine(temporary, "python", Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        Directory.CreateDirectory(Path.Combine(temporary, "service"));
        File.WriteAllText(Path.Combine(temporary, "service", "service.py"), """
            import json, sys
            for line in sys.stdin:
                request = json.loads(line)
                import yt_dlp_ejs.yt.solver
                print(json.dumps({"id": request["id"], "result": {"connected": False}}), flush=True)
            """);
        var before = PackageHashes(temporary);
        await using (var service = new MusicService(temporary))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await service.InitializeAsync(timeout.Token);
        }
        Check(before.SequenceEqual(PackageHashes(temporary)), "Production launch wrote cache files during late solver import");
        // Negative control: the old launch flags must reproduce the mutation in
        // this disposable fixture, proving the check exercises a writable import.
        var oldLaunch = new System.Diagnostics.ProcessStartInfo(Path.Combine(temporary, "python", "python.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-I", "-c", "import yt_dlp_ejs.yt.solver" }) oldLaunch.ArgumentList.Add(argument);
        using var control = System.Diagnostics.Process.Start(oldLaunch)!;
        await control.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Check(control.ExitCode == 0 && !before.SequenceEqual(PackageHashes(temporary)),
            "Old flags did not reproduce the cache mutation; the regression fixture is ineffective");
    }
    finally { Directory.Delete(temporary, recursive: true); }
}

sealed class FakeService : IMusicService
{
    public MusicState State { get; private set; } = new(true, [new("M7lc1UVf-VE", "song", "Playing")], 0, false, "off", new("M7lc1UVf-VE", true));
    public event Action? Changed;
    public void PlaybackTick() { State = State with { Player = State.Player with { Position = State.Player.Position + 1 } }; Changed?.Invoke(); }
    public void SetPlayerError(string? error) { State = State with { Player = State.Player with { Error = error } }; Changed?.Invoke(); }
    public void ReplaceQueue(IReadOnlyList<MusicItem> queue) { State = State with { Queue = queue, Index = 0 }; Changed?.Invoke(); }
    public void SelectCurrent(int index) { State = State with { Index = index }; Changed?.Invoke(); }
    public void SetRepeat(string repeat) { State = State with { Repeat = repeat }; Changed?.Invoke(); }
    public void Buffer()
    {
        State = new(true, [new("next", "song", "Next", "Artist", "https://example.org/next.png")],
            0, false, "off", new("next", Buffering: true));
        Changed?.Invoke();
    }
    public void PauseForComparison()
    {
        State = State with { Player = new("song1", false, Duration: 74, Volume: .45, Muted: true) };
        Changed?.Invoke();
    }
    public void SetPlayback(bool playing, string trackId = "test")
    {
        State = playing ? new(true, [new(trackId, "song", "A song title", "Artist name", "https://example.invalid/fixture.png")], 0, false, "off", new(trackId, true, Position: 15, Duration: 196))
            : new(true, [], -1, false, "off", new());
        Changed?.Invoke();
    }
    public TaskCompletionSource? PendingRadio;
    public TaskCompletionSource<PlayNextResult>? PendingNext;
    public TaskCompletionSource<MusicPage>? PendingSearch;
    public TaskCompletionSource<MusicPage>? PendingLibrary;
    public TaskCompletionSource<string>? PendingAuth;
    public int RadioCalls, SearchCalls, AuthCalls, CancelCalls;
    public readonly System.Collections.Concurrent.ConcurrentBag<string> BrowseCalls = [];
    public CancellationToken AuthToken;
    public bool Disposed;
    public double? LastValue;
    public MusicPage? PageOverride;
    public Func<string, string, CancellationToken, Task<MusicPage>>? BrowseHandler;
    public readonly System.Collections.Concurrent.ConcurrentBag<string> Commands = [];
    public readonly System.Collections.Concurrent.ConcurrentBag<MusicItem> NextSongs = [];
    public Task InitializeAsync(CancellationToken token) => Task.CompletedTask;
    public Func<string, CancellationToken, Task<IReadOnlyList<string>>>? Suggestions;
    public Task<IReadOnlyList<string>> SearchSuggestionsAsync(string query, CancellationToken token) =>
        Suggestions?.Invoke(query, token) ?? Task.FromResult<IReadOnlyList<string>>([]);
    public Task<string> SignInAsync(CancellationToken token) { AuthCalls++; AuthToken = token; return PendingAuth?.Task.WaitAsync(token) ?? Task.FromResult("Connected"); }
    public Task CancelSignInAsync(CancellationToken token) { CancelCalls++; return Task.CompletedTask; }
    public Task DisconnectAsync(CancellationToken token) { State = MusicState.Empty; Changed?.Invoke(); return Task.CompletedTask; }
    public async Task<MusicPage> BrowseAsync(string kind, string value, CancellationToken token)
    {
        BrowseCalls.Add(kind + ":" + value);
        if (BrowseHandler is not null) return await BrowseHandler(kind, value, token);
        if (PageOverride is not null) return PageOverride;
        if (kind == "search")
        {
            SearchCalls++;
            return PendingSearch is not null ? await PendingSearch.Task : new MusicPage("Search results", [new("result", "song", "Search song")]);
        }
        if (kind == "library") return PendingLibrary is not null ? await PendingLibrary.Task : new MusicPage("Library result", []);
        return new MusicPage("Home", Enumerable.Range(0, 30).Select(i => new MusicItem(i.ToString(), "song", "Song " + i)).ToArray());
    }
    public Task PlayAsync(IReadOnlyList<MusicItem> tracks, int index, CancellationToken token) => Task.CompletedTask;
    public Task SelectQueueItemAsync(IReadOnlyList<MusicItem> expectedQueue, int index, CancellationToken token)
    {
        CheckQueue(expectedQueue, index);
        Commands.Add("queue"); LastValue = index;
        return Task.CompletedTask;
    }
    public Task RemoveQueueItemAsync(IReadOnlyList<MusicItem> expectedQueue, int index, CancellationToken token)
    {
        CheckQueue(expectedQueue, index);
        State = MusicQueue.Remove(State, State.Queue, index).State;
        Commands.Add("remove"); Changed?.Invoke();
        return Task.CompletedTask;
    }
    public void SetLikePending(bool pending)
    { State = State with { PendingLikes = pending ? new HashSet<string> { State.Current!.Id } : new HashSet<string>() }; Changed?.Invoke(); }
    public Task ReadSongLikeAsync(MusicItem item, CancellationToken token) => Task.CompletedTask;
    public Task SetSongLikeAsync(MusicItem item, bool liked, CancellationToken token)
    {
        State = State with { SongLikes = new Dictionary<string, bool?>(State.SongLikes) { [item.Id] = liked } };
        Commands.Add("like"); Changed?.Invoke(); return Task.CompletedTask;
    }
    private void CheckQueue(IReadOnlyList<MusicItem> queue, int index)
    { if (!ReferenceEquals(State.Queue, queue) || index < 0 || index >= queue.Count) throw new InvalidOperationException("Wrong captured queue authority"); }
    public Task<PlayNextResult> PlayNextAsync(MusicItem item, CancellationToken token) { NextSongs.Add(item); return PendingNext?.Task.WaitAsync(token) ?? Task.FromResult(new PlayNextResult(1, false)); }
    public Task RadioAsync(MusicItem song, CancellationToken token) { RadioCalls++; return PendingRadio?.Task.WaitAsync(token) ?? Task.CompletedTask; }
    public Task CommandAsync(string command, double? value, CancellationToken token) { LastValue = value; Commands.Add(command); return Task.CompletedTask; }
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}
