using WidgetRail.Playnite;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WidgetRail.Samples.PlayniteLibrary;

namespace WidgetRail.Tests.PlayniteLibraryCommunityApplication;

[TestClass]
public sealed class PlayniteSetupTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MissingAddonOpensOnlyItsCatalogueInstallerInTheConnectedProfile(bool achievements)
    {
        using var fixture = new Fixture();
        var addon = achievements ? PlayniteOptionalAddon.Achievements : PlayniteOptionalAddon.GameActivity;
        var id = achievements ? "PlayniteAchievements" : "playnite-gameactivity-plugin";
        fixture.Platform.Running = true;
        new PlayniteLocalConnectionStore(fixture.State).Save(new(1, Guid.NewGuid().ToString("D"), Fixture.Profile,
            fixture.Program, fixture.Data));
        await fixture.Service.OpenAddonInstallerAsync(fixture.RunningInstallation, addon, default);
        var launch = fixture.Platform.AddonLaunch!;
        Assert.AreEqual(Path.Combine(fixture.Program, "Playnite.DesktopApp.exe"), launch.FileName);
        CollectionAssert.AreEqual(new[] { "--uridata", "playnite://playnite/installaddon/" + id, "--userdatadir", fixture.Data },
            launch.ArgumentList.ToArray());
        var installed = Directory.CreateDirectory(Path.Combine(fixture.Data, "Extensions", "custom-folder"));
        File.WriteAllText(Path.Combine(installed.FullName, "extension.yaml"), $"Id: {id}\nName: Optional provider\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: !achievements));
        var inspected = await fixture.Service.InspectAsync(fixture.RunningInstallation, default);
        Assert.AreEqual(PlayniteOptionalAddon.None, inspected.MissingAddons & addon);
        Assert.AreEqual(PlayniteOptionalAddon.None, inspected.UncheckedAddons & addon);
        await Assert.ThrowsExactlyAsync<PlayniteSetupException>(async () =>
            await fixture.Service.OpenAddonInstallerAsync(fixture.RunningInstallation, addon, default));
        fixture.Platform.Running = false;
        await Assert.ThrowsExactlyAsync<PlayniteSetupException>(async () =>
            await fixture.Service.OpenAddonInstallerAsync(fixture.RunningInstallation, addon, default));
        Assert.AreEqual(0, fixture.Platform.Starts + fixture.Platform.Stops);
    }
    [TestMethod]
    [DataRow("integration-package.json")]
    [DataRow("WidgetRail.Playnite.pext")]
    public async Task MissingCandidateBundleReportsWidgetPackagingFailureWithoutChangingPlaynite(string missing)
    {
        using var fixture = new Fixture();
        new PlayniteSetupDiscoveryService(fixture.Platform, fixture.State).Remember(fixture.Installation);
        fixture.Install(PlayniteSetupPackage.Version, Fixture.Replacement);
        var original = File.ReadAllBytes(fixture.Dll);
        File.Delete(Path.Combine(Path.GetDirectoryName(fixture.Package.PackagePath)!, missing));

        var found = await fixture.Service.DiscoverAsync(null, null, default);
        Assert.AreEqual(1, found.Installations.Count, "Missing widget assets must not masquerade as a missing Playnite installation.");
        var error = await Assert.ThrowsExactlyAsync<PlayniteSetupException>(async () => await fixture.Service.CheckSetupAsync(default));
        StringAssert.Contains(error.Message, "widget is missing its bundled integration files");
        Assert.AreEqual(0, fixture.Platform.Starts + fixture.Platform.Stops);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(fixture.Dll));
    }

    [TestMethod]
    [TestCategory("LivePlaynite")]
    public async Task LiveRunningPortableOffersSetupWithoutChangingEitherInstallation()
    {
        if (Environment.GetEnvironmentVariable("WRAIL_TEST_LIVE_PLAYNITE_PORTABLE") != "1")
            Assert.Inconclusive("Read-only opt-in for the running portable test copy.");
        var platform = new PlayniteSetupPlatform();
        var running = await platform.ProcessesAsync(default);
        Assert.AreEqual(1, running.Count);
        var program = Path.GetDirectoryName(running[0].Executable)!;
        Assert.IsFalse(File.Exists(Path.Combine(program, "unins000.exe")));
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WidgetRail", "community-apps", "widgetrail.samples.playnite-library");
        var service = new PlayniteSetupService(root, Environment.GetEnvironmentVariable("WRAIL_TEST_PLAYNITE_SETUP_BUNDLE")!, platform);
        var offer = await service.CheckSetupAsync(default);
        Assert.IsTrue(offer.NeedsAttention);
        Assert.IsNotNull(offer.Plan);
        Assert.AreEqual(program, offer.Plan.Installation.ProgramDirectory);
        Assert.AreEqual(program, offer.Plan.Installation.DataDirectory);
        Assert.IsTrue(offer.Plan.Installation.Running);
        Assert.AreEqual(PlayniteSetupAction.Install, offer.Plan.Action);
        Assert.AreEqual(running[0].Id, (await platform.ProcessesAsync(default)).Single().Id);
    }

    [TestMethod]
    [DataRow(false, false, false, "Ready", false, "Install", true)]
    [DataRow(true, false, false, "Ready", false, "Install", true)]
    [DataRow(false, true, false, "Ready", false, "Start", true)]
    [DataRow(true, true, true, "Ready", false, "Enable", true)]
    [DataRow(true, true, false, "Ready", false, "Connect", true)]
    [DataRow(true, true, false, "Ready", true, "Connect", false)]
    [DataRow(true, true, false, "Offline", true, "Restart", true)]
    [DataRow(true, true, false, "Authentication", true, "Manual", true)]
    [DataRow(true, true, false, "WrongProfile", true, "Manual", true)]
    [DataRow(true, true, false, "Incompatible", true, "Manual", true)]
    public async Task SetupDecisionMatrix(bool running, bool installed, bool disabled, string health, bool savedToken, string action, bool attention)
    {
        using var fixture = new Fixture();
        new PlayniteSetupDiscoveryService(fixture.Platform, fixture.State).Remember(fixture.Installation);
        fixture.Platform.Running = running;
        if (installed) fixture.Install(PlayniteSetupPackage.Version, Fixture.Replacement);
        if (disabled) PlayniteSetupFiles.WriteObject(fixture.MainConfig, new() { ["DisabledPlugins"] = new JsonArray(PlayniteSetupFiles.ExtensionId) });
        fixture.Connection.Status = Enum.Parse<PlayniteSetupConnectionKind>(health);
        fixture.Credentials.Value = savedToken ? Fixture.Token : null;
        if (savedToken) new PlayniteLocalConnectionStore(fixture.State).Save(new(1, Guid.NewGuid().ToString("D"), Fixture.Profile, fixture.Program, fixture.Data));
        var offer = await fixture.Service.CheckSetupAsync(default);
        Assert.AreEqual(attention, offer.NeedsAttention);
        Assert.AreEqual(Enum.Parse<PlayniteSetupAction>(action), offer.Plan!.Action);
        Assert.AreEqual(0, fixture.Connection.LibraryChecks, "Opening the widget must not fetch the entire library.");
        Assert.AreEqual(savedToken ? Fixture.Token : null, fixture.Credentials.Value);
        Assert.AreEqual(0, fixture.Platform.Starts + fixture.Platform.Stops, "Inspection cannot mutate runtime state.");
    }

    [TestMethod]
    public async Task RunningPortableTakesPrecedenceOverRememberedStoppedCopy()
    {
        using var fixture = new Fixture();
        var other = fixture.CreateProgram("other");
        new PlayniteSetupDiscoveryService(fixture.Platform, fixture.State).Remember(
            PlayniteSetupDiscoveryService.Candidate(other, other, false, false));
        fixture.Platform.Folders = [fixture.Program, other];
        fixture.Platform.Running = true;
        var offer = await fixture.Service.CheckSetupAsync(default);
        Assert.AreEqual(2, offer.Discovery.Installations.Count);
        Assert.AreEqual(fixture.Program, offer.Plan!.Installation.ProgramDirectory);
        Assert.AreEqual(fixture.Data, offer.Plan.Installation.DataDirectory);
        Assert.AreEqual(PlayniteSetupAction.Install, offer.Plan.Action);
        Assert.AreEqual(0, fixture.Platform.Stops);
    }

    [TestMethod]
    public async Task UndiscoveredOrAmbiguousProcessesRequireSelectionWithoutSideEffects()
    {
        using var fixture = new Fixture();
        fixture.Platform.Folders = [];
        var missing = await fixture.Service.CheckSetupAsync(default);
        Assert.IsTrue(missing.NeedsAttention);
        Assert.IsNull(missing.Plan);
        fixture.Platform.Running = true;
        fixture.Platform.HideArguments = true;
        var unreadable = await fixture.Service.CheckSetupAsync(default);
        Assert.IsTrue(unreadable.NeedsAttention);
        Assert.IsNull(unreadable.Plan);
        var second = fixture.CreateProgram("second");
        fixture.Platform.ProcessOverride = [
            new(1, Path.Combine(fixture.Program, "Playnite.DesktopApp.exe"), $"\"Playnite.DesktopApp.exe\" --userdatadir \"{fixture.Data}\"", false),
            new(2, Path.Combine(second, "Playnite.DesktopApp.exe"), $"\"{Path.Combine(second, "Playnite.DesktopApp.exe")}\"", false),
        ];
        var ambiguous = await fixture.Service.CheckSetupAsync(default);
        Assert.IsTrue(ambiguous.NeedsAttention);
        Assert.IsNull(ambiguous.Plan);
        Assert.AreEqual(2, ambiguous.Discovery.Installations.Count);
        Assert.AreEqual(0, fixture.Platform.Starts + fixture.Platform.Stops);
    }

    [TestMethod]
    [TestCategory("LivePlaynite")]
    public async Task LiveStoppedDiscoveryFindsRememberedInstallationWithoutStartingIt()
    {
        if (Environment.GetEnvironmentVariable("WRAIL_TEST_LIVE_PLAYNITE_STOPPED") != "1")
            Assert.Inconclusive("Explicit opt-in required for read-only stopped installation discovery.");
        var platform = new PlayniteSetupPlatform();
        Assert.AreEqual(0, (await platform.ProcessesAsync(default)).Count, "Playnite must already be stopped.");
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WidgetRail", "community-apps", "widgetrail.samples.playnite-library");
        var service = new PlayniteSetupService(root, Environment.GetEnvironmentVariable("WRAIL_TEST_PLAYNITE_SETUP_BUNDLE")!, platform);
        var found = await service.DiscoverAsync(null, null, default);
        Assert.AreEqual(1, found.Installations.Count, found.Message);
        Assert.IsNull(found.Message);
        Assert.IsNotNull((await service.CheckSetupAsync(default)).Plan);
        Assert.AreEqual(0, (await platform.ProcessesAsync(default)).Count);
    }

    [TestMethod]
    [TestCategory("LivePlaynite")]
    public async Task LiveGuidedSetupReusesHealthyIntegrationWithoutRestart()
    {
        if (Environment.GetEnvironmentVariable("WRAIL_TEST_LIVE_PLAYNITE_SETUP") != "1")
            Assert.Inconclusive("Explicit opt-in required; validates the current local integration without changing it.");
        var bundle = Environment.GetEnvironmentVariable("WRAIL_TEST_PLAYNITE_SETUP_BUNDLE");
        Assert.IsFalse(string.IsNullOrEmpty(bundle));
        var temporary = Path.Combine(Path.GetTempPath(), "WidgetRail.Setup.Live", Guid.NewGuid().ToString("N"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var platform = new PlayniteSetupPlatform();
            var before = await platform.ProcessesAsync(timeout.Token);
            Assert.AreEqual(1, before.Count, "This check requires one running Playnite installation.");
            var credentials = new FakeCredentials();
            var service = new PlayniteSetupService(temporary, bundle!, platform, credentials: credentials);
            var found = await service.DiscoverAsync(null, null, timeout.Token);
            var current = found.Installations.Single(item => item.Running);
            var plan = await service.InspectAsync(current, timeout.Token);
            Assert.AreEqual(PlayniteSetupAction.Connect, plan.Action, plan.Message);
            var result = await service.ApplyAsync(plan, _ => { }, timeout.Token);
            Assert.IsTrue(result.Connected, result.Message);
            Assert.IsFalse(string.IsNullOrEmpty(credentials.Value));
            var after = await platform.ProcessesAsync(timeout.Token);
            Assert.AreEqual(before[0].Id, after.Single().Id, "Reusing a working integration must not restart Playnite.");
        }
        finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
    }
    [TestMethod]
    public async Task DiscoveryUsesQuotedRunningProfileInsteadOfGuessingPortableDefault()
    {
        using var fixture = new Fixture();
        fixture.Platform.Running = true;
        var found = await fixture.Service.DiscoverAsync(null, null, default);
        Assert.AreEqual(1, found.Installations.Count);
        Assert.AreEqual(fixture.Data, found.Installations[0].DataDirectory);
        Assert.IsTrue(found.Installations[0].Running);
        Assert.AreEqual(fixture.Program, PlayniteSetupPlatform.DataDirectory(fixture.Program, null));
        File.WriteAllText(Path.Combine(fixture.Program, "unins000.exe"), "fixture");
        Assert.AreEqual(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Playnite"),
            PlayniteSetupPlatform.DataDirectory(fixture.Program, null));
    }

    [TestMethod]
    public async Task HiddenStartPreservesCustomProfileAndNormalLibraryUpdates()
    {
        using var fixture = new Fixture();
        fixture.Install("0.9.0", Fixture.Original);
        var info = PlayniteSetupPlatform.LaunchInfo(fixture.Installation);
        CollectionAssert.AreEqual(new[] { "--startclosedtotray", "--hidesplashscreen", "--userdatadir", fixture.Data }, info.ArgumentList.ToArray());
        var fullscreen = PlayniteSetupPlatform.LaunchInfo(fixture.Installation with { Fullscreen = true });
        Assert.AreEqual(Path.Combine(fixture.Program, "Playnite.DesktopApp.exe"), fullscreen.FileName,
            "Launch the Desktop executable; Playnite retains ownership of its startup preferences.");
        CollectionAssert.AreEqual(info.ArgumentList.ToArray(), fullscreen.ArgumentList.ToArray());
        Assert.IsFalse(info.UseShellExecute);
        var result = await fixture.Service.StartAsync(fixture.Installation, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        Assert.AreEqual(1, fixture.Platform.Starts);
        Assert.AreEqual(0, fixture.Platform.Stops);
        CollectionAssert.AreEqual(Fixture.Original, File.ReadAllBytes(fixture.Dll));
    }

    [TestMethod]
    public async Task MissingRememberedProfileDoesNotFallBackOrStartAFreshLibrary()
    {
        using var fixture = new Fixture();
        new PlayniteSetupDiscoveryService(fixture.Platform, fixture.State).Remember(fixture.Installation);
        var selected = fixture.Installation;
        var moved = Path.Combine(fixture.Root, "moved profile");
        Directory.Move(fixture.Data, moved);
        var found = await fixture.Service.DiscoverAsync(null, null, default);
        Assert.AreEqual(0, found.Installations.Count);
        StringAssert.Contains(found.Message!, "saved Playnite data folder");
        Assert.IsNull((await fixture.Service.CheckSetupAsync(default)).Plan);
        var result = await fixture.Service.StartAsync(selected, _ => { }, default);
        Assert.IsFalse(result.Connected);
        Assert.AreEqual(0, fixture.Platform.Starts);
        Assert.IsFalse(Directory.Exists(fixture.Data));
    }

    [TestMethod]
    public async Task FreshSetupDeploysBundleAndConnectsWithoutCopyingToken()
    {
        using var fixture = new Fixture();
        Assert.IsNotNull((await fixture.Service.CheckSetupAsync(default)).Plan,
            "A missing Bridge must still offer setup for the detected stopped installation.");
        var plan = await fixture.Service.InspectAsync(fixture.Installation, default);
        Assert.AreEqual(PlayniteSetupAction.Install, plan.Action);
        var result = await fixture.Service.ApplyAsync(plan, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        Assert.AreEqual(Fixture.Token, fixture.Credentials.Value);
        Assert.AreEqual(PlayniteSetupPackage.Version, PlayniteSetupFiles.ReadManifest(Path.Combine(fixture.Extension, "extension.yaml"))["Version"]);
        Assert.IsTrue(PlayniteSetupFiles.ReadObject(fixture.PluginConfig)["Enabled"]!.GetValue<bool>());
        Assert.IsNull(PlayniteSetupFiles.ReadObject(fixture.PluginConfig)["NetworkPromptDismissed"]);
        Assert.AreEqual(1, fixture.Connection.Reads);
        Assert.IsTrue(File.Exists(Path.Combine(fixture.State, "playnite-installation.json")));
        Assert.IsFalse(Directory.Exists(Path.Combine(fixture.Extension, "previous")));
    }

    [TestMethod]
    public async Task SameVersionRebuildPreservesConnectionAndNeverReplacesFiles()
    {
        using var fixture = new Fixture();
        fixture.Install(PlayniteSetupPackage.Version, Fixture.Original);
        fixture.Platform.Running = true;
        fixture.Credentials.Value = Fixture.Token;
        new PlayniteLocalConnectionStore(fixture.State).Save(new(1, Guid.NewGuid().ToString("D"),
            Fixture.Profile, fixture.Program, fixture.Data));
        var original = PlayniteSetupPackage.InstalledDigest(fixture.Extension);
        Assert.AreNotEqual(fixture.Package.PayloadDigest, original);

        var offer = await fixture.Service.CheckSetupAsync(default);
        Assert.IsFalse(offer.NeedsAttention);
        Assert.AreEqual(PlayniteSetupAction.Connect, offer.Plan!.Action);
        Assert.AreEqual(0, fixture.Connection.LibraryChecks);
        var result = await fixture.Service.ApplyAsync(offer.Plan, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        Assert.AreEqual(0, fixture.Platform.Starts + fixture.Platform.Stops);
        Assert.AreEqual(original, PlayniteSetupPackage.InstalledDigest(fixture.Extension));
    }

    [TestMethod]
    public async Task OlderHealthyBuildGetsVersionUpdateEvenBeforeHealthCheck()
    {
        using var fixture = new Fixture();
        fixture.Install("1.3.10", Fixture.Replacement);
        fixture.Platform.Running = true;
        var plan = await fixture.Service.InspectAsync(fixture.RunningInstallation, default);
        Assert.IsTrue(plan.IsVersionUpdate);
        Assert.AreEqual("Update integration and reconnect", plan.ActionLabel);
        Assert.AreEqual(0, fixture.Connection.Reads);
        var result = await fixture.Service.ApplyAsync(plan, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        Assert.AreEqual(fixture.Package.PayloadDigest, PlayniteSetupPackage.InstalledDigest(fixture.Extension));
    }

    [TestMethod]
    [DataRow("WidgetRail.Playnite.dll")]
    [DataRow("WidgetRail.Playnite.Core.dll")]
    [DataRow("WidgetRail.Playnite.Contracts.dll")]
    [DataRow("LICENSE")]
    public async Task MissingFileOffersRepairForRecognizedCurrentBuild(string missing)
    {
        using var fixture = new Fixture();
        fixture.Install(PlayniteSetupPackage.Version, Fixture.Original);
        File.Delete(Path.Combine(fixture.Extension, missing));
        var plan = await fixture.Service.InspectAsync(fixture.Installation, default);
        Assert.AreEqual(PlayniteSetupAction.Repair, plan.Action);
        Assert.IsFalse(plan.IsVersionUpdate);
        Assert.AreEqual("Repair integration and reconnect", plan.ActionLabel);
        Assert.AreEqual(0, fixture.Platform.Starts + fixture.Platform.Stops);
        var result = await fixture.Service.ApplyAsync(plan, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        Assert.AreEqual(fixture.Package.PayloadDigest, PlayniteSetupPackage.InstalledDigest(fixture.Extension));
    }

    [TestMethod]
    [DataRow("modified")]
    [DataRow("missing-record")]
    [DataRow("broken-record")]
    [DataRow("version-mismatch")]
    [DataRow("incomplete-newer")]
    [DataRow("modified-and-missing")]
    public async Task AmbiguousOrNewerDamagedBuildIsNeverReplaced(string scenario)
    {
        using var fixture = new Fixture();
        fixture.Install(scenario == "incomplete-newer" ? "9.0.0" : PlayniteSetupPackage.Version, Fixture.Original);
        fixture.Platform.Running = true;
        var record = Path.Combine(fixture.Extension, "WidgetRail.Build.json");
        if (scenario is "modified" or "modified-and-missing") File.WriteAllBytes(fixture.Dll, [8, 9]);
        if (scenario is "modified-and-missing" or "incomplete-newer")
            File.Delete(Path.Combine(fixture.Extension, "WidgetRail.Playnite.Contracts.dll"));
        if (scenario == "missing-record") File.Delete(record);
        if (scenario == "broken-record") File.WriteAllText(record, "{");
        if (scenario == "version-mismatch")
        {
            var build = PlayniteSetupFiles.ReadObject(record);
            build["version"] = "0.1.0";
            PlayniteSetupFiles.WriteObject(record, build);
        }
        var before = PlayniteSetupPackage.InstalledDigest(fixture.Extension);
        var plan = await fixture.Service.InspectAsync(fixture.RunningInstallation, default);
        Assert.AreEqual(PlayniteSetupAction.Manual, plan.Action);
        Assert.IsFalse((await fixture.Service.ApplyAsync(plan, _ => { }, default)).Connected);
        Assert.AreEqual(0, fixture.Platform.Stops + fixture.Platform.Starts);
        Assert.AreEqual(before, PlayniteSetupPackage.InstalledDigest(fixture.Extension));
    }

    [TestMethod]
    public async Task HealthyUnknownBuildIsReusedWithoutRestartOrOverwrite()
    {
        using var fixture = new Fixture();
        fixture.Install("9.0.0", [9, 8, 7]);
        fixture.Platform.Running = true;
        var plan = await fixture.Service.InspectAsync(fixture.RunningInstallation, default);
        Assert.AreEqual(PlayniteSetupAction.Connect, plan.Action);
        var result = await fixture.Service.ApplyAsync(plan, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        Assert.AreEqual(0, fixture.Platform.Stops);
        Assert.AreEqual(0, fixture.Platform.Starts);
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, File.ReadAllBytes(fixture.Dll));
    }

    [TestMethod]
    public async Task UnknownBrokenBuildIsNeverReplaced()
    {
        using var fixture = new Fixture();
        fixture.Install("9.0.0", [9, 8, 7]);
        fixture.Platform.Running = true;
        fixture.Connection.Status = PlayniteSetupConnectionKind.Incompatible;
        var plan = await fixture.Service.InspectAsync(fixture.RunningInstallation, default);
        Assert.AreEqual(PlayniteSetupAction.Manual, plan.Action);
        Assert.IsFalse((await fixture.Service.ApplyAsync(plan, _ => { }, default)).Connected);
        Assert.AreEqual(0, fixture.Platform.Stops);
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, File.ReadAllBytes(fixture.Dll));
    }

    [TestMethod]
    public async Task OfflineRunningIntegrationOffersRestartWithoutReplacingFiles()
    {
        using var fixture = new Fixture();
        fixture.Install("9.0.0", [9, 8, 7]);
        fixture.Platform.Running = true;
        fixture.Connection.Status = PlayniteSetupConnectionKind.Offline;
        var plan = await fixture.Service.InspectAsync(fixture.RunningInstallation, default);
        Assert.AreEqual(PlayniteSetupAction.Restart, plan.Action);
        fixture.Platform.OnStart = () => fixture.Connection.Status = PlayniteSetupConnectionKind.Ready;
        var result = await fixture.Service.ApplyAsync(plan, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        Assert.AreEqual(1, fixture.Platform.Stops);
        Assert.AreEqual(1, fixture.Platform.Starts);
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, File.ReadAllBytes(fixture.Dll));
    }

    [TestMethod]
    public async Task EnablePreservesOtherDisabledPluginsAndBridgePreferences()
    {
        using var fixture = new Fixture();
        fixture.Install("9.0.0", [9, 8, 7]);
        PlayniteSetupFiles.WriteObject(fixture.MainConfig, new() { ["DisabledPlugins"] = new JsonArray("other", "PlayniteBridge_f47ac10b", PlayniteSetupFiles.ExtensionId), ["OtherSetting"] = 17 });
        File.WriteAllText(fixture.PluginConfig, "{\"SyncEnabled\":true,\"Custom\":\"keep\"}");
        var plan = await fixture.Service.InspectAsync(fixture.Installation, default);
        Assert.AreEqual(PlayniteSetupAction.Enable, plan.Action);
        var result = await fixture.Service.ApplyAsync(plan, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        CollectionAssert.AreEqual(new[] { "other", "PlayniteBridge_f47ac10b" }, PlayniteSetupFiles.ReadObject(fixture.MainConfig)["DisabledPlugins"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        Assert.AreEqual(17, PlayniteSetupFiles.ReadObject(fixture.MainConfig)["OtherSetting"]!.GetValue<int>());
        var settings = PlayniteSetupFiles.ReadObject(fixture.PluginConfig);
        Assert.IsTrue(settings["SyncEnabled"]!.GetValue<bool>());
        Assert.AreEqual("keep", settings["Custom"]!.GetValue<string>());
        CollectionAssert.AreEqual(new byte[] { 9, 8, 7 }, File.ReadAllBytes(fixture.Dll));
    }

    [TestMethod]
    public async Task FailedVerificationRestoresFilesSettingsAndPreviousCredential()
    {
        using var fixture = new Fixture();
        fixture.Install("0.9.0", Fixture.Original);
        fixture.Platform.Running = true;
        fixture.Connection.Status = PlayniteSetupConnectionKind.Incompatible;
        fixture.Credentials.Value = "pb_previous";
        File.WriteAllText(fixture.MainConfig, "{\"DisabledPlugins\":[\"other\"],\"OtherSetting\":17}");
        File.WriteAllText(fixture.PluginConfig, "{\"Custom\":\"unchanged\"}");
        var mainBefore = File.ReadAllBytes(fixture.MainConfig);
        var pluginBefore = File.ReadAllBytes(fixture.PluginConfig);
        var plan = await fixture.Service.InspectAsync(fixture.RunningInstallation, default);
        Assert.AreEqual(PlayniteSetupAction.Repair, plan.Action);
        var result = await fixture.Service.ApplyAsync(plan, _ => { }, default);
        Assert.IsFalse(result.Connected);
        StringAssert.Contains(result.Message, "restored");
        CollectionAssert.AreEqual(Fixture.Original, File.ReadAllBytes(fixture.Dll));
        CollectionAssert.AreEqual(mainBefore, File.ReadAllBytes(fixture.MainConfig));
        CollectionAssert.AreEqual(pluginBefore, File.ReadAllBytes(fixture.PluginConfig));
        Assert.AreEqual("pb_previous", fixture.Credentials.Value);
        Assert.IsTrue(fixture.Platform.Running);
    }

    [TestMethod]
    public async Task StalePlanAndShutdownFailureDoNotChangeInstalledFiles()
    {
        using var fixture = new Fixture();
        fixture.Install("0.9.0", Fixture.Original);
        var plan = await fixture.Service.InspectAsync(fixture.Installation, default);
        File.WriteAllBytes(fixture.Dll, [7, 7]);
        Assert.IsFalse((await fixture.Service.ApplyAsync(plan, _ => { }, default)).Connected);
        Assert.AreEqual(0, fixture.Platform.Stops);
        CollectionAssert.AreEqual(new byte[] { 7, 7 }, File.ReadAllBytes(fixture.Dll));
        File.WriteAllBytes(fixture.Dll, Fixture.Original);
        fixture.Platform.RefuseShutdown = true;
        Assert.IsFalse((await fixture.Service.ApplyAsync(plan, _ => { }, default)).Connected);
        CollectionAssert.AreEqual(Fixture.Original, File.ReadAllBytes(fixture.Dll));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedDeploymentCanRecoverBeforeOrAfterCommit(bool committed)
    {
        using var fixture = new Fixture();
        fixture.Install("0.9.0", Fixture.Original);
        var deployment = new PlayniteSetupDeployment(fixture.Installation, fixture.Extension, fixture.Package);
        deployment.Prepare(true);
        if (committed) deployment.Commit();
        var plan = await fixture.Service.InspectAsync(fixture.Installation, default);
        Assert.AreEqual("Finish interrupted setup", plan.Title);
        var result = await fixture.Service.ApplyAsync(plan, _ => { }, default);
        Assert.IsTrue(result.Connected, result.Message);
        Assert.IsFalse(deployment.NeedsRecovery);
        CollectionAssert.AreEqual(Fixture.Replacement, File.ReadAllBytes(fixture.Dll));
    }

    [TestMethod]
    public async Task MultipleInstallationsAndUnavailableArgumentsAreNotGuessed()
    {
        using var fixture = new Fixture();
        var second = fixture.CreateProgram("second");
        fixture.Platform.Folders = [fixture.Program, second];
        var discovery = await fixture.Service.DiscoverAsync(null, null, default);
        Assert.AreEqual(2, discovery.Installations.Count);
        Assert.IsNull((await fixture.Service.CheckSetupAsync(default)).Plan);
        fixture.Platform.Folders = [fixture.Program];
        fixture.Platform.Running = true;
        fixture.Platform.HideArguments = true;
        discovery = await fixture.Service.DiscoverAsync(null, null, default);
        Assert.AreEqual(0, discovery.Installations.Count);
        StringAssert.Contains(discovery.Message!, "could not be determined");
    }

    [TestMethod]
    public async Task TamperedBundleAndDuplicateIntegrationsStopBeforeMutation()
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.Package.PackagePath, "changed");
        await Assert.ThrowsAsync<PlayniteSetupException>(async () => await fixture.Service.InspectAsync(fixture.Installation, default));
        Assert.AreEqual(0, fixture.Platform.Stops);
        fixture.Install("9.0.0", [9]);
        var duplicate = Path.Combine(fixture.Data, "Extensions", "duplicate");
        Directory.CreateDirectory(duplicate);
        File.Copy(Path.Combine(fixture.Extension, "extension.yaml"), Path.Combine(duplicate, "extension.yaml"));
        await Assert.ThrowsAsync<PlayniteSetupException>(async () => await fixture.Service.InspectAsync(fixture.Installation, default));
        Assert.AreEqual(0, fixture.Platform.Stops);
    }

    [TestMethod]
    public void RollbackPreservesPreferencesChangedAfterRestart()
    {
        using var fixture = new Fixture();
        fixture.Install("0.9.0", Fixture.Original);
        PlayniteSetupFiles.WriteObject(fixture.MainConfig, new() { ["DisabledPlugins"] = new JsonArray("other", PlayniteSetupFiles.ExtensionId), ["OtherSetting"] = 17 });
        PlayniteSetupFiles.WriteObject(fixture.PluginConfig, new() { ["Enabled"] = false, ["PreferredPort"] = 22000 });
        var deployment = new PlayniteSetupDeployment(fixture.Installation, fixture.Extension, fixture.Package);
        deployment.Prepare(true); deployment.Commit();
        var current = PlayniteSetupFiles.ReadObject(fixture.MainConfig);
        current["OtherSetting"] = 18; current["DisabledPlugins"]!.AsArray().Add("newly-disabled");
        PlayniteSetupFiles.WriteObject(fixture.MainConfig, current);
        var plugin = PlayniteSetupFiles.ReadObject(fixture.PluginConfig); plugin["LastSuccessfulPort"] = 22000;
        PlayniteSetupFiles.WriteObject(fixture.PluginConfig, plugin);
        deployment.Rollback();
        var after = PlayniteSetupFiles.ReadObject(fixture.MainConfig);
        Assert.AreEqual(18, after["OtherSetting"]!.GetValue<int>());
        CollectionAssert.AreEquivalent(new[] { "other", "newly-disabled", PlayniteSetupFiles.ExtensionId },
            after["DisabledPlugins"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray());
        Assert.IsFalse(PlayniteSetupFiles.ReadObject(fixture.PluginConfig)["Enabled"]!.GetValue<bool>());
        Assert.AreEqual(22000, PlayniteSetupFiles.ReadObject(fixture.PluginConfig)["LastSuccessfulPort"]!.GetValue<int>());
    }

    [TestMethod]
    public async Task FreshSetupLeavesOriginalBridgeFilesAndCredentialsUntouched()
    {
        using var fixture = new Fixture();
        var oldRoot = Path.Combine(fixture.Data, "Extensions", "PlayniteBridge_f47ac10b"); Directory.CreateDirectory(oldRoot);
        File.WriteAllText(Path.Combine(oldRoot, "extension.yaml"), "Id: PlayniteBridge_f47ac10b\nModule: PlayniteBridge.dll\nVersion: 1.5.3.1\n");
        File.WriteAllBytes(Path.Combine(oldRoot, "PlayniteBridge.dll"), Fixture.Original);
        var oldAuth = Path.Combine(fixture.Data, "ExtensionsData", "f47ac10b-58cc-4372-a567-0e02b2c3d479", "auth.json");
        PlayniteSetupFiles.WriteObject(oldAuth, new() { ["token"] = "old-bridge-fixture" });
        var authBefore = File.ReadAllBytes(oldAuth);
        var plan = await fixture.Service.InspectAsync(fixture.Installation, default);
        Assert.AreEqual(PlayniteSetupAction.Install, plan.Action);
        Assert.IsTrue((await fixture.Service.ApplyAsync(plan, _ => { }, default)).Connected);
        CollectionAssert.AreEqual(Fixture.Original, File.ReadAllBytes(Path.Combine(oldRoot, "PlayniteBridge.dll")));
        CollectionAssert.AreEqual(authBefore, File.ReadAllBytes(oldAuth));
        Assert.AreEqual(Fixture.Profile, new PlayniteLocalConnectionStore(fixture.State).Read()!.ProfileId);
    }

    private sealed class Fixture : IDisposable
    {
        internal static readonly byte[] Original = Encoding.UTF8.GetBytes("original bridge");
        internal static readonly byte[] Replacement = Encoding.UTF8.GetBytes("replacement bridge");
        internal const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        internal const string Profile = "647c4b76-71c7-4131-a17c-a0736573536d";
        internal readonly string Root = Path.Combine(Path.GetTempPath(), "WidgetRail.Setup.Tests", Guid.NewGuid().ToString("N"));
        internal string Program { get; }
        internal string Data { get; }
        internal string State => Path.Combine(Root, "state");
        internal string Extension => Path.Combine(Data, "Extensions", PlayniteSetupFiles.ExtensionId);
        internal string Dll => Path.Combine(Extension, IntegrationIdentity.ModuleName);
        internal string MainConfig => Path.Combine(Data, "config.json");
        internal string PluginConfig => Path.Combine(PlayniteSetupFiles.PluginData(Data), "config.json");
        internal FakePlatform Platform { get; }
        internal FakeConnection Connection { get; } = new();
        internal FakeCredentials Credentials { get; } = new();
        internal PlayniteSetupPackage Package { get; }
        internal PlayniteSetupService Service { get; }
        internal PlayniteSetupInstallation Installation => PlayniteSetupDiscoveryService.Candidate(Program, Data, false, false);
        internal PlayniteSetupInstallation RunningInstallation => Installation with { Running = true };
        internal Fixture()
        {
            Directory.CreateDirectory(Root);
            Program = CreateProgram("application");
            Data = Path.Combine(Root, "custom profile");
            Directory.CreateDirectory(Data);
            Platform = new(Program, Data);
            var bundle = Path.Combine(Root, "bundle");
            Directory.CreateDirectory(bundle);
            Package = new(bundle);
            var payload = Payload(PlayniteSetupPackage.Version, Replacement);
            using (var archive = ZipFile.Open(Package.PackagePath, ZipArchiveMode.Create))
                foreach (var (name, content) in payload)
                { using var stream = archive.CreateEntry(name).Open(); stream.Write(content); }
            var hashes = new JsonObject();
            foreach (var (name, content) in payload) hashes[name] = Convert.ToHexString(SHA256.HashData(content));
            PlayniteSetupFiles.WriteObject(Path.Combine(bundle, "integration-package.json"), new()
            {
                ["pluginId"] = IntegrationIdentity.PluginId, ["extensionId"] = IntegrationIdentity.ExtensionId,
                ["version"] = PlayniteSetupPackage.Version, ["sha256"] = PlayniteSetupFiles.Digest(Package.PackagePath),
                ["dllSha256"] = Convert.ToHexString(SHA256.HashData(Replacement)), ["files"] = hashes,
            });
            Service = new(State, bundle, Platform, Connection, Credentials);
        }
        internal string CreateProgram(string name)
        {
            var path = Path.Combine(Root, name);
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "Playnite.DesktopApp.exe"), "fixture");
            File.WriteAllText(Path.Combine(path, "Playnite.dll"), "fixture");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "Playnite.SDK.dll"), Path.Combine(path, "Playnite.SDK.dll"));
            return path;
        }
        internal void Install(string version, byte[] dll)
        {
            Directory.CreateDirectory(Extension);
            foreach (var (name, content) in Payload(version, dll)) File.WriteAllBytes(Path.Combine(Extension, name), content);
            Platform.CreateToken();
        }
        private static Dictionary<string, byte[]> Payload(string version, byte[] dll)
        {
            var files = new Dictionary<string, byte[]>
            {
                [IntegrationIdentity.ModuleName] = dll,
                ["WidgetRail.Playnite.Core.dll"] = Encoding.UTF8.GetBytes("fixture core"),
                ["WidgetRail.Playnite.Contracts.dll"] = Encoding.UTF8.GetBytes("fixture contracts"),
                ["extension.yaml"] = Encoding.UTF8.GetBytes($"Id: {PlayniteSetupFiles.ExtensionId}\nVersion: {version}\nModule: {IntegrationIdentity.ModuleName}\n"),
                ["LICENSE"] = Encoding.UTF8.GetBytes("Fixture license"),
            };
            var hashes = new JsonObject();
            foreach (var (name, bytes) in files.Where(item => item.Key.EndsWith(".dll"))) hashes[name] = Convert.ToHexString(SHA256.HashData(bytes));
            files["WidgetRail.Build.json"] = Encoding.UTF8.GetBytes(new JsonObject
            {
                ["pluginId"] = IntegrationIdentity.PluginId, ["extensionId"] = IntegrationIdentity.ExtensionId, ["version"] = version, ["files"] = hashes,
            }.ToJsonString());
            return files;
        }
        public void Dispose() { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }
    private sealed class FakePlatform(string program, string data) : IPlayniteSetupPlatform
    {
        internal System.Diagnostics.ProcessStartInfo? AddonLaunch;
        public ValueTask OpenAddonInstallerAsync(PlayniteSetupProcess process, PlayniteSetupInstallation installation, PlayniteOptionalAddon addon, CancellationToken token)
        {
            AddonLaunch = PlayniteSetupPlatform.AddonInstallInfo(process, installation, addon);
            return ValueTask.CompletedTask;
        }
        internal bool Running;
        internal bool HideArguments;
        internal bool RefuseShutdown;
        internal int Starts;
        internal int Stops;
        internal Action? OnStart;
        internal string[] Folders = [program];
        internal IReadOnlyList<PlayniteSetupProcess>? ProcessOverride;
        public ValueTask<IReadOnlyList<PlayniteSetupProcess>> ProcessesAsync(CancellationToken token) => ValueTask.FromResult<IReadOnlyList<PlayniteSetupProcess>>(
            ProcessOverride ?? (Running ? [new(1, Path.Combine(program, "Playnite.DesktopApp.exe"), HideArguments ? null : $"\"{Path.Combine(program, "Playnite.DesktopApp.exe")}\" --userdatadir \"{data}\"", false)] : []));
        public IEnumerable<string> InstallationFolders() => Folders;
        public ValueTask StopAsync(PlayniteSetupInstallation installation, CancellationToken token)
        { Stops++; if (RefuseShutdown) throw new PlayniteSetupException("Fixture refuses shutdown."); Running = false; return ValueTask.CompletedTask; }
        public ValueTask StartAsync(PlayniteSetupInstallation installation, CancellationToken token)
        { if (!Running) Starts++; Running = true; CreateToken(); OnStart?.Invoke(); return ValueTask.CompletedTask; }
        internal void CreateToken()
        {
            var path = Path.Combine(PlayniteSetupFiles.PluginData(data), "auth.json");
            if (!File.Exists(path)) PlayniteSetupFiles.WriteObject(path, new() { ["schemaVersion"] = 1, ["profileId"] = Fixture.Profile, ["token"] = Fixture.Token });
        }
    }
    private sealed class FakeConnection : IPlayniteSetupConnection
    {
        internal PlayniteSetupConnectionKind Status = PlayniteSetupConnectionKind.Ready;
        internal int Reads;
        internal int LibraryChecks;
        public ValueTask<PlayniteSetupConnectionKind> CheckAsync(PlayniteSetupInstallation installation, string credential, CancellationToken token, bool verifyLibrary = true)
        { Reads++; if (verifyLibrary) LibraryChecks++; return ValueTask.FromResult(Status); }
    }
    private sealed class FakeCredentials : IPlayniteCredentialStore
    {
        internal string? Value;
        public ValueTask<string?> ReadAsync(CancellationToken token) => ValueTask.FromResult(Value);
        public ValueTask SaveAsync(string value, CancellationToken token) { Value = value; return ValueTask.CompletedTask; }
        public ValueTask DeleteAsync(CancellationToken token) { Value = null; return ValueTask.CompletedTask; }
    }
}
