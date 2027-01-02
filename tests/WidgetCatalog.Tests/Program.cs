using WidgetRail.PlatformBroker;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using WidgetRail.WidgetCatalog;
using WidgetRail.WidgetProtocol;
using WidgetRail.PlatformSettings;

var allTests = new (string Name, Func<Task> Run)[]
{
    ("Root-authorized rotation, recovery, offline jumps and rollback fencing", RotatingReleaseKeys),
    ("Signature verification, key pinning, owner continuity and downgrade protection", () => SignedUpdates(false)),
    ("Signed native update preserves owner, settings and rollback", () => SignedUpdates(true)),
    ("Initial bundle seeds ordinary enabled widgets once and respects removals", InitialBundleLifecycle),
    ("Initial bundle preserves existing selections and rejects wrong identities", InitialBundleSafety),
    ("Host utilities retire only replaced packages and cannot be seeded again", RetiredHostUtilities),
    ("Reviewed updates reuse retained bytes after rollback and reject conflicting archives", RetainedUpdateReuse),
    ("Unreadable browser ownership fails before package commit and preserves the profile", BrowserOwnerPreflight),
    ("Malformed retention receipts cannot delete packages or block catalog use", RetentionMalformedReceipts),
    ("Updates retain current and previous versions across repeated publication", RetentionUpdates),
    ("Retention preserves selected versions and failed updates at legacy capacity", RetentionFailures),
    ("Retention retries locked cleanup and recovers interrupted publication", RetentionRecovery),
    ("Startup admission skips inactive payloads and yields the requested enabled selection first", StartupActiveSelections),
    ("Startup admission rejects changed selections and cancelled enumeration", StartupSelectionRaces),
    ("Package SVG icons normalize a bounded static subset and reject active content",
        PackageSvgIconCatalogTests.Run),
    ("Reviewed updates preserve settings across exact package authorities", ReviewedSettingsContinuity),
    ("Reviewed updates preserve permission decisions and app-library identities", ReviewedPermissionContinuity),
    ("Reviewed replay owner transfer commits after selection and preserves revocation and Stop", ReviewedReplayContinuity),
    ("Update continuity preserves destination decisions and isolates other packages", UpdateContinuitySafety),
    ("Update continuity recovers a full consent store before transfer", ConsentUpdateCapacity),
    ("Permission maintenance protects retained, unrelated and denied identities", ConsentMaintenance),
    ("Permission maintenance leaves unverified profiles untouched", ConsentMaintenanceSafety),
    ("Settings transfer preserves existing values and clear markers and fails closed", SettingsTransferSafety),
    ("Install and discovery are deterministic across IDs and versions", InstallAndDiscover),
    ("Enable and order state persists atomically", StatePersists),
    ("Version pins are disabled-only and schema-one state migrates", VersionPinningAndMigration),
    ("Update preparation latches the reviewed version before publication", UpdatePreparationPinsReviewedVersion),
    ("Concurrent first installs serialize before enablement", ConcurrentFirstInstallsAreSafe),
    ("Concurrent rollbacks are linearizable", ConcurrentRollbacksAreLinearizable),
    ("Uninstall is disabled-only and removes every immutable version", UninstallRemovesAllVersions),
    ("Pending uninstall recovery retires authority before same-package reuse",
        PendingUninstallRecoveryIsCommitBound),
    ("Replay intent is retired only by full package uninstall", ReplayUninstallLifecycle),
    ("Missing pinned versions fail closed", MissingPinnedVersionFailsClosed),
    ("Independent catalog clients serialize state mutations", ConcurrentStatePersists),
    ("Lock-free discovery coexists with atomic state replacement", ConcurrentDiscoveryAndMutation),
    ("Reinstall never overwrites an immutable version", ReinstallDoesNotOverwrite),
    ("Public path and stream installs enforce disabled-only updates", PublicInstallsEnforceUpdatePolicy),
    ("Traversal paths are rejected before extraction", TraversalIsRejected),
    ("Case-colliding paths are rejected", CaseCollisionIsRejected),
    ("Case-colliding directory prefixes are rejected", DirectoryCaseCollisionIsRejected),
    ("Unix symlink entries are rejected", SymlinkIsRejected),
    ("Entry count and expanded size limits are enforced", LimitsAreEnforced),
    ("Data-heavy packages use the shared bounded budget", DataHeavyPackageBudget),
    ("Aggregate installed catalog limits reject work before publication", AggregateCatalogLimits),
    ("Over-limit catalogs expose bounded inactive-version recovery", OverLimitCatalogRecovery),
    ("Maximum catalog recovery projection stays within its budget", MaximumCatalogRecoveryIsBounded),
    ("Publisher and package identity are enforced", IdentityIsEnforced),
    ("Missing entrypoint assemblies are rejected", MissingEntrypointIsRejected),
    ("Tampered installed directory identity is rejected", TamperedInstallIsRejected),
    ("Tampered installed content fails closed", TamperedContentFailsClosed),
    ("Installed manifest and integrity metadata enforce consumed-byte bounds", InstalledMetadataBoundsFailClosed),
    ("Package cannot supply host integrity metadata", ReservedIntegrityPathIsRejected),
    ("Host compatibility is deterministic across API and architecture", HostCompatibility),
    ("Unsigned authority is stable only for one exact content tree", UnsignedAuthorityIsContentBound),
    ("Integrity verification parses the manifest bytes it hashed", VerificationReturnsHashedManifest),
    ("Launch leases pin verified bytes until session release", LaunchLeasePinsVerifiedBytes),
    ("Launch leases reject pre-start mutation and late namespace insertion", LaunchLeaseRejectsRaces),
    ("Launch leases reject runtime-incompatible file inventories", LaunchLeaseRejectsExcessFiles),
    ("Maximum package launch lease stays within its startup budget", MaximumLaunchLeaseIsBounded),
    ("Bounded reads reject bytes beyond a reported length", BoundedReadsRejectMisreportedLengths),
    ("Integrity hashing rejects early EOF and trailing bytes", IntegrityHashingRequiresExactLength),
};

if (args is ["--profile-launch-leases"])
{
    await ProfileLaunchLeases();
    return 0;
}

if (args is ["--profile-signed-admission"])
{
    await ProfileSignedAdmission();
    return 0;
}

var tests = args.Contains("--initial-bundle-only", StringComparer.Ordinal)
    ? allTests.Where(test => test.Name.StartsWith("Initial bundle", StringComparison.Ordinal)).ToArray()
    : args.Contains("--widge-193-only", StringComparer.Ordinal)
    ? allTests.Where(test => test.Name is
        "Uninstall is disabled-only and removes every immutable version" or
        "Pending uninstall recovery retires authority before same-package reuse" or
        "Replay intent is retired only by full package uninstall")
        .ToArray()
    : args.Contains("--replay-update-only", StringComparer.Ordinal)
    ? allTests.Where(test => test.Name.StartsWith("Reviewed", StringComparison.Ordinal) ||
        test.Name.StartsWith("Update continuity", StringComparison.Ordinal) || test.Name == "Replay intent is retired only by full package uninstall").ToArray()
    : allTests;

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


static async Task<bool> SeedPackage(WidgetCatalog catalog, string path, string id)
{
    await using var input = File.OpenRead(path);
    return await catalog.SeedInitialPackageAsync(input, id);
}

static async Task InitialBundleLifecycle()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    const string id = "widgetrail.firstparty.audio-mixer";
    var archive = CreatePackage(temp.Path, id, "widgetrail.firstparty", "1.0.0");
    Assert.True(await SeedPackage(catalog, archive, id), "Fresh bundle was not installed");
    var widget = (await catalog.DiscoverAsync()).Widgets.Single();
    Assert.True(widget.Enabled, "Fresh bundle was not enabled");
    Assert.True(InstalledWidgetAuthority.PublisherId(widget.ActiveVersion).StartsWith("unsigned.", StringComparison.Ordinal),
        "A first-party label granted publisher authority");
    await catalog.SetEnabledAsync(id, false);
    Assert.True(!await SeedPackage(catalog, archive, id), "Repeated bundle seed changed selection");
    Assert.True(!(await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Disabled widget was re-enabled");
    await catalog.UninstallAsync(id);
    var restarted = new WidgetCatalog(catalog.Root);
    Assert.True(!await SeedPackage(restarted, archive, id), "Removed widget was restored by an application restart");
    Assert.Equal(0, (await restarted.DiscoverAsync()).Widgets.Count);
    Assert.True(!await SeedPackage(restarted, CreatePackage(temp.Path, id, "widgetrail.firstparty", "2.0.0"), id),
        "A newer app bundle restored a removed widget");
    await restarted.InstallAsync(archive);
    Assert.Equal(1, (await restarted.DiscoverAsync()).Widgets.Count);
}

static async Task InitialBundleSafety()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    const string id = "dev.test.initial";
    var archive = CreatePackage(temp.Path, id, "dev.test", "1.0.0");
    await catalog.InstallAsync(archive);
    Assert.True(!await SeedPackage(catalog, CreatePackage(temp.Path, id, "dev.test", "2.0.0"), id),
        "Bundle changed a user-installed package");
    var widget = (await catalog.DiscoverAsync()).Widgets.Single();
    Assert.Equal(new Version(1, 0, 0), widget.ActiveVersion.Version);
    Assert.True(!widget.Enabled, "Bundle enabled an existing disabled package");
    await Assert.ThrowsAsync<WidgetPackageException>(() => SeedPackage(catalog, archive, "dev.test.different"));
    await Assert.ThrowsAsync<WidgetPackageException>(() => SeedPackage(catalog, archive, "widgetrail.firstparty.settings"));
    Assert.Equal(1, (await catalog.DiscoverAsync()).Widgets.Count);
    var other = new WidgetCatalog(Path.Combine(temp.Path, "parallel"));
    var results = await Task.WhenAll(SeedPackage(other, archive, id), SeedPackage(new WidgetCatalog(other.Root), archive, id));
    Assert.Equal(1, results.Count(installed => installed));
    Assert.Equal(1, (await other.DiscoverAsync()).Widgets.Count);
}

static async Task RetiredHostUtilities()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    foreach (var id in new[] { "widgetrail.firstparty.task-switcher", "widgetrail.firstparty.recent-apps" })
    {
        await catalog.InstallAsync(CreatePackage(temp.Path, id, "widgetrail.firstparty", "1.0.0"));
        await catalog.SetEnabledAsync(id, true);
    }
    const string retained = "dev.test.keep";
    await catalog.InstallAsync(CreatePackage(temp.Path, retained, "dev.test", "1.0.0"));
    var warnings = new List<string>();
    await catalog.RetireHostUtilityPackagesAsync(warnings.Add, CancellationToken.None);
    Assert.Equal(0, warnings.Count);
    Assert.Equal(retained, (await catalog.DiscoverAsync()).Widgets.Single().Id);
    await catalog.RetireHostUtilityPackagesAsync(warnings.Add, CancellationToken.None);
    Assert.True(!await SeedPackage(catalog, CreatePackage(temp.Path, "widgetrail.firstparty.task-switcher", "widgetrail.firstparty", "2.0.0"),
        "widgetrail.firstparty.task-switcher"), "An old initial bundle resurrected the retired widget");
    Assert.Equal(retained, (await catalog.DiscoverAsync()).Widgets.Single().Id);
}

static async Task<InstalledWidgetVersion> RetentionUpdate(WidgetCatalog catalog, string package,
    Func<InstalledWidgetVersion, InstalledWidgetVersion, CancellationToken, Task>? transfer = null,
    CancellationToken token = default)
{
    await using var input = File.OpenRead(package);
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("dev.test.retention")));
    return await catalog.UpdateFromFileAsync(input, hash, WidgetPackageTrustApproval.None,
        (_, _) => Task.CompletedTask, token, transfer ?? ((_, _, _) => Task.CompletedTask));
}

static async Task ProfileSignedAdmission()
{
    using var temp = new TemporaryDirectory();
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var fingerprint = WidgetPackageSignature.Fingerprint(key);
    const int count = 17;
    var payload = RandomNumberGenerator.GetBytes(1024 * 1024);
    var options = new WidgetCatalogOptions();
    async Task<WidgetCatalog> CreateFixture(bool signed)
    {
        string folder = Path.Combine(temp.Path, signed ? "signed" : "legacy");
        var state = new CatalogStateEntry[count];
        for (var i = 0; i < count; ++i)
        {
            string id = $"dev.bench.widget{i}";
            state[i] = new() { Id = id, Enabled = true, Order = i, ActiveVersion = "1.0.0" };
            var manifest = new WidgetManifest
            {
                Id = id, Publisher = "dev.bench", Name = "Signature fixture", Version = "1.0.0",
                HostApi = new HostApiRange("1.0", 1),
                SignatureFormat = signed ? WidgetManifest.SignatureV1 : null,
                Entrypoint = new WidgetEntrypoint("dotnet-worker", "Widget.dll", "Fixture.Widget"),
            };
            var path = Path.Combine(folder, "packages", id, manifest.Version);
            Directory.CreateDirectory(path);
            var json = ManifestJson.Serialize(manifest);
            File.WriteAllBytes(Path.Combine(path, "manifest.json"), json);
            File.WriteAllBytes(Path.Combine(path, "Widget.dll"), payload);
            var signature = signed ? WidgetPackageSignature.Sign(key,
                [("manifest.json", json), ("Widget.dll", payload)]) : null;
            InstalledPackageIntegrity.Seal(folder, path, options, signature);
        }
        await new CatalogStateStore(folder).MutateAsync(s => s with
        {
            Widgets = state, SignerPins = signed ? state.ToDictionary(entry => entry.Id, _ => fingerprint) : null,
        }, default);
        return new WidgetCatalog(folder, options);
    }
    var baseline = await CreateFixture(false);
    var candidate = await CreateFixture(true);
    static async Task<double> Run(WidgetCatalog catalog)
    {
        var clock = Stopwatch.StartNew();
        var admitted = 0;
        await foreach (var _ in catalog.DiscoverEnabledAsync()) admitted++;
        Assert.Equal(count, admitted);
        return clock.Elapsed.TotalMilliseconds;
    }
    var before = new List<double>();
    var after = new List<double>();
    for (int i = -4; i < 41; ++i)
    {
        bool first = i % 2 == 0;
        var a = await Run(first ? baseline : candidate);
        var b = await Run(first ? candidate : baseline);
        if (i < 0) continue;
        before.Add(first ? a : b);
        after.Add(first ? b : a);
    }
    before.Sort();
    after.Sort();
    Console.WriteLine($"17 packages of 1 MiB each, 41 paired passes, median/p95 ms. Unsigned {before[20]:F2}/{before[38]:F2}, signed {after[20]:F2}/{after[38]:F2}");
}

static async Task RotatingReleaseKeys()
{
    const string id = "dev.test.retention";
    using var temp = new TemporaryDirectory();
    using var root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var emergency = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var later = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var owner = WidgetPackageSignature.Fingerprint(root);
    byte[] Issue(ECDsa release, byte[]? prior, bool recover = false) =>
        SigningDelegation.Issue(id, root, release.ExportSubjectPublicKeyInfo(),
            prior == null ? null : SigningDelegation.Verify(id, prior), recover);
    var one = Issue(first, null);
    var two = Issue(second, one);
    var revoked = Issue(emergency, two, true);
    var four = Issue(later, revoked);
    Assert.Equal(3, SigningDelegation.Verify(id, four).Floor);
    Assert.Throws<WidgetPackageException>(() => Issue(first, one));
    Assert.Throws<WidgetPackageException>(() => Issue(root, null));
    Assert.Throws<WidgetPackageException>(() => SigningDelegation.Verify("dev.test.neighbor", one));
    Assert.Throws<WidgetPackageException>(() => SigningDelegation.Issue(id, emergency,
        later.ExportSubjectPublicKeyInfo(), SigningDelegation.Verify(id, two), true));

    string Package(string version, ECDsa release, byte[]? grant)
    {
        var manifest = new WidgetManifest
        {
            Id = id, Name = "Voice", Publisher = "dev.test", Version = version,
            HostApi = new HostApiRange("1.0", 1),
            Entrypoint = new WidgetEntrypoint("dotnet-worker", "Widget.dll", "Fixture.Widget"),
            SignatureFormat = grant == null ? WidgetManifest.SignatureV1 : WidgetManifest.SignatureV2,
            SigningDelegation = grant == null ? null : Convert.ToBase64String(grant),
        };
        var path = Path.Combine(temp.Path, Guid.NewGuid().ToString("N") + ".wrwidget");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        (string Name, byte[] Bytes)[] files = [("manifest.json", ManifestJson.Serialize(manifest)), ("Widget.dll", [1, 2])];
        foreach (var (name, bytes) in files)
        {
            using var stream = archive.CreateEntry(name).Open();
            stream.Write(bytes);
        }
        using var envelope = archive.CreateEntry(WidgetPackageSignature.EntryName).Open();
        envelope.Write(WidgetPackageSignature.Sign(release, files));
        return path;
    }

    var catalogRoot = Path.Combine(temp.Path, "widgets");
    var catalog = new WidgetCatalog(catalogRoot);
    async Task Install(string archive)
    {
        using var source = File.OpenRead(archive);
        await catalog.InstallAsync(source, WidgetPackageTrustApproval.None, default, owner);
    }
    async Task Reject(Func<Task> action, string code = "retired_signer") =>
        Assert.Equal(code, (await Assert.ThrowsAsync<WidgetPackageException>(action)).Code);

    var tampered = one.ToArray();
    tampered[^1] ^= 1;
    await Reject(() => Install(Package("1.0.0", first, tampered)), "invalid_delegation");
    await Reject(() => Install(Package("1.0.0", second, one)), "invalid_delegation");
    await Install(Package("1.0.0", first, one));
    var initial = (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;
    var identity = InstalledWidgetAuthority.Identity(initial);
    Assert.Equal("signed." + owner, identity.PublisherId);
    Assert.Equal(WidgetPackageSignature.Fingerprint(first), initial.ReleaseKeyFingerprint);
    var preferences = new RailPreferencesStore(new(temp.Path));
    var shortcut = new DesktopPanelChoice(id, initial.Id, identity.PublisherId, "voice.call", DuringActivity: true);
    await preferences.SaveAsync(new RailPreferences { DesktopPanels = [shortcut] });
    var railFile = Path.Combine(temp.Path, "rail-layout.json");
    var railBytes = await File.ReadAllBytesAsync(railFile);
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    await consent.SetDecisionAsync(identity, PlatformCapabilities.AppLibraryReadV1, ConsentDecision.Grant);
    await consent.SetDecisionAsync(identity, PlatformCapabilities.AppLibraryLaunchV1, ConsentDecision.Deny);
    var state = new PrivateStateStore(Path.Combine(temp.Path, "widget-state"));
    var saved = Convert.ToBase64String("{\"remember\":true}"u8);
    await state.WriteAsync(identity, new(saved, 0), default);

    async Task CheckContinuity(InstalledWidgetVersion selected)
    {
        var owner = InstalledWidgetAuthority.Identity(selected);
        Assert.Equal(identity, owner);
        Assert.Equal(saved, (await state.ReadAsync(owner, default)).CanonicalJsonBase64);
        Assert.Equal<ConsentDecision?>(ConsentDecision.Grant, await consent.GetDecisionAsync(owner, PlatformCapabilities.AppLibraryReadV1));
        Assert.Equal<ConsentDecision?>(ConsentDecision.Deny, await consent.GetDecisionAsync(owner, PlatformCapabilities.AppLibraryLaunchV1));
        Assert.Equal<ConsentDecision?>(null, await consent.GetDecisionAsync(owner, PlatformCapabilities.AppRunningReadV1));
        Assert.SequenceEqual(railBytes, await File.ReadAllBytesAsync(railFile));
        Assert.Equal(shortcut with { Publisher = owner.PublisherId }, (await preferences.LoadAsync()).DesktopPanels!.Single());
    }

    var planned = Package("2.0.0", second, two);
    await Reject(() => Install(planned), "signer_update_required");
    await Assert.ThrowsAsync<IOException>(() => RetentionUpdate(catalog, planned, (_, _, _) => throw new IOException("interrupted")));
    Assert.Equal(1, (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.SigningGeneration);
    var updated = await RetentionUpdate(catalog, planned);
    await CheckContinuity(updated);
    await catalog.RollbackAsync(id);
    Assert.Equal(1, (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.SigningGeneration);
    await Reject(() => RetentionUpdate(catalog, Package("3.0.0", first, one)));
    await catalog.SetActiveVersionAsync(id, updated.Version);
    await Reject(() => RetentionUpdate(catalog, Package("3.0.0", later, Issue(later, one))));
    await Reject(() => RetentionUpdate(catalog, Package("3.0.0", root, null)));
    await catalog.SetEnabledAsync(id, true);
    var recovered = await RetentionUpdate(catalog, Package("3.0.0", emergency, revoked));
    await CheckContinuity(recovered);
    catalog = new WidgetCatalog(catalogRoot);
    var seen = false;
    await foreach (var active in catalog.DiscoverEnabledAsync())
    {
        Assert.Equal(3, active.ActiveVersion.SigningGeneration);
        seen = true;
    }
    Assert.True(seen, "Recovery lost enabled state");
    await catalog.SetEnabledAsync(id, false);
    await Reject(() => catalog.RollbackAsync(id));
    await Reject(() => catalog.SetActiveVersionAsync(id, updated.Version));
    await Reject(() => RetentionUpdate(catalog, Package("4.0.0", second, two)));
    await Reject(() => RetentionUpdate(catalog, Package("4.0.0", later, Issue(later, Issue(first, two)))));
    await catalog.UninstallAsync(id);
    await Reject(() => Install(Package("5.0.0", second, two)));
    await Install(Package("5.0.0", later, four));
    Assert.Equal(identity, InstalledWidgetAuthority.Identity((await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion));

    // Offline installations may miss an entire rotation and a recovery.
    catalog = new WidgetCatalog(Path.Combine(temp.Path, "offline"));
    await Install(Package("1.0.0", first, one));
    await RetentionUpdate(catalog, Package("5.0.0", later, four));
    await Reject(() => catalog.RollbackAsync(id));
    Assert.Equal(4, (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.SigningGeneration);

    // A publisher that originally signed directly can delegate under the same
    // root. Even a fresh direct signature cannot bypass the new key history.
    catalog = new WidgetCatalog(Path.Combine(temp.Path, "direct"));
    await Install(Package("1.0.0", root, null));
    var direct = (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;
    var delegated = await RetentionUpdate(catalog, planned);
    Assert.Equal(InstalledWidgetAuthority.Identity(direct), InstalledWidgetAuthority.Identity(delegated));
    await Reject(() => RetentionUpdate(catalog, Package("3.0.0", root, null)));
    await Reject(() => RetentionUpdate(catalog, Package("3.0.0", later, Issue(later, one))));
    await catalog.SetEnabledAsync(id, false);
    await catalog.RollbackAsync(id);
    await RetentionUpdate(catalog, Package("4.0.0", emergency, revoked));
    await Reject(() => catalog.RollbackAsync(id));
}

static async Task SignedUpdates(bool nativeUpdate)
{
    if (nativeUpdate && (!OperatingSystem.IsWindows() ||
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64))
        return;
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    const string id = "dev.test.retention";
    var fingerprint = WidgetPackageSignature.Fingerprint(key);

    string Pack(ECDsa signer, string version, string? corruption = null, string packageId = id)
    {
        var manifest = new WidgetManifest
        {
            Id = packageId, Publisher = packageId == id ? "dev.test" : "widgetrail.samples", Name = "Signing test", Version = version,
            PinningSupported = true,
            Presentation = new WidgetPresentation { DockPanels = [new("voice.call", "Voice chat", WidgetGlyph.Connection)] },
            Permissions = [PlatformCapabilities.AppLibraryReadV1, PlatformCapabilities.AppLibraryLaunchV1],
            HostApi = new HostApiRange("1.0", 1), SignatureFormat = WidgetManifest.SignatureV1,
            Entrypoint = new WidgetEntrypoint("dotnet-worker", "payload/Widget.dll", "Example.Widget"),
        };
        var files = new Dictionary<string, byte[]>
        {
            ["styles/default.wrss"] = "body {}"u8.ToArray(),
            ["manifest.json"] = ManifestJson.Serialize(manifest),
            ["payload/Widget.dll"] = "test fixture"u8.ToArray(),
        };
        if (nativeUpdate && version == "2.0.0")
        {
            // Use the test apphost only as a real PE header fixture. It is never launched.
            manifest = manifest with
            {
                Entrypoint = new WidgetEntrypoint(WidgetEntrypointRuntimes.NativeWorkerV1,
                    Executable: "payload/Worker.exe")
            };
            files["manifest.json"] = ManifestJson.Serialize(manifest);
            files.Remove("payload/Widget.dll");
            var image = File.ReadAllBytes(Environment.ProcessPath!);
            if (corruption == "wrong-arch")
            {
                var pe = BitConverter.ToInt32(image, 60);
                image[pe + 4] = 0x64;
                image[pe + 5] = 0xaa;
            }
            files["payload/Worker.exe"] = image;
        }
        byte[] envelope = WidgetPackageSignature.Sign(signer, files.Select(pair => (pair.Key, pair.Value)));
        switch (corruption)
        {
            case "signature": envelope[^1] ^= 1; break;
            case "wrong curve": envelope[18] ^= 1; break;
            case "trailing": envelope = [..envelope, 0]; break;
            case "version": files["manifest.json"] = ManifestJson.Serialize(manifest with { Version = "3.2.1" }); break;
            case "removed": files.Remove("styles/default.wrss"); break;
            case "added": files.Add("unknown", []); break;
            case "renamed": files.Add("style.wrss", files["styles/default.wrss"]); files.Remove("styles/default.wrss"); break;
            case "payload": files["payload/Widget.dll"][0] ^= 1; break;
        }
        if (corruption != "missing") files.Add(WidgetPackageSignature.EntryName, envelope);
        var path = Path.Combine(temp.Path, $"{Guid.NewGuid():N}.wrwidget");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var file in files.Reverse())
        {
            using var target = archive.CreateEntry(file.Key).Open();
            target.Write(file.Value);
        }
        return path;
    }

    foreach (var damage in new[] { "signature", "wrong curve", "trailing", "missing", "version", "removed", "added", "renamed", "payload" })
    {
        var bad = Pack(key, "1.0.0", damage);
        var error = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.CreateInstaller().ValidateAsync(bad));
        Assert.Equal("invalid_signature", error.Code);
    }
    var path = Pack(key, "1.0.0");
    Assert.Equal(fingerprint, (await catalog.CreateInstaller().ValidateAsync(path)).SignerFingerprint);
    Assert.Equal("widget_signer_approval_required", (await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.InstallAsync(path))).Code);
    async Task<InstalledWidgetVersion> Install(string package, string expected)
    {
        await using var stream = File.OpenRead(package);
        return await catalog.InstallAsync(stream, WidgetPackageTrustApproval.None, default, expected);
    }
    Assert.Equal("widget_signer_changed", (await Assert.ThrowsAsync<WidgetPackageException>(() =>
        Install(path, WidgetPackageSignature.Fingerprint(stranger)))).Code);
    var first = await Install(path, fingerprint);
    var owner = InstalledWidgetAuthority.Identity(first);
    Assert.Equal("signed." + fingerprint, owner.PublisherId);
    var rail = new RailPreferencesStore(new(temp.Path));
    var choice = new DesktopPanelChoice(id, first.Id, owner.PublisherId, "voice.call", DuringActivity: true);
    await rail.SaveAsync(new RailPreferences { DesktopPanels = [choice] });
    var originalRail = await File.ReadAllBytesAsync(Path.Combine(temp.Path, "rail-layout.json"));
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    var state = new PrivateStateStore(Path.Combine(temp.Path, "widget-state"));
    var json = Convert.ToBase64String("{\"remember\":true}"u8);
    await state.WriteAsync(owner, new(json, 0), default);
    await consent.SetDecisionAsync(owner, PlatformCapabilities.AppLibraryReadV1, ConsentDecision.Grant);
    await consent.SetDecisionAsync(owner, PlatformCapabilities.AppLibraryLaunchV1, ConsentDecision.Deny);
    await catalog.SetEnabledAsync(id, true);
    bool guarded = false;
    var untouched = Path.Combine(temp.Path, "untouched");
    if (nativeUpdate)
    {
        Assert.Equal("invalid_native_worker", (await Assert.ThrowsAsync<WidgetPackageException>(() =>
            RetentionUpdate(catalog, Pack(key, "2.0.0", "wrong-arch")))).Code);
        Assert.Equal(first.Version, (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);
    }
    var second = await RetentionUpdate(catalog, Pack(key, "2.0.0"), async (prior, next, token) =>
    {
        guarded = true;
        var settings = new WidgetSettingsTransfer(Path.Combine(untouched, "widget-state"),
            new ConsentStore(Path.Combine(untouched, "consent")));
        await settings.CopyAsync(prior, next, token);
    });
    Assert.True(guarded && !Directory.Exists(untouched), "Signed updates must run admission without copying state");
    Assert.Equal(owner, InstalledWidgetAuthority.Identity(second));
    Assert.True(first.ContentDigest != second.ContentDigest, "Build digest did not change");
    catalog = new WidgetCatalog(root);
    var current = InstalledWidgetAuthority.Identity((await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion);
    Assert.Equal(json, (await state.ReadAsync(current, default)).CanonicalJsonBase64);
    var savedPanel = (await rail.LoadAsync()).DesktopPanels!.Single();
    Assert.Equal(new DesktopPanelChoice(id, second.Id, current.PublisherId,
        second.Manifest.Presentation.DockPanels!.Single().LayoutId, true), savedPanel);
    Assert.SequenceEqual(originalRail, await File.ReadAllBytesAsync(Path.Combine(temp.Path, "rail-layout.json")));
    Assert.Equal<ConsentDecision?>(ConsentDecision.Grant, await consent.GetDecisionAsync(current, PlatformCapabilities.AppLibraryReadV1));
    Assert.Equal<ConsentDecision?>(ConsentDecision.Deny, await consent.GetDecisionAsync(current, PlatformCapabilities.AppLibraryLaunchV1));
    Assert.Equal<ConsentDecision?>(null, await consent.GetDecisionAsync(current, PlatformCapabilities.AppRunningReadV1));
    Assert.True(!(await state.ReadAsync(owner with { PublisherId = "unsigned." + first.ContentDigest }, default)).Exists,
        "Signed state escaped its owner");
    var other = Pack(stranger, "3.0.0");
    var unsigned = CreatePackage(temp.Path, id, "dev.test", "3.0.0");
    foreach (var replacement in new[] { other, unsigned })
    {
        Assert.Equal("widget_signer_changed", (await Assert.ThrowsAsync<WidgetPackageException>(() =>
            RetentionUpdate(catalog, replacement))).Code);
        Assert.Equal("widget_signer_changed", (await Assert.ThrowsAsync<WidgetPackageException>(() =>
            catalog.InstallAsync(replacement))).Code);
        Assert.Equal(second.Version, (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);
    }
    await catalog.SetEnabledAsync(id, false);
    await catalog.RollbackAsync(id);
    await catalog.SetEnabledAsync(id, true);
    var admitted = 0;
    await foreach (var widget in catalog.DiscoverEnabledAsync())
    {
        Assert.Equal(owner, InstalledWidgetAuthority.Identity(widget.ActiveVersion));
        Assert.Equal(first.Version, widget.ActiveVersion.Version);
        admitted++;
    }
    Assert.Equal(1, admitted);
    var marker = Path.Combine(first.InstallPath, ".wrail-integrity.json");
    var original = await File.ReadAllTextAsync(marker);
    var metadata = System.Text.Json.Nodes.JsonNode.Parse(original)!;
    metadata["signature"] = Convert.ToBase64String(new byte[WidgetPackageSignature.EnvelopeSize]);
    await File.WriteAllTextAsync(marker, metadata.ToJsonString());
    Assert.Equal("invalid_signature", (await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.DiscoverAsync())).Code);
    await File.WriteAllTextAsync(marker, original);
    await catalog.SetEnabledAsync(id, false);
    await catalog.UninstallAsync(id);
    Assert.Equal("widget_signer_changed", (await Assert.ThrowsAsync<WidgetPackageException>(() =>
        Install(other, WidgetPackageSignature.Fingerprint(stranger)))).Code);
    var signedOnly = new WidgetCatalog(Path.Combine(temp.Path, "signed-widgets"),
        new WidgetCatalogOptions { ReleaseFingerprint = fingerprint });
    Assert.Equal("unsigned_widget", (await Assert.ThrowsAsync<WidgetPackageException>(() =>
        signedOnly.InstallAsync(unsigned))).Code);
    const string official = "widgetrail.samples.signing-test";
    Assert.Equal("official_signer_required", (await Assert.ThrowsAsync<WidgetPackageException>(() =>
        signedOnly.InstallAsync(Pack(stranger, "1.0.0", packageId: official)))).Code);
    await using (var seed = File.OpenRead(Pack(key, "1.0.0", packageId: official)))
        Assert.True(await signedOnly.SeedInitialPackageAsync(seed, official), "Seed was rejected");
    var seeded = (await signedOnly.DiscoverAsync()).Widgets.Single();
    Assert.True(seeded.Enabled && seeded.ActiveVersion.SignerFingerprint == fingerprint, "Signed seed not enrolled");
    var legacy = new WidgetCatalog(Path.Combine(temp.Path, "unsigned"));
    await legacy.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    Assert.Equal("widget_owner_changed", (await Assert.ThrowsAsync<WidgetPackageException>(() =>
        RetentionUpdate(legacy, Pack(key, "2.0.0")))).Code);
}

static async Task RetainedUpdateReuse()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    const string id = "dev.test.retention";
    await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    var archive = CreatePackage(temp.Path, id, "dev.test", "2.0.0");
    var saved = await RetentionUpdate(catalog, archive);
    var payload = Path.Combine(saved.InstallPath, "payload", "Widget.dll");
    var stamp = File.GetLastWriteTimeUtc(payload);
    await catalog.RollbackAsync(id);
    var copies = 0;
    using var cancelled = new CancellationTokenSource();
    await Assert.ThrowsAsync<OperationCanceledException>(() => RetentionUpdate(catalog, archive,
        (_, _, _) => { cancelled.Cancel(); cancelled.Token.ThrowIfCancellationRequested(); return Task.CompletedTask; }, cancelled.Token));
    Assert.Equal(new Version(1, 0, 0), (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);
    var conflict = CreatePackage(temp.Path, id, "dev.test", "2.0.0", [new("payload/changed.txt", "different package")]);
    var rejected = await Assert.ThrowsAsync<WidgetPackageException>(() => RetentionUpdate(catalog, conflict,
        (_, _, _) => { copies++; return Task.CompletedTask; }));
    Assert.Equal("retained_version_mismatch", rejected.Code);
    Assert.Equal(0, copies);
    Assert.True(!File.Exists(Path.Combine(saved.InstallPath, "payload", "changed.txt")), "Conflicting bytes overwrote the retained version.");
    await catalog.SetEnabledAsync(id, true);
    var reused = await RetentionUpdate(catalog, archive, (_, _, _) => { copies++; return Task.CompletedTask; });
    var current = (await catalog.DiscoverAsync()).Widgets.Single();
    Assert.True(current.Enabled && current.ActiveVersion.Version == new Version(2, 0, 0), "Retained update did not preserve enabled state and select the reviewed version.");
    Assert.Equal(saved.ContentDigest, reused.ContentDigest);
    Assert.Equal(saved.InstallPath, reused.InstallPath);
    Assert.Equal(stamp, File.GetLastWriteTimeUtc(payload));
    Assert.Equal(1, copies);
    Assert.Equal(2, current.Versions.Count);
}

static async Task BrowserOwnerPreflight()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    const string id = "dev.test.retention";
    var catalog = new WidgetCatalog(root);
    var profiles = new WidgetRail.PlatformSettings.BrowserProfileLifecycleStore(temp.Path);
    Directory.CreateDirectory(profiles.DirectoryPath);
    var path = Path.Combine(profiles.DirectoryPath, WidgetRail.PlatformSettings.BrowserProfileLifecycleStore.OwnerKey(id) + ".json");
    foreach (var corrupt in new[] { "unreadable", "{}", new string('x', 512 * 1024 + 1) })
    {
        await File.WriteAllTextAsync(path, corrupt);
        var error = await Assert.ThrowsAsync<WidgetPackageException>(() =>
            catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0")));
        Assert.Equal("browser_profile_invalid", error.Code);
        Assert.Equal(corrupt, await File.ReadAllTextAsync(path));
        Assert.Equal(0, (await catalog.DiscoverAsync()).Widgets.Count);
    }
    File.Delete(path);
    await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    await profiles.RegisterAsync(id, "persistent-fixture", null);
    var valid = await File.ReadAllBytesAsync(path);
    await File.WriteAllTextAsync(path, "{");
    var rejected = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        RetentionUpdate(catalog, CreatePackage(temp.Path, id, "dev.test", "2.0.0")));
    Assert.Equal("browser_profile_invalid", rejected.Code);
    var current = (await catalog.DiscoverAsync()).Widgets.Single();
    Assert.Equal(1, current.Versions.Count);
    Assert.Equal(new Version(1, 0, 0), current.ActiveVersion.Version);
    await File.WriteAllBytesAsync(path, valid);
    await RetentionUpdate(catalog, CreatePackage(temp.Path, id, "dev.test", "2.0.0"));
    Assert.SequenceEqual(valid, await File.ReadAllBytesAsync(path));
}

static async Task RetentionMalformedReceipts()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    const string id = "dev.test.retention";
    var catalog = new WidgetCatalog(root);
    await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    await RetentionUpdate(catalog, CreatePackage(temp.Path, id, "dev.test", "2.0.0"));
    var path = Path.Combine(root, "retention", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))) + ".json");
    foreach (var malformed in new[] { "{", "{}", new string('x', 4097),
        "{\"Id\":\"../outside\",\"Incoming\":\"2.0.0\"}",
        "{\"Id\":\"dev.test.retention\",\"Incoming\":\"../outside\"}" })
    {
        await File.WriteAllTextAsync(path, malformed);
        await catalog.SetEnabledAsync(id, false);
        var current = (await catalog.DiscoverAsync()).Widgets.Single();
        Assert.Equal(2, current.Versions.Count);
        Assert.Equal(new Version(2, 0, 0), current.ActiveVersion.Version);
    }
    // A valid install replaces a malformed maintenance receipt safely.
    await RetentionUpdate(catalog, CreatePackage(temp.Path, id, "dev.test", "3.0.0"));
    Assert.SequenceEqual(["3.0.0", "2.0.0"], (await catalog.DiscoverAsync()).Widgets.Single().Versions.Select(item => item.Version.ToString()));
}

static async Task RetentionUpdates()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    const string id = "dev.test.retention";
    await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    await catalog.SetEnabledAsync(id, true);
    for (var major = 2; major <= 12; major++)
    {
        var result = await RetentionUpdate(catalog, CreatePackage(temp.Path, id, "dev.test", $"{major}.0.0"));
        Assert.True(!result.RetentionCleanupPending, "Unlocked retention remained pending.");
        var current = (await catalog.DiscoverAsync()).Widgets.Single();
        Assert.True(current.Enabled, "Retention disabled the widget.");
        Assert.Equal(new Version(major, 0, 0), current.ActiveVersion.Version);
        Assert.SequenceEqual([$"{major}.0.0", $"{major - 1}.0.0"], current.Versions.Select(item => item.Version.ToString()));
    }
    await catalog.SetEnabledAsync(id, false);
    await catalog.RollbackAsync(id);
    Assert.Equal(new Version(11, 0, 0), (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);
    await catalog.SetActiveVersionAsync(id, new Version(12, 0, 0));
    Assert.Equal(2, (await catalog.DiscoverAsync()).Widgets.Single().Versions.Count);
}

static async Task RetentionFailures()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    const string id = "dev.test.retention";
    var legacy = new WidgetCatalog(root, new WidgetCatalogOptions { RetainedVersionsPerWidget = 8 });
    for (var major = 1; major <= 8; major++)
        await legacy.InstallAsync(CreatePackage(temp.Path, id, "dev.test", $"{major}.0.0"));
    await legacy.SetActiveVersionAsync(id, new Version(3, 0, 0));
    await legacy.SetEnabledAsync(id, true);
    var catalog = new WidgetCatalog(root);
    var incoming = CreatePackage(temp.Path, id, "dev.test", "9.0.0");
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => RetentionUpdate(catalog, incoming, token: cancelled.Token));
    }
    Assert.Equal(8, (await catalog.DiscoverAsync()).Widgets.Single().Versions.Count);
    await Assert.ThrowsAsync<IOException>(() => RetentionUpdate(catalog, incoming,
        (_, _, _) => throw new IOException("simulated settings failure")));
    var failed = (await catalog.DiscoverAsync()).Widgets.Single();
    Assert.True(failed.Enabled && failed.ActiveVersion.Version == new Version(3, 0, 0), "Failed update changed selection or enabled state.");
    Assert.SequenceEqual(["8.0.0", "3.0.0"], failed.Versions.Select(item => item.Version.ToString()));
    await RetentionUpdate(catalog, incoming);
    Assert.SequenceEqual(["9.0.0", "3.0.0"], (await catalog.DiscoverAsync()).Widgets.Single().Versions.Select(item => item.Version.ToString()));
}

static async Task RetentionRecovery()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    const string id = "dev.test.retention";
    var catalog = new WidgetCatalog(root);
    var first = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    await RetentionUpdate(catalog, CreatePackage(temp.Path, id, "dev.test", "2.0.0"));
    // Windows prevents retirement while a running generation pins its files.
    if (OperatingSystem.IsWindows())
    {
        using var lease = File.Open(Path.Combine(first.InstallPath, "manifest.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        var updated = await RetentionUpdate(catalog, CreatePackage(temp.Path, id, "dev.test", "3.0.0"));
        Assert.True(updated.RetentionCleanupPending, "Locked generation was not reported pending.");
        Assert.Equal(new Version(3, 0, 0), (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);
    }
    else await RetentionUpdate(catalog, CreatePackage(temp.Path, id, "dev.test", "3.0.0"));
    await catalog.SetEnabledAsync(id, false);
    Assert.SequenceEqual(["3.0.0", "2.0.0"], (await catalog.DiscoverAsync()).Widgets.Single().Versions.Select(item => item.Version.ToString()));
    // Simulate process exit after publication, before selection and cleanup.
    await new WidgetCatalog(root, new WidgetCatalogOptions { RetainedVersionsPerWidget = 8 })
        .InstallAsync(CreatePackage(temp.Path, id, "dev.test", "4.0.0"));
    var receipt = Path.Combine(root, "retention", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))) + ".json");
    await File.WriteAllTextAsync(receipt, "{\"Id\":\"dev.test.retention\",\"Incoming\":\"4.0.0\",\"Previous\":\"3.0.0\"}");
    await new WidgetCatalog(root).SetEnabledAsync(id, false);
    var recovered = (await catalog.DiscoverAsync()).Widgets.Single();
    Assert.Equal(new Version(3, 0, 0), recovered.ActiveVersion.Version);
    Assert.SequenceEqual(["4.0.0", "3.0.0"], recovered.Versions.Select(item => item.Version.ToString()));
    Assert.True(!File.Exists(receipt), "Completed recovery retained its receipt.");
}

static async Task StartupActiveSelections()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    var old = await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.first", "dev.test", "1.0.0"));
    var current = await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.first", "dev.test", "2.0.0"));
    var requested = await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.requested", "dev.test", "1.0.0"));
    var disabled = await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.disabled", "dev.test", "1.0.0"));
    await catalog.SetActiveVersionAsync(current.Id, current.Version);
    await catalog.SetEnabledAsync(current.Id, true);
    await catalog.SetEnabledAsync(requested.Id, true);
    File.Delete(Path.Combine(old.InstallPath, "manifest.json"));
    File.Delete(Path.Combine(disabled.InstallPath, "manifest.json"));
    var inventory = await catalog.InspectInventoryAsync();
    Assert.Equal(3, inventory.Widgets.Count);
    Assert.Equal(2, inventory.Widgets.Single(entry => entry.Id == current.Id).Versions.Count);
    Assert.Equal(disabled.Id, inventory.Widgets.Single(entry => entry.Id == disabled.Id).Name);
    var admitted = new List<CatalogWidget>();
    await foreach (var widget in catalog.DiscoverEnabledAsync([requested.Id])) admitted.Add(widget);
    Assert.SequenceEqual(new[] { requested.Id, current.Id }, admitted.Select(widget => widget.Id));
    Assert.Equal(current.Version, admitted[1].ActiveVersion.Version);
    Assert.True(admitted.All(widget => widget.Versions.Count == 1), "Startup hashed retained versions.");
    Assert.True(admitted.All(widget => widget.ActiveVersion.VerifiedFiles.Count > 0), "Startup returned an unverified executable descriptor.");
    await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.DiscoverAsync());
    File.AppendAllText(Path.Combine(requested.InstallPath, "manifest.json"), " ");
    await Assert.ThrowsAsync<WidgetPackageException>(async () => {
        await foreach (var _ in catalog.DiscoverEnabledAsync([requested.Id])) { }
    });
    // Inventory remains descriptive even when selected bytes fail validation.
    Assert.Equal(3, (await catalog.InspectInventoryAsync()).Widgets.Count);
}

static async Task StartupSelectionRaces()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    var first = await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.first", "dev.test", "1.0.0"));
    var last = await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.last", "dev.test", "1.0.0"));
    await catalog.SetEnabledAsync(first.Id, true); await catalog.SetEnabledAsync(last.Id, true);
    await using (var stream = catalog.DiscoverEnabledAsync([first.Id]).GetAsyncEnumerator())
    {
        Assert.True(await stream.MoveNextAsync(), "Requested widget was not yielded.");
        await catalog.SetEnabledAsync(last.Id, false);
        var error = await Assert.ThrowsAsync<WidgetPackageException>(async () => { await stream.MoveNextAsync(); });
        Assert.Equal("catalog_changed", error.Code);
    }
    using var cancel = new CancellationTokenSource();
    await using var cancelled = catalog.DiscoverEnabledAsync(cancellationToken: cancel.Token).GetAsyncEnumerator();
    Assert.True(await cancelled.MoveNextAsync(), "Enabled widget missing before cancellation.");
    cancel.Cancel();
    await Assert.ThrowsAsync<OperationCanceledException>(async () => { await cancelled.MoveNextAsync(); });
}

static async Task ReviewedSettingsContinuity()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    const string id = "dev.test.settings";
    var old = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    await catalog.SetEnabledAsync(id, true);
    var stateRoot = Path.Combine(temp.Path, "state");
    var store = new PrivateStateStore(stateRoot);
    var oldIdentity = new BrokerWidgetIdentity(id, InstalledWidgetAuthority.PublisherId(old), "old");
    var json = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"Enabled\":true,\"SetupSeen\":true}"));
    await store.WriteAsync(oldIdentity, new(json, 0), default);
    var package = CreatePackage(temp.Path, id, "dev.test", "2.0.0");
    var target = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    await using (var rejected = File.OpenRead(package))
        await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.UpdateFromFileAsync(rejected, target,
            WidgetPackageTrustApproval.None, (_, _) => throw new InvalidOperationException("not approved"),
            default, new WidgetSettingsTransfer(stateRoot, new ConsentStore(Path.Combine(temp.Path, "consent"))).CopyAsync));
    Assert.Equal(1, Directory.GetFiles(stateRoot, "*.json").Length);
    await using (var failedSettings = File.OpenRead(package))
        await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.UpdateFromFileAsync(failedSettings, target,
            WidgetPackageTrustApproval.None, (_, _) => Task.CompletedTask, default,
            (_, _, _) => throw new WidgetPackageException("settings_transfer_failed", "fixture")));
    Assert.Equal(1, (await catalog.DiscoverAsync()).Widgets.Single().Versions.Count);
    Assert.True((await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Failed settings preparation disabled the widget.");
    await using var input = File.OpenRead(package);
    var next = await catalog.UpdateFromFileAsync(input, target, WidgetPackageTrustApproval.None,
        (_, _) => Task.CompletedTask, default, new WidgetSettingsTransfer(stateRoot, new ConsentStore(Path.Combine(temp.Path, "consent"))).CopyAsync);
    var nextIdentity = new BrokerWidgetIdentity(id, InstalledWidgetAuthority.PublisherId(next), "new");
    Assert.True(nextIdentity.PublisherId != oldIdentity.PublisherId, "Update reused security authority.");
    Assert.Equal(json, (await store.ReadAsync(nextIdentity, default)).CanonicalJsonBase64);
    Assert.Equal(json, (await store.ReadAsync(oldIdentity, default)).CanonicalJsonBase64);
    Assert.True((await catalog.DiscoverAsync()).Widgets.Single().Enabled, "Update disabled the widget.");
    // Raw install has no preference-transfer grant, even for the same manifest publisher/ID.
    await catalog.SetEnabledAsync(id, false);
    var raw = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "3.0.0"));
    Assert.True(!(await store.ReadAsync(new(id, InstalledWidgetAuthority.PublisherId(raw), "raw"), default)).Exists,
        "Unreviewed install inherited settings.");
}

static async Task ReviewedReplayContinuity()
{
    foreach (var scenario in new[] { "enabled", "stopped", "source-denied", "destination-denied", "removed-capability",
        "stop-during-update", "revoke-during-update", "destination-revoked-during-update", "publication-failed", "completion-interrupted",
        "completion-after-settings", "old-consent-retired", "uninstall", "uninstall-pending", "unreviewed" })
    {
        using var temp = new TemporaryDirectory();
        var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
        var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
        var settings = new PlatformSettingsStore(new(temp.Path));
        var transfer = new WidgetSettingsTransfer(Path.Combine(temp.Path, "widget-state"), consent);
        const string id = "dev.test.replay-update";
        var capture = PlatformCapabilities.WindowCaptureV1;
        var old = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0", permissions: [capture]));
        await catalog.SetActiveVersionAsync(id, old.Version);
        var owner = InstalledWidgetAuthority.Identity(old);
        var initial = new CaptureReplayPreferences { Revision = 7, OwnerPackageId = owner.PackageId,
            OwnerPublisherId = owner.PublisherId, OwnerInstanceId = owner.InstanceId,
            Settings = new() { Enabled = scenario != "stopped", AutoStart = true },
            Approvals = new([new(new string('a', 64), "Fixture game")]) };
        await settings.UpdateAsync(document => document with { ReplayCapture = initial });
        await consent.SetDecisionAsync(owner, capture, scenario == "source-denied" ? ConsentDecision.Deny : ConsentDecision.Grant);
        var archive = CreatePackage(temp.Path, id, "dev.test", "2.0.0", permissions: scenario == "removed-capability" ? [] : [capture]);
        async Task Prepare(InstalledWidgetVersion previous, InstalledWidgetVersion replacement, CancellationToken token)
        {
            if (scenario == "destination-denied") await consent.SetDecisionAsync(InstalledWidgetAuthority.Identity(replacement), capture, ConsentDecision.Deny, token);
            await transfer.CopyAsync(previous, replacement, token);
            Assert.Equal(initial, (await settings.LoadAsync()).ReplayCapture);
            await Recover(); // The old version is still selected: preparation grants no authority.
            Assert.Equal(initial, (await settings.LoadAsync()).ReplayCapture);
            if (scenario == "stop-during-update")
                await settings.UpdateAsync(document => document with { ReplayCapture = document.ReplayCapture with
                    { Revision = 8, Settings = document.ReplayCapture.Settings with { Enabled = false } } });
            if (scenario == "revoke-during-update") await consent.SetDecisionAsync(owner, capture, ConsentDecision.Deny);
            if (scenario == "destination-revoked-during-update") await consent.SetDecisionAsync(InstalledWidgetAuthority.Identity(replacement), capture, ConsentDecision.Deny);
            if (scenario == "publication-failed") throw new IOException("Injected pre-publication failure");
        }
        async Task Complete(InstalledWidgetVersion selected, CancellationToken token)
        {
            Assert.Equal(selected.Version, (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);
            if (scenario == "completion-after-settings")
            {
                var selectedOwner = InstalledWidgetAuthority.Identity(selected);
                await settings.UpdateAsync(document => document with { ReplayCapture = document.ReplayCapture with
                    { Revision = 8, OwnerPublisherId = selectedOwner.PublisherId, OwnerInstanceId = selectedOwner.InstanceId } });
                throw new IOException("Injected interruption after settings commit before receipt retirement");
            }
            if (scenario is "completion-interrupted" or "uninstall-pending") throw new IOException("Injected post-selection interruption");
            if (scenario == "old-consent-retired")
            {
                // Simulate exact old-authority consent retirement after reviewed
                // decisions have moved. The selected successor grant remains.
                var decisions = await consent.LoadAsync();
                await File.WriteAllBytesAsync(consent.DocumentFile, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                    decisions with { Revision = decisions.Revision + 1, Entries = decisions.Entries.Where(entry => entry.PublisherId != owner.PublisherId).ToArray() }, BrokerJson.StrictOptions));
            }
            await transfer.CompleteAsync(selected, token);
        }
        if (scenario == "unreviewed")
        {
            var raw = await catalog.InstallAsync(archive); await catalog.SetActiveVersionAsync(id, raw.Version);
        }
        else
        {
            await using var input = File.OpenRead(archive);
            var update = catalog.UpdateFromFileAsync(input, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))),
                WidgetPackageTrustApproval.None, (_, _) => Task.CompletedTask, default, Prepare, Complete);
            if (scenario == "publication-failed") await Assert.ThrowsAsync<IOException>(() => update);
            else if (scenario is "completion-interrupted" or "completion-after-settings" or "uninstall-pending") await Assert.ThrowsAsync<WidgetPackageException>(() => update);
            else await update;
        }
        if (scenario is "uninstall" or "uninstall-pending") await catalog.UninstallAsync(id);
        await Recover();
        var first = (await settings.LoadAsync()).ReplayCapture;
        await Recover();
        Assert.Equal(first, (await settings.LoadAsync()).ReplayCapture); // Retry is idempotent.
        var shouldMigrate = scenario is "enabled" or "stopped" or "completion-interrupted" or "completion-after-settings" or "old-consent-retired";
        if (shouldMigrate)
        {
            var selected = (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;
            Assert.Equal(initial with { Revision = 8, OwnerPublisherId = InstalledWidgetAuthority.PublisherId(selected),
                OwnerInstanceId = InstalledWidgetAuthority.Identity(selected).InstanceId }, first);
        }
        else if (scenario == "stop-during-update")
            Assert.Equal(initial with { Revision = 8, Settings = initial.Settings with { Enabled = false } }, first);
        else if (scenario is "uninstall" or "uninstall-pending")
            Assert.True(first.OwnerPackageId is null && !first.Settings.Enabled && !first.Settings.AutoStart, "Uninstall resurrected replay authority");
        else Assert.Equal(initial, first);
        if (scenario == "publication-failed") Assert.Equal(old.Version, (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);

        async Task Recover()
        {
            var snapshot = await catalog.DiscoverAsync();
            await new ReviewedReplayOwnerTransfer(temp.Path, consent).RecoverAsync(actor => snapshot.Widgets.Any(widget =>
                InstalledWidgetAuthority.Identity(widget.ActiveVersion) == actor && widget.ActiveVersion.Manifest.Permissions
                    .Concat(widget.ActiveVersion.Manifest.OptionalPermissions).Contains(capture)), default);
        }
    }
}

static async Task ReviewedPermissionContinuity()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    var stateRoot = Path.Combine(temp.Path, "state");
    var continuity = new AppLibraryContinuityStore(consent.RootDirectory);
    var transfer = new WidgetSettingsTransfer(stateRoot, consent);
    const string id = "dev.test.continuity";
    var read = PlatformCapabilities.AppLibraryReadV1;
    var launch = PlatformCapabilities.AppLibraryLaunchV1;
    var added = PlatformCapabilities.AppRunningReadV1;
    var old = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0", permissions: [read, launch]));
    var source = new BrokerWidgetIdentity(id, InstalledWidgetAuthority.PublisherId(old), "source");
    await consent.SetDecisionAsync(source, read, ConsentDecision.Grant);
    await consent.SetDecisionAsync(source, launch, ConsentDecision.Deny);
    var json = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"selected\":\"saved-fixture\"}"));
    await new PrivateStateStore(stateRoot).WriteAsync(source, new(json, 0), default);
    var issuer = new AppLibrarySavedIdIssuer(new byte[32]);
    var savedId = issuer.Issue(source, "steam:123");
    var previous = old;
    for (var version = 2; version <= 4; version++)
    {
        var archive = CreatePackage(temp.Path, id, "dev.test", $"{version}.0.0", permissions: [read, launch, added]);
        await using var input = File.OpenRead(archive);
        var next = await catalog.UpdateFromFileAsync(input, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))),
            WidgetPackageTrustApproval.None, (_, _) => Task.CompletedTask, default, transfer.CopyAsync);
        var target = new BrokerWidgetIdentity(id, InstalledWidgetAuthority.PublisherId(next), "target");
        Assert.Equal<ConsentDecision?>(ConsentDecision.Grant, await consent.GetDecisionAsync(target, read));
        Assert.Equal<ConsentDecision?>(ConsentDecision.Deny, await consent.GetDecisionAsync(target, launch));
        Assert.Equal<ConsentDecision?>(null, await consent.GetDecisionAsync(target, added));
        Assert.Equal(savedId, issuer.Issue(await continuity.ResolveAsync(target, default), "steam:123"));
        Assert.Equal(json, (await new PrivateStateStore(stateRoot).ReadAsync(target, default)).CanonicalJsonBase64);
        Assert.True(target.PublisherId != InstalledWidgetAuthority.PublisherId(previous), "Update reused security identity.");
        previous = next;
    }
    // Raw installation and an unapproved update cannot inherit this relationship.
    var raw = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "5.0.0", permissions: [read]));
    var rawIdentity = new BrokerWidgetIdentity(id, InstalledWidgetAuthority.PublisherId(raw), "raw");
    Assert.Equal<ConsentDecision?>(null, await consent.GetDecisionAsync(rawIdentity, read));
    Assert.Equal(rawIdentity, await continuity.ResolveAsync(rawIdentity, default));
    Assert.Equal(true, await ReviewedWidgetPreferences.SharesScopeAsync(consent.RootDirectory, id,
        source.PublisherId, InstalledWidgetAuthority.PublisherId(previous), default));
    Assert.Equal(false, await ReviewedWidgetPreferences.SharesScopeAsync(consent.RootDirectory, id,
        source.PublisherId, rawIdentity.PublisherId, default));
    // Failure to read consent blocks publication without selecting the replacement.
    await File.WriteAllTextAsync(consent.DocumentFile, "{broken");
    await using var failed = File.OpenRead(CreatePackage(temp.Path, id, "dev.test", "6.0.0", permissions: [read]));
    await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.UpdateFromFileAsync(failed,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))), WidgetPackageTrustApproval.None,
        (_, _) => Task.CompletedTask, default, transfer.CopyAsync));
    Assert.Equal(previous.Version, (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);
}

static async Task<int> FillConsentStore(ConsentStore store, string id)
{
    var document = await store.LoadAsync();
    var entries = document.Entries.ToList();
    byte[] Encode() => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
        document with { Entries = entries }, BrokerJson.StrictOptions);
    int initial = entries.Count;
    int length = Encode().Length;
    for (int n = 1; ; n++)
    {
        var entry = new ConsentEntry(id, "unsigned." + n.ToString("x64"),
            PlatformCapabilities.AppLibraryReadV1, ConsentDecision.Grant);
        length += System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(entry, BrokerJson.StrictOptions).Length + 1;
        if (length > ConsentStore.MaximumDocumentBytes) break;
        entries.Add(entry);
    }
    var bytes = Encode();
    Assert.True(ConsentStore.MaximumDocumentBytes - bytes.Length < 220, "Fixture must be within one grant of capacity.");
    await File.WriteAllBytesAsync(store.DocumentFile, bytes);
    return entries.Count - initial;
}

static async Task ConsentUpdateCapacity()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "widgets"));
    var store = new ConsentStore(Path.Combine(temp.Path, "consent"));
    const string id = "dev.test.retention";
    string[] capabilities = [PlatformCapabilities.AppLibraryReadV1, PlatformCapabilities.AppLibraryLaunchV1];
    var first = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0", permissions: capabilities));
    await catalog.SetActiveVersionAsync(id, first.Version);
    var old = InstalledWidgetAuthority.Identity(first);
    await store.SetDecisionsAsync(old, capabilities, ConsentDecision.Grant);
    await FillConsentStore(store, id);
    var problem = await Assert.ThrowsAsync<BrokerException>(() => store.CopyUpdateDecisionsAsync(old,
        old with { PublisherId = "unsigned." + new string('f', 64) }, capabilities, default));
    Assert.Equal("consent_too_large", problem.Code);
    var transfer = new WidgetSettingsTransfer(Path.Combine(temp.Path, "widget-state"), store);
    for (var major = 2; major <= 6; major++)
    {
        var replacement = await RetentionUpdate(catalog,
            CreatePackage(temp.Path, id, "dev.test", $"{major}.0.0", permissions: capabilities), transfer.CopyAsync);
        var current = (await catalog.DiscoverAsync()).Widgets.Single();
        Assert.Equal(replacement.Version, current.ActiveVersion.Version);
        var after = await store.LoadAsync();
        Assert.True(after.Entries.Count <= 6, "Superseded grants accumulated across updates.");
        foreach (var version in current.Versions)
            foreach (var capability in capabilities)
                Assert.Equal<ConsentDecision?>(ConsentDecision.Grant,
                    await store.GetDecisionAsync(InstalledWidgetAuthority.Identity(version), capability));
    }
    // A file containing only retained or out-of-scope decisions cannot be
    // made smaller by dropping somebody else's permissions.
    var saved = await store.LoadAsync();
    var installed = (await catalog.DiscoverAsync()).Widgets.Single().Versions.Select(InstalledWidgetAuthority.PublisherId).ToHashSet();
    var protectedOnly = saved.Entries.Where(entry => installed.Contains(entry.PublisherId)).ToArray();
    await File.WriteAllBytesAsync(store.DocumentFile, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
        saved with { Entries = protectedOnly }, BrokerJson.StrictOptions));
    await FillConsentStore(store, "dev.test.unrelated");
    var unchanged = await File.ReadAllBytesAsync(store.DocumentFile);
    var failed = await Assert.ThrowsAsync<WidgetPackageException>(() => RetentionUpdate(catalog,
        CreatePackage(temp.Path, id, "dev.test", "7.0.0", permissions: capabilities), transfer.CopyAsync));
    Assert.Equal("permission_store_full", failed.Code);
    Assert.SequenceEqual(unchanged, await File.ReadAllBytesAsync(store.DocumentFile));
    Assert.Equal(new Version(6, 0, 0), (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version);
}

static async Task ConsentMaintenance()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "widgets"));
    var store = new ConsentStore(Path.Combine(temp.Path, "consent"));
    const string id = "dev.test.retention";
    var read = PlatformCapabilities.AppLibraryReadV1;
    var one = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    var two = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "2.0.0"));
    var identity = InstalledWidgetAuthority.Identity(one);
    await catalog.SetActiveVersionAsync(id, one.Version);
    await catalog.SetEnabledAsync(id, false);
    foreach (var authority in new[] { identity, InstalledWidgetAuthority.Identity(two),
        identity with { PublisherId = "dev.test" },
        identity with { PackageId = "dev.test.uninstalled", PublisherId = "unsigned." + new string('d', 64) } })
        await store.SetDecisionAsync(authority, read, ConsentDecision.Grant);
    var denied = identity with { PublisherId = "unsigned." + new string('c', 64) };
    await store.SetDecisionAsync(denied, read, ConsentDecision.Deny);
    var original = await store.LoadAsync();
    int count = await FillConsentStore(store, id);
    var warnings = new List<string>();
    var results = await Task.WhenAll(catalog.RecoverConsentCapacityAsync(warnings.Add, default),
        new WidgetCatalog(catalog.Root).RecoverConsentCapacityAsync(warnings.Add, default));
    Assert.Equal(count, results.Sum());
    var after = await store.LoadAsync();
    Assert.SequenceEqual(original.Entries, after.Entries);
    Assert.Equal(original.Revision + 1, after.Revision);
    Assert.Equal(0, await catalog.RecoverConsentCapacityAsync(warnings.Add, default));
    Assert.Equal(0, warnings.Count);
    Assert.Equal(after.Revision, (await store.LoadAsync()).Revision);
    // A decision changed after enumeration must win over the obsolete grant list.
    Assert.Equal(0, await store.RemoveRetiredGrantsAsync(
        new HashSet<(string, string)> { (id, denied.PublisherId) }, default));
    Assert.Equal<ConsentDecision?>(ConsentDecision.Deny, await store.GetDecisionAsync(denied, read));
}

static async Task ConsentMaintenanceSafety()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "widgets"));
    var store = new ConsentStore(Path.Combine(temp.Path, "consent"));
    const string id = "dev.test.retention";
    var version = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    await store.SetDecisionAsync(InstalledWidgetAuthority.Identity(version), PlatformCapabilities.AppLibraryReadV1,
        ConsentDecision.Grant);
    await FillConsentStore(store, id);
    var warnings = new List<string>();
    var full = await File.ReadAllBytesAsync(store.DocumentFile);
    var unrelated = new WidgetCatalog(Path.Combine(temp.Path, "custom"));
    await unrelated.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "2.0.0"));
    Assert.Equal(0, await unrelated.RecoverConsentCapacityAsync(warnings.Add, default));
    Assert.SequenceEqual(full, await File.ReadAllBytesAsync(store.DocumentFile));
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    await Assert.ThrowsAsync<OperationCanceledException>(() => catalog.RecoverConsentCapacityAsync(warnings.Add, cts.Token));
    File.Delete(Path.Combine(version.InstallPath, "manifest.json"));
    Assert.Equal(0, await catalog.RecoverConsentCapacityAsync(warnings.Add, default));
    Assert.SequenceEqual(full, await File.ReadAllBytesAsync(store.DocumentFile));
    Assert.Equal(1, warnings.Count);
    await File.WriteAllTextAsync(store.DocumentFile, "{invalid");
    Assert.Equal(0, await catalog.RecoverConsentCapacityAsync(warnings.Add, default));
    Assert.Equal("{invalid", await File.ReadAllTextAsync(store.DocumentFile));
    Assert.Equal(2, warnings.Count);
}

static async Task UpdateContinuitySafety()
{
    using var temp = new TemporaryDirectory();
    var consent = new ConsentStore(Path.Combine(temp.Path, "consent"));
    var source = new BrokerWidgetIdentity("dev.test.continuity", "unsigned." + new string('a', 64), "source");
    var target = source with { PublisherId = "unsigned." + new string('b', 64) };
    var read = PlatformCapabilities.AppLibraryReadV1;
    var launch = PlatformCapabilities.AppLibraryLaunchV1;
    await consent.SetDecisionsAsync(source, [read, launch], ConsentDecision.Grant);
    await consent.SetDecisionAsync(target, read, ConsentDecision.Deny);
    await consent.CopyUpdateDecisionsAsync(source, target, [read], default);
    Assert.Equal<ConsentDecision?>(ConsentDecision.Deny, await consent.GetDecisionAsync(target, read));
    Assert.Equal<ConsentDecision?>(null, await consent.GetDecisionAsync(target, launch));
    Assert.Equal<ConsentDecision?>(ConsentDecision.Grant, await consent.GetDecisionAsync(source, read));
    var other = target with { PackageId = "dev.test.other" };
    await Assert.ThrowsAsync<BrokerException>(() => consent.CopyUpdateDecisionsAsync(source, other, [read], default));
    var scopes = new AppLibraryContinuityStore(consent.RootDirectory);
    await Assert.ThrowsAsync<BrokerException>(() => scopes.KeepAsync(source, other, default));
    // A retained destination with its own settings predates continuity metadata.
    await scopes.KeepAsync(source, target, default, destinationHasState: true);
    Assert.Equal(target, await scopes.ResolveAsync(target, default));
    await scopes.KeepAsync(source, target, default);
    Assert.Equal(target, await scopes.ResolveAsync(target, default));
    var fresh = target with { PublisherId = "unsigned." + new string('c', 64) };
    using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
    await Assert.ThrowsAsync<OperationCanceledException>(() => consent.CopyUpdateDecisionsAsync(source, fresh, [read], cancellation.Token));
    await Assert.ThrowsAsync<OperationCanceledException>(() => scopes.KeepAsync(source, fresh, cancellation.Token));
    Assert.Equal<ConsentDecision?>(null, await consent.GetDecisionAsync(fresh, read));
    Assert.Equal(fresh, await scopes.ResolveAsync(fresh, default));
    // Independent store instances must respect a destination denial racing the update.
    await Task.WhenAll(consent.CopyUpdateDecisionsAsync(source, fresh, [read], default),
        new ConsentStore(consent.RootDirectory).SetDecisionAsync(fresh, read, ConsentDecision.Deny));
    Assert.Equal<ConsentDecision?>(ConsentDecision.Deny, await consent.GetDecisionAsync(fresh, read));
}

static async Task SettingsTransferSafety()
{
    using var temp = new TemporaryDirectory();
    var store = new PrivateStateStore(temp.Path);
    var source = new BrokerWidgetIdentity("dev.test.widget", "unsigned." + new string('a', 64), "one");
    var dest = source with { PublisherId = "unsigned." + new string('b', 64) };
    var value = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"enabled\":true}"));
    await store.WriteAsync(source, new(value, 0), default);
    await store.ClearAsync(dest, new(0), default);
    await store.CopyIfAbsentAsync(source, dest, default);
    var cleared = await store.ReadAsync(dest, default);
    Assert.True(!cleared.Exists && cleared.Revision == 1, "Transfer resurrected cleared state.");
    var existing = source with { PublisherId = "unsigned." + new string('c', 64) };
    var otherValue = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"enabled\":false}"));
    await store.WriteAsync(existing, new(otherValue, 0), default);
    await store.CopyIfAbsentAsync(source, existing, default);
    Assert.Equal(otherValue, (await store.ReadAsync(existing, default)).CanonicalJsonBase64);
    var otherWidget = dest with { PackageId = "dev.test.other" };
    await Assert.ThrowsAsync<BrokerException>(() => store.CopyIfAbsentAsync(source, otherWidget, default));
    var fresh = source with { PublisherId = "unsigned." + new string('d', 64) };
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    await Assert.ThrowsAsync<OperationCanceledException>(() => store.CopyIfAbsentAsync(source, fresh, cancelled.Token));
    Assert.True(!(await store.ReadAsync(fresh, default)).Exists, "Cancelled transfer wrote state.");
    // Clearing the source is propagated without resurrecting its older preferences.
    await store.ClearAsync(source, new(1), default);
    await store.CopyIfAbsentAsync(source, fresh, default);
    Assert.True(!(await store.ReadAsync(fresh, default)).Exists, "Source clear marker was ignored.");
    var corrupt = source with { PublisherId = "unsigned." + new string('e', 64) };
    var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(corrupt.PublisherId + "\0" + corrupt.PackageId))).ToLowerInvariant();
    var corruptPath = Path.Combine(temp.Path, key + ".json");
    await File.WriteAllTextAsync(corruptPath, "bad data");
    await Assert.ThrowsAsync<BrokerException>(() => store.CopyIfAbsentAsync(source, corrupt, default));
    Assert.Equal("bad data", await File.ReadAllTextAsync(corruptPath));
}

static async Task InstallAndDiscover()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    foreach (var package in new[]
    {
        CreatePackage(temp.Path, "dev.test.zeta", "dev.test", "1.0.0"),
        CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "1.0.0"),
        CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "2.0.0"),
    })
        await catalog.InstallAsync(package);

    var snapshot = await catalog.DiscoverAsync();
    Assert.SequenceEqual(["dev.test.alpha", "dev.test.zeta"], snapshot.Widgets.Select(widget => widget.Id));
    Assert.SequenceEqual(["2.0.0", "1.0.0"], snapshot.Widgets[0].Versions.Select(item => item.Version.ToString()));
    Assert.Equal("1.0.0", snapshot.Widgets[0].ActiveVersion.Version.ToString());
    Assert.True(snapshot.Widgets[0].Versions.Any(version => version.Version == new Version(2, 0, 0)),
        "The installed update disappeared while the reviewed version remained pinned.");
    Assert.True(snapshot.Widgets.All(widget => !widget.Enabled),
        "Newly installed widget IDs must remain disabled until the user explicitly enables them.");
}

static async Task StatePersists()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "1.0.0"));
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.beta", "dev.test", "1.0.0"));

    await catalog.SetEnabledAsync("dev.test.alpha", true);
    await catalog.SetOrderAsync(["dev.test.beta"]);
    var reloaded = await new WidgetCatalog(root).DiscoverAsync();
    Assert.SequenceEqual(["dev.test.beta", "dev.test.alpha"], reloaded.Widgets.Select(widget => widget.Id));
    Assert.True(!reloaded.Widgets[0].Enabled, "Disabled state was not persisted.");
    Assert.True(reloaded.Widgets[1].Enabled, "Explicitly enabled state was not persisted.");
    Assert.True(!Directory.EnumerateFiles(root, ".catalog-state.*.tmp").Any(), "Atomic state temporary file leaked.");
}

static async Task VersionPinningAndMigration()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "1.0.0"));
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "2.0.0"));

    await File.WriteAllTextAsync(Path.Combine(root, "catalog-state.json"), """
        {
          "version": 1,
          "widgets": [
            { "id": "dev.test.alpha", "enabled": false, "order": 0 }
          ]
        }
        """);
    Assert.Equal("2.0.0", (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString());

    await catalog.SetActiveVersionAsync("dev.test.alpha", new Version(1, 0, 0));
    var pinned = (await new WidgetCatalog(root).DiscoverAsync()).Widgets.Single();
    Assert.Equal("1.0.0", pinned.ActiveVersion.Version.ToString());
    await catalog.SetOrderAsync(["dev.test.alpha"]);
    Assert.Equal("1.0.0", (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString());
    var migratedState = await File.ReadAllTextAsync(Path.Combine(root, "catalog-state.json"));
    Assert.True(migratedState.Contains("\"version\": 2", StringComparison.Ordinal),
        "The first mutation did not migrate legacy state to schema version 2.");
    Assert.True(migratedState.Contains("\"activeVersion\": \"1.0.0\"", StringComparison.Ordinal),
        "The selected version was not persisted.");

    await catalog.SetEnabledAsync("dev.test.alpha", true);
    var enabled = await Assert.ThrowsAsync<WidgetPackageException>(
        () => catalog.SetActiveVersionAsync("dev.test.alpha", new Version(2, 0, 0)));
    Assert.Equal("widget_enabled", enabled.Code);
    Assert.Equal("1.0.0", (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString());

    await catalog.SetEnabledAsync("dev.test.alpha", false);
    await catalog.SetActiveVersionAsync("dev.test.alpha", new Version(2, 0, 0));
    Assert.Equal("2.0.0", (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString());
}

static async Task UpdatePreparationPinsReviewedVersion()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.update", "dev.test", "1.0.0"));
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.update", "dev.test", "2.0.0"));
    Assert.Equal("1.0.0", (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString());

    await catalog.SetEnabledAsync("dev.test.update", true);
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(
        () => catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.update", "dev.test", "3.0.0")));
    Assert.Equal("widget_enabled", exception.Code);
    Assert.Equal("1.0.0", (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString());
}

static async Task ConcurrentFirstInstallsAreSafe()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var firstCatalog = new WidgetCatalog(root);
    var secondCatalog = new WidgetCatalog(root);
    var firstTask = firstCatalog.InstallAsync(
        CreatePackage(temp.Path, "dev.test.concurrent-install", "dev.test", "1.0.0"));
    var secondTask = secondCatalog.InstallAsync(
        CreatePackage(temp.Path, "dev.test.concurrent-install", "dev.test", "2.0.0"));
    var firstCompleted = await Task.WhenAny(firstTask, secondTask);
    var reviewedVersion = (await firstCompleted).Version;
    await Task.WhenAll(firstTask, secondTask);

    await new WidgetCatalog(root).SetEnabledAsync("dev.test.concurrent-install", true);
    var widget = (await new WidgetCatalog(root).DiscoverAsync()).Widgets.Single();
    Assert.True(widget.Enabled, "Concurrent install fixture did not enable after publication.");
    Assert.Equal(reviewedVersion, widget.ActiveVersion.Version);
    Assert.Equal(2, widget.Versions.Count);
}

static async Task ConcurrentRollbacksAreLinearizable()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root, new WidgetCatalogOptions { RetainedVersionsPerWidget = 8 });
    foreach (var version in new[] { "1.0.0", "2.0.0", "3.0.0" })
        await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.concurrent-rollback", "dev.test", version));
    await catalog.SetActiveVersionAsync("dev.test.concurrent-rollback", new Version(3, 0, 0));

    var changes = await Task.WhenAll(
        new WidgetCatalog(root, new WidgetCatalogOptions { RetainedVersionsPerWidget = 8 }).RollbackAsync("dev.test.concurrent-rollback"),
        new WidgetCatalog(root, new WidgetCatalogOptions { RetainedVersionsPerWidget = 8 }).RollbackAsync("dev.test.concurrent-rollback"));
    Assert.SequenceEqual(["2.0.0", "3.0.0"],
        changes.Select(change => change.PreviousVersion.ToString()).Order(StringComparer.Ordinal));
    Assert.SequenceEqual(["1.0.0", "2.0.0"],
        changes.Select(change => change.SelectedVersion.ToString()).Order(StringComparer.Ordinal));
    Assert.Equal("1.0.0", (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion.Version.ToString());
}

static async Task MissingPinnedVersionFailsClosed()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "1.0.0"));
    await File.WriteAllTextAsync(Path.Combine(root, "catalog-state.json"), """
        {
          "version": 2,
          "widgets": [
            { "id": "dev.test.alpha", "enabled": false, "order": 0, "activeVersion": "9.0.0" }
          ]
        }
        """);

    var exception = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.DiscoverAsync());
    Assert.Equal("active_version_missing", exception.Code);

    var wrongRepair = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.InstallAsync(
        CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "8.0.0")));
    Assert.Equal("active_version_missing", wrongRepair.Code);
    Assert.True(!Directory.Exists(Path.Combine(root, "packages", "dev.test.alpha", "8.0.0")),
        "A non-pinned repair version was published.");
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "9.0.0"));
    var repaired = (await catalog.DiscoverAsync()).Widgets.Single();
    Assert.Equal("9.0.0", repaired.ActiveVersion.Version.ToString());
    Assert.True(!repaired.Enabled, "Repairing a missing exact pin must force the widget disabled.");

    var totalRoot = Path.Combine(temp.Path, "total-catalog");
    var totalCatalog = new WidgetCatalog(totalRoot);
    var totalInstalled = await totalCatalog.InstallAsync(
        CreatePackage(temp.Path, "dev.test.total", "dev.test", "1.0.0"));
    await totalCatalog.SetActiveVersionAsync("dev.test.total", new Version(1, 0, 0));
    Directory.Delete(totalInstalled.InstallPath, recursive: true);
    Assert.Equal("active_version_missing",
        (await Assert.ThrowsAsync<WidgetPackageException>(() => totalCatalog.DiscoverAsync())).Code);
    await totalCatalog.InstallAsync(CreatePackage(temp.Path, "dev.test.total", "dev.test", "1.0.0"));
    var totalRepaired = (await totalCatalog.DiscoverAsync()).Widgets.Single();
    Assert.Equal("1.0.0", totalRepaired.ActiveVersion.Version.ToString());
    Assert.True(!totalRepaired.Enabled, "Total-loss pin repair did not remain disabled.");
}

static async Task ReplayUninstallLifecycle()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    const string id = "dev.test.replay";
    var previous = await catalog.InstallAsync(CreatePackage(temp.Path, id, "dev.test", "1.0.0"));
    var archive = CreatePackage(temp.Path, id, "dev.test", "2.0.0");
    var installed = await catalog.InstallAsync(archive);
    await catalog.SetActiveVersionAsync(id, new Version(2, 0, 0));
    var store = new PlatformSettingsStore(new PlatformSettingsPaths(temp.Path));
    var enabled = new CaptureReplayPreferences { Revision = 7, Settings = new() { Enabled = true, AutoStart = true },
        OwnerPackageId = id, OwnerPublisherId = InstalledWidgetAuthority.PublisherId(installed),
        OwnerInstanceId = InstalledWidgetAuthority.InstanceId(id, "2.0.0"), Approvals = new([new(new string('a', 64), "Fixture app")]) };
    await store.UpdateAsync(current => current with { ReplayCapture = enabled });
    await catalog.RemoveInactiveVersionAsync(id, new Version(1, 0, 0));
    Assert.Equal(enabled, (await store.LoadAsync()).ReplayCapture);
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.other", "dev.test", "1.0.0"));
    await catalog.UninstallAsync("dev.test.other");
    Assert.Equal(enabled, (await store.LoadAsync()).ReplayCapture);
    // Model a host that was offline through update and inactive-version cleanup.
    // Its last approved authority can refer to bytes no longer in the inventory.
    await store.UpdateAsync(current => current with { ReplayCapture = enabled with
    { OwnerPublisherId = InstalledWidgetAuthority.PublisherId(previous), OwnerInstanceId = InstalledWidgetAuthority.InstanceId(id, "1.0.0") } });
    await catalog.UninstallAsync(id);
    var removed = (await store.LoadAsync()).ReplayCapture;
    Assert.True(!removed.Settings.Enabled && !removed.Settings.AutoStart && removed.OwnerPackageId is null && removed.Approvals.Applications.Count == 0,
        "Full package uninstall retained automatic recording authority.");
    Assert.Equal(enabled.Revision + 1, removed.Revision);
    await catalog.InstallAsync(archive);
    Assert.Equal(removed, (await store.LoadAsync()).ReplayCapture);
}

static async Task UninstallRemovesAllVersions()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root, new WidgetCatalogOptions { RetainedVersionsPerWidget = 8 });
    foreach (var version in new[] { "1.0.0", "2.0.0" })
        await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.remove", "dev.test", version));
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.keep", "dev.test", "1.0.0"));
    await catalog.SetOrderAsync(["dev.test.remove", "dev.test.keep"]);
    await catalog.SetEnabledAsync("dev.test.remove", true);

    var enabled = await Assert.ThrowsAsync<WidgetPackageException>(
        () => catalog.UninstallAsync("dev.test.remove"));
    Assert.Equal("widget_enabled", enabled.Code);
    Assert.True(Directory.Exists(Path.Combine(root, "packages", "dev.test.remove")),
        "Rejected uninstall mutated the package tree.");

    await catalog.SetEnabledAsync("dev.test.remove", false);
    var inspected = await catalog.InspectUninstallAsync("dev.test.remove");
    Assert.Equal("dev.test.remove", inspected.Id);
    Assert.Equal(2, inspected.VersionCount);
    Assert.True(!inspected.Enabled, "Disabled uninstall inspection was enabled.");
    Assert.Equal(64, inspected.ConfirmationToken.Length);
    var forgedPublisher = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        catalog.UninstallConfirmedAsync(
            inspected.Id, "dev.publisher.forged", inspected.ActiveVersion,
            inspected.ConfirmationToken));
    Assert.Equal("confirmation_stale", forgedPublisher.Code);
    Assert.True(Directory.Exists(Path.Combine(root, "packages", "dev.test.remove")),
        "Forged publisher uninstall mutated the package tree.");
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.remove", "dev.test", "3.0.0"));
    var stale = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        catalog.UninstallConfirmedAsync(
            inspected.Id, inspected.PublisherId, inspected.ActiveVersion,
            inspected.ConfirmationToken));
    Assert.Equal("confirmation_stale", stale.Code);
    Assert.Equal(3, (await catalog.DiscoverAsync()).Widgets
        .Single(widget => widget.Id == "dev.test.remove").Versions.Count);
    var current = await catalog.InspectUninstallAsync("dev.test.remove");
    var profileLifecycle = new WidgetRail.PlatformSettings.BrowserProfileLifecycleStore(Path.GetDirectoryName(root)!);
    var browserProfile = await profileLifecycle.RegisterAsync(current.Id, "persistent-uninstall-test", "persistent-uninstall-test.json");
    var privateStore = new PrivateStateStore(Path.Combine(Path.GetDirectoryName(root)!, "widget-state"));
    var dataIdentity = new BrokerWidgetIdentity(current.Id, current.PublisherId, "uninstall-test");
    await privateStore.WriteAsync(dataIdentity, new(Convert.ToBase64String("{\"version\":1}"u8), null), default);
    var removed = await catalog.UninstallConfirmedAsync(
        current.Id, current.PublisherId, current.ActiveVersion, current.ConfirmationToken);
    Assert.True(!(await privateStore.ReadAsync(dataIdentity, default)).Exists, "Uninstall retained owned private data.");
    var browserRemoval = await profileLifecycle.ReadAsync(current.Id);
    Assert.True(browserRemoval.Removed && browserRemoval.Pending.Contains(browserProfile!), "Uninstall lost browser cleanup evidence.");
    Assert.Equal("dev.test.remove", removed.Id);
    Assert.True(!removed.CleanupPending, "Unlocked package cleanup unexpectedly remained pending.");
    Assert.SequenceEqual(["3.0.0", "2.0.0", "1.0.0"],
        removed.RemovedVersions.Select(version => version.ToString()));
    Assert.True(!Directory.Exists(Path.Combine(root, "packages", "dev.test.remove")),
        "Uninstall retained immutable package versions.");
    Assert.True(!Directory.EnumerateDirectories(Path.Combine(root, "staging"), ".uninstall-*").Any(),
        "Uninstall retained a retired package tree.");
    var remaining = (await new WidgetCatalog(root, new WidgetCatalogOptions { RetainedVersionsPerWidget = 8 }).DiscoverAsync()).Widgets.Single();
    Assert.Equal("dev.test.keep", remaining.Id);
    Assert.Equal(0, remaining.Order);
    var state = await File.ReadAllTextAsync(Path.Combine(root, "catalog-state.json"));
    Assert.True(!state.Contains("dev.test.remove", StringComparison.Ordinal),
        "Uninstall retained catalog state for the removed widget.");
    await Assert.ThrowsAsync<KeyNotFoundException>(() => catalog.UninstallAsync("dev.test.remove"));
}

static async Task PendingUninstallRecoveryIsCommitBound()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var participant = new TestUninstallAuthorityParticipant(root)
        { FailBeforeCommit = true };
    var catalog = new WidgetCatalog(
        root, null, TimeProvider.System, participant);
    await catalog.InstallAsync(CreatePackage(
        temp.Path, "dev.test.pending", "dev.test", "1.0.0"));
    var inspection = await catalog.InspectUninstallAsync("dev.test.pending");
    var failed = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        catalog.UninstallConfirmedAsync(
            inspection.Id, inspection.PublisherId,
            inspection.ActiveVersion, inspection.ConfirmationToken));
    Assert.Equal("registration_cleanup_failed", failed.Code);
    Assert.Equal("dev.test.pending",
        (await catalog.DiscoverAsync()).Widgets.Single().Id);
    Assert.True(Directory.Exists(Path.Combine(
        root, "packages", "dev.test.pending")),
        "Precommit registration failure did not roll the package directory back.");

    participant.FailBeforeCommit = false;
    inspection = await catalog.InspectUninstallAsync("dev.test.pending");
    var removed = await catalog.UninstallConfirmedAsync(
        inspection.Id, inspection.PublisherId,
        inspection.ActiveVersion, inspection.ConfirmationToken);
    Assert.True(!removed.CleanupPending,
        "Committed pending-uninstall fixture unexpectedly retained cleanup.");
    Assert.Equal(2, participant.Calls);
    Assert.True(!Directory.EnumerateFileSystemEntries(
            Path.Combine(root, "staging")).Any(),
        "Committed uninstall retained marker or staged package evidence.");

    var recoveryRoot = Path.Combine(temp.Path, "recovery-catalog");
    var legacy = new WidgetCatalog(recoveryRoot);
    var archiveV1 = CreatePackage(
        temp.Path, "dev.test.recovery", "dev.test", "1.0.0");
    await legacy.InstallAsync(archiveV1);
    var recoveredWidget = (await legacy.DiscoverAsync()).Widgets.Single();
    await File.WriteAllTextAsync(
        Path.Combine(recoveryRoot, "catalog-state.json"),
        "{\"version\":2,\"widgets\":[]}");
    var staging = Path.Combine(recoveryRoot, "staging");
    Directory.CreateDirectory(staging);
    var retired = Path.Combine(staging, ".uninstall-recovery");
    var marker = PendingWidgetUninstallStore.MarkerPath(retired);
    await PendingWidgetUninstallStore.WriteAsync(
        marker,
        new PendingWidgetUninstall(
            1,
            recoveredWidget.Id,
            recoveredWidget.Versions.Select(InstalledWidgetAuthority.PublisherId)
                .ToArray()),
        CancellationToken.None);
    Directory.Move(
        Path.Combine(recoveryRoot, "packages", recoveredWidget.Id), retired);

    var archiveV2 = CreatePackage(
        temp.Path, recoveredWidget.Id, "dev.test", "2.0.0");
    var blocked = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        new WidgetCatalog(recoveryRoot).InstallAsync(archiveV2));
    Assert.Equal("pending_uninstall_cleanup", blocked.Code);
    Assert.True(File.Exists(marker) && Directory.Exists(retired),
        "A caller without a cleanup participant erased pending evidence.");

    var recoveryParticipant = new TestUninstallAuthorityParticipant(recoveryRoot);
    var recoveryCatalog = new WidgetCatalog(
        recoveryRoot, null, TimeProvider.System, recoveryParticipant);
    var fresh = await recoveryCatalog.InstallAsync(archiveV2);
    Assert.Equal("2.0.0", fresh.Version.ToString());
    Assert.Equal(1, recoveryParticipant.Calls);
    Assert.True(!File.Exists(marker) && !Directory.Exists(retired),
        "Pending recovery did not retire marker and staged content.");

    var preStageRoot = Path.Combine(temp.Path, "prestage-catalog");
    var preStageCatalog = new WidgetCatalog(preStageRoot);
    await preStageCatalog.InstallAsync(CreatePackage(
        temp.Path, "dev.test.prestage", "dev.test", "1.0.0"));
    var preStageWidget = (await preStageCatalog.DiscoverAsync()).Widgets.Single();
    var preStageDirectory = Path.Combine(
        preStageRoot, "staging", ".uninstall-prestage");
    Directory.CreateDirectory(Path.GetDirectoryName(preStageDirectory)!);
    var preStageMarker = PendingWidgetUninstallStore.MarkerPath(preStageDirectory);
    await PendingWidgetUninstallStore.WriteAsync(
        preStageMarker,
        new PendingWidgetUninstall(
            1,
            preStageWidget.Id,
            preStageWidget.Versions.Select(InstalledWidgetAuthority.PublisherId)
                .ToArray()),
        CancellationToken.None);
    var preStageRecovery = new WidgetCatalog(
        preStageRoot, null, TimeProvider.System,
        new TestUninstallAuthorityParticipant(preStageRoot));
    await preStageRecovery.InstallAsync(CreatePackage(
        temp.Path, "dev.test.unrelated", "dev.test", "1.0.0"));
    Assert.True(!File.Exists(preStageMarker),
        "Pre-stage recovery retained an abandoned pending marker.");
    Assert.True(Directory.Exists(Path.Combine(
        preStageRoot, "packages", preStageWidget.Id)),
        "Pre-stage recovery removed the still-installed source package.");

    var pendingRoot = Path.Combine(temp.Path, "postcommit-catalog");
    var pendingParticipant = new TestUninstallAuthorityParticipant(pendingRoot)
        { CleanupPending = true };
    var pendingCatalog = new WidgetCatalog(
        pendingRoot, null, TimeProvider.System, pendingParticipant);
    await pendingCatalog.InstallAsync(CreatePackage(
        temp.Path, "dev.test.postcommit", "dev.test", "1.0.0"));
    var pendingInspection = await pendingCatalog.InspectUninstallAsync(
        "dev.test.postcommit");
    var pendingResult = await pendingCatalog.UninstallConfirmedAsync(
        pendingInspection.Id, pendingInspection.PublisherId,
        pendingInspection.ActiveVersion, pendingInspection.ConfirmationToken);
    Assert.True(pendingResult.CleanupPending,
        "Postcommit provider cleanup did not retain CleanupPending.");
    Assert.Equal(1, Directory.EnumerateFiles(
        Path.Combine(pendingRoot, "staging"),
        ".uninstall-*.pending.json", SearchOption.TopDirectoryOnly).Count());
    pendingParticipant.CleanupPending = false;
    await pendingCatalog.InstallAsync(CreatePackage(
        temp.Path, "dev.test.after-pending", "dev.test", "1.0.0"));
    Assert.Equal(0, Directory.EnumerateFiles(
        Path.Combine(pendingRoot, "staging"),
        ".uninstall-*.pending.json", SearchOption.TopDirectoryOnly).Count());
}

static async Task ConcurrentStatePersists()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var first = new WidgetCatalog(root);
    await first.InstallAsync(CreatePackage(temp.Path, "dev.test.alpha", "dev.test", "1.0.0"));
    await first.InstallAsync(CreatePackage(temp.Path, "dev.test.beta", "dev.test", "1.0.0"));

    var second = new WidgetCatalog(root);
    await Task.WhenAll(
        first.SetEnabledAsync("dev.test.alpha", true),
        second.SetEnabledAsync("dev.test.beta", true));

    var reloaded = await new WidgetCatalog(root).DiscoverAsync();
    Assert.True(reloaded.Widgets.Single(widget => widget.Id == "dev.test.alpha").Enabled,
        "The first concurrent state mutation was lost.");
    Assert.True(reloaded.Widgets.Single(widget => widget.Id == "dev.test.beta").Enabled,
        "The second concurrent state mutation was lost.");
}

static async Task ConcurrentDiscoveryAndMutation()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var writer = new WidgetCatalog(root);
    var reader = new WidgetCatalog(root);
    await writer.InstallAsync(CreatePackage(temp.Path, "dev.test.read-race", "dev.test", "1.0.0"));

    var mutations = Task.Run(async () =>
    {
        for (var index = 0; index < 40; index++)
            await writer.SetEnabledAsync("dev.test.read-race", index % 2 == 0);
    });
    var discoveries = Task.Run(async () =>
    {
        for (var index = 0; index < 160; index++)
            Assert.Equal(1, (await reader.DiscoverAsync()).Widgets.Count);
    });
    await Task.WhenAll(mutations, discoveries);
}

static async Task ReinstallDoesNotOverwrite()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    var package = CreatePackage(temp.Path, "dev.test.clock", "dev.test", "1.0.0");
    var first = await catalog.InstallAsync(package);
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.InstallAsync(package));
    Assert.Equal("version_already_installed", exception.Code);
    Assert.True(File.Exists(Path.Combine(first.InstallPath, "manifest.json")), "Original install was damaged.");
    var staging = Path.Combine(catalog.Root, "staging");
    Assert.True(!Directory.EnumerateFileSystemEntries(staging).Any(), "Failed install left staged content.");
}

static async Task PublicInstallsEnforceUpdatePolicy()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.guarded", "dev.test", "1.0.0"));
    await catalog.SetEnabledAsync("dev.test.guarded", true);

    var pathException = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.guarded", "dev.test", "2.0.0")));
    Assert.Equal("widget_enabled", pathException.Code);
    var streamPackage = CreatePackage(temp.Path, "dev.test.guarded", "dev.test", "3.0.0");
    await using var stream = new FileStream(streamPackage, FileMode.Open, FileAccess.Read, FileShare.Read);
    var streamException = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.InstallAsync(stream));
    Assert.Equal("widget_enabled", streamException.Code);
    Assert.True(!Directory.Exists(Path.Combine(root, "packages", "dev.test.guarded", "2.0.0")) &&
                !Directory.Exists(Path.Combine(root, "packages", "dev.test.guarded", "3.0.0")),
        "A public install API bypassed disabled-only update review.");
    var staging = Path.Combine(root, "staging");
    Assert.True(!Directory.EnumerateFileSystemEntries(staging).Any(),
        "A package rejected by pre-publish policy leaked staged content.");
}

static async Task TraversalIsRejected()
{
    using var temp = new TemporaryDirectory();
    var package = CreatePackage(temp.Path, "dev.test.badpath", "dev.test", "1.0.0",
        extras: [new ExtraEntry("../escaped.txt", "no")]);
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.CreateInstaller().ValidateAsync(package));
    Assert.Equal("invalid_path", exception.Code);
    Assert.True(!File.Exists(Path.Combine(temp.Path, "escaped.txt")), "Traversal wrote outside the catalog.");
}

static async Task CaseCollisionIsRejected()
{
    using var temp = new TemporaryDirectory();
    var package = CreatePackage(temp.Path, "dev.test.collision", "dev.test", "1.0.0",
        extras:
        [
            new ExtraEntry("assets/Icon.png", "one"),
            new ExtraEntry("assets/icon.png", "two"),
        ]);
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(
        () => new WidgetCatalog(Path.Combine(temp.Path, "catalog")).CreateInstaller().ValidateAsync(package));
    Assert.Equal("path_collision", exception.Code);
}

static async Task DirectoryCaseCollisionIsRejected()
{
    using var temp = new TemporaryDirectory();
    var package = CreatePackage(temp.Path, "dev.test.dircollision", "dev.test", "1.0.0",
        extras: [new ExtraEntry("Payload/extra.txt", "case collision")]);
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(
        () => new WidgetCatalog(Path.Combine(temp.Path, "catalog")).CreateInstaller().ValidateAsync(package));
    Assert.Equal("path_collision", exception.Code);
}

static async Task SymlinkIsRejected()
{
    using var temp = new TemporaryDirectory();
    var package = CreatePackage(temp.Path, "dev.test.symlink", "dev.test", "1.0.0",
        configure: archive =>
        {
            var link = archive.CreateEntry("payload/link");
            link.ExternalAttributes = (0xA000 | 0x1FF) << 16;
            using var writer = new StreamWriter(link.Open(), Encoding.UTF8, leaveOpen: false);
            writer.Write("Widget.dll");
        });
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(
        () => new WidgetCatalog(Path.Combine(temp.Path, "catalog")).CreateInstaller().ValidateAsync(package));
    Assert.Equal("unsupported_entry_type", exception.Code);
}

static async Task DataHeavyPackageBudget()
{
    using var temp = new TemporaryDirectory();
    var chunk = new string('x', 24 * 1024 * 1024);
    var package = CreatePackage(temp.Path, "dev.test.large-data", "dev.test", "1.0.0",
        extras: [new ExtraEntry("data/a.bin", chunk), new ExtraEntry("data/b.bin", chunk), new ExtraEntry("data/c.bin", chunk)]);
    var options = new WidgetCatalogOptions();
    Assert.Equal(256L * 1024 * 1024, options.MaximumTotalBytes);
    Assert.Equal(32L * 1024 * 1024, options.MaximumEntryBytes);
    await new WidgetCatalog(Path.Combine(temp.Path, "catalog")).CreateInstaller().ValidateAsync(package);
    var bounded = new WidgetCatalog(Path.Combine(temp.Path, "bounded"), options with { MaximumTotalBytes = 64L * 1024 * 1024 });
    Assert.Equal("package_too_large", (await Assert.ThrowsAsync<WidgetPackageException>(() => bounded.CreateInstaller().ValidateAsync(package))).Code);
}

static async Task LimitsAreEnforced()
{
    using var temp = new TemporaryDirectory();
    var countPackage = CreatePackage(temp.Path, "dev.test.count", "dev.test", "1.0.0",
        extras: [new ExtraEntry("one.txt", "1"), new ExtraEntry("two.txt", "2")]);
    var countCatalog = new WidgetCatalog(Path.Combine(temp.Path, "count-catalog"), new WidgetCatalogOptions
    {
        MaximumArchiveEntries = 3,
        MaximumEntryBytes = 1024,
        MaximumTotalBytes = 4096,
    });
    Assert.Equal("too_many_entries",
        (await Assert.ThrowsAsync<WidgetPackageException>(() => countCatalog.CreateInstaller().ValidateAsync(countPackage))).Code);

    var sizePackage = CreatePackage(temp.Path, "dev.test.size", "dev.test", "1.0.0",
        extras: [new ExtraEntry("large.bin", new string('x', 2048))]);
    var sizeCatalog = new WidgetCatalog(Path.Combine(temp.Path, "size-catalog"), new WidgetCatalogOptions
    {
        MaximumEntryBytes = 1024,
        MaximumTotalBytes = 4096,
    });
    Assert.Equal("entry_too_large",
        (await Assert.ThrowsAsync<WidgetPackageException>(() => sizeCatalog.CreateInstaller().ValidateAsync(sizePackage))).Code);

    var directoryShape = CreatePackage(
        temp.Path,
        "dev.test.directory-shape",
        "dev.test",
        "1.0.0",
        extras: Enumerable.Range(0, 256)
            .Select(index => new ExtraEntry(
                $"assets-{index:000}/one/two/three/entry.txt", "x"))
            .ToArray());
    var directoryException = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        new WidgetCatalog(Path.Combine(temp.Path, "directory-catalog"))
            .CreateInstaller()
            .ValidateAsync(directoryShape));
    Assert.Equal("too_many_launch_directories", directoryException.Code);
}

static async Task AggregateCatalogLimits()
{
    using var temp = new TemporaryDirectory();

    _ = Assert.Throws<ArgumentOutOfRangeException>(() => new WidgetCatalog(
        Path.Combine(temp.Path, "invalid-options"),
        AggregateOptions(maximumArchiveEntries: 2, maximumInstalledEntries: 2)));

    var directRoot = Path.Combine(temp.Path, "direct-id-catalog");
    Directory.CreateDirectory(Path.Combine(directRoot, "packages", "dev.test.direct-a"));
    Directory.CreateDirectory(Path.Combine(directRoot, "packages", "dev.test.direct-b"));
    var directIdCatalog = new WidgetCatalog(
        directRoot, AggregateOptions(maximumIds: 1));
    Assert.Equal(
        "installed_widget_id_limit",
        (await Assert.ThrowsAsync<WidgetPackageException>(() =>
            directIdCatalog.DiscoverAsync())).Code);

    var idRoot = Path.Combine(temp.Path, "id-catalog");
    var idCatalog = new WidgetCatalog(idRoot, AggregateOptions(maximumIds: 1));
    await idCatalog.InstallAsync(CreatePackage(temp.Path, "dev.test.id-a", "dev.test", "1.0.0"));
    var idLimit = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        idCatalog.InstallAsync(CreatePackage(temp.Path, "dev.test.id-b", "dev.test", "1.0.0")));
    Assert.Equal("installed_widget_id_limit", idLimit.Code);
    Assert.True(!Directory.Exists(Path.Combine(idRoot, "packages", "dev.test.id-b")),
        "An ID-limit rejection published the incoming package.");

    var perWidgetRoot = Path.Combine(temp.Path, "per-widget-catalog");
    var perWidget = new WidgetCatalog(
        perWidgetRoot, AggregateOptions(maximumVersionsPerWidget: 1));
    await perWidget.InstallAsync(CreatePackage(
        temp.Path, "dev.test.versioned", "dev.test", "1.0.0"));
    var perWidgetLimit = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        perWidget.InstallAsync(CreatePackage(
            temp.Path, "dev.test.versioned", "dev.test", "2.0.0")));
    Assert.Equal("installed_widget_version_limit", perWidgetLimit.Code);
    Assert.True(!Directory.Exists(Path.Combine(
            perWidgetRoot, "packages", "dev.test.versioned", "2.0.0")),
        "A per-widget version-limit rejection published the incoming package.");

    var versionRoot = Path.Combine(temp.Path, "version-catalog");
    var versionCatalog = new WidgetCatalog(
        versionRoot, AggregateOptions(maximumVersions: 1));
    await versionCatalog.InstallAsync(CreatePackage(
        temp.Path, "dev.test.total-a", "dev.test", "1.0.0"));
    var versionLimit = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        versionCatalog.InstallAsync(CreatePackage(
            temp.Path, "dev.test.total-b", "dev.test", "1.0.0")));
    Assert.Equal("installed_version_limit", versionLimit.Code);

    var entryRoot = Path.Combine(temp.Path, "entry-catalog");
    var entryCatalog = new WidgetCatalog(entryRoot, AggregateOptions(
        maximumArchiveEntries: 2,
        maximumInstalledEntries: 4));
    await entryCatalog.InstallAsync(CreatePackage(
        temp.Path, "dev.test.entry-a", "dev.test", "1.0.0"));
    var entryLimit = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        entryCatalog.InstallAsync(CreatePackage(
            temp.Path, "dev.test.entry-b", "dev.test", "1.0.0")));
    Assert.Equal("installed_entry_limit", entryLimit.Code);
    Directory.CreateDirectory(Path.Combine(
        entryRoot, "packages", "dev.test.entry-a", "1.0.0", "unexpected-directory"));
    Assert.Equal(
        "integrity_limit",
        (await Assert.ThrowsAsync<WidgetPackageException>(() =>
            entryCatalog.DiscoverAsync())).Code);

    var byteA = CreatePackage(temp.Path, "dev.test.byte-a", "dev.test", "1.0.0");
    var byteB = CreatePackage(temp.Path, "dev.test.byte-b", "dev.test", "1.0.0");
    var inspection = await new WidgetCatalog(Path.Combine(temp.Path, "inspection"))
        .CreateInstaller().ValidateAsync(byteA);
    var byteRoot = Path.Combine(temp.Path, "byte-catalog");
    var byteCatalog = new WidgetCatalog(byteRoot, AggregateOptions(
        maximumEntryBytes: inspection.TotalUncompressedBytes,
        maximumTotalBytes: inspection.TotalUncompressedBytes,
        maximumInstalledBytes: inspection.TotalUncompressedBytes +
                               InstalledPackageIntegrity.MaximumMetadataBytes));
    await byteCatalog.InstallAsync(byteA);
    var byteLimit = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        byteCatalog.InstallAsync(byteB));
    Assert.Equal("installed_byte_limit", byteLimit.Code);

    var unexpected = Path.Combine(versionRoot, "packages", "unexpected.txt");
    await File.WriteAllTextAsync(unexpected, "not a package directory");
    Assert.Equal(
        "invalid_catalog_entry",
        (await Assert.ThrowsAsync<WidgetPackageException>(() => versionCatalog.DiscoverAsync())).Code);

    var timedCatalog = new WidgetCatalog(
        perWidgetRoot,
        AggregateOptions(maximumDiscoveryDuration: TimeSpan.FromSeconds(1)),
        new AdvancingTimeProvider(TimeSpan.FromSeconds(2)));
    Assert.Equal(
        "installed_discovery_time_limit",
        (await Assert.ThrowsAsync<WidgetPackageException>(() => timedCatalog.DiscoverAsync())).Code);
}

static async Task OverLimitCatalogRecovery()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var permissive = new WidgetCatalog(root, AggregateOptions(maximumVersionsPerWidget: 3));
    foreach (var version in new[] { "1.0.0", "2.0.0", "3.0.0" })
        await permissive.InstallAsync(CreatePackage(
            temp.Path, "dev.test.repair", "dev.test", version));
    await permissive.SetEnabledAsync("dev.test.repair", true);

    var untrustedManifest = Path.Combine(
        root, "packages", "dev.test.repair", "3.0.0", "manifest.json");
    await File.WriteAllTextAsync(untrustedManifest, "not trusted by repair inspection");
    var constrained = new WidgetCatalog(
        root, AggregateOptions(maximumVersionsPerWidget: 2));
    var health = await constrained.InspectHealthAsync();
    Assert.Equal("installed_widget_version_limit", health.FailureCode);
    Assert.Equal(3, health.Candidates.Count);
    Assert.True(health.Candidates.Single(item => item.Version == new Version(1, 0, 0)) is
            { Selected: true, WidgetEnabled: true, CanRemove: false },
        "Repair inspection did not protect the selected version.");
    Assert.True(health.Candidates.Single(item => item.Version == new Version(3, 0, 0)).CanRemove,
        "Repair inspection did not expose an inactive excess version.");

    var selected = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        constrained.RemoveInactiveVersionAsync("dev.test.repair", new Version(1, 0, 0)));
    Assert.Equal("selected_version", selected.Code);
    using var cancelled = new CancellationTokenSource();
    cancelled.Cancel();
    await Assert.ThrowsAsync<OperationCanceledException>(() =>
        constrained.RemoveInactiveVersionAsync(
            "dev.test.repair", new Version(3, 0, 0), cancelled.Token));
    Assert.True(Directory.Exists(Path.GetDirectoryName(untrustedManifest)!),
        "Cancellation retired a version before the commit point.");

    var oversizedEntries = Enumerable.Range(0, 65)
        .Select(index => Path.Combine(
            Path.GetDirectoryName(untrustedManifest)!, $"oversized-{index:D2}"))
        .ToArray();
    foreach (var entry in oversizedEntries) Directory.CreateDirectory(entry);
    var oversized = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        constrained.RemoveInactiveVersionAsync(
            "dev.test.repair", new Version(3, 0, 0)));
    Assert.Equal("integrity_limit", oversized.Code);
    Assert.True(Directory.Exists(Path.GetDirectoryName(untrustedManifest)!),
        "An over-budget version tree was retired before validation completed.");
    foreach (var entry in oversizedEntries) Directory.Delete(entry);

    var removed = await constrained.RemoveInactiveVersionAsync(
        "dev.test.repair", new Version(3, 0, 0));
    Assert.Equal(new Version(3, 0, 0), removed.Version);
    Assert.True(!Directory.Exists(Path.Combine(
            root, "packages", "dev.test.repair", "3.0.0")),
        "Exact-version repair retained the retired directory.");
    var recovered = await constrained.DiscoverAsync();
    Assert.Equal(2, recovered.Widgets.Single().Versions.Count);

    var enabledHealth = await constrained.InspectHealthAsync();
    Assert.True(enabledHealth.Candidates.Single(item => item.Version == new Version(2, 0, 0)) is
            { WidgetEnabled: true, Selected: false, CanRemove: true },
        "Inactive enabled-widget history was not actionable.");
    await constrained.RemoveInactiveVersionAsync(
        "dev.test.repair", new Version(2, 0, 0));
    var activeOnly = await constrained.DiscoverAsync();
    var activeWidget = activeOnly.Widgets.Single();
    Assert.True(activeWidget.Enabled &&
                activeWidget.ActiveVersion.Version == new Version(1, 0, 0) &&
                activeWidget.Versions.Count == 1,
        "Enabled-history repair changed or removed the selected generation.");
}

static async Task MaximumCatalogRecoveryIsBounded()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    for (var index = 0; index < 256; index++)
    {
        var idRoot = Path.Combine(root, "packages", $"dev.test.repair{index:D3}");
        Directory.CreateDirectory(Path.Combine(idRoot, "1.0.0"));
        Directory.CreateDirectory(Path.Combine(idRoot, "2.0.0"));
    }
    var catalog = new WidgetCatalog(root);
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
    var stopwatch = Stopwatch.StartNew();
    var health = await catalog.InspectHealthAsync();
    stopwatch.Stop();
    var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
    Console.WriteLine(
        $"METRIC catalog_repair versions={health.Candidates.Count} " +
        $"milliseconds={stopwatch.Elapsed.TotalMilliseconds:F3} allocated_bytes={allocated}");
    Assert.True(health.IsWithinDirectoryLimits && health.Candidates.Count == 512,
        "Maximum supported version inventory did not produce a complete health projection.");
    Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
        "Maximum supported health projection exceeded five seconds.");
    Assert.True(allocated < 32L * 1024 * 1024,
        "Maximum supported health projection allocated 32 MiB or more.");
}

static WidgetCatalogOptions AggregateOptions(
    int maximumIds = 8,
    int maximumVersionsPerWidget = 8,
    int maximumVersions = 16,
    int maximumArchiveEntries = 8,
    int maximumInstalledEntries = 64,
    long maximumEntryBytes = 4 * 1024,
    long maximumTotalBytes = 8 * 1024,
    long maximumInstalledBytes = 64 * 1024,
    TimeSpan? maximumDiscoveryDuration = null) => new()
{
    MaximumArchiveEntries = maximumArchiveEntries,
    MaximumEntryBytes = maximumEntryBytes,
    MaximumTotalBytes = maximumTotalBytes,
    MaximumInstalledWidgetIds = maximumIds,
    MaximumVersionsPerWidget = maximumVersionsPerWidget,
    RetainedVersionsPerWidget = maximumVersionsPerWidget,
    MaximumInstalledVersions = maximumVersions,
    MaximumInstalledEntries = maximumInstalledEntries,
    MaximumInstalledBytes = maximumInstalledBytes,
    MaximumDiscoveryDuration = maximumDiscoveryDuration ?? TimeSpan.FromSeconds(30),
};

static async Task IdentityIsEnforced()
{
    using var temp = new TemporaryDirectory();
    var package = CreatePackage(temp.Path, "org.other.clock", "dev.test", "1.0.0");
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(
        () => new WidgetCatalog(Path.Combine(temp.Path, "catalog")).CreateInstaller().ValidateAsync(package));
    Assert.Equal("identity_mismatch", exception.Code);
}

static async Task MissingEntrypointIsRejected()
{
    using var temp = new TemporaryDirectory();
    var package = CreatePackage(temp.Path, "dev.test.empty", "dev.test", "1.0.0", includeEntrypoint: false);
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(
        () => new WidgetCatalog(Path.Combine(temp.Path, "catalog")).CreateInstaller().ValidateAsync(package));
    Assert.Equal("missing_entrypoint", exception.Code);
}

static async Task TamperedInstallIsRejected()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    var installed = await catalog.InstallAsync(
        CreatePackage(temp.Path, "dev.test.tamper", "dev.test", "1.0.0"));
    var wrongDirectory = Path.Combine(Path.GetDirectoryName(installed.InstallPath)!, "9.0.0");
    Directory.Move(installed.InstallPath, wrongDirectory);
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.DiscoverAsync());
    Assert.Equal("identity_mismatch", exception.Code);
}

static async Task TamperedContentFailsClosed()
{
    using var temp = new TemporaryDirectory();
    var catalog = new WidgetCatalog(Path.Combine(temp.Path, "catalog"));
    var installed = await catalog.InstallAsync(
        CreatePackage(temp.Path, "dev.test.content-tamper", "dev.test", "1.0.0"));
    await File.AppendAllTextAsync(
        Path.Combine(installed.InstallPath, "payload", "Widget.dll"), "tampered");
    var content = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.DiscoverAsync());
    Assert.Equal("package_tampered", content.Code);

    using var metadataTemp = new TemporaryDirectory();
    var metadataCatalog = new WidgetCatalog(Path.Combine(metadataTemp.Path, "catalog"));
    var metadataInstalled = await metadataCatalog.InstallAsync(
        CreatePackage(metadataTemp.Path, "dev.test.metadata-tamper", "dev.test", "1.0.0"));
    await File.WriteAllTextAsync(
        Path.Combine(metadataInstalled.InstallPath, ".wrail-integrity.json"),
        "{\"schemaVersion\":1,\"algorithm\":\"sha256-content-tree-v1\",\"contentDigest\":\"00\"}");
    var metadata = await Assert.ThrowsAsync<WidgetPackageException>(
        () => metadataCatalog.DiscoverAsync());
    Assert.Equal("invalid_integrity_metadata", metadata.Code);
}

static async Task InstalledMetadataBoundsFailClosed()
{
    using var manifestTemp = new TemporaryDirectory();
    var manifestCatalog = new WidgetCatalog(Path.Combine(manifestTemp.Path, "catalog"));
    var manifestInstalled = await manifestCatalog.InstallAsync(
        CreatePackage(manifestTemp.Path, "dev.test.manifest-bound", "dev.test", "1.0.0"));
    await File.WriteAllBytesAsync(
        Path.Combine(manifestInstalled.InstallPath, "manifest.json"),
        new byte[(1024 * 1024) + 1]);
    var manifest = await Assert.ThrowsAsync<WidgetPackageException>(
        () => manifestCatalog.DiscoverAsync());
    Assert.Equal("invalid_manifest", manifest.Code);

    using var metadataTemp = new TemporaryDirectory();
    var metadataCatalog = new WidgetCatalog(Path.Combine(metadataTemp.Path, "catalog"));
    var metadataInstalled = await metadataCatalog.InstallAsync(
        CreatePackage(metadataTemp.Path, "dev.test.metadata-bound", "dev.test", "1.0.0"));
    await File.WriteAllBytesAsync(
        Path.Combine(metadataInstalled.InstallPath, ".wrail-integrity.json"),
        new byte[(4 * 1024) + 1]);
    var metadata = await Assert.ThrowsAsync<WidgetPackageException>(
        () => metadataCatalog.DiscoverAsync());
    Assert.Equal("invalid_integrity_metadata", metadata.Code);
}

static async Task ReservedIntegrityPathIsRejected()
{
    using var temp = new TemporaryDirectory();
    var package = CreatePackage(
        temp.Path,
        "dev.test.integrity-reserved",
        "dev.test",
        "1.0.0",
        extras: [new ExtraEntry(".wrail-integrity.json", "attacker supplied")]);
    var exception = await Assert.ThrowsAsync<WidgetPackageException>(() =>
        new WidgetCatalog(Path.Combine(temp.Path, "catalog")).CreateInstaller()
            .ValidateAsync(package));
    Assert.Equal("reserved_path", exception.Code);
}

static Task HostCompatibility()
{
    var manifest = new WidgetManifest
    {
        Id = "dev.test.compatibility",
        Publisher = "dev.test",
        Name = "Compatibility",
        Version = "1.0.0",
        HostApi = new HostApiRange("1.0", 1),
        Entrypoint = new WidgetEntrypoint("dotnet-worker", "payload/Widget.dll", "Example.Widget"),
        Permissions = [],
        Architectures = ["x64"],
    };
    var x64V1 = new WidgetHostContext(1, "x64");
    WidgetManifest Managed(string sdk) => manifest with { HostApi = manifest.HostApi with { ManagedSdk = sdk } };
    Assert.True(WidgetHostCompatibility.Evaluate(Managed(WidgetEntrypointRuntimes.ManagedSdkLine), x64V1).IsSupported,
        "Matching managed package should run.");
    foreach (var invalid in new[] { "0.6.0", "0.x", "", "0.06" })
        Assert.True(WidgetManifestValidator.Validate(Managed(invalid)).Any(e => e.Path == "$.hostApi.managedSdk"),
            "Malformed SDK line was accepted.");
    foreach (var sdk in new[] { "0.5", "9.0" })
        Assert.Equal("incompatible_managed_sdk", WidgetHostCompatibility.Evaluate(Managed(sdk), x64V1).Code);
    Assert.True(!Encoding.UTF8.GetString(ManifestJson.Serialize(manifest)).Contains("minimumProtocolVersion"),
        "Old packages must keep their wire declaration.");
    var current = manifest with { HostApi = manifest.HostApi with { MinimumProtocolVersion = ProtocolConstants.DrawingVersion } };
    Assert.True(WidgetHostCompatibility.Evaluate(ManifestJson.Deserialize(ManifestJson.Serialize(current)), x64V1).IsSupported,
        "Host rejected its own drawing protocol.");
    var future = manifest with { HostApi = manifest.HostApi with { MinimumProtocolVersion = ProtocolConstants.CurrentVersion + 1 } };
    Assert.True(WidgetManifestValidator.Validate(future).Any(e => e.Path == "$.hostApi.minimumProtocolVersion"),
        "An unsupported presentation protocol was admitted.");
    Assert.Equal("requires_newer_protocol", WidgetHostCompatibility.Evaluate(future, x64V1).Code);
    Assert.Equal(1, WidgetHostContext.Current.HostApiMajor);
    Assert.True(ProtocolConstants.CurrentVersion > WidgetHostContext.Current.HostApiMajor,
        "Optional declarative protocol features must evolve independently of package host API 1.");
    Assert.True(WidgetHostCompatibility.Evaluate(manifest, x64V1).IsSupported,
        "Matching host API and architecture were rejected.");
    Assert.Equal("requires_newer_host_api", WidgetHostCompatibility.Evaluate(
        manifest with { HostApi = new HostApiRange("2.0", 2) }, x64V1).Code);
    Assert.Equal("unsupported_host_api", WidgetHostCompatibility.Evaluate(
        manifest, new WidgetHostContext(2, "x64")).Code);
    Assert.Equal("unsupported_architecture", WidgetHostCompatibility.Evaluate(
        manifest, new WidgetHostContext(1, "arm64")).Code);
    return Task.CompletedTask;
}

static async Task UnsignedAuthorityIsContentBound()
{
    using var temp = new TemporaryDirectory();
    var package = CreatePackage(
        temp.Path, "dev.test.authority", "dev.test", "1.0.0");
    var first = await new WidgetCatalog(Path.Combine(temp.Path, "first"))
        .InstallAsync(package);
    var sameBytes = await new WidgetCatalog(Path.Combine(temp.Path, "same"))
        .InstallAsync(package);
    var changedBytes = await new WidgetCatalog(Path.Combine(temp.Path, "changed"))
        .InstallAsync(CreatePackage(
            temp.Path,
            "dev.test.authority",
            "dev.test",
            "1.0.0",
            extras: [new ExtraEntry("payload/content.txt", "different bytes")]));

    var authority = InstalledWidgetAuthority.PublisherId(first);
    Assert.Equal(authority, InstalledWidgetAuthority.PublisherId(sameBytes));
    Assert.True(!string.Equals(
            authority,
            InstalledWidgetAuthority.PublisherId(changedBytes),
            StringComparison.Ordinal),
        "Different bytes with the same asserted ID and version inherited authority.");
    Assert.True(!string.Equals(authority, first.Manifest.Publisher, StringComparison.Ordinal),
        "Unsigned authority trusted the self-asserted publisher label directly.");
}

static async Task VerificationReturnsHashedManifest()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    var installed = await catalog.InstallAsync(
        CreatePackage(
            temp.Path,
            "dev.test.manifest-pair",
            "dev.test",
            "1.0.0",
            extras: [new ExtraEntry("styles/default.wrss", "button { color: #123456; }")]));

    var verification = InstalledPackageIntegrity.Verify(
        root, installed.InstallPath, new WidgetCatalogOptions());
    Assert.Equal(installed.ContentDigest, verification.ContentDigest);
    Assert.Equal(installed.Manifest.Id, verification.Manifest.Id);
    Assert.Equal(installed.Manifest.Version, verification.Manifest.Version);
    Assert.Equal(1, verification.WrssDigests.Count);
    Assert.Equal(
        Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(
            Path.Combine(installed.InstallPath, "styles", "default.wrss")))).ToLowerInvariant(),
        verification.WrssDigests["styles/default.wrss"]);

    await File.WriteAllTextAsync(
        Path.Combine(installed.InstallPath, "manifest.json"), "{}");
    Assert.Equal(installed.Manifest.Id, verification.Manifest.Id);
    var tampered = await Assert.ThrowsAsync<WidgetPackageException>(() => catalog.DiscoverAsync());
    Assert.Equal("invalid_manifest", tampered.Code);
}

static async Task LaunchLeasePinsVerifiedBytes()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, new string('a', 80), new string('b', 80), new string('c', 60), "catalog");
    var catalog = new WidgetCatalog(root);
    await catalog.InstallAsync(CreatePackage(
        temp.Path,
        "dev.test.launch-lease",
        "dev.test",
        "1.0.0",
        extras: [new ExtraEntry("assets/state.txt", "verified asset")]));
    var installed = (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;
    Assert.Equal(3, installed.VerifiedFiles.Count);
    Assert.True(installed.VerifiedFiles.Values.All(file => file.Sha256.Length == 64),
        "Discovery did not retain the complete verified file inventory.");

    var entrypoint = Path.Combine(installed.InstallPath, "payload", "Widget.dll");
    var movedEntrypoint = entrypoint + ".moved";
    var movedRoot = installed.InstallPath + ".moved";
    using (var lease = InstalledPackageLaunchLease.Acquire(root, installed))
    {
        Assert.Equal(installed.ContentDigest, lease.ContentDigest);
        var fileTargets = lease.Targets.Where(target =>
            target.Kind == InstalledPackageContentTargetKind.ReadOnlyFile).ToArray();
        var rootTargets = lease.Targets.Where(target =>
            target.Kind == InstalledPackageContentTargetKind.AuthorityRootDirectory).ToArray();
        var directoryTargets = lease.Targets.Where(target =>
            target.Kind == InstalledPackageContentTargetKind.ReadOnlyDirectory).ToArray();
        Assert.Equal(installed.VerifiedFiles.Count, fileTargets.Length);
        Assert.True(rootTargets.Length == 1 && string.Equals(
                rootTargets[0].Path,
                installed.InstallPath,
                StringComparison.OrdinalIgnoreCase),
            "Launch authority omitted the package-root traversal grant.");
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(
                1 + directoryTargets.Length + fileTargets.Length,
                lease.Targets.Count);
            var identitiesByPath = new Dictionary<string, InstalledPackageObjectIdentity>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var target in lease.Targets)
            {
                Assert.True(target.ObjectIdentity is not null,
                    "Windows launch target omitted object identity evidence.");
                var identity = target.ObjectIdentity!.Value;
                if (identitiesByPath.TryGetValue(target.Path, out var prior))
                    Assert.Equal(prior, identity);
                else
                    identitiesByPath.Add(target.Path, identity);
            }
            Assert.True(lease.Targets.All(target =>
                    target.ObjectIdentity is { } identity &&
                    identity.FileId.Length == 32 &&
                    identity.FileId.Any(character => character != '0') &&
                    identity.FileId.All(character =>
                        character is >= '0' and <= '9' or >= 'A' and <= 'F')),
                "Launch lease returned malformed Windows object identities.");
            _ = Assert.Throws<IOException>(() => File.WriteAllText(entrypoint, "changed"));
            _ = Assert.Throws<IOException>(() => File.Delete(entrypoint));
            _ = Assert.Throws<IOException>(() => File.Move(entrypoint, movedEntrypoint));
            _ = Assert.Throws<IOException>(() => Directory.Move(installed.InstallPath, movedRoot));
        }
    }

    if (OperatingSystem.IsWindows())
    {
        File.Move(entrypoint, movedEntrypoint);
        File.Move(movedEntrypoint, entrypoint);
        Directory.Move(installed.InstallPath, movedRoot);
        Directory.Move(movedRoot, installed.InstallPath);
    }
    await File.WriteAllTextAsync(entrypoint, "released");
    Assert.Equal("released", await File.ReadAllTextAsync(entrypoint));
}

static async Task LaunchLeaseRejectsRaces()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    await catalog.InstallAsync(CreatePackage(
        temp.Path,
        "dev.test.launch-race",
        "dev.test",
        "1.0.0",
        extras: [new ExtraEntry("assets/state.txt", "verified asset")]));
    var installed = (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;

    var latePath = Path.Combine(installed.InstallPath, "payload", "LateDependency.dll");
    var insertion = Assert.Throws<WidgetPackageException>(() =>
        InstalledPackageLaunchLease.Acquire(
            root,
            installed,
            beforeFinalInventoryCheck: () => File.WriteAllText(latePath, "late")));
    Assert.Equal("package_launch_integrity", insertion.Code);

    File.Delete(latePath);
    using var cancellation = new CancellationTokenSource();
    _ = Assert.Throws<OperationCanceledException>(() => InstalledPackageLaunchLease.Acquire(
        root, installed, cancellation.Token.ThrowIfCancellationRequested, cancellation.Cancel));
    var asset = Path.Combine(installed.InstallPath, "assets", "state.txt");
    // Each rewrite requires the preceding cancellation/rejection to have
    // released the original handle. Exercise length and same-length changes.
    foreach (var altered in new[] { "verified asse", "verified asseT", "verified asset!" })
    {
        await File.WriteAllTextAsync(asset, altered);
        var mutation = Assert.Throws<WidgetPackageException>(() =>
            InstalledPackageLaunchLease.Acquire(root, installed));
        Assert.Equal("package_launch_integrity", mutation.Code);
    }
    await File.WriteAllTextAsync(asset, "verified asset");
    var assets = Path.GetDirectoryName(asset)!;
    var moved = Path.Combine(temp.Path, "same-bytes");
    Directory.Move(assets, moved);
    try
    {
        try { Directory.CreateSymbolicLink(assets, moved); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP launch-lease symlink check: Windows did not grant link creation.");
        }
        if (Directory.Exists(assets))
        {
            var redirected = Assert.Throws<WidgetPackageException>(() =>
                InstalledPackageLaunchLease.Acquire(root, installed));
            Assert.Equal("reparse_point", redirected.Code);
        }
    }
    finally
    {
        if (Directory.Exists(assets)) Directory.Delete(assets);
        Directory.Move(moved, assets);
    }
    using var restored = InstalledPackageLaunchLease.Acquire(root, installed);
    Assert.Equal(installed.ContentDigest, restored.ContentDigest);
}

static async Task ProfileLaunchLeases()
{
    using var process = System.Diagnostics.Process.GetCurrentProcess();
    foreach (var count in new[] { 6, 299, new WidgetCatalogOptions().MaximumArchiveEntries,
        InstalledPackageLaunchLease.MaximumReadOnlyFiles })
    {
        using var temp = new TemporaryDirectory();
        var root = Path.Combine(temp.Path, "catalog");
        var catalog = new WidgetCatalog(root, new WidgetCatalogOptions { MaximumArchiveEntries = Math.Max(512, count) });
        var extras = Enumerable.Range(0, count - 2)
            .Select(i => new ExtraEntry($"assets/{i:000}.txt", new string('x', 257 + i))).ToArray();
        await catalog.InstallAsync(CreatePackage(temp.Path, "dev.test.lease", "dev.test", "1.0.0", extras));
        var installed = (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;
        Assert.Equal(count, installed.VerifiedFiles.Count);
        for (var run = 0; run < 5; run++)
        {
            process.Refresh();
            var initialHandles = process.HandleCount;
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            using var lease = InstalledPackageLaunchLease.Acquire(root, installed);
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            process.Refresh();
            Console.WriteLine($"METRIC lease files={count} run={run} ms={elapsed.TotalMilliseconds:F2} allocated={allocated} handles={process.HandleCount - initialHandles}");
            Assert.Equal(installed.ContentDigest, lease.ContentDigest);
        }
    }
}

static async Task MaximumLaunchLeaseIsBounded()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var catalog = new WidgetCatalog(root);
    var extras = Enumerable.Range(0, 510)
        .Select(index => new ExtraEntry($"assets/entry-{index:000}.txt", "x"))
        .ToArray();
    await catalog.InstallAsync(CreatePackage(
        temp.Path,
        "dev.test.maximum-launch",
        "dev.test",
        "1.0.0",
        extras));
    var installed = (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;
    Assert.Equal(512, installed.VerifiedFiles.Count);

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    using var lease = InstalledPackageLaunchLease.Acquire(root, installed);
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Assert.True(allocated < 512L * 64 * 1024,
        $"Lease acquisition exceeded the per-file buffering regression budget ({allocated} bytes).");
    Assert.Equal(512, lease.Targets.Count(target =>
        target.Kind == InstalledPackageContentTargetKind.ReadOnlyFile));
    Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
        $"Maximum launch lease acquisition exceeded five seconds ({stopwatch.Elapsed.TotalMilliseconds:0} ms).");
    Console.WriteLine(
        $"METRIC package_launch_lease files=512 milliseconds={stopwatch.Elapsed.TotalMilliseconds:F3}");
}

static async Task LaunchLeaseRejectsExcessFiles()
{
    using var temp = new TemporaryDirectory();
    var root = Path.Combine(temp.Path, "catalog");
    var options = new WidgetCatalogOptions
    {
        MaximumArchiveEntries = InstalledPackageLaunchLease.MaximumReadOnlyFiles + 1,
    };
    var catalog = new WidgetCatalog(root, options);
    var extras = Enumerable.Range(0, InstalledPackageLaunchLease.MaximumReadOnlyFiles - 1)
        .Select(index => new ExtraEntry($"assets/entry-{index:0000}.txt", "x"))
        .ToArray();
    await catalog.InstallAsync(CreatePackage(
        temp.Path,
        "dev.test.excess-launch-files",
        "dev.test",
        "1.0.0",
        extras));
    var installed = (await catalog.DiscoverAsync()).Widgets.Single().ActiveVersion;
    Assert.Equal(
        InstalledPackageLaunchLease.MaximumReadOnlyFiles + 1,
        installed.VerifiedFiles.Count);

    var failure = Assert.Throws<WidgetPackageException>(() =>
        InstalledPackageLaunchLease.Acquire(root, installed));
    Assert.Equal("package_launch_integrity", failure.Code);
}

static Task BoundedReadsRejectMisreportedLengths()
{
    using var exact = new MisreportedLengthStream([0x10, 0x20], reportedLength: 2);
    Assert.SequenceEqual(new byte[] { 0x10, 0x20 }, BoundedFileReader.ReadAll(exact, maximumBytes: 2));

    using var excess = new MisreportedLengthStream([0x10, 0x20], reportedLength: 1);
    _ = Assert.Throws<InvalidDataException>(() => BoundedFileReader.ReadAll(excess, maximumBytes: 1));

    using var truncated = new MisreportedLengthStream([0x10], reportedLength: 2);
    _ = Assert.Throws<InvalidDataException>(() => BoundedFileReader.ReadAll(truncated, maximumBytes: 2));

    using var changing = new MisreportedLengthStream(
        [0x10], reportedLength: 1, lengthAfterRead: 2);
    _ = Assert.Throws<InvalidDataException>(() => BoundedFileReader.ReadAll(changing, maximumBytes: 2));

    using var nonSeekable = new NonSeekableReadStream([0x10, 0x20]);
    _ = Assert.Throws<InvalidDataException>(() =>
        BoundedFileReader.ReadAll(nonSeekable, maximumBytes: 1));

    using var empty = new MisreportedLengthStream([], reportedLength: 0);
    Assert.Equal(0, BoundedFileReader.ReadAll(empty, maximumBytes: int.MaxValue).Length);
    return Task.CompletedTask;
}

static Task IntegrityHashingRequiresExactLength()
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var buffer = new byte[4];

    using var excess = new MisreportedLengthStream([0x10, 0x20], reportedLength: 1);
    _ = Assert.Throws<InvalidDataException>(() =>
        BoundedFileReader.AppendExact(hash, excess, expectedLength: 1, buffer));

    using var truncated = new MisreportedLengthStream([0x10], reportedLength: 2);
    _ = Assert.Throws<InvalidDataException>(() =>
        BoundedFileReader.AppendExact(hash, truncated, expectedLength: 2, buffer));

    using var changing = new MisreportedLengthStream(
        [0x10], reportedLength: 1, lengthAfterRead: 2);
    _ = Assert.Throws<InvalidDataException>(() =>
        BoundedFileReader.AppendExact(hash, changing, expectedLength: 1, buffer));

    using var interruptedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    using var interrupted = new NonSeekableReadStream(new byte[128 * 1024]);
    using var cancellation = new CancellationTokenSource();
    var checkpoints = 0;
    _ = Assert.Throws<OperationCanceledException>(() =>
        BoundedFileReader.AppendExact(
            interruptedHash,
            interrupted,
            expectedLength: 128 * 1024,
            buffer: new byte[64 * 1024],
            checkpoint: () =>
            {
                if (++checkpoints == 2) cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }));
    Assert.Equal(2, checkpoints);
    return Task.CompletedTask;
}

static string CreatePackage(
    string root,
    string id,
    string publisher,
    string version,
    IReadOnlyList<ExtraEntry>? extras = null,
    Action<ZipArchive>? configure = null,
    bool includeEntrypoint = true,
    IReadOnlyList<string>? permissions = null)
{
    var path = Path.Combine(root, $"{id}-{version}-{Guid.NewGuid():N}.wrwidget");
    using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
    var manifest = new WidgetManifest
    {
        Id = id,
        Publisher = publisher,
        Name = id,
        Version = version,
        HostApi = new HostApiRange("1.0", 1),
        Entrypoint = new WidgetEntrypoint("dotnet-worker", "payload/Widget.dll", "Example.Widget"),
        Permissions = permissions ?? [],
    };
    WriteEntry(archive, "manifest.json", Encoding.UTF8.GetString(ManifestJson.Serialize(manifest)));
    if (includeEntrypoint) WriteEntry(archive, "payload/Widget.dll", "not-a-real-assembly");
    foreach (var extra in extras ?? []) WriteEntry(archive, extra.Path, extra.Content);
    configure?.Invoke(archive);
    return path;
}

static void WriteEntry(ZipArchive archive, string path, string content)
{
    var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
    using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false), leaveOpen: false);
    writer.Write(content);
}

file sealed record ExtraEntry(string Path, string Content);

file sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "widget-catalog-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }
    public string Path { get; }
    public void Dispose()
    {
        if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
    }
}

file sealed class AdvancingTimeProvider(TimeSpan step) : TimeProvider
{
    private long _timestamp;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() =>
        Interlocked.Add(ref _timestamp, step.Ticks);
}

file sealed class MisreportedLengthStream(
    byte[] content,
    long reportedLength,
    long? lengthAfterRead = null) : Stream
{
    private int _position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length =>
        _position > 0 && lengthAfterRead is { } changed ? changed : reportedLength;
    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var available = content.Length - _position;
        if (available <= 0) return 0;
        var read = Math.Min(available, count);
        Array.Copy(content, _position, buffer, offset, read);
        _position += read;
        return read;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

file sealed class NonSeekableReadStream(byte[] content) : Stream
{
    private int _position;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var available = content.Length - _position;
        if (available <= 0) return 0;
        var read = Math.Min(available, count);
        Array.Copy(content, _position, buffer, offset, read);
        _position += read;
        return read;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

file sealed class TestUninstallAuthorityParticipant(string catalogRoot) :
    IWidgetUninstallAuthorityParticipant
{
    internal bool FailBeforeCommit { get; set; }
    internal bool CleanupPending { get; set; }
    internal int Calls { get; private set; }

    public async Task<WidgetUninstallAuthorityCommit> RetirePackageAsync(
        string packageId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls++;
        var staging = Path.Combine(catalogRoot, "staging");
        var marker = Directory.EnumerateFiles(
            staging, ".uninstall-*.pending.json", SearchOption.TopDirectoryOnly)
            .Single();
        var pending = await PendingWidgetUninstallStore.ReadAsync(
            marker, cancellationToken);
        Assert.Equal(packageId, pending.PackageId);
        Assert.True(pending.PublisherAuthorities.Count > 0,
            "Pending uninstall omitted verified publisher authorities.");
        var retired = marker[..^".pending.json".Length];
        Assert.True(Directory.Exists(retired) ||
                    !Directory.Exists(Path.Combine(catalogRoot, "packages", packageId)),
            "Authority retirement ran before package staging.");
        if (FailBeforeCommit)
            throw new WidgetPackageException(
                "registration_cleanup_failed",
                "Synthetic precommit registration cleanup failure.");
        return new WidgetUninstallAuthorityCommit(true, CleanupPending);
    }
}

file static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual)
    {
        if (!expected.SequenceEqual(actual))
            throw new InvalidOperationException($"Expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}].");
    }

    public static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T exception) { return exception; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    public static async Task<T> ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T exception) { return exception; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    public static async Task<T> ThrowsAsync<T, TValue>(Func<Task<TValue>> action) where T : Exception
    {
        try { await action(); }
        catch (T exception) { return exception; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}
