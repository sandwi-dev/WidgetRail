using WidgetRail.Samples.SpotifyWidget;
using WidgetRail.WrailCli;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;
using System.Security.Cryptography;
using System.Text;

if (args is ["--export-matched-panels", var comparisonDirectory])
{
    var tracks = WidgetRail.Tests.RendererFixtureExporter.SampleTracks;
    var harness = QueuePreviewHarness(tracks.Length - 1);
    harness.Playback = harness.Playback with
    {
        IsPlaying = false, ProgressMilliseconds = 28000, DurationMilliseconds = 74000,
        Item = harness.Playback.Item! with
        {
            Title = tracks[0], Subtitle = "Midnight Orchestra", ContextName = "Tidal Lines",
            ArtworkUrl = "https://example.invalid/comparison.png"
        }
    };
    harness.Queue = harness.Queue with { Items = harness.Queue.Items.Select((item, i) =>
        item with { Title = tracks[i + 1], Subtitle = "Midnight Orchestra" }).ToArray() };
    var widget = await StartAsync(harness);
    try
    {
        var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(
            Path.Combine(AppContext.BaseDirectory, "styles"), "default.wrss", true);
        var host = WidgetTestHost.CreatePinnedLayoutHost(widget, "spotify.comparison");
        Assert.True(await host.SelectAsync(SpotifyPresentation.UpNextPinnedLayoutId), "Select queue pin");
        await WaitUntil(() => PinnedQueueRows(widget.Render().CreateSnapshot("inspect", 1)).Length == 10);
        await host.ReplaceSnapshotAsync();
        WidgetRail.Tests.RendererFixtureExporter.WritePlayer(comparisonDirectory, "spotify-queue",
            host.CurrentSnapshot, SpotifyPresentation.UpNextPinnedLayoutId, theme);
        Assert.True(await host.SelectAsync(SpotifyPresentation.CompactPinnedLayoutId), "Select compact pin");
        WidgetRail.Tests.RendererFixtureExporter.WritePlayer(comparisonDirectory, "spotify-compact",
            host.CurrentSnapshot, SpotifyPresentation.CompactPinnedLayoutId, theme);
    }
    finally { await StopAsync(widget); }
    return;
}

if (args is ["--export-queue-states", var statesDirectory])
{
    await ExportSpotifyQueueStates(statesDirectory);
    return;
}

if (args is ["--export-panels", var directory])
{
    Environment.SetEnvironmentVariable("WRAIL_PLAYER_FIXTURES", directory);
    await PinnedUpNextLimit();
    return;
}

if (args is ["--export-player-layout", var playerDirectory])
{
    Environment.SetEnvironmentVariable("WRAIL_COLLECTION_LAYOUT_OUTPUT", playerDirectory);
    await SpotifyResponsiveLayoutTests.PersistentPlayerNavigationAndMetadataContract();
    return;
}

if (args is ["--export-queue-layout" or "--export-liked-layout", var queueDirectory])
{
    var liked = args[0] == "--export-liked-layout";
    var collectionId = liked ? "spotify.liked.scroll" : "spotify.queue.scroll";
    Directory.CreateDirectory(queueDirectory);
    var provider = SpotifyHarness.Ready();
    provider.Queue = new(provider.Queue.CurrentlyPlaying, Enumerable.Range(0, 16).Select(index =>
        new SpotifyMediaItemSummary(SpotifyPlaybackItemType.Track,
            index is 7 or 12 ? "The same song appears twice" : index == 2 ? "An intentionally long song title with a live performance, remastered edition and several featured artists" : "Queue song " + index,
            index == 2 ? "A long artist name with collaborators and an extended album title" : "Fixture artist", 201000,
            "https://example.invalid/fixture.png", "spotify:track:" + (index is 7 or 12 ? "duplicate" : "queue" + index),
            "https://open.spotify.com/track/" + (index is 7 or 12 ? "duplicate" : "queue" + index), true)).ToArray(), false);
    var widget = await StartAsync(provider);
    try
    {
        if (liked)
        {
            provider.LikedHandler = (offset, limit, _) => ValueTask.FromResult(new SpotifyPlaylistItemsPageSummary(
                provider.Queue.Items.Select((song, i) => song with { Uri = "spotify:track:liked" + i }).ToArray(), offset, limit, 16));
            await widget.OnActionAsync(new("spotify.liked.open", "spotify.liked.open"));
        }
        else await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
        await WaitUntil(() => ContainsId(widget.RenderSnapshot("queue-layout", 1).Root, collectionId));
        using var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "queue-layout");
        if (liked) { await indexed.ContinueAsync(collectionId); indexed.PublishSnapshot(); }
        using var lease = await indexed.AcquireAsync(collectionId, 0, 16);
        Assert.Equal(16, lease.Range.Items.Select(item => item.Key).Distinct().Count());
        Assert.True(lease.Range.Items.All(item => item.Root.IsSelected != true), "Spotify must not label an upcoming occurrence as playing");
        using var snapshot = System.Text.Json.JsonDocument.Parse(SnapshotJson.Serialize(indexed.CurrentSnapshot));
        await File.WriteAllTextAsync(Path.Combine(queueDirectory, "Spotify.queue.json"), System.Text.Json.JsonSerializer.Serialize(new
        {
            snapshot = snapshot.RootElement, collectionId,
            rows = lease.Range.Items, currentInRows = false, duplicateIndexes = new[] { 7, 12 },
        }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
        { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase) } }));
    }
    finally { await StopAsync(widget); }
    return;
}

var tests = new (string Name, Func<Task> Run)[]
{
    ("Liked Songs loads lazily and handles playback, menu actions and Back", SpotifyDiscoveredTests.LikedSongs),
    ("Liked Songs handles empty, retry and late results", SpotifyDiscoveredTests.LikedSongsRecovery),
    ("Liked Songs rejects stale play requests and moved tracks", SpotifyDiscoveredTests.LikedSongsPlaybackChanges),
    ("Spotify music saved state batches deduplicates and fences account races", SpotifyMusicWorkflowTests.SavedState),
    ("Spotify music library UI coalesces writes and rejects old song actions", SpotifyMusicWorkflowTests.PlayerSavedState),
    ("Spotify music suggestions are local whole-entry and reject stale sources", SpotifyMusicWorkflowTests.Suggestions),
    ("Spotify music queue refresh preserves content and current track is separate", SpotifyMusicWorkflowTests.QueueRefresh),
    ("Spotify Connect restores artwork and motion without a post-write read", SpotifyNotificationTests.BackgroundConnect),
    ("Spotify background local events publish without additional polling and retire safely", SpotifyNotificationTests.BackgroundPlayback),
    ("Spotify notifications deduplicate and activity distinguishes local and remote playback", SpotifyNotificationTests.Run),
    ("Player publication follows confirmed local Spotify transport only", SpotifyNotificationTests.PublishedPlayer),
    ("Discovered Spotify sources retain prefixes captured actions and route return", SpotifyDiscoveredTests.PrefixAndReturn),
    ("Discovered Spotify search preserves occurrence identity and rejects replacement", SpotifyDiscoveredTests.Search),
    ("Search preserves the Spotify queue and skips a confirmed next track", SpotifyDiscoveredTests.SearchQueue),
    ("Search protects unreadable and unsupported queues unless explicitly replaced", SpotifyDiscoveredTests.SearchQueueProtection),
    ("Late Search queue reads cannot start playback after a device or query change", SpotifyDiscoveredTests.SearchQueueLate),
    ("Discovered Spotify detail refresh retains occurrence and header contracts", SpotifyDiscoveredTests.DetailRefreshAndOccurrences),
    ("Discovered Spotify retries sparse pages and respects metadata caps", SpotifyDiscoveredTests.RetrySparseAndCap),
    ("Discovered Spotify caches metadata and restores nested Setup item focus", SpotifyDiscoveredTests.DetailCacheAndSetupReturn),
    ("Discovered Spotify late detail cannot reopen a dismissed route", SpotifyDiscoveredTests.LateDetailCannotReopen),
    ("Discovered Spotify batches and simultaneous tail demands retain prefix input", SpotifyDiscoveredTests.LibraryBatchesAndSingleFlight),
    ("Discovered Spotify typed search context actions and section entry remain correct", SpotifyDiscoveredTests.SearchKindsMenuAndSections),
    ("Discovered Spotify late search and lifecycle preserve the current query", SpotifyDiscoveredTests.LateSearchAndLifecycle),
    ("Discovered Spotify production history exceeds the former window without eviction", SpotifyDiscoveredTests.ProductionHistory),
    ("Discovered Spotify superseded selection and refresh cannot replace current detail", SpotifyDiscoveredTests.SupersededSelectionAndRefresh),
    ("Discovered Spotify demand cancellation preserves logical detail through lifecycle", SpotifyDiscoveredTests.DetailDemandLifecycle),
    ("Local play pause state and permissions stay aligned through stale cloud refresh", LocalTransportPermissions),
    ("Local events publish full playback and source loss refreshes remote state", LocalPlaybackEvents),
    ("Local queue rejects lagging cloud state then publishes the settled list", LocalQueueSettlement),
    ("Local queue retries are bounded and expose a recoverable warning", LocalQueueSettlementBounded),
    ("Local queue retry stops when the widget is destroyed", LocalQueueSettlementCancellation),
    ("Fresh Spotify opens Devices first and loads its cached device page", DevicesFirst),
    ("Playlist disk cache survives restart and isolates authorizations", PlaylistDiskPersistence),
    ("Playlist disk failures corruption and quota limits remain cache misses", PlaylistDiskFailures),
    ("Playlist snapshot versions reuse pages only after fresh metadata", PlaylistVersionCache),
    ("Playlist cache evicts bounded pages and rejects obsolete writes", PlaylistCacheBounds),
    ("Playlist route publication never mixes list focus with detail content", PlaylistRoutePublication),
    ("Queue selection preserves suffix and skips first item without replacing context", QueuePlaybackPreservesTail),
    ("Indexed queue retains stable queries and rejects replaced observation actions", IndexedQueueAuthority),
    ("Play here follow-up reads stop after the bounded settlement budget", LocalStartSettlementBudget),
    ("Play here reconciles stale idle playback without waiting for idle poll", LocalStartReconcilesIdle),
    ("Opening the widget never starts OAuth", OpeningNeverConnects),
    ("Disconnected copy and paired actions remain bounded and centered", DisconnectedLayoutContract),
    ("Primary actions keep theme-safe fill and focus contrast", PrimaryActionContrast),
    ("Volume is available per device, coalesced and guarded against stale input", VolumeControls),
    ("Tray rejects concurrent duplicate toggles and a superseded account", TrayConcurrency),
    ("Background tray keeps a revalidated toggle after pause and play", TrayToggleAfterAcknowledgement),
    ("Tray playback pins the account and device and rejects a changed device", TrayDevice),
    ("Unconfigured state provides safe exact setup guidance", UnconfiguredSetup),
    ("Pin and flyout waveform preference persists independently of the main player", PinnedWaveformPreference),
    ("Setup is a nested B-dismissible input scope", NestedSetupBack),
    ("Setup uses a bounded controller-native scroll surface", SetupUsesVerticalScroll),
    ("Reopening setup starts a fresh scroll entry", SetupReopenResetsScrollIdentity),
    ("Setup code and text styles remain compact and bounded", SetupCodeAndTextAreBounded),
    ("Setup check refreshes newly saved configuration without starting OAuth", SetupCheckRefreshesConfiguration),
    ("Configured Ready exposes one setup action in both responsive rails", ConfiguredReadySetupAction),
    ("Committed setup text writes once and refreshes configuration", SetupConfigureWritesAndRefreshes),
    ("Setup write failure remains visible and retryable", SetupConfigureFailure),
    ("Setup write cancellation retains configuration and the setup scope", SetupConfigureCancellation),
    ("Connect action acknowledges while OAuth remains pending", ConnectAcknowledgesWhilePending),
    ("OAuth survives Background and reconciles when visible", ConnectSurvivesBackground),
    ("Explicit connect requests implemented playback and library scopes", ExplicitConnect),
    ("Ready UI exposes native controller transport without a duplicate footer", ReadyControllerUi),
    ("Ready UI publishes responsive wide and compact navigation", ResponsiveNavigation),
    ("Desktop acrylic covers every Spotify state and both pins without clearing content panels", SpotifyResponsiveLayoutTests.DesktopAcrylicBoundaries),
    ("Ready UI publishes persistent player navigation metadata and WRSS contracts", SpotifyResponsiveLayoutTests.PersistentPlayerNavigationAndMetadataContract),
    ("Collection pages load lazily and remain cached", LazyPageLoading),
    ("Up Next pin and dock preview at most ten upcoming items", PinnedUpNextLimit),
    ("Only the Up Next dock constrains queue height", UpNextDockViewport),
    ("Pinned Up Next is a finite native scroll with exact duplicate queue actions", PinnedUpNextFiniteActions),
    ("Pinned Up Next preserves disabled rows and rejects retired projection targets", PinnedUpNextDisabledAndRetired),
    ("Admitted Up Next actions cannot cross panel lifetimes or queue replacements", DelayedUpNextActions),
    ("Typed pinned Up Next demand survives lifecycle and transport",
        TypedPinnedUpNextDemandSurvivesLifecycleAndTransport),
    ("Spotify pins require a loaded track and stay available while paused", PinnedUpNextDelayedStartup),
    ("Queue realizes deep bounded occurrences with native navigation authority", QueueTraversesContinuously),
    ("Duplicate queue occurrences keep unique exact actions", DuplicateQueueOccurrencesRouteExactly),
    ("Occurrence identity retention is bounded by the collection window", OccurrenceIdentityIsBounded),
    ("Active polling reuses configuration and authorization state", PollingRequestBudget),
    ("Transient refresh failures retain the last-good route and use bounded backoff", TransientRefreshRetainsLastGood),
    ("Fatal refresh failures select exact safe states", FatalRefreshFailuresSelectSafeState),
    ("Refresh polling cannot publish after the Active lifetime", RefreshPollingLifecycle),
    ("Devices expose trusted local playback and safe transfer actions", DeviceActions),
    ("Pending local start and stop retain focus eligibility and reject duplicate operations", LocalDeviceBusyKeepsFocus),
    ("Provider local startup remains focusable while unavailable states remain disabled", LocalDeviceUnavailableRemainsDisabled),
    ("Pending setup buttons remain focusable without admitting competing actions", SetupBusyButtonsKeepFocus),
    ("Missing playback device produces actionable guidance", MissingPlaybackDeviceGuidance),
    ("Progress is projected locally without provider polling", ProjectedProgress),
    ("Playback actions publish optimistic state and reconcile", OptimisticPlayback),
    ("Pending transport controls remain focusable while busy", PendingTransportControlsKeepFocus),
    ("State-relative toggle restrictions preserve main and pinned focus through acknowledgement", ToggleRestrictionFocus),
    ("X playback keeps the stable page entry through pending and terminal",
        PlaybackShortcutKeepsStablePageEntry),
    ("Optimistic controls survive pre-response observations and settle",
        OptimisticControlsSurvivePreResponseObservations),
    ("Optimistic controls roll back with exact terminal ownership",
        OptimisticControlsRollbackWithExactOwnership),
    ("Optimistic failure preserves newer playback observations", OptimisticFailurePreservesObservations),
    ("Repeat is binary and blocks only disallowed activation",
        RepeatIsBinaryAndPreciselyAvailable),
    ("Spotify runtime diagnostics are quiet by default and retain typed failures",
        PlaybackDiagnosticsAreFailureOnly),
    ("Local playback summary observations honor the operation revision fence",
        LocalPlaybackSummaryRevisionFence),
    ("Failed controls roll back optimistic state", FailedControlRollback),
    ("Permission denial remains an actionable UI state", PermissionDenied),
    ("Manifest declares only the generic full-trust application route", ManifestContract),
    ("Pure Spotify presentation repeats semantically", PresentationBoundaryIsPure),
    ("Spotify action and route policy is closed and value based", RouteActionPolicyIsClosed),
    ("Spotify playback reconciliation is independently deterministic", PlaybackPolicyIsDeterministic),
    ("Spotify internals have real stable-responsibility boundaries", ResponsibilitySplitContract),
    ("Time labels are stable", TimeFormatting),
};

var testPrefixIndex = Array.IndexOf(args, "--test-prefix");
if (testPrefixIndex >= 0)
{
    if (testPrefixIndex + 1 >= args.Length)
        throw new ArgumentException("Missing --test-prefix value.");
    var prefix = args[testPrefixIndex + 1];
    tests = tests
        .Where(test => test.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        .ToArray();
    if (tests.Length == 0)
        throw new InvalidOperationException($"No tests match prefix '{prefix}'.");
}

var failures = new List<string>();
foreach (var (name, run) in tests)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception exception)
    {
        failures.Add($"FAIL {name}: {exception.Message}");
        Console.WriteLine(failures[^1]);
        if (exception is ProtocolValidationException protocol)
            foreach (var error in protocol.Errors)
                Console.WriteLine($"  {error.Path}: {error.Code}: {error.Message}");
    }
}

Console.WriteLine($"Spotify widget tests: {tests.Length - failures.Count}/{tests.Length} passed.");
if (failures.Count != 0) Environment.ExitCode = 1;

static async Task OpeningNeverConnects()
{
    var harness = new SpotifyHarness { Configured = true, Connected = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Disconnected);
    Assert.Equal(0, harness.ConnectCalls);
    Assert.Equal("spotify.connect", widget.Render().InitialFocusId);
    await StopAsync(widget);
}

static async Task DisconnectedLayoutContract()
{
    var harness = new SpotifyHarness { Configured = true, Connected = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Disconnected);
    var snapshot = widget.Render().CreateSnapshot("spotify.layout", 1);

    var detail = Find(snapshot.Root, "spotify.state-detail");
    Assert.Equal(ViewNodeKind.Scroll, Find(snapshot.Root, "spotify.state-scroll").Kind);
    Assert.Equal(
        "Spotify opens a browser and uses PKCE. Your credentials stay in the trusted host.",
        detail.Text);
    Assert.Equal("Connect", Find(snapshot.Root, "spotify.connect").Text);
    Assert.Equal("spotify.sign-in", Find(snapshot.Root, "spotify.connect").PackageIcon?.AssetId);
    Assert.Equal("Setup", Find(snapshot.Root, "spotify.setup.open").Text);
    Assert.Equal("spotify.connect", snapshot.InitialFocusId);
    Assert.Equal(620d, snapshot.Surface?.MinimumWidth);
    Assert.Equal(400d, snapshot.Surface?.MinimumHeight);
    var brand = Find(snapshot.Root, "spotify.brand.full-logo");
    Assert.Equal(ViewNodeKind.Icon, brand.Kind);
    Assert.Equal(WidgetGlyph.Music, brand.Glyph);
    Assert.Equal("spotify.brand.full-green", brand.PackageIcon?.AssetId);
    Assert.Equal(WidgetPackageIconColorMode.OriginalColor,
        brand.PackageIcon?.ColorMode);
    Assert.Equal("Spotify", brand.AccessibilityLabel);
    Assert.True(!brand.IsFocusable,
        "The decorative Spotify header wordmark must remain nonfocusable.");
    Assert.True(!ContainsId(snapshot.Root, "spotify.eyebrow"),
        "The retired separate Spotify brand-text node is still published.");
    Assert.True(!ContainsText(snapshot.Root, "SPOTIFY"),
        "The full wordmark must not duplicate a separate SPOTIFY text label.");

    var source = File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "styles", "default.wrss"));
    var parsed = WrssParser.Parse(source, "styles/default.wrss");
    Assert.True(parsed.IsValid, string.Join(Environment.NewLine, parsed.Diagnostics));
    Assert.Equal(0, WinUiStyleDiagnostics.Analyze(parsed.Document).Count);
    Assert.True(source.Contains(".spotify-primary { background: var(--accent);", StringComparison.Ordinal),
        "Primary actions must derive their fill from the active theme accent.");
    Assert.True(source.Contains("outline-color: var(--focus)", StringComparison.Ordinal),
        "Focused primary actions must derive their outline from the active theme focus token.");
    var compiled = WrssThemeCompiler.Compile([parsed.Document]);
    Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
    var theme = compiled.Theme!;
    foreach (var part in new[] { "rail-envelope-bass", "rail-envelope-lead", "rail-curve-bass", "rail-curve-lead" })
    {
        var curve = part.StartsWith("rail-curve-", StringComparison.Ordinal);
        var style = theme.Resolve(new WrssElement(curve ? "line-graph" : "grid",
            StyleClasses: new HashSet<string>([part, curve ? "rail-curve" : "rail-envelope"])));
        if (curve) Assert.Equal("periodic", style.Get("graph-curve")?.Text);
        var motion = style.Get("animation")?.Text?.Split(' ')[0];
        Assert.True(motion != null && theme.Motions.ContainsKey(motion) && style.Get("animation-input") == null,
            $"The Spotify {part} animation must run without an audio subscription.");
    }
    var fullLogo = theme.Resolve(new WrssElement(
        "icon", StyleClasses: new HashSet<string>(["spotify-full-logo"])))!;
    Assert.Equal("117px", fullLogo.Get("width")?.Text);
    Assert.Equal("32px", fullLogo.Get("height")?.Text);
    var detailStyle = theme.Resolve(new WrssElement(
        "text", StyleClasses: new HashSet<string>(["spotify-state-detail"])))!;
    Assert.Equal("100%", detailStyle.Get("width")?.Text);
    Assert.Equal("0px", detailStyle.Get("min-width")?.Text);
    Assert.Equal("560px", detailStyle.Get("max-width")?.Text);
    Assert.Equal<string?>(null, detailStyle.Get("max-lines")?.Text);
    Assert.Equal("1.35", detailStyle.Get("line-height")?.Text);
    Assert.Equal("center", detailStyle.Get("text-align")?.Text);

    var actionRow = theme.Resolve(new WrssElement(
        "row", StyleClasses: new HashSet<string>(["spotify-connect-actions"])))!;
    Assert.Equal("100%", actionRow.Get("width")?.Text);
    Assert.Equal("8px", actionRow.Get("gap")?.Text);
    Assert.Equal("center", actionRow.Get("justify")?.Text);
    var button = theme.Resolve(new WrssElement(
        "button", StyleClasses: new HashSet<string>(
            ["spotify-primary", "spotify-responsive-action"])))!;
    Assert.Equal("center", button.Get("text-align")?.Text);
    Assert.Equal("44px", button.Get("min-height")?.Text);
    Assert.Equal("1.25", button.Get("line-height")?.Text);
    Assert.Equal("2", button.Get("max-lines")?.Text);
    Assert.Equal("1", button.Get("flex-grow")?.Text);
    await StopAsync(widget);
}

static async Task VolumeControls()
{
    var harness = SpotifyHarness.Ready();
    harness.AccountPartition = Guid.NewGuid().ToString("N");
    harness.Playback = harness.Playback with { DeviceId = "device-one", VolumePercent = 55 };
    var widget = await StartAsync(harness);
    try
    {
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        var view = widget.RenderSnapshot("spotify.volume-test", 1);
        WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture("Spotify-Volume", view);
        var slider = Find(view.Root, "spotify.volume");
        Assert.Equal(55D, slider.Value!.Value);
        Assert.Equal("Playback volume", slider.AccessibilityLabel);
        Assert.Equal("spotify.volume.row", Find(view.Root, "spotify.transport").Children.Last().Id);
        var row = Find(view.Root, "spotify.volume.row");
        var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(Path.Combine(AppContext.BaseDirectory, "styles"), "default.wrss");
        var rowStyle = theme.Resolve(new WrssElement("row", StyleClasses: row.StyleClasses.ToHashSet()));
        var sliderStyle = theme.Resolve(new WrssElement("slider", StyleClasses: slider.StyleClasses.ToHashSet()));
        Assert.Equal("100%", rowStyle?.Get("width")?.Text);
        Assert.Equal("1", sliderStyle?.Get("flex-grow")?.Text);
        foreach (var percent in new[] { 40, 35, 30 })
            await widget.OnActionAsync(new(slider.ValueChangedActionId!, slider.Id, RequestedValue: percent));
        await WaitUntil(() => harness.Commands.Count > 0);
        var volume = harness.Commands.Single();
        Assert.Equal(SpotifyPlaybackOperation.SetVolume, volume.Operation);
        Assert.Equal(30, volume.VolumePercent);
        Assert.Equal("device-one", volume.DeviceId);
        Assert.Equal(harness.AccountPartition, volume.ExpectedAccount);
        harness.Playback = harness.Playback with { DeviceId = "device-two", VolumePercent = 65 };
        await widget.OnActionAsync(new("spotify.refresh", "spotify.refresh"));
        await widget.OnActionAsync(new(slider.ValueChangedActionId!, slider.Id, RequestedValue: 80));
        await Task.Delay(200);
        Assert.Equal(1, harness.Commands.Count);
        harness.Playback = harness.Playback with { VolumePercent = null };
        await widget.OnActionAsync(new("spotify.refresh", "spotify.refresh"));
        Assert.True(!ContainsId(widget.RenderSnapshot("spotify.volume-test", 2).Root, "spotify.volume"),
            "Unsupported device still has a volume slider");
    }
    finally { await StopAsync(widget); }
}

static async Task TrayToggleAfterAcknowledgement()
{
    var harness = new SpotifyHarness { AccountPartition = Guid.NewGuid().ToString("N") };
    var clock = new ManualTimeProvider(DateTimeOffset.FromUnixTimeSeconds(100));
    void Observe(bool playing) => harness.Playback = harness.Playback with
    {
        DeviceId = "stereo", IsPlaying = playing,
        DisallowedActions = harness.Playback.DisallowedActions with { Pausing = !playing, Resuming = playing }
    };
    Observe(true);
    var widget = await StartAsync(harness, clock);
    try
    {
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        var calls = harness.PlaybackCalls;
        long sequence = 0;
        foreach (var playing in new[] { true, false, true })
        {
            // The dock binds each press to the newly published snapshot. The
            // command response itself has no new restrictions or player state.
            var frame = widget.RenderSnapshot("spotify.tray", ++sequence);
            var toggle = frame.QuickActions.SingleOrDefault(a => a.TrayOffer?.Id == "play-pause");
            Assert.True(toggle != null, $"Lost the dock toggle after {sequence - 1} writes");
            Assert.True(frame.QuickActions.Any(a => a.TrayOffer?.Id == "previous") &&
                frame.QuickActions.Any(a => a.TrayOffer?.Id == "next"), "Track controls disappeared");
            Assert.True((await WidgetTestHost.InvokeTrayActionAsync(widget, frame, toggle!)).Handled,
                "A deliberate press on the current device failed");
            Assert.Equal(playing ? SpotifyPlaybackOperation.Pause : SpotifyPlaybackOperation.Play, harness.Commands.Last().Operation);
            Assert.Equal(++calls, harness.PlaybackCalls);
            Observe(!playing);
            if (!playing) clock.Advance(TimeSpan.FromSeconds(30));
        }

        var latest = widget.RenderSnapshot("spotify.tray", ++sequence);
        var action = latest.QuickActions.Single(a => a.TrayOffer?.Id == "play-pause");
        harness.Playback = harness.Playback with { DisallowedActions = harness.Playback.DisallowedActions with { Resuming = true } };
        Assert.True(!(await WidgetTestHost.InvokeTrayActionAsync(widget, latest, action)).Handled, "Ignored a real resume restriction");
        Assert.Equal(3, harness.Commands.Count);
        Assert.True(widget.RenderSnapshot("spotify.tray", ++sequence).QuickActions.All(a => a.TrayOffer?.Id != "play-pause"),
            "A confirmed restriction must withdraw the toggle");
    }
    finally { await StopAsync(widget); }
}

static async Task TrayConcurrency()
{
    var harness = new SpotifyHarness { AccountPartition = Guid.NewGuid().ToString("N") };
    harness.Playback = harness.Playback with { DeviceId = "stereo", IsPlaying = true };
    var widget = await StartAsync(harness);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    try
    {
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        var frame = widget.RenderSnapshot("spotify.tray", 1);
        var toggle = frame.QuickActions.Single(action => action.TrayOffer?.Id == "play-pause");
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        harness.ControlWait = release.Task;
        var first = WidgetTestHost.InvokeTrayActionAsync(widget, frame, toggle);
        await WaitUntil(() => harness.Commands.Count == 1);
        var second = WidgetTestHost.InvokeTrayActionAsync(widget, frame, toggle);
        release.SetResult();
        Assert.True((await first).Handled && !(await second).Handled, "Concurrent duplicate bypassed SDK admission");
        Assert.Equal(SpotifyPlaybackOperation.Pause, harness.Commands.Single().Operation);
        Assert.True((await WidgetTestHost.InvokeTrayActionAsync(widget, frame, toggle)).Handled,
            "The next deliberate press was blocked after completion");
        Assert.Equal(SpotifyPlaybackOperation.Play, harness.Commands.Last().Operation);
        harness.AccountPartition = Guid.NewGuid().ToString("N");
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        await widget.OnActionAsync(new("spotify.refresh", "spotify.refresh"));
        Assert.True(!(await WidgetTestHost.InvokeTrayActionAsync(widget, frame, toggle)).Handled, "Account switch reused a stale offer");
        Assert.Equal(2, harness.Commands.Count);
    }
    finally { release.TrySetResult(); await StopAsync(widget); }
}

static async Task TrayDevice()
{
    var harness = new SpotifyHarness { AccountPartition = Guid.NewGuid().ToString("N") };
    harness.Playback = harness.Playback with { DeviceId = "device-one" };
    var widget = await StartAsync(harness);
    try
    {
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        var frame = widget.RenderSnapshot("spotify.tray", 1);
        var next = frame.QuickActions.Single(action => action.TrayOffer?.Id == "next");
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
        var toggle = frame.QuickActions.Single(action => action.TrayOffer?.Id == "play-pause");
        harness.Playback = harness.Playback with { IsPlaying = !harness.Playback.IsPlaying };
        var beforeToggle = harness.PlaybackCalls;
        var expected = harness.Playback.IsPlaying ? SpotifyPlaybackOperation.Pause : SpotifyPlaybackOperation.Play;
        Assert.True((await WidgetTestHost.InvokeTrayActionAsync(widget, frame, toggle)).Handled, "External playback change invalidated the toggle.");
        Assert.Equal(expected, harness.Commands.Single().Operation);
        Assert.Equal(beforeToggle + 1, harness.PlaybackCalls);
        Assert.Equal(expected == SpotifyPlaybackOperation.Play, widget.Playback!.IsPlaying);
        harness.Playback = harness.Playback with { DeviceId = "device-two" };
        Assert.True(!(await WidgetTestHost.InvokeTrayActionAsync(widget, frame, next)).Handled, "A changed Spotify device accepted a tray action.");
        Assert.Equal(1, harness.Commands.Count);
        var refreshed = widget.RenderSnapshot("spotify.tray", 2);
        var current = refreshed.QuickActions.Single(action => action.TrayOffer?.Id == "next");
        Assert.True((await WidgetTestHost.InvokeTrayActionAsync(widget, refreshed, current)).Handled, "The refreshed device rejected its tray action.");
        Assert.Equal("device-two", harness.Commands.Last().DeviceId);
        Assert.Equal(harness.AccountPartition, harness.Commands.Last().ExpectedAccount);
        var currentToggle = refreshed.QuickActions.Single(action => action.TrayOffer?.Id == "play-pause");
        harness.Playback = harness.Playback with { IsAvailable = false, DeviceId = null };
        var reads = harness.PlaybackCalls;
        Assert.True(!(await WidgetTestHost.InvokeTrayActionAsync(widget, refreshed, currentToggle)).Handled,
            "A missing active device accepted a write");
        Assert.Equal(reads + 1, harness.PlaybackCalls);
        Assert.Equal(2, harness.Commands.Count);
        Assert.True(widget.RenderSnapshot("spotify.tray", 3).QuickActions.All(action => action.TrayOffer is null),
            "A missing device kept its tray shortcut");
    }
    finally { await StopAsync(widget); }
}

static async Task PrimaryActionContrast()
{
    var harness = new SpotifyHarness { Configured = true, Connected = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Disconnected);
    var disconnected = widget.RenderSnapshot("spotify.contrast", 1);
    Assert.True(Find(disconnected.Root, "spotify.connect").StyleClasses.Contains("spotify-primary"),
        "Connect lost the shared primary-action style.");

    await StopAsync(widget);

    harness = new SpotifyHarness { Configured = false, Connected = false };
    widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Unconfigured);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", "spotify.setup.open"));
    var setup = widget.RenderSnapshot("spotify.contrast", 2);
    Assert.True(Find(setup.Root, "spotify.setup.done").StyleClasses.Contains("spotify-primary"),
        "Check configuration lost the shared primary-action style.");

    var source = File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "styles", "default.wrss"));
    var parsed = WrssParser.Parse(source, "styles/default.wrss");
    Assert.True(parsed.IsValid, string.Join(Environment.NewLine, parsed.Diagnostics));
    var compiled = WrssThemeCompiler.Compile([parsed.Document]);
    Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
    var classes = new HashSet<string>(["spotify-primary"]);
    var normal = compiled.Theme!.Resolve(new WrssElement("button", null, classes, null))!;
    var focused = compiled.Theme.Resolve(new WrssElement(
        "button", null, classes,
        new HashSet<WrssPseudoState> { WrssPseudoState.Focused }))!;
    Assert.Equal("#8f80ff", normal.Get("background")?.Text);
    Assert.Equal("#090908", normal.Get("color")?.Text);
    Assert.Equal("#ff7898", focused.Get("outline-color")?.Text);
    Assert.Equal("2px", focused.Get("outline-offset")?.Text);
    await StopAsync(widget);
}

static async Task UnconfiguredSetup()
{
    var harness = new SpotifyHarness { Configured = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Unconfigured);
    var snapshot = widget.Render().CreateSnapshot("spotify.test", 1);
    Assert.NotNull(Find(snapshot.Root, "spotify.setup.open"));
    Assert.Equal(0, harness.ConnectCalls);
    await StopAsync(widget);
}

static async Task PinnedWaveformPreference()
{
    var store = new WidgetTestPrivateState();
    foreach (var enabled in new[] { true, false })
    {
        var widget = WidgetTestHost.Attach(new SpotifyWidget(SpotifyHarness.Ready()),
            new WidgetTestHostServicesBuilder().WithPrivateState(store).Build());
        try
        {
            await WidgetTestHost.InitializeAsync(widget);
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
            await widget.OnActionAsync(new("spotify.setup.open", "spotify.setup.open"));
            CheckState(enabled);
            WidgetTestHost.AdmitAction(widget, new("spotify.setup.waveform", "spotify.setup.waveform"));
            await WidgetTestHost.WaitForActionsAsync(widget);
            CheckState(!enabled);

            void CheckState(bool on)
            {
                var view = widget.RenderSnapshot("spotify.preference", 1);
                Assert.Equal(on, Find(view.Root, "spotify.setup.waveform").IsSelected == true);
                Assert.True(ContainsId(view.Root, "spotify.seek.wave"), "Main player lost its waveform");
                Assert.Equal(2, view.PinnedLayouts.Count);
                foreach (var pin in view.PinnedLayouts)
                {
                    var prefix = pin.Id == SpotifyPresentation.UpNextPinnedLayoutId ? "spotify.player.pinned-up-next" : "spotify.player.pinned-compact";
                    Assert.Equal(on, ContainsId(pin.Root!, prefix + ".seek.wave"));
                    Assert.Equal("spotify.seek", Find(pin.Root!, prefix + ".seek.slider").ValueChangedActionId);
                }
                Assert.Equal(0, ViewSnapshotValidator.Validate(view).Count);
            }
        }
        finally { await WidgetTestHost.DestroyAsync(widget); }
    }
}

static async Task NestedSetupBack()
{
    var harness = new SpotifyHarness { Configured = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Unconfigured);
    await widget.OnActionAsync(new WidgetActionEvent("spotify.setup.open", "spotify.setup.open"));
    var setup = widget.RenderSnapshot("spotify.test", 3);
    Assert.Equal("spotify.setup", setup.ActiveInputScopeId);
    Assert.True(Find(setup.Root, "spotify.setup-step-2").Text!.Contains(
        SpotifyApplicationContract.ExactRedirectUri, StringComparison.Ordinal),
        "Exact redirect URI was not rendered.");
    var input = Find(setup.Root, "spotify.setup.client-id");
    Assert.Equal("Enter public Spotify Client ID", input.TextEntryPlaceholder);
    Assert.Equal(ProtocolConstants.MaximumTextEntryLength,
        input.TextEntryMaximumLength);
    var captured = await widget.OnControllerInputAsync(new ControllerInputEvent(
        ControllerButton.B, ControllerEventPhase.Pressed, ControllerInputContext.OpenWidget,
        "spotify.setup.done", ActiveInputScopeId: setup.ActiveInputScopeId,
        SnapshotSequence: setup.Sequence));
    Assert.True(captured, "Nested setup did not capture B.");
    await WaitUntil(() => widget.Render().InitialFocusId == "spotify.setup.open");
    Assert.Equal("spotify.setup.open", widget.Render().InitialFocusId);
    var root = widget.RenderSnapshot("spotify.test", 4);
    Assert.True(!await widget.OnControllerInputAsync(new ControllerInputEvent(
        ControllerButton.B, ControllerEventPhase.Pressed, ControllerInputContext.OpenWidget,
        "spotify.setup.open", ActiveInputScopeId: root.ActiveInputScopeId,
        SnapshotSequence: root.Sequence)), "Root captured host-owned B.");
    await StopAsync(widget);
}

static async Task SetupCheckRefreshesConfiguration()
{
    var harness = new SpotifyHarness { Configured = false, Connected = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Unconfigured);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", "spotify.setup.open"));
    var setup = widget.RenderSnapshot("spotify.test", 5);
    Assert.Equal("spotify.setup.dashboard", setup.InitialFocusId);
    var readsBeforeCheck = harness.ConfigurationCalls;

    // Simulates `config set` completing while the setup page remains open.
    harness.Configured = true;
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.done", "spotify.setup.done"));
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Disconnected);
    Assert.True(harness.ConfigurationCalls > readsBeforeCheck,
        "Check configuration did not perform a fresh configuration read.");
    Assert.Equal(0, harness.ConnectCalls);
    Assert.Equal("spotify.connect", widget.Render().InitialFocusId);
    await StopAsync(widget);
}

static async Task ConfiguredReadySetupAction()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var ready = widget.RenderSnapshot("spotify.setup.ready", 1);
    Assert.Equal("spotify.pages", Find(ready.Root, "spotify.connected.panes").Children[1].Transition!.GroupId);
    Assert.True(Find(ready.Root, "spotify.connected.panes").Children[0].Transition is null,
        "Persistent player must not move with section content.");
    AssertShortcut(ready.Root, ControllerButton.Y, "spotify.setup.open");
    Assert.Equal("Settings",
        Find(ready.Root, "spotify.navigation.settings.hint.label").Text);

    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", ready.Root.Id));
    var setup = widget.RenderSnapshot("spotify.setup.ready", 2);
    Assert.Equal("Setup", Find(setup.Root, "spotify.page.setup").Transition!.Key);
    Assert.Equal("spotify.setup", setup.ActiveInputScopeId);
    var input = Find(setup.Root, "spotify.setup.client-id");
    Assert.Equal("spotify.setup.client-id", input.ActionId);
    Assert.Equal(SpotifyApplicationContract.MaximumClientIdInputCharacters,
        input.TextEntryMaximumLength);
    Assert.Equal(ProtocolConstants.MaximumTextEntryLength, input.TextEntryMaximumLength);
    Assert.Equal(0, harness.ConfigureClientCalls);
    Assert.Equal(0, harness.ConnectCalls);
    await StopAsync(widget);
}

static async Task SetupConfigureWritesAndRefreshes()
{
    const string replacementClientId = "ReplacementClient123456";
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", "spotify.setup.open.wide"));
    var readsBeforeWrite = harness.ConfigurationCalls;

    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.client-id", "spotify.setup.client-id")
        { CommittedText = replacementClientId });

    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Disconnected);
    Assert.Equal(1, harness.ConfigureClientCalls);
    Assert.Equal(replacementClientId, harness.LastConfiguredClientId);
    Assert.True(harness.ConfigurationCalls > readsBeforeWrite,
        "Successful setup did not perform a fresh configuration read.");
    Assert.Equal(0, harness.ConnectCalls);
    Assert.True(!ContainsId(widget.RenderSnapshot("spotify.setup.write", 1).Root,
        "spotify.setup.client-id"), "Successful setup did not close its nested scope.");
    await StopAsync(widget);
}

static async Task SetupConfigureFailure()
{
    var harness = SpotifyHarness.Ready();
    harness.ConfigureClientHandler = (_, _) =>
        ValueTask.FromException<SpotifyConfigurationSummary>(
            new SpotifyApplicationException(
                "configuration_write_failed", "Spotify configuration could not be saved."));
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", "spotify.setup.open.wide"));
    var readsBeforeWrite = harness.ConfigurationCalls;

    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.client-id", "spotify.setup.client-id")
        { CommittedText = "ReplacementClient123456" });

    Assert.Equal(1, harness.ConfigureClientCalls);
    Assert.Equal(readsBeforeWrite, harness.ConfigurationCalls);
    Assert.Equal("Spotify configuration could not be saved.", widget.Status);
    Assert.NotNull(Find(widget.RenderSnapshot("spotify.setup.failure", 1).Root,
        "spotify.setup.client-id"));
    await StopAsync(widget);
}

static async Task SetupConfigureCancellation()
{
    var admitted = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var cancellationObserved = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var harness = SpotifyHarness.Ready();
    harness.ConfigureClientHandler = async (_, cancellationToken) =>
    {
        admitted.TrySetResult();
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)
                .ConfigureAwait(false);
            throw new InvalidOperationException("Canceled setup write unexpectedly completed.");
        }
        finally
        {
            if (cancellationToken.IsCancellationRequested)
                cancellationObserved.TrySetResult();
        }
    };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", "spotify.setup.open.wide"));
    var readsBeforeWrite = harness.ConfigurationCalls;
    using var cancellation = new CancellationTokenSource();
    var write = widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.client-id", "spotify.setup.client-id")
        { CommittedText = "ReplacementClient123456" }, cancellation.Token).AsTask();
    await admitted.Task.WaitAsync(TimeSpan.FromSeconds(3));
    cancellation.Cancel();
    await write.WaitAsync(TimeSpan.FromSeconds(3));
    await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(3));

    Assert.Equal(1, harness.ConfigureClientCalls);
    Assert.Equal(readsBeforeWrite, harness.ConfigurationCalls);
    Assert.Equal("Spotify setup canceled", widget.Status);
    Assert.NotNull(Find(widget.RenderSnapshot("spotify.setup.cancel", 1).Root,
        "spotify.setup.client-id"));
    await StopAsync(widget);
}

static async Task SetupUsesVerticalScroll()
{
    var harness = new SpotifyHarness { Configured = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Unconfigured);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", "spotify.setup.open"));

    var setup = widget.RenderSnapshot("spotify.test", 6);
    var scroll = FindPrefix(setup.Root, "spotify.setup-scroll.");
    Assert.Equal(ViewNodeKind.Scroll, scroll.Kind);
    Assert.Equal(ScrollAxis.Vertical, scroll.ScrollAxis);
    Assert.Equal("spotify.setup", setup.ActiveInputScopeId);
    AssertShortcut(setup.Root, ControllerButton.B, "spotify.navigation.back");
    Assert.NotNull(Find(scroll, "spotify.setup-step-1"));
    Assert.NotNull(Find(scroll, "spotify.setup-step-2"));
    Assert.NotNull(Find(scroll, "spotify.setup-step-3"));
    var card = Find(scroll, "spotify.setup-card");
    Assert.Equal("spotify.setup.dashboard", card.Children[2].Id);
    var intent = card.Children[2].Intent;
    Assert.NotNull(intent);
    Assert.Equal(WidgetIntentRouting.Windows, intent!.Routing);
    Assert.Equal(WidgetIntentContracts.Web.Id, intent.ContractId);
    Assert.Equal(SpotifyApplicationContract.DeveloperDashboardUri, intent.Payload.GetProperty("url").GetString());
    var manifest = ManifestJson.Deserialize(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "manifest.json")));
    var contract = CompiledWidgetIntentContract.Create(manifest.Intents!.Requests.Single(item => item.Id == intent.ContractId));
    Assert.Equal(contract.SchemaDigest, intent.SchemaDigest);
    Assert.True(contract.Accepts(intent.Payload), "Dashboard intent must be admitted by the package's declared web contract.");
    Assert.Equal("spotify.setup.copy-redirect", card.Children[4].Id);
    Assert.Equal("spotify.setup.client-id", card.Children[6].Id);
    Assert.Equal("spotify.setup.done", card.Children[7].Id);
    Assert.Equal("spotify.setup.dashboard", setup.InitialFocusId);
    Assert.True(setup.Surface?.MinimumHeight <= 404,
        "Setup requires a surface taller than the compact widget viewport.");
    await StopAsync(widget);
}

static Task SetupCodeAndTextAreBounded()
{
    var source = File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "styles", "default.wrss"));
    var parsed = WrssParser.Parse(source, "styles/default.wrss");
    Assert.True(parsed.IsValid, string.Join(Environment.NewLine, parsed.Diagnostics));
    var compiled = WrssThemeCompiler.Compile([parsed.Document]);
    Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));

    var step = compiled.Theme!.Resolve(new WrssElement(
        "text", StyleClasses: new HashSet<string>(["spotify-setup-step"])))!;
    var input = compiled.Theme.Resolve(new WrssElement(
        "text-entry", StyleClasses: new HashSet<string>(["spotify-setup-input"])))!;
    Assert.Equal<string?>(null, step.Get("max-lines")?.Text);
    Assert.Equal("1.3", step.Get("line-height")?.Text);
    Assert.Equal("100%", input.Get("width")?.Text);
    Assert.Equal("44px", input.Get("min-height")?.Text);
    return Task.CompletedTask;
}

static async Task SetupReopenResetsScrollIdentity()
{
    var harness = new SpotifyHarness { Configured = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Unconfigured);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", "spotify.setup.open"));
    var first = FindPrefix(widget.RenderSnapshot("spotify.test", 7).Root,
        "spotify.setup-scroll.").Id;
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.close", "spotify.setup.done"));
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.setup.open", "spotify.setup.open"));
    var second = FindPrefix(widget.RenderSnapshot("spotify.test", 8).Root,
        "spotify.setup-scroll.").Id;
    Assert.True(!string.Equals(first, second, StringComparison.Ordinal),
        "Setup reused the prior scroll identity and could restore a clipped offset.");
    await StopAsync(widget);
}

static async Task ConnectAcknowledgesWhilePending()
{
    var completion = NewAuthorizationCompletion();
    var harness = new SpotifyHarness
    {
        Configured = true,
        Connected = false,
        ConnectCompletion = completion,
    };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Disconnected);

    var acknowledgement = widget.OnActionAsync(new WidgetActionEvent(
        "spotify.connect", "spotify.connect")).AsTask();
    await acknowledgement.WaitAsync(TimeSpan.FromMilliseconds(500));
    await WaitUntil(() => harness.ConnectCalls == 1);
    Assert.True(!completion.Task.IsCompleted,
        "Fake OAuth unexpectedly completed before the action acknowledgement.");
    Assert.Equal(SpotifyWidgetViewState.Authorizing, widget.ViewState);

    completion.SetResult(ConnectedAuthorization());
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await StopAsync(widget);
}

static async Task ConnectSurvivesBackground()
{
    var completion = NewAuthorizationCompletion();
    var harness = new SpotifyHarness
    {
        Configured = true,
        Connected = false,
        ConnectCompletion = completion,
    };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Disconnected);
    await widget.OnActionAsync(new WidgetActionEvent("spotify.connect", "spotify.connect"));
    await WaitUntil(() => harness.ConnectCalls == 1);

    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    Assert.True(harness.ConnectCancellationToken is { IsCancellationRequested: false },
        "Visible to Background canceled the in-flight OAuth request.");
    completion.SetResult(ConnectedAuthorization());
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    Assert.True(widget.Status.Contains("reopen", StringComparison.OrdinalIgnoreCase),
        "Background OAuth completion did not retain a reopen-ready state.");
    Assert.Equal(0, harness.PlaybackCalls);

    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    await WaitUntil(() => harness.PlaybackCalls > 0 &&
        widget.ViewState == SpotifyWidgetViewState.Ready);
    Assert.NotNull(Find(widget.RenderSnapshot("spotify.oauth", 8).Root,
        "spotify.play-toggle"));
    await StopAsync(widget);
}

static TaskCompletionSource<SpotifyAuthorizationSummary> NewAuthorizationCompletion() =>
    new(TaskCreationOptions.RunContinuationsAsynchronously);

static SpotifyAuthorizationSummary ConnectedAuthorization() => new(
    SpotifyAuthorizationState.Connected,
    [SpotifyAuthorizationScope.PlaybackStateRead,
     SpotifyAuthorizationScope.PlaybackStateControl],
    [SpotifyAuthorizationScope.PlaybackStateRead,
     SpotifyAuthorizationScope.PlaybackStateControl],
    "Connected");

static async Task ExplicitConnect()
{
    var harness = new SpotifyHarness { Configured = true, Connected = false };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Disconnected);
    await widget.OnActionAsync(new WidgetActionEvent("spotify.connect", "spotify.connect"));
    Assert.Equal(1, harness.ConnectCalls);
    Assert.SequenceEqual(new[]
    {
        SpotifyAuthorizationScope.PlaybackStateRead,
        SpotifyAuthorizationScope.PlaybackStateControl,
        SpotifyAuthorizationScope.LocalPlayback,
        SpotifyAuthorizationScope.PlaylistsRead,
        SpotifyAuthorizationScope.LibraryRead,
        SpotifyAuthorizationScope.LibraryModify,
    }, harness.LastScopes!);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    Assert.Equal(SpotifyWidgetViewState.Ready, widget.ViewState);
    await StopAsync(widget);
}

static async Task ReadyControllerUi()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var snapshot = widget.Render().CreateSnapshot("spotify.ready", 8);
    Assert.Equal("spotify.playlists.scroll", snapshot.InitialFocusId);
    Assert.Equal("spotify.window", snapshot.ActiveInputScopeId);
    Assert.True(!ContainsId(snapshot.Root, "spotify.attribution"), "Redundant player footer");
    Assert.Equal(WidgetGlyph.Previous, Find(snapshot.Root, "spotify.previous").Glyph);
    Assert.Equal(WidgetGlyph.Next, Find(snapshot.Root, "spotify.next").Glyph);
    var scrubber = Find(snapshot.Root, "spotify.seek.slider");
    Assert.Equal(ViewNodeKind.Slider, scrubber.Kind);
    Assert.Equal("spotify.seek", scrubber.ValueChangedActionId);
    Assert.Equal(SliderInteractionMode.ActivateToAdjust, scrubber.SliderInteractionMode);
    Assert.Equal("spotify.shuffle", Find(snapshot.Root, "spotify.previous").Focus!.Left);
    Assert.Equal("spotify.seek.slider", Find(snapshot.Root, "spotify.previous").Focus!.Up);
    Assert.Equal("spotify.play-toggle", Find(snapshot.Root, "spotify.previous").Focus!.Right);
    Assert.Equal("spotify.previous", Find(snapshot.Root, "spotify.play-toggle").Focus!.Left);
    Assert.Equal("spotify.seek.slider", Find(snapshot.Root, "spotify.play-toggle").Focus!.Up);
    Assert.Equal("spotify.next", Find(snapshot.Root, "spotify.play-toggle").Focus!.Right);
    Assert.Equal("spotify.play-toggle", Find(snapshot.Root, "spotify.next").Focus!.Left);
    Assert.Equal("spotify.seek.slider", Find(snapshot.Root, "spotify.next").Focus!.Up);
    Assert.Equal("spotify.repeat", Find(snapshot.Root, "spotify.next").Focus!.Right);
    Assert.Equal("spotify.previous", Find(snapshot.Root, "spotify.shuffle").Focus!.Right);
    Assert.Equal("spotify.next", Find(snapshot.Root, "spotify.repeat").Focus!.Left);
    Assert.Equal("spotify.play-toggle", scrubber.Focus!.Down);
    AssertShortcut(snapshot.Root, ControllerButton.LeftBumper, "spotify.previous");
    AssertShortcut(snapshot.Root, ControllerButton.X, "spotify.play-toggle");
    AssertShortcut(snapshot.Root, ControllerButton.RightBumper, "spotify.next");
    Assert.Equal(3, snapshot.QuickActions.Count);
    Assert.True(snapshot.QuickActions.All(action => action.Capability is null),
        "Full-trust package actions unexpectedly depend on a sandbox capability.");
    await StopAsync(widget);
}

static async Task ResponsiveNavigation()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var snapshot = widget.RenderSnapshot("spotify.responsive", 1);
    Assert.True(snapshot.ProtocolVersion >= ProtocolConstants.FocusPersistenceVersion,
        "Responsive navigation did not negotiate focus-persistence support.");
    var compact = FindClass(snapshot.Root, "wrail-navigation-shell__compact");
    Assert.Equal(ResponsiveVisibility.Always, compact.VisibleWhen);
    Assert.Equal(6, compact.Children.Count);
    Assert.SequenceEqual(new[] { "spotify.devices", "spotify.search", "spotify.queue", "spotify.playlists" },
        compact.Children.Where(child => child.ActionId is not null).Select(child => child.PackageIcon?.AssetId!));
    Assert.SequenceEqual(new[]
    {
        "spotify.nav.devices", "spotify.nav.search", "spotify.nav.queue", "spotify.nav.playlists",
    }, compact.Children
        .Where(child => child.ActionId is not null)
        .Select(child => child.ActionId!));
    Assert.Equal<string?>(null, Find(compact, "spotify.section.previous.hint").ActionId);
    Assert.Equal<string?>(null, Find(compact, "spotify.section.next.hint").ActionId);
    Assert.NotNull(Find(snapshot.Root, "spotify.connected.panes"));
    Assert.NotNull(Find(snapshot.Root, "spotify.card"));
    Assert.Equal(1, CountId(snapshot.Root, "spotify.track-title"));
    Assert.Equal("Small Hours", Find(snapshot.Root, "spotify.track-title").Text);
    Assert.Equal("Northern Lines", Find(snapshot.Root, "spotify.track-subtitle").Text);
    Assert.Equal("Now playing · Night Drive", Find(snapshot.Root, "spotify.context").Text);
    Assert.True(!ContainsAction(snapshot.Root, "spotify.nav.player"),
        "The retired Player destination returned beside the persistent player.");
    await StopAsync(widget);
}

static async Task LazyPageLoading()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    Assert.Equal(0, harness.QueueCalls);
    Assert.Equal(1, harness.PlaylistCalls);

    await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.wide.queue"));
    Assert.Equal(1, harness.QueueCalls);
    var queueRows = await ReadQueueRows(widget);
    var queueRow = QueueFocus("wide", "spotify:track:next");
    Assert.NotNull(Find(queueRows[0], queueRow));
    Assert.Equal("Next track \u00b7 3:21", Find(queueRows[0],
        queueRow + ".state").Text);
    Assert.True(!ContainsId(queueRows[0],
        queueRow + ".metadata"),
        "Queue item rendered a redundant fourth text row.");
    await widget.OnActionAsync(new("spotify.nav.playlists", "spotify.nav.playlists"));
    await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
    Assert.Equal(1, harness.QueueCalls);

    await widget.OnActionAsync(new("spotify.nav.playlists", "spotify.nav.wide.playlists"));
    Assert.Equal(1, harness.PlaylistCalls);
    Assert.True((await ReadDiscoveredRows(widget, "spotify.playlists.scroll")).Any(row => row.Id == PlaylistFocus("wide", "playlist-one")),
        "The retained library source lost its first playlist.");
    await StopAsync(widget);
}

static async Task PinnedUpNextDelayedStartup()
{
    foreach (var selectBeforeActivation in new[] { false, true })
        await VerifyStartup(selectBeforeActivation);
}

static async Task VerifyStartup(bool selectBeforeActivation)
{
    var harness = SpotifyHarness.Ready();
    var playback = new TaskCompletionSource<SpotifyPlaybackSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
    harness.PlaybackHandler = token => new(playback.Task.WaitAsync(token));
    var widget = new SpotifyWidget(harness);
    await WidgetTestHost.InitializeAsync(widget);
    if (!selectBeforeActivation)
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    try
    {
        var host = WidgetTestHost.CreatePinnedLayoutHost(widget, "spotify.startup.pin");
        Assert.Equal(0, widget.Render().CreateSnapshot("spotify.startup.pin", 1).PinnedLayouts.Count);
        if (selectBeforeActivation)
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
        Assert.Equal(0, harness.QueueCalls);
        playback.SetResult(harness.Playback with { IsPlaying = false });
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        await host.ReplaceSnapshotAsync();
        Assert.Equal(2, host.CurrentSnapshot.PinnedLayouts.Count);
        Assert.True(await host.SelectAsync(SpotifyPresentation.UpNextPinnedLayoutId), "Paused track must support Up Next.");
        await WaitUntil(() => harness.QueueCalls == 1, "The paused pin never loaded its queue.");
        await host.ReplaceSnapshotAsync();
        AssertPinnedUpNextReady(host.CurrentSnapshot);
    }
    finally { await StopAsync(widget); }
}

static async Task TypedPinnedUpNextDemandSurvivesLifecycleAndTransport()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var host = WidgetTestHost.CreatePinnedLayoutHost(
        widget, "spotify.pinned.handle", initialSequence: 10);

    Assert.True(await host.SelectAsync(SpotifyPresentation.UpNextPinnedLayoutId),
        "The final typed handle did not accept the Up Next selection.");
    await WaitUntil(() => harness.QueueCalls == 1,
        "Selecting typed Up Next did not admit its existing queue demand.");
    await host.ReplaceSnapshotAsync();
    AssertPinnedUpNextReady(host.CurrentSnapshot);

    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    await host.ReplaceSnapshotAsync();
    AssertPinnedUpNextReady(host.CurrentSnapshot);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    await host.ReplaceSnapshotAsync();
    AssertPinnedUpNextReady(host.CurrentSnapshot);
    Assert.Equal(1, harness.QueueCalls);

    Assert.True(await host.RouteActionAsync(
            ControllerButton.RightBumper,
            "spotify.player.pinned-up-next.play-toggle"),
        "Pinned Right Bumper was not routed through the selected projection.");
    await WaitUntil(() =>
            harness.Commands.Count(command =>
                command.Operation == SpotifyPlaybackOperation.Next) == 1 &&
            harness.QueueCalls == 2,
        "Pinned Next did not perform exactly one demanded queue refresh.");
    await host.ReplaceSnapshotAsync();
    AssertPinnedUpNextReady(host.CurrentSnapshot);

    Assert.True(await host.RouteActionAsync(
            ControllerButton.LeftBumper,
            "spotify.player.pinned-up-next.play-toggle"),
        "Pinned Left Bumper was not routed through the selected projection.");
    await WaitUntil(() =>
            harness.Commands.Count(command =>
                command.Operation == SpotifyPlaybackOperation.Previous) == 1 &&
            harness.QueueCalls == 3,
        "Pinned Previous did not perform exactly one demanded queue refresh.");
    await host.ReplaceSnapshotAsync();
    AssertPinnedUpNextReady(host.CurrentSnapshot);

    await StopAsync(widget);
}

static async Task UpNextDockViewport()
{
    var widget = await StartAsync(SpotifyHarness.Ready());
    try
    {
        var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(
            Path.Combine(AppContext.BaseDirectory, "styles"), "default.wrss");
        const string layout = SpotifyPresentation.UpNextPinnedLayoutId;
        long sequence = 0;
        ViewSnapshot Publish() => widget.RenderSnapshot("spotify.pinned.viewport", ++sequence);
        async Task Select(bool selected, bool dock)
        {
            var snapshot = Publish();
            Assert.True(await widget.OnControllerInputAsync(new(ControllerButton.View, ControllerEventPhase.Pressed,
                ControllerInputContext.PinnedLayoutSelection, SnapshotSequence:snapshot.Sequence)
            {
                PinnedLayoutId = selected ? layout : null, IsPinnedLayoutSelected = selected, IsDockPanel = dock
            }), "Up Next selection failed");
        }
        foreach (var dock in new[] { false, true, false })
        {
            await Select(true, dock);
            await WaitUntil(() => PinnedQueueRows(Publish()).Length > 0);
            var snapshot = Publish();
            Assert.Equal(0, ViewSnapshotValidator.Validate(snapshot).Count);
            var pin = snapshot.PinnedLayouts.Single(p => p.Id == layout);
            Assert.True(pin.Dock?.Active == dock, "Unexpected Up Next presentation");
            var queue = Find(pin.Root!, "spotify.pinned-up-next.scroll");
            var style = theme.Resolve(new WrssElement("scroll", StyleClasses:queue.StyleClasses.ToHashSet()));
            Assert.Equal(dock ? "312px" : null, style?.Get("max-height")?.Text);
            await Select(false, false);
        }
    }
    finally { await StopAsync(widget); }
}

static SpotifyHarness QueuePreviewHarness(int count)
{
    var harness = SpotifyHarness.Ready();
    var song = harness.Queue.Items[0] with { ArtworkUrl = "" };
    harness.Playback = harness.Playback with { Item = harness.Playback.Item! with { ArtworkUrl = "" } };
    harness.Queue = harness.Queue with { Items = Enumerable.Range(1, count).Select(i =>
        song with { Uri = $"spotify:track:row{i}", Title = $"Track {i}" }).ToArray() };
    return harness;
}

static async Task ExportSpotifyQueueStates(string directory)
{
    var theme = WidgetRail.Tests.RendererFixtureExporter.CompileTheme(
        Path.Combine(AppContext.BaseDirectory, "styles"), "default.wrss");
    const string layout = SpotifyPresentation.UpNextPinnedLayoutId;
    foreach (var count in new[] { 50, 11, 10, 3, 1, 0 })
    {
        var harness = QueuePreviewHarness(count);
        var widget = await StartAsync(harness);
        try
        {
            long sequence = 0;
            ViewSnapshot Publish() => widget.RenderSnapshot("spotify.states", ++sequence);
            foreach (var dock in new[] { false, true })
            {
                Assert.True(await widget.OnControllerInputAsync(new(ControllerButton.View, ControllerEventPhase.Pressed,
                    ControllerInputContext.PinnedLayoutSelection, SnapshotSequence:Publish().Sequence)
                    { PinnedLayoutId=layout, IsPinnedLayoutSelected=true, IsDockPanel=dock }), "Up Next selection failed");
                await WaitUntil(() =>
                {
                    var view = Publish();
                    return count > 0 ? PinnedQueueRows(view).Length == Math.Min(count, 10)
                        : PinnedNodes(view.PinnedLayouts.Single(p => p.Id == layout).Root!).Any(n => n.Id == "spotify.pinned-up-next.empty");
                });
                WidgetRail.Tests.RendererFixtureExporter.WritePlayer(Path.Combine(directory, count.ToString()),
                    dock ? "spotify-dock" : "spotify-queue", Publish(), layout, theme);
                await widget.OnControllerInputAsync(new(ControllerButton.View, ControllerEventPhase.Pressed,
                    ControllerInputContext.PinnedLayoutSelection, SnapshotSequence:Publish().Sequence)
                    { IsPinnedLayoutSelected=false });
            }
        }
        finally { await StopAsync(widget); }
    }
}

static async Task PinnedUpNextLimit()
{
    foreach (var count in new[] { 0, 1, 3, 10, 11, 50 })
    {
        var harness = QueuePreviewHarness(count);
        var widget = await StartAsync(harness);
        try
        {
            var host = WidgetTestHost.CreatePinnedLayoutHost(widget, "spotify.pinned.limit");
            Assert.True(await host.SelectAsync(SpotifyPresentation.UpNextPinnedLayoutId), "Select Up next");
            await WaitUntil(() => PinnedQueueRows(widget.Render().CreateSnapshot("inspect", 1)).Length == Math.Min(count, 10));
            await host.ReplaceSnapshotAsync();
            var rows = PinnedQueueRows(host.CurrentSnapshot);
            Assert.Equal(Math.Min(count, 10), rows.Length);
            if (count == 11)
            {
                if (Environment.GetEnvironmentVariable("WRAIL_PLAYER_FIXTURES") is { Length: > 0 } output)
                    WidgetRail.Tests.RendererFixtureExporter.WritePlayer(output, "spotify-queue", host.CurrentSnapshot,
                        SpotifyPresentation.UpNextPinnedLayoutId, WidgetRail.Tests.RendererFixtureExporter.CompileTheme(
                            Path.Combine(AppContext.BaseDirectory,"styles"),"default.wrss"));
                Assert.True(await host.RouteActionAsync(ControllerButton.A, rows[9].Id), "Select last preview row");
                await WaitUntil(() => harness.StartedPlayback.Count == 1);
                Assert.SequenceEqual(new[] { "spotify:track:row10", "spotify:track:row11" }, harness.StartedPlayback.Single().ItemUris!);
            }
        }
        finally { await StopAsync(widget); }
    }
}

static async Task PinnedUpNextFiniteActions()
{
    var harness = SpotifyHarness.Ready();
    harness.Playback = harness.Playback with { DeviceId = "desktop", VolumePercent = 42 };
    var repeated = harness.Queue.Items[0];
    harness.Queue = harness.Queue with { Items = [repeated, repeated, repeated with { Uri = "spotify:track:tail", Title = "Tail" }] };
    var widget = await StartAsync(harness);
    try
    {
        var host = WidgetTestHost.CreatePinnedLayoutHost(widget, "spotify.pinned.finite");
        Assert.True(await host.SelectAsync(SpotifyPresentation.UpNextPinnedLayoutId), "Up Next selection was rejected.");
        await WaitUntil(() => PinnedQueueRows(widget.Render().CreateSnapshot("inspect", 1)).Length == 3);
        await host.ReplaceSnapshotAsync();
        var layout = host.CurrentSnapshot.PinnedLayouts.Single(value => value.Id == SpotifyPresentation.UpNextPinnedLayoutId);
        var rows = PinnedQueueRows(host.CurrentSnapshot);
        Assert.Equal(SpotifyPresentation.UpNextPinnedScope, layout.ActiveInputScopeId);
        Assert.Equal(3, rows.Length);
        Assert.Equal(3, rows.Select(row => row.Id).Distinct().Count());
        Assert.Equal(3, rows.Select(row => row.FocusPersistenceId).Distinct().Count());
        Assert.Equal(3, rows.Select(row => row.ActionId).Distinct().Count());
        Assert.True(PinnedNodes(layout.Root!).All(node => node.CollectionItemKey is null && node.CollectionAnchorKey is null && node.CollectionGeneration is null &&
            node.CollectionResetGeneration is null && node.VirtualCollectionWindow is null && node.CollectionLayout is null &&
            node.ScrollNearStartActionId is null && node.ScrollNearEndActionId is null && node.IndexedCollection is null), "Finite pinned rows must not carry lazy/cursor metadata.");
        Assert.Equal(ViewNodeKind.Scroll, Find(layout.Root!, "spotify.pinned-up-next.scroll").Kind);
        Assert.Equal(rows[1].Id, rows[0].Focus!.Down);
        Assert.Equal(rows[0].Id, rows[1].Focus!.Up);
        Assert.Equal(rows[2].Id, rows[1].Focus!.Down);
        Assert.Equal(rows[1].Id, rows[2].Focus!.Up);
        foreach (var pin in host.CurrentSnapshot.PinnedLayouts)
        {
            var name = pin.Id == SpotifyPresentation.UpNextPinnedLayoutId ? "Spotify-UpNext-Pin" : "Spotify-Compact-Pin";
            WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture(name, host.CurrentSnapshot with
            {
                Root = pin.Root!, Surface = pin.Surface, ActiveInputScopeId = pin.ActiveInputScopeId!,
                InitialFocusId = pin.InitialFocusId, QuickActions = [], PinnedLayouts = [], FocusGroupEntryRequest = null
            });
        }
        Assert.True(rows.All(row => row.Focus!.Left == layout.InitialFocusId), "Pinned rows must return to the player.");
        Assert.True(rows.All(row => PinnedNodes(row).Any(node => node.ArtworkHandle == repeated.ArtworkUrl || node.ImageSource == repeated.ArtworkUrl)),
            "Pinned row artwork reference changed while removing the cursor anchor.");
        Assert.True(await host.RouteActionAsync(ControllerButton.A, rows[1].Id), "Second occurrence was not admitted.");
        await WaitUntil(() => harness.StartedPlayback.Count == 1 && harness.QueueCalls > 1);
        Assert.SequenceEqual(new[] { repeated.Uri, "spotify:track:tail" }, harness.StartedPlayback.Single().ItemUris!);
        Assert.Equal<string?>(null, harness.StartedPlayback.Single().ContextUri);
        await host.ReplaceSnapshotAsync();
        rows = PinnedQueueRows(host.CurrentSnapshot);
        Assert.True(await host.RouteActionAsync(ControllerButton.A, rows[0].Id), "First occurrence was not admitted.");
        await WaitUntil(() => harness.Commands.Count(command => command.Operation == SpotifyPlaybackOperation.Next) == 1);
        Assert.Equal(1, harness.StartedPlayback.Count);
    }
    finally { await StopAsync(widget); }
}

static async Task DelayedUpNextActions()
{
    // Keep Queue open so revoking the panel does not also clear its backing
    // resource. Hold the SDK serial action queue with a transport command.
    foreach (var change in new[] { "unchanged", "metadata", "revoke", "reopen", "move-out", "move-within" })
    {
        var harness = SpotifyHarness.Ready();
        var song = harness.Queue.Items[0];
        harness.Queue = harness.Queue with { Items = Enumerable.Range(1, 14).Select(i =>
            song with { Uri = $"spotify:track:row{i}", Title = $"Track {i}" }).ToArray() };
        var widget = await StartAsync(harness);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
            await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
            await WaitUntil(() => harness.QueueCalls == 1);
            var host = WidgetTestHost.CreatePinnedLayoutHost(widget, "spotify.delayed");
            Assert.True(await host.SelectAsync(SpotifyPresentation.UpNextPinnedLayoutId), "Select Up Next");
            await WaitUntil(() => PinnedQueueRows(widget.Render().CreateSnapshot("probe", 1)).Length == 10);
            await host.ReplaceSnapshotAsync();
            var row = PinnedQueueRows(host.CurrentSnapshot)[8];
            var pin = host.CurrentSnapshot.PinnedLayouts.Single(p => p.Id == SpotifyPresentation.UpNextPinnedLayoutId);
            harness.ControlWait = release.Task;
            Assert.True(await host.RouteActionAsync(ControllerButton.X, pin.InitialFocusId!), "Hold toggle");
            await WaitUntil(() => harness.Commands.Count == 1);
            Assert.True(await host.RouteActionAsync(ControllerButton.A, row.Id), "Admit row nine");
            if (change is "revoke" or "reopen")
            {
                Assert.True(await host.RevokeAsync(), "Revoke Up Next");
                if (change == "reopen")
                    Assert.True(await host.SelectAsync(SpotifyPresentation.UpNextPinnedLayoutId), "Reopen Up Next");
            }
            if (change == "metadata")
            {
                var order = harness.Queue.Items.ToArray();
                order[8] = order[8] with { Title = "Metadata update" };
                harness.Queue = harness.Queue with { Items = order };
                await widget.OnActionAsync(new("spotify.page.retry", "spotify.page.retry"));
                await WaitUntil(() => PinnedQueueRows(widget.Render().CreateSnapshot("probe", 1)) is { Length: 10 } rows &&
                    PinnedNodes(rows[8]).Any(n => n.Text == "Metadata update"));
            }
            if (change is "move-out" or "move-within")
            {
                var order = harness.Queue.Items.ToList();
                var moved = order[8];
                order.RemoveAt(8);
                order.Insert(change == "move-out" ? order.Count : 2, moved);
                harness.Queue = harness.Queue with { Items = order };
                await widget.OnActionAsync(new("spotify.page.retry", "spotify.page.retry"));
                await WaitUntil(() => harness.QueueCalls >= 2 &&
                    PinnedQueueRows(widget.Render().CreateSnapshot("probe", 1)) is { Length: 10 } rows && rows[8].Id != row.Id);
            }
            await host.ReplaceSnapshotAsync();
            release.TrySetResult();
            await WidgetTestHost.WaitForActionsAsync(widget);
            var valid = change is "unchanged" or "metadata";
            Assert.True(harness.StartedPlayback.Count == (valid ? 1 : 0),
                $"Delayed row action did not respect {change}");
            if (valid)
                Assert.SequenceEqual(harness.Queue.Items.Skip(8).Select(i => i.Uri).ToArray(),
                    harness.StartedPlayback.Single().ItemUris!);
            Assert.Equal(1, harness.Commands.Count);
        }
        finally
        {
            release.TrySetResult();
            await StopAsync(widget);
        }
    }
}

static async Task PinnedUpNextDisabledAndRetired()
{
    var harness = SpotifyHarness.Ready();
    var original = harness.Queue.Items[0];
    harness.Queue = harness.Queue with { Items = [original with { IsPlayable = false }, original with { Uri = "spotify:track:available" }] };
    var widget = await StartAsync(harness);
    try
    {
        var host = WidgetTestHost.CreatePinnedLayoutHost(widget, "spotify.pinned.disabled");
        Assert.True(await host.SelectAsync(SpotifyPresentation.UpNextPinnedLayoutId), "Up Next selection was rejected.");
        await WaitUntil(() => PinnedQueueRows(widget.Render().CreateSnapshot("inspect", 1)).Length == 2);
        await host.ReplaceSnapshotAsync();
        var rows = PinnedQueueRows(host.CurrentSnapshot);
        Assert.Equal(true, rows[0].IsDisabled);
        await host.RouteActionAsync(ControllerButton.A, rows[0].Id);
        Assert.Equal(0, harness.Commands.Count); Assert.Equal(0, harness.StartedPlayback.Count);
        Assert.True(await host.SelectAsync(SpotifyPresentation.CompactPinnedLayoutId), "Compact selection was rejected.");
        await host.ReplaceSnapshotAsync();
        Assert.True(!await host.RouteActionAsync(ControllerButton.A, rows[1].Id), "An old Up Next target must not resolve inside Compact.");
        Assert.Equal(0, harness.StartedPlayback.Count);
        Assert.True(await host.RevokeAsync(), "Pinned selection did not retire.");
        Assert.True(!await host.RouteActionAsync(ControllerButton.A, rows[1].Id), "Retired selection admitted a queue action.");
    }
    finally { await StopAsync(widget); }
}

static ViewNode[] PinnedQueueRows(ViewSnapshot snapshot) =>
    PinnedNodes(snapshot.PinnedLayouts.Single(value => value.Id == SpotifyPresentation.UpNextPinnedLayoutId).Root!)
        .Where(node => node.ActionId?.StartsWith("spotify.queue.play.", StringComparison.Ordinal) == true).ToArray();

static IEnumerable<ViewNode> PinnedNodes(ViewNode root)
{
    yield return root;
    foreach (var child in root.Children) foreach (var node in PinnedNodes(child)) yield return node;
}
static void AssertPinnedUpNextReady(ViewSnapshot snapshot)
{
    var layout = snapshot.PinnedLayouts.Single(candidate =>
        candidate.Id == SpotifyPresentation.UpNextPinnedLayoutId);
    Assert.NotNull(layout.Root);
    Assert.True(!ContainsId(layout.Root!, "spotify.pinned-up-next.loading"),
        "Selected Up Next returned to its NotLoaded/Loading presentation.");
    Assert.NotNull(Find(layout.Root!,
        QueueFocus("pinned-up-next", "spotify:track:next")));
}

static async Task QueueTraversesContinuously()
{
    var items = Enumerable.Range(0, 50)
        .Select(index => new SpotifyMediaItemSummary(
            SpotifyPlaybackItemType.Track,
            $"Queue track {index:D2}",
            $"Artist {index:D2}",
            180_000 + index,
            null,
            $"spotify:track:queue-{index:D2}",
            $"https://open.spotify.com/track/queue-{index:D2}",
            true))
        .ToArray();
    var harness = SpotifyHarness.Ready();
    harness.Queue = new(harness.Queue.CurrentlyPlaying, items, false);
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.wide.queue"));
    await WaitUntil(() => harness.QueueCalls == 1);

    var snapshot = widget.RenderSnapshot("spotify.queue.continuous", 1);
    Assert.Equal(CollectionLayoutKind.List, Find(snapshot.Root, "spotify.queue.scroll").CollectionLayout!.Kind);
    WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture("Spotify-Queue", snapshot);
    Assert.Equal(0, Find(snapshot.Root, "spotify.queue.scroll").Children.Count);
    Assert.Equal(50, Find(snapshot.Root, "spotify.queue.scroll").IndexedCollection!.Count);
    Assert.Equal("spotify.queue.scroll", Find(snapshot.Root, "spotify.queue.scroll").Id);
    var rows = await ReadQueueRows(widget);
    Assert.Equal(50, rows.Length);
    Assert.Equal(50, rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count());
    Assert.Equal(50, rows.Select(row => row.CollectionItemKey)
        .Distinct(StringComparer.Ordinal).Count());
    Assert.True(rows.All(row => row.Focus is null || row.Focus.Up is null && row.Focus.Down is null),
        "Indexed rows must not point to unrealized siblings; native traversal owns navigation.");
    using (var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "spotify.deep"))
    using (var deep = await indexed.AcquireAsync("spotify.queue.scroll", 49, 1))
    {
        Assert.Equal(rows[^1].Id, deep.Range.Items[0].Root.Id);
        Assert.True(deep.Range.Items[0].Root.AccessibilityLabel!.StartsWith("Play from here:"),
            "First row of a demanded range was confused with the first queue occurrence.");
        var parsed = WrssParser.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "styles", "default.wrss")), "styles/default.wrss");
        var theme = WrssThemeCompiler.Compile([parsed.Document]).Theme;
        var styles = WidgetRail.WidgetBridge.BridgeRenderStyleResolver.ResolveRange(deep.Range, theme);
        Assert.Equal("82px", styles[rows[^1].Id].Base["min-height"].Text);
        Assert.True(styles[rows[^1].Id].Focused.ContainsKey("background"), "Demanded rows lost authored focused background styling.");
    }

    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    var reactivated = widget.RenderSnapshot("spotify.queue.reactivated", 2);
    Assert.Equal(50, Find(reactivated.Root, "spotify.queue.scroll").IndexedCollection!.Count);
    Assert.Equal(1, harness.QueueCalls);
    await StopAsync(widget);
}

static async Task IndexedQueueAuthority()
{
    var harness = SpotifyHarness.Ready();
    var first = harness.Queue.Items[0];
    harness.Queue = harness.Queue with { Items = [first, first with { Uri = "spotify:track:later", Title = "Later" }] };
    var widget = await StartAsync(harness);
    try
    {
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
        await WaitUntil(() => harness.QueueCalls == 1);
        await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
        using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "spotify.indexed-authority");
        var original = Find(host.CurrentSnapshot.Root, "spotify.queue.scroll").IndexedCollection!;
        Assert.Equal(0, ViewSnapshotValidator.Validate(host.CurrentSnapshot).Count);
        using var old = await host.AcquireAsync("spotify.queue.scroll", 1, 1);
        var key = old.Range.Items[0].Key;
        Assert.Equal("Play from here: Later", old.Range.Items[0].Root.AccessibilityLabel);
        Assert.Equal(original, Find(host.PublishSnapshot().Root, "spotify.queue.scroll").IndexedCollection);

        harness.Queue = harness.Queue with { Items = [first, harness.Queue.Items[1] with { Title = "Updated later" }] };
        await widget.OnActionAsync(new("spotify.page.retry", "spotify.page.retry"));
        await WaitUntil(() => harness.QueueCalls == 2);
        var changed = Find(host.PublishSnapshot().Root, "spotify.queue.scroll").IndexedCollection!;
        Assert.Equal(original.QueryGeneration, changed.QueryGeneration);
        Assert.True(changed.ContentRevision > original.ContentRevision, "Metadata refresh must update content, not reorder the query.");
        Assert.Equal<WidgetOperationAdmission?>(null, old.RouteAction(key, ControllerButton.A));
        using var updated = await host.AcquireAsync("spotify.queue.scroll", 1, 1);
        Assert.Equal(key, updated.Range.Items[0].Key);
        Assert.Equal("Play from here: Updated later", updated.Range.Items[0].Root.AccessibilityLabel);

        harness.Queue = harness.Queue with { Items = harness.Queue.Items.Reverse().ToArray() };
        await widget.OnActionAsync(new("spotify.page.retry", "spotify.page.retry"));
        await WaitUntil(() => harness.QueueCalls == 3);
        var reordered = Find(host.PublishSnapshot().Root, "spotify.queue.scroll").IndexedCollection!;
        Assert.True(reordered.QueryGeneration > changed.QueryGeneration, "Membership/order must publish a new query.");
        Assert.Equal<WidgetOperationAdmission?>(null, updated.RouteAction(key, ControllerButton.A));
        using var current = await host.AcquireAsync("spotify.queue.scroll", 0, 2);
        Assert.Equal(key, current.Range.Items[0].Key);
        Assert.Equal("Next track: Updated later", current.Range.Items[0].Root.AccessibilityLabel);

        await widget.OnActionAsync(new("spotify.nav.devices", "spotify.nav.devices"));
        host.PublishSnapshot();
        Assert.Equal<WidgetOperationAdmission?>(null, current.RouteAction(key, ControllerButton.A));
        Assert.Equal(0, harness.StartedPlayback.Count);
        await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
        var restored = host.PublishSnapshot();
        Assert.Equal(reordered, Find(restored.Root, "spotify.queue.scroll").IndexedCollection);
        Assert.True(WidgetFocusTargetLookup.Resolve(widget.Render().Root, "spotify.queue.scroll", restored.ActiveInputScopeId).IsEnabled,
            "Section return must enter the indexed collection, not an unrealized row ID.");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        var rejected = false;
        try { using var ignored = await host.AcquireAsync("spotify.queue.scroll", 0, 1, cancellationToken: canceled.Token); }
        catch (OperationCanceledException) { rejected = true; }
        Assert.True(rejected, "Canceled range demand was accepted.");

        harness.Queue = harness.Queue with { Items = [] };
        await widget.OnActionAsync(new("spotify.page.retry", "spotify.page.retry"));
        await WaitUntil(() => harness.QueueCalls == 4);
        var empty = host.PublishSnapshot();
        Assert.True(!ContainsId(empty.Root, "spotify.queue.scroll") && ContainsId(empty.Root, "spotify.queue.empty.shared"),
            "Empty queue should keep its existing actionable empty state.");
    }
    finally { await StopAsync(widget); }
}

static async Task PollingRequestBudget()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var configurationCalls = harness.ConfigurationCalls;
    var playbackCalls = harness.PlaybackCalls;
    var retainedTitle = widget.Playback?.Item?.Title;
    harness.PlaybackHandler = _ =>
        ValueTask.FromException<SpotifyPlaybackSummary>(
            new SpotifyApplicationException(
                "spotify_unavailable", "provider internals must not render"));
    await Task.Delay(TimeSpan.FromMilliseconds(2_250));
    Assert.Equal(playbackCalls, harness.PlaybackCalls);
    await Task.Delay(TimeSpan.FromMilliseconds(3_000));
    Assert.Equal(configurationCalls, harness.ConfigurationCalls);
    Assert.True(harness.PlaybackCalls > playbackCalls,
        "Adaptive playback polling did not refresh live state.");
    await WaitUntil(() => widget.Status.Contains("updates unavailable", StringComparison.Ordinal));
    Assert.Equal(SpotifyWidgetViewState.Ready, widget.ViewState);
    Assert.Equal(retainedTitle, widget.Playback?.Item?.Title);
    var warning = widget.RenderSnapshot("spotify.poll-warning", 1);
    Assert.NotNull(Find(warning.Root, "spotify.refresh-warning"));
    Assert.True(ContainsTextFragment(warning.Root, "Automatic retry in up to 5 seconds"),
        "The first automatic failure did not enter the bounded backoff policy.");
    Assert.True(!ContainsTextFragment(warning.Root, "provider internals"),
        "A provider exception message reached the widget surface.");

    harness.PlaybackHandler = null;
    harness.Playback = harness.Playback with
    {
        Item = harness.Playback.Item! with { Title = "Recovered automatically" },
    };
    await widget.OnActionAsync(new WidgetActionEvent("spotify.refresh", "spotify.refresh.wide"));
    Assert.Equal("Recovered automatically", widget.Playback?.Item?.Title);
    Assert.True(!ContainsId(widget.RenderSnapshot("spotify.poll-recovered", 2).Root,
            "spotify.refresh-warning"),
        "Manual recovery did not clear the warning created by automatic polling.");
    await StopAsync(widget);
}

static async Task TransientRefreshRetainsLastGood()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.nav.playlists", "spotify.nav.wide.playlists"));
    Assert.Equal(1, (await ReadDiscoveredRows(widget, "spotify.playlists.scroll")).Length);
    var before = widget.RenderSnapshot("spotify.transient-before", 1);
    var initialFocus = before.InitialFocusId;
    var retainedTitle = widget.Playback?.Item?.Title;

    var failures = new (Exception Exception, string Code, int DelaySeconds)[]
    {
        (new SpotifyApplicationException("spotify_unavailable", "secret provider address"),
            "spotify_refresh_provider_unavailable", 5),
        (new SpotifyApplicationException("malformed_response", "raw response body"),
            "spotify_refresh_invalid_response", 15),
        (new InvalidOperationException("unexpected private diagnostic"),
            "spotify_refresh_failed", 30),
        (new SpotifyApplicationException("provider_busy", "internal retry metadata"),
            "spotify_refresh_failed", 30),
    };

    foreach (var failure in failures)
    {
        harness.PlaybackHandler = _ =>
            ValueTask.FromException<SpotifyPlaybackSummary>(failure.Exception);
        await widget.OnActionAsync(new WidgetActionEvent(
            "spotify.refresh", "spotify.refresh.wide"));
        var snapshot = widget.RenderSnapshot("spotify.transient", failure.DelaySeconds);
        Assert.Equal(SpotifyWidgetViewState.Ready, widget.ViewState);
        Assert.Equal(SpotifyDestination.Playlists, widget.Destination);
        Assert.Equal(retainedTitle, widget.Playback?.Item?.Title);
        Assert.Equal(initialFocus, snapshot.InitialFocusId);
        Assert.Equal(1, Find(snapshot.Root, "spotify.playlists.scroll").IndexedCollection!.Count);
        Assert.True(ContainsTextFragment(snapshot.Root, failure.Code),
            $"Safe diagnostic '{failure.Code}' was not rendered.");
        Assert.True(ContainsTextFragment(snapshot.Root,
                $"Automatic retry in up to {failure.DelaySeconds} seconds"),
            "Transient refresh backoff did not remain bounded.");
        Assert.True(!ContainsTextFragment(snapshot.Root, failure.Exception.Message),
            "A transient exception message reached the retained surface.");
    }

    harness.PlaybackHandler = null;
    harness.Playback = harness.Playback with
    {
        Item = harness.Playback.Item! with { Title = "Recovered track" },
    };
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.refresh", "spotify.refresh.wide"));
    await ContinueDiscovered(widget, "spotify.playlists.scroll");
    var recovered = widget.RenderSnapshot("spotify.transient-recovered", 5);
    Assert.Equal("Recovered track", widget.Playback?.Item?.Title);
    Assert.Equal(SpotifyDestination.Playlists, widget.Destination);
    Assert.Equal(initialFocus, recovered.InitialFocusId);
    Assert.Equal(1, Find(recovered.Root, "spotify.playlists.scroll").IndexedCollection!.Count);
    Assert.True(!ContainsId(recovered.Root, "spotify.refresh-warning"),
        "Successful recovery retained a stale warning.");
    await StopAsync(widget);
}

static async Task FatalRefreshFailuresSelectSafeState()
{
    var failures = new (string Code, SpotifyWidgetViewState State, string ExpectedText)[]
    {
        ("forbidden", SpotifyWidgetViewState.PermissionDenied,
            "Spotify did not allow this action for the current account."),
        ("authorization_expired", SpotifyWidgetViewState.Disconnected,
            "Connect Spotify"),
        ("invalid_configuration", SpotifyWidgetViewState.Error,
            "Spotify could not be loaded"),
    };

    foreach (var failure in failures)
    {
        var harness = SpotifyHarness.Ready();
        var widget = await StartAsync(harness);
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        harness.ConfigurationError = new SpotifyApplicationException(
            failure.Code, $"private diagnostic for {failure.Code}");
        await widget.OnActionAsync(new WidgetActionEvent(
            "spotify.refresh", "spotify.refresh.wide"));
        var snapshot = widget.RenderSnapshot("spotify.fatal", 1);
        Assert.Equal(failure.State, widget.ViewState);
        Assert.True(ContainsTextFragment(snapshot.Root, failure.ExpectedText),
            $"Fatal code '{failure.Code}' did not select its exact safe state.");
        Assert.True(!ContainsTextFragment(snapshot.Root, "private diagnostic"),
            "A fatal provider exception message reached the widget surface.");
        Assert.Equal<SpotifyPlaybackSummary?>(null, widget.Playback);
        await StopAsync(widget);
    }
}

static async Task RefreshPollingLifecycle()
{
    var delayed = new TaskCompletionSource<SpotifyPlaybackSummary>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var canceled = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var harness = SpotifyHarness.Ready();
    var baseline = harness.Playback;
    var recovered = baseline with
    {
        Item = baseline.Item! with { Title = "Fresh lifecycle result" },
    };
    var calls = 0;
    harness.PlaybackHandler = async cancellationToken =>
    {
        var call = Interlocked.Increment(ref calls);
        if (call == 1) return baseline;
        if (call == 2)
        {
            using var registration = cancellationToken.Register(() => canceled.TrySetResult());
            return await delayed.Task.ConfigureAwait(false);
        }
        return recovered;
    };

    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await Task.Delay(TimeSpan.FromMilliseconds(5_100));
    await WaitUntil(() => Volatile.Read(ref calls) == 2);
    var background = WidgetTestHost.SetLifecycleStateAsync(
        widget, WidgetLifecycleState.Background).AsTask();
    await canceled.Task.WaitAsync(TimeSpan.FromSeconds(3));
    delayed.SetResult(recovered);
    await background.WaitAsync(TimeSpan.FromSeconds(3));
    Assert.Equal("Small Hours", widget.Playback?.Item?.Title);
    Assert.True(!ContainsId(widget.RenderSnapshot("spotify.lifecycle-stale", 1).Root,
            "spotify.refresh-warning"),
        "A cancellation-ignoring stale poll published after deactivation.");

    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    await WaitUntil(() => string.Equals(widget.Playback?.Item?.Title,
        "Fresh lifecycle result", StringComparison.Ordinal));
    Assert.True(Volatile.Read(ref calls) >= 3,
        "Reactivation did not start a fresh generation-bound refresh.");
    await StopAsync(widget);
}

static async Task DuplicateQueueOccurrencesRouteExactly()
{
    const string repeatedUri = "spotify:track:repeated-queue";
    var repeated = new SpotifyMediaItemSummary(
        SpotifyPlaybackItemType.Track, "Repeated", "Same artist",
        180_000, null, repeatedUri,
        "https://open.spotify.com/track/repeated-queue", true);
    var harness = SpotifyHarness.Ready();
    harness.Queue = new(harness.Queue.CurrentlyPlaying,
    [
        repeated,
        new SpotifyMediaItemSummary(
            SpotifyPlaybackItemType.Track, "Middle", "Other artist",
            181_000, null, "spotify:track:middle-queue",
            "https://open.spotify.com/track/middle-queue", true),
        repeated,
    ], false);
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.wide.queue"));
    await WaitUntil(() => harness.QueueCalls >= 1);

    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    using var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "spotify.queue.duplicates");
    using var lease = await indexed.AcquireAsync("spotify.queue.scroll", 0, 3);
    var rows = lease.Range.Items.Select(item => item.Root).ToArray();
    Assert.Equal(3, rows.Length);
    Assert.Equal(3, rows.Select(row => row.CollectionItemKey).Distinct().Count());
    Assert.Equal(3, rows.Select(row => row.Id).Distinct().Count());
    Assert.Equal(3, rows.Select(row => row.ActionId).Distinct().Count());
    var selected = rows[2];
    Assert.Equal<WidgetOperationAdmission?>(WidgetOperationAdmission.Enqueued,
        lease.RouteAction(lease.Range.Items[2].Key, ControllerButton.A));
    await WaitUntil(() => harness.StartedPlayback.Count == 1);
    Assert.Equal(repeatedUri, harness.StartedPlayback.Single().ItemUris!.Single());
    Assert.Equal(0, Find(indexed.CurrentSnapshot.Root, "spotify.queue.scroll").Children.Count);
    await StopAsync(widget);
}

static Task OccurrenceIdentityIsBounded()
{
    const int retainedLimit = 24;
    var policy = new SpotifyMediaOccurrencePolicy(retainedLimit);
    var repeated = new SpotifyMediaItemSummary(
        SpotifyPlaybackItemType.Track, "Repeated", "Same artist",
        180_000, null, "spotify:track:bounded-occurrence",
        "https://open.spotify.com/track/bounded-occurrence", true);
    var retained = new List<WidgetCollectionItemKey>();
    for (var page = 0; page < 100; page++)
    {
        var request = policy.BeginPage(
            "bounded-playlist", page * 12, WidgetCursorDirection.After);
        var normalized = policy.NormalizePage(
            request,
            Enumerable.Repeat(repeated, 12).ToArray(),
            retained);
        var keys = normalized.Select(item => item.Key).ToArray();
        Assert.Equal(12, keys.Distinct().Count());
        Assert.True(!keys.Any(retained.Contains),
            "A new retained page reused an active duplicate occurrence key.");
        retained.AddRange(keys);
        if (retained.Count > retainedLimit)
            retained.RemoveRange(0, retained.Count - retainedLimit);
        Assert.True(policy.RetainedCount <= retainedLimit,
            "Occurrence identity outgrew the collection retention window.");
    }
    var stale = policy.BeginPage("bounded-playlist", 1_200, WidgetCursorDirection.After);
    var current = policy.BeginPage("bounded-playlist", 1_212, WidgetCursorDirection.After);
    _ = policy.NormalizePage(stale, [repeated], retained);
    Assert.Equal(retainedLimit, policy.RetainedCount);
    _ = policy.NormalizePage(current, [repeated], retained);
    Assert.True(policy.RetainedCount <= retainedLimit,
        "Current completion exceeded the collection retention window.");
    policy.Reset();
    Assert.Equal(0, policy.RetainedCount);
    return Task.CompletedTask;
}

static async Task DeviceActions()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.devices", "spotify.nav.wide.devices"));
    var snapshot = widget.RenderSnapshot("spotify.devices", 1);
    Assert.NotNull(Find(snapshot.Root, "spotify.local.shared.action"));
    Assert.NotNull(Find(snapshot.Root, "spotify.device.shared.1"));

    await widget.OnActionAsync(new("spotify.local.start", "spotify.local.shared.action"));
    Assert.Equal(SpotifyLocalPlaybackOperation.StartAndTransfer,
        harness.LocalCommands.Single().Operation);
    Assert.Equal(1, harness.DeviceCalls);

    await widget.OnActionAsync(new("spotify.nav.playlists", "spotify.nav.wide.playlists"));
    await OpenFirstPlaylist(widget);
    var expectedPlaybackCount = harness.StartedPlayback.Count + 1;
    await InvokeDiscoveredRow(widget, "spotify.playlist.detail.scroll", 0);
    await WaitUntil(() => harness.StartedPlayback.Count == expectedPlaybackCount);
    Assert.Equal("local-placeholder", harness.StartedPlayback.Single().DeviceId);

    await widget.OnActionAsync(new("spotify.nav.devices", "spotify.nav.wide.devices"));
    await widget.OnActionAsync(new("spotify.device.select.1", "spotify.device.shared.1"));
    Assert.Equal("remote-device", harness.TransferredDevices.Single());

    await widget.OnActionAsync(new("spotify.nav.playlists", "spotify.nav.wide.playlists"));
    await OpenFirstPlaylist(widget);
    expectedPlaybackCount = harness.StartedPlayback.Count + 1;
    await InvokeDiscoveredRow(widget, "spotify.playlist.detail.scroll", 0);
    await WaitUntil(() => harness.StartedPlayback.Count == expectedPlaybackCount);
    Assert.Equal("remote-device", harness.StartedPlayback[^1].DeviceId);
    await StopAsync(widget);
}

static async Task LocalDeviceBusyKeepsFocus()
{
    foreach (var stop in new[] { false, true })
    {
        var harness = SpotifyHarness.Ready();
        if (stop) harness.LocalPlayback = harness.LocalPlayback with { State = SpotifyLocalPlaybackState.Active };
        var completion = new TaskCompletionSource<SpotifyLocalPlaybackSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.LocalControlHandler = (_, token) => new(completion.Task.WaitAsync(token));
        var widget = await StartAsync(harness);
        try
        {
            await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
            await widget.OnActionAsync(new("spotify.nav.devices", "spotify.nav.devices"));
            const string id = "spotify.local.shared.action";
            var readySnapshot = widget.RenderSnapshot("local-ready", 1);
            WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture($"Spotify-DeviceBusy-{stop}-ready", readySnapshot);
            var ready = Find(readySnapshot.Root, id);
            Assert.Equal(stop ? "spotify.stop" : null, ready.PackageIcon?.AssetId);
            var action = stop ? "spotify.local.stop" : "spotify.local.start";
            Assert.Equal(action, ready.ActionId);
            await widget.OnActionAsync(new(action, id));
            await WaitUntil(() => harness.LocalCommands.Count == 1);
            for (var index = 0; index < 3; index++)
            {
                var pendingSnapshot = widget.RenderSnapshot("local-pending", index + 2);
                if (index == 0) WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture($"Spotify-DeviceBusy-{stop}-pending", pendingSnapshot);
                var pending = Find(pendingSnapshot.Root, id);
                Assert.True(pending.IsBusy == true && pending.IsDisabled != true,
                    "A pending local command evicted the focused device action.");
                Assert.Equal(action, pending.ActionId);
                await widget.OnActionAsync(new(action, id));
            }
            Assert.Equal(1, harness.LocalCommands.Count);
            completion.SetResult(harness.LocalPlayback with
            { State = stop ? SpotifyLocalPlaybackState.Disabled : SpotifyLocalPlaybackState.Active });
            await WaitUntil(() => Find(widget.RenderSnapshot("local-settled", 6).Root, id).IsBusy != true);
            var settledSnapshot = widget.RenderSnapshot("local-settled", 7);
            WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture($"Spotify-DeviceBusy-{stop}-settled", settledSnapshot);
            var settled = Find(settledSnapshot.Root, id);
            Assert.True(settled.IsDisabled != true, "Local completion disabled the retained action.");
            Assert.Equal(stop ? "spotify.local.start" : "spotify.local.stop", settled.ActionId);
        }
        finally
        {
            completion.TrySetResult(harness.LocalPlayback);
            await StopAsync(widget);
        }
    }
}

static async Task LocalDeviceUnavailableRemainsDisabled()
{
    foreach (var state in new[] { SpotifyLocalPlaybackState.Starting, SpotifyLocalPlaybackState.PremiumRequired, SpotifyLocalPlaybackState.Unavailable })
    {
        var harness = SpotifyHarness.Ready();
        harness.LocalPlayback = harness.LocalPlayback with { State = state };
        var widget = await StartAsync(harness);
        try
        {
            await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
            await widget.OnActionAsync(new("spotify.nav.devices", "spotify.nav.devices"));
            var snapshot = widget.RenderSnapshot("local-availability", 1);
            var action = Find(snapshot.Root, "spotify.local.shared.action");
            Assert.True((action.IsDisabled == true) == (state != SpotifyLocalPlaybackState.Starting),
                "Local playback confused temporary startup with genuine unavailability.");
            if (state == SpotifyLocalPlaybackState.Starting)
            {
                Assert.True(action.IsBusy == true, "Provider startup did not block duplicate commands.");
                Assert.Equal("spotify.local.shared.action", snapshot.InitialFocusId);
            }
        }
        finally { await StopAsync(widget); }
    }
}

static async Task SetupBusyButtonsKeepFocus()
{
    var harness = SpotifyHarness.Ready();
    var completion = new TaskCompletionSource<SpotifyConfigurationSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
    harness.ConfigureClientHandler = (_, token) => new(completion.Task.WaitAsync(token));
    var widget = await StartAsync(harness);
    try
    {
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        await widget.OnActionAsync(new("spotify.setup.open", "spotify.setup.open"));
        var ready = widget.RenderSnapshot("setup-ready", 1);
        var write = widget.OnActionAsync(new("spotify.setup.client-id", "spotify.setup.client-id")
        { CommittedText = "ReplacementClient123456" }).AsTask();
        await WaitUntil(() => harness.ConfigureClientCalls == 1);
        var pending = widget.RenderSnapshot("setup-pending", 2);
        Assert.Equal(ready.InitialFocusId, pending.InitialFocusId);
        foreach (var id in new[] { "spotify.setup.dashboard", "spotify.setup.copy-redirect", "spotify.setup.done", "spotify.disconnect.setup" })
        {
            var button = Find(pending.Root, id);
            Assert.True(button.IsBusy == true && button.IsDisabled != true,
                "Pending setup removed focus eligibility from " + id);
        }
        Assert.True(Find(pending.Root, "spotify.setup.client-id").IsDisabled == true,
            "The committed text entry must stay locked while its save is pending.");
        Assert.True(Find(pending.Root, "spotify.setup.close").IsBusy != true,
            "Setup should remain dismissible while pending.");
        var reads = harness.ConfigurationCalls;
        await widget.OnActionAsync(new("spotify.setup.done", "spotify.setup.done"));
        await widget.OnActionAsync(new("spotify.disconnect", "spotify.disconnect.setup"));
        Assert.Equal(reads, harness.ConfigurationCalls);
        Assert.True(harness.Connected, "A competing disconnect was accepted during setup save.");
        Assert.NotNull(Find(widget.RenderSnapshot("setup-still-pending", 3).Root, "spotify.setup.done"));
        completion.SetException(new SpotifyApplicationException("configuration_write_failed", "Test save failed"));
        await write;
        foreach (var id in new[] { "spotify.setup.dashboard", "spotify.setup.copy-redirect", "spotify.setup.done", "spotify.disconnect.setup" })
            Assert.True(Find(widget.RenderSnapshot("setup-terminal", 4).Root, id) is { IsBusy: not true, IsDisabled: not true },
                "Setup did not restore its action after terminal failure.");
    }
    finally
    {
        completion.TrySetCanceled();
        await StopAsync(widget);
    }
}

static async Task MissingPlaybackDeviceGuidance()
{
    var harness = SpotifyHarness.Ready();
    harness.StartPlaybackError = new SpotifyApplicationException(
        "resource_not_found", "The platform capability request failed (resource_not_found).");
    var widget = await StartAsync(harness, search: true);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.search.query", "spotify.search.query") { CommittedText = "night" });
    await ContinueDiscovered(widget, "spotify.search.scroll");
    var selected = (await ReadDiscoveredRows(widget, "spotify.search.scroll"))[0];
    await InvokeDiscoveredRow(widget, "spotify.search.scroll", 0);
    await WaitUntil(() => widget.Status.Contains("Open Devices", StringComparison.Ordinal));
    Assert.Equal("No active Spotify device. Open Devices and choose where to play.",
        widget.Status);
    await StopAsync(widget);
}

static async Task ProjectedProgress()
{
    var clock = new ManualTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(20_000));
    var harness = SpotifyHarness.Ready(capturedAt: 20_000, progress: 30_000);
    var widget = await StartAsync(harness, clock);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var calls = harness.PlaybackCalls;
    clock.Advance(TimeSpan.FromSeconds(3));
    var snapshot = widget.Render().CreateSnapshot("spotify.progress", 2);
    Assert.Equal(33_000D, Find(snapshot.Root, "spotify.seek.slider").Value!.Value);
    Assert.Equal("0:33", Find(snapshot.Root, "spotify.seek.elapsed").Text);
    Assert.Equal(calls, harness.PlaybackCalls);
    await StopAsync(widget);
}

static async Task LocalTransportPermissions()
{
    var harness = SpotifyHarness.Ready();
    SpotifyLocalTransportObservation Local(bool playing, bool pauseBlocked, bool resumeBlocked) =>
        new(harness.Playback with { IsPlaying = playing, DisallowedActions = harness.Playback.DisallowedActions with
            { Pausing = pauseBlocked, Resuming = resumeBlocked } });
    harness.Playback = harness.Playback with
    {
        DisallowedActions = harness.Playback.DisallowedActions with { Resuming = true },
    };
    harness.Transport = Local(true, false, true);
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.play-toggle", "spotify.play-toggle"));
    Assert.Equal(SpotifyPlaybackOperation.Pause, harness.Commands.Single().Operation);
    harness.PublishTransport(Local(false, true, false));
    ViewNode Toggle() => Find(widget.Render().CreateSnapshot("local-state", 1).Root, "spotify.play-toggle");
    Assert.Equal(WidgetGlyph.Play, Toggle().Glyph);
    Assert.True(Toggle().IsBusy != true && Toggle().IsDisabled != true,
        "Stale cloud resume restriction must not disable the paused local player");
    await widget.OnActionAsync(new("spotify.refresh", "spotify.refresh"));
    Assert.True(Toggle().IsDisabled != true, "Cloud refresh reintroduced a stale restriction");
    await widget.OnActionAsync(new("spotify.play-toggle", "spotify.play-toggle"));
    Assert.Equal(SpotifyPlaybackOperation.Play, harness.Commands[1].Operation);
    harness.PublishTransport(Local(true, false, true));
    Assert.Equal(WidgetGlyph.Pause, Toggle().Glyph);
    Assert.True(Toggle().IsDisabled != true, "Local pause permission was not updated");
    harness.PublishTransport(Local(true, true, true));
    Assert.True(Toggle().IsDisabled == true, "Actual local restrictions must still be respected");
    harness.PublishTransport(null);
    await widget.OnActionAsync(new("spotify.refresh", "spotify.refresh"));
    Assert.True(Toggle().IsDisabled != true, "Remote state must resume authority after local ownership ends");
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    var previous = widget.Playback;
    harness.PublishTransport(Local(false, true, false));
    Assert.Equal(previous, widget.Playback);
    await WidgetTestHost.DestroyAsync(widget);
}

static async Task DevicesFirst()
{
    var harness = SpotifyHarness.Ready();
    var widget = new SpotifyWidget(harness);
    await WidgetTestHost.InitializeAsync(widget);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready && harness.DeviceCalls == 1);
    var snapshot = widget.RenderSnapshot("devices-first", 1);
    var navigation = FindClass(snapshot.Root, "wrail-navigation-shell__compact");
    Assert.Equal("spotify.nav.devices", navigation.Children.First(child => child.ActionId is not null).ActionId);
    Assert.True(ContainsAction(snapshot.Root, "spotify.local.start"), "Devices should be the initial page.");
    Assert.Equal(0, harness.PlaylistCalls);
    Assert.Equal(0, harness.SearchCalls);
    await StopAsync(widget);
}

static async Task LocalPlaybackEvents()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var reads = harness.PlaybackCalls;
    var local = harness.Playback with
    {
        IsPlaying = false, ProgressMilliseconds = 42_000, DurationMilliseconds = 240_000,
        RepeatState = SpotifyRepeatState.Track, ShuffleState = true,
        Item = harness.Playback.Item! with { Title = "Local track", Uri = "spotify:track:local", ArtworkUrl = "https://i.scdn.co/image/local" },
        DisallowedActions = harness.Playback.DisallowedActions with { Seeking = true, SkippingNext = true },
    };
    harness.PublishTransport(new(local));
    Assert.Equal(local, widget.Playback);
    var view = widget.RenderSnapshot("local-metadata", 1);
    Assert.Equal("Local track", Find(view.Root, "spotify.track-title").Text);
    Assert.Equal(reads, harness.PlaybackCalls);
    // A stale full refresh must not mix cloud metadata into the local track.
    await widget.OnActionAsync(new("spotify.refresh", "spotify.refresh"));
    Assert.Equal(local, widget.Playback);
    reads = harness.PlaybackCalls;
    harness.PublishTransport(null);
    // Request admission precedes its result publication; wait for the observable result.
    await WaitUntil(() => harness.PlaybackCalls > reads && widget.Playback?.Item == harness.Playback.Item);
    Assert.Equal(harness.Playback.Item, widget.Playback!.Item);
    await StopAsync(widget);
}

static async Task LocalQueueSettlement()
{
    var harness = SpotifyHarness.Ready();
    harness.Queue = harness.Queue with { CurrentlyPlaying = harness.Queue.CurrentlyPlaying! with { Uri = harness.Playback.Item!.Uri! } };
    harness.Transport = new(harness.Playback);
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
    await WaitUntil(() => harness.QueueCalls == 1);
    var next = harness.Queue.Items[0];
    var following = next with { Uri = "spotify:track:following", Title = "Following" };
    var settled = harness.Queue with { CurrentlyPlaying = next, Items = [following] };
    harness.QueueHandler = _ => ValueTask.FromResult(harness.QueueCalls == 2 ? harness.Queue : settled);
    harness.PublishTransport(new(harness.Playback with
    {
        Item = harness.Playback.Item! with { Uri = next.Uri, Title = next.Title },
    }));
    Assert.Equal(2, harness.QueueCalls);
    Assert.True(!(await ReadQueueRows(widget)).Any(row => ContainsAction(row, QueuePlay(following.Uri))),
        "The retry should still be waiting for cloud settlement.");
    await WaitForQueueAction(widget, QueuePlay(following.Uri));
    Assert.Equal(3, harness.QueueCalls);
    Assert.True(!(await ReadQueueRows(widget)).Any(row => ContainsAction(row, QueuePlay(next.Uri))),
        "The playing track remained in the old queue after settlement.");
    await StopAsync(widget);
}

static async Task LocalQueueSettlementBounded()
{
    var harness = SpotifyHarness.Ready();
    harness.Queue = harness.Queue with { CurrentlyPlaying = harness.Queue.CurrentlyPlaying! with { Uri = harness.Playback.Item!.Uri! } };
    harness.Transport = new(harness.Playback);
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
    await WaitUntil(() => harness.QueueCalls == 1);
    var next = harness.Queue.Items[0];
    harness.PublishTransport(new(harness.Playback with
    {
        Item = harness.Playback.Item! with { Uri = next.Uri },
    }));
    await WaitUntil(() => ContainsId(widget.RenderSnapshot("unsettled", 1).Root,
        "spotify.queue.refresh-warning.shared"));
    Assert.Equal(4, harness.QueueCalls);
    Assert.True((await ReadQueueRows(widget)).Any(row => ContainsAction(row, QueuePlay(next.Uri))),
        "A failed refresh should preserve the last loaded list with a warning.");
    // A manual retry can recover; this is not a permanent queue error.
    harness.Queue = harness.Queue with { CurrentlyPlaying = next, Items = [] };
    await widget.OnActionAsync(new("spotify.page.retry", "spotify.page.retry"));
    await WaitUntil(() => ContainsId(widget.RenderSnapshot("recovered", 3).Root, "spotify.queue.empty.shared"));
    Assert.Equal(5, harness.QueueCalls);
    await StopAsync(widget);
}

static async Task LocalQueueSettlementCancellation()
{
    var harness = SpotifyHarness.Ready();
    harness.Transport = new(harness.Playback with
    {
        Item = harness.Playback.Item! with { Uri = "spotify:track:local" },
    });
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
    await WaitUntil(() => harness.QueueCalls == 1);
    await StopAsync(widget);
    await Task.Delay(600);
    Assert.Equal(1, harness.QueueCalls);
}

static async Task OptimisticPlayback()
{
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var harness = SpotifyHarness.Ready();
    harness.ControlWait = release.Task;
    var widget = await StartAsync(harness);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var action = widget.OnActionAsync(new WidgetActionEvent(
        "spotify.play-toggle", "spotify.play-toggle")).AsTask();
    await WaitUntil(() => harness.Commands.Count == 1);
    var pending = widget.Render().CreateSnapshot("spotify.pending", 2);
    Assert.Equal(WidgetGlyph.Play, Find(pending.Root, "spotify.play-toggle").Glyph);
    Assert.True(Find(pending.Root, "spotify.play-toggle").IsBusy == true,
        "Pending playback did not expose busy feedback.");
    foreach (var id in new[]
             {
                 "spotify.previous", "spotify.next", "spotify.shuffle", "spotify.repeat",
                 "spotify.seek.slider",
             })
    {
        var control = Find(pending.Root, id);
        Assert.True(control.IsBusy is not true,
            $"Unrelated control '{id}' incorrectly entered its busy state.");
        Assert.True(control.IsDisabled is not true,
            $"Unrelated control '{id}' was transiently disabled.");
    }
    release.SetResult();
    await action;
    Assert.Equal(SpotifyPlaybackOperation.Pause, harness.Commands[0].Operation);
    await StopAsync(widget);
}

static async Task PendingTransportControlsKeepFocus()
{
    foreach (var (actionId, elementId, requestedValue) in new (string, string, double?)[]
    {
        ("spotify.play-toggle", "spotify.play-toggle", null),
        ("spotify.next", "spotify.next", null),
        ("spotify.previous", "spotify.previous", null),
        ("spotify.shuffle", "spotify.shuffle", null),
        ("spotify.repeat", "spotify.repeat", null),
        ("spotify.seek", "spotify.seek.slider", 45000),
    })
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = SpotifyHarness.Ready();
        harness.ControlWait = release.Task;
        var widget = await StartAsync(harness);
        try
        {
            await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
            await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
            var action = widget.OnActionAsync(new WidgetActionEvent(actionId, elementId, RequestedValue: requestedValue)).AsTask();
            await WaitUntil(() => harness.Commands.Count == 1);
            var pending = Find(widget.Render().CreateSnapshot("spotify.pending-focus", 2).Root, elementId);
            Assert.True(pending.IsBusy == true && pending.IsDisabled != true,
                actionId + " must block duplicate action without removing native focus eligibility.");
            release.TrySetResult();
            await action;
        }
        finally { release.TrySetResult(); await StopAsync(widget); }
    }
}

static async Task ToggleRestrictionFocus()
{
    foreach (var playing in new[] { false, true })
    {
        var harness = SpotifyHarness.Ready();
        harness.Playback = harness.Playback with { IsPlaying = playing,
            DisallowedActions = harness.Playback.DisallowedActions with { Pausing = !playing, Resuming = playing } };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.ControlWait = release.Task;
        var widget = await StartAsync(harness, new ManualTimeProvider(DateTimeOffset.FromUnixTimeSeconds(100)));
        try
        {
            var host = WidgetTestHost.CreatePinnedLayoutHost(widget, "spotify.toggle-focus");
            Assert.True(await host.SelectAsync(SpotifyPresentation.CompactPinnedLayoutId), "Compact pin unavailable");
            Capture("ready", false);
            var action = widget.OnActionAsync(new("spotify.play-toggle", "spotify.play-toggle")).AsTask();
            await WaitUntil(() => harness.Commands.Count == 1);
            Capture("pending", true);
            release.SetResult(); await action;
            Capture("acknowledged", true);
            // Do not manufacture permissions for the opposite operation while
            // waiting: the original provider restrictions are still retained.
            Assert.Equal(!playing, widget.Playback!.DisallowedActions.Pausing);
            Assert.Equal(playing, widget.Playback.DisallowedActions.Resuming);
            harness.Playback = harness.Playback with { DisallowedActions = harness.Playback.DisallowedActions with
                { Pausing = playing, Resuming = !playing } };
            await widget.OnActionAsync(new("spotify.refresh", "spotify.refresh"));
            Capture("settled", false);

            void Capture(string stage, bool busy)
            {
                var snapshot = widget.Render().CreateSnapshot("spotify.toggle-focus", 1);
                var pin = snapshot.PinnedLayouts.Single(layout => layout.Id == SpotifyPresentation.CompactPinnedLayoutId);
                foreach (var (mode, view, id) in new[] {
                    ("main", snapshot, "spotify.play-toggle"),
                    ("pin", snapshot with { Root = pin.Root!, Surface = pin.Surface, InitialFocusId = pin.InitialFocusId,
                        ActiveInputScopeId = pin.ActiveInputScopeId!, PinnedLayouts = [], FocusGroupEntryRequest = null }, "spotify.player.pinned-compact.play-toggle") })
                {
                    var toggle = Find(view.Root, id);
                    Assert.True(toggle.IsDisabled != true && (toggle.IsBusy == true) == busy,
                        $"{mode}/{playing}/{stage}: toggle lost focus eligibility or reconciliation state");
                    WidgetRail.Tests.RendererFixtureExporter.WriteCollectionFixture($"Spotify-Busy-{mode}-{playing}-{stage}", view);
                }
            }
        }
        finally { release.TrySetResult(); await StopAsync(widget); }
    }
}

static async Task PlaybackShortcutKeepsStablePageEntry()
{
    var release = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    var harness = SpotifyHarness.Ready();
    harness.ControlWait = release.Task;
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var before = widget.RenderSnapshot("spotify.focus.before", 1);
    var focus = "spotify.playlists.scroll";
    Assert.Equal(focus, before.InitialFocusId);
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "spotify.shortcut");
    using var row = await host.AcquireAsync("spotify.playlists.scroll", 0, 1);
    Assert.Equal<WidgetOperationAdmission?>(WidgetOperationAdmission.Enqueued, row.RouteAction(row.Range.Items[0].Key, ControllerButton.X));
    await WaitUntil(() => harness.Commands.Count == 1);
    var pending = widget.RenderSnapshot("spotify.focus.pending", 2);
    Assert.Equal(focus, pending.InitialFocusId);
    Assert.True(Find(pending.Root, "spotify.play-toggle") is { IsBusy: true, IsDisabled: not true },
        "The pending Play/Pause owner must block actions while retaining focus eligibility.");

    release.SetResult();
    await WaitUntil(() => Find(widget.RenderSnapshot(
            "spotify.focus.terminal", 3).Root,
        "spotify.play-toggle").IsDisabled is not true);
    var terminal = widget.RenderSnapshot("spotify.focus.terminal", 4);
    Assert.Equal(focus, terminal.InitialFocusId);
    Assert.Equal(SpotifyPlaybackOperation.Pause, harness.Commands.Single().Operation);
    await StopAsync(widget);
}

static async Task OptimisticControlsSurvivePreResponseObservations()
{
    foreach (var scenario in OptimisticControlScenarios())
    {
        var harness = SpotifyHarness.Ready();
        harness.Playback = scenario.Initial;
        var clock = new ManualTimeProvider(DateTimeOffset.FromUnixTimeSeconds(100));
        var widget = await StartAsync(harness, clock);
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);

        var providerResponse = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.ControlWait = providerResponse.Task;
        var commandTask = widget.OnActionAsync(scenario.Action).AsTask();
        await WaitUntil(() => harness.Commands.Count == 1,
            $"{scenario.Name} was not admitted by the provider seam.");

        var pending = widget.Render().CreateSnapshot($"spotify.{scenario.Name}.pending", 2);
        var initiatingControl = Find(pending.Root, scenario.ControlId);
        Assert.True(initiatingControl.IsBusy == true,
            $"{scenario.Name} did not retain Busy through its provider response.");
        Assert.True(initiatingControl.IsDisabled != true,
            $"{scenario.Name} lost focus eligibility while its provider response was pending.");
        var unrelated = Find(pending.Root, "spotify.next");
        Assert.True(unrelated.IsBusy is not true && unrelated.IsDisabled is not true,
            $"{scenario.Name} changed an unrelated control's visual availability.");
        Assert.Equal(scenario.ProjectedValue, scenario.OwnedValue(widget.Playback!));

        var staleObservation = scenario.Initial with
        {
            Item = scenario.Initial.Item! with { Title = $"{scenario.Name} observed title" },
            Attribution = $"{scenario.Name} observed authority",
        };
        var stalePoll = new TaskCompletionSource<SpotifyPlaybackSummary>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.PlaybackHandler = _ => new ValueTask<SpotifyPlaybackSummary>(stalePoll.Task);
        var callsBeforePoll = harness.PlaybackCalls;
        var refreshTask = widget.OnActionAsync(new WidgetActionEvent(
            "spotify.refresh", "spotify.refresh")).AsTask();
        await WaitUntil(() => harness.PlaybackCalls > callsBeforePoll,
            $"{scenario.Name} did not start the pre-response playback observation.");

        providerResponse.SetResult();
        await commandTask;
        var acknowledged = widget.Render().CreateSnapshot(
            $"spotify.{scenario.Name}.acknowledged", 3);
        initiatingControl = Find(acknowledged.Root, scenario.ControlId);
        Assert.True(initiatingControl.IsBusy is not true,
            $"{scenario.Name} remained Busy after its exact provider response.");
        Assert.True(initiatingControl.IsDisabled is not true,
            $"{scenario.Name} remained disabled after its exact provider response.");
        Assert.Equal(scenario.ProjectedValue, scenario.OwnedValue(widget.Playback!));
        var reconciliation = OptimisticReconciliation(widget);
        Assert.NotNull(reconciliation);
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromSeconds(12),
            reconciliation!.ExpiresAt);
        Assert.True(SpotifyPlaybackPolicy.MatchesOptimisticPresentation(
                widget.Playback, reconciliation),
            $"{scenario.Name} projected value was not recognized as matching.");

        stalePoll.SetResult(staleObservation);
        await refreshTask;
        Assert.Equal(scenario.ProjectedValue, scenario.OwnedValue(widget.Playback!));
        Assert.Equal(staleObservation.Item!.Title, widget.Playback!.Item!.Title);
        Assert.Equal(staleObservation.Attribution, widget.Playback.Attribution);

        var successor = scenario.Successor(staleObservation) with
        {
            Item = staleObservation.Item! with { Title = $"{scenario.Name} successor title" },
            Attribution = $"{scenario.Name} successor authority",
        };
        harness.PlaybackHandler = _ => ValueTask.FromResult(successor);
        await widget.OnActionAsync(new WidgetActionEvent(
            "spotify.refresh", "spotify.refresh"));
        Assert.Equal(scenario.SuccessorValue, scenario.OwnedValue(widget.Playback!));
        Assert.Equal(successor.Item!.Title, widget.Playback!.Item!.Title);
        Assert.Equal(successor.Attribution, widget.Playback.Attribution);
        Assert.True(OptimisticReconciliation(widget) is null,
            $"{scenario.Name} reconciliation survived a post-response successor.");

        await StopAsync(widget);
    }
}

static async Task OptimisticControlsRollbackWithExactOwnership()
{
    foreach (var scenario in OptimisticControlScenarios())
    {
        var harness = SpotifyHarness.Ready();
        harness.Playback = scenario.Initial;
        harness.ControlError = new SpotifyApplicationException(
            "forbidden", $"{scenario.Name} rejected");
        var widget = await StartAsync(harness);
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);

        await widget.OnActionAsync(scenario.Action);
        Assert.Equal(scenario.InitialValue, scenario.OwnedValue(widget.Playback!));
        var restored = Find(widget.RenderSnapshot(
            $"spotify.{scenario.Name}.failure", 2).Root, scenario.ControlId);
        Assert.True(restored.IsBusy is not true && restored.IsDisabled is not true,
            $"{scenario.Name} did not re-enable after provider failure.");
        Assert.True(OptimisticReconciliation(widget) is null,
            $"{scenario.Name} retained reconciliation after provider failure.");
        await StopAsync(widget);
    }

    var cancellationHarness = SpotifyHarness.Ready();
    cancellationHarness.Playback = cancellationHarness.Playback with
        { ProgressMilliseconds = 45_000 };
    var cancellationGate = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    cancellationHarness.ControlWait = cancellationGate.Task;
    var cancellationWidget = await StartAsync(cancellationHarness);
    await WaitUntil(() => cancellationWidget.ViewState == SpotifyWidgetViewState.Ready);
    using var cancellation = new CancellationTokenSource();
    var canceledAction = cancellationWidget.OnActionAsync(new WidgetActionEvent(
        "spotify.seek", "spotify.seek.slider", RequestedValue: 120_000),
        cancellation.Token).AsTask();
    await WaitUntil(() => cancellationHarness.Commands.Count == 1);
    cancellation.Cancel();
    await canceledAction;
    Assert.Equal(45_000L, cancellationWidget.Playback!.ProgressMilliseconds);
    Assert.True(OptimisticReconciliation(cancellationWidget) is null,
        "Canceled Seek retained optimistic reconciliation.");

    var secondGate = new TaskCompletionSource(
        TaskCreationOptions.RunContinuationsAsynchronously);
    cancellationHarness.ControlWait = secondGate.Task;
    var secondAction = cancellationWidget.OnActionAsync(new WidgetActionEvent(
        "spotify.shuffle", "spotify.shuffle")).AsTask();
    await WaitUntil(() => cancellationHarness.Commands.Count == 2);
    var currentSequence = PendingOperationSequence(cancellationWidget);
    RestoreOptimisticForTest(cancellationWidget, currentSequence - 1);
    var stillPending = cancellationWidget.RenderSnapshot(
        "spotify.exact-terminal-owner", 3);
    Assert.True(Find(stillPending.Root, "spotify.shuffle").IsBusy == true,
        "A stale terminal cleared the newer Shuffle pending owner.");
    Assert.True(cancellationWidget.Playback!.ShuffleState,
        "A stale terminal rolled back the newer Shuffle projection.");
    secondGate.SetResult();
    await secondAction;
    await StopAsync(cancellationWidget);
}

static async Task OptimisticFailurePreservesObservations()
{
    foreach (var replaceTrack in new[] { false, true })
    foreach (var scenario in OptimisticControlScenarios())
    {
        var harness = SpotifyHarness.Ready();
        harness.Playback = scenario.Initial;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.ControlWait = release.Task;
        var widget = await StartAsync(harness);
        try
        {
            await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
            var before = widget.Playback!;
            var action = widget.OnActionAsync(scenario.Action).AsTask();
            await WaitUntil(() => harness.Commands.Count == 1);
            var observed = before with
            {
                Item = before.Item! with { Title = "New authoritative title",
                    Uri = replaceTrack ? "spotify:track:replacement" : before.Item.Uri },
                Attribution = "New authoritative attribution",
                ProgressMilliseconds = before.ProgressMilliseconds + 1000,
            };
            harness.PlaybackHandler = _ => ValueTask.FromResult(observed);
            Assert.True(await RefreshPlaybackForTest(widget), "New observation did not publish.");
            Assert.Equal(observed.Item.Title, widget.Playback!.Item!.Title);
            release.SetException(new SpotifyApplicationException("forbidden", "Delayed rejection"));
            await action;
            Assert.Equal(scenario.OwnedValue(observed), scenario.OwnedValue(widget.Playback!));
            Assert.Equal(observed.Item.Title, widget.Playback!.Item!.Title);
            Assert.Equal(observed.Attribution, widget.Playback.Attribution);
            Assert.Equal(observed.ProgressMilliseconds, widget.Playback.ProgressMilliseconds);
        }
        finally { release.TrySetResult(); await StopAsync(widget); }
    }
}

static async Task RepeatIsBinaryAndPreciselyAvailable()
{
    var template = SpotifyHarness.Ready().Playback;
    foreach (var (initial, expected) in new[]
             {
                 (SpotifyRepeatState.Off, SpotifyRepeatState.Context),
                 (SpotifyRepeatState.Context, SpotifyRepeatState.Off),
                 (SpotifyRepeatState.Track, SpotifyRepeatState.Off),
             })
    {
        var harness = SpotifyHarness.Ready();
        harness.Playback = template with
        {
            RepeatState = initial,
            DisallowedActions = template.DisallowedActions with
            {
                TogglingRepeatContext = initial != SpotifyRepeatState.Off,
                TogglingRepeatTrack = true,
            },
        };
        var widget = await StartAsync(harness);
        await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
        var before = Find(widget.RenderSnapshot(
            $"spotify.repeat.{initial}.before", 1).Root, "spotify.repeat");
        Assert.True(before.IsDisabled is not true,
            $"Repeat {initial} incorrectly blocked its one-press binary transition.");
        Assert.Equal(initial == SpotifyRepeatState.Track ? WidgetGlyph.RepeatOne : WidgetGlyph.Repeat, before.Glyph);
        await widget.OnActionAsync(new WidgetActionEvent(
            "spotify.repeat", "spotify.repeat"));
        Assert.Equal(expected, harness.Commands.Single().RepeatState);
        await StopAsync(widget);
    }

    var blockedHarness = SpotifyHarness.Ready();
    blockedHarness.Playback = template with
    {
        RepeatState = SpotifyRepeatState.Off,
        DisallowedActions = template.DisallowedActions with
        {
            TogglingRepeatContext = true,
            TogglingRepeatTrack = false,
        },
    };
    var blockedWidget = await StartAsync(blockedHarness);
    await WaitUntil(() => blockedWidget.ViewState == SpotifyWidgetViewState.Ready);
    Assert.True(Find(blockedWidget.RenderSnapshot(
            "spotify.repeat.blocked", 1).Root, "spotify.repeat").IsDisabled == true,
        "Repeat Off remained enabled when Off-to-Context was disallowed.");
    await blockedWidget.OnActionAsync(new WidgetActionEvent(
        "spotify.repeat", "spotify.repeat"));
    Assert.Equal(0, blockedHarness.Commands.Count);
    await StopAsync(blockedWidget);
}

static async Task PlaybackDiagnosticsAreFailureOnly()
{
    var diagnostics = new RecordingSpotifyDiagnostics();
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness, diagnostics: diagnostics);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    var snapshot = widget.RenderSnapshot("spotify.diagnostics", 303);
    var handled = await widget.OnControllerInputAsync(new ControllerInputEvent(
        ControllerButton.A,
        ControllerEventPhase.Pressed,
        ControllerInputContext.OpenWidget,
        "spotify.play-toggle",
        Sequence: 303001,
        ActiveInputScopeId: snapshot.ActiveInputScopeId,
        SnapshotSequence: snapshot.Sequence));
    Assert.True(handled, "The correlated playback action was not admitted.");
    await WaitUntil(() => harness.Commands.Count == 1);
    Assert.Equal(0, diagnostics.ForOperation(303001).Count);

    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    harness.ControlWait = release.Task;
    var first = widget.OnActionAsync(new WidgetActionEvent(
        "spotify.play-toggle", "spotify.play-toggle", Sequence: 303002)).AsTask();
    await WaitUntil(() => harness.Commands.Count >= 2);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.play-toggle", "spotify.play-toggle", Sequence: 303003));
    Assert.Equal(0, diagnostics.ForOperation(303003).Count);
    release.TrySetResult();
    await first;

    const string providerMessage = "provider title secret\nforged-log-line";
    harness.ControlError = new SpotifyApplicationException("forbidden", providerMessage);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.shuffle", "spotify.shuffle", Sequence: 303004));
    Assert.True(diagnostics.Contains("playback-provider", "failed-forbidden", 303004),
        "The provider failure was not reduced to its fixed classification.");

    harness.QueueError = new SpotifyApplicationException(
        "spotify_unavailable", "private queue response");
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.nav.queue", "spotify.nav.queue", Sequence: 303005));
    await WaitUntil(() => diagnostics.ContainsAny(
        "queue-refresh", "failure-spotify_unavailable"));

    const string dynamicActionId = "provider.media.secret.with.dots";
    await widget.OnActionAsync(new WidgetActionEvent(
        dynamicActionId, dynamicActionId, Sequence: 303006));
    Assert.Equal(0, diagnostics.ForOperation(303006).Count);

    diagnostics.Record("typed-boundary", dynamicActionId, 303007);
    diagnostics.Record("provider\nmessage", "failed", 303008);
    var encoded = diagnostics.EncodedLines;
    Assert.True(encoded.Count > 0, "The shared diagnostic encoding emitted no records.");
    Assert.True(encoded.All(line =>
            !line.Contains("spotify.play-toggle", StringComparison.Ordinal) &&
            !line.Contains(dynamicActionId, StringComparison.Ordinal) &&
            !line.Contains(providerMessage, StringComparison.Ordinal) &&
            !line.Contains("forged-log-line", StringComparison.Ordinal)),
        "A raw action identity or provider-controlled message reached encoded diagnostics.");
    await StopAsync(widget);
}

static async Task LocalPlaybackSummaryRevisionFence()
{
    var harness = SpotifyHarness.Ready();
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.devices", "spotify.nav.devices"));
    await WaitUntil(() => harness.DeviceCalls == 1 && harness.LocalPlaybackCalls == 1);
    var ready = Find(widget.RenderSnapshot("spotify.local.ready", 1).Root,
        "spotify.local.shared.action");
    Assert.Equal("spotify.local.start", ready.ActionId);
    Assert.True(ready.IsDisabled is not true && ready.IsBusy is not true,
        "The initial Devices publication was not settled before the revision-fence test.");

    var stale = new TaskCompletionSource<SpotifyLocalPlaybackSummary>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    harness.LocalPlaybackHandler = _ =>
        new ValueTask<SpotifyLocalPlaybackSummary>(stale.Task);
    var poll = RefreshPlaybackForTest(widget);
    await WaitUntil(() => harness.LocalPlaybackCalls == 2);

    harness.LocalControlResult = harness.LocalPlayback with
    {
        State = SpotifyLocalPlaybackState.Active,
        DisplayMessage = "Playing through this PC.",
    };
    await widget.OnActionAsync(new("spotify.local.start", "spotify.local.shared.action"));
    await WaitUntil(() => harness.LocalCommands.Count == 1);
    await WaitUntil(() => string.Equals(
            widget.Status, "Playing through this PC.", StringComparison.Ordinal),
        "The successful local operation state was not committed before stale release.");
    harness.LocalPlaybackHandler = _ => ValueTask.FromResult(harness.LocalControlResult!);
    stale.SetResult(harness.LocalPlayback with
    {
        State = SpotifyLocalPlaybackState.Ready,
        DisplayMessage = "Stale ready summary",
    });
    await poll;
    await WaitUntil(() =>
    {
        var current = widget.RenderSnapshot("spotify.local.settled", 3);
        var local = Find(current.Root, "spotify.local.shared.action");
        return local.ActionId == "spotify.local.stop" &&
            local.IsDisabled is not true && local.IsBusy is not true;
    }, "The successful local operation did not settle after stale-poll retirement.");
    var retained = widget.RenderSnapshot("spotify.local.retained", 4);
    Assert.True(ContainsTextFragment(retained.Root, "Active device"),
        "A pre-operation local summary replaced the accepted operation result.");
    Assert.True(!ContainsTextFragment(retained.Root, "Stale ready summary"),
        "A stale local summary crossed the operation revision fence.");

    harness.LocalPlaybackHandler = _ => ValueTask.FromResult(
        harness.LocalControlResult! with
        {
            State = SpotifyLocalPlaybackState.AutoplayBlocked,
            DisplayMessage = "Spotify audio was blocked by browser autoplay policy.",
        });
    await RefreshPlaybackForTest(widget);
    var blocked = widget.RenderSnapshot("spotify.local.blocked", 5);
    Assert.NotNull(Find(blocked.Root, "spotify.local.autoplay-blocked"));
    await StopAsync(widget);
}

static async Task FailedControlRollback()
{
    var harness = SpotifyHarness.Ready();
    harness.ControlError = new SpotifyApplicationException(
        "forbidden", "Spotify did not allow playback control");
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new WidgetActionEvent(
        "spotify.shuffle", "spotify.shuffle"));
    var snapshot = widget.Render().CreateSnapshot("spotify.rollback", 2);
    Assert.True(Find(snapshot.Root, "spotify.shuffle").IsSelected != true,
        "Failed shuffle did not roll back.");
    Assert.True(widget.Status.Contains("did not allow", StringComparison.OrdinalIgnoreCase),
        "Spotify account refusal was not explained.");
    await StopAsync(widget);
}

static async Task PermissionDenied()
{
    var harness = SpotifyHarness.Ready();
    harness.ConfigurationError = new SpotifyApplicationException(
        "forbidden", "Spotify configuration is unavailable");
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.PermissionDenied);
    var snapshot = widget.Render().CreateSnapshot("spotify.denied", 1);
    if (Environment.GetEnvironmentVariable("WRAIL_PERMISSION_FIXTURES") is { Length: > 0 } fixtureOutput)
        File.WriteAllBytes(Path.Combine(fixtureOutput, "spotify.json"), SnapshotJson.Serialize(snapshot));
    Assert.Equal("spotify.retry", snapshot.InitialFocusId);
    Assert.NotNull(Find(snapshot.Root, "spotify.retry"));
    Assert.True(!ContainsTextFragment(snapshot.Root, "Settings"), "A provider refusal offered WidgetRail permissions.");
    harness.ConfigurationError = null;
    await widget.OnActionAsync(new("spotify.retry", "spotify.retry"));
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    Assert.True(!ContainsTextFragment(widget.RenderSnapshot("spotify.denied", 2).Root, "Spotify declined"), "Refusal remained after recovery.");
    await StopAsync(widget);
}

static Task ManifestContract()
{
    var manifest = ManifestJson.Deserialize(File.ReadAllBytes(
        Path.Combine(AppContext.BaseDirectory, "manifest.json")));
    var errors = WidgetManifestValidator.Validate(manifest);
    Assert.Equal(0, errors.Count);
    Assert.Equal("widgetrail.samples.spotify", manifest.Id);
    Assert.Equal("widgetrail.samples", manifest.Publisher);
    Assert.Equal(WidgetEntrypointRuntimes.FullTrustApplicationV1,
        manifest.Entrypoint.Runtime);
    Assert.Equal("payload/SpotifyApplication.exe", manifest.Entrypoint.Executable);
    Assert.True(manifest.Entrypoint.Assembly is null && manifest.Entrypoint.Type is null,
        "Full-trust Spotify retained the sandbox worker entrypoint.");
    Assert.Equal(0, manifest.Permissions.Count);
    Assert.Equal(0, manifest.OptionalPermissions.Count);
    // Version syntax is validated above. A release's patch number is not part
    // of the entrypoint/permission contract this test protects.
    Assert.SequenceEqual(["x64"], manifest.Architectures);
    Assert.NotNull(manifest.ResidencyPolicy);
    Assert.Equal(WidgetResidencyPolicies.KeepAlive, manifest.ResidencyPolicy!.Mode);
    Assert.Equal(WidgetGlyph.Music, manifest.Presentation.Icon);
    Assert.Equal("spotify.brand.green", manifest.Presentation.PackageIcon?.AssetId);
    Assert.Equal(WidgetPackageIconColorMode.OriginalColor,
        manifest.Presentation.PackageIcon?.ColorMode);
    var expectedAssets = new Dictionary<string, (string Path, int Bytes, string Hash)>(
        StringComparer.Ordinal)
    {
        ["spotify.brand.black"] = ("assets/icons/spotify-black.svg", 1242,
            "5595AFEA0E6F009B1DD8529511204D0FD5CA035E49C85409D1697063B3C27A05"),
        ["spotify.brand.full-green"] = ("assets/icons/spotify-full-green.svg", 4522,
            "AB2131B5F1BA0BE90CD2F1B9F9584717158668C6755952D24C4D762331100ADC"),
        ["spotify.brand.green"] = ("assets/icons/spotify-green.svg", 1255,
            "EAD72F82725038389CCA09F439FDB7807640E122500C934F2500C7036BF40DBB"),
        ["spotify.brand.white"] = ("assets/icons/spotify-white.svg", 1252,
            "8929D148F54CEDE78F0F36CE90DF815E5EA5E5559E7FAECCAD3669302EF2DAA1"),
    };
    Assert.Equal(expectedAssets.Count + 8, manifest.IconAssets.Count);
    foreach (var name in new[] { "devices", "search", "queue", "playlists", "sign-in", "stop" })
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, manifest.IconAssets["spotify." + name].Path)),
            "Semantic icon missing from package fixture: " + name);
    foreach (var variant in new[] { "outline", "filled" })
    {
        var path = "assets/icons/heart-" + variant + ".svg";
        Assert.Equal(path, manifest.IconAssets["spotify.saved." + variant].Path);
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, path)), "Saved-song icon missing from package fixture");
    }
    foreach (var (id, expected) in expectedAssets)
    {
        Assert.Equal(expected.Path, manifest.IconAssets[id].Path);
        var path = Path.Combine(
            AppContext.BaseDirectory, expected.Path.Replace('/', Path.DirectorySeparatorChar));
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(expected.Bytes, bytes.Length);
        Assert.Equal(expected.Hash, Convert.ToHexString(SHA256.HashData(bytes)));
    }
    var packageScript = File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "package", "Build-CommunityPackage.ps1"));
    foreach (var expected in expectedAssets.Values)
        Assert.Equal(2, CountOccurrences(packageScript, Path.GetFileName(expected.Path)));
    return Task.CompletedTask;
}

static async Task PlaylistDiskPersistence()
{
    var root = Path.Combine(Path.GetTempPath(), "wrail-playlist-disk-" + Guid.NewGuid().ToString("N"));
    try
    {
        var partition = Guid.NewGuid().ToString("N");
        var harness = SpotifyHarness.Ready();
        var playlist = harness.Playlists.Items[0] with { SnapshotId = "persistent-one" };
        harness.Playlists = harness.Playlists with { Items = [playlist] };
        var cache = new SpotifyPlaylistCache(root); cache.SetPartition(partition);
        await new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 1), cache).LoadAsync(0, 24, default);
        await cache.WhenIdleAsync(); // Graceful application exit drains the optional writer.
        var restarted = new SpotifyPlaylistCache(root); restarted.SetPartition(partition);
        await new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 2), restarted).LoadAsync(0, 24, default);
        Assert.Equal(2, harness.PlaylistMetadataCalls);
        Assert.Equal(1, harness.PlaylistDetailCalls);
        var otherAccount = new SpotifyPlaylistCache(root); otherAccount.SetPartition(Guid.NewGuid().ToString("N"));
        await new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 3), otherAccount).LoadAsync(0, 24, default);
        Assert.Equal(2, harness.PlaylistDetailCalls);
        await otherAccount.WhenIdleAsync();
        harness.Playlists = harness.Playlists with { Items = [playlist with { SnapshotId = "persistent-two" }] };
        await new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 4), restarted).LoadAsync(0, 24, default);
        Assert.Equal(3, harness.PlaylistDetailCalls);
        restarted.Clear(); await restarted.WhenIdleAsync();
        Assert.True(!Directory.EnumerateDirectories(root).Any(path => Path.GetFileName(path).StartsWith(partition, StringComparison.Ordinal)),
            "Disconnect retained the current authorization's pages.");
        var disk = new SpotifyPlaylistDiskCache(root, partition);
        Assert.True(await disk.ReadAsync(playlist.PlaylistId, "persistent-two", 0, 24, default) is null,
            "Cleared disk pages survived restart.");
    }
    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
}

static async Task PlaylistDiskFailures()
{
    var root = Path.Combine(Path.GetTempPath(), "wrail-playlist-failures-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        var partition = Guid.NewGuid().ToString("N");
        var page = SpotifyHarness.Ready().PlaylistDetail;
        var disk = new SpotifyPlaylistDiskCache(root, partition, maximumPlaylists: 2);
        Assert.True(await disk.WriteAsync("one", "v1", 0, 24, page, default), "Initial disk write failed.");
        var file = Directory.GetFiles(root, "*.page", SearchOption.AllDirectories).Single();
        await File.WriteAllTextAsync(file, "broken JSON");
        Assert.True(await disk.ReadAsync("one", "v1", 0, 24, default) is null, "Corrupt JSON was admitted.");
        Assert.True(await disk.WriteAsync("one", "v1", 0, 24, page, default), "Corrupt entry could not be replaced.");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        Assert.NotNull(await disk.ReadAsync("one", "v1", 0, 24, default));
        Assert.True(!await disk.WriteAsync("one", "v1", 0, 24, page, default), "Locked cache entry was overwritten.");
        File.SetAttributes(file, FileAttributes.Normal);
        Assert.True(await disk.WriteAsync("two", "v1", 0, 24, page, default), "Second playlist failed.");
        Assert.True(await disk.WriteAsync("three", "v1", 0, 24, page, default), "LRU playlist write failed.");
        Assert.Equal(2, Directory.GetDirectories(root).Length);
        var byteRoot = Path.Combine(root, "byte-budget");
        var seed = new SpotifyPlaylistDiskCache(byteRoot, partition);
        Assert.True(await seed.WriteAsync("one", "v1", 0, 24, page, default), "Byte fixture failed.");
        var pageBytes = new FileInfo(Directory.GetFiles(byteRoot, "*.page", SearchOption.AllDirectories).Single()).Length;
        var bounded = new SpotifyPlaylistDiskCache(byteRoot, partition, maximumBytes: pageBytes * 2 + 16);
        Assert.True(await bounded.WriteAsync("two", "v1", 0, 24, page, default), "Budgeted second page failed.");
        Assert.True(await bounded.WriteAsync("three", "v1", 0, 24, page, default), "Byte eviction failed.");
        Assert.True(Directory.GetFiles(byteRoot, "*.page", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length) <= pageBytes * 2 + 16, "Disk byte budget was exceeded.");
        var small = new SpotifyPlaylistDiskCache(Path.Combine(root, "small"), partition, maximumBytes: 16);
        Assert.True(!await small.WriteAsync("one", "v1", 0, 24, page, default), "Over-budget entry was written.");
        var blockedRoot = Path.Combine(root, "not-a-directory"); await File.WriteAllTextAsync(blockedRoot, "blocked");
        var blocked = new SpotifyPlaylistDiskCache(blockedRoot, partition);
        Assert.True(!await blocked.WriteAsync("one", "v1", 0, 24, page, default), "Unavailable disk accepted a write.");
        Assert.True(await blocked.ReadAsync("one", "v1", 0, 24, default) is null, "Unavailable disk was not a miss.");
        var harness = SpotifyHarness.Ready();
        harness.Playlists = harness.Playlists with { Items = [harness.Playlists.Items[0] with { SnapshotId = "one" }] };
        var fallback = new SpotifyPlaylistCache(blockedRoot); fallback.SetPartition(partition);
        var loaded = await new SpotifySelectedPlaylistPageSource(harness, new("playlist-one", 1), fallback).LoadAsync(0, 24, default);
        Assert.Equal(1, loaded.Items.Items.Count);
        Assert.Equal(1, harness.PlaylistDetailCalls);
    }
    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
}

static async Task PlaylistVersionCache()
{
    var harness = SpotifyHarness.Ready();
    var playlist = harness.Playlists.Items[0] with { SnapshotId = "version-ONE" };
    harness.Playlists = harness.Playlists with { Items = [playlist] };
    var cache = new SpotifyPlaylistCache();
    var first = new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 1), cache);
    await first.LoadAsync(0, 24, default);
    await first.LoadAsync(0, 24, default);
    Assert.Equal(1, harness.PlaylistMetadataCalls);
    Assert.Equal(1, harness.PlaylistDetailCalls);
    var reopened = new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 2), cache);
    await reopened.LoadAsync(0, 24, default);
    Assert.Equal(2, harness.PlaylistMetadataCalls);
    Assert.Equal(1, harness.PlaylistDetailCalls);
    await reopened.LoadAsync(24, 24, default);
    Assert.Equal(2, harness.PlaylistDetailCalls);
    harness.Playlists = harness.Playlists with { Items = [playlist with { SnapshotId = "version-TWO" }] };
    await new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 3), cache).LoadAsync(0, 24, default);
    Assert.Equal(3, harness.PlaylistDetailCalls);
    harness.Playlists = harness.Playlists with { Items = [playlist with { SnapshotId = null }] };
    await new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 4), cache).LoadAsync(0, 24, default);
    await new SpotifySelectedPlaylistPageSource(harness, new(playlist.PlaylistId, 5), cache).LoadAsync(0, 24, default);
    Assert.Equal(5, harness.PlaylistDetailCalls);
}

static Task PlaylistCacheBounds()
{
    var harness = SpotifyHarness.Ready();
    var playlist = harness.Playlists.Items[0] with { SnapshotId = "one" };
    var cache = new SpotifyPlaylistCache();
    var entry = cache.Observe(playlist);
    var page = harness.PlaylistDetail with { Items = Enumerable.Repeat(harness.PlaylistDetail.Items[0], 24).ToArray() };
    var retainedPages = SpotifyPlaylistCache.MaximumItems / 24;
    for (var i = 0; i <= retainedPages; i++) cache.Put(entry, i * 24, 24, page);
    Assert.True(cache.Get(entry, 0, 24) is null, "Oldest page exceeded the cache budget.");
    Assert.NotNull(cache.Get(entry, retainedPages * 24, 24));
    Assert.Equal(retainedPages * 24, entry!.Pages.Values.Sum(value => value.Value.Items.Count));
    var replacement = cache.Observe(playlist with { SnapshotId = "two" });
    cache.Put(entry, 0, 24, page);
    Assert.True(cache.Get(replacement, 0, 24) is null, "Old-version completion repopulated the cache.");
    Assert.Equal(0, entry.Pages.Count);
    for (var i = 0; i < SpotifyPlaylistCache.MaximumPlaylists; i++) cache.Observe(playlist with { PlaylistId = "other-" + i });
    cache.Put(replacement, 0, 24, page);
    Assert.True(cache.Get(replacement, 0, 24) is null, "Evicted playlist retained authority.");
    var active = cache.Observe(playlist);
    cache.Put(active, 0, 24, page);
    cache.Clear();
    cache.Put(active, 0, 24, page);
    Assert.True(cache.Get(active, 0, 24) is null, "Cleared account cache accepted an old completion.");
    Assert.Equal(0, active!.Pages.Count);
    return Task.CompletedTask;
}

static Task PlaylistRoutePublication()
{
    var playlist = SpotifyHarness.Ready().Playlists.Items[0];
    var key = SpotifyCollectionIdentity.Playlist(playlist.PlaylistId);
    var media = new WidgetCursorResourceSnapshot<SpotifyMediaCollectionItem>(
        WidgetPagedResourceStatus.NotLoaded, [], null, null, null, null, null, 0);
    var playlists = new WidgetCursorResourceSnapshot<SpotifyPlaylistCollectionItem>(
        WidgetPagedResourceStatus.Ready, [new(playlist, key)], null, null, key, null, null, 1);
    var navigation = new WidgetNavigationSnapshot<SpotifyRoute>(
        SpotifyRoute.Playlists, SpotifyRoute.Playlists, 0,
        "spotify.window", null, null, 0, CancellationToken.None);
    // Selection is prepared before navigator publication. A concurrent progress
    // render can observe this legitimate intermediate state.
    var state = new SpotifyPresentationState(
        new(1, 1, 0, 1), SpotifyWidgetViewState.Ready, static (_, _) => ValueTask.CompletedTask, SpotifyHarness.Ready().Playback, null,
        "Ready", null, 0, false, navigation, media,
        new(SpotifyPresentationHandleFixture.Discovered("spotify.playlists.scroll", grid: true)),
        new(new(new(playlist.PlaylistId, 1), playlist),
            new(SpotifyPresentationHandleFixture.Discovered("spotify.playlist.detail.scroll"))),
        null, null, false, null, false, null);
    var handles = new SpotifyPresentationHandleFixture();
    var list = SpotifyPresentation.Render(state, handles.Compact, handles.UpNext)
        .CreateSnapshot("playlist-publication", 1);
    Assert.Equal(0, ViewSnapshotValidator.Validate(list).Count);
    Assert.NotNull(Find(list.Root, "spotify.playlists.scroll").IndexedCollection);
    var detail = SpotifyPresentation.Render(state with
    {
        Navigation = navigation with { Route = SpotifyRoute.PlaylistDetail, Depth = 1 },
    }, handles.Compact, handles.UpNext).CreateSnapshot("playlist-publication", 2);
    Assert.Equal(0, ViewSnapshotValidator.Validate(detail).Count);
    Assert.NotNull(Find(detail.Root, "spotify.playlist.detail.scroll").IndexedCollection);
    return Task.CompletedTask;
}

static Task PresentationBoundaryIsPure()
{
    var media = new WidgetCursorResourceSnapshot<SpotifyMediaCollectionItem>(
        WidgetPagedResourceStatus.NotLoaded, [], null, null, null, null, null, 0);
    var playlists = new WidgetCursorResourceSnapshot<SpotifyPlaylistCollectionItem>(
        WidgetPagedResourceStatus.NotLoaded, [], null, null, null, null, null, 0);
    var navigation = new WidgetNavigationSnapshot<SpotifyRoute>(
        SpotifyRoute.Playlists, SpotifyRoute.Playlists, 0,
        "spotify.window", null, null, 0, CancellationToken.None);
    var state = new SpotifyPresentationState(
        new(1, 0, 0, null), SpotifyWidgetViewState.Unconfigured, static (_, _) => ValueTask.CompletedTask, null, null,
        "Spotify client ID required", null, 0, false, navigation,
        media, new(SpotifyPresentationHandleFixture.Discovered("spotify.playlists.scroll", grid: true)),
        null, null, null, false, null, false, null);

    var handles = new SpotifyPresentationHandleFixture();
    var first = SnapshotJson.Serialize(
        SpotifyPresentation.Render(state, handles.Compact, handles.UpNext)
            .CreateSnapshot("spotify.presentation", 1));
    var second = SnapshotJson.Serialize(
        SpotifyPresentation.Render(state, handles.Compact, handles.UpNext)
            .CreateSnapshot("spotify.presentation", 1));
    Assert.SequenceEqual(first, second);
    return Task.CompletedTask;
}

static Task RouteActionPolicyIsClosed()
{
    var queue = SpotifyRouteActionPolicy.Classify(
        new WidgetActionEvent("spotify.nav.queue", "spotify.nav.wide.queue"));
    Assert.Equal(SpotifyActionKind.Navigate, queue.Kind);
    Assert.Equal(SpotifyDestination.Queue, queue.Destination);

    var back = SpotifyRouteActionPolicy.Classify(
        new WidgetActionEvent("spotify.playlist.back", "spotify.playlist.back.wide"));
    Assert.Equal(SpotifyActionKind.PlaylistBack, back.Kind);
    var seek = SpotifyRouteActionPolicy.Classify(
        new WidgetActionEvent(
            "spotify.seek", "spotify.seek.slider", RequestedValue: 12_345.4));
    Assert.Equal(12_345L, seek.RequestedPositionMs);
    Assert.Equal(SpotifyActionKind.Unknown, SpotifyRouteActionPolicy.Classify(
        new WidgetActionEvent("spotify.device.select.-1", "spotify.device.invalid")).Kind);
    Assert.Equal("spotify.nav.compact.playlists",
        SpotifyRouteActionPolicy.NavigationFocusId(
            SpotifyDestination.Playlists, "compact"));
    return Task.CompletedTask;
}

static Task PlaybackPolicyIsDeterministic()
{
    var playback = new SpotifyPlaybackSummary(
        true, true, 10_000, 60_000, 1_000,
        SpotifyRepeatState.Off, false,
        new SpotifyPlaybackItemSummary(
            SpotifyPlaybackItemType.Track, "Policy", "Artist", "Album",
            null, "spotify:track:policy"),
        new SpotifyPlaybackDisallowedActions(
            false, false, false, false, false, false, false, false),
        "Spotify");

    Assert.Equal(SpotifyPlaybackOperation.Pause,
        SpotifyPlaybackPolicy.ResolveToggle(playback));
    var seek = SpotifyPlaybackPolicy.BuildCommand(
        playback, SpotifyPlaybackOperation.Seek, 90_000);
    Assert.NotNull(seek);
    Assert.Equal(60_000L, seek!.PositionMilliseconds);
    var optimistic = SpotifyPlaybackPolicy.ApplyOptimistic(playback, seek, 2_000);
    Assert.Equal(60_000L, optimistic.ProgressMilliseconds);
    var projected = SpotifyPlaybackPolicy.Project(playback, 6_000);
    Assert.NotNull(projected);
    Assert.Equal(15_000L, projected!.ProgressMilliseconds);

    var blocked = playback with
    {
        DisallowedActions = playback.DisallowedActions with { Seeking = true },
    };
    Assert.Equal<SpotifyPlaybackCommand?>(null,
        SpotifyPlaybackPolicy.BuildCommand(
            blocked, SpotifyPlaybackOperation.Seek, 20_000));
    return Task.CompletedTask;
}

static Task ResponsibilitySplitContract()
{
    var sourceRoot = Path.Combine(AppContext.BaseDirectory, "source");
    var lifecycle = File.ReadAllText(Path.Combine(sourceRoot, "SpotifyWidget.cs"));
    var routes = File.ReadAllText(Path.Combine(sourceRoot, "SpotifyWidget.Routes.cs"));
    var playback = File.ReadAllText(Path.Combine(sourceRoot, "SpotifyWidget.Playback.cs"));
    var presentation = File.ReadAllText(
        Path.Combine(sourceRoot, "SpotifyWidget.Presentation.cs"));

    AssertSourceContains(lifecycle, "public sealed partial class SpotifyWidget : Widget");
    Assert.True(!new[] { routes, playback, presentation }.Any(source =>
            source.Contains("partial class SpotifyWidget", StringComparison.Ordinal)),
        "Policy and presentation files must remain independent types.");

    AssertSourceContains(lifecycle, "OnActivatedAsync");
    AssertSourceContains(lifecycle, "OnActionAsync");
    AssertSourceContains(lifecycle, "CapturePresentationState");
    AssertSourceContains(lifecycle, "private readonly WidgetCursorResource");
    Assert.True(!lifecycle.Contains("RenderConnected(", StringComparison.Ordinal),
        "Lifecycle/action wiring regained view composition.");

    AssertSourceContains(routes, "internal static class SpotifyRouteActionPolicy");
    AssertSourceContains(routes, "SpotifyActionIntent Classify");
    Assert.True(!routes.Contains("lock (", StringComparison.Ordinal) &&
                !routes.Contains("HostServices", StringComparison.Ordinal),
        "Route/action policy acquired mutable state or provider authority.");

    AssertSourceContains(playback, "internal static class SpotifyPlaybackPolicy");
    AssertSourceContains(playback, "BuildCommand");
    AssertSourceContains(playback, "ApplyOptimistic");
    Assert.True(!playback.Contains("lock (", StringComparison.Ordinal) &&
                !playback.Contains("HostServices", StringComparison.Ordinal) &&
                !playback.Contains("Task", StringComparison.Ordinal),
        "Playback policy acquired state, provider, or task authority.");

    AssertSourceContains(presentation, "internal static class SpotifyPresentation");
    AssertSourceContains(presentation, "SpotifyPresentationState presentation");
    AssertSourceContains(presentation, "RenderConnected");
    Assert.True(!presentation.Contains("lock (_gate)", StringComparison.Ordinal),
        "Pure presentation builders read mutable widget state.");
    Assert.True(!presentation.Contains("HostServices", StringComparison.Ordinal),
        "Pure presentation builders acquired provider ownership.");
    Assert.True(!presentation.Contains("private readonly WidgetCursorResource",
            StringComparison.Ordinal),
        "Presentation code duplicated resource ownership.");
    return Task.CompletedTask;
}

static void AssertSourceContains(string source, string value) =>
    Assert.True(source.Contains(value, StringComparison.Ordinal),
        $"Expected source boundary to contain '{value}'.");

static Task TimeFormatting()
{
    Assert.Equal("0:00", SpotifyWidget.FormatTime(-1));
    Assert.Equal("4:05", SpotifyWidget.FormatTime(245_000));
    Assert.Equal("1:01:01", SpotifyWidget.FormatTime(3_661_000));
    return Task.CompletedTask;
}

static async Task QueuePlaybackPreservesTail()
{
    var harness = SpotifyHarness.Ready();
    var original = harness.Queue.Items[0];
    harness.Queue = harness.Queue with { Items = [original,
        original with { Uri = "spotify:track:second", Title = "Second" }, original] };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.queue", "spotify.nav.queue"));
    await WaitUntil(() => harness.QueueCalls == 1);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    using var indexed = WidgetTestHost.CreateIndexedCollectionHost(widget, "queue-tail");
    using var lease = await indexed.AcquireAsync("spotify.queue.scroll", 0, 3);
    var rows = lease.Range.Items.Select(item => item.Root).ToArray();
    Assert.Equal<WidgetOperationAdmission?>(WidgetOperationAdmission.Enqueued, lease.RouteAction(lease.Range.Items[1].Key, ControllerButton.A));
    await WaitUntil(() => harness.StartedPlayback.Count == 1);
    Assert.SequenceEqual(new[] { "spotify:track:second", original.Uri }, harness.StartedPlayback.Single().ItemUris!);
    Assert.Equal<string?>(null, harness.StartedPlayback.Single().ContextUri);
    await WaitUntil(() => harness.QueueCalls > 1);
    indexed.PublishSnapshot();
    using var current = await indexed.AcquireAsync("spotify.queue.scroll", 0, 3);
    rows = current.Range.Items.Select(item => item.Root).ToArray();
    Assert.Equal(QueuePlay(original.Uri), rows[0].ActionId);
    Assert.Equal<WidgetOperationAdmission?>(WidgetOperationAdmission.Enqueued, current.RouteAction(current.Range.Items[0].Key, ControllerButton.A));
    await WaitUntil(() => harness.Commands.Any(command => command.Operation == SpotifyPlaybackOperation.Next));
    Assert.Equal(SpotifyPlaybackOperation.Next, harness.Commands.Last().Operation);
    Assert.Equal(1, harness.StartedPlayback.Count);
    await StopAsync(widget);
}

static async Task LocalStartSettlementBudget()
{
    var harness = SpotifyHarness.Ready();
    harness.Playback = harness.Playback with { IsAvailable = false, IsPlaying = false, Item = null };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.local.start", "spotify.local.start"));
    await WaitUntil(() => harness.PlaybackCalls == 2);
    await Task.Delay(TimeSpan.FromMilliseconds(8_100));
    Assert.Equal(5, harness.PlaybackCalls);
    Assert.Equal(1, harness.LocalCommands.Count);
    await StopAsync(widget);
}

static async Task LocalStartReconcilesIdle()
{
    var harness = SpotifyHarness.Ready();
    var playing = harness.Playback;
    harness.Playback = playing with { IsAvailable = false, IsPlaying = false, Item = null };
    var widget = await StartAsync(harness);
    await WaitUntil(() => widget.ViewState == SpotifyWidgetViewState.Ready);
    await widget.OnActionAsync(new("spotify.nav.devices", "spotify.nav.devices"));
    await WaitUntil(() => harness.DeviceCalls == 1);
    var before = harness.PlaybackCalls;
    await widget.OnActionAsync(new("spotify.local.start", "spotify.local.start"));
    await WaitUntil(() => harness.PlaybackCalls == before + 1);
    harness.Playback = playing;
    await WaitUntil(() => widget.Playback?.IsPlaying == true, "Local transfer waited for idle polling.");
    Assert.Equal(before + 2, harness.PlaybackCalls);
    Assert.Equal(1, harness.LocalCommands.Count);
    await StopAsync(widget);
}

static async Task<SpotifyWidget> StartAsync(
    SpotifyHarness harness,
    TimeProvider? timeProvider = null,
    ISpotifyRuntimeDiagnostics? diagnostics = null,
    bool productionPaging = false, bool search = false)
{
    // Simulate the native first-page demand only after the route is published.
    // Deep admission tests make subsequent requests explicitly.
    var widget = productionPaging
        ? new SpotifyWidget(harness, timeProvider, diagnostics ?? SpotifyRuntimeDiagnostics.None)
        : new SpotifyWidget(harness, timeProvider, diagnostics ?? SpotifyRuntimeDiagnostics.None, 12, 128);
    await WidgetTestHost.InitializeAsync(widget);
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Visible);
    // Scenarios explicitly choose their route; a separate test owns Devices-first startup.
    if (harness.Configured && harness.Connected && harness.ConfigurationError is null)
    {
        await WaitUntil(() => widget.ViewState is not (SpotifyWidgetViewState.Initial or SpotifyWidgetViewState.Loading));
        await widget.OnActionAsync(search
            ? new("spotify.nav.search", "spotify.nav.compact.search")
            : new("spotify.nav.playlists", "spotify.nav.compact.playlists"));
        if (!search && widget.ViewState == SpotifyWidgetViewState.Ready) await ContinueDiscovered(widget, "spotify.playlists.scroll");
    }
    return widget;
}

static async Task StopAsync(SpotifyWidget widget)
{
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Background);
    await WidgetTestHost.DestroyAsync(widget);
}

static async Task ContinueDiscovered(SpotifyWidget widget, string collectionId, bool retry = false)
{
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "spotify.native-demand");
    await host.ContinueAsync(collectionId, retry); host.PublishSnapshot();
}

static async Task<ViewNode[]> ReadDiscoveredRows(SpotifyWidget widget, string collectionId)
{
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "spotify.fragments");
    var count = Find(host.CurrentSnapshot.Root, collectionId).IndexedCollection!.Count;
    var rows = new List<ViewNode>();
    for (var index = 0; index < count; index += 64)
    {
        using var range = await host.AcquireAsync(collectionId, index, Math.Min(64, count - index));
        rows.AddRange(range.Range.Items.Select(item => item.Root));
    }
    return rows.ToArray();
}

static async Task InvokeDiscoveredRow(SpotifyWidget widget, string collectionId, int index, ControllerButton button = ControllerButton.A)
{
    await WidgetTestHost.SetLifecycleStateAsync(widget, WidgetLifecycleState.Interactive);
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "spotify.row-input");
    using var range = await host.AcquireAsync(collectionId, index, 1);
    Assert.Equal<WidgetOperationAdmission?>(WidgetOperationAdmission.Enqueued, range.RouteAction(range.Range.Items[0].Key, button));
}

static async Task OpenFirstPlaylist(SpotifyWidget widget)
{
    await InvokeDiscoveredRow(widget, "spotify.playlists.scroll", 0);
    await WaitUntil(() => widget.RenderSnapshot("spotify.detail-wait", 1).ActiveInputScopeId == "spotify.playlist.detail");
    await ContinueDiscovered(widget, "spotify.playlist.detail.scroll");
}

static async Task WaitUntil(Func<bool> predicate, string? failure = null)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    try
    {
        while (!predicate()) await Task.Delay(10, timeout.Token);
    }
    catch (OperationCanceledException) when (timeout.IsCancellationRequested)
    {
        throw new InvalidOperationException(failure ?? "Condition did not become true.");
    }
}

static OptimisticControlScenario[] OptimisticControlScenarios()
{
    var template = SpotifyHarness.Ready().Playback;
    return
    [
        new("pause", template with { IsPlaying = true },
            new WidgetActionEvent("spotify.play-toggle", "spotify.play-toggle"),
            "spotify.play-toggle", "True", "False", "True",
            playback => playback.IsPlaying.ToString(),
            observed => observed with { IsPlaying = true }),
        new("play", template with { IsPlaying = false },
            new WidgetActionEvent("spotify.play-toggle", "spotify.play-toggle"),
            "spotify.play-toggle", "False", "True", "False",
            playback => playback.IsPlaying.ToString(),
            observed => observed with { IsPlaying = false }),
        new("seek", template with { ProgressMilliseconds = 45_000 },
            new WidgetActionEvent("spotify.seek", "spotify.seek.slider",
                RequestedValue: 120_000),
            "spotify.seek.slider", "45000", "120000", "90000",
            playback => playback.ProgressMilliseconds.ToString(),
            observed => observed with { ProgressMilliseconds = 90_000 }),
        new("shuffle", template with { ShuffleState = false },
            new WidgetActionEvent("spotify.shuffle", "spotify.shuffle"),
            "spotify.shuffle", "False", "True", "False",
            playback => playback.ShuffleState.ToString(),
            observed => observed with { ShuffleState = false }),
        new("repeat", template with { RepeatState = SpotifyRepeatState.Off },
            new WidgetActionEvent("spotify.repeat", "spotify.repeat"),
            "spotify.repeat", "Off", "Context", "Off",
            playback => playback.RepeatState.ToString(),
            observed => observed with { RepeatState = SpotifyRepeatState.Off }),
    ];
}

static SpotifyOptimisticPlaybackReconciliation? OptimisticReconciliation(
    SpotifyWidget widget) =>
    (SpotifyOptimisticPlaybackReconciliation?)typeof(SpotifyWidget).GetField(
        "_optimisticReconciliation",
        System.Reflection.BindingFlags.Instance |
    System.Reflection.BindingFlags.NonPublic)!.GetValue(widget);

static Task<bool> RefreshPlaybackForTest(SpotifyWidget widget)
{
    var generation = (long)typeof(SpotifyWidget).GetField("_activeGeneration",
        System.Reflection.BindingFlags.Instance |
        System.Reflection.BindingFlags.NonPublic)!.GetValue(widget)!;
    return (Task<bool>)typeof(SpotifyWidget).GetMethod("RefreshPlaybackAsync",
        System.Reflection.BindingFlags.Instance |
        System.Reflection.BindingFlags.NonPublic)!.Invoke(
        widget, [generation, CancellationToken.None, true])!;
}

static long PendingOperationSequence(SpotifyWidget widget) =>
    (long)typeof(SpotifyWidget).GetField("_pendingOperationSequence",
        System.Reflection.BindingFlags.Instance |
        System.Reflection.BindingFlags.NonPublic)!.GetValue(widget)!;

static void RestoreOptimisticForTest(
    SpotifyWidget widget,
    long operationSequence) =>
    typeof(SpotifyWidget).GetMethod("RestoreOptimistic",
        System.Reflection.BindingFlags.Instance |
        System.Reflection.BindingFlags.NonPublic)!.Invoke(widget,
        [operationSequence, null]);

static ViewNode Find(ViewNode node, string id)
{
    if (node.Id == id) return node;
    foreach (var child in node.Children)
    {
        try { return Find(child, id); }
        catch (InvalidOperationException) { }
    }
    throw new InvalidOperationException($"Node '{id}' was not found.");
}

static ViewNode? FindEnabledInScope(
    ViewNode node,
    string id,
    string? activeInputScopeId,
    string? inheritedInputScopeId = null)
{
    var inputScopeId = node.InputScopeId ?? inheritedInputScopeId;
    if (node.Id == id && inputScopeId == activeInputScopeId && node.IsDisabled is not true)
        return node;
    foreach (var child in node.Children)
        if (FindEnabledInScope(child, id, activeInputScopeId, inputScopeId) is { } match)
            return match;
    return null;
}

static ViewNode FindClass(ViewNode node, string value)
{
    if (node.StyleClasses.Contains(value)) return node;
    foreach (var child in node.Children)
        try { return FindClass(child, value); }
        catch (InvalidOperationException) { }
    throw new InvalidOperationException($"Missing class '{value}'.");
}

// Inspect demanded fragments separately. The production parent stays an empty-child
// IndexedCollection; these helpers never manufacture a fake inline snapshot.
static async Task<ViewNode[]> ReadQueueRows(SpotifyWidget widget)
{
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "spotify.queue.fragments");
    if (!ContainsId(host.CurrentSnapshot.Root, "spotify.queue.scroll")) return [];
    var count = Find(host.CurrentSnapshot.Root, "spotify.queue.scroll").IndexedCollection!.Count;
    var rows = new List<ViewNode>();
    for (var start = 0; start < count; start += 64)
    {
        using var lease = await host.AcquireAsync("spotify.queue.scroll", start, Math.Min(64, count - start));
        rows.AddRange(lease.Range.Items.Select(item => item.Root));
    }
    return rows.ToArray();
}

static async Task WaitForQueueAction(SpotifyWidget widget, string action)
{
    for (var attempt = 0; attempt < 500; ++attempt)
    {
        if ((await ReadQueueRows(widget)).Any(row => ContainsAction(row, action))) return;
        await Task.Delay(10);
    }
    throw new InvalidOperationException("Expected indexed queue action did not appear.");
}

static int CountId(ViewNode node, string id) =>
    (node.Id == id ? 1 : 0) + node.Children.Sum(child => CountId(child, id));

static bool ContainsAction(ViewNode node, string actionId) =>
    node.ActionId == actionId ||
    node.Children.Any(child => ContainsAction(child, actionId));

static ViewNode FindPrefix(ViewNode node, string prefix)
{
    if (node.Id.StartsWith(prefix, StringComparison.Ordinal)) return node;
    foreach (var child in node.Children)
    {
        try { return FindPrefix(child, prefix); }
        catch (InvalidOperationException) { }
    }
    throw new InvalidOperationException($"Node prefix '{prefix}' was not found.");
}

static bool ContainsId(ViewNode node, string id) =>
    node.Id == id || node.Children.Any(child => ContainsId(child, id));

static bool ContainsText(ViewNode node, string text) =>
    string.Equals(node.Text, text, StringComparison.Ordinal) ||
    node.Children.Any(child => ContainsText(child, text));

static int CountOccurrences(string source, string value)
{
    var count = 0;
    var offset = 0;
    while ((offset = source.IndexOf(value, offset, StringComparison.Ordinal)) >= 0)
    {
        count++;
        offset += value.Length;
    }
    return count;
}

static bool ContainsTextFragment(ViewNode node, string text) =>
    (node.Text?.Contains(text, StringComparison.Ordinal) ?? false) ||
    node.Children.Any(child => ContainsTextFragment(child, text));

static string PlaylistFocus(string mode, string playlistId) =>
    $"spotify.playlist.item.{SharedMode(mode)}.playlist.{CollectionToken(playlistId)}";

static string QueueFocus(string mode, string uri) =>
    $"spotify.queue.item.{SharedMode(mode)}.media.{CollectionToken(uri)}";

static string SharedMode(string mode) => mode is "wide" or "compact" ? "shared" : mode;

static string QueuePlay(string uri) =>
    $"spotify.queue.play.media.{CollectionToken(uri)}";

static string CollectionToken(string value) => Convert.ToHexString(
    SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 12)).ToLowerInvariant();

static void AssertShortcut(ViewNode root, ControllerButton button, string action)
{
    var shortcut = root.Shortcuts.Single(item => item.Button == button);
    Assert.Equal(action, shortcut.ActionId);
}

file sealed record OptimisticControlScenario(
    string Name,
    SpotifyPlaybackSummary Initial,
    WidgetActionEvent Action,
    string ControlId,
    string InitialValue,
    string ProjectedValue,
    string SuccessorValue,
    Func<SpotifyPlaybackSummary, string> OwnedValue,
    Func<SpotifyPlaybackSummary, SpotifyPlaybackSummary> Successor);

internal sealed class SpotifyHarness : ISpotifyApplicationService, ISpotifyLocalTransport
{
    public event EventHandler? LocalTransportChanged;
    public SpotifyLocalTransportObservation? Transport { get; set; }
    public SpotifyLocalTransportObservation? GetLocalTransport() => Transport;
    public List<WidgetPlayerRequest> PlayerRequests { get; } = [];
    public ValueTask<bool> ControlLocalPlayerAsync(WidgetPlayerRequest request, CancellationToken token)
    {
        PlayerRequests.Add(request);
        return ValueTask.FromResult(request.Key == Transport?.PlayerKey);
    }
    public void PublishTransport(SpotifyLocalTransportObservation? value)
    {
        Transport = value;
        LocalTransportChanged?.Invoke(this, EventArgs.Empty);
    }
    public List<string> QueuedUris { get; } = [];
    public List<(int Offset, int Limit, string? Account)> LikedRequests { get; } = [];
    public Func<int, int, CancellationToken, ValueTask<SpotifyPlaylistItemsPageSummary>>? LikedHandler { get; set; }
    public ValueTask<SpotifyPlaylistItemsPageSummary> GetLikedSongsAsync(int offset, int limit, string? expectedAccount,
        CancellationToken token = default)
    {
        LikedRequests.Add((offset, limit, expectedAccount));
        if (LikedHandler is not null) return LikedHandler(offset, limit, token);
        var songs = Enumerable.Range(offset, Math.Min(75 - offset, limit)).Select(index =>
            Queue.Items[0] with { Title = "Liked song " + index, Uri = "spotify:track:liked" + index }).ToArray();
        return ValueTask.FromResult(new SpotifyPlaylistItemsPageSummary(songs, offset, limit, 75));
    }
    public List<string[]> SavedReads { get; } = [];
    public List<(string Uri, bool Saved)> SavedWrites { get; } = [];
    public Func<IReadOnlyList<string>, CancellationToken, ValueTask<IReadOnlyList<bool>>>? SavedReadHandler { get; set; }
    public Func<string, bool, CancellationToken, ValueTask>? SavedWriteHandler { get; set; }
    public ValueTask<IReadOnlyList<bool>> GetSavedItemsAsync(IReadOnlyList<string> uris, CancellationToken token = default)
    {
        SavedReads.Add(uris.ToArray());
        return SavedReadHandler?.Invoke(uris, token) ?? ValueTask.FromResult<IReadOnlyList<bool>>(uris.Select(_ => false).ToArray());
    }
    public ValueTask SetSavedItemAsync(string uri, bool saved, CancellationToken token = default)
    {
        SavedWrites.Add((uri, saved)); return SavedWriteHandler?.Invoke(uri, saved, token) ?? ValueTask.CompletedTask;
    }
    public int SearchCalls { get; private set; }
    public Func<string, SpotifySearchKind, int, int, CancellationToken, ValueTask<SpotifySearchPage>>? SearchHandler { get; set; }
    public ValueTask<SpotifySearchPage> SearchAsync(string query, SpotifySearchKind kind, int offset, int limit,
        CancellationToken cancellationToken = default)
    {
        ++SearchCalls;
        if (SearchHandler is not null) return SearchHandler(query, kind, offset, limit, cancellationToken);
        var type = kind.ToString().ToLowerInvariant();
        return ValueTask.FromResult(new SpotifySearchPage(Enumerable.Range(offset, Math.Min(limit, 25-offset)).Select(index =>
            new SpotifySearchItem(kind, "result" + index, query + index, "Artist", null,
                "spotify:" + type + ":result" + index, "https://open.spotify.com/" + type + "/result" + index, true)).ToArray(), offset, limit, 25));
    }
    public bool Configured { get; set; } = true;
    public bool Connected { get; set; } = true;
    public string? AccountPartition { get; set; }
    public Exception? ConfigurationError { get; set; }
    public Exception? ControlError { get; set; }
    public Exception? StartPlaybackError { get; set; }
    public Exception? QueueError { get; set; }
    public Func<CancellationToken, ValueTask<SpotifyQueueSummary>>? QueueHandler { get; set; }
    public Task? ControlWait { get; set; }
    public TaskCompletionSource<SpotifyAuthorizationSummary>? ConnectCompletion { get; set; }
    public CancellationToken? ConnectCancellationToken { get; private set; }
    public int ConnectCalls { get; private set; }
    public int ConfigureClientCalls { get; private set; }
    public string? LastConfiguredClientId { get; private set; }
    public Func<string, CancellationToken, ValueTask<SpotifyConfigurationSummary>>?
        ConfigureClientHandler { get; set; }
    public int ConfigurationCalls { get; private set; }
    public int PlaybackCalls { get; private set; }
    public int QueueCalls { get; private set; }
    public int PlaylistCalls { get; private set; }
    public int PlaylistMetadataCalls { get; private set; }
    public int LastPlaylistLimit { get; private set; }
    public int PlaylistDetailCalls { get; private set; }
    public int DeviceCalls { get; private set; }
    public int LocalPlaybackCalls { get; private set; }
    public Func<CancellationToken, ValueTask<SpotifyPlaybackSummary>>?
        PlaybackHandler { get; set; }
    public Func<CancellationToken, ValueTask<SpotifyLocalPlaybackSummary>>?
        LocalPlaybackHandler { get; set; }
    public SpotifyLocalPlaybackSummary? LocalControlResult { get; set; }
    public Func<SpotifyLocalPlaybackCommand, CancellationToken, ValueTask<SpotifyLocalPlaybackSummary>>? LocalControlHandler { get; set; }
    public IReadOnlyList<SpotifyAuthorizationScope>? LastScopes { get; private set; }
    public List<SpotifyPlaybackCommand> Commands { get; } = [];
    public List<SpotifyLocalPlaybackCommand> LocalCommands { get; } = [];
    public List<string> TransferredDevices { get; } = [];
    public List<StartSpotifyPlaybackRequest> StartedPlayback { get; } = [];
    public SpotifyPlaybackSummary Playback { get; set; } = PlaybackSnapshot();
    public SpotifyQueueSummary Queue { get; set; } = new(
        new SpotifyMediaItemSummary(SpotifyPlaybackItemType.Track,
            "Small Hours", "Northern Lines", 240_000,
            "https://i.scdn.co/image/current", "spotify:track:current",
            "https://open.spotify.com/track/current", true),
        [new SpotifyMediaItemSummary(SpotifyPlaybackItemType.Track,
            "Midnight Run", "Northern Lines", 201_000,
            "https://i.scdn.co/image/next", "spotify:track:next",
            "https://open.spotify.com/track/next", true)], false);
    public SpotifyPlaylistPageSummary Playlists { get; set; } = new(
        [new SpotifyPlaylistSummary("playlist-one", "Night Drive", "Late-night focus",
            "https://i.scdn.co/image/playlist", "https://open.spotify.com/playlist/playlist-one",
            "spotify:playlist:playlist-one", "Listener", false, true, 1)], 0, 50, 1);
    public TaskCompletionSource<SpotifyPlaylistPageSummary>?
        PlaylistCompletion { get; set; }
    public bool IgnorePlaylistCancellation { get; set; }
    public SpotifyPlaylistItemsPageSummary PlaylistDetail { get; set; } = new(
        [new SpotifyMediaItemSummary(SpotifyPlaybackItemType.Track,
            "Midnight Run", "Northern Lines", 201_000,
            "https://i.scdn.co/image/next", "spotify:track:next",
            "https://open.spotify.com/track/next", true)], 0, 50, 1);
    public Exception? PlaylistDetailError { get; set; }
    public TaskCompletionSource<SpotifyPlaylistItemsPageSummary>?
        PlaylistDetailCompletion { get; set; }
    public bool IgnorePlaylistDetailCancellation { get; set; }
    public Func<SpotifyPlaylistItemsRequest, CancellationToken,
        ValueTask<SpotifyPlaylistItemsPageSummary>>? PlaylistDetailHandler { get; set; }
    public List<SpotifyPlaylistItemsRequest> PlaylistDetailRequests { get; } = [];
    public SpotifyDevicesSummary Devices { get; set; } = new(
        [new SpotifyDeviceSummary("local-placeholder", "WidgetRail",
            "Computer", false, false, true, 60, true),
         new SpotifyDeviceSummary("remote-device", "Living Room", "Speaker",
            true, false, true, 45, false)]);
    public SpotifyLocalPlaybackSummary LocalPlayback { get; set; } = new(
        SpotifyLocalPlaybackState.Ready, "WidgetRail", 60, "Ready to play here");
    public async ValueTask<SpotifyConfigurationSummary> ConfigureClientAsync(
        string clientId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ConfigureClientCalls++;
        LastConfiguredClientId = clientId;
        if (ConfigureClientHandler is not null)
            return await ConfigureClientHandler(clientId, cancellationToken)
                .ConfigureAwait(false);
        Configured = true;
        Connected = false;
        return new SpotifyConfigurationSummary(
            true, SpotifyApplicationContract.ExactRedirectUri);
    }

    public ValueTask<SpotifyConfigurationSummary> GetConfigurationAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ConfigurationCalls++;
        if (ConfigurationError is not null)
            return ValueTask.FromException<SpotifyConfigurationSummary>(ConfigurationError);
        return ValueTask.FromResult(new SpotifyConfigurationSummary(
            Configured, SpotifyApplicationContract.ExactRedirectUri));
    }

    public ValueTask<SpotifyAuthorizationSummary> GetAuthorizationAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var state = !Configured ? SpotifyAuthorizationState.Unconfigured :
            Connected ? SpotifyAuthorizationState.Connected :
            SpotifyAuthorizationState.Disconnected;
        return ValueTask.FromResult(new SpotifyAuthorizationSummary(
            state, [], Connected ?
            [SpotifyAuthorizationScope.PlaybackStateRead,
             SpotifyAuthorizationScope.PlaybackStateControl] : [], null, AccountPartition));
    }

    public ValueTask<SpotifyAuthorizationSummary> DisconnectAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Connected = false;
        return ValueTask.FromResult(new SpotifyAuthorizationSummary(
            SpotifyAuthorizationState.Disconnected, [], [], null));
    }

    public async ValueTask<SpotifyPlaybackSummary> GetPlaybackAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlaybackCalls++;
        return PlaybackHandler is null
            ? Playback
            : await PlaybackHandler(cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<SpotifyQueueSummary> GetQueueAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        QueueCalls++;
        if (QueueError is not null)
            return ValueTask.FromException<SpotifyQueueSummary>(QueueError);
        return QueueHandler is null ? ValueTask.FromResult(Queue) : QueueHandler(cancellationToken);
    }

    public async ValueTask<SpotifyPlaylistPageSummary> GetPlaylistsAsync(
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlaylistCalls++;
        LastPlaylistLimit = limit;
        var source = PlaylistCompletion is null
            ? Playlists
            : IgnorePlaylistCancellation
                ? await PlaylistCompletion.Task.ConfigureAwait(false)
                : await PlaylistCompletion.Task.WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
        return source with
        {
            Items = source.Items.Skip(offset).Take(limit).ToArray(),
            Offset = offset,
            Limit = limit,
        };
    }

    public ValueTask<SpotifyPlaylistSummary> GetPlaylistAsync(
        string playlistId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlaylistMetadataCalls++;
        var playlist = Playlists.Items.FirstOrDefault(item =>
            string.Equals(item.PlaylistId, playlistId, StringComparison.Ordinal));
        return playlist is null
            ? ValueTask.FromException<SpotifyPlaylistSummary>(
                new SpotifyApplicationException(
                    "spotify_not_found", "Spotify could not find this playlist"))
            : ValueTask.FromResult(playlist);
    }

    public async ValueTask<SpotifyPlaylistItemsPageSummary> GetPlaylistItemsAsync(
        string playlistId,
        int offset,
        int limit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PlaylistDetailCalls++;
        var request = new SpotifyPlaylistItemsRequest(playlistId, offset, limit);
        PlaylistDetailRequests.Add(request);
        if (PlaylistDetailError is not null) throw PlaylistDetailError;
        var detail = PlaylistDetailHandler is not null
            ? await PlaylistDetailHandler(request, cancellationToken).ConfigureAwait(false)
            : PlaylistDetailCompletion is not null
                ? IgnorePlaylistDetailCancellation
                    ? await PlaylistDetailCompletion.Task.ConfigureAwait(false)
                    : await PlaylistDetailCompletion.Task.WaitAsync(cancellationToken)
                        .ConfigureAwait(false)
                : PlaylistDetail;
        return detail with
        {
            Items = detail.Items.Skip(offset).Take(limit).ToArray(),
            Offset = offset,
            Limit = limit,
        };
    }

    public ValueTask<SpotifyDevicesSummary> GetDevicesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DeviceCalls++;
        return ValueTask.FromResult(Devices);
    }

    public ValueTask TransferPlaybackAsync(
        string deviceId,
        bool continuePlaying,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TransferredDevices.Add(deviceId);
        return ValueTask.CompletedTask;
    }

    public ValueTask StartPlaybackAsync(
        StartSpotifyPlaybackRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (StartPlaybackError is not null) throw StartPlaybackError;
        StartedPlayback.Add(request);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<SpotifyLocalPlaybackSummary> GetLocalPlaybackAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LocalPlaybackCalls++;
        return LocalPlaybackHandler is null
            ? LocalPlayback
            : await LocalPlaybackHandler(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<SpotifyLocalPlaybackSummary> ControlLocalPlaybackAsync(
        SpotifyLocalPlaybackCommand request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LocalCommands.Add(request);
        LocalPlayback = LocalControlHandler is not null
            ? await LocalControlHandler(request, cancellationToken).ConfigureAwait(false)
            : LocalControlResult ??
            (request.Operation == SpotifyLocalPlaybackOperation.Stop
                ? LocalPlayback with { State = SpotifyLocalPlaybackState.Disabled }
                : LocalPlayback with { State = SpotifyLocalPlaybackState.Active });
        return LocalPlayback;
    }

    public ValueTask AddToQueueAsync(
        string uri,
        string? deviceId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        QueuedUris.Add(uri);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static SpotifyHarness Ready(long capturedAt = 0, long progress = 45_000) => new()
    {
        Configured = true,
        Connected = true,
        Playback = PlaybackSnapshot(capturedAt, progress),
    };

    public async ValueTask<SpotifyAuthorizationSummary> ConnectAsync(
        IReadOnlyCollection<SpotifyAuthorizationScope> requestedScopes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ConnectCalls++;
        LastScopes = requestedScopes.ToArray();
        ConnectCancellationToken = cancellationToken;
        if (ConnectCompletion is not null)
        {
            var result = await ConnectCompletion.Task.WaitAsync(cancellationToken);
            Connected = result.State == SpotifyAuthorizationState.Connected;
            return result;
        }
        Connected = true;
        return new SpotifyAuthorizationSummary(
            SpotifyAuthorizationState.Connected, requestedScopes.ToArray(),
            requestedScopes.ToArray(), "Connected");
    }

    public async ValueTask ControlPlaybackAsync(
        SpotifyPlaybackCommand request, CancellationToken cancellationToken)
    {
        Commands.Add(request);
        if (ControlError is not null) throw ControlError;
        if (ControlWait is not null) await ControlWait.WaitAsync(cancellationToken);
        Playback = request.Operation switch
        {
            SpotifyPlaybackOperation.SetVolume => Playback with { VolumePercent = request.VolumePercent },
            SpotifyPlaybackOperation.Play => Playback with { IsPlaying = true },
            SpotifyPlaybackOperation.Pause => Playback with { IsPlaying = false },
            SpotifyPlaybackOperation.SetShuffle => Playback with
                { ShuffleState = request.Enabled!.Value },
            SpotifyPlaybackOperation.SetRepeat => Playback with
                { RepeatState = request.RepeatState!.Value },
            SpotifyPlaybackOperation.Seek => Playback with
                { ProgressMilliseconds = request.PositionMilliseconds!.Value },
            _ => Playback,
        };
    }

    private static SpotifyPlaybackSummary PlaybackSnapshot(
        long capturedAt = 0, long progress = 45_000) => new(
        true, true, progress, 240_000, capturedAt,
        SpotifyRepeatState.Off, false,
        new SpotifyPlaybackItemSummary(
            SpotifyPlaybackItemType.Track, "Small Hours", "Northern Lines",
            "Night Drive", "https://i.scdn.co/image/example", "spotify:track:test"),
        new SpotifyPlaybackDisallowedActions(
            false, false, false, false, false, false, false, false),
        "Spotify");
}

file sealed record SpotifyDiagnosticObservation(
    string Boundary,
    string Code,
    long Operation,
    long Generation,
    long ElapsedMilliseconds);

internal sealed class SpotifyPresentationHandleFixture : Widget
{
    internal static IndexedCollectionElement Discovered(string id, bool grid = false)
    {
        var fixture = new SpotifyPresentationHandleFixture();
        var source = fixture.CreateDiscoveredCollection<int, string>("fixture-source", 0, new()
        {
            LoadNext = (_, _, _, _) => ValueTask.FromResult(new WidgetDiscoveredPage<string>([], null)),
            ItemKey = value => new(value), RenderItem = (_, value, context) => UI.Button(value, "open", context.Id("row")),
            OnAction = (_, _, _, _) => ValueTask.CompletedTask,
        });
        return grid ? UI.CollectionGrid(id, source, 280, 82, "Fixture playlists", 3) : UI.CollectionList(id, source, 82, "Fixture tracks");
    }
    internal SpotifyPresentationHandleFixture()
    {
        Compact = CreatePinnedLayoutHandle(
            SpotifyPresentation.CompactPinnedLayoutId,
            SpotifyPresentation.CompactPinnedLayoutName,
            SpotifyPresentation.CompactPinnedSurface,
            activeInputScopeId: SpotifyPresentation.CompactPinnedScope);
        UpNext = CreatePinnedLayoutHandle(
            SpotifyPresentation.UpNextPinnedLayoutId,
            SpotifyPresentation.UpNextPinnedLayoutName,
            SpotifyPresentation.UpNextPinnedSurface,
            activeInputScopeId: SpotifyPresentation.UpNextPinnedScope);
    }

    internal PinnedLayoutHandle Compact { get; }
    internal PinnedLayoutHandle UpNext { get; }

    public override WidgetView Render() => new(UI.Text("Fixture", "fixture.root"));
}

file sealed class RecordingSpotifyDiagnostics : ISpotifyRuntimeDiagnostics
{
    private readonly object _gate = new();
    private readonly List<SpotifyDiagnosticObservation> _observations = [];
    private readonly List<string> _encodedLines = [];

    public void Record(
        string boundary,
        string code,
        long operation = 0,
        long generation = 0,
        long elapsedMilliseconds = 0)
    {
        if (!SpotifyRuntimeDiagnostics.TryEncode(
                new DateTimeOffset(2026, 8, 24, 0, 0, 0, TimeSpan.Zero),
                boundary, code, operation, generation, elapsedMilliseconds,
                out var line))
            return;
        lock (_gate)
        {
            _observations.Add(new(
                boundary, code, operation, generation, elapsedMilliseconds));
            _encodedLines.Add(line);
        }
    }

    public bool Contains(string boundary, string code, long operation)
    {
        lock (_gate) return _observations.Any(item =>
            item.Boundary == boundary && item.Code == code && item.Operation == operation);
    }

    public bool ContainsAny(string boundary, string code)
    {
        lock (_gate) return _observations.Any(item =>
            item.Boundary == boundary && item.Code == code);
    }

    public IReadOnlyList<SpotifyDiagnosticObservation> ForOperation(long operation)
    {
        lock (_gate) return _observations
            .Where(item => item.Operation == operation)
            .ToArray();
    }

    public IReadOnlyList<string> EncodedLines
    {
        get
        {
            lock (_gate) return _encodedLines.ToArray();
        }
    }
}

file sealed class ManualTimeProvider(DateTimeOffset initial) : TimeProvider
{
    private DateTimeOffset _now = initial;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan duration) => _now += duration;
}

file static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void NotNull(object? value)
    {
        if (value is null) throw new InvalidOperationException("Expected a value.");
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException("Sequences differ.");
    }

    public static void Ordered(
        IReadOnlyList<SpotifyDiagnosticObservation> actual,
        params (string Boundary, string Code)[] expected)
    {
        var index = 0;
        foreach (var item in actual)
        {
            if (index < expected.Length &&
                item.Boundary == expected[index].Boundary &&
                item.Code == expected[index].Code)
                index++;
        }
        if (index != expected.Length)
            throw new InvalidOperationException(
                $"Expected diagnostic {expected[index].Boundary}:{expected[index].Code} " +
                $"at ordered position {index}.");
    }
}
