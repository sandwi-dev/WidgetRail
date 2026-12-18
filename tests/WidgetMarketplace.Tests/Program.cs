using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformBroker;
using WidgetRail.PackageDistribution;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using Catalog = WidgetRail.WidgetCatalog.WidgetCatalog;

if (args is ["--probe-live-review"])
{
    var root = Path.Combine(Path.GetTempPath(), "wrail-marketplace-probe-" + Guid.NewGuid().ToString("N"));
    try
    {
        var catalog = new Catalog(root);
        await using (var service = new BridgeWidgetMarketplace(catalog, _ => Task.CompletedTask))
        {
            await service.HandleAsync(new("refresh"), default);
            var refreshed = await Wait(service, "completed", TimeSpan.FromSeconds(40));
            Console.WriteLine(JsonSerializer.Serialize(refreshed.Items.Select(i => new { i.Id, i.AvailableVersion, i.DownloadBytes })));
            await service.HandleAsync(new("download", PackageId: "widgetrail.samples.youtube-video"), default);
            var ready = await Wait(service, "review", TimeSpan.FromMinutes(3));
            var review = ready.Operation!.Review!;
            Console.WriteLine(JsonSerializer.Serialize(new { review.PackageId, review.Version, review.Compatible, review.FullTrust,
                review.RequiredPermissions, review.OptionalPermissions, review.Sha256 }));
            await service.HandleAsync(new("cancel", OperationId: ready.Operation.Id), default);
            Check((await catalog.DiscoverAsync()).Widgets.Count == 0, "Read-only probe installed a widget");
        }
        Check(!Directory.EnumerateFiles(root, "*.wrwidget", SearchOption.AllDirectories).Any(), "Probe retained a download");
        Console.WriteLine("Live metadata and archive review passed; no widget installed; download discarded.");
        return 0;
    }
    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
}

var tests = new (string Name, Func<Task> Run)[]
{
    ("Theme feed: bounded pages, coalescing, conditional refresh and offline restart", ThemeFeedTests.BrowseAndRecover),
    ("Catalogue rejects a corrupt first download and installs the verified remote package", ThemeFeedTests.RemoteThemeDownload),
    ("Catalogue preview, exact install, and explicit apply preserve appearance independently", ThemeFeedTests.ThemeOperations),
    ("Catalogue theme cancellation retires a pending download without an install", ThemeFeedTests.CancelInstall),
    ("Catalogue cache: freshness and conditional refresh", MarketplaceCacheTests.FreshnessAndValidators),
    ("Catalogue cache: bounded older release discovery", MarketplaceCacheTests.PaginationAndBound),
    ("Catalogue cache: removed pages invalidate old releases", MarketplaceCacheTests.PaginationShrinks),
    ("Catalogue cache: stale content and primary cooldown", MarketplaceCacheTests.CooldownAndStale),
    ("Catalogue cache: secondary limits back off without automatic retries", MarketplaceCacheTests.SecondaryBackoffAndNoAutomaticRetry),
    ("Catalogue cache: successful exhausted responses stop pagination", MarketplaceCacheTests.SuccessfulExhaustionStopsPagination),
    ("Catalogue cache: concurrent checks and waiter cancellation", MarketplaceCacheTests.CoalescingAndCancellation),
    ("Catalogue cache: malformed and oversized metadata", MarketplaceCacheTests.MalformedAndBoundedResponses),
    ("Catalogue cache: Last-Modified and unexpected unchanged response", MarketplaceCacheTests.LastModifiedAndUnexpected304),
    ("Catalogue cache: curated releases survive aging outside a bounded scan", MarketplaceCacheTests.RetainedCuratedAvailability),
    ("Catalogue cache: bridge preserves availability and refresh wire intent", MarketplaceCacheTests.BridgeAndWire),
    ("Batch updates require aggregate exact review and preserve preferences", MarketplaceBatchTests.ApprovalAndResults),
    ("Batch packages share a published checksum manifest within one review", MarketplaceBatchTests.SharedChecksumManifest),
    ("Failed checksum manifests are not retried for every package", MarketplaceBatchTests.ChecksumFailureDoesNotRetryPerPackage),
    ("Shared checksum metadata retains per-asset integrity and ambiguity checks", MarketplaceBatchTests.SharedChecksumsStillValidateEachAsset),
    ("Batch download failures retain successful work and retry only failed items", MarketplaceBatchTests.PartialFailureAndRetry),
    ("Batch cancellation retires downloaded reviews and pending network work", MarketplaceBatchTests.CancelDownloadAndReview),
    ("Batch cancellation after publication preserves the committed result", MarketplaceBatchTests.CancelAfterCommit),
    ("Batch expiry and changed installed baselines cannot reuse approval", MarketplaceBatchTests.ExpiryAndChangedBaseline),
    ("Batch inputs are bounded and shutdown disposes retained packages", MarketplaceBatchTests.BoundsAndDisposal),
    ("Large batch reviews fit the broker transport without omitting permissions", MarketplaceBatchTests.ReviewTransportBound),
    ("Marketplace updates trim a full legacy history without manual cleanup", LegacyHistoryUpdate),
    ("Download review and approved update preserve enabled state and previous versions", UpdateReview),
    ("Updates preserve a disabled widget and feature permission decisions", DisabledUpdate),
    ("Catalogue signed first install requires exact root consent, then uses the saved pin", FirstPublisher),
    ("Publisher cancellation, expiry and competing installations preserve trust", PublisherRace),
    ("Publisher approval is per-ID and cannot override the official root", PublisherScope),
    ("Full-access installation requires exact reviewed approval and rejects replay", FullTrust),
    ("A changed installed baseline invalidates its permission review", ChangedBaseline),
    ("Expired reviews release the archive and cannot install", Expiry),
    ("Wrong package identity fails without catalog mutation", IdentityMismatch),
    ("Cancellation reaches the network job without blocking status", Cancellation),
    ("Curated embedded inventory and command contracts are bounded", Contracts),
    ("Setup requirements survive wire and refresh without mutable catalog authority", SetupRequirements),
};
var failures = 0;
foreach (var test in tests)
{
    try { await test.Run(); Console.WriteLine("PASS " + test.Name); }
    catch (Exception error) { failures++; Console.Error.WriteLine("FAIL " + test.Name + ": " + error); }
}
Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
return failures == 0 ? 0 : 1;

static async Task FirstPublisher()
{
    using var root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var leaf = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var fingerprint = WidgetPackageSignature.Fingerprint(root);
    var bytes = Fixture.Package("2.0.0", fullTrust: true, root: root, leaf: leaf);
    await using var f = new Fixture("2.0.0", signed: bytes);
    var snapshot = await f.Review();
    MarketplaceContract.ValidateSnapshot(snapshot);
    var op = snapshot.Operation!;
    var review = op.Review!;
    Check(review.PublisherKeyToApprove == fingerprint && review.FullTrust, "Review must show the delegated owner");
    var install = new MarketplaceCommand("install", OperationId: op.Id, ReviewToken: review.Token, ApproveFullTrust: true);
    await Reject(() => f.Service.HandleAsync(install, default).AsTask());
    await Reject(() => f.Service.HandleAsync(install with { ApprovedPublisherKey = WidgetPackageSignature.Fingerprint(leaf) }, default).AsTask());
    var approved = install with { ApprovedPublisherKey = fingerprint };
    await Reject(() => f.Service.HandleAsync(approved with { ApproveFullTrust = false }, default).AsTask());
    await Reject(() => f.Service.HandleAsync(approved with { ReviewToken = new string('1',64) }, default).AsTask());
    Check((await f.Catalog.DiscoverAsync()).Widgets.Count == 0, "Rejected approval installed the widget");
    Check(MarketplaceValidation.CommandError(approved with { Action = "install-updates" }) != null &&
        MarketplaceValidation.CommandError(approved with { ApprovedPublisherKey = "bad" }) != null &&
        MarketplaceValidation.SnapshotError(snapshot with { Operation = op with { Review = review with { InstalledVersion = "1.0.0" } } }) != null,
        "Only a single first installation can carry a publisher decision");
    await f.Service.HandleAsync(approved, default);
    await Wait(f.Service, "completed");
    var first = (await f.Catalog.DiscoverAsync()).Widgets.Single();
    Check(first.Enabled && first.ActiveVersion.SignerFingerprint == fingerprint, "Wrong owner after activation");
    await Reject(() => f.Service.HandleAsync(approved, default).AsTask());
    await f.Catalog.SetEnabledAsync(Fixture.Id, false);
    await f.Catalog.UninstallAsync(Fixture.Id);
    var again = (await f.Review()).Operation!;
    Check(again.Review!.PublisherKeyToApprove == null, "Reinstall prompted for an existing pin");
    var reinstall = new MarketplaceCommand("install", OperationId: again.Id, ReviewToken: again.Review.Token, ApproveFullTrust: true);
    await Reject(() => f.Service.HandleAsync(reinstall with { ApprovedPublisherKey = fingerprint }, default).AsTask());
    await f.Service.HandleAsync(reinstall, default);
    await Wait(f.Service, "completed");
    using var handler = new FakeHttp(Fixture.Package("3.0.0", fullTrust: true, root: root, leaf: leaf), "3.0.0");
    await using var updates = new BridgeWidgetMarketplace(f.Catalog, _ => Task.CompletedTask,
        [new(Fixture.Id, "dev.test", "Test widget", "A fixture widget.", [])], handler, f.Clock);
    await updates.HandleAsync(new("refresh", ForceRefresh: true), default);
    await Wait(updates, "completed");
    await updates.HandleAsync(new("download", PackageId: Fixture.Id), default);
    var update = (await Wait(updates, "review")).Operation!;
    Check(update.Review!.PublisherKeyToApprove == null && update.Review.InstalledVersion == "2.0.0",
        "Same publisher update repeated enrollment");
    await updates.HandleAsync(new("install", OperationId: update.Id, ReviewToken: update.Review.Token, ApproveFullTrust: true), default);
    await Wait(updates, "completed");
    Check((await f.Catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString()=="3.0.0","Signed update did not apply");
}

static async Task PublisherScope()
{
    using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var official = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var fingerprint = WidgetPackageSignature.Fingerprint(signer);
    await using var fixture = new Fixture("1.0.0", signed: Fixture.Package("1.0.0", root: signer));
    var review = (await fixture.Review()).Operation!;
    await fixture.Service.HandleAsync(new MarketplaceCommand("install", OperationId: review.Id, ReviewToken: review.Review!.Token)
        { ApprovedPublisherKey = fingerprint }, default);
    await Wait(fixture.Service, "completed");
    var catalog = new Catalog(fixture.Root, new WidgetCatalogOptions { ReleaseFingerprint = WidgetPackageSignature.Fingerprint(official) });

    async Task<MarketplaceOperation> Download(string id, string publisher, ECDsa key, string state)
    {
        var bytes = Fixture.Package("1.0.0", root: key, packageId: id, publisher: publisher);
        using var transport = new FakeHttp(bytes, "1.0.0", id);
        await using var service = new BridgeWidgetMarketplace(catalog, _ => Task.CompletedTask,
            [new(id, publisher, "Test widget", "Fixture", [])], transport, fixture.Clock);
        await service.HandleAsync(new("refresh", ForceRefresh: true), default);
        await Wait(service, "completed");
        await service.HandleAsync(new("download", PackageId: id), default);
        return (await Wait(service, state)).Operation!;
    }

    var second = await Download("dev.test.second", "dev.test", signer, "review");
    Check(second.Review!.PublisherKeyToApprove == fingerprint, "A previous approval was reused across different IDs");
    var reserved = await Download("widgetrail.samples.example", "widgetrail.samples", signer, "failed");
    Check(reserved.Review == null && reserved.Message!.Contains("trusted WidgetRail"), "Community key could claim an official widget");
    var known = await Download("widgetrail.samples.example", "widgetrail.samples", official, "review");
    Check(known.Review!.PublisherKeyToApprove == null, "Official key unexpectedly required enrollment");
    Check((await catalog.DiscoverAsync()).Widgets.Count == 1, "Downloaded reviews installed without permission");
}

static async Task PublisherRace()
{
    using var reviewed = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    await using var f = new Fixture("2.0.0", signed: Fixture.Package("2.0.0", root: reviewed));
    var fingerprint = WidgetPackageSignature.Fingerprint(reviewed);
    async Task<MarketplaceCommand> Request()
    {
        var op = (await f.Review()).Operation!;
        Check(op.Review!.PublisherKeyToApprove == fingerprint && !op.Review.FullTrust, "A key was silently enrolled");
        return new("install", OperationId: op.Id, ReviewToken: op.Review.Token) { ApprovedPublisherKey = fingerprint };
    }
    var cancelled = await Request();
    await f.Service.HandleAsync(new("cancel", OperationId: cancelled.OperationId), default);
    await Reject(() => f.Service.HandleAsync(cancelled, default).AsTask());
    var expired = await Request();
    f.Clock.Now = f.Clock.Now.AddMinutes(11);
    await Reject(() => f.Service.HandleAsync(expired, default).AsTask());
    var stale = await Request();
    using var competing = new MemoryStream(Fixture.Package("1.0.0", root: other));
    var pinned = WidgetPackageSignature.Fingerprint(other);
    await f.Catalog.InstallAsync(competing, WidgetPackageTrustApproval.None, default, pinned);
    await f.Service.HandleAsync(stale, default);
    await Wait(f.Service, "failed");
    Check((await f.Catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.SignerFingerprint == pinned,
        "Stale review replaced a competing publisher");
    await f.Service.HandleAsync(new("download", PackageId: Fixture.Id), default);
    var failed = await Wait(f.Service, "failed");
    Check(failed.Operation!.Review == null && failed.Operation.Message!.Contains("different signing key"), "Changed publisher offered for enrollment");
}

static async Task LegacyHistoryUpdate()
{
    await using var fixture = new Fixture("9.0.0");
    var legacy = new Catalog(fixture.Root, new WidgetCatalogOptions { RetainedVersionsPerWidget = 8 });
    for (var major = 1; major <= 8; major++)
    {
        using var input = new MemoryStream(Fixture.Package($"{major}.0.0"));
        await legacy.InstallAsync(input);
    }
    await legacy.SetActiveVersionAsync(Fixture.Id, new Version(8, 0, 0));
    await legacy.SetEnabledAsync(Fixture.Id, true);
    var review = await fixture.Review();
    await fixture.Service.HandleAsync(new("install", OperationId: review.Operation!.Id,
        ReviewToken: review.Operation.Review!.Token), default);
    await Wait(fixture.Service, "completed");
    var updated = (await fixture.Catalog.DiscoverAsync()).Widgets.Single();
    Check(updated.Enabled && updated.ActiveVersion.Version == new Version(9, 0, 0), "Legacy-capacity update did not activate normally");
    Check(updated.Versions.Select(item => item.Version).SequenceEqual([new Version(9, 0, 0), new Version(8, 0, 0)]),
        "Marketplace kept obsolete history or discarded the previous selection");
}

static async Task UpdateReview()
{
    await using var fixture = new Fixture("2.0.0", permissions: ["system.audio.sessions.read.v1"]);
    using (var old = new MemoryStream(Fixture.Package("1.0.0"))) await fixture.Catalog.InstallAsync(old);
    await fixture.Catalog.SetEnabledAsync(Fixture.Id, true);
    var sourceVersion = (await fixture.Catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;
    var state = new PrivateStateStore(Path.Combine(fixture.Root, "widget-state"));
    var preferences = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"banners\":true}"));
    await state.WriteAsync(new(Fixture.Id, InstalledWidgetAuthority.PublisherId(sourceVersion), "old"), new(preferences, 0), default);
    var review = await fixture.Review();
    var previous = (await fixture.Catalog.DiscoverAsync()).Widgets.Single();
    Check(previous.Enabled && previous.ActiveVersion.Version == new Version("1.0.0"), "Review changed the active widget");
    Check(review.Operation!.Review!.AddedPermissions.SequenceEqual(["system.audio.sessions.read.v1"]), "New permission was not identified");
    await fixture.Service.HandleAsync(new("install", OperationId: review.Operation.Id, ReviewToken: review.Operation.Review.Token), default);
    await Wait(fixture.Service, "completed");
    var updated = (await fixture.Catalog.DiscoverAsync()).Widgets.Single();
    Check((await state.ReadAsync(new(Fixture.Id, InstalledWidgetAuthority.PublisherId(updated.ActiveVersion), "new"), default)).CanonicalJsonBase64 == preferences,
        "Marketplace did not carry reviewed settings into the new package authority");
    Check(updated.Enabled && updated.ActiveVersion.Version == new Version("2.0.0") && updated.Versions.Count == 2,
        "Update failed to preserve enabled state and retain rollback");
    Check(PackageSources.Find(fixture.Root, "widget", Fixture.Id, "2.0.0", updated.ActiveVersion.ContentDigest)?.Source
        == $"github:sandwi-dev/WidgetRail@v-test/{Fixture.Id}-2.0.0.wrwidget", "CLI source metadata was not preserved");
    Check(fixture.Reloads == 1 && fixture.Service.TakeNotification().Message.Length != 0, "Completed install did not refresh the host");
    await fixture.Catalog.SetEnabledAsync(Fixture.Id, false);
    await fixture.Catalog.RollbackAsync(Fixture.Id, new Version("1.0.0"));
    Check((await fixture.Catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version == new Version("1.0.0"), "Existing rollback stopped working");
    await fixture.Service.HandleAsync(new("inventory"), default);
    var inventory = await Wait(fixture.Service, "completed");
    Check(inventory.Items.Single().InstalledVersion == "1.0.0" && inventory.Items.Single().AvailableVersionSaved,
        "Rollback did not distinguish the selected and saved versions");
    var again = await fixture.Review();
    Check(again.Operation!.Review!.Compatible, "A retained newer version was incorrectly treated as up to date");
    await fixture.Service.HandleAsync(new("install", OperationId: again.Operation.Id, ReviewToken: again.Operation.Review.Token), default);
    await Wait(fixture.Service, "completed");
    var restored = (await fixture.Catalog.DiscoverAsync()).Widgets.Single();
    Check(restored.ActiveVersion.Version == new Version(2, 0, 0) && restored.Versions.Count == 2,
        "Normal Marketplace update did not reselect the retained newer version");
}
static async Task FullTrust()
{
    await using var fixture = new Fixture("1.0.0", fullTrust: true);
    var review = await fixture.Review();
    var command = new MarketplaceCommand("install", OperationId: review.Operation!.Id, ReviewToken: review.Operation.Review!.Token);
    await Reject(() => fixture.Service.HandleAsync(command, default).AsTask());
    Check((await fixture.Catalog.DiscoverAsync()).Widgets.Count == 0, "Unapproved full access was installed");
    await Reject(() => fixture.Service.HandleAsync(command with { ReviewToken = new string('A', 64), ApproveFullTrust = true }, default).AsTask());
    await fixture.Service.HandleAsync(command with { ApproveFullTrust = true }, default);
    await Wait(fixture.Service, "completed");
    await Reject(() => fixture.Service.HandleAsync(command with { ApproveFullTrust = true }, default).AsTask());
    Check((await fixture.Catalog.DiscoverAsync()).Widgets.Single().Enabled, "Explicitly approved new full-access widget was not enabled");
}
static async Task DisabledUpdate()
{
    const string existingPermission = "system.audio.output.read.v1";
    const string newPermission = "system.audio.sessions.read.v1";
    await using var fixture = new Fixture("2.0.0", permissions: [existingPermission, newPermission]);
    using (var old = new MemoryStream(Fixture.Package("1.0.0", permissions: [existingPermission]))) await fixture.Catalog.InstallAsync(old);
    var consent = new ConsentStore(Path.Combine(fixture.Root, "consent"));
    var identity = new BrokerWidgetIdentity(Fixture.Id, "dev.test", "test.instance");
    var decisions = await consent.SetDecisionAsync(identity, existingPermission, ConsentDecision.Deny);
    var review = await fixture.Review();
    await fixture.Service.HandleAsync(new("install", OperationId: review.Operation!.Id, ReviewToken: review.Operation.Review!.Token), default);
    await Wait(fixture.Service, "completed");
    var updated = (await fixture.Catalog.DiscoverAsync()).Widgets.Single();
    Check(!updated.Enabled && updated.ActiveVersion.Version == new Version("2.0.0"), "Update enabled a previously disabled widget");
    var after = await consent.LoadAsync();
    Check(after.Revision == decisions.Revision && after.Entries.SequenceEqual(decisions.Entries), "Update changed saved permission decisions");
    Check(await consent.GetDecisionAsync(identity, newPermission) is null, "Update granted its new permission without a feature request");
}
static async Task ChangedBaseline()
{
    await using var fixture = new Fixture("2.0.0");
    using (var first = new MemoryStream(Fixture.Package("1.0.0"))) await fixture.Catalog.InstallAsync(first);
    var review = await fixture.Review();
    using (var other = new MemoryStream(Fixture.Package("1.5.0"))) await fixture.Catalog.InstallAsync(other);
    await fixture.Catalog.SetActiveVersionAsync(Fixture.Id, new Version("1.5.0"));
    await fixture.Service.HandleAsync(new("install", OperationId: review.Operation!.Id, ReviewToken: review.Operation.Review!.Token), default);
    var failed = await Wait(fixture.Service, "failed");
    Check(failed.Operation!.Message!.Contains("changed after review"), "Stale baseline was not identified");
    var installed = (await fixture.Catalog.DiscoverAsync()).Widgets.Single();
    Check(installed.ActiveVersion.Version == new Version("1.5.0") && installed.Versions.Count == 2, "Stale review published a new version");
}
static async Task Expiry()
{
    await using var fixture = new Fixture("1.0.0");
    var review = await fixture.Review();
    fixture.Clock.Now = fixture.Clock.Now.AddMinutes(11);
    await Reject(() => fixture.Service.HandleAsync(new("install", OperationId: review.Operation!.Id, ReviewToken: review.Operation.Review!.Token), default).AsTask());
    await fixture.Service.DisposeAsync(); // Also await the asynchronously retired review's file cleanup.
    Check(!Directory.EnumerateFiles(fixture.Root, "*.wrwidget", SearchOption.AllDirectories).Any(), "Expired review retained its file");
    Check((await fixture.Catalog.DiscoverAsync()).Widgets.Count == 0, "Expired review installed");
}
static async Task IdentityMismatch()
{
    await using var fixture = new Fixture("1.0.0", wrongId: true);
    await fixture.Service.HandleAsync(new("refresh"), default); await Wait(fixture.Service, "completed");
    await fixture.Service.HandleAsync(new("download", PackageId: Fixture.Id), default);
    await Wait(fixture.Service, "failed");
    Check((await fixture.Catalog.DiscoverAsync()).Widgets.Count == 0, "Wrong identity was admitted");
}
static async Task Cancellation()
{
    await using var fixture = new Fixture("1.0.0");
    fixture.Handler.DownloadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    await fixture.Service.HandleAsync(new("refresh"), default); await Wait(fixture.Service, "completed");
    var running = await fixture.Service.HandleAsync(new("download", PackageId: Fixture.Id), default);
    await fixture.Handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
    Check((await fixture.Service.HandleAsync(new("status"), default)).Operation!.State == "running", "Status blocked behind network");
    await fixture.Service.HandleAsync(new("cancel", OperationId: running.Operation!.Id), default);
    await Wait(fixture.Service, "cancelled");
    Check((await fixture.Catalog.DiscoverAsync()).Widgets.Count == 0, "Cancelled download installed");
}
static async Task Contracts()
{
    var root = Path.Combine(Path.GetTempPath(), "marketplace-inventory-" + Guid.NewGuid().ToString("N"));
    await using var service = new BridgeWidgetMarketplace(new Catalog(root), _ => Task.CompletedTask);
    var snapshot = await service.HandleAsync(new("status"), default);
    MarketplaceContract.ValidateSnapshot(snapshot);
    Check(snapshot.Items.Count > 0 && snapshot.Items.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() == snapshot.Items.Count,
        "Curated inventory is empty or contains duplicate package identities");
    foreach (var item in snapshot.Items)
    {
        Check(!string.IsNullOrWhiteSpace(item.Name) && !string.IsNullOrWhiteSpace(item.Description), "Listing metadata missing: " + item.Id);
        Check(item.Screenshots.Distinct(StringComparer.Ordinal).Count() == item.Screenshots.Count, "Duplicate screenshot: " + item.Id);
        foreach (var screenshot in item.Screenshots)
        {
            Check(Uri.TryCreate(screenshot, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
                uri.Host == "raw.githubusercontent.com" && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment),
                "Screenshot must be an immutable HTTPS repository asset: " + item.Id);
            var segments = uri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            Check(segments.Length >= 4 && segments[2].Length >= 7 && segments[2].All(Uri.IsHexDigit),
                "Screenshot is not pinned to a commit: " + item.Id);
        }
    }
    Check(snapshot.Items.Single(item => item.Id == "widgetrail.samples.poe1-companion").Screenshots.Count > 0 &&
        snapshot.Items.Single(item => item.Id == "widgetrail.samples.poe2-companion").Screenshots.Count >= 2,
        "PoB listing previews are missing");
    foreach (var package in new[] { "widgetrail.samples.twitch", "widgetrail.samples.discord-controls", "widgetrail.samples.game-help", "widgetrail.samples.display-profiles", "widgetrail.samples.poe1-companion", "widgetrail.samples.poe2-companion" })
        Check(snapshot.Items.Any(item => item.Id == package), "Marketplace-only listing missing: " + package);
    foreach (var id in new[] { "audio-mixer", "capture-library", "performance-monitor", "media-sessions", "games-apps", "network-controls", "power" })
        Check(snapshot.Items.Count(item => item.Id == "widgetrail.firstparty." + id) == 1,
            "Optional widget missing or duplicated in Catalogue: " + id);
    Check(!snapshot.Items.Any(item => item.Id is "widgetrail.firstparty.task-switcher" or "widgetrail.firstparty.recent-apps"),
        "Retired host-utility widgets must not be offered for installation");
    Check(snapshot.Items.Count(item => item.Id == "widgetrail.samples.browser") == 1,
        "Browser is not available to Bare users");
    Check(!snapshot.Items.Any(item => item.Id is "widgetrail.firstparty.settings" or "widgetrail.firstparty.marketplace"),
        "Protected application components were offered as replaceable widgets");
    foreach (var command in new[] { new MarketplaceCommand("install"), new("status", ApproveFullTrust: true), new("download", PackageId: "../../bad") })
        await Reject(() => service.HandleAsync(command, default).AsTask());
    foreach (var (id, required) in new (string, string[])[]
    {
        ("playnite-library", ["Playnite Bridge", "Guided setup", "connects automatically"]),
        ("spotify", ["Client ID", "redirect", "Premium"]),
        ("game-help", ["Gemini API key"]),
        ("discord-controls", ["Discord account", "WidgetRail update", "Terms of Service", "account at risk", "separate full-access"]),
        ("youtube-video", ["YouTube Data API v3"])
    })
    {
        var requirements = string.Join(" ", snapshot.Items.Single(item => item.Id == "widgetrail.samples." + id).SetupRequirements ?? []);
        Check(required.All(text => requirements.Contains(text, StringComparison.OrdinalIgnoreCase)), "Discovery requirements missing for " + id);
    }
    Check(snapshot.Items.Single(item => item.Id == "widgetrail.samples.poe1-companion").Name.EndsWith("(Beta)", StringComparison.Ordinal),
        "PoE1 beta engine is not identified in its listing");
    Check(!snapshot.Items.Any(item => item.Id == "widgetrail.samples.discord"),
        "The legacy web-app package must not be advertised as the new full-access integration");
}
static async Task SetupRequirements()
{
    var item = new MarketplaceItem("test.widget", "Widget", "Description", []);
    Check(MarketplaceValidation.SnapshotError(new(0, [item])) is null, "Legacy omitted requirements rejected");
    Check(MarketplaceValidation.SnapshotError(new(0, [item with { SetupRequirements = [] }])) is null, "Empty requirements rejected");
    foreach (var invalid in new IReadOnlyList<string>[]
    {
        [""], ["  "], ["Line\nbreak"], [null!], [new string('a', 321)], Enumerable.Repeat("Requirement", 9).ToArray()
    })
        Check(MarketplaceValidation.SnapshotError(new(0, [item with { SetupRequirements = invalid }])) == "invalid_marketplace_snapshot",
            "Malformed setup requirements accepted");
    var bounded = item with { SetupRequirements = Enumerable.Repeat(new string('a', 320), 8).ToArray() };
    Check(MarketplaceValidation.SnapshotError(new(0, [bounded])) is null, "Valid requirement bounds rejected");
    var roundTrip = JsonSerializer.Deserialize<MarketplaceItem>(JsonSerializer.Serialize(bounded))!;
    var editorial = item with { Details = [new("Integrations", "Capture Library", "Browse linked captures.")] };
    Check(JsonSerializer.Deserialize<MarketplaceItem>(JsonSerializer.Serialize(editorial))!.Details!.SequenceEqual(editorial.Details!) &&
        MarketplaceValidation.SnapshotError(new(0, [editorial])) is null, "Optional editorial rows failed the wire round trip");
    Check(MarketplaceValidation.SnapshotError(new(0, [item with { Details = [new("Integrations", "", "Missing label")] }])) is not null,
        "Malformed editorial data passed validation");
    Check(roundTrip.SetupRequirements!.SequenceEqual(bounded.SetupRequirements!), "Requirements lost on wire roundtrip");

    await using var fixture = new Fixture("2.0.0");
    var requirements = new List<string> { "Requires an account." };
    var definitions = new List<CuratedWidget> { new(Fixture.Id, "dev.test", "Widget", "Description", [], requirements) };
    await using var service = new BridgeWidgetMarketplace(fixture.Catalog, _ => Task.CompletedTask, definitions, fixture.Handler, fixture.Clock);
    requirements[0] = "Changed after publication.";
    definitions.Clear();
    var initial = await service.HandleAsync(new("status"), default);
    Check(initial.Items.Single().SetupRequirements!.SequenceEqual(["Requires an account."]), "Caller mutation changed published requirements");
    await service.HandleAsync(new("refresh"), default);
    var refreshed = await Wait(service, "completed");
    Check(refreshed.Items.Single().AvailableVersion == "2.0.0" &&
        refreshed.Items.Single().SetupRequirements!.SequenceEqual(["Requires an account."]), "Refresh lost setup requirements or curated definitions");
    await service.HandleAsync(new("inventory"), default);
    var inventory = await Wait(service, "completed");
    Check(inventory.Items.Single().SetupRequirements!.SequenceEqual(["Requires an account."]), "Inventory refresh lost setup requirements");
}
static async Task<MarketplaceSnapshot> Wait(BridgeWidgetMarketplace service, string state, TimeSpan? timeout = null)
{
    using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
    while (true)
    {
        var result = await service.HandleAsync(new("status"), deadline.Token);
        MarketplaceContract.ValidateSnapshot(result);
        if (result.Operation?.State == state) return result;
        if (result.Operation?.State == "failed") throw new Exception(result.Operation.Message);
        await Task.Delay(10, deadline.Token);
    }
}
static async Task Reject(Func<Task> action)
{
    try { await action(); } catch (PlatformDiagnosticsException) { return; }
    throw new Exception("Expected marketplace request rejection");
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

file sealed class Fixture : IAsyncDisposable
{
    internal const string Id = "dev.test.marketplace";
    internal string Root = Path.Combine(Path.GetTempPath(), "wrail-marketplace-test-" + Guid.NewGuid().ToString("N"));
    internal Catalog Catalog;
    internal FakeHttp Handler;
    internal BridgeWidgetMarketplace Service;
    internal Clock Clock = new();
    internal int Reloads;
    internal Fixture(string version, bool fullTrust = false, string[]? permissions = null, bool wrongId = false, byte[]? signed = null)
    {
        Catalog = new(Root, signed == null ? new WidgetCatalogOptions() : new WidgetCatalogOptions { ReleaseFingerprint = new string('a', 64) });
        Handler = new(signed ?? Package(version, fullTrust, permissions, wrongId), version);
        Service = new(Catalog, _ => { Reloads++; return Task.CompletedTask; },
            [new(Id, "dev.test", "Test widget", "A fixture widget.", [])], Handler, Clock);
    }
    internal async Task<MarketplaceSnapshot> Review()
    {
        await Service.HandleAsync(new("refresh"), default);
        await AwaitState("completed");
        await Service.HandleAsync(new("download", PackageId: Id), default);
        return await AwaitState("review");
    }
    private async Task<MarketplaceSnapshot> AwaitState(string state)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var result = await Service.HandleAsync(new("status"), timeout.Token);
            if (result.Operation?.State == state) return result;
            if (result.Operation?.State == "failed") throw new Exception(result.Operation.Message);
            await Task.Delay(10, timeout.Token);
        }
    }
    internal static byte[] Package(string version, bool fullTrust = false, string[]? permissions = null, bool wrongId = false, ECDsa? root = null, ECDsa? leaf = null,
        string? packageId = null, string publisher = "dev.test")
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            var entry = fullTrust ? "payload/Widget.exe" : "payload/Widget.dll";
            var manifest = new WidgetManifest { Id = wrongId ? "dev.test.other" : packageId ?? Id, Publisher = publisher, Name = "Test widget", Version = version,
                HostApi = new("1.0", 1), Entrypoint = fullTrust ? new("full-trust-application-v1", Executable: entry) : new("dotnet-worker", entry, "Example.Widget"),
                Permissions = permissions ?? [] };
            if (root != null) manifest = manifest with
            {
                SignatureFormat = leaf == null ? WidgetManifest.SignatureV1 : WidgetManifest.SignatureV2,
                SigningDelegation = leaf == null ? null : Convert.ToBase64String(
                    SigningDelegation.Issue(manifest.Id, root, leaf.ExportSubjectPublicKeyInfo(), null, false))
            };
            var files = new (string Path, byte[] Data)[] { ("manifest.json", ManifestJson.Serialize(manifest)), (entry, "fixture; never executed"u8.ToArray()) };
            foreach (var file in files)
            {
                using var stream = zip.CreateEntry(file.Path).Open();
                stream.Write(file.Data);
            }
            if (root != null)
            {
                using var envelope = zip.CreateEntry(WidgetPackageSignature.EntryName).Open();
                envelope.Write(WidgetPackageSignature.Sign(leaf ?? root, files));
            }
        }
        return buffer.ToArray();
    }
    public async ValueTask DisposeAsync()
    {
        await Service.DisposeAsync(); Handler.Dispose();
        if (Directory.Exists(Root)) Directory.Delete(Root, true);
    }
}
file sealed class Clock : TimeProvider
{
    internal DateTimeOffset Now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => Now;
}
file sealed class FakeHttp(byte[] package, string version, string packageId = Fixture.Id) : HttpMessageHandler
{
    internal TaskCompletionSource? DownloadGate;
    internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.Host == "api.github.com")
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new[] { new { draft = false, tag_name = "v-test", prerelease = true,
                assets = new[] { new { name = packageId + "-" + version + ".wrwidget", size = package.Length, digest = "sha256:" + Convert.ToHexString(SHA256.HashData(package)) } } } })) };
        Entered.TrySetResult();
        if (DownloadGate is { } gate) await gate.Task.WaitAsync(token);
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(package) };
    }
}
