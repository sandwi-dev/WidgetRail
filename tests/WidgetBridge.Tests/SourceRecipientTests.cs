using WidgetRail.PlatformBroker;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;

internal static class SourceRecipientTests
{
    // Pass the signed packages to a test build using the release's public publisher fingerprint.
    // No installed binary is started. Only the disposable profile receives grants.
    internal static async Task InstalledAsync(string trusted, string capture, string playnite, string png)
    {
        var root = Directory.CreateTempSubdirectory("wrail-installed-review-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var token = deadline.Token;
            var catalog = new WidgetRail.WidgetCatalog.WidgetCatalog(Path.Combine(root.FullName, "catalog"));
            const string photos = "widgetrail.firstparty.capture-library";
            const string games = "widgetrail.samples.playnite-library";
            const WidgetRail.WidgetCatalog.WidgetPackageTrustApproval approval =
                WidgetRail.WidgetCatalog.WidgetPackageTrustApproval.FullTrustCurrentUser;
            var candidates = Array.Empty<BridgeSourceRecipient>();
            var index = Path.Combine(root.FullName, "index");
            CaptureLibraryStore Open() => new(index, Path.Combine(root.FullName, "owned"),
                WindowsCaptureImageCodec.CreateContextAsync, WindowsCaptureImageCodec.CreateThumbnailAsync, WindowsCaptureImageCodec.InspectAsync)
            {
                CaptureManagers = () => candidates.Select(item => (item.Identity, item.Name)).ToArray()
            };
            async Task Refresh(int expected)
            {
                var load = await BridgeCatalog.LoadWithInstalledAsync(trusted, catalog.Root, Environment.ProcessPath!, token);
                candidates = load.Catalog.Widgets.Select(item => WidgetBridgeServer.DescribeRecipient(
                    load.Catalog.GetConfigured(item.Id), ConsentDocument.Empty)).OfType<BridgeSourceRecipient>().ToArray();
                if (candidates.Length != expected)
                    throw new Exception($"Expected {expected} recipients, got {candidates.Length}. " + string.Join(" ", load.Warnings));
            }
            var grants = new Dictionary<string, string>();
            var screenshots = Path.Combine(root.FullName, "Screenshots");
            var screenshot = Path.Combine(screenshots, "test.png");
            async Task Compare(CaptureLibraryStore library)
            {
                var filter = await library.FoldersAsync(new(new()), token);
                var inventory = await library.FoldersAsync(new(new()) { IncludeInventory = true }, token);
                var empty = await library.FoldersAsync(new(new() { FavoritesOnly = true }), token);
                if (filter.Items.Count != 3 || !filter.Items.SequenceEqual(inventory.Items.Select(i => i with { Summary = null })) ||
                    filter.Items.Select(i => i.Label).Distinct().Count() != 3 ||
                    empty.Items.Count != 3 || empty.Items.Any(i => i.Count != 0) ||
                    (await library.QueryAsync(new(new()), token)).Items.Single().SourceId != grants[photos] ||
                    (await library.QueryAsync(new(new() { SourceId = grants[photos] }), token)).TotalCount != 1)
                    throw new Exception("Gallery, Folder filter and Capture folders disagree");
            }
            var installed = new Dictionary<string, WidgetRail.WidgetCatalog.InstalledWidgetVersion>();
            using (var store = Open())
            {
                await Refresh(0);
                foreach (var (id, label) in new[] { (photos, "Screenshots"), (games, "Achievements") })
                {
                    var owner = new BrokerWidgetIdentity(id, "unsigned." + new string('b', 64), "legacy.instance");
                    var folder = root.CreateSubdirectory(label);
                    grants[id] = (await store.AddSourceAsync(folder.FullName, "Captures", owner, token)).Id;
                }
                // Neither cancellation nor a rejected archive can supply a recipient.
                try
                {
                    await catalog.InstallAsync(capture, approval, new CancellationToken(canceled: true));
                    throw new Exception("Cancelled installation completed");
                }
                catch (OperationCanceledException) { }
                var incomplete = Path.Combine(root.FullName, "incomplete.wrwidget");
                File.Copy(capture, incomplete);
                using (var archive = System.IO.Compression.ZipFile.Open(incomplete, System.IO.Compression.ZipArchiveMode.Update))
                    archive.GetEntry(".wrail-signature")!.Delete();
                try
                {
                    await catalog.InstallAsync(incomplete, approval, token);
                    throw new Exception("Invalid package accepted");
                }
                catch (WidgetRail.WidgetCatalog.WidgetPackageException error) when (error.Code == "invalid_signature") { }
                await Refresh(0);
                installed[photos] = await catalog.InstallAsync(capture, approval, token);
                installed[games] = await catalog.InstallAsync(playnite, approval, token);
                await Refresh(0);
                await catalog.SetEnabledAsync(photos, true, approval, token);
                await Refresh(1);
                await catalog.SetEnabledAsync(games, true, approval, token);
                await Refresh(2);
                File.Copy(png, screenshot);
                File.SetLastWriteTimeUtc(screenshot, DateTime.UtcNow.AddMinutes(-1));
                while ((await store.QueryAsync(new(new()), token)).TotalCount == 0) await Task.Delay(50, token);
                await Compare(store);
                var caller = candidates.Single(c => c.Identity.PackageId == photos).Identity;
                foreach (var candidate in candidates)
                {
                    var id = grants[candidate.Identity.PackageId];
                    if ((await store.SourcesAsync(candidate.Identity, token)).Items.Count != 0)
                        throw new Exception("Installed package silently inherited access");
                    var pending = store.ReviewSourceAsync(caller, new(id, "repair"), token);
                    while (CaptureLibrarySourceRequests.Pending == null)
                    {
                        if (pending.IsCompleted) throw new Exception("No review");
                        await Task.Delay(10, token);
                    }
                    var prompt = CaptureLibrarySourceRequests.Pending!;
                    if (prompt.Review?.PreviousPackageId != candidate.Identity.PackageId ||
                        !CaptureLibrarySourceRequests.Decide(prompt.Id, new(candidate.Identity, [], _ => Task.FromResult(true))) ||
                        !(await pending).Completed) throw new Exception("Failed to authorize signed installation");
                }
            }
            using var fresh = Open();
            await Compare(fresh);
            var inventory = await fresh.FoldersAsync(new(new()) { IncludeInventory = true }, token);
            foreach (var candidate in candidates)
            {
                var id = grants[candidate.Identity.PackageId];
                // Simulate a later version with the same validated publisher after the reviewed transfer.
                var updatedIdentity = WidgetRail.WidgetCatalog.InstalledWidgetAuthority.Identity(
                    installed[candidate.Identity.PackageId] with { Version = new Version(9, 9, 9), ContentDigest = new string('c', 64) });
                if (updatedIdentity != candidate.Identity ||
                    (await fresh.SourcesAsync(updatedIdentity, token)).Items.Single().Id != id ||
                    inventory.Items.Single(f => f.SourceId == id).Summary?.ManagerName != candidate.Name)
                    throw new Exception("Wrong manager after restart");
                Console.WriteLine($"PASS {candidate.Name} retained its explicitly reviewed folder");
            }
            var ownerAfter = candidates.Single(c => c.Identity.PackageId == photos).Identity;
            await fresh.RemoveSourceAsync(grants[photos], ownerAfter, token);
            File.Copy(png, Path.Combine(screenshots, "second.png"));
            fresh.StartSources();
            await Task.Delay(500, token);
            if ((await fresh.QueryAsync(new(new()), token)).TotalCount != 0 ||
                !File.ReadAllBytes(screenshot).SequenceEqual(File.ReadAllBytes(png)))
                throw new Exception("Disconnected folder changed originals or kept indexing");
            var replacement = await fresh.AddSourceAsync(screenshots, "Captures", ownerAfter, token);
            if (replacement.Id == grants[photos]) throw new Exception("Relink reused a disconnected grant");
            while ((await fresh.QueryAsync(new(new() { SourceId = replacement.Id }), token)).TotalCount != 2)
                await Task.Delay(50, token);
            Console.WriteLine("PASS Gallery, Folder filter, inventory, disconnect and relink in disposable signed catalogue");
        }
        finally { root.Delete(true); }
    }

    internal static async Task ReviewPipe()
    {
        var root = Directory.CreateTempSubdirectory("wrail-source-review-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var token = deadline.Token;
            var manager = new BrokerWidgetIdentity("fixture.manager", "example.publisher", "manager.instance");
            var legacy = new BrokerWidgetIdentity("fixture.photos", "unsigned." + new string('b',64), "previous.instance");
            string[] permissions = [PlatformCapabilities.CaptureLibraryReadV1, PlatformCapabilities.CaptureLibraryManageV1];
            var consent = new ConsentStore(Path.Combine(root.FullName, "consent"));
            await consent.SetDecisionsAsync(manager, permissions, ConsentDecision.Grant, token);
            using var store = new CaptureLibraryStore(Path.Combine(root.FullName, "index"), Path.Combine(root.FullName, "owned"));
            var linked = root.CreateSubdirectory("screens");
            var source = await store.AddSourceAsync(linked.FullName, "Screenshots", legacy, token);
            var simulation = new SimulatedPlatformBrokerBackend();
            await using var backend = new CompositePlatformBrokerBackend(simulation, simulation, captureLibrary: store);
            var capabilityPipe = "sourcecap-" + Guid.NewGuid().ToString("N");
            await using var broker = new BrokerPipeServer(capabilityPipe, manager, permissions, consent, backend,
                new() { RequestTimeout = TimeSpan.FromSeconds(2) }, new string('e', 64));
            var brokerServing = broker.RunAsync(token);
            await using var client = new BrokerPipeClient(capabilityPipe, manager, broker.ChannelNonce,
                new() { RequestTimeout = TimeSpan.FromSeconds(2) });
            await client.ConnectAsync(token);
            broker.SetLifecycle(BrokerLifecycleState.Interactive);
            var library = new WidgetHostServices(new BrokerWidgetCapabilityClient(client)).CaptureLibrary;
            var caller = new ConfiguredWidget
            {
                Id = "manager", PackageId = manager.PackageId, PublisherId = manager.PublisherId, InstanceId = manager.InstanceId,
                Name = "Manager", WorkerExecutable = "unused.exe", DeclaredCapabilities = permissions,
                WorkerFingerprint = new string('a',64), CatalogFingerprint = new string('b',64)
            };
            var target = caller with { Id="photos", PackageId=legacy.PackageId, Name="Photos",
                PublisherId="signed."+new string('c',64), InstanceId="photos.instance", PackageContentDigest=new string('d',64),
                ContentLeaseFactory = _ => throw new Exception("Review cannot start the recipient") };
            var alternative = target with
            {
                Id = "independent", PackageId = "thirdparty.photos", InstanceId = "independent.instance",
                PublisherId = "signed." + new string('b', 64)
            };
            var pipe = "sourcehost-" + Guid.NewGuid().ToString("N");
            await using var host = new WidgetBridgeServer(pipe, new([caller,target,alternative]), consentStore:consent, platformBackend:simulation);
            var hostServing = host.RunAsync(TimeSpan.FromSeconds(5), token);
            await using var session = await WidgetPresentationSession.ConnectAsync(pipe,cancellationToken:token);
            var overview = await library.FolderInventoryAsync(token);
            if (overview.Items.Single(i=>i.SourceId==source.Id).Summary?.Legacy != true ||
                (await library.GetSourcesAsync(token)).Count!=0) throw new Exception("Worker inventory bypassed source ownership");
            foreach (var scenario in new[] { "cancel", "changed", "signer", "repair" })
            {
                var pending = library.ReviewSourceAsync(source.Id,"repair",token).AsTask();
                HostCaptureSourceRequest? prompt = null;
                while (prompt is null)
                {
                    if (pending.IsCompleted) { await pending; throw new Exception("Review completed before confirmation"); }
                    prompt = (await session.TakeCaptureAsync(token)).SourceFolder;
                    if(prompt is null) await Task.Delay(10,token);
                }
                if(prompt.Review?.Path != linked.FullName) throw new Exception("Expected the host to identify the exact path");
                var recipients = (await session.CaptureSourceRecipientsAsync(prompt.Id, token))!;
                var candidate = recipients.Single(item => item.Identity.PackageId == alternative.PackageId);
                var sameId = recipients.Single(item => item.Identity.PackageId == legacy.PackageId);
                if (candidate.Name != sameId.Name || (await store.SourcesAsync(sameId.Identity, token)).Items.Count != 0)
                    throw new Exception("Ambiguous names or original package ID granted access without approval");
                if(!candidate.NeedsRead || !candidate.NeedsManage)throw new Exception("Browsing changed consent");
                if(scenario=="cancel")
                {
                    await session.CompleteCaptureSourceAsync(prompt.Id,null,token);
                    if((await pending).Completed)throw new Exception("Cancel committed repair");
                    continue;
                }
                if(scenario=="changed") candidate = candidate with {Digest=new string('f',64)};
                if (scenario == "signer")
                    candidate = candidate with { Identity = candidate.Identity with { PublisherId = sameId.Identity.PublisherId } };
                await session.CompleteCaptureReviewAsync(prompt.Id,new(candidate,[]),token);
                if (scenario is "changed" or "signer")
                {
                    try { await pending; throw new Exception("Changed recipient committed"); }
                    catch(WidgetCapabilityException ex) when (ex.ErrorCode=="permission_denied") { }
                    continue;
                }
                if(!(await pending).Completed || (await store.SourcesAsync(candidate.Identity,token)).Items.Single().Id!=source.Id ||
                    (await store.SourcesAsync(sameId.Identity, token)).Items.Count != 0 ||
                    (await store.SourcesAsync(legacy,token)).Items.Count!=0)throw new Exception("Review failed to transfer the exact source");
                foreach(var permission in permissions)
                    if(await consent.GetDecisionAsync(candidate.Identity,permission,token)!=ConsentDecision.Grant)
                        throw new Exception("Approved permission lost");
            }
            await session.DisposeAsync();await hostServing.WaitAsync(token);
            await client.DisposeAsync();await broker.DisposeAsync();await brokerServing.WaitAsync(token);
        }
        finally { root.Delete(true); }
    }

    internal static Task Eligibility()
    {
        const string read = PlatformCapabilities.CaptureLibraryReadV1;
        const string manage = PlatformCapabilities.CaptureLibraryManageV1;
        var eligible = new ConfiguredWidget {
            Id = "fixture", PackageId = "fixture.metadata", Name = "Metadata only",
            InstanceId = "fixture.instance", PublisherId = "signed." + new string('a',64),
            PackageContentDigest = new string('1',64), WorkerExecutable = "must-not-launch",
            ContentLeaseFactory = _ => throw new Exception("Discovery must not start workers"),
            DeclaredCapabilities = [read, manage]
        };
        var consent = ConsentDocument.Empty;
        BridgeSourceRecipient? Describe(ConfiguredWidget widget) => WidgetBridgeServer.DescribeRecipient(widget, consent);
        if (Describe(eligible) is not {NeedsRead:true, NeedsManage:true, Denied:false} undecided ||
            Describe(eligible with { DeclaredCapabilities = [read] }) != null ||
            Describe(eligible with { DeclaredCapabilities = [manage] }) != null ||
            Describe(eligible with { ContentLeaseFactory = null }) != null ||
            Describe(eligible with { PublisherId = "unverified" }) != null)
            throw new Exception("Capture source recipient eligibility failed");
        if (Describe(eligible with { PackageContentDigest = new string('2',64) }) == undecided ||
            Describe(eligible with { PublisherId = "signed." + new string('b',64) }) == undecided)
            throw new Exception("Changed package still matches a reviewed decision");
        consent = new(1,1,[new(eligible.PackageId, eligible.PublisherId, read, ConsentDecision.Grant),
            new(eligible.PackageId,eligible.PublisherId,manage,ConsentDecision.Deny)]);
        if (Describe(eligible) is not {Denied:true, NeedsRead:false, NeedsManage:false})
            throw new Exception("An existing denial became an undecided permission");
        var take = new BridgeCaptureTake(null, null)
        {
            SourceFolder = new("review", undecided.Identity, "Capture folders")
            {
                Review = new("cleanup", @"C:\Screenshots", undecided.Identity.PackageId, 5, [new("id", "one.png")], 1, false)
            },
            SourceWidgetId = eligible.Id
        };
        var received = BridgeJson.FromElement<BridgeCaptureTake>(BridgeJson.ToElement(take));
        if (received.SourceFolder?.Review?.Missing.Single().Name != "one.png")
            throw new Exception("Trusted folder review lost its selected capture");
        var decision = new BridgeCaptureCopyDestination("review", null) { Decision = new(undecided, []) };
        if (BridgeJson.FromElement<BridgeCaptureCopyDestination>(BridgeJson.ToElement(decision)).Decision?.Recipient != undecided)
            throw new Exception("Repair lost the exact approved recipient");
        var available = new BridgeCaptureCurrent(true) { Recipients = [undecided] };
        if (BridgeJson.FromElement<BridgeCaptureCurrent>(BridgeJson.ToElement(available)).Recipients?.Single() != undecided)
            throw new Exception("Repair lost the verified installation metadata");
        return Task.CompletedTask;
    }
}
