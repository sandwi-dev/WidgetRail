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

        var desktop = ControllerLayout.Desktop.AssignDesktop(X, new(67, KeyModifiers.Control));
        var native = desktop.Compile();
        Check(native.Length == 34 && native[32] == 1 && native[33] == 2 && native[12] == 0 &&
            native[28] == 1 && native[30] == 0x143 && native[4] == 16 && native[5] == 32, "desktop map contract");
        Check(desktop.Assign(A, null).Controls.Buttons.ContainsKey(A) == false, "disable retained left click");
        var swap = ControllerLayout.Default.AssignDesktop(A, new(2)).Assign(A, B, true);
        Check(swap.Controls.Buttons[B].Key == 2 && swap.Bindings[A] == B, "swap lost desktop destination");
        foreach (var invalid in new DesktopBinding[] { new(0), new(1, KeyModifiers.Control), new(65, (KeyModifiers)8) })
        {
            try { desktop.AssignDesktop(A, invalid); throw new Exception("invalid binding accepted"); }
            catch (System.Text.Json.JsonException) { }
        }
        var routed = ControllerLayout.Default.AssignDesktop(LeftTrigger, new(2)).AssignDesktop(RightTrigger, new(67, KeyModifiers.Control));
        Check(routed.Compile() is { Length: 36 } triggerMap && triggerMap[34] == 2 && triggerMap[35] == 0x143 &&
            triggerMap[4] == 16 && triggerMap[5] == 32, "Extended trigger map");
        Check(routed.Reset(LeftTrigger).Reset(RightTrigger).Compile().SequenceEqual(ControllerLayout.Default.Compile()),
            "Resetting trigger failed to restore pass-through");
        var root = Directory.CreateTempSubdirectory("widgetrail-layouts-");
        try
        {
            var paths = new PlatformSettingsPaths(root.FullName);
            var store = new ControllerProfileStore(paths);
            var app = new ControllerApplication(new string('A', 64), "Avowed");
            var rails = new RailPreferencesStore(paths);
            Check((await rails.LoadAsync()).CenterSelection, "New docks should center the selection");
            var defaults = await rails.LoadAsync();
            Check(!defaults.DesktopDock && !defaults.DesktopShortcut, "Desktop integration must be opt-in");
            await rails.SaveAsync(defaults with { DesktopDock = true, DesktopShortcut = true });
            Check(await new RailPreferencesStore(paths).LoadAsync() is { DesktopDock: true, DesktopShortcut: true },
                "Desktop mode and keyboard shortcut must survive restart");
            await rails.SaveAsync(defaults with { DesktopDock = true,
                DesktopPrimaryOnly = true, Gap = 6, Dividers = ["chat"],
                DesktopModes = new() { ["chat"] = "Interactive" },
                DesktopPanels = [new("chat","package","publisher","call",true)] });
            var priorRail = await rails.LoadAsync();
            var independent = priorRail.WithIconWidth("chat", "Compact").WithDesktopMode("chat", "Automatic");
            Check(independent.DesktopModes == null && independent.DesktopMode("chat") == "Automatic" &&
                independent.IconWidth("chat") == "Compact", "Desktop defaults ignore per-widget rail choices");
            foreach (var mode in new[] { "App icon", "Compact", "Wide", "Interactive", "Automatic" })
            {
                await rails.SaveAsync(independent.WithDesktopMode("chat", mode));
                var reload = await rails.LoadAsync();
                Check(reload.DesktopMode("chat") == mode && reload.IconWidth("chat") == "Compact" &&
                    reload.DesktopPanels!.SequenceEqual(priorRail.DesktopPanels!), "Desktop choices persist independently");
            }
            var call = priorRail.DesktopPanels!.Single();
            Check(priorRail.PanelOverride(call)?.Mode() == DockPanelVisibility.DuringActivity, "Existing choices override manifest defaults");
            var disabled = priorRail.WithPanelOverride(call, DockPanelVisibility.Off);
            await rails.SaveAsync(disabled);
            var restoredOff = await new RailPreferencesStore(paths).LoadAsync();
            Check(restoredOff.PanelOverride(call)?.Mode() == DockPanelVisibility.Off, "Off survives restart");
            Check(restoredOff.PanelOverride(call with { Publisher = "different" }) == null &&
                restoredOff.PanelOverride(call with { PackageId = "other" }) == null &&
                restoredOff.PanelOverride(call with { LayoutId = "different" }) == null, "No preference crosses identities");
            var reset = restoredOff.WithPanelOverride(call, null);
            Check(reset.DesktopPanels == null && reset.PanelOverride(call) == null, "Default clears the saved override");
            Check(reset.WithPanelOverride(call, DockPanelVisibility.Always).PanelOverride(call)?.Mode()
                == DockPanelVisibility.Always, "Always overrides an activity default");
            var people = call with { LayoutId = "people", DuringActivity = false };
            await rails.SaveAsync(priorRail with { DesktopPanels = [call, people] });
            var twoPanels = await new RailPreferencesStore(paths).LoadAsync();
            Check(twoPanels.DesktopPanels!.SequenceEqual([call, people]), "Two controls from one package keep their own activation modes");
            await rails.SaveAsync(twoPanels with { DesktopPanels = twoPanels.DesktopPanels!.Where(panel => panel != people).ToArray() });
            Check((await new RailPreferencesStore(paths).LoadAsync()).DesktopPanels!.Single() == call,
                "Removing one shortcut preserves the other across restart");
            var key = new string('B', 64);
            var excludedRail = priorRail.WithDesktopExclusion(key, "Game");
            await rails.SaveAsync(excludedRail);
            Check((await rails.LoadAsync()).DesktopExclusions?[key] == "Game", "Excluded app must survive restart");
            await rails.SaveAsync(excludedRail.WithDesktopExclusion(key, null));
            Check((await rails.LoadAsync()).DesktopExclusions == null, "Last removal clears the exclusion set");
            var layoutPath = Path.Combine(root.FullName, "rail-layout.json");
            var savedLayout = await File.ReadAllTextAsync(layoutPath);
            const string obsolete = "\"standardDesktop\":true,\"singleRow\":true,\"desktopOrder\":[\"player\",\"chat\"],\"desktopSections\":{\"player\":2},\"followOverlay\":false,";
            await File.WriteAllTextAsync(layoutPath, savedLayout.Insert(savedLayout.IndexOf('{') + 1, obsolete));
            var restored = await rails.LoadAsync();
            Check(restored.DesktopPrimaryOnly && restored.DesktopDock && restored.Gap == 6 && restored.Dividers.Single() == "chat"
                && restored.DesktopMode("chat") == "Interactive" && restored.DesktopPanels![0].DuringActivity,
                "Retired desktop ordering and size choices do not reset other preferences");
            await rails.SaveAsync(restored);
            Check(await File.ReadAllTextAsync(layoutPath) == savedLayout, "Saving drops only retired desktop ordering");
            await rails.SaveAsync(defaults);
            Check(await rails.LoadAsync() is { DesktopDock: false, DesktopShortcut: false }, "Disabling must persist");
            var custom = new RailPreferences { Style = "Solid", Size = 48, CenterSelection = false,
                StaticIcons = ["youtube"], Magnification = 30, Dividers = ["spotify"] }
                .Assign("youtube", "Music").Assign("spotify", "Music").Assign("power", "Tools").WithIconWidth("music", "Wide").WithIconWidth("power", "Compact");
            await rails.SaveAsync(custom);
            var readRail = await new RailPreferencesStore(paths).LoadAsync();
            Check(readRail.IconWidth("music") == "Wide" && readRail.IconWidth("power") == "Compact" &&
                readRail.WithIconWidth("music", "Automatic").IconWidth("music") == "Automatic" &&
                readRail.IconWidth("other") == "Automatic", "Per-widget widths round trip and reset");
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
            async Task Reject(Task operation, string code)
            {
                try { await operation; throw new Exception("Expected " + code); }
                catch (PlatformSettingsException error) when (error.Code == code) { }
            }
            var first = new ControllerProfile(Guid.NewGuid(), "Swap", layout);
            var second = new ControllerProfile(Guid.NewGuid(), "Spare", shared);
            var appB = new ControllerApplication(otherApp, app.Name);
            var empty = await store.LoadAsync();
            Check(empty.Mode == ControllerMappingMode.Auto && empty.Resolve(null) is null &&
                empty.Items.Length == 0 && empty.Desktop.Layout.Compile().SequenceEqual(ControllerLayout.Desktop.Compile()) &&
                !File.Exists(store.FilePath), "Read-only defaults wrote the store or selected a layout");
            var saved = await store.SaveAsync(Guid.Empty, first, app);
            saved = await store.SaveAsync(saved.Revision, second);
            saved = await store.AssignAsync(saved.Revision, appB, first.Id);
            var loaded = await new ControllerProfileStore(paths).LoadAsync();
            Check(loaded.Resolve(app.Key)?.Id == first.Id && loaded.Resolve(null) is null &&
                loaded.Resolve(otherApp)?.Id == first.Id && loaded.Items[0].Layout.Compile().SequenceEqual(output),
                "Shared app assignments did not round-trip");
            await Reject(store.SaveAsync(saved.Revision, second, app), "controller_activation_conflict");
            await Reject(store.SaveAsync(saved.Revision, first with { Name = "Default" }), "controller_name_conflict");
            await Reject(store.SaveAsync(saved.Revision, first with { Name = "desktop" }), "controller_name_conflict");
            await Reject(store.AssignAsync(saved.Revision, app, Guid.NewGuid()), "controller_profile_invalid");
            await Reject(store.DeleteAsync(saved.Revision, loaded.Desktop.Id), "controller_profile_invalid");
            var edited = await store.SaveAsync(saved.Revision, first with { Layout = shared, Name = "Changed" });
            Check(edited.Resolve(app.Key)?.Layout == shared && edited.Resolve(otherApp)?.Name == "Changed",
                "Editing a shared profile left a stale app-specific copy");
            var next = await store.AssignAsync(edited.Revision, app, second.Id);
            Check(next.Resolve(app.Key)?.Id == second.Id && next.Resolve(otherApp)?.Id == first.Id &&
                next.AssignmentFor(app.Key)?.Id == saved.AssignmentFor(app.Key)?.Id, "Reassignment changed another application");
            await Reject(store.DeleteAsync(saved.Revision, first.Id), "controller_profile_changed");
            Check((await store.LoadAsync()).Revision == next.Revision && !File.Exists(paths.SettingsFile), "Stale edit changed settings");
            var deleted = await store.DeleteAsync(next.Revision, second.Id);
            Check(deleted.Resolve(app.Key) is null && deleted.Assignments.Single().ProfileId == first.Id, "Deleted mapping survived");
            saved = await store.AssignAsync(deleted.Revision, app, loaded.Desktop.Id);
            Check(saved.Resolve(app.Key)?.Id == saved.Desktop.Id, "Cannot assign Desktop");
            saved = await store.SetModeAsync(saved.Revision, ControllerMappingMode.Desktop);
            var restarted = await new ControllerProfileStore(paths).LoadAsync();
            Check(restarted.Resolve(otherApp)?.Id == saved.Desktop.Id && restarted.Resolve(null)?.Id == saved.Desktop.Id,
                "Explicit Desktop selection did not survive restart or an unknown target");
            saved = await store.SetModeAsync(saved.Revision, ControllerMappingMode.Default);
            Check(saved.Resolve(app.Key) is null && saved.Resolve(otherApp) is null, "Explicit Default ignored");
            saved = await store.AssignAsync(saved.Revision, appB, Guid.Empty);
            saved = await store.SetModeAsync(saved.Revision, ControllerMappingMode.Auto);
            Check(saved.Resolve(otherApp) is null && saved.Resolve(app.Key)?.Id == saved.Desktop.Id, "Removing one app restored the wrong map");

            var json = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
            var revision = Guid.NewGuid();
            var legacyId = empty.Desktop.Id;
            var emptyLegacy = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1, revision = Guid.Empty, items = Array.Empty<object>()
            }, json);
            await File.WriteAllBytesAsync(store.FilePath, emptyLegacy);
            Check((await store.LoadAsync()).Mode == ControllerMappingMode.Auto &&
                (await File.ReadAllBytesAsync(store.FilePath)).SequenceEqual(emptyLegacy), "Empty legacy settings were rewritten");
            var unspecified = new { schemaVersion = 1, revision,
                items = new[] { new { id = second.Id, second.Name, layout, application = app } } };
            await File.WriteAllBytesAsync(store.FilePath, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(unspecified, json));
            Check((await store.LoadAsync()).Assignments.Length == 0, "Implicit activation guessed for an unspecified legacy link");
            var legacy = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1, revision,
                items = new[]
                {
                    new { id = legacyId, name = "Desktop", layout, application = app, automatic = false },
                    new { id = second.Id, name = second.Name, layout = shared, application = appB, automatic = true },
                },
            }, json);
            await File.WriteAllBytesAsync(store.FilePath, legacy);
            var migrated = await store.LoadAsync();
            Check(migrated.Desktop.Id != legacyId && migrated.Items[0].Id == legacyId && migrated.Items[0].Name == "Desktop" &&
                migrated.Items[0].Layout.Compile().SequenceEqual(output) && migrated.Resolve(app.Key) is null &&
                migrated.Resolve(appB.Key)?.Id == second.Id && migrated.MigrationNotice != null, "Legacy desktop or manual binding changed meaning");
            Check((await File.ReadAllBytesAsync(store.FilePath)).SequenceEqual(legacy), "Reading migrated the file");
            await Reject(store.SetModeAsync(saved.Revision, ControllerMappingMode.Desktop), "controller_profile_changed");
            saved = await store.SetModeAsync(revision, ControllerMappingMode.Default);
            var backup = Path.Combine(paths.RootDirectory, $"controller-profiles.v1.{revision:N}.json");
            Check((await File.ReadAllBytesAsync(backup)).SequenceEqual(legacy) && (await store.LoadAsync()).Revision == saved.Revision,
                "First mutation did not retain the exact prior document");
            await Reject(store.SaveAsync(saved.Revision, second with { Name = "Desktop" }), "controller_name_conflict");

            var assignment = saved.Assignments.Single();
            foreach (var invalid in new[]
            {
                saved with { Assignments = [assignment, assignment with { Id = Guid.NewGuid() }] },
                saved with { Assignments = [assignment, assignment with { Application = app }] },
                saved with { Assignments = [assignment with { ProfileId = Guid.NewGuid() }] },
                saved with { Assignments = [assignment with { Id = Guid.Empty }] },
                saved with { Mode = (ControllerMappingMode)123 },
            })
            {
                await File.WriteAllBytesAsync(store.FilePath, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(invalid, json));
                await Reject(store.LoadAsync(), "controller_profile_invalid");
            }
            var ambiguous = new { schemaVersion = 1, revision, items = new[]
            {
                new { id = first.Id, first.Name, layout, application = app, automatic = true },
                new { id = second.Id, second.Name, layout, application = app, automatic = true }
            } };
            await File.WriteAllBytesAsync(store.FilePath, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(ambiguous, json));
            var conflict = await store.LoadAsync();
            Check(conflict.Items.Length == 2 && conflict.Resolve(app.Key) is null && conflict.MigrationNotice!.Contains("Conflicting"),
                "Ambiguous activation guessed a profile");
            await Reject(store.SetModeAsync(revision, ControllerMappingMode.Default), "controller_profile_invalid");
            Check((await File.ReadAllBytesAsync(backup)).SequenceEqual(legacy), "Conflicting backup was overwritten");
            foreach (var text in new[] { "", "{}", """{"schemaVersion":1,"schemaVersion":1,"items":[]}""",
                """{"schemaVersion":1,"items":[]}""", """{"schemaVersion":2,"items":[]}""", """{"schemaVersion":3,"revision":null}""" })
            {
                await File.WriteAllTextAsync(store.FilePath, text);
                await Reject(store.LoadAsync(), "controller_profile_invalid");
                await Reject(store.SetModeAsync(Guid.Empty, ControllerMappingMode.Desktop), "controller_profile_invalid");
                Check(await File.ReadAllTextAsync(store.FilePath) == text, "Malformed profile data was overwritten");
            }

            var stop = new WidgetStopStateStore(paths);
            await stop.SetStoppedAsync("example.widget", true);
            Check((await stop.LoadAsync()).SequenceEqual(["example.widget"]), "Stop state did not round-trip");
            Check((await stop.SetStoppedAsync("example.widget", false)).Count == 0, "Could not clear stop state");
        }
        finally { root.Delete(true); }
    }
}
