using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using WidgetRail.FirstPartyWidgets.Settings;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.PlatformSettings.BrowserExtensions;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetStyling;

if (args is ["--measure-settings-navigation"])
{
    // Measure from the widget action through the first usable page snapshot.
    // This deliberately excludes worker IPC, native realization and animation.
    foreach (var delay in new[] { 0, 120 })
    {
        var cold = new List<double>();
        var warm = new List<double>();
        var reads = 0;
        for (var iteration = -1; iteration < 12; iteration++)
        {
            using var temp = new TemporaryDirectory();
            var service = new NavigationLatencyDiagnostics(delay);
            var widget = new SettingsWidget(Store(temp.Path), diagnostics: service);
            await widget.InitializeAsync(default);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
            await Action(widget, "open.about");
            while (Nodes(Snapshot(widget).Root).Any(n => n.Id == "settings.loading.indicator"))
            {
                if (timer.ElapsedMilliseconds > 3000) throw new TimeoutException("About did not render");
                await Task.Delay(1);
            }
            Assert.Equal(SettingsPage.About, widget.CurrentPage);
            if (iteration >= 0) cold.Add(timer.Elapsed.TotalMilliseconds);
            await widget.InitializationTask;
            await Action(widget, "back");
            for (var nav = 0; nav < 3; nav++)
            {
                timer.Restart();
                await Action(widget, "open.appearance");
                Assert.True(Nodes(Snapshot(widget).Root).Any(node => node.Id == "appearance.acrylic-effects"), "Appearance missing");
                if (iteration >= 0) warm.Add(timer.Elapsed.TotalMilliseconds);
                await Action(widget, "back");
            }
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
            if (iteration >= 0) reads += service.DisplayReads;
        }
        static string Summary(List<double> samples)
        {
            samples.Sort();
            return $"n={samples.Count} p50={samples[samples.Count/2]:F2}ms p95={samples[(int)Math.Ceiling(samples.Count * 0.95)-1]:F2}ms";
        }
        Console.WriteLine($"Injected read delay={delay}ms, cold About {Summary(cold)}, warm Appearance {Summary(warm)}, display requests={reads}");
    }
    return 0;
}

if (args is ["--export-renderer-fixture", var rendererFixturePath])
{
    await ExportRendererFixture(rendererFixturePath);
    return 0;
}

if (args is ["--export-update-fixtures", var updateFixtureDirectory])
{
    await AppUpdateScenarios.ExportAsync(updateFixtureDirectory, ExportRendererSnapshot);
    return 0;
}

if (args is ["--export-settings-home-fixtures", var homeFixtureDirectory])
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    await Activate(widget);
    foreach (var theme in new[] { "mono-ink", "mineral-light", "velvet-dusk" })
        await ExportRendererSnapshotForTheme(Snapshot(widget), Path.Combine(homeFixtureDirectory, "home-" + theme + ".json"), "widgetrail.builtin." + theme);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
    return 0;
}

if (args is ["--export-settings-layout-fixtures", var settingsFixtureDirectory])
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    await Activate(widget);
    foreach (var (name, action) in new[] { ("home", "back"), ("appearance", "open.appearance"),
        ("general", "open.overlay"), ("accessibility", "open.accessibility"), ("controllers", "open.controllers"), ("exclusive", "open.controller-help"), ("about", "open.about") })
    {
        await Action(widget, action);
        await ExportRendererSnapshot(Snapshot(widget), Path.Combine(settingsFixtureDirectory, name + ".json"));
    }
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(catalogRoot, "dev.example.library", "dev.publisher.example", "A library widget with a deliberately long name",
        [PlatformCapabilities.AudioSessionsReadV1], []);
    WriteInstalledWidget(catalogRoot, "dev.example.music", "dev.publisher.example", "Music", [], []);
    var installed = CreateWithPermissions(temp.Path, catalogRoot, new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(installed);
    await Action(installed, "open.installed-widgets");
    await ExportRendererSnapshot(Snapshot(installed), Path.Combine(settingsFixtureDirectory, "widgets.json"));
    await Action(installed, "installed.select.1");
    await ExportRendererSnapshot(Snapshot(installed), Path.Combine(settingsFixtureDirectory, "widget-details.json"));
    await installed.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
    return 0;
}

var tests = new (string Name, Func<Task> Run)[]
{
    ("Extensions use dedicated pages with shared policy and host-owned mutations", ExtensionPages),
    ("App updates install directly and preserve bounded readable notes and busy focus", AppUpdateScenarios.ControllerFlow),
    ("Marketplace download review is controller-native and full access requires confirmation", MarketplaceScenarios.ControllerFlow),
    ("Diagnostics export stays focusable and retains its saved location", DiagnosticsExportScenarios.ExportRetainsFocusAndResult),
    ("Installed rows separate visible fields and preserve one action", StructuredInstalledRows),
    ("Installed widget filters keep stable return keys and retire stale row input", InstalledListFilters),
    ("Maximum installed inventory remains virtualized and bounded", InstalledListBounds),
    ("Settings pages have distinct ownership and valid focus paths", SettingsUsabilityScenarios.PagesHaveConsistentOwnershipAndFocus),
    ("Explicit preference choices are idempotent", SettingsUsabilityScenarios.ExplicitChoicesAreIdempotent),
    ("Settings labels remain data rather than layout instructions", SettingsUsabilityScenarios.LabelsDoNotDetermineFieldStructure),
    ("Shared setting rows retain control authority and accessible values", SettingsUsabilityScenarios.SettingRowKeepsControlSemantics),
    ("Host-selected Settings profile persists real actions and reloads the matching theme manager", HostSelectedSettingsProfile),
    ("Acrylic effects toggles independently and remains on Appearance", AcrylicPreference),
    ("Animation controls persist each preset and independent dialog preference", AnimationPreferences),
    ("Capture confirmation reset restores all widget and capture kinds without changing appearance", RestoreCaptureConfirmations),
    ("Package completion produces one themed expiring toast without navigation", SettingsToastScenarios.PackageCompletionUsesToast),
    ("Startup setting preserves focus and gates mutations", StartupSettingsScenarios.Run),
    ("Settings toast replaces feedback expires and retires without taking focus", SettingsToastScenarios.ExpiryAndReplacement),
    ("Controllers page separates input behavior and prerequisite status", ControllerSettingsScenarios.LayoutAndGates),
    ("Host features hide unsupported controller behaviors and reject stale actions", ControllerSettingsScenarios.HostFeatures),
    ("Release controller recovery preserves preferences and rejects stale actions", ControllerSettingsScenarios.ReleaseRecovery),
    ("Controller output respects compatibility and defers a running change", ControllerSettingsScenarios.OutputSelection),
    ("Controller actions gate enable preserve disable and retry recovery", ControllerSettingsScenarios.ActionsAndRecovery),
    ("Keyboard shortcut editing remains host-owned and reloads the committed choice", ControllerSettingsScenarios.F1ShortcutPreference),
    ("Root keeps widget permissions inside Installed Widgets", RootCategories),
    ("Home secondary actions follow the destination cards without stealing focus", HeaderActions),
    ("Repeated selection stays available for the next value and rechecks external writes", ReselectCurrentAnimation),
    ("Delayed page status cannot delay Back or replace a newer display", LatePageStatus),
    ("Initialization publishes loading before slow dependencies complete", LoadingBeforeReady),
    ("Slow notification polling leaves navigation responsive", NavigationDuringNotification),
    ("Display context is reused during navigation and revalidated on writes", NavigationDisplayReads),
    ("Allow all grants only one widget's displayed declarations atomically", AllowAllPermissions),
    ("Settings cannot be disabled through its UI or saved preferences", SettingsCannotBeDisabled),
    ("Settings intents open exact installed and bundled widget pages without changing consent", SettingsIntents),
    ("Settings intent acknowledges navigation before optional detail inspection", SettingsIntentSlowInspection),
    ("Cold Settings intent loading is cancelable and newer navigation wins", SettingsIntentColdNavigation),
    ("Snapshot presentation is repeatable", SettingsPolicyScenarios.PresentationIsRepeatable),
    ("Navigation and preference policies are closed", SettingsPolicyScenarios.NavigationAndPreferencePoliciesAreClosed),
    ("Preference persistence owns valid and recovery writes", SettingsPolicyScenarios.PreferencePersistenceOwnsWrites),
    ("Authority recovery selection is exact-token bound", SettingsPolicyScenarios.AuthorityRecoverySelectionIsExact),
    ("Installed policy removes stale selection", SettingsPolicyScenarios.InstalledPolicyRemovesStaleSelection),
    ("Permission policy binds authority and revocation", SettingsPolicyScenarios.PermissionPolicyBindsAuthorityAndRevocation),
    ("Section presenters are repeatable and busy-safe", SettingsPolicyScenarios.SectionPresentersAreRepeatableAndBusySafe),
    ("Cancelled section refresh preserves committed state", SettingsPolicyScenarios.CancelledSectionRefreshPreservesCommittedState),
    ("Settings uses a bounded controller-scroll surface", ControllerScrollSurface),
    ("Nested pages own scoped B navigation", NestedScopesAndBack),
    ("Retired game-source actions cannot navigate or mutate Settings", GameSourceActionsAreRetired),
    ("Settings composites expose controller semantics", CompositeControls),
    ("Visual accessibility preferences persist through a nested controller scope", VisualAccessibilityPersistence),
    ("Display sizing follows explicit host context and rejects stale display actions", DisplaySizingContext),
    ("Scale and opacity actions persist within bounds", BoundedPersistence),
    ("Theme picker scrolls every valid and invalid package", ThemePickerScroll),
    ("Theme selection atomically pins ID and version", ThemeSelection),
    ("Theme rows distinguish versions and confirm exact inactive removal", ThemeVersionManagement),
    ("Reset requires confirmation and restores defaults", ResetConfirmation),
    ("Malformed settings recover through safe defaults", InvalidSettingsRecovery),
    ("Saving exposes busy and completion feedback", BusyFeedback),
    ("Diagnostics report invalid theme packages", InvalidThemeDiagnostics),
    ("Runtime diagnostics expose bounded failures and refresh recovery", RuntimeDiagnosticsRecovery),
    ("Authority recovery diagnostics are deterministic accessible and exact", AuthorityRecoveryDiagnostics),
    ("Authority recovery retry handles every closed typed result", AuthorityRecoveryResults),
    ("Authority recovery cancellation clears busy state without another request", AuthorityRecoveryCancellation),
    ("Activation reloads once per visible lifetime without polling", ActivationLifecycle),
    ("Settings retries only transient catalog and registry readiness", ReadinessRetryIsBoundedAndClassified),
    ("Focus IDs remain stable at setting bounds", StableBoundFocus),
    ("Installed widgets use virtualized filters and explicit review", InstalledWidgetReview),
    ("Full-trust installed applications disclose authority before enabling", FullTrustInstalledWidgetReview),
    ("Local widget installation is an exact host-owned action with feature-triggered permissions", LocalWidgetInstallationAction),
    ("Selected widget local data requires exact confirmation and stays document blind", InstalledWidgetLocalDataClear),
    ("Enabled widget uninstall confirms before disabling and preserves unrelated files", EnabledWidgetUninstall),
    ("Update file flow binds target and reviews the newly selected version", WidgetUpdateReviewFlow),
    ("Technical details expose one rollback action and reject obsolete version actions", CompactVersionManagement),
    ("Disabled Community uninstall confirms exact package and declares data removal", InstalledWidgetPackageUninstall),
    ("Uninstall timeout and cancellation reconcile without replay or false failure", UncertainUninstallOutcome),
    ("Built-in widgets remain available and can be disabled without removing files", BuiltInWidgetInventory),
    ("Bundled Marketplace technical details show its declared idle unloading policy", MarketplaceResidencyDetails),
    ("Installed copies cannot shadow built-in widget management", InstalledBuiltInCopy),
    ("Installed widget enable and disable update catalog state", InstalledWidgetToggle),
    ("Installed widget versions support controller rollback while disabled", InstalledWidgetVersionRollback),
    ("Installed version changes immediately refresh permission authority", InstalledVersionRefreshesPermissions),
    ("Malformed installed widget catalogs fail closed", InstalledWidgetCatalogFailure),
    ("Over-limit catalogs expose confirmed inactive-version recovery", InstalledWidgetCatalogRecovery),
    ("Version-limit faults retain last-good inventory and recover on Retry", InstalledWidgetVersionLimitRetry),
    ("Installed widget review reloads only on activation", InstalledWidgetActivationReload),
    ("Incompatible installed widgets cannot be enabled", IncompatibleInstalledWidget),
    ("Permissions use nested controller-scroll scopes and B-only Back", PermissionScopesAreScrollable),
    ("Permission screens explain declarations consent enforcement and Windows access", PermissionModelIsClear),
    ("App-library copy separates opaque catalog read from exact launch", AppLibraryPermissionCopy),
    ("Community service permissions explain exact loopback and write-only secrets", CommunityServicePermissionCopy),
    ("Bluetooth permission copy states privacy and radio-control boundaries", BluetoothPermissionCopy),
    ("Capability grant confirms and deny revokes atomically", GrantAndRevoke),
    ("Consent decisions isolate package publisher identities", PublisherIsolation),
    ("Undeclared capabilities and decisions are never actionable", UndeclaredCapabilitiesAreHidden),
    ("Permission diagnostics are bounded sanitized and controller reachable", PermissionDiagnosticsAreBounded),
    ("Truncated permission catalogs suppress inactive-decision classification", TruncatedPermissionCatalogSuppressesClassification),
    ("Malformed catalog and consent fail closed with diagnostics", MalformedPermissionStateFailsClosed),
    ("Retired consent migrates without blocking current permission review", RetiredConsentMigration),
    ("Permission catalog reloads only on activation", PermissionActivationReload),
    ("Bundled first-party capability manifests join permission review", BundledPermissionsAreDiscovered),
    ("First-party packages are never auto-granted", FirstPartyIsNotAutoGranted),
    ("Explicit refresh reloads themes catalog and permissions while visible", ExplicitRefresh),
    ("Widget detail actions stay consistent and distinguish unavailable controls across themes", WidgetDetailActionThemes),
    ("Manifest and default WRSS validate", ShippedAssetsValidate),
};

if (args is ["--test", var exactName])
{
    tests = tests.Where(test => test.Name == exactName).ToArray();
    if (tests.Length == 0) { Console.Error.WriteLine($"Unknown Settings test: {exactName}"); return 2; }
}
else if (args.Length != 0)
{
    Console.Error.WriteLine("Usage: SettingsWidget.Tests [--test <exact-name>]");
    return 2;
}

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failures.Add($"FAIL {test.Name}: {exception.Message}");
        Console.Error.WriteLine(failures[^1]);
        Console.Error.WriteLine(exception);
    }
}
Console.WriteLine($"{tests.Length - failures.Count}/{tests.Length} tests passed.");
return failures.Count == 0 ? 0 : 1;

static async Task HostSelectedSettingsProfile()
{
    using var temp = new TemporaryDirectory();
    var activeRoot = Path.Combine(temp.Path, "active profile");
    var neighbor = Store(Path.Combine(temp.Path, "other profile"));
    await neighbor.ReplaceAsync(PlatformSettingsDocument.Default with
    { Appearance = AppearanceSettings.Default with { WidgetAnimationSpeed = 2 } });
    var store = WidgetRail.FirstPartyWidgets.Settings.Worker.SettingsWorkerProfile.CreateStore(
        ["--settings-root", activeRoot, "--installed-widget-catalog-root", Path.Combine(temp.Path, "catalog")]);
    Assert.Equal(Path.GetFullPath(activeRoot), store.Paths.RootDirectory);
    using var themes = new ThemeManager(new PlatformSettingsStore(new(activeRoot)), new ThemeCatalog(new(activeRoot)));
    var before = await themes.ReloadAsync();
    var widget = new SettingsWidget(store: store, diagnostics: new SizingDiagnostics());
    try
    {
        await Activate(widget);
        await Action(widget, "open.overlay");
        await Action(widget, "section-animation.paging");
        await Action(widget, "widget-animation-speed.decrease");
        await Action(widget, "open.controllers");
        await Action(widget, "controllers.open-shortcut.toggle");
        await Action(widget, "controllers.hold-scroll.toggle");
        var saved = await new PlatformSettingsStore(new(activeRoot)).LoadAsync();
        Assert.Equal(WidgetSectionAnimation.Paging, saved.Appearance.SectionAnimation);
        Assert.Equal(0.75d, saved.Appearance.WidgetAnimationSpeed);
        Assert.Equal(ControllerOpenShortcut.Guide, saved.Controllers.OpenShortcut);
        Assert.Equal(true, saved.Controllers.HoldDpadToScroll);
        var refreshed = await themes.ReloadAsync();
        Assert.True(refreshed.Published && refreshed.Current.Revision > before.Current.Revision,
            "The host theme manager must publish settings saved by its Settings worker.");
        Assert.Equal(saved.Appearance.SectionAnimation, refreshed.Current.Appearance.SectionAnimation);
        Assert.Equal(saved.Appearance.WidgetAnimationSpeed, refreshed.Current.Appearance.WidgetAnimationSpeed);
        Assert.Equal(2d, (await neighbor.LoadAsync()).Appearance.WidgetAnimationSpeed);
    }
    finally { await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, CancellationToken.None); }
    foreach (var arguments in new string[][]
    {
        ["--settings-root"], ["--settings-root", "--other"], ["--settings-root", "relative-profile"],
        ["--settings-root", activeRoot, "--settings-root", activeRoot],
    })
    {
        var refused = false;
        try { WidgetRail.FirstPartyWidgets.Settings.Worker.SettingsWorkerProfile.CreateStore(arguments); }
        catch (ArgumentException) { refused = true; }
        Assert.True(refused, "Malformed explicit profiles must not fall back to the user's default profile.");
    }
}

static async Task ExtensionPages()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    var entry = new ExtensionEntry(Guid.NewGuid().ToString("N"), "fixture", new("Fixture", "1", 3, null, "options.html", [], []), "v1", true,
        new() { ["persistent-second"] = ExtensionOverride.Off }, new());
    var catalog = new ExtensionCatalog([new("persistent-first", "first", "First · default", false), new("persistent-second", "second", "Second · default", false)], [entry]);
    var path = BrowserExtensionCatalogFile.PathFor(temp.Path);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await File.WriteAllTextAsync(path, JsonSerializer.Serialize(catalog, ExtensionJsonContext.Default.ExtensionCatalog));
    await Action(widget, "open.extensions");
    var view = Snapshot(widget);
    Assert.Equal("extensions.library", view.ActiveInputScopeId); Assert.Valid(view);
    Assert.True(Nodes(view.Root).Any(n => n.ActionId == "extensions.open." + entry.Slot), "Library entry missing");
    await Action(widget, "extensions.open." + entry.Slot);
    view = Snapshot(widget); Assert.Equal("extensions.details", view.ActiveInputScopeId); Assert.Valid(view);
    Assert.Equal("extensions.default", view.InitialFocusId);
    Assert.True(Nodes(view.Root).Any(n => n.Id == "extensions.override.persistent-second"), "Profile override missing");
    Assert.True(!Nodes(view.Root).Any(n => n.ActionId?.StartsWith("host.extensions.options.", StringComparison.Ordinal) == true), "Settings must not offer cross-widget extension options");
    var prior = await File.ReadAllTextAsync(path);
    await Action(widget, "host.extensions.default." + entry.Slot + ".off");
    Assert.True(Nodes(Snapshot(widget).Root).Any(n => n.Id == "extensions.progress"), "Native change should show busy state");
    Assert.Equal(prior, await File.ReadAllTextAsync(path));
    await Action(widget, "extensions.refresh");
    Assert.True(!Nodes(Snapshot(widget).Root).Any(n => n.Id == "extensions.progress"), "Refresh should clear busy state");
    await Action(widget, "back"); Assert.Equal("extensions.library", Snapshot(widget).ActiveInputScopeId);
}

static Task RootCategories()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    var snapshot = Snapshot(widget);
    Assert.Equal("settings-root", snapshot.ActiveInputScopeId);
    Assert.Equal("category.overlay", snapshot.InitialFocusId);
    Assert.SequenceEqual(
        ["category.overlay", "category.appearance", "category.accessibility", "category.controllers", "category.installed-widgets", "category.extensions", "category.diagnostics", "settings.introduction"],
        Nodes(snapshot.Root).Where(node => node.Kind == ViewNodeKind.ActionSurface).Select(node => node.Id));
    Assert.SequenceEqual(["settings.restart", "settings.restart-silently", "settings.quit"],
        Buttons(Nodes(snapshot.Root).Single(node => node.Id == "settings.home.utilities")).Select(button => button.Id));
    var introduction = Nodes(snapshot.Root).Single(node => node.Id == "settings.introduction");
    Assert.Equal("Introduction", Nodes(introduction).Single(node => node.Id == "settings.introduction.title").Text);
    Assert.True(Nodes(snapshot.Root).Single(node => node.Id == "settings.category-grid").Children.Last().Id == introduction.Id,
        "Introduction should be the final category card alongside About and Appearance.");
    Assert.True(!Buttons(Nodes(snapshot.Root).Single(node => node.Id == "settings.home.utilities")).Any(button => button.Id == introduction.Id),
        "Introduction should not be a small footer action.");
    foreach (var card in Nodes(snapshot.Root).Where(node => node.Kind == ViewNodeKind.ActionSurface))
    {
        Assert.True(Nodes(card).Any(node => node.Kind == ViewNodeKind.Icon && node.PackageIcon is not null),
            "A home destination is missing its themed vector icon.");
        Assert.True(Nodes(card).Any(node => node.Id == card.Id + ".description" && !string.IsNullOrWhiteSpace(node.Text)),
            "A home destination is missing its description.");
    }
    Assert.True(!Nodes(snapshot.Root).Any(node => node.Text?.Contains("widgetrail.builtin.", StringComparison.Ordinal) == true),
        "Home copy leaked an internal theme identifier.");
    Assert.Valid(snapshot);
    return Task.CompletedTask;
}

static async Task HeaderActions()
{
    using var temp = new TemporaryDirectory();
    var service = new InitializationDiagnostics();
    service.Release.TrySetResult(PlatformDiagnosticsSnapshot.Unavailable());
    var widget = new SettingsWidget(Store(temp.Path), diagnostics: service);
    await Activate(widget);
    var view = Snapshot(widget);
    Assert.Equal("category.overlay", view.InitialFocusId);
    Assert.Equal("application.quit", Button(view.Root, "settings.quit").ActionId);
    Assert.Equal("application.restart", Button(view.Root, "settings.restart").ActionId);
    Assert.Equal("application.restart-silently", Button(view.Root, "settings.restart-silently").ActionId);
    Assert.True(!Buttons(Nodes(view.Root).Single(node => node.Id == "settings.header")).Any(),
        "Home utility actions are still competing with the header.");
    Assert.True(Button(view.Root, "settings.restart").Focus?.Down is null,
        "The footer should not wrap Down back to the top category.");
    Assert.True(Nodes(view.Root).Single(node => node.Id == "category.appearance").Focus?.Up is null,
        "Home category should not point Up to the footer.");
    Assert.True(!Nodes(view.Root).Any(node => node.Id == "settings.toast.message" && node.Text == "Ready"), "Ready subheader remained.");
    await Action(widget, "application.restart");
    Assert.SequenceEqual([true], service.Requests);
    Assert.Valid(view);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
}

static async Task NavigationDuringNotification()
{
    using var temp = new TemporaryDirectory();
    var service = new DelayedPackagePoll();
    var widget = new SettingsWidget(Store(temp.Path), diagnostics: service);
    await Activate(widget);
    try
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var pending = widget.ReadPackageNotificationAsync(stop.Token);
        await service.Entered.Task.WaitAsync(stop.Token);
        await Action(widget, "open.about").AsTask().WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(SettingsPage.About, widget.CurrentPage);
        await Action(widget, "back").AsTask().WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(SettingsPage.Root, widget.CurrentPage);
        service.Release.TrySetResult();
        await pending;
    }
    finally
    {
        service.Release.TrySetResult();
        await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
    }
}

static async Task LatePageStatus()
{
    using var temp = new TemporaryDirectory();
    var provider = new PausedDisplay();
    var widget = new SettingsWidget(Store(temp.Path), diagnostics: provider);
    await Activate(widget);
    try
    {
        await Action(widget, "open.appearance");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var pending = widget.RefreshPageStatusAsync(stop.Token);
        await provider.Entered.Task.WaitAsync(stop.Token);
        await Action(widget, "back").AsTask().WaitAsync(TimeSpan.FromMilliseconds(500));
        await Action(widget, "open.appearance");
        await widget.RefreshPageStatusAsync(stop.Token);
        provider.Resume.TrySetResult();
        await pending;
        Assert.Contains("Current display", Text(Snapshot(widget).Root, "settings.display").Text!);
    }
    finally
    {
        provider.Resume.TrySetResult();
        await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
    }
}

static async Task NavigationDisplayReads()
{
    using var temp = new TemporaryDirectory();
    var service = new NavigationLatencyDiagnostics(0);
    var widget = new SettingsWidget(Store(temp.Path), diagnostics: service);
    await Activate(widget);
    foreach (var page in new[] { "open.overlay", "open.appearance", "open.accessibility", "open.appearance" })
    {
        await Action(widget, page);
        await Action(widget, "back");
    }
    Assert.Equal(1, service.DisplayReads);
    await Action(widget, "open.appearance");
    await Action(widget, "interface.increase");
    Assert.Equal(2, service.DisplayReads);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
}

static async Task LoadingBeforeReady()
{
    using var temp = new TemporaryDirectory();
    var service = new InitializationDiagnostics();
    var widget = new SettingsWidget(Store(temp.Path), diagnostics: service);
    await widget.InitializeAsync(default);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default).AsTask().WaitAsync(TimeSpan.FromSeconds(2));
    await service.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
    var loading = Snapshot(widget);
    Assert.True(!Nodes(loading.Root).Any(node => node.Id == "settings.loading.indicator"), "Home should not wait behind initialization.");
    Assert.Equal("settings-root", loading.ActiveInputScopeId);
    Assert.True(Nodes(loading.Root).Count(node => node.Kind == ViewNodeKind.ActionSurface && node.IsBusy != true) == 8, "Home categories must remain usable while loading.");
    Assert.True(!Nodes(loading.Root).Any(node => node.Id is "settings.home.subtitle" or "settings.toast"), "Loading home should have neither a subtitle nor a duplicate loading toast.");
    Assert.SequenceEqual(["settings.restart", "settings.restart-silently", "settings.quit"], Buttons(loading.Root).Select(node => node.Id));
    Assert.True(Buttons(loading.Root).All(node => node.IsBusy != true), "Application controls must remain usable during loading.");
    await Action(widget, "open.about");
    Assert.True(Nodes(Snapshot(widget).Root).Any(node => node.Id == "about.version"), "Static page waited for diagnostics");
    await Action(widget, "open.app-updates");
    Assert.Equal(SettingsPage.AppUpdates, widget.CurrentPage);
    await Action(widget, "back");
    await Action(widget, "back");
    Assert.Equal(SettingsPage.Root, widget.CurrentPage);
    await Action(widget, "open.appearance");
    var section = Snapshot(widget);
    Assert.True(!widget.InitializationTask.IsCompleted && Nodes(section.Root).Any(node =>
        node.Id == "appearance.acrylic-effects" && node.IsBusy != true), "Local preferences waited for unrelated diagnostics.");
    await Action(widget, "acrylic-effects.toggle").AsTask().WaitAsync(TimeSpan.FromSeconds(1));
    Assert.Equal(false, (await Store(temp.Path).LoadAsync()).Appearance.AcrylicEffects);
    await Action(widget, "back");
    Assert.Equal("settings-root", Snapshot(widget).ActiveInputScopeId);
    await Action(widget, "open.controllers");
    var waiting = Snapshot(widget);
    Assert.True(Nodes(waiting.Root).Any(node => node.Id == "settings.loading.indicator"), "Unready section needs a local loading state.");
    Assert.Equal("settings.loading.back", waiting.InitialFocusId);
    Assert.True(!Nodes(waiting.Root).Any(node => node.Kind is ViewNodeKind.Slider or ViewNodeKind.Select),
        "Unready section must not expose default setting values.");
    await Action(widget, "controllers.open-shortcut.toggle");
    await Action(widget, "application.quit");
    await Action(widget, "application.restart");
    Assert.SequenceEqual([false], service.Requests);
    service.Release.TrySetResult(PlatformDiagnosticsSnapshot.Unavailable());
    await widget.InitializationTask;
    Assert.Equal(SettingsPage.Controllers, widget.CurrentPage);
    await Action(widget, "back");
    await Action(widget, "open.appearance");
    Assert.Equal("Off", Nodes(Snapshot(widget).Root).Single(node => node.Id == "appearance.acrylic-effects").Text);
    await Action(widget, "back");
    var ready = Snapshot(widget);
    Assert.Equal("category.overlay", ready.InitialFocusId);
    Assert.Equal(WidgetSurfaceAxisMode.Preferred, ready.Surface?.HeightMode);
    Assert.Equal(loading.Surface, ready.Surface);
    Assert.Equal(loading.Root.Id, ready.Root.Id);
    Assert.Equal(loading.Root.Children[1].Id, ready.Root.Children[1].Id);
    Assert.Equal(loading.Root.Children[1].Transition!.Key, ready.Root.Children[1].Transition!.Key);
    Assert.Equal(WidgetTransitionKind.Page, ready.Root.Children[1].Transition!.Kind);
    Assert.Equal("Settings", Nodes(ready.Root).Single(node => node.Id == "settings.title").Text);
    Assert.True(!Nodes(ready.Root).Any(node => node.Id is "settings.home.subtitle" or "settings.loading.indicator"), "Ready home retained loading content or its removed subtitle.");
    Assert.Valid(loading);
    Assert.Valid(ready);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
}

static async Task AllowAllPermissions()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    WriteInstalledWidget(catalogRoot, "dev.test.all", "dev.publisher.all", "All",
        [PlatformCapabilities.AudioSessionsReadV1], [PlatformCapabilities.NetworkWifiReadV1]);
    WriteInstalledWidget(catalogRoot, "dev.test.other", "dev.publisher.other", "Other",
        [PlatformCapabilities.AudioSessionsReadV1], []);
    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent);
    await Activate(widget);
    await Action(widget, "open.permissions");
    await Action(widget, "permission.select.0");
    var before = await consent.LoadAsync();
    await Action(widget, "capabilities.grant-all");
    var after = await consent.LoadAsync();
    Assert.Equal(before.Revision + 1, after.Revision);
    Assert.Equal(2, after.Entries.Count);
    Assert.True(after.Entries.All(entry => entry.PackageId == "dev.test.all" && entry.Decision == ConsentDecision.Grant),
        "Bulk grant touched another widget or missed a declaration.");
    Assert.True(Button(Snapshot(widget).Root, "capabilities.grant-all").IsDisabled == true, "Completed bulk grant remained active.");
    await Action(widget, "capability.select.0");
    await Action(widget, "capability.deny");
    Assert.Equal(1, (await consent.LoadAsync()).Entries.Count(entry => entry.Decision == ConsentDecision.Grant));
    var priorInvalid = await consent.LoadAsync();
    await Assert.ThrowsAsync<BrokerException>(() => consent.SetDecisionsAsync(
        new("dev.test.all", "publisher", "test"), [PlatformCapabilities.AudioSessionsReadV1, "unsupported.permission"], ConsentDecision.Grant));
    Assert.Equal(priorInvalid.Revision, (await consent.LoadAsync()).Revision);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
}

static async Task SettingsCannotBeDisabled()
{
    using var temp = new TemporaryDirectory();
    var bundledRoot = Path.Combine(temp.Path, "runtime");
    WriteBundledWidget(bundledRoot, "Settings", BuiltInWidgetSettings.SettingsWidgetId,
        "widgetrail.firstparty", "Settings", [], []);
    var store = Store(temp.Path);
    var widget = new SettingsWidget(store, bundledWidgetRoot: bundledRoot);
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.builtin.select.0");
    Assert.True(Button(Snapshot(widget).Root, "installed.details.toggle").IsDisabled == true, "Settings toggle is enabled.");
    await Action(widget, "installed.builtin.toggle");
    Assert.Equal(0, (await store.LoadAsync()).BuiltInWidgets.DisabledIds.Count);
    await Assert.ThrowsAsync<PlatformSettingsException>(() => store.UpdateAsync(current => current with
    {
        BuiltInWidgets = new() { DisabledIds = [BuiltInWidgetSettings.SettingsWidgetId] },
    }));
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
}
static async Task SettingsIntentColdNavigation()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(root, "dev.test.first", "dev.publisher", "First target", [], []);
    WriteInstalledWidget(root, "dev.test.latest", "dev.publisher", "Latest target", [], []);
    var service = new InitializationDiagnostics();
    var widget = CreateWithPermissions(temp.Path, root, new ConsentStore(Path.Combine(temp.Path, "consent")), readinessDiagnostics: service);
    WidgetIntentRequest Request(string id) => WidgetIntentRequest.Create(WidgetIntentContracts.WidgetSettings,
        JsonSerializer.SerializeToElement(new { packageId = id }), WidgetIntentPresentation.OpenWidget);
    await widget.InitializeAsync(default);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
    await service.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
    try
    {
        Assert.Equal(WidgetIntentResult.Accepted, await widget.OnIntentAsync(Request("dev.test.first")).AsTask().WaitAsync(TimeSpan.FromMilliseconds(350)));
        Assert.Equal("intent.destination", Snapshot(widget).ActiveInputScopeId);
        Assert.Valid(Snapshot(widget));
        await Action(widget, "back").AsTask().WaitAsync(TimeSpan.FromMilliseconds(350));
        await widget.IntentNavigationTask;
        Assert.Equal(SettingsPage.Root, widget.CurrentPage);
        await widget.OnIntentAsync(Request("dev.test.first"));
        await widget.OnIntentAsync(Request("dev.test.latest"));
        service.Release.TrySetResult(PlatformDiagnosticsSnapshot.Unavailable());
        await widget.IntentNavigationTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
        Assert.True(Nodes(Snapshot(widget).Root).Any(node => node.Text?.Contains("Latest target") == true), "Superseded intent changed the destination.");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => widget.OnIntentAsync(Request("dev.test.first"), cancelled.Token).AsTask());
        Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    }
    finally
    {
        service.Release.TrySetResult(PlatformDiagnosticsSnapshot.Unavailable());
        await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
    }
}

static async Task SettingsIntentSlowInspection()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(root, "dev.test.slow", "dev.publisher", "Slow target", [], []);
    var service = new SlowIntentInspection();
    var widget = CreateWithPermissions(temp.Path, root, new ConsentStore(Path.Combine(temp.Path, "consent")), diagnostics: service);
    await Activate(widget);
    var request = WidgetIntentRequest.Create(WidgetIntentContracts.WidgetSettings,
        JsonSerializer.SerializeToElement(new { packageId = "dev.test.slow" }), WidgetIntentPresentation.OpenWidget);
    var delivery = widget.OnIntentAsync(request).AsTask();
    try
    {
        await service.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
        Assert.Equal(WidgetIntentResult.Accepted, await delivery.WaitAsync(TimeSpan.FromMilliseconds(350)));
    }
    finally
    {
        service.Release.TrySetResult();
        await delivery;
        await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
    }
}

static async Task SettingsIntents()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog"); var bundledRoot = Path.Combine(temp.Path, "runtime");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    WriteInstalledWidget(catalogRoot, "dev.test.installed", "dev.publisher", "Installed target", [PlatformCapabilities.AudioSessionsReadV1], []);
    WriteBundledWidget(bundledRoot, "Builtin", "widgetrail.firstparty.target", "widgetrail.firstparty", "Bundled target", [PlatformCapabilities.CaptureLibraryReadV1], []);
    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent, bundledRoot);
    WidgetIntentRequest Request(WidgetIntentContract contract, string id) => WidgetIntentRequest.Create(contract, JsonSerializer.SerializeToElement(new { packageId = id }), WidgetIntentPresentation.OpenWidget);
    await widget.InitializeAsync(default);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
    try
    {
        Assert.Equal(WidgetIntentResult.Accepted, await widget.OnIntentAsync(Request(WidgetIntentContracts.WidgetSettings, "dev.test.installed")));
        await widget.IntentNavigationTask;
        Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
        Assert.True(Nodes(Snapshot(widget).Root).Any(node => node.Text?.Contains("Installed target") == true), "Details intent selected the wrong package.");
        Assert.Equal(WidgetIntentResult.Accepted, await widget.OnIntentAsync(Request(WidgetIntentContracts.WidgetPermissions, "widgetrail.firstparty.target")));
        await widget.IntentNavigationTask;
        Assert.Equal(SettingsPage.PackageCapabilities, widget.CurrentPage);
        Assert.True(Nodes(Snapshot(widget).Root).Any(node => node.Text?.Contains("Bundled target") == true), "Permissions intent retained the previous package.");
        Assert.Valid(Snapshot(widget));
        await Action(widget, "back"); Assert.Equal(SettingsPage.Permissions, widget.CurrentPage);
        Assert.Equal(WidgetIntentResult.Accepted, await widget.OnIntentAsync(Request(WidgetIntentContracts.WidgetSettings, "widgetrail.firstparty.target")));
        await widget.IntentNavigationTask;
        Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
        var missing = Request(WidgetIntentContracts.WidgetPermissions, "dev.test.missing");
        Assert.Equal(WidgetIntentResult.Accepted, await widget.OnIntentAsync(missing));
        await widget.IntentNavigationTask;
        Assert.Equal(SettingsPage.IntentDestination, widget.CurrentPage);
        Assert.True(Nodes(Snapshot(widget).Root).Any(node => node.Id == "intent.destination.error"), "Unavailable target must remain visible as an actionable destination error.");
        Assert.Equal(WidgetIntentResult.Rejected, await widget.OnIntentAsync(missing with { SchemaDigest = new string('0',64) }));
        Assert.Equal(0, (await consent.LoadAsync()).Entries.Count);
        await Action(widget, "open.installed-widgets");
        Assert.Equal(WidgetIntentContracts.OpenMarketplace, Button(Snapshot(widget).Root,"installed.marketplace").Intent!.ContractId);
    }
    finally { await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default); }
}

static async Task ReadinessRetryIsBoundedAndClassified()
{
    Assert.Equal(TimeSpan.FromMilliseconds(500),
        SettingsDiagnosticsTimeoutPolicy.ReadinessAttempt);
    Assert.Equal(TimeSpan.FromSeconds(2), SettingsDiagnosticsTimeoutPolicy.Operations);
    Assert.True(
        SettingsDiagnosticsTimeoutPolicy.ReadinessAttempt *
            SettingsReadinessRetry.MaximumAttempts + SettingsReadinessRetry.RetryDelay <
        SettingsDiagnosticsTimeoutPolicy.Operations,
        "The readiness retry budget no longer fits inside one operational request budget.");

    var catalogAttempts = 0;
    var catalogDelays = 0;
    var catalog = await SettingsReadinessRetry.CatalogAsync(
        _ => ++catalogAttempts == 1
            ? Task.FromException<int>(new IOException("private catalog path"))
            : Task.FromResult(17),
        CancellationToken.None,
        (_, _) =>
        {
            catalogDelays++;
            return Task.CompletedTask;
        });
    Assert.Equal(17, catalog);
    Assert.Equal(SettingsReadinessRetry.MaximumAttempts, catalogAttempts);
    Assert.Equal(1, catalogDelays);

    var registryAttempts = 0;
    var registry = await SettingsReadinessRetry.RegistryAsync(
        _ => ++registryAttempts == 1
            ? new ValueTask<int>(Task.FromException<int>(
                new PlatformDiagnosticsException("diagnostics_unavailable")))
            : ValueTask.FromResult(23),
        CancellationToken.None,
        (_, _) => Task.CompletedTask);
    Assert.Equal(23, registry);
    Assert.Equal(SettingsReadinessRetry.MaximumAttempts, registryAttempts);

    var permanentAttempts = 0;
    var permanent = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        SettingsReadinessRetry.CatalogAsync<int>(
            _ =>
            {
                permanentAttempts++;
                return Task.FromException<int>(new WidgetPackageException(
                    "invalid_catalog_state", "PRIVATE CATALOG DETAIL"));
            },
            CancellationToken.None,
            (_, _) => Task.CompletedTask));
    Assert.Equal("invalid_catalog_state", permanent.Code);
    Assert.Equal(1, permanentAttempts);

    var authenticationAttempts = 0;
    var authentication = await Assert.ThrowsAsync<PlatformDiagnosticsException>(() =>
        SettingsReadinessRetry.RegistryAsync<int>(
                _ =>
                {
                    authenticationAttempts++;
                    return new ValueTask<int>(Task.FromException<int>(
                        new PlatformDiagnosticsException("authentication_failed")));
                },
                CancellationToken.None,
                (_, _) => Task.CompletedTask)
            .AsTask());
    Assert.Equal("authentication_failed", authentication.Code);
    Assert.Equal(1, authenticationAttempts);
}

static async Task ControllerScrollSurface()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    var root = Snapshot(widget);
    Assert.Equal(WidgetSurfaceAppearance.DesktopAcrylic, root.Surface!.Appearance);
    Assert.Equal(ProtocolConstants.DesktopAcrylicVersion, root.ProtocolVersion);
    Assert.Equal(WidgetSurfaceMode.Standard, root.Surface?.Mode);
    Assert.Equal(WidgetSurfaceAxisMode.Preferred, root.Surface?.WidthMode);
    Assert.Equal(WidgetSurfaceAxisMode.Preferred, root.Surface?.HeightMode);
    Assert.Equal(880d, root.Surface?.PreferredWidth);
    Assert.Equal(568d, root.Surface?.PreferredHeight);
    Assert.Equal(520d, root.Surface?.MinimumWidth);
    Assert.Equal(360d, root.Surface?.MinimumHeight);
    Assert.Equal(ViewNodeKind.Scroll,
        Nodes(root.Root).Single(node => node.Id == "settings.categories").Kind);
    Assert.True(Nodes(root.Root).Single(node => node.Id == "settings.categories")
            .StyleClasses.Contains("root-category-list", StringComparer.Ordinal),
        "Settings root must keep its bounded category scroll viewport.");
    Assert.Equal(ScrollAxis.Vertical,
        Nodes(root.Root).Single(node => node.Id == "settings.categories").ScrollAxis);
    var categoryGrid = Nodes(root.Root).Single(node => node.Id == "settings.category-grid");
    Assert.Equal(ViewNodeKind.Grid, categoryGrid.Kind);
    Assert.Equal(250d, categoryGrid.GridMinimumColumnWidth);
    Assert.Equal(2, categoryGrid.GridMaximumColumns);
    Assert.True(Nodes(categoryGrid).Where(node => node.Kind == ViewNodeKind.ActionSurface).All(card => card.Focus is null),
        "Responsive category navigation must use final host geometry rather than static edges.");

    await Action(widget, "open.diagnostics");
    var diagnostics = Snapshot(widget);
    Assert.Equal(WidgetSurfaceAxisMode.Preferred, diagnostics.Surface?.WidthMode);
    Assert.Equal(WidgetSurfaceAxisMode.Preferred, diagnostics.Surface?.HeightMode);
    var page = Nodes(diagnostics.Root).Single(node => node.Id == "diagnostics.page");
    Assert.Equal(ViewNodeKind.Scroll, page.Kind);
    Assert.Equal(ScrollAxis.Vertical, page.ScrollAxis);
    Assert.Equal("diagnostics.page", diagnostics.Root.InputScopeId);
    Assert.Equal<string?>(null, page.InputScopeId);
    await Action(widget, "diagnostics.details.expand");
    diagnostics = Snapshot(widget);
    Assert.True(Nodes(diagnostics.Root).Single(node => node.Id == "diagnostics.schema")
            .StyleClasses.Contains("wrail-code-text", StringComparer.Ordinal),
        "Diagnostics schema should use semantic code text styling.");
    Assert.Valid(diagnostics);
}

static async Task NestedScopesAndBack()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    await Action(widget, "open.appearance");
    var appearance = Snapshot(widget);
    Assert.Equal("appearance.page", appearance.ActiveInputScopeId);
    Assert.HasShortcut(appearance.Root, "appearance.page", ControllerButton.B, "back");

    await Action(widget, "open.themes");
    var themes = Snapshot(widget);
    Assert.Equal("theme.picker", themes.ActiveInputScopeId);
    Assert.HasShortcut(themes.Root, "theme.picker", ControllerButton.B, "back");
    await Action(widget, "back");
    Assert.Equal(SettingsPage.Appearance, widget.CurrentPage);
    await Action(widget, "back");
    Assert.Equal(SettingsPage.Root, widget.CurrentPage);
}

static async Task GameSourceActionsAreRetired()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    var initial = Snapshot(widget);
    var initialJson = JsonSerializer.Serialize(initial);
    foreach (var actionId in new[]
             {
                 "open.app-library-sources",
                 "app-library.epic.toggle",
                 "app-library.gog.toggle",
             })
    {
        await Action(widget, actionId);
        Assert.Equal(SettingsPage.Root, widget.CurrentPage);
        Assert.Equal(initialJson, JsonSerializer.Serialize(Snapshot(widget)));
    }
    Assert.True(!Nodes(initial.Root).Any(node =>
            node.Id.Contains("app-library", StringComparison.Ordinal) ||
            node.Id == "category.game-sources"),
        "Retired game-source controls remained in Settings presentation or accessibility.");
    Assert.True(!File.Exists(Store(temp.Path).Paths.SettingsFile),
        "A retired game-source action wrote platform settings.");
    Assert.Equal(SettingsPage.Root, widget.CurrentPage);
}

static async Task RestoreCaptureConfirmations()
{
    using var temp = new TemporaryDirectory();
    var store = Store(temp.Path);
    var settings = await store.UpdateAsync(s => s with
    {
        CaptureConfirmations = s.CaptureConfirmations.Remember("capture-library", false, true, true, 0)
            .Remember("capture-library", true, true, true, 0).Remember("widgetrail.samples.game-help", false, true, true, 0),
    });
    var widget = Create(temp.Path);
    try
    {
        await Activate(widget);
        await Action(widget, "open.overlay");
        Assert.True(Nodes(Snapshot(widget).Root).Any(n => n.Id == "overlay.capture.restore" && n.IsDisabled != true), "General settings must offer restore when prompts are skipped.");
        await Action(widget, "capture-confirmations.restore");
        var saved = await store.LoadAsync();
        Assert.Equal(0, saved.CaptureConfirmations.Widgets.Count);
        Assert.Equal(1L, saved.CaptureConfirmations.ResetVersion);
        Assert.Equal(JsonSerializer.Serialize(settings.Appearance), JsonSerializer.Serialize(saved.Appearance));
        Assert.Equal(SettingsPage.Overlay, widget.CurrentPage);
        Assert.True(Nodes(Snapshot(widget).Root).Single(n => n.Id == "overlay.capture.restore").IsDisabled == true, "Restored control should be disabled until a new choice is saved.");
    }
    finally { await WidgetTestHost.DestroyAsync(widget); }
}

static async Task AcrylicPreference()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    await Action(widget, "open.appearance");
    var appearance = Nodes(Snapshot(widget).Root).ToArray();
    Assert.True(appearance.Any(node => node.Id == "appearance.acrylic-effects"), "Appearance must expose the acrylic switch.");
    Assert.Equal("Desktop dock (preview)", appearance.Single(node => node.Id == "appearance.desktop-dock.row.label").Text);
    Assert.Equal("Rail and dock", appearance.Single(node => node.Id == "appearance.rail-dock.heading").Text);
    Assert.Equal("Rail and dock edge", appearance.Single(node => node.Id == "appearance.rail-position.row.label").Text);
    Assert.Equal("Appearance", appearance.Single(node => node.Id == "appearance.dock.row.label").Text);
    Assert.Equal("Configure desktop dock", appearance.Single(node => node.Id == "appearance.desktop-dock").AccessibilityLabel);
    var section = appearance.SkipWhile(node => node.Id != "appearance.layout.heading").Skip(1)
        .TakeWhile(node => !node.StyleClasses.Contains("section-heading"));
    Assert.True(section.Where(node => node.IsFocusable).Select(node => node.Id).SequenceEqual(
        ["overlay.position", "appearance.rail-position"]),
        "Layout groups the alignment and screen edge controls.");
    Assert.Equal("Customize rail and dock appearance", appearance.Single(node => node.Id == "appearance.dock").AccessibilityLabel);
    await Action(widget, "acrylic-effects.toggle");
    var saved = (await Store(temp.Path).LoadAsync()).Appearance;
    Assert.Equal(false, saved.AcrylicEffects);
    Assert.Equal(TransparencyPreference.Full, saved.Transparency);
    Assert.Equal(SettingsPage.Appearance, widget.CurrentPage);
    await Action(widget, "acrylic-effects.toggle");
    Assert.Equal(true, (await Store(temp.Path).LoadAsync()).Appearance.AcrylicEffects);
    await WidgetTestHost.DestroyAsync(widget);
}

static async Task ReselectCurrentAnimation()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    await Activate(widget);
    try
    {
        await Action(widget, "open.appearance");
        await Action(widget, "focus-animation.settle");
        Assert.True(!Nodes(Snapshot(widget).Root).Any(n => n.Id == "settings.toast"),
            "Selecting the active option must not publish a redundant save");
        await Action(widget, "focus-animation.none");
        var store = Store(temp.Path);
        Assert.Equal(WidgetFocusAnimation.None, (await store.LoadAsync()).Appearance.FocusAnimation);
        await store.UpdateAsync(current => current with { Appearance = current.Appearance with { FocusAnimation = WidgetFocusAnimation.Fade } });
        await Action(widget, "focus-animation.none");
        Assert.Equal(WidgetFocusAnimation.None, (await store.LoadAsync()).Appearance.FocusAnimation);
    }
    finally { await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default); }
}

static async Task AnimationPreferences()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    await Action(widget, "open.appearance");
    var initialOptions = Nodes(Snapshot(widget).Root).Single(node => node.Id == "overlay.section-animation").SelectOptions!;
    Assert.Equal("slide", initialOptions[0].Id);
    Assert.Equal(true, initialOptions[0].IsSelected);
    var initialDialogs = Nodes(Snapshot(widget).Root).Single(node => node.Id == "overlay.modal-animation").SelectOptions!;
    Assert.Equal("zoom", initialDialogs[0].Id);
    Assert.Equal(true, initialDialogs[0].IsSelected);
    for (var i = 0; i < 10; i++) await Action(widget, "widget-animation-speed.decrease");
    Assert.Equal(0.5d, (await Store(temp.Path).LoadAsync()).Appearance.WidgetAnimationSpeed);
    for (var i = 0; i < 10; i++) await Action(widget, "widget-animation-speed.increase");
    Assert.Equal(2d, (await Store(temp.Path).LoadAsync()).Appearance.WidgetAnimationSpeed);
    foreach (var (id, expected) in new[]
    {
        ("slide", WidgetSectionAnimation.Slide),
        ("none", WidgetSectionAnimation.None),
        ("verticalslide", WidgetSectionAnimation.VerticalSlide),
        ("reveal", WidgetSectionAnimation.Reveal),
        ("coverslide", WidgetSectionAnimation.CoverSlide),
        ("paging", WidgetSectionAnimation.Paging),
    })
    {
        await Action(widget, "section-animation." + id);
        var snapshot = Snapshot(widget);
        Assert.Valid(snapshot);
        var select = Nodes(snapshot.Root).Single(node => node.Id == "overlay.section-animation");
        Assert.Equal("section-animation." + id, select.SelectOptions!.Single(option => option.IsSelected).ActionId);
        Assert.Equal(expected, (await Store(temp.Path).LoadAsync()).Appearance.SectionAnimation);
        Assert.Equal(SettingsPage.Appearance, widget.CurrentPage);
    }
    foreach (var (id, expected) in new[] { ("settle", WidgetFocusAnimation.Settle), ("fade", WidgetFocusAnimation.Fade), ("none", WidgetFocusAnimation.None) })
    {
        await Action(widget, "focus-animation." + id);
        var snapshot = Snapshot(widget);
        Assert.Valid(snapshot);
        var select = Nodes(snapshot.Root).Single(node => node.Id == "overlay.focus-animation");
        Assert.Equal("fade", select.SelectOptions!.First().Id);
        Assert.True(select.SelectOptions.All(option => option.Id != "slide"), "Retired focus Slide must not be offered.");
        Assert.Equal(id, select.SelectOptions!.Single(option => option.IsSelected).Id);
        Assert.Equal(expected, (await Store(temp.Path).LoadAsync()).Appearance.FocusAnimation);
    }
    foreach (var (id, expected) in new[] { ("zoom", WidgetModalAnimation.Zoom), ("lift", WidgetModalAnimation.Lift) })
    {
        await Action(widget, "modal-animation." + id);
        var snapshot = Snapshot(widget);
        Assert.Valid(snapshot);
        var select = Nodes(snapshot.Root).Single(node => node.Id == "overlay.modal-animation");
        Assert.Equal(id, select.SelectOptions!.Single(option => option.IsSelected).Id);
        Assert.Equal(expected, (await Store(temp.Path).LoadAsync()).Appearance.ModalAnimation);
    }
    await Action(widget, "widget-modal-animation.toggle");
    Assert.Equal(false, (await Store(temp.Path).LoadAsync()).Appearance.AnimateWidgetModals);
    Assert.Equal(true, (await Store(temp.Path).LoadAsync()).Appearance.AnimateOverlayVisibility);
    await Action(widget, "overlay-visibility-animation.toggle");
    Assert.Equal(false, (await Store(temp.Path).LoadAsync()).Appearance.AnimateOverlayVisibility);
    await Action(widget, "open.accessibility");
    await Action(widget, "motion.reduced");
    var persisted = (await Store(temp.Path).LoadAsync()).Appearance;
    Assert.Equal(MotionPreference.Reduced, persisted.Motion);
    Assert.Equal(WidgetSectionAnimation.Paging, persisted.SectionAnimation);
    Assert.Equal(false, persisted.AnimateWidgetModals);
    Assert.Equal(false, persisted.AnimateOverlayVisibility);
    await Action(widget, "open.appearance");
    await Action(widget, "overlay-visibility-animation.toggle");
    Assert.Equal(true, (await Store(temp.Path).LoadAsync()).Appearance.AnimateOverlayVisibility);
}

static async Task CompositeControls()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    await Action(widget, "open.accessibility");
    var snapshot = Snapshot(widget);
    var nodes = Nodes(snapshot.Root).ToDictionary(node => node.Id, StringComparer.Ordinal);
    var buttons = Buttons(snapshot.Root).ToDictionary(button => button.Id, StringComparer.Ordinal);
    Assert.SequenceEqual(["wrail-stepper"], nodes["text.stepper"].StyleClasses);
    Assert.SequenceEqual(["wrail-setting-row__label"], nodes["text.stepper.row.label"].StyleClasses);
    Assert.SequenceEqual(["wrail-stepper__value"], nodes["text.stepper.value"].StyleClasses);
    Assert.SequenceEqual(
        ["wrail-stepper__button", "wrail-stepper__button--decrement"],
        buttons["text.stepper.decrement"].StyleClasses);
    Assert.SequenceEqual(
        ["wrail-stepper__button", "wrail-stepper__button--increment"],
        buttons["text.stepper.increment"].StyleClasses);
    Assert.Equal("text.decrease@test-monitor", buttons["text.stepper.decrement"].ActionId);
    Assert.Equal("text.increase@test-monitor", buttons["text.stepper.increment"].ActionId);
    Assert.Equal("Decrease Text size", buttons["text.stepper.decrement"].AccessibilityLabel);
    Assert.Equal("Increase Text size", buttons["text.stepper.increment"].AccessibilityLabel);
    Assert.Equal(ViewNodeKind.Select, nodes["motion.preference"].Kind);
    Assert.Equal("system", nodes["motion.preference"].SelectOptions!.Single(option => option.IsSelected).Id);
    Assert.Equal("Motion", nodes["motion.preference"].AccessibilityLabel);
    Assert.Equal("bold-text.toggle", buttons["text.stepper.increment"].Focus!.Down);
    Assert.Equal("contrast.preference", buttons["bold-text.toggle"].Focus!.Down);
    Assert.Valid(snapshot);
}

static async Task VisualAccessibilityPersistence()
{
    using var temp = new TemporaryDirectory();
    await Store(temp.Path).ReplaceAsync(PlatformSettingsDocument.Default with
    { Appearance = AppearanceSettings.Default with { BoldText = false } });
    var widget = Create(temp.Path);
    await Activate(widget);
    await Action(widget, "open.accessibility");
    var initial = Snapshot(widget);
    Assert.Equal("accessibility.page", initial.ActiveInputScopeId);
    Assert.Equal("text.stepper.decrement", initial.InitialFocusId);
    Assert.HasShortcut(initial.Root, "accessibility.page", ControllerButton.B, "back");
    var contrast = Nodes(initial.Root).Single(node => node.Id == "contrast.preference");
    Assert.Equal("system", contrast.SelectOptions!.Single(option => option.IsSelected).Id);
    Assert.Equal("transparency.reduced", contrast.Focus!.Down);
    Assert.Valid(initial);
    await Action(widget, "contrast.choose.high");
    await Action(widget, "contrast.choose.high"); // selecting current value is idempotent
    await Action(widget, "bold-text.toggle");
    await Action(widget, "transparency.reduced");
    var saved = await Store(temp.Path).LoadAsync();
    Assert.Equal(ContrastPreference.High, saved.Appearance.Contrast);
    Assert.Equal(true, saved.Appearance.BoldText);
    Assert.Equal(TransparencyPreference.Reduced, saved.Appearance.Transparency);
    var updated = Snapshot(widget);
    Assert.Equal("high", Nodes(updated.Root).Single(node => node.Id == "contrast.preference").SelectOptions!.Single(option => option.IsSelected).Id);
    Assert.Equal(true, Button(updated.Root, "bold-text.toggle").IsSelected);
    await Action(widget, "back");
    Assert.Equal(SettingsPage.Root, widget.CurrentPage);
}

static async Task DisplaySizingContext()
{
    using var temp = new TemporaryDirectory();
    var service = new SizingDiagnostics();
    var widget = new SettingsWidget(Store(temp.Path), diagnostics: service);
    await Activate(widget);
    await Action(widget, "open.appearance");
    Assert.Contains("Test monitor", Text(Snapshot(widget).Root, "settings.display").Text!);
    Assert.Equal("Changes apply only to Test monitor.", Text(Snapshot(widget).Root, "appearance.layout.display").Text);
    await Action(widget, "rail.position.top.on.test-monitor");
    Assert.Equal("Layout saved for Test monitor.", Text(Snapshot(widget).Root, "appearance.layout.display").Text);
    await Action(widget, "interface.increase");
    service.Display = new("second-monitor", "Second monitor");
    await Action(widget, "interface.increase"); // Snapshot still described the first monitor.
    var saved = await Store(temp.Path).LoadAsync();
    Assert.True(!saved.Appearance.DisplayScales.ContainsKey("second-monitor"), "Stale action changed a different display.");
    Assert.Contains("Second monitor", Text(Snapshot(widget).Root, "settings.display").Text!);
    Assert.Equal("Using the last saved layout. Changes apply only to Second monitor.",
        Text(Snapshot(widget).Root, "appearance.layout.display").Text);
    await Action(widget, "interface.increase@test-monitor"); // Still stale after the model has adopted monitor B.
    Assert.True(!(await Store(temp.Path).LoadAsync()).Appearance.DisplayScales.ContainsKey("second-monitor"),
        "Old snapshot action changed the new display after context adoption.");
    await Action(widget, "interface.increase@second-monitor");
    await Action(widget, "text.increase@second-monitor");
    saved = await Store(temp.Path).LoadAsync();
    Assert.Equal(1.05d, saved.Appearance.DisplayScales["test-monitor"].InterfaceScale);
    Assert.Equal(1d, saved.Appearance.DisplayScales["test-monitor"].TextScale);
    Assert.Equal(1.05d, saved.Appearance.DisplayScales["second-monitor"].InterfaceScale);
    Assert.Equal(1.05d, saved.Appearance.DisplayScales["second-monitor"].TextScale);
    Assert.Equal(1d, saved.Appearance.InterfaceScale);
    service.Display = OverlayDisplayContext.Unavailable;
    await Action(widget, "interface.increase");
    Assert.True(!(await Store(temp.Path).LoadAsync()).Appearance.DisplayScales.ContainsKey(""), "Unknown monitor saved.");
}

static async Task BoundedPersistence()
{
    using var temp = new TemporaryDirectory();
    var store = Store(temp.Path);
    await store.ReplaceAsync(PlatformSettingsDocument.Default with
    {
        Appearance = PlatformSettingsDocument.Default.Appearance with
        {
            TextScale = AppearanceSettings.MaximumTextScale,
            InterfaceScale = AppearanceSettings.MinimumInterfaceScale,
            BackdropOpacity = AppearanceSettings.MaximumBackdropOpacity,
        },
    });
    var widget = Create(temp.Path);
    await Activate(widget);
    await Action(widget, "text.increase");
    await Action(widget, "interface.decrease");
    await Action(widget, "opacity.increase");
    var saved = await store.LoadAsync();
    Assert.Equal(AppearanceSettings.MaximumTextScale, saved.Appearance.TextScale);
    Assert.Equal(AppearanceSettings.MinimumInterfaceScale, saved.Appearance.InterfaceScale);
    Assert.Equal(AppearanceSettings.MaximumBackdropOpacity, saved.Appearance.BackdropOpacity);

    await Action(widget, "text.decrease");
    await Action(widget, "interface.increase");
    await Action(widget, "opacity.decrease");
    saved = await store.LoadAsync();
    Assert.Equal(AppearanceSettings.MaximumTextScale, saved.Appearance.TextScale);
    Assert.Equal(1.45D, saved.Appearance.DisplayScales["test-monitor"].TextScale);
    Assert.Equal(AppearanceSettings.MinimumInterfaceScale, saved.Appearance.InterfaceScale);
    Assert.Equal(0.55D, saved.Appearance.DisplayScales["test-monitor"].InterfaceScale);
    Assert.Equal(0.75D, saved.Appearance.BackdropOpacity);
}

static async Task ThemePickerScroll()
{
    using var temp = new TemporaryDirectory();
    for (var index = 0; index < 6; index++)
        WriteTheme(temp.Path, $"dev.test.theme{index}", "Theme " + index, "1.0.0", valid: true);
    WriteTheme(temp.Path, "dev.test.invalid", "Broken", "1.0.0", valid: false);
    var widget = Create(temp.Path);
    await Activate(widget);
    await Action(widget, "open.appearance");
    await Action(widget, "open.themes");
    var snapshot = Snapshot(widget);
    var options = Nodes(snapshot.Root)
        .Where(node => node.Kind == ViewNodeKind.ActionSurface)
        .Where(button => button.Id.StartsWith("theme.item.", StringComparison.Ordinal) &&
                         button.Id.EndsWith(".action", StringComparison.Ordinal))
        .ToArray();
    // Resolve the actual picker labels, not a synthetic body-role swatch.
    var styleRoot = Path.Combine(ProjectDirectory(), "styles");
    var package = WrssPackageLoader.LoadFile(Path.Combine(styleRoot, "default.wrss"), styleRoot);
    var catalog = new ThemeCatalog(new PlatformSettingsPaths(temp.Path));
    foreach (var theme in catalog.BuiltInThemes)
    {
        var compiled = ThemeLayerCompiler.Compile(catalog.BuiltInDefault.Package, package, theme.Package);
        Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
        var expectedInk = compiled.Theme!.Resolve(new WrssElement("body")).Get("color")!.Text;
        foreach (var label in Nodes(snapshot.Root).Where(node => node.StyleClasses.Contains("theme-name")))
        {
            var ink = compiled.Theme.Resolve(new WrssElement("text", label.Id, label.StyleClasses.ToHashSet())).Get("color");
            Assert.Equal(expectedInk, ink?.Text);
        }
    }
    Assert.True(options.Length >= 7,
        "Theme picker did not expose every installed test theme in one Scroll.");
    for (var index = 0; index < options.Length; index++)
    {
        Assert.Equal(index == 0 ? "settings.back" : options[index - 1].Id, options[index].Focus?.Up);
        Assert.Equal(index + 1 < options.Length ? options[index + 1].Id : null, options[index].Focus?.Down);
    }
    for (var index = 0; index < 6; index++)
        Assert.True(Nodes(snapshot.Root).Any(node =>
                node.Id.StartsWith("theme.item.", StringComparison.Ordinal) &&
                node.Id.EndsWith(".label", StringComparison.Ordinal) &&
                node.Text == $"Theme {index}"),
            $"Theme {index} was omitted from the Picker.");
    Assert.Equal(ViewNodeKind.Scroll,
        Nodes(snapshot.Root).Single(node => node.Id == "theme.picker").Kind);
    Assert.True(Nodes(snapshot.Root).Any(node => node.Text == "Invalid"),
        "Invalid theme was not visible for review.");
    Assert.True(!Scope(snapshot.Root, "theme.picker").Shortcuts.Any(item =>
            item.Button is ControllerButton.LeftBumper or ControllerButton.RightBumper),
        "Theme selection must not consume bumpers for pagination.");
    Assert.HasShortcut(snapshot.Root, "theme.picker", ControllerButton.B, "back");
    Assert.Valid(snapshot);

    // Returning to a bottom item must not replace its predecessor with the header.
    await Action(widget, $"theme.open.{options.Length - 1}");
    await Action(widget, "back");
    var restored = Snapshot(widget);
    Assert.Equal(options[^1].Id, restored.InitialFocusId);
    Assert.Equal(options[^2].Id, Nodes(restored.Root).Single(node => node.Id == options[^1].Id).Focus?.Up);
    Assert.Equal("settings.back", Nodes(restored.Root).Single(node => node.Id == options[0].Id).Focus!.Up);
    Assert.Valid(restored);

    await Action(widget, $"theme.open.{ThemeIndex(widget, "Theme 5")}");
    await Action(widget, "theme.select");
    await Action(widget, "back");
    await Action(widget, "open.themes");
    var selected = Snapshot(widget);
    var selectedIndex = ThemeIndex(widget, "Theme 5");
    Assert.Equal($"theme.item.{selectedIndex}.action", selected.InitialFocusId);
    var selectedRow = Nodes(selected.Root).Single(node => node.Id == selected.InitialFocusId);
    Assert.Equal(selectedIndex == 0 ? "settings.back" : $"theme.item.{selectedIndex - 1}.action", selectedRow.Focus?.Up);
    Assert.Equal(true, selectedRow.IsSelected);
    Assert.Valid(selected);
}

static async Task ThemeSelection()
{
    using var temp = new TemporaryDirectory();
    WriteTheme(temp.Path, "dev.test.slate", "Slate", "2.3.4", valid: true);
    var widget = Create(temp.Path);
    await Activate(widget);
    await Action(widget, "open.appearance");
    await Action(widget, "open.themes");
    var snapshot = Snapshot(widget);
    await Action(widget, $"theme.open.{ThemeIndex(widget, "Slate")}");
    Assert.Equal(SettingsPage.ThemeVersion, widget.CurrentPage);
    await Action(widget, "theme.select");
    var saved = await Store(temp.Path).LoadAsync();
    Assert.Equal("dev.test.slate", saved.Appearance.ThemeId);
    Assert.Equal("2.3.4", saved.Appearance.ThemeVersion);
    Assert.Equal(SettingsPage.ThemePicker, widget.CurrentPage);
    Assert.Contains("Selected Slate 2.3.4", Text(Snapshot(widget).Root, "settings.toast.message").Text!);
}

static async Task ThemeVersionManagement()
{
    using var temp = new TemporaryDirectory();
    WriteTheme(temp.Path, "dev.test.family", "Family", "1.0.0", valid: true);
    WriteTheme(temp.Path, "dev.test.family", "Family", "2.0.0", valid: true);
    WriteTheme(temp.Path, "dev.test.other", "Other", "1.0.0", valid: true);
    WriteTheme(temp.Path, "dev.test.invalid", "Broken", "1.0.0", valid: false);
    var widget = Create(temp.Path);
    await Activate(widget);
    await Action(widget, "open.appearance");
    await Action(widget, "open.themes");
    var picker = Snapshot(widget);
    var familyRows = Nodes(picker.Root).Where(node => node.Kind == ViewNodeKind.ActionSurface &&
        node.Children.Any(child => child.Text == "Family")).ToArray();
    Assert.Equal(2, familyRows.Length);
    Assert.True(familyRows[0].Children.Any(child => child.Text == "1.0.0") &&
                familyRows[1].Children.Any(child => child.Text == "2.0.0"),
        "Theme rows must distinguish installed versions in catalog order.");
    Assert.True(familyRows.All(row => !row.Children.Any(child => child.Kind == ViewNodeKind.Button)),
        "The theme row must be the only action target.");

    // Built-ins are reviewable/selectable but their removal action is protected.
    await Action(widget, "theme.open.0");
    Assert.Equal(true, Button(Snapshot(widget).Root, "theme.version.remove").IsDisabled);
    await Action(widget, "back");

    // Built-ins come first, then family 1.0.0 and 2.0.0; the earlier "Family"
    // entry is the older version.
    await Action(widget, $"theme.open.{ThemeIndex(widget, "Family")}");
    await Action(widget, "theme.remove.request");
    Assert.Equal(SettingsPage.ThemeRemoval, widget.CurrentPage);
    Assert.Contains("dev.test.family · 1.0.0", Text(Snapshot(widget).Root, "theme.removal.identity").Text!);
    await Action(widget, "theme.remove.confirm");
    Assert.Equal(SettingsPage.ThemePicker, widget.CurrentPage);
    Assert.True(!Directory.Exists(Path.Combine(
        new PlatformSettingsPaths(temp.Path).ThemesDirectory, "dev.test.family", "1.0.0")),
        "Confirmed exact version remained installed.");
    Assert.True(Directory.Exists(Path.Combine(
        new PlatformSettingsPaths(temp.Path).ThemesDirectory, "dev.test.family", "2.0.0")),
        "Sibling version was removed.");
    Assert.True(Directory.Exists(Path.Combine(
        new PlatformSettingsPaths(temp.Path).ThemesDirectory, "dev.test.other", "1.0.0")),
        "Unrelated theme was removed.");
    // Focus lands on the entry that now occupies the retired version's slot.
    Assert.Equal(
        $"theme.item.{ThemeIndex(widget, "Family")}.action",
        Snapshot(widget).InitialFocusId);

    // The invalid package remains reviewable and removable without being selectable.
    await Action(widget, $"theme.open.{ThemeIndex(widget, "Broken")}");
    Assert.Equal(true, Button(Snapshot(widget).Root, "theme.version.select").IsDisabled);
    Assert.True(Button(Snapshot(widget).Root, "theme.version.remove").IsDisabled is not true,
        "Inactive invalid version was not removable.");
    await Action(widget, "theme.remove.request");
    await Action(widget, "theme.remove.confirm");
    Assert.True(!Directory.Exists(Path.Combine(
        new PlatformSettingsPaths(temp.Path).ThemesDirectory, "dev.test.invalid", "1.0.0")),
        "Invalid exact version was not removable by its catalog identity.");
}

static async Task ResetConfirmation()
{
    using var temp = new TemporaryDirectory();
    var store = Store(temp.Path);
    await store.ReplaceAsync(PlatformSettingsDocument.Default with
    {
        Appearance = PlatformSettingsDocument.Default.Appearance with { TextScale = 1.3 },
    });
    var widget = Create(temp.Path);
    await Activate(widget);
    await Action(widget, "open.reset");
    Assert.Equal(SettingsPage.Reset, widget.CurrentPage);
    Assert.Equal(1.3D, (await store.LoadAsync()).Appearance.TextScale);
    await Action(widget, "reset.confirm");
    Assert.DocumentEqual(PlatformSettingsDocument.Default, await store.LoadAsync());
    Assert.Equal(SettingsPage.Root, widget.CurrentPage);
}

static async Task InvalidSettingsRecovery()
{
    using var temp = new TemporaryDirectory();
    var paths = new PlatformSettingsPaths(temp.Path);
    await File.WriteAllTextAsync(paths.SettingsFile, "{ invalid");
    var widget = Create(temp.Path);
    await Activate(widget);
    var snapshot = Snapshot(widget);
    Assert.Contains("invalid", Text(snapshot.Root, "settings.toast.message").Text!);
    Assert.True(Nodes(snapshot.Root).Single(node => node.Id == "settings.toast").StyleClasses.Contains("wrail-toast--danger"),
        "Invalid settings did not expose error styling.");
    await Action(widget, "open.reset");
    await Action(widget, "reset.confirm");
    Assert.DocumentEqual(PlatformSettingsDocument.Default, await Store(temp.Path).LoadAsync());
}

static async Task BusyFeedback()
{
    using var temp = new TemporaryDirectory();
    var clock = new ManualTimerTimeProvider();
    var widget = new SettingsWidget(Store(temp.Path), diagnostics: new SizingDiagnostics(), timeProvider: clock);
    await Activate(widget);
    await Action(widget, "open.accessibility");
    var lockPath = Path.Combine(temp.Path, ".platform-settings.lock");
    await using var heldLock = new FileStream(
        lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    widget.Invalidated += (_, _) => saving.TrySetResult();
    var save = widget.OnActionAsync(new WidgetActionEvent("motion.choose.reduced", "motion.preference")).AsTask();
    await Task.Delay(20);
    var busy = Snapshot(widget);
    Assert.Contains("Saving", Text(busy.Root, "settings.toast.message").Text!);
    Assert.Equal(true, Nodes(busy.Root).Single(node => node.Id == "motion.preference").IsBusy);
    Assert.True(!saving.Task.IsCompleted, "Quick writes should not flash an intermediate disabled page.");
    clock.Advance(TimeSpan.FromMilliseconds(150));
    await saving.Task.WaitAsync(TimeSpan.FromSeconds(2));
    Assert.True(!save.IsCompleted, "A slow save must publish busy feedback while waiting for the file.");
    await heldLock.DisposeAsync();
    await save;
    var complete = Snapshot(widget);
    Assert.Contains("saved", Text(complete.Root, "settings.toast.message").Text!);
    Assert.True(Nodes(complete.Root).Single(node => node.Id == "motion.preference").IsBusy is not true,
        "Busy state remained after persistence completed.");
}

static async Task InvalidThemeDiagnostics()
{
    using var temp = new TemporaryDirectory();
    WriteTheme(temp.Path, "dev.test.invalid", "Broken", "1.0.0", valid: false);
    var widget = Create(temp.Path);
    await Activate(widget);
    await Action(widget, "open.diagnostics");
    var snapshot = Snapshot(widget);
    Assert.Contains("attention", Text(snapshot.Root, "diagnostics.health").Text!);
    await Action(widget, "diagnostics.details.expand");
    snapshot = Snapshot(widget);
    Assert.Contains("1 invalid", Text(snapshot.Root, "diagnostics.themes").Text!);
    Assert.Valid(snapshot);
}

static async Task RuntimeDiagnosticsRecovery()
{
    using var temp = new TemporaryDirectory();
    var degraded = new PlatformDiagnosticsSnapshot(
        PlatformDiagnosticsSnapshot.CurrentSchemaVersion,
        7,
        PlatformDiagnosticsSnapshot.Area("bridge", "Bridge", PlatformDiagnosticState.Healthy,
            "Native host session is connected"),
        PlatformDiagnosticsSnapshot.Area("catalog", "Widget catalog", PlatformDiagnosticState.Degraded,
            "Revision 4; retained last good after a rejected reload"),
        PlatformDiagnosticsSnapshot.Area("appearance", "Appearance", PlatformDiagnosticState.Degraded,
            "Revision 3; retained last good after 1 errors"),
        PlatformDiagnosticsSnapshot.Area("providers", "Platform providers", PlatformDiagnosticState.Healthy,
            "Audio and network providers are available on demand"),
        PlatformDiagnosticsSnapshot.Area("consent", "Permissions", PlatformDiagnosticState.Healthy,
            "Revision 2; 1 decisions; 1 denied"),
        PlatformDiagnosticsSnapshot.Area("overlay", "Overlay host", PlatformDiagnosticState.Unavailable,
            "Host telemetry is not reported by this build"),
        PlatformDiagnosticsSnapshot.Area("guide", "Guide input", PlatformDiagnosticState.Unavailable,
            "Host telemetry is not reported by this build"),
        [new PlatformWorkerDiagnostic(
            "audio-mixer", "Audio Mixer", false, 3, "ProcessExited", true)]);
    var recovered = degraded with
    {
        Revision = 8,
        Catalog = PlatformDiagnosticsSnapshot.Area(
            "catalog", "Widget catalog", PlatformDiagnosticState.Healthy,
            "Revision 5; 4 widgets validated"),
        Appearance = PlatformDiagnosticsSnapshot.Area(
            "appearance", "Appearance", PlatformDiagnosticState.Healthy,
            "Revision 4; active theme validated"),
        Workers = [new PlatformWorkerDiagnostic(
            "audio-mixer", "Audio Mixer", true, 4, null, false)],
    };
    var service = new SequenceDiagnosticsService(degraded, recovered);
    var paths = new PlatformSettingsPaths(temp.Path);
    var widget = new SettingsWidget(
        new PlatformSettingsStore(paths), new ThemeCatalog(paths), diagnostics: service);
    await Activate(widget);
    await Action(widget, "open.diagnostics");

    var initial = Snapshot(widget);
    Assert.Equal("diagnostics.page", initial.ActiveInputScopeId);
    Assert.Equal("diagnostics.refresh", initial.InitialFocusId);
    Assert.HasShortcut(initial.Root, "diagnostics.page", ControllerButton.B, "back");
    Assert.True(!Nodes(initial.Root).Any(node => node.Id == "diagnostics.area.catalog"), "Technical details should start collapsed.");
    Assert.Contains("attention", Text(initial.Root, "diagnostics.health").Text!);
    await Action(widget, "diagnostics.details.expand");
    initial = Snapshot(widget);
    Assert.Contains("retained last good", Text(initial.Root, "diagnostics.area.catalog").Text!);
    Assert.Contains("1 denied", Text(initial.Root, "diagnostics.area.consent").Text!);
    Assert.Contains("not reported", Text(initial.Root, "diagnostics.area.guide").Text!);
    Assert.Contains("ProcessExited", Text(initial.Root, "diagnostics.worker.audio-mixer").Text!);
    Assert.Equal("diagnostics.back", Button(initial.Root, "diagnostics.refresh").Focus!.Down);
    Assert.Equal("diagnostics.refresh", Button(initial.Root, "diagnostics.back").Focus!.Up);
    Assert.Valid(initial);

    await Action(widget, "refresh");
    var refreshed = Snapshot(widget);
    Assert.Contains("4 widgets validated", Text(refreshed.Root, "diagnostics.area.catalog").Text!);
    Assert.Contains("1/1 running; 0", Text(refreshed.Root, "diagnostics.workers").Text!);
    Assert.True(!Nodes(refreshed.Root).Any(node => node.Id == "diagnostics.worker.audio-mixer"),
        "Recovered worker retained a stale failure row.");
    Assert.Equal(2, service.RequestCount);
    Assert.Valid(refreshed);
}

static async Task AuthorityRecoveryDiagnostics()
{
    using var temp = new TemporaryDirectory();
    var retryable = new PlatformAuthorityRecoveryDiagnostic(
        new string('B', PlatformDiagnosticsSnapshot.RecoveryIdLength),
        "Zeta package generation",
        PlatformAuthorityRecoveryState.Pending,
        "recovery_pending",
        true,
        new string('C', PlatformDiagnosticsSnapshot.ConfirmationTokenLength));
    var unavailable = new PlatformAuthorityRecoveryDiagnostic(
        new string('A', PlatformDiagnosticsSnapshot.RecoveryIdLength),
        "Alpha legacy authority",
        PlatformAuthorityRecoveryState.Unavailable,
        "legacy_owner_unavailable",
        false,
        null);
    var diagnostics = PlatformDiagnosticsSnapshot.Unavailable() with
    {
        Revision = 14,
        AuthorityRecoveries = [retryable, unavailable],
    };
    var service = new AuthorityRecoveryDiagnosticsService([diagnostics]);
    var paths = new PlatformSettingsPaths(temp.Path);
    var widget = new SettingsWidget(
        new PlatformSettingsStore(paths), new ThemeCatalog(paths), diagnostics: service);
    await Activate(widget);
    await Action(widget, "open.diagnostics");

    var list = Snapshot(widget);
    Assert.Equal("diagnostics.authority.item.0", list.InitialFocusId);
    Assert.Contains("2 records require review",
        Text(list.Root, "diagnostics.authority.summary").Text!);
    var first = Button(list.Root, "diagnostics.authority.item.0");
    var second = Button(list.Root, "diagnostics.authority.item.1");
    Assert.Contains("Alpha legacy authority", first.Text!);
    Assert.Contains("Unavailable", first.Text!);
    Assert.Contains("retry unavailable", first.AccessibilityLabel!);
    Assert.Contains("Zeta package generation", second.Text!);
    Assert.Equal("diagnostics.authority.item.1", first.Focus!.Down);
    Assert.Equal("diagnostics.authority.item.0", second.Focus!.Up);
    Assert.Equal("diagnostics.refresh", second.Focus.Down);
    Assert.Equal("diagnostics.authority.item.1", Button(list.Root, "diagnostics.refresh").Focus!.Up);
    Assert.Equal("diagnostics.back", Button(list.Root, "diagnostics.refresh").Focus!.Down);
    Assert.Valid(list);

    await Action(widget, "authority.recovery.select.0");
    var unavailableConfirmation = Snapshot(widget);
    Assert.Equal(SettingsPage.AuthorityRecovery, widget.CurrentPage);
    Assert.Equal("authority.recovery.page", unavailableConfirmation.ActiveInputScopeId);
    Assert.Equal("authority.recovery.cancel", unavailableConfirmation.InitialFocusId);
    Assert.HasShortcut(unavailableConfirmation.Root, "authority.recovery.page",
        ControllerButton.B, "back");
    Assert.Contains("Alpha legacy authority",
        Text(unavailableConfirmation.Root, "authority.recovery.display-name").Text!);
    Assert.Contains("Unavailable",
        Text(unavailableConfirmation.Root, "authority.recovery.state").Text!);
    Assert.True(Button(unavailableConfirmation.Root, "authority.recovery.retry").IsDisabled == true,
        "Unavailable authority recovery remained actionable.");
    Assert.Valid(unavailableConfirmation);

    await Action(widget, "authority.recovery.cancel");
    await Action(widget, "authority.recovery.select.1");
    var confirmation = Snapshot(widget);
    Assert.Equal("authority.recovery.cancel", confirmation.InitialFocusId);
    Assert.Contains(retryable.RecoveryId,
        Text(confirmation.Root, "authority.recovery.id").Text!);
    Assert.Contains("recovery_pending",
        Text(confirmation.Root, "authority.recovery.status-code").Text!);
    Assert.True(Button(confirmation.Root, "authority.recovery.retry").IsDisabled != true,
        "Retryable authority recovery was disabled.");
    Assert.Equal("authority.recovery.cancel",
        Button(confirmation.Root, "authority.recovery.retry").Focus!.Down);
    Assert.Equal("authority.recovery.retry",
        Button(confirmation.Root, "authority.recovery.cancel").Focus!.Up);
    Assert.True(!Nodes(confirmation.Root).Any(node =>
            node.Text?.Contains(retryable.ConfirmationToken!, StringComparison.Ordinal) == true ||
            node.AccessibilityLabel?.Contains(
                retryable.ConfirmationToken!, StringComparison.Ordinal) == true),
        "Authority recovery confirmation disclosed its opaque confirmation token.");
    Assert.True(!JsonSerializer.Serialize(confirmation).Contains(
            retryable.ConfirmationToken!, StringComparison.Ordinal),
        "Authority recovery confirmation escaped through snapshot metadata.");
    Assert.Valid(confirmation);
}

static async Task AuthorityRecoveryResults()
{
    static PlatformAuthorityRecoveryDiagnostic Recovery(
        char id, char token, string status = "recovery_pending") => new(
            new string(id, PlatformDiagnosticsSnapshot.RecoveryIdLength),
            $"Package {id}",
            PlatformAuthorityRecoveryState.Pending,
            status,
            true,
            new string(token, PlatformDiagnosticsSnapshot.ConfirmationTokenLength));

    static PlatformDiagnosticsSnapshot SnapshotWith(
        long revision, params PlatformAuthorityRecoveryDiagnostic[] recoveries) =>
        PlatformDiagnosticsSnapshot.Unavailable() with
        {
            Revision = revision,
            AuthorityRecoveries = recoveries,
        };

    async Task<(SettingsWidget Widget, AuthorityRecoveryDiagnosticsService Service)> CreateCase(
        string root,
        PlatformAuthorityRecoveryDiagnostic initial,
        PlatformAuthorityRecoveryRetryResult result,
        PlatformDiagnosticsSnapshot after)
    {
        var service = new AuthorityRecoveryDiagnosticsService(
            [SnapshotWith(20, initial), after], [result]);
        var paths = new PlatformSettingsPaths(root);
        var widget = new SettingsWidget(
            new PlatformSettingsStore(paths), new ThemeCatalog(paths), diagnostics: service);
        await Activate(widget);
        await Action(widget, "open.diagnostics");
        await Action(widget, "authority.recovery.select.0");
        await Action(widget, "authority.recovery.retry");
        return (widget, service);
    }

    using var temp = new TemporaryDirectory();
    var recoveredItem = Recovery('A', 'B');
    var recovered = await CreateCase(
        Path.Combine(temp.Path, "recovered"), recoveredItem,
        new PlatformAuthorityRecoveryRetryResult(
            PlatformAuthorityRecoveryRetryStatus.Recovered, "recovered"),
        SnapshotWith(21));
    var recoveredView = Snapshot(recovered.Widget);
    Assert.Equal(SettingsPage.Diagnostics, recovered.Widget.CurrentPage);
    Assert.Contains("Recovered content authority for Package A",
        Text(recoveredView.Root, "settings.toast.message").Text!);
    Assert.Contains("no pending records",
        Text(recoveredView.Root, "diagnostics.authority.summary").Text!);
    Assert.SequenceEqual(new[] { recoveredItem.ConfirmationToken! }, recovered.Service.RetryTokens);
    Assert.Equal(2, recovered.Service.SnapshotRequests);
    Assert.Valid(recoveredView);

    var pendingItem = Recovery('C', 'D');
    var pendingAfter = pendingItem with
    {
        State = PlatformAuthorityRecoveryState.Blocked,
        StatusCode = "sharing_violation",
    };
    var pending = await CreateCase(
        Path.Combine(temp.Path, "pending"), pendingItem,
        new PlatformAuthorityRecoveryRetryResult(
            PlatformAuthorityRecoveryRetryStatus.StillPending, "sharing_violation"),
        SnapshotWith(22, pendingAfter));
    var pendingView = Snapshot(pending.Widget);
    Assert.Equal(SettingsPage.AuthorityRecovery, pending.Widget.CurrentPage);
    Assert.Contains("remains pending (sharing_violation)",
        Text(pendingView.Root, "settings.toast.message").Text!);
    Assert.Contains("sharing_violation",
        Text(pendingView.Root, "authority.recovery.status-code").Text!);
    Assert.Equal(2, pending.Service.SnapshotRequests);
    Assert.Valid(pendingView);

    var staleItem = Recovery('E', 'F');
    var stale = await CreateCase(
        Path.Combine(temp.Path, "stale"), staleItem,
        new PlatformAuthorityRecoveryRetryResult(
            PlatformAuthorityRecoveryRetryStatus.Stale, "confirmation_stale"),
        SnapshotWith(23));
    var staleView = Snapshot(stale.Widget);
    Assert.Equal(SettingsPage.Diagnostics, stale.Widget.CurrentPage);
    Assert.Contains("request changed (confirmation_stale)",
        Text(staleView.Root, "settings.toast.message").Text!);
    Assert.Equal(2, stale.Service.SnapshotRequests);
    Assert.Valid(staleView);

    var refusedItem = Recovery('1', '2');
    var refused = await CreateCase(
        Path.Combine(temp.Path, "refused"), refusedItem,
        new PlatformAuthorityRecoveryRetryResult(
            PlatformAuthorityRecoveryRetryStatus.Refused, "repair_refused"),
        SnapshotWith(24, refusedItem));
    var refusedView = Snapshot(refused.Widget);
    Assert.Equal(SettingsPage.AuthorityRecovery, refused.Widget.CurrentPage);
    Assert.Contains("was refused (repair_refused)",
        Text(refusedView.Root, "settings.toast.message").Text!);
    Assert.Equal(2, refused.Service.SnapshotRequests);
    Assert.Valid(refusedView);

    var unavailableItem = Recovery('3', '4');
    var unavailable = await CreateCase(
        Path.Combine(temp.Path, "unavailable"), unavailableItem,
        new PlatformAuthorityRecoveryRetryResult(
            PlatformAuthorityRecoveryRetryStatus.Unavailable, "journal_locked"),
        SnapshotWith(25, unavailableItem));
    var unavailableView = Snapshot(unavailable.Widget);
    Assert.Equal(SettingsPage.AuthorityRecovery, unavailable.Widget.CurrentPage);
    Assert.Contains("is unavailable (journal_locked)",
        Text(unavailableView.Root, "settings.toast.message").Text!);
    Assert.Equal(2, unavailable.Service.SnapshotRequests);
    Assert.Valid(unavailableView);
}

static async Task AuthorityRecoveryCancellation()
{
    using var temp = new TemporaryDirectory();
    using var cancellation = new CancellationTokenSource();
    var recovery = new PlatformAuthorityRecoveryDiagnostic(
        new string('A', PlatformDiagnosticsSnapshot.RecoveryIdLength),
        "Cancelled package",
        PlatformAuthorityRecoveryState.Pending,
        "pending_recovery",
        true,
        new string('B', PlatformDiagnosticsSnapshot.ConfirmationTokenLength));
    var diagnostics = PlatformDiagnosticsSnapshot.Unavailable() with
    {
        Revision = 30,
        AuthorityRecoveries = [recovery],
    };
    var service = new CancelingAuthorityRecoveryDiagnosticsService(
        diagnostics, cancellation);
    var paths = new PlatformSettingsPaths(temp.Path);
    var widget = new SettingsWidget(
        new PlatformSettingsStore(paths), new ThemeCatalog(paths), diagnostics: service);
    await Activate(widget);
    await Action(widget, "open.diagnostics");
    await Action(widget, "authority.recovery.select.0");

    await Assert.ThrowsAsync<OperationCanceledException>(() =>
        widget.OnActionAsync(
            new WidgetActionEvent("authority.recovery.retry", "test"),
            cancellation.Token).AsTask());
    var view = Snapshot(widget);
    Assert.Equal(SettingsPage.AuthorityRecovery, widget.CurrentPage);
    Assert.Contains("was cancelled", Text(view.Root, "settings.toast.message").Text!);
    Assert.True(Button(view.Root, "authority.recovery.retry").IsBusy != true,
        "Cancelled authority recovery left its confirmation action busy.");
    Assert.Equal(1, service.SnapshotRequests);
    Assert.Equal(1, service.RetryRequests);
    Assert.Valid(view);
}

static async Task ActivationLifecycle()
{
    using var temp = new TemporaryDirectory();
    var widget = Create(temp.Path);
    await widget.InitializeAsync(CancellationToken.None);
    Assert.Equal(0, widget.ActivationLoadCount);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, CancellationToken.None);
    await widget.InitializationTask;
    Assert.Equal(1, widget.ActivationLoadCount);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Interactive, CancellationToken.None);
    Assert.Equal(1, widget.ActivationLoadCount);
    await Task.Delay(80);
    Assert.Equal(1, widget.ActivationLoadCount);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, CancellationToken.None);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, CancellationToken.None);
    await widget.InitializationTask;
    Assert.Equal(2, widget.ActivationLoadCount);
}

static async Task StableBoundFocus()
{
    using var temp = new TemporaryDirectory();
    await Store(temp.Path).ReplaceAsync(PlatformSettingsDocument.Default with
    {
        Appearance = PlatformSettingsDocument.Default.Appearance with
        {
            TextScale = AppearanceSettings.MinimumTextScale,
            InterfaceScale = AppearanceSettings.MaximumInterfaceScale,
            BackdropOpacity = AppearanceSettings.MinimumBackdropOpacity,
        },
    });
    var widget = Create(temp.Path);
    await Activate(widget);
    await Action(widget, "open.accessibility");
    var accessibility = Snapshot(widget);
    Assert.Equal("text.stepper.decrement", accessibility.InitialFocusId);
    Assert.Equal(true, Button(accessibility.Root, "text.stepper.decrement").IsDisabled);
    Assert.True(Button(accessibility.Root, "text.stepper.increment") is not null, "Increment ID disappeared at bound.");
    Assert.Valid(accessibility);
    await Action(widget, "back");
    await Action(widget, "open.appearance");
    var overlay = Snapshot(widget);
    Assert.Equal(true, Button(overlay.Root, "interface.stepper.increment").IsDisabled);
    Assert.Equal(true, Button(overlay.Root, "opacity.stepper.decrement").IsDisabled);
    Assert.Valid(overlay);
}

static async Task StructuredInstalledRows()
{
    using var temp = new TemporaryDirectory();
    var catalog = Path.Combine(temp.Path, "catalog");
    const string name = "A library widget with a deliberately long name";
    WriteInstalledWidget(catalog, "dev.test.structured", "dev.publisher.example", name, [PlatformCapabilities.AudioSessionsReadV1], []);
    var widget = CreateWithPermissions(temp.Path, catalog, new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    var snapshot = Snapshot(widget);
    var row = (await InstalledRows(widget))[0];
    Assert.Equal(ViewNodeKind.ActionSurface, row.Kind);
    Assert.Equal("installed.open", row.ActionId);
    Assert.Equal(1, Nodes(row).Count(node => node.IsFocusable));
    Assert.Equal(name, Text(row, row.Id + ".name").Text);
    Assert.Contains("Disabled", Text(row, row.Id + ".status").Text!);
    Assert.True(!string.IsNullOrWhiteSpace(Text(row, row.Id + ".version").Text), "Version field missing.");
    Assert.Contains(name, row.AccessibilityLabel!);
    Assert.Valid(snapshot);
    await OpenInstalledRow(widget, 0);
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    await Action(widget, "back");
    Assert.Equal("installed.list.all", Snapshot(widget).InitialFocusId);
    Assert.Equal(SettingsInstalledRow.KeyFor("dev.test.structured", false), Snapshot(widget).FocusGroupEntryRequest!.IndexedItem!.ItemKey);
}

static async Task InstalledListFilters()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path,"catalog");
    var bundled = Path.Combine(temp.Path,"bundled");
    WriteBundledWidget(bundled,"Audio","widgetrail.firstparty.audio-mixer","widgetrail.firstparty","Audio",[],[]);
    for (var index = 0; index < 3; index++) WriteInstalledWidget(root,"dev.list.widget"+index,"dev.list.publisher","Widget "+index,[],[]);
    var widget = CreateWithPermissions(temp.Path,root,new ConsentStore(Path.Combine(temp.Path,"consent")),bundled);
    await Activate(widget); await Action(widget,"open.installed-widgets");
    Assert.Equal(1,(await InstalledRows(widget,true)).Count);
    Assert.Equal(3,(await InstalledRows(widget)).Count);
    await OpenInstalledRow(widget,2);
    await Action(widget,"back");
    var returned = Snapshot(widget);
    var key = SettingsInstalledRow.KeyFor("dev.list.widget2",false);
    Assert.Equal(key,returned.FocusGroupEntryRequest!.IndexedItem!.ItemKey);
    Assert.Equal(3,returned.FocusGroupEntryRequest.IndexedItem.Index);
    Assert.True(returned.FocusGroupEntryRequest.RestoreViewport, "Details Back must declare collection return intent.");
    Assert.Equal(returned.FocusGroupEntryRequest, Snapshot(widget).FocusGroupEntryRequest);
    await Action(widget,"back");
    await Action(widget,"open.installed-widgets");
    Assert.True(Snapshot(widget).FocusGroupEntryRequest?.RestoreViewport == false,
        "Ordinary Settings navigation must not replay old viewport-return intent.");
    var catalog = new WidgetCatalog(root);
    await catalog.SetOrderAsync(["dev.list.widget2"]);
    await Action(widget,"refresh");
    Assert.Equal(key,Snapshot(widget).FocusGroupEntryRequest!.IndexedItem!.ItemKey);
    Assert.Equal(1,Snapshot(widget).FocusGroupEntryRequest!.IndexedItem!.Index);
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"settings-test");
    var list = Nodes(host.CurrentSnapshot.Root).Single(node=>node.IndexedCollection is not null);
    using var old = await host.AcquireAsync(list.Id,1,1);
    await Action(widget,"installed.filter.builtin"); host.PublishSnapshot();
    Assert.True(old.RouteAction(old.Range.Items[0].Key,ControllerButton.A) is null,"A filtered-out row retained input authority");
    Assert.Equal(1,(await InstalledRows(widget,true)).Count);
    Assert.Equal(0,(await InstalledRows(widget)).Count);
    Assert.Equal("installed.filter.builtin",Snapshot(widget).InitialFocusId);
    await Action(widget,"installed.filter.installed");
    Assert.Equal(3,(await InstalledRows(widget)).Count);
    Assert.Equal(0,(await InstalledRows(widget,true)).Count);
    var before = Nodes(Snapshot(widget).Root).Single(node=>node.IndexedCollection is not null).IndexedCollection!.QueryGeneration;
    await Action(widget,"refresh");
    var after = Nodes(Snapshot(widget).Root).Single(node=>node.IndexedCollection is not null).IndexedCollection!.QueryGeneration;
    Assert.Equal(before,after);
    Assert.Valid(Snapshot(widget));
}

static async Task InstalledListBounds()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path,"catalog");
    var bundled = Path.Combine(temp.Path,"bundled");
    WriteBundledWidget(bundled,"Audio","widgetrail.firstparty.audio-mixer","widgetrail.firstparty","Audio",[],[]);
    WriteBundledWidget(bundled,"Media","widgetrail.firstparty.media-sessions","widgetrail.firstparty","Media",[],[]);
    for (var index = 0; index < 256; index++) WriteInstalledWidget(root,$"dev.bounds.widget{index:D3}","dev.bounds.publisher","Widget "+index,[],[]);
    var widget = CreateWithPermissions(temp.Path,root,new ConsentStore(Path.Combine(temp.Path,"consent")),bundled);
    await Activate(widget); await Action(widget,"open.installed-widgets");
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget,"settings-test");
    var snapshot = host.CurrentSnapshot;
    var list = Nodes(snapshot.Root).Single(node=>node.IndexedCollection is not null);
    Assert.Equal(258,list.IndexedCollection!.Count);
    Assert.True(Nodes(snapshot.Root).Count()<60,"Full inventory was eagerly rendered in the parent snapshot");
    using var last = await host.AcquireAsync(list.Id,257,1);
    Assert.Contains("Widget 255",last.Range.Items.Single().Root.AccessibilityLabel!);
    Assert.Valid(snapshot);
}

static async Task InstalledWidgetReview()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    for (var index = 0; index < 6; index++)
        WriteInstalledWidget(catalogRoot, $"dev.test.installed{index}", $"dev.publisher{index}",
            $"Installed {index}", [PlatformCapabilities.AudioSessionsReadV1],
            [PlatformCapabilities.AudioSessionsControlV1]);
    var reviewedVersion = (await new WidgetCatalog(catalogRoot).DiscoverAsync())
        .Widgets.Single(package => package.Id == "dev.test.installed5").ActiveVersion;
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");

    var first = Snapshot(widget);
    Assert.Equal("installed.widgets", first.ActiveInputScopeId);
    Assert.HasShortcut(first.Root, "installed.widgets", ControllerButton.B, "back");
    Assert.True(!Nodes(first.Root).Any(node => node.ActionId is "installed.next-page" or "installed.previous-page"), "Community-only pagination remains");
    Assert.True(!Nodes(first.Root).SelectMany(node => node.Shortcuts).Any(shortcut =>
        shortcut.Button is ControllerButton.LeftBumper or ControllerButton.RightBumper),
        "Installed pages must expose buttons without bumper shortcuts.");
    Assert.Equal(6, (await InstalledRows(widget)).Count);
    Assert.Contains("Disabled", (await InstalledRows(widget))[0].AccessibilityLabel!);
    Assert.True(Nodes(first.Root).Any(node => node.IndexedCollection is { Count: 6 }), "List is not virtualized");
    await Action(widget, "installed.select.5");
    var details = Snapshot(widget);
    Assert.SequenceEqual(SnapshotJson.Serialize(details), SnapshotJson.Serialize(Snapshot(widget)));
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    Assert.Equal("installed.details", details.ActiveInputScopeId);
    Assert.HasShortcut(details.Root, "installed.details", ControllerButton.B, "back");
    Assert.True(Buttons(details.Root).Where(button => button.Id.StartsWith("installed.details.", StringComparison.Ordinal))
        .All(button => button.StyleClasses.Contains("widget-detail-action")),
        "Every widget management action must share the same surface styling.");
    Assert.True(!Button(details.Root, "installed.details.toggle").StyleClasses.Contains("danger-button"),
        "Reversible enable/disable must not use destructive styling.");
    Assert.True(Button(details.Root, "installed.details.uninstall").StyleClasses.Contains("danger-button"),
        "Destructive uninstall must remain distinguishable.");
    Assert.Contains("Unsigned", Text(details.Root, "installed.details.trust").Text!);
    Assert.Contains("publisher unverified", Text(details.Root, "installed.details.trust").Text!);
    Assert.True(!Nodes(details.Root).Any(node => node.Id == "installed.details.digest"), "Technical details must not crowd primary management.");
    await Action(widget, "open.widget-technical");
    var technical = Snapshot(widget);
    Assert.Contains("dev.test.installed5", Text(technical.Root, "installed.details.id").Text!);
    Assert.Contains("dev.publisher5", Text(technical.Root, "installed.details.publisher").Text!);
    Assert.Contains("unverified", Text(technical.Root, "installed.details.publisher").Text!);
    Assert.Equal(reviewedVersion.ContentDigest.ToLowerInvariant(),
        Text(technical.Root, "installed.details.digest").Text!);
    Assert.Contains(PlatformCapabilities.AudioSessionsReadV1,
        Text(technical.Root, "installed.details.required-permissions").Text!);
    Assert.Contains(PlatformCapabilities.AudioSessionsControlV1,
        Text(technical.Root, "installed.details.optional-permissions").Text!);
    Assert.Contains("Suspend when hidden",
        Text(technical.Root, "installed.details.residency").Text!);
    Assert.Contains("no process/thread suspension",
        Text(technical.Root, "installed.details.residency").Text!);
    Assert.Valid(technical);
    await Action(widget, "back");
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    Assert.Contains("Enable unsigned widget", Button(details.Root, "installed.details.toggle").Text!);
    Assert.Contains("exact unsigned bytes", Text(details.Root, "installed.details.status").Text!);
    Assert.Contains("not publisher identity", Text(details.Root, "installed.details.status").Text!);
    Assert.Contains("Permissions & configuration",
        Button(details.Root, "installed.details.permissions").Text!);

    await Action(widget, "installed.permissions.open");
    var permissions = Snapshot(widget);
    Assert.Equal(SettingsPage.PackageCapabilities, widget.CurrentPage);
    Assert.Equal("capabilities.package", permissions.ActiveInputScopeId);
    Assert.HasShortcut(permissions.Root, "capabilities.package", ControllerButton.B, "back");
    Assert.Contains("Installed 5", Text(permissions.Root, "capabilities.heading").Text!);
    Assert.Contains("Unsigned", Text(permissions.Root, "capabilities.trust").Text!);
    Assert.Equal(reviewedVersion.ContentDigest.ToLowerInvariant(),
        Text(permissions.Root, "capabilities.digest").Text!);
    await Action(widget, "back");
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    Assert.Valid(first);
    Assert.Valid(details);
    Assert.Valid(permissions);
}

static async Task FullTrustInstalledWidgetReview()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(
        catalogRoot,
        "dev.test.full-trust-settings",
        "dev.test",
        "Independent Application",
        [],
        [],
        fullTrust: true);
    var widget = CreateWithPermissions(
        temp.Path, catalogRoot, new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.select.0");
    var details = Snapshot(widget);
    Assert.Contains("Full trust", Text(details.Root, "installed.details.trust").Text!);
    Assert.Contains("ordinary current-user process",
        Text(details.Root, "installed.details.trust").Text!);
    Assert.Contains("not AppContainer sandboxed",
        Text(details.Root, "installed.details.trust").Text!);
    Assert.Contains("Enable full-trust application",
        Button(details.Root, "installed.details.toggle").Text!);
    Assert.Contains("files, network, registry, databases, and child processes",
        Text(details.Root, "installed.details.status").Text!);
    Assert.Contains("No AppContainer or broker capability boundary applies",
        Text(details.Root, "installed.details.status").Text!);

    await Action(widget, "installed.toggle");
    var enabled = (await new WidgetCatalog(catalogRoot).DiscoverAsync())
        .Widgets.Single();
    Assert.True(enabled.Enabled,
        "The explicitly disclosed Settings action did not approve full-trust enablement.");
    Assert.Valid(details);
}

static async Task LocalWidgetInstallationAction()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var notifications = new SettingsToastScenarios.NotificationService();
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")), readinessDiagnostics: notifications);
    await Activate(widget);
    await Action(widget, "open.installed-widgets");

    var initial = Snapshot(widget);
    var install = Button(initial.Root, "installed.install-local");
    Assert.Equal("host.install-local-widget", install.ActionId);
    Assert.Equal("Install local widget", install.Text);
    Assert.True(install.IsDisabled != true, "Local package installation was disabled.");
    Assert.True(install.IsBusy != true, "Local package installation was unexpectedly busy.");
    Assert.Equal("installed.widgets", initial.ActiveInputScopeId);
    Assert.Equal("installed.filter.all", initial.InitialFocusId);
    Assert.Equal(1, Buttons(initial.Root).Count(button =>
        button.ActionId == "host.install-local-widget"));
    Assert.Equal("installed.manage-webapps", install.Focus!.Down);
    Assert.Equal("installed.manage-webapps", Button(initial.Root, "installed.retry").Focus!.Down);
    Assert.Equal("installed.filter.all", Button(initial.Root, "installed.add-webapp").Focus!.Down);
    Assert.Equal("installed.filter.builtin", Button(initial.Root, "installed.manage-webapps").Focus!.Down);
    Assert.Equal("settings.back", Button(initial.Root, "installed.retry").Focus!.Up);
    Assert.Contains("enabled after installation and request permissions when a feature needs them",
        Text(initial.Root, "installed.install-local.help").Text!);
    Assert.True(!JsonSerializer.Serialize(initial).Contains(temp.Path, StringComparison.OrdinalIgnoreCase),
        "The Settings snapshot exposed a local package path.");

    var beforeForgery = JsonSerializer.Serialize(initial);
    await Action(widget, "host.install-local-widget", "installed.install-local");
    await Action(widget, "host.install-local-widget", "forged.source");
    Assert.Equal(beforeForgery, JsonSerializer.Serialize(Snapshot(widget)));

    // Publication happens outside the worker. Its completion notification must
    // reconcile the live list without refresh or a lifecycle restart.
    WriteInstalledWidget(catalogRoot, "dev.test.local-import", "dev.publisher.local",
        "Local import", [], []);
    notifications.Pending = new("Widget installed. Review permissions before enabling it.");
    await widget.ReadPackageNotificationAsync(default);
    Assert.Equal(SettingsPage.InstalledWidgets, widget.CurrentPage);
    Assert.True(Button(Snapshot(widget).Root, "installed.install-local").IsDisabled is not true,
        "Refreshing the package list must not disable the focused Install button.");
    var refreshed = Snapshot(widget);
    Assert.Contains("Local import", (await InstalledRows(widget))[0].AccessibilityLabel!);
    Assert.Contains("Disabled", (await InstalledRows(widget))[0].AccessibilityLabel!);
    Assert.Equal(false, (await new WidgetCatalog(catalogRoot).DiscoverAsync())
        .Widgets.Single().Enabled);
    Assert.Equal("host.install-local-widget",
        Button(refreshed.Root, "installed.install-local").ActionId);
    Assert.Equal("installed.list.all", Button(refreshed.Root, "installed.filter.all").Focus!.Down);
    Assert.HasShortcut(refreshed.Root, "installed.widgets", ControllerButton.B, "back");
    Assert.Valid(initial);
    Assert.Valid(refreshed);
}

static async Task InstalledWidgetLocalDataClear()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(catalogRoot, "dev.test.local-a", "dev.publisher",
        "Local A", [], []);
    WriteInstalledWidget(catalogRoot, "dev.test.local-b", "dev.publisher",
        "Local B", [], []);
    var service = new LocalDataDiagnosticsService("dev.test.local-a");
    var readiness = new SequenceDiagnosticsService(PlatformDiagnosticsSnapshot.Unavailable());
    var widget = CreateWithPermissions(
        temp.Path, catalogRoot, new ConsentStore(Path.Combine(temp.Path, "consent")),
        diagnostics: service,
        readinessDiagnostics: readiness);
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.select.0");
    var details = Snapshot(widget);
    Assert.Equal("Clear local data", Button(details.Root, "installed.details.local-data").Text);
    Assert.True(!JsonSerializer.Serialize(details).Contains(service.Token, StringComparison.Ordinal),
        "Opaque local-data token escaped through the semantic snapshot.");
    await Action(widget, "installed.local-data.open");
    Assert.Equal(SettingsPage.InstalledWidgetLocalData, widget.CurrentPage);
    var confirm = Snapshot(widget);
    Assert.Contains("keeps the widget installed", Text(confirm.Root, "installed.local-data.help").Text!);
    Assert.Contains("website sign-ins", Text(confirm.Root, "installed.local-data.help").Text!);
    Assert.Equal("installed.local-data.back", confirm.InitialFocusId);
    await Action(widget, "installed.local-data.clear");
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    var cleared = Snapshot(widget);
    Assert.Equal("No local data stored", Button(cleared.Root, "installed.details.local-data").Text);
    Assert.Equal(true, Button(cleared.Root, "installed.details.local-data").IsDisabled);
    Assert.Equal(2, service.InspectCount);
    Assert.Equal(1, service.ClearCount);
    Assert.Equal("dev.test.local-a", service.ClearedWidgetId);
    Assert.True(service.NeighborExists, "Clearing the selected widget changed its neighbor.");
    Assert.Equal(1, readiness.RequestCount);
}

static async Task EnabledWidgetUninstall()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    const string id = "dev.test.enabled-remove";
    WriteInstalledWidget(root, id, "dev.publisher.remove", "Remove", [], []);
    var catalog = new WidgetCatalog(root);
    await catalog.SetEnabledAsync(id, true);
    var data = Path.Combine(temp.Path, "keep.txt");
    await File.WriteAllTextAsync(data, "saved data");
    var service = new PackageUninstallDiagnosticsService(catalog, data);
    var widget = CreateWithPermissions(temp.Path, root, new ConsentStore(Path.Combine(temp.Path, "consent")), diagnostics: service);
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    Assert.Equal("Widgets", Text(Snapshot(widget).Root, "installed.heading").Text);
    await Action(widget, "installed.select.0");
    Assert.Equal(false, Button(Snapshot(widget).Root, "installed.details.uninstall").IsDisabled ?? false);
    await Action(widget, "installed.uninstall.open");
    Assert.Equal("Disable and uninstall", Button(Snapshot(widget).Root, "installed.uninstall.action").Text);
    await Action(widget, "back");
    Assert.True((await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Cancelling uninstall disabled the widget.");
    Assert.Equal(0, service.UninstallCount);
    await Action(widget, "installed.uninstall.open");
    WriteInstalledWidget(root, id, "dev.publisher.remove", "Remove", [], [], version: "2.0.0");
    await Action(widget, "installed.uninstall.confirm");
    Assert.Equal(0, service.UninstallCount);
    Assert.True((await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Stale uninstall disabled changed content.");
    await Action(widget, "refresh");
    await Action(widget, "installed.uninstall.open");
    await Action(widget, "installed.uninstall.confirm");
    Assert.Equal(1, service.UninstallCount);
    Assert.Equal(0, (await catalog.DiscoverAsync()).Widgets.Count);
    Assert.True(File.Exists(data), "Uninstall removed saved data.");
    Assert.Equal(SettingsPage.InstalledWidgets, widget.CurrentPage);
}

static async Task WidgetUpdateReviewFlow()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var id = "dev." + new string('x', 50) + "." + new string('y', 50) + ".widget";
    WriteInstalledWidget(root, id, "dev.publisher.update", "Update me", [], []);
    var catalog = new WidgetCatalog(root);
    var widget = CreateWithPermissions(temp.Path, root, new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.select.0");
    await Action(widget, "installed.update.open");
    Assert.Equal(SettingsPage.InstalledWidgetUpdate, widget.CurrentPage);
    var snapshot = Snapshot(widget);
    Assert.Equal("host.install-local-widget", Button(snapshot.Root, SettingsUpdatePresentation.UpdateSourceId(id)).ActionId);
    await Action(widget, "installed.update.review");
    Assert.Equal(SettingsPage.InstalledWidgetUpdate, widget.CurrentPage);
    WriteInstalledWidget(root, id, "dev.publisher.update", "Update me", [], [], version: "2.0.0");
    await catalog.SetActiveVersionAsync(id, new Version(2, 0, 0));
    await Action(widget, "installed.update.review");
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    Assert.Contains("2.0.0", Text(Snapshot(widget).Root, "installed.details.version").Text!);
    Assert.True(!(await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Review auto-enabled the update.");
    Assert.Valid(snapshot);
    Assert.Valid(Snapshot(widget));
}

static async Task CompactVersionManagement()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    const string id = "dev.test.versions";
    WriteInstalledWidget(root, id, "dev.publisher.versions", "Versions", [], []);
    var catalog = new WidgetCatalog(root);
    var widget = CreateWithPermissions(temp.Path, root, new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.select.0");
    Assert.True(!Buttons(Snapshot(widget).Root).Any(button => button.ActionId == "installed.versions.open"), "Obsolete history UI remains.");
    await Action(widget, "installed.versions.open");
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    await Action(widget, "open.widget-technical");
    var technical = Snapshot(widget);
    Assert.Equal(true, Button(technical.Root, "installed.details.revert").IsDisabled);
    await Action(widget, "installed.revert");
    await Action(widget, "installed.version.remove.0");
    await Action(widget, "installed.version-removal.confirm");
    Assert.Equal(1, (await catalog.DiscoverAsync()).Widgets.Single().Versions.Count);
    Assert.Valid(technical);
}

static async Task UncertainUninstallOutcome()
{
    var displayed=new PlatformWidgetPackageUninstallInspection("dev.test.remove","Remove","dev.publisher","1.0.0",1,true,"ready","token");
    foreach(var code in new[]{"widget_not_found","ready","uninstall_recovery_pending","diagnostics_timeout"})
    {
        var current=displayed with{StatusCode=code,CanUninstall=code=="ready"};
        var service=new UncertainUninstallDiagnostics(displayed,current);
        var result=await new SettingsInstalledWidgetUninstallOperation(service).ExecuteAsync(displayed,CancellationToken.None);
        Assert.Equal(1,service.Calls);
        Assert.True(result.ReloadCatalog,"Uncertain mutation did not refresh authoritative catalog state.");
        Assert.Equal(code!="widget_not_found",result.Error);
        Assert.True(!result.Status.Contains("failed",StringComparison.OrdinalIgnoreCase),"Timeout falsely claimed a completed failure.");
    }
    using var cancellation=new CancellationTokenSource();
    var cancelledService=new UncertainUninstallDiagnostics(displayed,displayed with{StatusCode="widget_not_found",CanUninstall=false},cancellation);
    var cancelled=await new SettingsInstalledWidgetUninstallOperation(cancelledService).ExecuteAsync(displayed,cancellation.Token);
    Assert.True(cancelled.ReloadCatalog&&!cancelled.Error,"Cancellation after commit was treated as rollback.");
    Assert.Equal(1,cancelledService.Calls);
}

static async Task InstalledWidgetPackageUninstall()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    const string selectedId = "dev.test.uninstall";
    WriteInstalledWidget(catalogRoot, selectedId, "dev.publisher.uninstall",
        "Remove me", [], [], version: "1.0.0");
    WriteInstalledWidget(catalogRoot, selectedId, "dev.publisher.uninstall",
        "Remove me", [], [], version: "2.0.0");
    WriteInstalledWidget(catalogRoot, "dev.test.neighbor", "dev.publisher.neighbor",
        "Neighbor", [], []);
    var privateState = Path.Combine(temp.Path, "private-state.json");
    await File.WriteAllTextAsync(privateState, "retained");
    var catalog = new WidgetCatalog(catalogRoot);
    var inspectionGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var service = new PackageUninstallDiagnosticsService(catalog, privateState, inspectionGate.Task);
    var readiness = new SequenceDiagnosticsService(PlatformDiagnosticsSnapshot.Unavailable());
    var widget = CreateWithPermissions(
        temp.Path, catalogRoot, new ConsentStore(Path.Combine(temp.Path, "consent")),
        diagnostics: service,
        readinessDiagnostics: readiness);

    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    var selectedIndex = (await catalog.DiscoverAsync()).Widgets
        .Select((item, index) => (item, index))
        .Single(item => item.item.Id == selectedId).index;
    await Action(widget, $"installed.select.{selectedIndex}");
    // Navigation intentionally completes before optional inspection. Hold the
    // provider to exercise the CI ordering instead of relying on disk timing.
    var details = Snapshot(widget);
    Assert.Equal("Uninstall widget",
        Button(details.Root, SettingsInstalledWidgetUninstallPolicy.FocusId).Text);
    Assert.True(service.LastToken is null, "Inspection escaped its fixture gate.");
    inspectionGate.SetResult();
    await service.FirstInspectionCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    details = Snapshot(widget);
    Assert.True(!JsonSerializer.Serialize(details).Contains(service.LastToken!,
        StringComparison.Ordinal), "Opaque uninstall token escaped through the snapshot.");

    await Action(widget, "installed.uninstall.open");
    var confirmation = Snapshot(widget);
    Assert.Equal(SettingsPage.InstalledWidgetUninstall, widget.CurrentPage);
    Assert.Equal("installed.uninstall.cancel", confirmation.InitialFocusId);
    Assert.Contains(selectedId, Text(confirmation.Root, "installed.uninstall.id").Text!);
    Assert.Contains("installed versions: 2",
        Text(confirmation.Root, "installed.uninstall.version").Text!);
    Assert.Contains("saved widget state, configuration and browser data",
        Text(confirmation.Root, "installed.uninstall.help").Text!);
    Assert.True(!JsonSerializer.Serialize(confirmation).Contains(service.LastToken!,
        StringComparison.Ordinal), "Confirmation rendered the uninstall token.");

    await Action(widget, "back");
    var cancelled = Snapshot(widget);
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    Assert.Equal(SettingsInstalledWidgetUninstallPolicy.FocusId, cancelled.InitialFocusId);
    Assert.Equal(0, service.UninstallCount);

    await Action(widget, "installed.uninstall.open");
    WriteInstalledWidget(catalogRoot, selectedId, "dev.publisher.uninstall",
        "Remove me", [], [], version: "3.0.0");
    await Action(widget, "installed.uninstall.confirm");
    var stale = Snapshot(widget);
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    Assert.Contains("changed; review and confirm again",
        Text(stale.Root, "settings.toast.message").Text!);
    Assert.Equal(0, service.UninstallCount);
    Assert.Equal(3, (await catalog.DiscoverAsync()).Widgets
        .Single(item => item.Id == selectedId).Versions.Count);

    await Action(widget, "refresh");
    await Action(widget, "installed.uninstall.open");
    await Action(widget, "installed.uninstall.confirm");
    var list = Snapshot(widget);
    Assert.Equal(SettingsPage.InstalledWidgets, widget.CurrentPage);
    Assert.Equal(1, service.UninstallCount);
    Assert.True(readiness.RequestCount >= 1,
        "The bounded readiness client did not own Settings snapshot readiness.");
    Assert.True((await catalog.DiscoverAsync()).Widgets.All(item => item.Id != selectedId),
        "Confirmed uninstall retained the selected package.");
    Assert.True((await catalog.DiscoverAsync()).Widgets.Any(item => item.Id == "dev.test.neighbor"),
        "Confirmed uninstall changed the neighbor package.");
    Assert.Equal("retained", await File.ReadAllTextAsync(privateState));
    Assert.Equal(1, Buttons(list.Root).Count(item =>
        item.ActionId == "host.install-local-widget"));
    Assert.Contains("remaining cleanup will finish automatically", Text(list.Root, "settings.toast.message").Text!);

    await Action(widget, "installed.select.0");
    await Action(widget, "installed.toggle");
    var enabled = Snapshot(widget);
    Assert.True(Buttons(enabled.Root).Any(item => item.ActionId == "installed.uninstall.open"),
        "Enabled Community package hid uninstall.");
    Assert.Valid(details);
    Assert.Valid(confirmation);
    Assert.Valid(cancelled);
    Assert.Valid(stale);
    Assert.Valid(list);
    Assert.Valid(enabled);
}

static async Task BuiltInWidgetInventory()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var bundledRoot = Path.Combine(temp.Path, "runtime");
    WriteBundledWidget(
        bundledRoot,
        "AudioMixer",
        "widgetrail.firstparty.audio-mixer",
        "widgetrail.firstparty",
        "Audio Mixer",
        [PlatformCapabilities.AudioSessionsReadV1],
        [PlatformCapabilities.AudioSessionsControlV1]);
    WriteBundledWidget(
        bundledRoot,
        "MediaSessions",
        "widgetrail.firstparty.media-sessions",
        "widgetrail.firstparty",
        "Now Playing",
        [PlatformCapabilities.MediaSessionsReadV1],
        [PlatformCapabilities.MediaSessionsControlV1]);
    var audioManifest = Path.Combine(bundledRoot, "AudioMixer", "manifest.json");
    var mediaManifest = Path.Combine(bundledRoot, "MediaSessions", "manifest.json");
    var audioBefore = await File.ReadAllBytesAsync(audioManifest);
    var mediaBefore = await File.ReadAllBytesAsync(mediaManifest);

    var widget = CreateWithPermissions(
        temp.Path,
        catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")),
        bundledRoot);
    await Activate(widget);
    await Action(widget, "open.installed-widgets");

    var list = Snapshot(widget);
    Assert.Equal(ViewNodeKind.Stack,
        Nodes(list.Root).Single(node => node.Id == "installed.widgets").Kind);
    Assert.Equal(2, (await InstalledRows(widget, builtIn: true)).Count);
    Assert.Contains("Enabled", (await InstalledRows(widget, builtIn: true))[0].AccessibilityLabel!);
    Assert.Contains("Audio Mixer", (await InstalledRows(widget, builtIn: true))[0].AccessibilityLabel!);
    Assert.Contains("Now Playing", (await InstalledRows(widget, builtIn: true))[1].AccessibilityLabel!);
    Assert.True((await InstalledRows(widget)).Count == 0,
        "Empty community catalog exposed a community package row.");

    await Action(widget, "installed.builtin.select.0");
    var details = Snapshot(widget);
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    Assert.Contains("Built-in", Text(details.Root, "installed.details.source").Text!);
    Assert.Contains("Included and updated with WidgetRail",
        Text(details.Root, "installed.details.status").Text!);
    Assert.True(Button(details.Root, "installed.details.toggle").StyleClasses.Contains("secondary-button"),
        "Reversible built-in disable must use neutral action styling.");
    string[] controlOrder = ["installed.details.permissions",
        "installed.details.toggle", "installed.details.local-data", "installed.details.technical", "installed.details.back"];
    Assert.SequenceEqual(controlOrder, Buttons(details.Root)
        .Where(button => controlOrder.Contains(button.Id)).Select(button => button.Id));
    for (var index = 1; index < controlOrder.Length; index++)
    {
        Assert.Equal(controlOrder[index - 1], Button(details.Root, controlOrder[index]).Focus!.Up);
        Assert.Equal(controlOrder[index], Button(details.Root, controlOrder[index - 1]).Focus!.Down);
    }
    await Action(widget, "installed.builtin.toggle");
    Assert.True(!(await Store(temp.Path).LoadAsync()).BuiltInWidgets.IsEnabled("widgetrail.firstparty.audio-mixer"), "Built-in disable was not persisted.");
    var disabledBuiltIn = Snapshot(widget);
    Assert.True(Button(disabledBuiltIn.Root, "installed.details.toggle").StyleClasses.Contains("secondary-button"),
        "Reversible built-in enable must retain neutral action styling.");
    Assert.Equal("installed.details.toggle", Button(disabledBuiltIn.Root, "installed.details.local-data").Focus!.Up);
    Assert.Equal("installed.details.toggle", Button(disabledBuiltIn.Root, "installed.details.permissions").Focus!.Down);
    Assert.Valid(disabledBuiltIn);
    await Action(widget, "installed.builtin.toggle");
    Assert.True((await Store(temp.Path).LoadAsync()).BuiltInWidgets.IsEnabled("widgetrail.firstparty.audio-mixer"), "Built-in re-enable failed.");
    Assert.True(!Buttons(details.Root).Any(button =>
        button.ActionId is "installed.toggle" or "installed.versions.open" or
            "installed.uninstall.open"),
        "Built-in details exposed a package-management action.");

    await Action(widget, "installed.toggle");
    await Action(widget, "installed.versions.open");
    await Action(widget, "installed.version.select.0");
    Assert.Equal(SettingsPage.InstalledWidgetDetails, widget.CurrentPage);
    Assert.SequenceEqual(audioBefore, await File.ReadAllBytesAsync(audioManifest));
    Assert.SequenceEqual(mediaBefore, await File.ReadAllBytesAsync(mediaManifest));
    Assert.True(!File.Exists(Path.Combine(catalogRoot, "catalog-state.json")),
        "A forged built-in management action mutated community catalog state.");
    Assert.Valid(list);
    Assert.Valid(details);
}

static async Task MarketplaceResidencyDetails()
{
    using var temp = new TemporaryDirectory();
    var bundledRoot = Path.Combine(temp.Path, "runtime");
    var destination = Path.Combine(bundledRoot, "Marketplace");
    Directory.CreateDirectory(destination);
    File.Copy(Path.Combine(ProjectDirectory(), "..", "MarketplaceWidget", "manifest.json"),
        Path.Combine(destination, "manifest.json"));
    var widget = CreateWithPermissions(temp.Path, Path.Combine(temp.Path, "catalog"),
        new ConsentStore(Path.Combine(temp.Path, "consent")), bundledRoot);
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.builtin.select.0");
    Assert.True(!Nodes(Snapshot(widget).Root).Any(node => node.Id == "installed.details.residency"),
        "Residency should remain in Technical details, not clutter the management page.");
    await Action(widget, "open.widget-technical");
    var technical = Snapshot(widget);
    Assert.Contains("Unload after idle", Text(technical.Root, "installed.details.residency").Text!);
    Assert.Contains("120 seconds", Text(technical.Root, "installed.details.residency").Text!);
    Assert.Valid(technical);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
}

static async Task InstalledBuiltInCopy()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var bundledRoot = Path.Combine(temp.Path, "runtime");
    const string id = "widgetrail.samples.sdk-gallery";
    WriteBundledWidget(bundledRoot, "SdkGallery", id, "widgetrail.samples", "SDK Gallery", [], []);
    WriteInstalledWidget(catalogRoot, id, "widgetrail.samples", "SDK Gallery", [], []);
    var catalog = new WidgetCatalog(catalogRoot);
    await catalog.SetEnabledAsync(id, true);
    await Store(temp.Path).UpdateAsync(settings => settings with
    {
        BuiltInWidgets = new() { DisabledIds = [id] },
    });
    var service = new LocalDataDiagnosticsService(id);
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")), bundledRoot, diagnostics: service);
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    var list = Snapshot(widget);
    Assert.Contains("Unused copy", (await InstalledRows(widget))[0].AccessibilityLabel!);
    Assert.Contains("Disabled", (await InstalledRows(widget, builtIn: true))[0].AccessibilityLabel!);
    await Action(widget, "installed.select.0");
    var details = Snapshot(widget);
    Assert.Equal("installed.details.builtin", details.InitialFocusId);
    Assert.Equal("Manage built-in version", Button(details.Root, "installed.details.builtin").Text);
    Assert.Contains("disable this unused copy first", Button(details.Root, "installed.details.local-data").Text!);
    Assert.Equal(0, service.InspectCount);
    Assert.True(!Buttons(details.Root).Any(button => button.ActionId == "installed.permissions.open"),
        "Unused package exposed shared built-in settings as its own.");
    await Action(widget, "installed.toggle");
    Assert.True(!(await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Unused copy was not disabled.");
    Assert.Equal(1, service.InspectCount);
    var disabled = Snapshot(widget);
    Assert.Equal("Clear local data", Button(disabled.Root, "installed.details.local-data").Text);
    Assert.True(!Buttons(disabled.Root).Any(button => button.ActionId == "installed.toggle"),
        "Unused copy still offers to enable itself.");
    await Action(widget, "installed.toggle");
    Assert.True(!(await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Stale enable action enabled an ignored package.");
    await Action(widget, "installed.builtin.open");
    var builtIn = Snapshot(widget);
    Assert.Equal(1, service.BuiltInInspectCount);
    await Action(widget, "installed.local-data.open");
    await Action(widget, "installed.local-data.clear");
    Assert.Equal(1, service.BuiltInClearCount);
    Assert.Equal(0, service.ClearCount);
    Assert.Equal("installed.builtin.toggle", Button(builtIn.Root, "installed.details.toggle").ActionId);
    await Action(widget, "installed.builtin.toggle");
    Assert.True((await Store(temp.Path).LoadAsync()).BuiltInWidgets.IsEnabled(id), "Manage built-in did not enable the runnable widget.");
    Assert.True(!(await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Built-in control modified the installed copy.");
    Assert.Equal(0, service.ClearCount);
    Assert.Valid(list); Assert.Valid(details); Assert.Valid(disabled); Assert.Valid(builtIn);
}

static async Task InstalledWidgetToggle()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    const string widgetId = "dev.test.toggle";
    WriteInstalledWidget(catalogRoot, widgetId, "dev.publisher.toggle", "Toggle",
        [PlatformCapabilities.NetworkReadV1], []);
    var catalog = new WidgetCatalog(catalogRoot);
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.select.0");
    await Action(widget, "installed.toggle");
    Assert.Equal(true, (await catalog.DiscoverAsync()).Widgets.Single().Enabled);
    var enabled = Snapshot(widget);
    Assert.Contains("Disable widget", Button(enabled.Root, "installed.details.toggle").Text!);
    Assert.Contains("Toggle enabled", Text(enabled.Root, "settings.toast.message").Text!);

    await Action(widget, "installed.toggle");
    Assert.Equal(false, (await catalog.DiscoverAsync()).Widgets.Single().Enabled);
    var disabled = Snapshot(widget);
    Assert.Contains("Enable unsigned widget", Button(disabled.Root, "installed.details.toggle").Text!);
    Assert.Contains("Toggle disabled", Text(disabled.Root, "settings.toast.message").Text!);
    Assert.Valid(enabled);
    Assert.Valid(disabled);
}

static async Task InstalledWidgetVersionRollback()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    const string widgetId = "dev.test.versions";
    foreach (var version in new[] { "1.0.0", "2.0.0", "3.0.0" })
        WriteInstalledWidget(catalogRoot, widgetId, "dev.publisher.versions", "Versions", [], [], version: version);
    var catalog = new WidgetCatalog(catalogRoot);
    var widget = CreateWithPermissions(temp.Path, catalogRoot, new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.select.0");
    await Action(widget, "installed.toggle");
    await Action(widget, "open.widget-technical");
    var enabled = Snapshot(widget);
    Assert.Equal(true, Button(enabled.Root, "installed.details.revert").IsDisabled);
    Assert.Contains("disable widget first", Button(enabled.Root, "installed.details.revert").Text!);
    await Action(widget, "installed.revert");
    Assert.Equal("3.0.0", (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString());
    await Action(widget, "back");
    await Action(widget, "installed.toggle");
    await Action(widget, "open.widget-technical");
    var technical = Snapshot(widget);
    Assert.Equal(SettingsPage.InstalledWidgetTechnical, widget.CurrentPage);
    Assert.Equal("installed.details.revert", technical.InitialFocusId);
    Assert.Contains("Revert to previous version (2.0.0)", Button(technical.Root, "installed.details.revert").Text!);
    await Action(widget, "installed.revert");
    var current = (await catalog.DiscoverAsync()).Widgets.Single();
    Assert.Equal("2.0.0", current.ActiveVersion.Version.ToString());
    Assert.True(!current.Enabled, "Rollback bypassed enablement review.");
    Assert.SequenceEqual(["3.0.0", "2.0.0"], current.Versions.Select(item => item.Version.ToString()));
    Assert.Equal(SettingsPage.InstalledWidgetTechnical, widget.CurrentPage);
    Assert.Equal(true, Button(Snapshot(widget).Root, "installed.details.revert").IsDisabled);
    Assert.Valid(enabled);
    Assert.Valid(technical);
    Assert.Valid(Snapshot(widget));
}

static async Task InstalledVersionRefreshesPermissions()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    const string widgetId = "dev.test.permission-version";
    WriteInstalledWidget(catalogRoot, widgetId, "dev.publisher.versioned", "Versioned permissions",
        [PlatformCapabilities.AudioSessionsReadV1], [], version: "1.0.0");
    WriteInstalledWidget(catalogRoot, widgetId, "dev.publisher.versioned", "Versioned permissions",
        [PlatformCapabilities.NetworkReadV1], [], version: "2.0.0");

    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent);
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    await Action(widget, "installed.select.0");
    await Action(widget, "open.widget-technical");
    await Action(widget, "installed.revert");

    await Action(widget, "back");
    await Action(widget, "back");
    await Action(widget, "back");
    await Action(widget, "open.permissions");
    await Action(widget, "permission.select.0");
    var capabilities = Snapshot(widget);
    Assert.Equal(1, Buttons(capabilities.Root).Count(button =>
        button.Id.StartsWith("capability.item.", StringComparison.Ordinal)));
    Assert.Contains("Read audio sessions", Button(capabilities.Root, "capability.item.0").Text!);
    Assert.True(!Nodes(capabilities.Root).Any(node =>
            node.Text?.Contains("Read network status", StringComparison.Ordinal) == true),
        "Permissions retained declarations from the previously active version.");

    await Action(widget, "capability.select.0");
    await Action(widget, "capability.grant");
    Assert.Equal(ConsentDecision.Grant, await consent.GetDecisionAsync(
        new(widgetId, InstalledAuthority(catalogRoot, widgetId, "1.0.0"), "test"),
        PlatformCapabilities.AudioSessionsReadV1));
    Assert.Equal((ConsentDecision?)null, await consent.GetDecisionAsync(
        new(widgetId, InstalledAuthority(catalogRoot, widgetId, "2.0.0"), "test"),
        PlatformCapabilities.NetworkReadV1));
    Assert.Valid(capabilities);
}

static async Task ExplicitRefresh()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent);
    await Activate(widget);

    WriteTheme(temp.Path, "dev.test.refreshed", "Refreshed", "1.0.0", valid: true);
    WriteInstalledWidget(catalogRoot, "dev.test.refreshed-widget", "dev.publisher.refreshed",
        "Refreshed widget", [PlatformCapabilities.NetworkReadV1], []);

    await Action(widget, "refresh");
    Assert.Contains("Settings refreshed", Text(Snapshot(widget).Root, "settings.toast.message").Text!);
    await Action(widget, "open.appearance");
    await Action(widget, "open.themes");
    Assert.True(Nodes(Snapshot(widget).Root).Any(node =>
            node.Text?.Contains("Refreshed", StringComparison.Ordinal) == true),
        "Explicit refresh did not reload theme discovery.");
    await Action(widget, "back");
    await Action(widget, "back");
    await Action(widget, "open.installed-widgets");
    Assert.Contains("Refreshed widget", (await InstalledRows(widget))[0].AccessibilityLabel!);
    await Action(widget, "back");
    await Action(widget, "open.permissions");
    Assert.Contains("Refreshed widget", Button(Snapshot(widget).Root, "permission.item.0").Text!);
}

static async Task InstalledWidgetCatalogFailure()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var package = Path.Combine(catalogRoot, "packages", "dev.test.bad", "1.0.0");
    Directory.CreateDirectory(package);
    await File.WriteAllTextAsync(Path.Combine(package, "manifest.json"), "{ invalid");
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    var snapshot = Snapshot(widget);
    Assert.Contains("invalid_manifest", Text(snapshot.Root, "installed.repair.failure").Text!);
    Assert.True((await InstalledRows(widget)).Count == 0,
        "Malformed catalog exposed an installed-widget action.");
    Assert.Equal("installed.repair.back", snapshot.InitialFocusId);
    Assert.Valid(snapshot);
}

static async Task InstalledWidgetCatalogRecovery()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    for (var major = 1; major <= 9; major++)
        WriteInstalledWidget(
            catalogRoot, "dev.test.recovery", "dev.publisher.recovery",
            "Recovery", [], [], version: $"{major}.0.0");
    var permissive = new WidgetCatalog(catalogRoot, new WidgetCatalogOptions
    {
        MaximumVersionsPerWidget = 10,
    });
    await permissive.SetEnabledAsync("dev.test.recovery", true);
    await File.WriteAllTextAsync(Path.Combine(
        catalogRoot, "packages", "dev.test.recovery", "8.0.0", "manifest.json"),
        "untrusted excess manifest");
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    var list = Snapshot(widget);
    Assert.Contains("installed_widget_version_limit",
        Text(list.Root, "installed.repair.failure").Text!);
    Assert.Contains("dev.test.recovery · 8.0.0",
        Button(list.Root, "installed.repair.item.0").Text!);
    Assert.True(!Buttons(list.Root).Any(button => button.Text?.Contains("9.0.0") == true),
        "Settings exposed the selected version as a recovery action.");

    await Action(widget, "installed.repair.select.0");
    var confirmation = Snapshot(widget);
    Assert.Equal(SettingsPage.InstalledWidgetRecovery, widget.CurrentPage);
    Assert.Contains("dev.test.recovery", Text(
        confirmation.Root, "installed.repair.confirm.id").Text!);
    Assert.Contains("8.0.0", Text(
        confirmation.Root, "installed.repair.confirm.version").Text!);
    Assert.True(Buttons(confirmation.Root).Any(button =>
        button.ActionId == "installed.repair.remove"),
        "Recovery confirmation did not expose the exact removal action.");

    await Action(widget, "installed.repair.remove");
    var recovered = Snapshot(widget);
    Assert.Equal(SettingsPage.InstalledWidgets, widget.CurrentPage);
    Assert.Contains("Recovery", (await InstalledRows(widget))[0].AccessibilityLabel!);
    Assert.Contains("Removed inactive dev.test.recovery 8.0.0",
        Text(recovered.Root, "settings.toast.message").Text!);
    Assert.True(!Directory.Exists(Path.Combine(
            catalogRoot, "packages", "dev.test.recovery", "8.0.0")),
        "Settings recovery retained the exact retired version.");
    Assert.Valid(list);
    Assert.Valid(confirmation);
    Assert.Valid(recovered);
}

static async Task InstalledWidgetVersionLimitRetry()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var retainedSettings = PlatformSettingsDocument.Default with
    {
        Appearance = PlatformSettingsDocument.Default.Appearance with
        {
            BackdropOpacity = 0.73,
        },
    };
    await Store(temp.Path).ReplaceAsync(retainedSettings);
    for (var major = 1; major <= 8; major++)
        WriteInstalledWidget(
            catalogRoot, "dev.test.quota", "dev.publisher.quota",
            "Quota widget", [], [], version: $"{major}.0.0");
    var catalog = new WidgetCatalog(catalogRoot);
    await catalog.SetEnabledAsync("dev.test.quota", true);
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    Assert.Contains("Quota widget", (await InstalledRows(widget))[0].AccessibilityLabel!);

    WriteInstalledWidget(
        catalogRoot, "dev.test.quota", "dev.publisher.quota",
        "Quota widget", [], [], version: "9.0.0");
    await Action(widget, "refresh");
    var limited = Snapshot(widget);
    Assert.Contains("installed_widget_version_limit",
        Text(limited.Root, "installed.help").Text!);
    Assert.Contains("Last good", (await InstalledRows(widget))[0].AccessibilityLabel!);
    Assert.True(Buttons(limited.Root).Any(button => button.ActionId == "refresh" &&
        button.Id == "installed.retry"), "The quota state did not expose Retry.");
    Assert.True(!Nodes(limited.Root).Any(node => node.Id == "installed.empty"),
        "The quota fault collapsed the retained inventory to an empty page.");
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, CancellationToken.None);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, CancellationToken.None);
    await widget.InitializationTask;
    var reactivated = Snapshot(widget);
    Assert.Contains("Last good", (await InstalledRows(widget))[0].AccessibilityLabel!);

    await Action(widget, "installed.select.0");
    var details = Snapshot(widget);
    Assert.Contains("last-good package remains reviewable",
        Text(details.Root, "installed.details.catalog-status").Text!);
    Assert.Equal(true, Button(details.Root, "installed.details.toggle").IsDisabled);
    await Action(widget, "back");

    var excess = Path.Combine(catalogRoot, "packages", "dev.test.quota", "9.0.0");
    Directory.Move(excess, Path.Combine(temp.Path, "quota-version-outside-catalog"));
    var restarted = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent-restarted")));
    await Activate(restarted);
    await Action(restarted, "open.installed-widgets");
    Assert.Contains("Quota widget", (await InstalledRows(restarted))[0].AccessibilityLabel!);
    await Action(widget, "refresh");
    var recovered = Snapshot(widget);
    Assert.Contains("Quota widget", (await InstalledRows(widget))[0].AccessibilityLabel!);
    Assert.True(!(await InstalledRows(widget))[0].AccessibilityLabel!
        .Contains("Last good", StringComparison.Ordinal),
        "Retry did not replace the last-good catalog projection.");
    Assert.DocumentEqual(retainedSettings, await Store(temp.Path).LoadAsync());
    Assert.Valid(limited);
    Assert.Valid(reactivated);
    Assert.Valid(details);
    Assert.Valid(recovered);
}

static async Task InstalledWidgetActivationReload()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    Assert.True((await InstalledRows(widget)).Count == 0,
        "Empty catalog unexpectedly contained an installed package.");

    WriteInstalledWidget(catalogRoot, "dev.test.later-review", "dev.publisher.later", "Later",
        [PlatformCapabilities.NetworkReadV1], []);
    await Task.Delay(80);
    Assert.True((await InstalledRows(widget)).Count == 0,
        "Settings polled the package catalog while already visible.");

    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, CancellationToken.None);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, CancellationToken.None);
    await widget.InitializationTask;
    Assert.True((await InstalledRows(widget)).Count == 1,
        "Installed package review did not reload on the next activation.");
}

static async Task IncompatibleInstalledWidget()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(catalogRoot, "dev.test.incompatible", "dev.publisher.future", "Future",
        [], [], hostApi: new HostApiRange("2.0", 2));
    var catalog = new WidgetCatalog(catalogRoot);
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.installed-widgets");
    Assert.Contains("Incompatible", (await InstalledRows(widget))[0].AccessibilityLabel!);
    await Action(widget, "installed.select.0");
    var details = Snapshot(widget);
    Assert.Equal(true, Button(details.Root, "installed.details.toggle").IsDisabled);
    Assert.Equal("installed.details.back", details.InitialFocusId);
    Assert.Contains("Requires host API 2", Text(details.Root, "installed.details.compatibility").Text!);
    await Action(widget, "installed.toggle");
    Assert.Equal(false, (await catalog.DiscoverAsync()).Widgets.Single().Enabled);
    Assert.Valid(details);
}

static async Task PermissionScopesAreScrollable()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    for (var index = 0; index < 5; index++)
        WriteInstalledWidget(catalogRoot, $"dev.test.widget{index}", $"dev.publisher{index}",
            $"Widget {index}", [PlatformCapabilities.AudioSessionsReadV1],
            [PlatformCapabilities.AudioSessionsControlV1]);
    WriteInstalledWidget(catalogRoot, "dev.test.widget5", "dev.publisher5", "Widget 5",
        [
            PlatformCapabilities.AudioOutputReadV1,
            PlatformCapabilities.AudioSessionsReadV1,
            PlatformCapabilities.AudioDevicesReadV1,
            PlatformCapabilities.AudioInputReadV1,
        ],
        [
            PlatformCapabilities.AudioOutputControlV1,
            PlatformCapabilities.AudioSessionsControlV1,
            PlatformCapabilities.AudioInputControlV1,
        ]);
    var widget = CreateWithPermissions(temp.Path, catalogRoot, new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.permissions");
    var packages = Snapshot(widget);
    Assert.Equal("permissions.packages", packages.ActiveInputScopeId);
    Assert.Equal(ViewNodeKind.Stack, Scope(packages.Root, "permissions.packages").Kind);
    Assert.HasShortcut(packages.Root, "permissions.packages", ControllerButton.B, "back");
    Assert.True(!Scope(packages.Root, "permissions.packages").Shortcuts.Any(shortcut =>
        shortcut.Button is ControllerButton.LeftBumper or ControllerButton.RightBumper),
        "Permission package scrolling retained hidden page shortcuts.");
    Assert.Equal(6, Buttons(packages.Root).Count(button =>
        button.Id.StartsWith("permission.item.", StringComparison.Ordinal)));
    Assert.Equal("permission.item.0", packages.InitialFocusId);
    Assert.True(!Nodes(packages.Root).Any(node => node.Id == "permissions.page-label"),
        "Permission package paging label remained visible.");
    Assert.True(Buttons(packages.Root).Single(button => button.ActionId == "back").Id == "settings.back",
        "Permission package page must use the consistent header Back button.");

    await Action(widget, "permission.select.5");
    var capabilities = Snapshot(widget);
    Assert.Equal(SettingsPage.PackageCapabilities, widget.CurrentPage);
    Assert.Equal("capabilities.package", capabilities.ActiveInputScopeId);
    Assert.Equal(ViewNodeKind.Stack, Scope(capabilities.Root, "capabilities.package").Kind);
    Assert.HasShortcut(capabilities.Root, "capabilities.package", ControllerButton.B, "back");
    Assert.Equal(7, Buttons(capabilities.Root).Count(button =>
        button.Id.StartsWith("capability.item.", StringComparison.Ordinal)));
    Assert.True(!Nodes(capabilities.Root).Any(node => node.Id == "capabilities.page-label"),
        "Capability paging label remained visible.");
    Assert.True(Buttons(capabilities.Root).Single(button => button.ActionId == "back").Id == "settings.back",
        "Capability list must use the consistent header Back button.");
    Assert.Contains("Required", Button(capabilities.Root, "capability.item.0").Text!);
    Assert.Contains("Optional", Button(capabilities.Root, "capability.item.4").Text!);
    Assert.Contains("Not decided", Button(capabilities.Root, "capability.item.0").Text!);

    await Action(widget, "capability.select.6");
    var decision = Snapshot(widget);
    Assert.Equal("capability.decision", decision.ActiveInputScopeId);
    Assert.Equal(ViewNodeKind.Stack, Scope(decision.Root, "capability.decision").Kind);
    Assert.HasShortcut(decision.Root, "capability.decision", ControllerButton.B, "back");
    Assert.True(Buttons(decision.Root).Any(button => button.Id == "capability.grant"),
        "Grant confirmation action is missing.");
    Assert.True(Buttons(decision.Root).Single(button => button.ActionId == "back").Id == "settings.back",
        "Capability decision must use the consistent header Back button.");
    await Action(widget, "back");
    Assert.Equal(SettingsPage.PackageCapabilities, widget.CurrentPage);
    var restoredCapabilities = Snapshot(widget);
    Assert.True(restoredCapabilities.InitialFocusId == "capability.item.6",
        "Capability Back did not restore the previously selected capability.");
    await Action(widget, "back");
    Assert.Equal(SettingsPage.Permissions, widget.CurrentPage);
    var restoredPackages = Snapshot(widget);
    Assert.True(restoredPackages.InitialFocusId == "permission.item.5",
        "Permission Back did not restore the previously selected package.");
    Assert.Valid(packages);
    Assert.Valid(capabilities);
    Assert.Valid(decision);
}

static async Task PermissionModelIsClear()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(catalogRoot, "dev.test.network", "dev.publisher.network", "Network helper",
        [PlatformCapabilities.NetworkWifiReadV1],
        [PlatformCapabilities.NetworkWifiConnectV1]);
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);

    await Action(widget, "open.permissions");
    var packages = Snapshot(widget);
    Assert.Contains("request", Text(packages.Root, "permissions.help").Text!);
    Assert.Contains("not permission", Text(packages.Root, "permissions.help").Text!);
    Assert.Contains("host enforces", Text(packages.Root, "permissions.help").Text!);
    Assert.Contains("Windows may separately require", Text(packages.Root, "permissions.system-help").Text!);
    Assert.Contains("1 required · 1 optional", Button(packages.Root, "permission.item.0").Text!);

    await Action(widget, "permission.select.0");
    var capabilities = Snapshot(widget);
    Assert.Contains("Neither type is allowed automatically",
        Text(capabilities.Root, "capabilities.help").Text!);
    Assert.Contains("Required", Button(capabilities.Root, "capability.item.0").Text!);
    Assert.Contains("access is blocked", Button(capabilities.Root, "capability.item.0").Text!);
    Assert.Contains("Optional", Button(capabilities.Root, "capability.item.1").Text!);

    await Action(widget, "capability.select.0");
    var decision = Snapshot(widget);
    Assert.Contains("Windows precise-location permission",
        Text(decision.Root, "capability.description").Text!);
    Assert.Contains("widget identity", Text(decision.Root, "capability.enforcement").Text!);
    Assert.Contains(PlatformCapabilities.NetworkWifiReadV1,
        Text(decision.Root, "capability.technical-id").Text!);
    Assert.Equal("Allow access", Button(decision.Root, "capability.grant").Text);
    Assert.Equal("Block access", Button(decision.Root, "capability.deny").Text);

    await Action(widget, "back");
    await Action(widget, "capability.select.1");
    var optional = Snapshot(widget);
    Assert.Contains("cannot read saved passwords",
        Text(optional.Root, "capability.description").Text!);
    Assert.Valid(packages);
    Assert.Valid(capabilities);
    Assert.Valid(decision);
    Assert.Valid(optional);
}

static async Task AppLibraryPermissionCopy()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(catalogRoot, "dev.test.launcher", "dev.publisher.launcher", "Launcher",
        [PlatformCapabilities.AppLibraryReadV1], [
            PlatformCapabilities.AppLibraryLaunchV1,
            PlatformCapabilities.AppRunningReadV1,
            PlatformCapabilities.AppRunningRegisterV1,
        ]);
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.permissions");
    await Action(widget, "permission.select.0");
    var capabilities = Snapshot(widget);
    Assert.Contains("See your app library", Button(capabilities.Root, "capability.item.0").Text!);
    await Action(widget, "capability.select.0");
    var decision = Snapshot(widget);
    var description = Text(decision.Root, "capability.description").Text!;
    Assert.Contains("opaque IDs", description);
    Assert.Contains("never receive paths", description);
    Assert.Contains("launch authority", description);
    await Action(widget, "back");
    var launchCapabilities = Snapshot(widget);
    Assert.Contains("Launch app library items",
        Button(launchCapabilities.Root, "capability.item.1").Text!);
    Assert.Contains("See visible running apps",
        Button(launchCapabilities.Root, "capability.item.2").Text!);
    Assert.Contains("Remember running apps",
        Button(launchCapabilities.Root, "capability.item.3").Text!);
    await Action(widget, "capability.select.1");
    var launchDecision = Snapshot(widget);
    var launchDescription = Text(launchDecision.Root, "capability.description").Text!;
    Assert.Contains("trusted host rechecks", launchDescription);
    Assert.Contains("cannot supply paths", launchDescription);
    Assert.Contains("foreground-window commands", launchDescription);
    await Action(widget, "back");
    await Action(widget, "capability.select.3");
    var registerDecision = Snapshot(widget);
    var registerDescription = Text(
        registerDecision.Root, "capability.description").Text!;
    Assert.Contains("explicit action", registerDescription);
    Assert.Contains("privately stores", registerDescription);
    Assert.Contains("file identity", registerDescription);
    Assert.Contains("cannot supply paths", registerDescription);
    Assert.Contains("this package's portable record", registerDescription);
    Assert.Valid(capabilities);
    Assert.Valid(decision);
    Assert.Valid(launchCapabilities);
    Assert.Valid(launchDecision);
    Assert.Valid(registerDecision);
}

static async Task CommunityServicePermissionCopy()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(catalogRoot, "dev.test.companion", "dev.publisher.companion", "Companion",
        ["network.loopback:13091"], [PlatformCapabilities.PrivateSecretsV1]);
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.permissions");
    await Action(widget, "permission.select.0");
    var capabilities = Snapshot(widget);
    Assert.Contains("Access local app on port 13091",
        Button(capabilities.Root, "capability.item.0").Text!);
    await Action(widget, "capability.select.0");
    var loopback = Snapshot(widget);
    var loopbackDescription = Text(loopback.Root, "capability.description").Text!;
    Assert.Contains("only 127.0.0.1:13091", loopbackDescription);
    Assert.Contains("cannot choose another host or port", loopbackDescription);
    Assert.Contains("host-issued dashboard gesture", loopbackDescription);
    await Action(widget, "back");
    await Action(widget, "capability.select.1");
    var secrets = Snapshot(widget);
    var secretsDescription = Text(secrets.Root, "capability.description").Text!;
    Assert.Contains("never returned to widget code", secretsDescription);
    Assert.Contains("Windows Credential Manager", secretsDescription);
    Assert.Contains("same package publisher", secretsDescription);
    Assert.Valid(capabilities);
    Assert.Valid(loopback);
    Assert.Valid(secrets);
}

static async Task BluetoothPermissionCopy()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    WriteInstalledWidget(catalogRoot, "dev.test.bluetooth", "dev.publisher.bluetooth", "Bluetooth helper",
        [PlatformCapabilities.NetworkBluetoothReadV1],
        [PlatformCapabilities.NetworkBluetoothRadioControlV1,
         PlatformCapabilities.NetworkBluetoothUnpairV1]);
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.permissions");
    await Action(widget, "permission.select.0");
    await Action(widget, "capability.select.0");
    var read = Snapshot(widget);
    Assert.Contains("addresses", Text(read.Root, "capability.description").Text!);
    Assert.Contains("device IDs", Text(read.Root, "capability.description").Text!);
    await Action(widget, "back");
    await Action(widget, "capability.select.1");
    var control = Snapshot(widget);
    Assert.Contains("hardware switches", Text(control.Root, "capability.description").Text!);
    Assert.Contains("device policy", Text(control.Root, "capability.description").Text!);
    await Action(widget, "back");
    await Action(widget, "capability.select.2");
    var removal = Snapshot(widget);
    Assert.Equal("Remove Bluetooth pairings",
        Text(removal.Root, "capability.heading").Text);
    Assert.Contains("explicit confirmation",
        Text(removal.Root, "capability.description").Text!);
    Assert.Contains("opaque ID", Text(removal.Root, "capability.description").Text!);
    Assert.Valid(read);
    Assert.Valid(control);
    Assert.Valid(removal);
}

static async Task GrantAndRevoke()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    WriteInstalledWidget(catalogRoot, "dev.test.audio", "dev.publisher.audio", "Audio",
        [PlatformCapabilities.AudioSessionsReadV1], []);
    var authority = InstalledAuthority(catalogRoot, "dev.test.audio");
    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent);
    var invalidations = 0;
    widget.Invalidated += (_, _) => invalidations++;
    await Activate(widget);
    await Action(widget, "capability.grant");
    Assert.Equal((ConsentDecision?)null, await consent.GetDecisionAsync(
        new("dev.test.audio", "dev.publisher.audio", "test"),
        PlatformCapabilities.AudioSessionsReadV1));
    await Action(widget, "open.permissions");
    await Action(widget, "permission.select.0");
    await Action(widget, "capability.select.0");
    Assert.Equal((ConsentDecision?)null, await consent.GetDecisionAsync(
        new("dev.test.audio", "dev.publisher.audio", "test"),
        PlatformCapabilities.AudioSessionsReadV1));
    var confirmation = Text(Snapshot(widget).Root, "capability.confirmation").Text!;
    Assert.Contains("Confirm granting", confirmation);
    Assert.Contains("unsigned Audio", confirmation);
    Assert.Contains("publisher dev.publisher.audio is unverified", confirmation);
    Assert.Contains("SHA-256", confirmation);

    var beforeGrant = invalidations;
    await Action(widget, "capability.grant");
    Assert.Equal(ConsentDecision.Grant, await consent.GetDecisionAsync(
        new("dev.test.audio", authority, "test"),
        PlatformCapabilities.AudioSessionsReadV1));
    Assert.Equal((ConsentDecision?)null, await consent.GetDecisionAsync(
        new("dev.test.audio", "dev.publisher.audio", "test"),
        PlatformCapabilities.AudioSessionsReadV1));
    Assert.Contains("Granted", Text(Snapshot(widget).Root, "capability.state").Text!);
    Assert.True(invalidations > beforeGrant, "Grant did not invalidate Settings UI.");

    await Action(widget, "capability.deny");
    Assert.Equal(ConsentDecision.Deny, await consent.GetDecisionAsync(
        new("dev.test.audio", authority, "test"),
        PlatformCapabilities.AudioSessionsReadV1));
    Assert.Contains("Denied", Text(Snapshot(widget).Root, "capability.state").Text!);
}

static async Task PublisherIsolation()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    const string packageId = "dev.test.network";
    WriteInstalledWidget(catalogRoot, packageId, "dev.publisher.real", "Network",
        [PlatformCapabilities.NetworkReadV1], []);
    var authority = InstalledAuthority(catalogRoot, packageId);
    await consent.SetDecisionAsync(new(packageId, "dev.publisher.impostor", "test"),
        PlatformCapabilities.NetworkReadV1, ConsentDecision.Grant);
    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent);
    await Activate(widget);
    await Action(widget, "open.permissions");
    await Action(widget, "permission.select.0");
    Assert.Contains("Not decided", Button(Snapshot(widget).Root, "capability.item.0").Text!);
    await Action(widget, "capability.select.0");
    await Action(widget, "capability.grant");
    Assert.Equal(ConsentDecision.Grant, await consent.GetDecisionAsync(
        new(packageId, authority, "test"), PlatformCapabilities.NetworkReadV1));
    Assert.Equal(ConsentDecision.Grant, await consent.GetDecisionAsync(
        new(packageId, "dev.publisher.impostor", "test"), PlatformCapabilities.NetworkReadV1));
    Assert.Equal(2, (await consent.LoadAsync()).Entries.Count);
}

static async Task UndeclaredCapabilitiesAreHidden()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    WriteInstalledWidget(catalogRoot, "dev.test.minimal", "dev.publisher.minimal", "Minimal",
        [PlatformCapabilities.AudioSessionsReadV1], ["network.client:example.test"]);
    await consent.SetDecisionAsync(new("dev.test.minimal", "dev.publisher.minimal", "test"),
        PlatformCapabilities.AudioSessionsControlV1, ConsentDecision.Grant);
    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent);
    await Activate(widget);
    await Action(widget, "open.permissions");
    var packages = Snapshot(widget);
    var review = Button(packages.Root, "permissions.diagnostics.open");
    Assert.Contains("1 requests · 1 saved decisions", review.Text!);
    Assert.True(!Nodes(packages.Root).Any(node =>
        node.Id.StartsWith("permission-diagnostics.", StringComparison.Ordinal)),
        "Permission details leaked inline ahead of the package controls.");

    await Action(widget, "open.permission-diagnostics");
    var diagnostics = Snapshot(widget);
    Assert.Equal(SettingsPage.PermissionDiagnostics, widget.CurrentPage);
    Assert.HasShortcut(diagnostics.Root, "permission-diagnostics.page", ControllerButton.B, "back");
    Assert.True(Buttons(diagnostics.Root).Single(button => button.ActionId == "back").Id == "settings.back",
        "Diagnostic review rendered a redundant Back action.");
    var diagnosticRows = Buttons(diagnostics.Root)
        .Where(button => button.Id.StartsWith("permission-diagnostics.unknown.", StringComparison.Ordinal) ||
                         button.Id.StartsWith("permission-diagnostics.inactive.", StringComparison.Ordinal))
        .ToArray();
    Assert.Equal(2, diagnosticRows.Length);
    Assert.True(diagnosticRows.All(row => row.IsDisabled is true),
        "Read-only permission diagnostics became actionable.");
    var unknown = diagnosticRows.Single(row =>
        row.Id.StartsWith("permission-diagnostics.unknown.", StringComparison.Ordinal)).Text!;
    Assert.Contains("Minimal", unknown);
    Assert.Contains("network.client:example.test", unknown);
    Assert.Contains("optional", unknown);
    var inactive = diagnosticRows.Single(row =>
        row.Id.StartsWith("permission-diagnostics.inactive.", StringComparison.Ordinal)).Text!;
    Assert.Contains("Minimal", inactive);
    Assert.Contains("Control audio sessions", inactive);
    Assert.Contains(PlatformCapabilities.AudioSessionsControlV1, inactive);
    Assert.Contains("Grant", inactive);
    Assert.Contains("dev.publisher.minimal", inactive);
    Assert.Equal(diagnosticRows[0].Id, diagnostics.InitialFocusId);
    Assert.Equal(diagnosticRows[1].Id, diagnosticRows[0].Focus!.Down);
    Assert.Equal(diagnosticRows[0].Id, diagnosticRows[1].Focus!.Up);
    Assert.Valid(diagnostics);

    await Action(widget, "back");
    var restoredPackages = Snapshot(widget);
    Assert.Equal(SettingsPage.Permissions, widget.CurrentPage);
    Assert.Equal("permissions.diagnostics.open", restoredPackages.InitialFocusId);
    await Action(widget, "permission.select.0");
    var capabilities = Snapshot(widget);
    Assert.Equal(1, Buttons(capabilities.Root).Count(button =>
        button.Id.StartsWith("capability.item.", StringComparison.Ordinal)));
    Assert.True(!Nodes(capabilities.Root).Any(node =>
        node.Text?.Contains("Control audio", StringComparison.OrdinalIgnoreCase) == true),
        "Undeclared stored grant became actionable.");
}

static async Task PermissionDiagnosticsAreBounded()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    var unknown = Enumerable.Range(0, 12)
        .Select(index => index == 0
            ? "network.client:" + new string('a', 113)
            : $"network.client:diagnostic-{index:D2}.example")
        .ToArray();
    const string packageId = "dev.test.diagnostics";
    WriteInstalledWidget(catalogRoot, packageId, "dev.publisher.current",
        "Helper " + new string('N', 73),
        [PlatformCapabilities.AudioSessionsReadV1], unknown);
    for (var index = 0; index < 12; index++)
    {
        await consent.SetDecisionAsync(
            new(packageId, $"dev.publisher.retired{index:D2}", "test"),
            PlatformCapabilities.AudioSessionsControlV1,
            index % 2 == 0 ? ConsentDecision.Grant : ConsentDecision.Deny);
    }

    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent);
    await Activate(widget);
    await Action(widget, "open.permissions");
    var packages = Snapshot(widget);
    Assert.Contains("12 requests · 12 saved decisions",
        Button(packages.Root, "permissions.diagnostics.open").Text!);
    await Action(widget, "open.permission-diagnostics");
    var diagnostics = Snapshot(widget);
    var rows = Buttons(diagnostics.Root).Where(button => button.Id.StartsWith("permission-diagnostics.", StringComparison.Ordinal)).ToArray();
    var exactDetails = rows.Where(row =>
        row.Id.StartsWith("permission-diagnostics.unknown.", StringComparison.Ordinal) ||
        row.Id.StartsWith("permission-diagnostics.inactive.", StringComparison.Ordinal)).ToArray();
    Assert.Equal(16, exactDetails.Length);
    Assert.Equal(12, exactDetails.Count(row =>
        row.Id.StartsWith("permission-diagnostics.unknown.", StringComparison.Ordinal)));
    Assert.Equal(4, exactDetails.Count(row =>
        row.Id.StartsWith("permission-diagnostics.inactive.", StringComparison.Ordinal)));
    Assert.Contains("8 more", Button(diagnostics.Root, "permission-diagnostics.more").Text!);
    Assert.True(rows.All(row => row.IsDisabled is true),
        "Permission diagnostic review exposed an actionable row.");
    Assert.Equal(rows[0].Id, diagnostics.InitialFocusId);
    for (var index = 0; index < rows.Length; index++)
    {
        Assert.Equal(index == 0 ? "settings.back" : rows[index - 1].Id, rows[index].Focus!.Up);
        Assert.Equal(index == rows.Length - 1 ? null : rows[index + 1].Id,
            rows[index].Focus!.Down);
    }
    Assert.Equal(rows.Length, rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count());
    Assert.True(Nodes(diagnostics.Root).All(node =>
            (node.Text?.Length ?? 0) < 4096 &&
            (node.AccessibilityLabel?.Length ?? 0) < 4096 &&
            !(node.Text?.Contains('\n') ?? false) &&
            !(node.Text?.Contains('\u202E') ?? false)),
        "Diagnostic display or accessibility text escaped its one-line protocol budget.");
    var retiredAuthorities = exactDetails
        .Where(row => row.Id.StartsWith("permission-diagnostics.inactive.", StringComparison.Ordinal))
        .Select(row => row.Text!)
        .ToArray();
    Assert.True(retiredAuthorities.All(text => text.Contains("authority dev.publisher.retired", StringComparison.Ordinal)),
        "Exact retired publisher authority was not visible.");
    Assert.Equal(retiredAuthorities.Length,
        retiredAuthorities.Distinct(StringComparer.Ordinal).Count());
    var rerendered = Snapshot(widget);
    Assert.SequenceEqual(rows.Select(row => row.Id), Buttons(rerendered.Root)
        .Where(row => row.Id.StartsWith("permission-diagnostics.", StringComparison.Ordinal)).Select(row => row.Id));
    Assert.Valid(diagnostics);
    Assert.Valid(rerendered);
}

static async Task TruncatedPermissionCatalogSuppressesClassification()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    for (var index = 0; index < 257; index++)
    {
        WriteInstalledWidget(catalogRoot, $"dev.test.widget{index:D3}",
            $"dev.publisher.widget{index:D3}", $"Widget {index:D3}",
            [PlatformCapabilities.AudioSessionsReadV1], []);
    }
    var catalogOptions = new WidgetCatalogOptions
    {
        MaximumInstalledWidgetIds = 300,
    };
    var omittedId = "dev.test.widget256";
    await consent.SetDecisionAsync(new(omittedId,
            InstalledAuthority(catalogRoot, omittedId, options: catalogOptions), "test"),
        PlatformCapabilities.AudioSessionsReadV1, ConsentDecision.Grant);

    var widget = CreateWithPermissions(
        temp.Path,
        catalogRoot,
        consent,
        catalogOptions: catalogOptions);
    await Activate(widget);
    await Action(widget, "open.permissions");
    var packages = Snapshot(widget);
    var review = Button(packages.Root, "permissions.diagnostics.open");
    Assert.Contains("inactive classification unavailable", review.Text!);
    Assert.True(!review.Text!.Contains("saved decisions", StringComparison.OrdinalIgnoreCase),
        "An incomplete catalog reported a false inactive-decision count.");
    await Action(widget, "open.permission-diagnostics");
    var diagnostics = Snapshot(widget);
    Assert.True(Buttons(diagnostics.Root).Any(button =>
        button.Id == "permission-diagnostics.classification-unavailable"),
        "The review did not explain why inactive classification was unavailable.");
    Assert.True(!Buttons(diagnostics.Root).Any(button =>
        button.Id.StartsWith("permission-diagnostics.inactive.", StringComparison.Ordinal)),
        "A truncated catalog classified a potentially active decision as inactive.");
    Assert.Valid(packages);
    Assert.Valid(diagnostics);
}

static async Task MalformedPermissionStateFailsClosed()
{
    using var temp = new TemporaryDirectory();
    var badCatalog = Path.Combine(temp.Path, "bad-catalog");
    var badPackage = Path.Combine(badCatalog, "packages", "dev.test.bad", "1.0.0");
    Directory.CreateDirectory(badPackage);
    await File.WriteAllTextAsync(Path.Combine(badPackage, "manifest.json"), "{ invalid");
    var widget = CreateWithPermissions(temp.Path, badCatalog,
        new ConsentStore(Path.Combine(temp.Path, "consent-a")));
    await Activate(widget);
    await Action(widget, "open.permissions");
    var catalogFailure = Snapshot(widget);
    Assert.Contains("invalid_manifest", Text(catalogFailure.Root, "permissions.help").Text!);
    Assert.True(!Buttons(catalogFailure.Root).Any(button =>
        button.Id.StartsWith("permission.item.", StringComparison.Ordinal)),
        "Malformed catalog exposed actionable packages.");
    Assert.Contains("inactive classification unavailable",
        Button(catalogFailure.Root, "permissions.diagnostics.open").Text!);
    await Action(widget, "open.permission-diagnostics");
    var catalogDiagnostics = Snapshot(widget);
    Assert.True(Buttons(catalogDiagnostics.Root).Any(button =>
        button.Id == "permission-diagnostics.classification-unavailable"),
        "Malformed catalog did not expose the bounded classification warning.");
    Assert.True(!Buttons(catalogDiagnostics.Root).Any(button =>
        button.Id.StartsWith("permission-diagnostics.inactive.", StringComparison.Ordinal)),
        "Malformed catalog produced an unsafe inactive-decision classification.");
    Assert.Valid(catalogFailure);
    Assert.Valid(catalogDiagnostics);

    var validCatalog = Path.Combine(temp.Path, "valid-catalog");
    WriteInstalledWidget(validCatalog, "dev.test.valid", "dev.publisher.valid", "Valid",
        [PlatformCapabilities.AudioSessionsReadV1], []);
    var consentRoot = Path.Combine(temp.Path, "consent-b");
    Directory.CreateDirectory(consentRoot);
    await File.WriteAllTextAsync(Path.Combine(consentRoot, "consent-v1.json"), "{ invalid");
    var consentFailureWidget = CreateWithPermissions(Path.Combine(temp.Path, "settings-b"),
        validCatalog, new ConsentStore(consentRoot));
    await Activate(consentFailureWidget);
    await Action(consentFailureWidget, "open.permissions");
    var invalidConsentPackages = Snapshot(consentFailureWidget);
    Assert.Contains("inactive classification unavailable",
        Button(invalidConsentPackages.Root, "permissions.diagnostics.open").Text!);
    await Action(consentFailureWidget, "permission.select.0");
    var consentFailure = Snapshot(consentFailureWidget);
    Assert.Contains("invalid_consent", Text(consentFailure.Root, "capabilities.diagnostic").Text!);
    Assert.Equal(true, Button(consentFailure.Root, "capability.item.0").IsDisabled);
}

static async Task RetiredConsentMigration()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    const string packageId = "dev.test.current";
    const string publisherId = "dev.publisher.current";
    WriteInstalledWidget(catalogRoot, packageId, publisherId, "Current",
        [PlatformCapabilities.AudioSessionsReadV1], []);
    var authorityPublisher = InstalledAuthority(catalogRoot, packageId, "1.0.0");
    var consentRoot = Path.Combine(temp.Path, "consent");
    Directory.CreateDirectory(consentRoot);
    var retiredCapabilities = new[]
    {
        "external.spotify.authorization.v1",
        "external.spotify.configuration.v1",
        "external.spotify.local-playback.v1",
        "external.spotify.playback.control.v1",
        "external.spotify.playback.read.v1",
        "external.spotify.playlists.read.v1",
    };
    var retiredEntries = string.Join(",\n",
        retiredCapabilities.Select((capabilityId, index) =>
            $$"""{"packageId":"dev.retired.settings.{{index % 2}}","publisherId":"dev.retired.publisher.{{index % 3}}","capabilityId":"{{capabilityId}}","decision":"{{(index % 2 == 0 ? "grant" : "deny")}}"}"""));
    await File.WriteAllTextAsync(Path.Combine(consentRoot, "consent-v1.json"),
        $$"""
        {"schemaVersion":1,"revision":8,"entries":[
          {"packageId":"{{packageId}}","publisherId":"{{authorityPublisher}}","capabilityId":"system.audio.sessions.read.v1","decision":"grant"},
          {{retiredEntries}},
          {"packageId":"widgetrail.firstparty.recent-apps","publisherId":"widgetrail.firstparty","capabilityId":"system.activity.recent.activate.v1","decision":"grant"}
        ]}
        """);

    var widget = CreateWithPermissions(temp.Path, catalogRoot, new ConsentStore(consentRoot));
    await Activate(widget);
    await Action(widget, "open.permissions");
    var packages = Snapshot(widget);
    Assert.True(!Text(packages.Root, "permissions.help").Text!
        .Contains("invalid_consent", StringComparison.Ordinal),
        "Retired capability left the permission catalog in invalid_consent.");
    await Action(widget, "permission.select.0");
    var capabilities = Snapshot(widget);
    var current = Button(capabilities.Root, "capability.item.0");
    Assert.Equal(false, current.IsDisabled is true);
    Assert.Contains("Granted by you", current.Text!);

    var migrated = await new ConsentStore(consentRoot).LoadAsync();
    Assert.Equal(1, migrated.Entries.Count);
    Assert.Equal(PlatformCapabilities.AudioSessionsReadV1,
        migrated.Entries.Single().CapabilityId);
}

static async Task PermissionActivationReload()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var widget = CreateWithPermissions(temp.Path, catalogRoot,
        new ConsentStore(Path.Combine(temp.Path, "consent")));
    await Activate(widget);
    await Action(widget, "open.permissions");
    Assert.True(!Buttons(Snapshot(widget).Root).Any(button =>
        button.Id.StartsWith("permission.item.", StringComparison.Ordinal)),
        "Empty catalog unexpectedly contained a package.");
    WriteInstalledWidget(catalogRoot, "dev.test.later", "dev.publisher.later", "Later",
        [PlatformCapabilities.NetworkReadV1], []);
    await Task.Delay(80);
    Assert.True(!Buttons(Snapshot(widget).Root).Any(button =>
        button.Id.StartsWith("permission.item.", StringComparison.Ordinal)),
        "Catalog changed without a new activation.");
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, CancellationToken.None);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, CancellationToken.None);
    await widget.InitializationTask;
    Assert.True(Buttons(Snapshot(widget).Root).Any(button => button.Id == "permission.item.0"),
        "Catalog did not reload on the next activation.");
}

static async Task FirstPartyIsNotAutoGranted()
{
    using var temp = new TemporaryDirectory();
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    WriteInstalledWidget(catalogRoot, "widgetrail.firstparty.example", "widgetrail.firstparty", "First party",
        [PlatformCapabilities.AudioSessionsReadV1], []);
    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent);
    await Activate(widget);
    Assert.Equal(0, (await consent.LoadAsync()).Entries.Count);
    await Action(widget, "open.permissions");
    await Action(widget, "permission.select.0");
    Assert.Contains("Not decided", Button(Snapshot(widget).Root, "capability.item.0").Text!);
}

static string InstalledAuthority(
    string catalogRoot,
    string packageId,
    string version = "1.0.0",
    WidgetCatalogOptions? options = null)
{
    var installed = new WidgetCatalog(catalogRoot, options).DiscoverAsync()
        .GetAwaiter().GetResult().Widgets
        .Single(widget => widget.Id == packageId).Versions
        .Single(item => string.Equals(
            item.Version.ToString(), version, StringComparison.Ordinal));
    return InstalledWidgetAuthority.PublisherId(installed);
}

static async Task BundledPermissionsAreDiscovered()
{
    using var temp = new TemporaryDirectory();
    var bundledRoot = Path.Combine(temp.Path, "runtime");
    var catalogRoot = Path.Combine(temp.Path, "catalog");
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    WriteBundledWidget(
        bundledRoot,
        "AudioMixer",
        "widgetrail.firstparty.audiomixer",
        "widgetrail.firstparty",
        "Audio Mixer",
        [PlatformCapabilities.AudioSessionsReadV1],
        [PlatformCapabilities.AudioSessionsControlV1]);
    WriteBundledWidget(
        bundledRoot,
        "NetworkControls",
        "widgetrail.firstparty.network-controls",
        "widgetrail.firstparty",
        "Network Controls",
        [PlatformCapabilities.NetworkReadV1],
        [PlatformCapabilities.NetworkSavedProfileSwitchV1]);
    var widget = CreateWithPermissions(temp.Path, catalogRoot, consent, bundledRoot);

    await Activate(widget);
    await Action(widget, "open.permissions");
    var packages = Snapshot(widget);
    Assert.Contains("Audio Mixer", Button(packages.Root, "permission.item.0").Text!);
    Assert.Contains("Network Controls", Button(packages.Root, "permission.item.1").Text!);
    await Action(widget, "permission.select.0");
    var capabilities = Snapshot(widget);
    Assert.Contains("Required", Button(capabilities.Root, "capability.item.0").Text!);
    Assert.Contains("Optional", Button(capabilities.Root, "capability.item.1").Text!);
    Assert.Equal(0, (await consent.LoadAsync()).Entries.Count);

    await Action(widget, "back");
    await Action(widget, "permission.select.1");
    var networkCapabilities = Snapshot(widget);
    Assert.Contains("Required", Button(networkCapabilities.Root, "capability.item.0").Text!);
    Assert.Contains("Optional", Button(networkCapabilities.Root, "capability.item.1").Text!);
}

static Task WidgetDetailActionThemes()
{
    using var temp = new TemporaryDirectory();
    var catalog = new ThemeCatalog(new PlatformSettingsPaths(temp.Path));
    var project = ProjectDirectory();
    var package = WrssPackageLoader.LoadFile(
        Path.Combine(project, "styles", "default.wrss"), Path.Combine(project, "styles"));
    foreach (var theme in catalog.BuiltInThemes)
    {
        var compiled = ThemeLayerCompiler.Compile(catalog.BuiltInDefault.Package, package, theme.Package);
        Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
        var baseline = compiled.Theme!.Resolve(new WrssElement("button", null,
            new HashSet<string>(["secondary-button", "widget-detail-action"])));
        var muted = compiled.Theme.Resolve(new WrssElement("text", null,
            new HashSet<string>(["page-help"])));
        foreach (var actionClass in new[] { "setting-row", "primary-button", "secondary-button", "danger-button" })
        {
            var classes = new HashSet<string>([actionClass, "widget-detail-action"]);
            var enabled = compiled.Theme.Resolve(new WrssElement("button", null, classes));
            Assert.Equal(baseline.Get("background")?.Text, enabled.Get("background")?.Text);
            Assert.Equal(baseline.Get("border-color")?.Text, enabled.Get("border-color")?.Text);
            var disabled = compiled.Theme.Resolve(new WrssElement("button", null, classes,
                new HashSet<WrssPseudoState>([WrssPseudoState.Disabled])));
            Assert.Equal(muted.Get("color")?.Text, disabled.Get("color")?.Text);
            Assert.Equal("transparent", disabled.Get("border-color")?.Text);
            Assert.True(disabled.Get("background")?.Text != enabled.Get("background")?.Text,
                $"{theme.Descriptor.Id}: unavailable {actionClass} retained the enabled fill.");
            Assert.True(disabled.Get("color")?.Text != enabled.Get("color")?.Text,
                $"{theme.Descriptor.Id}: unavailable {actionClass} retained enabled ink.");
        }
    }
    return Task.CompletedTask;
}

static async Task ShippedAssetsValidate()
{
    var project = ProjectDirectory();
    var manifest = ManifestJson.Deserialize(await File.ReadAllBytesAsync(Path.Combine(project, "manifest.json")));
    var errors = WidgetManifestValidator.Validate(manifest);
    Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    var package = WrssPackageLoader.LoadFile(
        Path.Combine(project, "styles", "default.wrss"),
        Path.Combine(project, "styles"));
    var compiled = WrssThemeCompiler.Compile(package);
    Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
    var rootCategories = compiled.Theme!.Resolve(new WrssElement(
        "scroll", "settings.categories",
        new HashSet<string>(["root-category-list"], StringComparer.Ordinal)));
    Assert.Equal(1d, rootCategories.Get("flex-grow")?.Number);
    var nestedPage = compiled.Theme.Resolve(new WrssElement(
        "scroll", "diagnostics.page",
        new HashSet<string>(["settings-page"], StringComparer.Ordinal)));
    Assert.Equal(1d, nestedPage.Get("flex-grow")?.Number);
    var diagnosticArea = compiled.Theme.Resolve(new WrssElement(
        "text", "diagnostics.area.bridge",
        new HashSet<string>(["diagnostic-ok", "diagnostic-area"], StringComparer.Ordinal)));
    Assert.Equal("anywhere", diagnosticArea.Get("overflow-wrap")?.Text);
    Assert.Equal("8", diagnosticArea.Get("max-lines")?.Text);
    var diagnosticMetric = compiled.Theme.Resolve(new WrssElement(
        "text", "diagnostics.artwork.requests",
        new HashSet<string>(["wrail-code-text", "diagnostic-line", "diagnostic-metric"],
            StringComparer.Ordinal)));
    Assert.Equal("anywhere", diagnosticMetric.Get("overflow-wrap")?.Text);
    Assert.Equal("2", diagnosticMetric.Get("max-lines")?.Text);
    var releaseNotes = compiled.Theme.Resolve(new WrssElement(
        "text", "app-update.notes.text",
        new HashSet<string>(["app-update-notes"], StringComparer.Ordinal)));
    Assert.Equal("anywhere", releaseNotes.Get("overflow-wrap")?.Text);
    Assert.True(releaseNotes.Get("max-lines") is null, "Release notes must not inherit a line cap from helper text.");
}

static async Task ExportRendererFixture(string outputPath)
{
    using var temp = new TemporaryDirectory();
    await ExportRendererSnapshot(Snapshot(Create(temp.Path)), outputPath);
    var service = new InitializationDiagnostics();
    var widget = new SettingsWidget(Store(temp.Path), diagnostics: service);
    await widget.InitializeAsync(default);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
    await service.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
    try { await ExportRendererSnapshot(Snapshot(widget), outputPath + ".loading.json"); }
    finally
    {
        service.Release.TrySetResult(PlatformDiagnosticsSnapshot.Unavailable());
        await widget.InitializationTask;
        await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
    }
}

static async Task ExportRendererSnapshot(ViewSnapshot snapshot, string outputPath)
    => await ExportRendererSnapshotForTheme(snapshot, outputPath, ThemeIdentity.BuiltInMonoInk);

static async Task ExportRendererSnapshotForTheme(ViewSnapshot snapshot, string outputPath, string themeId)
{
    var validation = ViewSnapshotValidator.Validate(snapshot);
    Assert.Equal(0, validation.Count);
    var project = ProjectDirectory();
    var package = WrssPackageLoader.LoadFile(
        Path.Combine(project, "styles", "default.wrss"),
        Path.Combine(project, "styles"));
    using var temp = new TemporaryDirectory();
    var themes = new ThemeCatalog(new PlatformSettingsPaths(temp.Path));
    var compiled = ThemeLayerCompiler.Compile(themes.BuiltInDefault.Package, package, themes.Load(themeId, "1.0.0").Package);
    Assert.True(compiled.IsValid, string.Join(Environment.NewLine, compiled.Diagnostics));
    var renderStyles = BridgeRenderStyleResolver.Resolve(snapshot, compiled.Theme);
    using var snapshotDocument = JsonDocument.Parse(SnapshotJson.Serialize(snapshot));
    var options = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    var payload = JsonSerializer.Serialize(new
    {
        snapshot = snapshotDocument.RootElement.Clone(),
        renderStyles,
    }, options);
    var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
    await File.WriteAllTextAsync(outputPath, payload);
    Console.WriteLine($"Exported Settings renderer fixture to {outputPath}.");
}

static SettingsWidget Create(string root)
{
    var paths = new PlatformSettingsPaths(root);
    return new SettingsWidget(new PlatformSettingsStore(paths), new ThemeCatalog(paths), diagnostics: new SizingDiagnostics());
}

static SettingsWidget CreateWithPermissions(
    string settingsRoot,
    string catalogRoot,
    ConsentStore consentStore,
    string? bundledWidgetRoot = null,
    WidgetCatalogOptions? catalogOptions = null,
    IPlatformDiagnosticsService? diagnostics = null,
    IPlatformDiagnosticsService? readinessDiagnostics = null)
{
    var paths = new PlatformSettingsPaths(settingsRoot);
    return new SettingsWidget(
        new PlatformSettingsStore(paths),
        new ThemeCatalog(paths),
        new WidgetCatalog(catalogRoot, catalogOptions),
        consentStore,
        diagnostics,
        bundledWidgetRoot: bundledWidgetRoot,
        readinessDiagnostics: readinessDiagnostics);
}

static PlatformSettingsStore Store(string root) => new(new PlatformSettingsPaths(root));

static async Task Activate(SettingsWidget widget)
{
    await widget.InitializeAsync(CancellationToken.None);
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, CancellationToken.None);
    await widget.InitializationTask;
}

static async ValueTask Action(SettingsWidget widget, string action, string sourceElementId = "test")
{
    if (action.StartsWith("installed.select.", StringComparison.Ordinal) && int.TryParse(action["installed.select.".Length..], out var installed))
    { await OpenInstalledRow(widget, installed); return; }
    if (action.StartsWith("installed.builtin.select.", StringComparison.Ordinal) && int.TryParse(action["installed.builtin.select.".Length..], out var builtIn))
    { await OpenInstalledRow(widget, builtIn, true); return; }
    await widget.OnActionAsync(new WidgetActionEvent(action is "text.increase" or "text.decrease" or
        "interface.increase" or "interface.decrease" ? action + "@test-monitor" : action, sourceElementId));
}

static async Task<IReadOnlyList<ViewNode>> InstalledRows(SettingsWidget widget, bool builtIn = false)
{
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "settings-test");
    var list = Nodes(host.CurrentSnapshot.Root).SingleOrDefault(node => node.IndexedCollection is not null);
    if (list is null) return [];
    var rows = new List<ViewNode>();
    for (var start = 0; start < list.IndexedCollection!.Count; start += 16)
    {
        using var lease = await host.AcquireAsync(list.Id, start, Math.Min(16, list.IndexedCollection.Count - start));
        rows.AddRange(lease.Range.Items.Where(item => item.Key.StartsWith(builtIn ? "builtin." : "installed.", StringComparison.Ordinal)).Select(item => item.Root));
    }
    return rows;
}

static async Task OpenInstalledRow(SettingsWidget widget, int index, bool builtIn = false)
{
    await widget.SetLifecycleStateAsync(WidgetLifecycleState.Interactive, default);
    using var host = WidgetTestHost.CreateIndexedCollectionHost(widget, "settings-test");
    var list = Nodes(host.CurrentSnapshot.Root).Single(node => node.IndexedCollection is not null);
    var found = 0;
    for (var start = 0; start < list.IndexedCollection!.Count; start += 16)
    {
        using var lease = await host.AcquireAsync(list.Id, start, Math.Min(16, list.IndexedCollection.Count - start));
        foreach (var item in lease.Range.Items.Where(item => item.Key.StartsWith(builtIn ? "builtin." : "installed.", StringComparison.Ordinal)))
        {
            if (found++ != index) continue;
            Assert.True(lease.RouteAction(item.Key, ControllerButton.A) is not null, "Indexed row action was not admitted");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (widget.CurrentPage == SettingsPage.InstalledWidgets) await Task.Delay(10, timeout.Token);
            return;
        }
    }
    throw new InvalidOperationException("The requested installed row does not exist in the visible filter");
}

static ViewSnapshot Snapshot(SettingsWidget widget)
{
    try { return widget.Render().CreateSnapshot("settings-test", 1); }
    catch (ProtocolValidationException exception)
    {
        throw new InvalidOperationException(string.Join(Environment.NewLine, exception.Errors));
    }
}

static IEnumerable<ViewNode> Nodes(ViewNode node)
{
    yield return node;
    foreach (var child in node.Children)
    foreach (var descendant in Nodes(child))
        yield return descendant;
}

static IEnumerable<ViewNode> Buttons(ViewNode root) =>
    Nodes(root).Where(node => node.Kind == ViewNodeKind.Button);

static int ThemeIndex(SettingsWidget widget, string label) =>
    Nodes(Snapshot(widget).Root)
        .Where(node => node.Id.StartsWith("theme.item.", StringComparison.Ordinal) &&
                       node.Id.EndsWith(".label", StringComparison.Ordinal) && node.Text == label)
        .Select(node => int.Parse(node.Id.Split('.')[2], System.Globalization.CultureInfo.InvariantCulture))
        .First();

static ViewNode Button(ViewNode root, string id) =>
    Nodes(root).Single(node => node.Id == id && node.Kind is ViewNodeKind.Button or ViewNodeKind.ActionSurface);

static ViewNode Text(ViewNode root, string id) =>
    Nodes(root).Single(node => node.Id == id && node.Kind == ViewNodeKind.Text);

static ViewNode Scope(ViewNode root, string id) =>
    Nodes(root).Single(node => node.InputScopeId == id);

static void WriteTheme(string root, string id, string name, string version, bool valid)
{
    var directory = Path.Combine(new PlatformSettingsPaths(root).ThemesDirectory, id, version);
    Directory.CreateDirectory(directory);
    var manifestId = valid ? id : "dev.test.wrong";
    File.WriteAllText(Path.Combine(directory, "theme.json"),
        $$"""{"schemaVersion":1,"id":"{{manifestId}}","name":"{{name}}","version":"{{version}}","entryFile":"theme.wrss"}""");
    File.WriteAllText(Path.Combine(directory, "theme.wrss"), "button { color: #ffffff; }");
}

static void WriteInstalledWidget(
    string catalogRoot,
    string id,
    string publisher,
    string name,
    IReadOnlyList<string> required,
    IReadOnlyList<string> optional,
    HostApiRange? hostApi = null,
    IReadOnlyList<string>? architectures = null,
    string version = "1.0.0",
    bool fullTrust = false)
{
    var directory = Path.Combine(catalogRoot, "packages", id, version);
    var payload = Path.Combine(directory, "payload");
    Directory.CreateDirectory(payload);
    var manifest = new WidgetManifest
    {
        Id = id,
        Publisher = publisher,
        Name = name,
        Version = version,
        HostApi = hostApi ?? new("1.0", 1),
        Entrypoint = fullTrust
            ? new WidgetEntrypoint(
                WidgetEntrypointRuntimes.FullTrustApplicationV1,
                Executable: "payload/Independent.exe")
            : new WidgetEntrypoint(
                WidgetEntrypointRuntimes.DotNetWorker,
                "payload/Widget.dll", "Dev.Test.Widget"),
        Permissions = fullTrust ? [] : required,
        OptionalPermissions = fullTrust ? [] : optional,
        BackgroundPolicy = "suspend",
        ResourceRequest = new(32, 1),
        Architectures = architectures ?? ["x64"],
    };
    var errors = WidgetManifestValidator.Validate(manifest);
    Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    File.WriteAllBytes(Path.Combine(directory, "manifest.json"), ManifestJson.Serialize(manifest));
    File.WriteAllBytes(
        Path.Combine(payload, fullTrust ? "Independent.exe" : "Widget.dll"),
        [0x47, 0x42, 0x41]);
    InstalledPackageIntegrity.Seal(
        catalogRoot, directory, new WidgetCatalogOptions());
}

static void WriteBundledWidget(
    string bundledRoot,
    string directoryName,
    string id,
    string publisher,
    string name,
    IReadOnlyList<string> required,
    IReadOnlyList<string> optional)
{
    var directory = Path.Combine(bundledRoot, directoryName);
    Directory.CreateDirectory(directory);
    var manifest = new WidgetManifest
    {
        Id = id,
        Publisher = publisher,
        Name = name,
        Version = "1.0.0",
        HostApi = new("1.0", 1),
        Entrypoint = new("dotnet-worker", "payload/Widget.dll", "Dev.Test.Widget"),
        Permissions = required,
        OptionalPermissions = optional,
        BackgroundPolicy = "suspend",
        ResourceRequest = new(32, 1),
        Architectures = ["x64"],
    };
    var errors = WidgetManifestValidator.Validate(manifest);
    Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    File.WriteAllBytes(Path.Combine(directory, "manifest.json"), ManifestJson.Serialize(manifest));
}

static string ProjectDirectory()
{
    var current = new DirectoryInfo(AppContext.BaseDirectory);
    while (current is not null)
    {
        var candidate = Path.Combine(current.FullName, "src", "FirstPartyWidgets", "SettingsWidget");
        if (Directory.Exists(candidate)) return candidate;
        current = current.Parent;
    }
    throw new DirectoryNotFoundException("Could not locate SettingsWidget project directory.");
}

file sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "settings-widget-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
    }
}

file sealed class SequenceDiagnosticsService(params PlatformDiagnosticsSnapshot[] snapshots)
    : IPlatformDiagnosticsService
{
    private readonly PlatformDiagnosticsSnapshot[] _snapshots = snapshots;
    private int _requests;

    public int RequestCount => Volatile.Read(ref _requests);

    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = Interlocked.Increment(ref _requests);
        return ValueTask.FromResult(_snapshots[Math.Min(request - 1, _snapshots.Length - 1)]);
    }
}

file sealed class LocalDataDiagnosticsService(string selectedId) : IPlatformDiagnosticsService
{
    public int BuiltInInspectCount { get; private set; }
    public int BuiltInClearCount { get; private set; }
    public ValueTask<PlatformWidgetLocalDataInspection> InspectBuiltInWidgetLocalDataAsync(string packageId, CancellationToken cancellationToken = default)
    {
        BuiltInInspectCount++;
        return ValueTask.FromResult(new PlatformWidgetLocalDataInspection(packageId, "Built in", true, "local_data_present", new string('B', 64)));
    }
    public ValueTask<PlatformWidgetLocalDataClearResult> ClearBuiltInWidgetLocalDataAsync(string packageId, string confirmationToken, CancellationToken cancellationToken = default)
    {
        if (confirmationToken != new string('B', 64)) throw new InvalidOperationException("Wrong source token.");
        BuiltInClearCount++;
        return ValueTask.FromResult(new PlatformWidgetLocalDataClearResult(PlatformWidgetLocalDataClearStatus.Cleared, "cleared"));
    }
    private bool _selectedExists = true;
    public string Token { get; } = new('A', 64);
    public int InspectCount { get; private set; }
    public int ClearCount { get; private set; }
    public string? ClearedWidgetId { get; private set; }
    public bool NeighborExists { get; private set; } = true;

    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(PlatformDiagnosticsSnapshot.Unavailable());

    public ValueTask<PlatformWidgetLocalDataInspection> InspectWidgetLocalDataAsync(
        string widgetId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        InspectCount++;
        var exists = string.Equals(widgetId, selectedId, StringComparison.Ordinal)
            ? _selectedExists
            : NeighborExists;
        return ValueTask.FromResult(new PlatformWidgetLocalDataInspection(
            widgetId, widgetId, exists,
            exists ? "local_data_present" : "no_local_data",
            exists ? Token : null));
    }

    public ValueTask<PlatformWidgetLocalDataClearResult> ClearWidgetLocalDataAsync(
        string widgetId,
        string confirmationToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ClearCount++;
        ClearedWidgetId = widgetId;
        if (!string.Equals(widgetId, selectedId, StringComparison.Ordinal) ||
            !string.Equals(confirmationToken, Token, StringComparison.Ordinal))
            return ValueTask.FromResult(new PlatformWidgetLocalDataClearResult(
                PlatformWidgetLocalDataClearStatus.Stale, "confirmation_stale"));
        _selectedExists = false;
        return ValueTask.FromResult(new PlatformWidgetLocalDataClearResult(
            PlatformWidgetLocalDataClearStatus.Cleared, "cleared"));
    }
}

file sealed class UncertainUninstallDiagnostics(PlatformWidgetPackageUninstallInspection before,
    PlatformWidgetPackageUninstallInspection after,CancellationTokenSource? cancellation=null):IPlatformDiagnosticsService
{
    public int Calls{get;private set;}
    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(CancellationToken ct=default)=>ValueTask.FromResult(PlatformDiagnosticsSnapshot.Unavailable());
    public ValueTask<PlatformWidgetPackageUninstallInspection> InspectWidgetPackageUninstallAsync(string id,CancellationToken ct=default)
    {ct.ThrowIfCancellationRequested();return ValueTask.FromResult(Calls==0?before:after);}
    public ValueTask<PlatformWidgetPackageUninstallResult> UninstallWidgetPackageAsync(string id,string publisher,string version,string token,CancellationToken ct=default)
    {Calls++;if(cancellation is not null){cancellation.Cancel();throw new OperationCanceledException(ct);}throw new PlatformDiagnosticsException("diagnostics_timeout");}
}

file sealed class PackageUninstallDiagnosticsService(
    WidgetCatalog catalog,
    string privateStatePath,
    Task? inspectionGate = null) : IPlatformDiagnosticsService
{
    public int UninstallCount { get; private set; }
    public string? LastToken { get; private set; }
    public TaskCompletionSource FirstInspectionCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(PlatformDiagnosticsSnapshot.Unavailable());

    public async ValueTask<PlatformWidgetPackageUninstallInspection>
        InspectWidgetPackageUninstallAsync(
            string widgetId,
            CancellationToken cancellationToken = default)
    {
        if (inspectionGate is not null) await inspectionGate.WaitAsync(cancellationToken);
        var item = await catalog.InspectUninstallAsync(widgetId, cancellationToken);
        LastToken = item.ConfirmationToken;
        FirstInspectionCompleted.TrySetResult();
        return new(item.Id, item.Name, item.PublisherId, item.ActiveVersion.ToString(),
            item.VersionCount, !item.Enabled, item.Enabled ? "widget_enabled" : "ready",
            item.Enabled ? null : item.ConfirmationToken);
    }

    public async ValueTask<PlatformWidgetPackageUninstallResult> UninstallWidgetPackageAsync(
        string widgetId,
        string publisherId,
        string activeVersion,
        string confirmationToken,
        CancellationToken cancellationToken = default)
    {
        UninstallCount++;
        var result = await catalog.UninstallConfirmedAsync(
            widgetId, publisherId, Version.Parse(activeVersion), confirmationToken,
            cancellationToken);
        Assert.True(File.Exists(privateStatePath), "Package uninstall removed private state.");
        return new(PlatformWidgetPackageUninstallStatus.CleanupPending,
            "cleanup_pending");
    }
}

file sealed class AuthorityRecoveryDiagnosticsService(
    PlatformDiagnosticsSnapshot[] snapshots,
    PlatformAuthorityRecoveryRetryResult[]? results = null) : IPlatformDiagnosticsService
{
    private readonly PlatformDiagnosticsSnapshot[] _snapshots = snapshots;
    private readonly PlatformAuthorityRecoveryRetryResult[] _results = results ?? [];
    private readonly List<string> _retryTokens = [];
    private int _snapshotRequests;
    private int _retryRequests;

    public IReadOnlyList<string> RetryTokens
    {
        get { lock (_retryTokens) return _retryTokens.ToArray(); }
    }

    public int SnapshotRequests => Volatile.Read(ref _snapshotRequests);

    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var request = Interlocked.Increment(ref _snapshotRequests);
        return ValueTask.FromResult(
            _snapshots[Math.Min(request - 1, _snapshots.Length - 1)]);
    }

    public ValueTask<PlatformAuthorityRecoveryRetryResult> RetryAuthorityRecoveryAsync(
        string confirmationToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_retryTokens) _retryTokens.Add(confirmationToken);
        var request = Interlocked.Increment(ref _retryRequests);
        return ValueTask.FromResult(
            request <= _results.Length
                ? _results[request - 1]
                : PlatformAuthorityRecoveryRetryResult.Refused("retry_not_configured"));
    }
}

file sealed class CancelingAuthorityRecoveryDiagnosticsService(
    PlatformDiagnosticsSnapshot snapshot,
    CancellationTokenSource cancellation) : IPlatformDiagnosticsService
{
    private int _snapshotRequests;
    private int _retryRequests;

    public int SnapshotRequests => Volatile.Read(ref _snapshotRequests);
    public int RetryRequests => Volatile.Read(ref _retryRequests);

    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _snapshotRequests);
        return ValueTask.FromResult(snapshot);
    }

    public ValueTask<PlatformAuthorityRecoveryRetryResult> RetryAuthorityRecoveryAsync(
        string confirmationToken,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _retryRequests);
        cancellation.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException("Cancelled recovery unexpectedly continued.");
    }
}

file sealed class SlowIntentInspection : IPlatformDiagnosticsService
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(PlatformDiagnosticsSnapshot.Unavailable());
    public async ValueTask<PlatformWidgetLocalDataInspection> InspectWidgetLocalDataAsync(string id, CancellationToken cancellationToken = default)
    {
        Entered.TrySetResult();
        await Release.Task.WaitAsync(cancellationToken);
        return new(id, "Slow target", false, "no_local_data", null);
    }
}

file sealed class DelayedPackagePoll : IPlatformDiagnosticsService
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(PlatformDiagnosticsSnapshot.Unavailable());
    public async ValueTask<PlatformWidgetPackageNotification> TakeWidgetPackageNotificationAsync(CancellationToken cancellationToken = default)
    {
        Entered.TrySetResult();
        await Release.Task.WaitAsync(cancellationToken);
        return PlatformWidgetPackageNotification.Empty;
    }
}

file sealed class PausedDisplay : IPlatformDiagnosticsService
{
    private int reads;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async ValueTask<OverlayDisplayContext> GetOverlayDisplayAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Increment(ref reads) == 2)
        {
            Entered.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return new("old", "Old display");
        }
        return new("current", "Current display");
    }
    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(PlatformDiagnosticsSnapshot.Unavailable());
}

file sealed class NavigationLatencyDiagnostics(int delay) : IPlatformDiagnosticsService
{
    public int DisplayReads;
    public async ValueTask<OverlayDisplayContext> GetOverlayDisplayAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref DisplayReads);
        await Task.Delay(delay, cancellationToken);
        return new("test-monitor", "Test monitor");
    }
    public async ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await Task.Delay(delay, cancellationToken);
        return PlatformDiagnosticsSnapshot.Unavailable();
    }
}

file sealed class InitializationDiagnostics : IPlatformDiagnosticsService
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<PlatformDiagnosticsSnapshot> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public List<bool> Requests { get; } = [];
    public async ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        Entered.TrySetResult();
        return await Release.Task.WaitAsync(cancellationToken);
    }
    public ValueTask<ApplicationControlResult> RequestApplicationControlAsync(bool restart, CancellationToken cancellationToken = default)
    {
        Requests.Add(restart);
        return ValueTask.FromResult(new ApplicationControlResult(true));
    }
}

file static class Assert
{
    public static void DocumentEqual(
        PlatformSettingsDocument expected,
        PlatformSettingsDocument actual)
    {
        Equal(expected.SchemaVersion, actual.SchemaVersion);
        Equal(expected.Appearance.ThemeId, actual.Appearance.ThemeId);
        Equal(expected.Appearance.ThemeVersion, actual.Appearance.ThemeVersion);
        Equal(expected.Appearance.InterfaceScale, actual.Appearance.InterfaceScale);
        Equal(expected.Appearance.TextScale, actual.Appearance.TextScale);
        Equal(expected.Appearance.BackdropOpacity, actual.Appearance.BackdropOpacity);
        Equal(expected.Appearance.Motion, actual.Appearance.Motion);
        Equal(expected.Appearance.Contrast, actual.Appearance.Contrast);
        Equal(expected.Appearance.BoldText, actual.Appearance.BoldText);
        Equal(expected.Appearance.Transparency, actual.Appearance.Transparency);
        Equal(expected.Appearance.AnimateWidgetSwitching, actual.Appearance.AnimateWidgetSwitching);
        Equal(expected.Appearance.FocusAnimation, actual.Appearance.FocusAnimation);
        Equal(expected.Appearance.SectionAnimation, actual.Appearance.SectionAnimation);
        Equal(expected.Appearance.AnimateWidgetModals, actual.Appearance.AnimateWidgetModals);
        Equal(expected.Appearance.ModalAnimation, actual.Appearance.ModalAnimation);
        Equal(expected.Appearance.WidgetAnimationSpeed, actual.Appearance.WidgetAnimationSpeed);
        Equal(expected.Appearance.WidgetSurfaceAppearance, actual.Appearance.WidgetSurfaceAppearance);
        SequenceEqual(
            expected.Appearance.WidgetSurfaceAppearanceOverrides.OrderBy(
                pair => pair.Key,
                StringComparer.Ordinal),
            actual.Appearance.WidgetSurfaceAppearanceOverrides.OrderBy(
                pair => pair.Key,
                StringComparer.Ordinal));
    }

    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    public static void Contains(string expected, string actual)
    {
        if (!actual.Contains(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected '{actual}' to contain '{expected}'.");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException(
                $"Expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}].");
    }

    public static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T exception) { return exception; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    public static void Valid(ViewSnapshot snapshot)
    {
        var errors = ViewSnapshotValidator.Validate(snapshot);
        if (errors.Count != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
    }

    public static void HasShortcut(ViewNode root, string scopeId, ControllerButton button, string action)
    {
        var scope = Nodes(root).Single(node => node.InputScopeId == scopeId);
        if (!scope.Shortcuts.Any(item => item.Button == button && item.ActionId == action))
            throw new InvalidOperationException($"Scope '{scopeId}' lacks {button} -> {action}.");
    }

    private static IEnumerable<ViewNode> Nodes(ViewNode node)
    {
        yield return node;
        foreach (var child in node.Children)
        foreach (var descendant in Nodes(child))
            yield return descendant;
    }
}

file sealed class SizingDiagnostics : IPlatformDiagnosticsService
{
    public OverlayDisplayContext Display { get; set; } = new("test-monitor", "Test monitor");
    public ValueTask<OverlayDisplayContext> GetOverlayDisplayAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Display);
    public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(PlatformDiagnosticsSnapshot.Unavailable());
}
