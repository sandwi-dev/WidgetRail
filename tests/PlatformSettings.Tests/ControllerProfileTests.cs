using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using static WidgetRail.WidgetProtocol.ControllerButton;

internal static class ControllerProfileTests
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    public static async Task Run()
    {
        var layout = ControllerLayout.Default.Assign(B, RightStick, swap: true);
        Check(layout.ChangesFrom(ControllerLayout.Default).SequenceEqual([B, RightStick]) &&
              layout.MissingOutputs().Length == 0, "Swap lost a button");
        var output = layout.Compile();
        Check(output[13] == 0x80 && output[7] == 0x2000 && output[4] == 0x10 && output[5] == 0x20,
            "Map does not preserve reservations");
        Check(layout.Assign(A, null).Compile()[12] == 0, "Disabled unexpectedly mapped");
        var shared = ControllerLayout.Default.Assign(B, RightStick);
        Check(shared.SourcesFor(RightStick).Length == 2 && shared.MissingOutputs().SequenceEqual([B]),
            "Shared assignment must disclose missing B");
        foreach (var reserved in new[] { View, Menu, LeftTrigger, RightTrigger })
        {
            try { layout.Assign(A, reserved); throw new Exception("Invalid output accepted"); }
            catch (ArgumentException) { }
            try { layout.Assign(reserved, A); throw new Exception("Reserved source mapped"); }
            catch (ArgumentException) { }
        }

        var root = Directory.CreateTempSubdirectory("widgetrail-layouts-");
        try
        {
            var paths = new PlatformSettingsPaths(root.FullName);
            var store = new ControllerProfileStore(paths);
            var app = new ControllerApplication(new string('A', 64), "Avowed");
            var rails = new RailPreferencesStore(paths);
            Check((await rails.LoadAsync()).CenterSelection, "New docks should center the selection");
            var custom = new RailPreferences { Style = "Solid", Size = 48, CenterSelection = false,
                StaticIcons = ["youtube"], Magnification = 30, Dividers = ["spotify"] }
                .Assign("youtube", "Music").Assign("spotify", "Music").Assign("power", "Tools");
            await rails.SaveAsync(custom);
            var readRail = await new RailPreferencesStore(paths).LoadAsync();
            Check(!readRail.CenterSelection && readRail.Size == 48 && readRail.StaticIcons.Single() == "youtube",
                "Dock lost centering opt-out, icon size or live icon override");
            Check(readRail.FolderFor("spotify")!.Members.SequenceEqual(["youtube", "spotify"]) &&
                readRail.Dividers.Single() == "spotify" && readRail.Magnification == 30, "Lost rail customization");
            var moved = readRail.Assign("spotify", "Tools").Assign("power", null);
            Check(moved.FolderFor("spotify")!.Name == "Tools" && moved.FolderFor("youtube")!.Members.Length == 1 &&
                moved.FolderFor("power") == null, "Moving a group member affected another widget");
            try { await rails.SaveAsync(custom with { Gap = -1 }); throw new Exception("Invalid spacing accepted"); }
            catch (PlatformSettingsException) { }
            try { custom.Assign("youtube", "tools"); throw new Exception("Duplicate folder name accepted"); }
            catch (PlatformSettingsException) { }
            Check((await rails.LoadAsync()).Style == "Solid", "Invalid write replaced valid layout");
            var keyboard = new GameKeyboardPreferences(paths);
            var otherApp = new string('B', 64);
            Check(await keyboard.GetAsync(app.Key) is null, "No opt-in should be the default");
            await Task.WhenAll(keyboard.SetAsync(app.Key, "live"), keyboard.SetAsync(otherApp, "scan"));
            Check(await new GameKeyboardPreferences(paths).GetAsync(app.Key) == "live" &&
                await keyboard.GetAsync(otherApp) == "scan", "Lost per-app choice across restart");
            await keyboard.SetAsync(app.Key, "draft");
            Check(await keyboard.GetAsync(app.Key) == "draft", "Mode change not persisted");
            await keyboard.SetAsync(app.Key, null);
            Check(await keyboard.GetAsync(app.Key) is null && await keyboard.GetAsync(otherApp) == "scan",
                "Forgetting one app affected another");
            try { await keyboard.SetAsync("Avowed", "live"); throw new Exception("Accepted display name"); }
            catch (ArgumentException) { }
            try { await keyboard.SetAsync(app.Key, "other"); throw new Exception("Accepted unknown mode"); }
            catch (ArgumentException) { }
            await keyboard.ResetAsync();
            Check(await keyboard.GetAsync(otherApp) is null, "Reset left a saved preference");
            var first = new ControllerProfile(Guid.NewGuid(), "Swap", layout, app);
            var second = new ControllerProfile(Guid.NewGuid(), "Manual", shared, app, false);
            var saved = await store.SaveAsync(Guid.Empty, first);
            saved = await store.SaveAsync(saved.Revision, second);
            var loaded = await new ControllerProfileStore(paths).LoadAsync();
            Check(loaded.AutomaticFor(app.Key)?.Id == first.Id && loaded.AutomaticFor(null) is null &&
                loaded.AutomaticFor(new string('B',64)) is null && loaded.Items[0].Layout.Compile().SequenceEqual(output),
                "Per-application activation did not round-trip");
            async Task Reject(Task operation, string code)
            {
                try { await operation; throw new Exception("Expected " + code); }
                catch (PlatformSettingsException error) when (error.Code == code) { }
            }
            await Reject(store.SaveAsync(saved.Revision, second with { Automatic = true }), "controller_activation_conflict");
            await Reject(store.SaveAsync(saved.Revision, first with { Name = "Default" }), "controller_name_conflict");
            var next = await store.SaveAsync(saved.Revision, second with { Automatic = true }, first.Id);
            Check(next.AutomaticFor(app.Key)?.Id == second.Id && !next.Items[0].Automatic, "Conflict handoff");
            await Reject(store.DeleteAsync(saved.Revision, first.Id), "controller_profile_changed");
            Check((await store.LoadAsync()).Revision == next.Revision && !File.Exists(paths.SettingsFile), "Stale edit changed settings");
            var deleted = await store.DeleteAsync(next.Revision, second.Id);
            Check(deleted.AutomaticFor(app.Key) is null, "Removed assignment was restored");
            await File.WriteAllTextAsync(store.FilePath, """{"schemaVersion":1,"schemaVersion":1,"items":[]}""");
            await Reject(store.LoadAsync(), "controller_profile_invalid");

            var stop = new WidgetStopStateStore(paths);
            await stop.SetStoppedAsync("example.widget", true);
            Check((await stop.LoadAsync()).SequenceEqual(["example.widget"]), "Stop state did not round-trip");
            Check((await stop.SetStoppedAsync("example.widget", false)).Count == 0, "Could not clear stop state");
        }
        finally { root.Delete(true); }
    }
}
