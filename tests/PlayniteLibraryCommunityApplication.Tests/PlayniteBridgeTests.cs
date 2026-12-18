using System.Net;
using System.Reflection;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WidgetRail.WidgetProtocol;
using WidgetRail.Samples.PlayniteLibrary;
using WidgetRail.WidgetSdk;

namespace PlayniteLibraryCommunityApplication.Tests;

[TestClass]
public sealed class PlayniteBridgeTests
{
    [TestMethod]
    public async Task FullDetailsRejectAnotherGameAndFilterUnsafeMetadataLinks()
    {
        const string id = "00000000-0000-0000-0000-000000000001";
        var transport = new FakeTransport
        {
            Response = new(200, JsonSerializer.Serialize(new
            {
                id, name = "Test game", isInstalled = true, favorite = false, hidden = false,
                categories = Array.Empty<string>(), genres = Array.Empty<string>(), platforms = Array.Empty<string>(), playtime = 0,
                links = new[]
                {
                    new { name = "Website", url = "https://example.com/game" },
                    new { name = "Local file", url = "file:///C:/game.exe" },
                    new { name = "Credentials", url = "https://user:pass@example.com/" },
                },
            })),
        };
        using var client = new PlayniteBridgeClient(transport, new FakeCredentialStore { Secret = "fake-token" });
        var game = await client.ResolveGameAsync(id, default);
        Assert.IsNotNull(game);
        Assert.AreEqual("https://example.com/game", game.Links.Single().Url);
        await Assert.ThrowsAsync<PlayniteBridgeDataException>(async () =>
            await client.ResolveGameAsync("00000000-0000-0000-0000-000000000002", default));
    }

    [TestMethod]
    public async Task OptionalGameDataDistinguishesUnavailableFromEmptyAndRejectsWrongIdentity()
    {
        const string id = "00000000-0000-0000-0000-000000000001";
        var transport = new FakeTransport();
        using var client = new PlayniteBridgeClient(transport, new FakeCredentialStore { Secret = "fake-token" });
        transport.Response = new(200, "{\"gameId\":\"" + id + "\",\"installed\":false}");
        Assert.IsFalse((await client.GetAchievementsAsync(id, default)).Available);
        transport.Response = new(200, "{\"gameId\":\"" + id + "\",\"installed\":true,\"total\":0,\"unlocked\":0,\"achievements\":[]}");
        var empty = await client.GetAchievementsAsync(id, default);
        Assert.IsTrue(empty.Available);
        Assert.AreEqual(0, empty.Total);
        transport.Response = new(200, "{\"gameId\":\"00000000-0000-0000-0000-000000000002\",\"installed\":false}");
        await Assert.ThrowsAsync<PlayniteBridgeDataException>(async () => await client.GetAchievementsAsync(id, default));
        transport.Response = new(200, "{\"gameId\":\"" + id + "\",\"installed\":true,\"totalSeconds\":0,\"sessions\":[]}");
        Assert.IsTrue((await client.GetActivityAsync(id, default)).Available);
        transport.Response = new(200, "{\"error\":\"Plugin data could not be read\",\"code\":500}");
        await Assert.ThrowsAsync<PlayniteBridgeDataException>(async () => await client.GetActivityAsync(id, default));
    }

    [TestMethod]
    public async Task AchievementAndActivityPayloadsAreTypedAndInstallationRequiresAcknowledgement()
    {
        const string id = "00000000-0000-0000-0000-000000000001";
        var transport = new FakeTransport();
        using var client = new PlayniteBridgeClient(transport, new FakeCredentialStore { Secret = "fake-token" });
        transport.Response = new(200, JsonSerializer.Serialize(new { gameId = id, installed = true, total = 2, unlocked = 1,
            achievements = new[] {
                new { name = "First", description = "Done", unlocked = true, dateUnlocked = (string?)"2026-09-24T12:00:00Z", percent = (double?)12.5, gamerScore = 10, isHidden = false },
                new { name = "Spoiler", description = "Secret", unlocked = false, dateUnlocked = (string?)null, percent = (double?)null, gamerScore = 20, isHidden = true } } }));
        var achievements = await client.GetAchievementsAsync(id, default);
        Assert.AreEqual(2, achievements.Total);
        Assert.IsTrue(achievements.Items[1].Hidden);
        Assert.IsNull(achievements.Items[1].Percent);
        transport.Response = new(200, JsonSerializer.Serialize(new { gameId = id, installed = true, totalSeconds = 7200,
            sessions = new[] { new { date = "2026-09-24T12:00:00Z", elapsedSeconds = 7200, action = "Play" } } }));
        Assert.AreEqual(7200, (await client.GetActivityAsync(id, default)).Sessions.Single().Seconds);
        transport.Response = new(200, "{\"error\":\"unsupported\"}");
        Assert.IsFalse(await client.ChangeInstallationAsync(id, true, default));
        transport.Response = new(200, "{\"ok\":true,\"action\":\"install_started\"}");
        Assert.IsTrue(await client.ChangeInstallationAsync(id, true, default));
        Assert.AreEqual("v1/games/" + id + "/install", PlayniteBridgeHttpTransport.ResolveLocal(transport.ObservedCommand!).RelativePath);
        Assert.AreEqual(HttpMethod.Post, PlayniteBridgeHttpTransport.ResolveLocal(new(PlayniteBridgeCommandKind.Uninstall, id)).Method);
    }

    [TestMethod]
    public async Task FixedProbeUsesProtectedCredentialAndMapsClosedResponses()
    {
        var credentials = new FakeCredentialStore { Secret = "fake-playnite-token-one" };
        var transport = new FakeTransport
        {
            Response = new(200,
                "{\"total\":7,\"offset\":0,\"limit\":1,\"games\":[]}"),
        };
        using var client = new PlayniteBridgeClient(transport, credentials);

        var result = await client.ProbeAsync(CancellationToken.None);

        Assert.AreEqual(PlayniteBridgeConnectionKind.Connected, result.Kind);
        Assert.AreEqual(credentials.Secret, transport.ObservedBearer);
        Assert.AreEqual(1, transport.Calls);
        Assert.AreEqual(PlayniteBridgeCommandKind.Probe, transport.ObservedCommand!.Kind);

        transport.Response = new(401, "{}");
        Assert.AreEqual(PlayniteBridgeConnectionKind.AuthenticationRequired,
            (await client.ProbeAsync(CancellationToken.None)).Kind);
        Assert.AreEqual(1, credentials.DeleteCalls,
            "A rejected credential must be removed exactly once by the package client.");
        Assert.IsNull(credentials.Secret);

        credentials.Secret = "fake-playnite-token-two";
        transport.Response = new(404, "{}");
        Assert.AreEqual(PlayniteBridgeConnectionKind.Incompatible,
            (await client.ProbeAsync(CancellationToken.None)).Kind);

        foreach (var body in new[]
                 {
                     "{}",
                     "{\"total\":0,\"offset\":0,\"limit\":1,\"games\":{}}",
                     "{\"total\":0,\"offset\":0,\"limit\":2,\"games\":[]}",
                     "{\"total\":0,\"offset\":0,\"limit\":1,\"games\":[]",
                 })
        {
            transport.Response = new(200, body);
            Assert.AreEqual(PlayniteBridgeConnectionKind.Malformed,
                (await client.ProbeAsync(CancellationToken.None)).Kind, body);
        }
    }

    [TestMethod]
    public async Task CredentialReplacementRemovalBoundsAndCancellationStayPackageScoped()
    {
        var credentials = new FakeCredentialStore();
        var transport = new FakeTransport
        {
            Response = new(200,
                "{\"total\":0,\"offset\":0,\"limit\":1,\"games\":[]}"),
        };
        using var client = new PlayniteBridgeClient(transport, credentials);
        const string first = "fake-playnite-token-one";
        const string replacement = "fake-playnite-token-two";

        Assert.AreEqual(PlayniteBridgeConnectionKind.NotConfigured,
            (await client.ProbeAsync(CancellationToken.None)).Kind);
        await client.SaveCredentialAsync(first, CancellationToken.None);
        await client.SaveCredentialAsync(replacement, CancellationToken.None);
        Assert.AreEqual(2, credentials.SaveCalls);
        Assert.AreEqual(replacement, credentials.Secret);
        await client.DeleteCredentialAsync(CancellationToken.None);
        Assert.IsNull(credentials.Secret);
        Assert.AreEqual(1, credentials.DeleteCalls);

        foreach (var invalid in new[]
                 {
                     "short",
                     new string('x', PlayniteBridgeClient.MaximumTokenCharacters + 1),
                     "fake token with spaces",
                     "fake-token-with-newline\n",
                 })
            await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
                await client.SaveCredentialAsync(invalid, CancellationToken.None));
        Assert.AreEqual(2, credentials.SaveCalls);

        credentials.Secret = replacement;
        transport.WaitForCancellation = true;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await client.ProbeAsync(cancellation.Token));
    }

    [TestMethod]
    public void TransportAndClientSurfacesAreFixedAndProhibitedRoutesCannotBeConstructed()
    {
        using var handler = PlayniteBridgeHttpTransport.CreateHandler();
        Assert.IsFalse(handler.AllowAutoRedirect);
        Assert.IsFalse(handler.UseProxy);
        Assert.IsNull(handler.Proxy);
        Assert.IsFalse(handler.UseCookies);
        Assert.AreEqual(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.IsFalse(handler.PreAuthenticate);
        Assert.IsNull(handler.Credentials);
        Assert.AreEqual(1, handler.MaxConnectionsPerServer);
        Assert.AreEqual(16, handler.MaxResponseHeadersLength);
        var maximumJsonBytes = (int)typeof(PlayniteBridgeHttpTransport).GetField(
            nameof(PlayniteBridgeHttpTransport.MaximumJsonBytes),
            BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
        Assert.AreEqual(96 * 1024, maximumJsonBytes);
        var maximumArtworkBytes = (int)typeof(PlayniteBridgeHttpTransport).GetField(
            nameof(PlayniteBridgeHttpTransport.MaximumArtworkBytes),
            BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
        Assert.AreEqual(
            WidgetRail.WidgetProtocol.ProtocolConstants.MaximumEncodedArtworkBytes,
            maximumArtworkBytes);
        Assert.IsNull(typeof(PlayniteBridgeHttpTransport).GetField("Origin", BindingFlags.Static | BindingFlags.NonPublic),
            "No static endpoint may bypass the selected profile descriptor.");
        Assert.IsNull(typeof(PlayniteBridgeHttpTransport).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null));
        var clientMethods = typeof(PlayniteBridgeClient).GetMethods(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName)
            .Select(method => method.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        CollectionAssert.AreEqual(new[]
        {
            nameof(PlayniteBridgeClient.BeginObservedGameAsync),
            nameof(PlayniteBridgeClient.ChangeInstallationAsync),
            nameof(PlayniteBridgeClient.ConfigureCaptureIntegrationAsync),
            nameof(PlayniteBridgeClient.CreateCategoryAsync),
            nameof(PlayniteBridgeClient.DeleteCredentialAsync),
            nameof(IDisposable.Dispose),
            nameof(IAsyncDisposable.DisposeAsync),
            nameof(PlayniteBridgeClient.GetAchievementOverviewAsync),
            nameof(PlayniteBridgeClient.GetAchievementsAsync),
            nameof(PlayniteBridgeClient.GetActivityAsync),
            nameof(PlayniteBridgeClient.GetCaptureIntegrationAsync),
            nameof(PlayniteBridgeClient.GetCaptureSettingsAsync),
            nameof(PlayniteBridgeClient.GetCaptureSettingsForConnectionAsync),
            nameof(PlayniteBridgeClient.GetLaunchStatusAsync),
            nameof(PlayniteBridgeClient.GetRecentActivityAsync),
            nameof(PlayniteBridgeClient.LaunchAsync),
            nameof(PlayniteBridgeClient.ListCategoriesAsync),
            nameof(PlayniteBridgeClient.ListCompletionStatusesAsync),
            nameof(PlayniteBridgeClient.ProbeAsync),
            nameof(PlayniteBridgeClient.QueryGamesAsync),
            nameof(PlayniteBridgeClient.ReadEventsAsync),
            nameof(PlayniteBridgeClient.RefreshAchievementsAsync),
            nameof(PlayniteBridgeClient.ResolveArtworkAsync),
            nameof(PlayniteBridgeClient.ResolveArtworkFileAsync),
            nameof(PlayniteBridgeClient.ResolveGameAsync),
            nameof(PlayniteBridgeClient.SaveCredentialAsync),
            nameof(PlayniteBridgeClient.SetCategoriesAsync),
            nameof(PlayniteBridgeClient.SetCompletionStatusAsync),
            nameof(PlayniteBridgeClient.SetFavoriteAsync),
            nameof(PlayniteBridgeClient.SetGameWindowAsync),
            nameof(PlayniteBridgeClient.SetHiddenAsync),
            nameof(PlayniteBridgeClient.UpdateCaptureSettingsAsync),
        }, clientMethods);
        var transportMethod = typeof(IPlayniteBridgeTransport).GetMethod(
            nameof(IPlayniteBridgeTransport.SendAsync))!;
        CollectionAssert.AreEqual(new[]
        {
            typeof(PlayniteBridgeCommand), typeof(string), typeof(CancellationToken),
        },
            transportMethod.GetParameters().Select(parameter => parameter.ParameterType).ToArray());
        var compatibilityPath = (string)typeof(PlayniteBridgeClient).GetField(
            nameof(PlayniteBridgeClient.CompatibilityPath),
            BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
        Assert.AreEqual("/v1/connection",
            compatibilityPath);
        var credentialTarget = (string)typeof(WindowsCredentialPlayniteTokenStore).GetField(
            nameof(WindowsCredentialPlayniteTokenStore.Target),
            BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
        Assert.AreEqual(
            "WidgetRail/PlayniteLibrary/PlayniteBridge/v1/widgetrail.samples.playnite-library",
            credentialTarget);
        foreach (var prohibited in new[]
                 {
                     "eval", "delete", "rotate", "addons", "config", "install", "uninstall",
                 })
            Assert.IsFalse(compatibilityPath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Any(segment => string.Equals(
                    segment, prohibited, StringComparison.OrdinalIgnoreCase)), prohibited);
    }

    [TestMethod]
    public async Task ArtworkTransportAdmitsTheExactPublicBoundAndRejectsTheNextByte()
    {
        var maximumBytes =
            WidgetRail.WidgetProtocol.ProtocolConstants.MaximumEncodedArtworkBytes;
        using var exactContent = new ByteArrayContent(new byte[maximumBytes]);
        var exact = await PlayniteBridgeHttpTransport.ReadBoundedAsync(
            exactContent, maximumBytes, CancellationToken.None);
        Assert.AreEqual(maximumBytes, exact.Length,
            "The accepted encoded-artwork maximum must pass the bounded reader exactly.");

        using var oversizedContent = new ByteArrayContent([]);
        oversizedContent.Headers.ContentLength = maximumBytes + 1L;
        var overBudget = await Assert.ThrowsExactlyAsync<PlayniteBridgeTransportException>(
            async () => await PlayniteBridgeHttpTransport.ReadBoundedAsync(
                oversizedContent, maximumBytes, CancellationToken.None));
        Assert.IsTrue(overBudget.IsMalformed,
            "An over-budget transport body remains a closed malformed response.");
        Assert.IsTrue(overBudget.IsOverBudget,
            "The bounded reader must classify the size rejection without reading the body.");
        Assert.AreEqual("response-over-budget",
            PlayniteLibraryApplicationService.ArtworkFailureCode(overBudget));

        using var unknownExactContent = new BoundedTestContent(
            new byte[maximumBytes], declaredLength: null);
        var unknownExact = await PlayniteBridgeHttpTransport.ReadBoundedAsync(
            unknownExactContent, maximumBytes, CancellationToken.None);
        Assert.AreEqual(maximumBytes, unknownExact.Length,
            "An unknown-length response must admit the exact public bound.");

        using var unknownOversizedContent = new BoundedTestContent(
            new byte[maximumBytes + 1], declaredLength: null);
        var unknownOverBudget = await Assert.ThrowsExactlyAsync<PlayniteBridgeTransportException>(
            async () => await PlayniteBridgeHttpTransport.ReadBoundedAsync(
                unknownOversizedContent, maximumBytes, CancellationToken.None));
        Assert.IsTrue(unknownOverBudget.IsOverBudget,
            "Unknown-length input must stop after the first byte beyond the bound.");

        using var truncatedContent = new BoundedTestContent(
            new byte[15], declaredLength: 16);
        var truncated = await Assert.ThrowsExactlyAsync<PlayniteBridgeTransportException>(
            async () => await PlayniteBridgeHttpTransport.ReadBoundedAsync(
                truncatedContent, maximumBytes, CancellationToken.None));
        Assert.IsTrue(truncated.IsMalformed,
            "A truncated declared body must fail as malformed input.");
        Assert.IsFalse(truncated.IsOverBudget,
            "A truncated body is not an over-budget response.");

        using var trailingContent = new BoundedTestContent(
            new byte[17], declaredLength: 16);
        var trailing = await Assert.ThrowsExactlyAsync<PlayniteBridgeTransportException>(
            async () => await PlayniteBridgeHttpTransport.ReadBoundedAsync(
                trailingContent, maximumBytes, CancellationToken.None));
        Assert.IsTrue(trailing.IsMalformed,
            "Bytes after the declared response length must fail closed.");

        using var cancellableContent = new BoundedTestContent(
            new byte[64], declaredLength: null);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await PlayniteBridgeHttpTransport.ReadBoundedAsync(
                cancellableContent, maximumBytes, cancelled.Token));
    }

    [TestMethod]
    public async Task ArtworkClassificationUsesEncodedBytesInsteadOfExtensionDerivedHeaders()
    {
        var credentials = new FakeCredentialStore { Secret = "fake-playnite-token-one" };
        var transport = new FakeTransport();
        using var client = new PlayniteBridgeClient(transport, credentials);

        var png = new byte[24];
        new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(png, 0);
        transport.Response = new(200, png, "image/jpeg");
        var pngResult = await client.ResolveArtworkAsync("00000000-0000-0000-0000-000000000001",
            PlayniteBridgeArtworkKind.Cover, CancellationToken.None);
        Assert.IsNotNull(pngResult.Artwork);
        Assert.AreEqual(WidgetArtworkContentType.Png, pngResult.Artwork.ContentType);
        CollectionAssert.AreEqual(png, pngResult.Artwork.Bytes.ToArray());

        var jpeg = new byte[] { 0xff, 0xd8, 0xff, 0xd9 };
        transport.Response = new(200, jpeg, "image/png");
        var jpegResult = await client.ResolveArtworkAsync("00000000-0000-0000-0000-000000000002",
            PlayniteBridgeArtworkKind.Cover, CancellationToken.None);
        Assert.IsNotNull(jpegResult.Artwork);
        Assert.AreEqual(WidgetArtworkContentType.Jpeg, jpegResult.Artwork.ContentType);
        CollectionAssert.AreEqual(jpeg, jpegResult.Artwork.Bytes.ToArray());

        var webp = Convert.FromBase64String(
            "UklGRh4AAABXRUJQVlA4TBEAAAAvAQAAAAdQmWZ0qf+BiOh/AAA=");
        transport.Response = new(200, webp, "image/jpeg");
        var webpResult = await client.ResolveArtworkAsync("00000000-0000-0000-0000-000000000003",
            PlayniteBridgeArtworkKind.Cover, CancellationToken.None);
        Assert.IsNotNull(webpResult.Artwork);
        Assert.AreEqual(WidgetArtworkContentType.WebP, webpResult.Artwork.ContentType);
        CollectionAssert.AreEqual(webp, webpResult.Artwork.Bytes.ToArray());

        var malformedWebp = webp.ToArray();
        malformedWebp[4]++;
        transport.Response = new(200, malformedWebp, "image/webp");
        var malformedResult = await client.ResolveArtworkAsync(
            "00000000-0000-0000-0000-000000000004",
            PlayniteBridgeArtworkKind.Cover, CancellationToken.None);
        Assert.IsNull(malformedResult.Artwork);
        Assert.AreEqual("unsupported-encoded-artwork", malformedResult.Code);
    }

    [TestMethod]
    public void ManifestLimitsOptionalAccessToCaptureWindowSwitchAndDiscordActivityWithoutCredentials()
    {
        var root = RepositoryRoot();
        var manifestPath = Path.Combine(root, "samples", "PlayniteLibraryWidget", "manifest.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var value = manifest.RootElement;
        Assert.IsTrue(value.GetProperty("pinningSupported").GetBoolean(), "The authored progress layout requires package pin admission.");
        Assert.IsFalse(value.TryGetProperty("notificationCategories", out _), "PlayniteAchievements owns unlock notifications.");
        Assert.AreEqual(0, value.GetProperty("permissions").GetArrayLength());
        CollectionAssert.AreEquivalent(new[]
        {
            "media.capture-library.read.v1", "media.capture-library.manage.v1", "system.apps.windows.switch.v1",
            "widgets.summary.read.v1:widgetrail.samples.discord-controls"
        },
            value.GetProperty("optionalPermissions").EnumerateArray().Select(item=>item.GetString()).ToArray());
        Assert.IsTrue(Version.TryParse(value.GetProperty("version").GetString(), out _),
            "The package must declare a valid version; its patch number is not a trust boundary.");
        var presentation = value.GetProperty("presentation");
        Assert.AreEqual("play", presentation.GetProperty("icon").GetString());
        var packageIcon = presentation.GetProperty("packageIcon");
        Assert.AreEqual("playnite-library.mark", packageIcon.GetProperty("assetId").GetString());
        Assert.AreEqual("originalColor", packageIcon.GetProperty("colorMode").GetString());
        Assert.AreEqual("assets/icons/playnite-library.svg",
            value.GetProperty("iconAssets").GetProperty("playnite-library.mark")
                .GetProperty("path").GetString());
        var manifestText = File.ReadAllText(manifestPath);
        Assert.IsFalse(manifestText.Contains("Bearer", StringComparison.OrdinalIgnoreCase));
        // The public schema declares a token field. Only that exact schema may contain it.
        var manifestFields = JsonNode.Parse(manifestText)!.AsObject();
        var contract = WidgetIntentContracts.SummaryActionV2;
        var action = manifestFields["intents"]!["requests"]!.AsArray().Single(request =>
            request!["id"]!.GetValue<string>() == contract.Id && request["version"]!.GetValue<int>() == contract.Version)!.AsObject();
        Assert.IsTrue(JsonNode.DeepEquals(action["payloadSchema"], JsonNode.Parse(contract.PayloadSchema.GetRawText())));
        action.Remove("payloadSchema");
        Assert.IsFalse(manifestFields.ToJsonString().Contains("token", StringComparison.OrdinalIgnoreCase));

        var clientSource = File.ReadAllText(Path.Combine(root, "samples",
            "PlayniteLibraryWidget", "PlayniteBridgeClient.cs"));
        Assert.IsFalse(clientSource.Contains("Environment.", StringComparison.Ordinal));
        Assert.IsFalse(clientSource.Contains("/api/eval", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(clientSource.Contains("/api/auth/rotate", StringComparison.OrdinalIgnoreCase));
        var sampleRoot = Path.Combine(root, "samples", "PlayniteLibraryWidget");
        foreach (var sourcePath in Directory.EnumerateFiles(
                     sampleRoot, "*", SearchOption.AllDirectories).Where(path =>
                     new[] { ".cs", ".csproj", ".json", ".md", ".ps1", ".wrss" }
                     .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) &&
                     !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                         StringComparison.OrdinalIgnoreCase) &&
                     !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                         StringComparison.OrdinalIgnoreCase)))
            Assert.IsFalse(File.ReadAllText(sourcePath).Contains(
                    "127.0.0.1:19821", StringComparison.Ordinal),
                Path.GetRelativePath(root, sourcePath));

        var packagePath = Path.Combine(root, "artifacts", "community-addons",
            "playnite-library", $"{value.GetProperty("id").GetString()}-" +
                                $"{value.GetProperty("version").GetString()}.wrwidget");
        Assert.IsTrue(File.Exists(packagePath), "The validated package artifact is missing.");
        using var archive = ZipFile.OpenRead(packagePath);
        var bridgeBytes = ReadEntry(archive, "payload/integration/WidgetRail.Playnite.pext");
        using var bundleMetadata = JsonDocument.Parse(ReadEntry(archive, "payload/integration/integration-package.json"));
        Assert.AreEqual(bundleMetadata.RootElement.GetProperty("sha256").GetString(),
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bridgeBytes)));
        using var bridgeStream = new MemoryStream(bridgeBytes);
        Assert.AreEqual(PlayniteSetupPackage.Version, bundleMetadata.RootElement.GetProperty("version").GetString());
        using var bridgeArchive = new ZipArchive(bridgeStream, ZipArchiveMode.Read);
        CollectionAssert.AreEquivalent(PlayniteSetupPackage.Files,
            bridgeArchive.Entries.Select(entry => entry.FullName).ToArray());
        Assert.AreEqual(bundleMetadata.RootElement.GetProperty("dllSha256").GetString(),
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ReadEntry(bridgeArchive, "WidgetRail.Playnite.dll"))));
        Assert.IsTrue(ReadEntry(bridgeArchive, "LICENSE").Length > 0);
        foreach (var entry in bridgeArchive.Entries)
            AssertNoLegacyExecution(ReadEntry(bridgeArchive, entry.FullName), entry.FullName);
        var stylePath = Path.Combine(root, "samples", "PlayniteLibraryWidget",
            "styles", "default.wrss");
        CollectionAssert.AreEqual(File.ReadAllBytes(manifestPath),
            ReadEntry(archive, "manifest.json"));
        CollectionAssert.AreEqual(File.ReadAllBytes(manifestPath),
            ReadEntry(archive, "payload/manifest.json"));
        CollectionAssert.AreEqual(File.ReadAllBytes(stylePath),
            ReadEntry(archive, "styles/default.wrss"));
        CollectionAssert.AreEqual(File.ReadAllBytes(stylePath),
            ReadEntry(archive, "payload/styles/default.wrss"));
        var iconPath = Path.Combine(root, "samples", "PlayniteLibraryWidget",
            "assets", "icons", "playnite-library.svg");
        CollectionAssert.AreEqual(File.ReadAllBytes(iconPath),
            ReadEntry(archive, "assets/icons/playnite-library.svg"));
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(root, "artifacts",
                "community-addons", "playnite-library", "application-publish",
                "PlayniteLibraryWidget.dll")),
            ReadEntry(archive, "payload/PlayniteLibraryWidget.dll"),
            "The sealed managed widget payload must be the exact corrected build output.");
        foreach (var entry in archive.Entries.Where(item => item.Length != 0))
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            AssertNoLegacyExecution(buffer.ToArray(), entry.FullName);
        }
    }

    private static void AssertNoLegacyExecution(byte[] bytes, string entry)
    {
        foreach (var forbidden in new[] { "api/eval", "api/auth/rotate", "CSharpCodeProvider", "fake-playnite-token" })
        {
            // Microsoft's System.Management and its CodeDom dependency carry this type.
            // They support WMI setup discovery; we do not invoke their code generator.
            // Keep checking every other assembly,
            // including our entire nested plugin, and all endpoint/token markers.
            if (forbidden == "CSharpCodeProvider" &&
                entry is "payload/System.CodeDom.dll" or "payload/System.Management.dll")
                continue;
            Assert.IsTrue(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(forbidden)) < 0, entry + ": " + forbidden);
            Assert.IsTrue(bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(forbidden)) < 0, entry + ": UTF-16 " + forbidden);
        }
    }

    private static byte[] ReadEntry(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path);
        Assert.IsNotNull(entry, $"Package entry {path} is missing.");
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static string RepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null &&
               !(File.Exists(Path.Combine(current.FullName, "README.md")) &&
                 File.Exists(Path.Combine(current.FullName, "docs", "README.md")) &&
                 File.Exists(Path.Combine(current.FullName, "global.json"))))
            current = current.Parent;
        return current?.FullName ?? throw new InvalidOperationException(
            "Repository root is unavailable.");
    }

    private sealed class FakeCredentialStore : IPlayniteCredentialStore
    {
        internal string? Secret { get; set; }
        internal int SaveCalls { get; private set; }
        internal int DeleteCalls { get; private set; }

        public ValueTask<string?> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Secret);
        }

        public ValueTask SaveAsync(string token, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Secret = token;
            SaveCalls++;
            return ValueTask.CompletedTask;
        }

        public ValueTask DeleteAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Secret = null;
            DeleteCalls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeTransport : IPlayniteBridgeTransport
    {
        internal PlayniteBridgeResponse Response { get; set; } = new(503, "{}");
        internal string? ObservedBearer { get; private set; }
        internal PlayniteBridgeCommand? ObservedCommand { get; private set; }
        internal int Calls { get; private set; }
        internal bool WaitForCancellation { get; set; }

        public async ValueTask<PlayniteBridgeResponse> SendAsync(
            PlayniteBridgeCommand command,
            string bearerToken,
            CancellationToken cancellationToken)
        {
            ObservedCommand = command;
            ObservedBearer = bearerToken;
            Calls++;
            if (WaitForCancellation)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return Response;
        }

        public void Dispose() { }
    }

    private sealed class BoundedTestContent(
        byte[] bytes,
        long? declaredLength) : HttpContent
    {
        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));

        protected override bool TryComputeLength(out long length)
        {
            length = declaredLength ?? 0;
            return declaredLength.HasValue;
        }
    }
}
