using System.Text.Json;
using WidgetRail.FirstPartyWidgets.Settings;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class ControllerSettingsScenarios
{
    public static async Task F1ShortcutPreference()
    {
        if (new ControllerSettings().F1ShortcutEnabled || JsonSerializer.Deserialize<ControllerSettings>("{}")!.F1ShortcutEnabled)
            throw new Exception("Fresh and existing profiles must leave F1 available to other applications by default.");
        var root = Path.Combine(Path.GetTempPath(), "wrail-f1-settings-" + Guid.NewGuid().ToString("N"));
        var store = new PlatformSettingsStore(new(root));
        var widget = new SettingsWidget(store: store);
        try
        {
            await widget.InitializeAsync(default);
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
            await widget.InitializationTask;
            await widget.OnActionAsync(new("controllers.keyboard-shortcut.edit", "controllers.keyboard-shortcut"));
            if ((await store.LoadAsync()).Controllers.F1ShortcutEnabled)
                throw new Exception("A stale keyboard action outside Controllers must not change the preference.");
            await widget.OnActionAsync(new("open.controllers", "test"));
            var before = (await store.LoadAsync()).Controllers;
            var snapshot = widget.Render().CreateSnapshot("settings", 1);
            if (Descendants(snapshot.Root).Single(node => node.Id == "controllers.keyboard-shortcut").Text?.StartsWith("Shift + F1", StringComparison.Ordinal) != true ||
                ViewSnapshotValidator.Validate(snapshot).Count != 0)
                throw new Exception("Controllers must expose a valid host keyboard-editor action.");
            await widget.OnActionAsync(new("controllers.keyboard-shortcut.edit", "controllers.keyboard-shortcut"));
            var saved = (await new PlatformSettingsStore(new(root)).LoadAsync()).Controllers;
            if (saved != before) throw new Exception("The widget must not save before Windows registration succeeds in the host.");
            var shortcut = new OverlayShortcutSettings { Enabled = true, Key = 0x4A, Modifiers = OverlayShortcutModifiers.Control | OverlayShortcutModifiers.Alt };
            await store.UpdateAsync(value => value with { Controllers = value.Controllers with { OverlayShortcut = shortcut } });
            await widget.OnActionAsync(new("controllers.keyboard-shortcut.edit", "controllers.keyboard-shortcut"));
            static bool ShowsShortcut(ViewNode node) => node.Text?.Contains("Ctrl + Alt + J", StringComparison.Ordinal) == true || node.Children.Any(ShowsShortcut);
            if (!ShowsShortcut(widget.Render().CreateSnapshot("settings", 2).Root))
                throw new Exception("A completed host edit must refresh the settings summary.");
            await widget.OnActionAsync(new("controllers.f1-shortcut.toggle", "controllers.f1-shortcut"));
            if ((await store.LoadAsync()).Controllers.EffectiveOverlayShortcut != shortcut)
                throw new Exception("Retired F1 actions must not bypass host registration.");
            var replay=OverlayShortcutSettings.ReplayDefault with{Enabled=true};
            await store.UpdateAsync(value=>value with{Controllers=value.Controllers with{ReplaySaveShortcut=replay}});
            await widget.OnActionAsync(new("controllers.replay-shortcut.edit","controllers.replay-shortcut"));
            static ViewNode? FindReplay(ViewNode node)=>node.Id=="controllers.replay-shortcut"?node:node.Children.Select(FindReplay).FirstOrDefault(item=>item is not null);
            if(FindReplay(widget.Render().CreateSnapshot("settings",3).Root)?.Text?.StartsWith(replay.DisplayName)!=true||
                (await store.LoadAsync()).Controllers.EffectiveOverlayShortcut!=shortcut)
                throw new Exception("Replay shortcut summary failed to reload independently of the overlay binding.");
        }
        finally
        {
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    public static async Task HostFeatures()
    {
        var root = Path.Combine(Path.GetTempPath(), "wrail-host-features-" + Guid.NewGuid().ToString("N"));
        var store = new PlatformSettingsStore(new(root));
        var service = new ControllerService(store) { Status = new(ControllerControlState.Off, true, true, true) };
        var startup = new RejectStartupMutation();
        var widget = new SettingsWidget(store: store, diagnostics: service, hostFeatures: new(false, false, false),
            startup: startup);
        try
        {
            await widget.InitializeAsync(default);
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
            await widget.InitializationTask;
            await widget.OnActionAsync(new("open.controllers", "test"));
            var snapshot = widget.Render().CreateSnapshot("settings", 1);
            var json = JsonSerializer.Serialize(snapshot);
            if (!json.Contains("controllers.open-shortcut") || json.Contains("controllers.hold-scroll") ||
                json.Contains("controllers.exclusive-control") || json.Contains("HidHide"))
                throw new Exception("Settings must present only host-supported controller controls.");
            var errors = ViewSnapshotValidator.Validate(snapshot);
            if (errors.Count != 0) throw new Exception(string.Join(Environment.NewLine, errors));
            await widget.OnActionAsync(new("controllers.hold-scroll.toggle", "controllers.hold-scroll"));
            await widget.OnActionAsync(new("controllers.exclusive-control.toggle", "controllers.exclusive-control"));
            var saved = await store.LoadAsync();
            if (saved.Controllers.HoldDpadToScroll || saved.Controllers.ExclusiveControl || service.Requests.Count != 0)
                throw new Exception("Stale unsupported controller actions must not mutate the profile or call providers.");
            await widget.OnActionAsync(new("controllers.open-shortcut.toggle", "controllers.open-shortcut"));
            if ((await store.LoadAsync()).Controllers.OpenShortcut != ControllerOpenShortcut.Guide)
                throw new Exception("Supported shortcut behavior must remain available.");
            await widget.OnActionAsync(new("open.overlay", "test"));
            if (JsonSerializer.Serialize(widget.Render().CreateSnapshot("settings", 2)).Contains("overlay.startup"))
                throw new Exception("Host-unavailable startup controls must not be exposed.");
            await widget.OnActionAsync(new("startup.early", "overlay.startup"));
        }
        finally
        {
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private sealed class RejectStartupMutation : IStartupRegistration
    {
        public StartupRegistrationStatus Read() => new(StartupMode.Off, true, "Available");
        public StartupRegistrationStatus SetMode(StartupMode mode) => throw new Exception("Unsupported startup action reached system settings.");
    }

    public static async Task ReleaseRecovery()
    {
        foreach (var backend in Enum.GetValues<ControllerBackend>())
        foreach (var emulation in Enum.GetValues<EmulatedController>())
        foreach (var enabled in new[] { false, true })
        {
            if (backend == ControllerBackend.ViGEmBus && emulation == EmulatedController.DualSense) continue;
            var incompatible = backend == ControllerBackend.Viiper || emulation == EmulatedController.DualSense;
            var original = new ControllerSettings
            {
                Backend = backend, Emulation = emulation, PreferredController = new string('A', 64),
                ExclusiveControl = enabled, Revision = 15, OpenShortcut = ControllerOpenShortcut.Guide,
            };
            var root = Path.Combine(Path.GetTempPath(), "wrail-mapper-release-" + Guid.NewGuid().ToString("N"));
            var paths = new PlatformSettingsPaths(root);
            var store = new PlatformSettingsStore(paths);
            await store.UpdateAsync(p => p with { Controllers = original });
            var service = new ControllerService(store)
            {
                Status = new(!enabled ? ControllerControlState.Off :
                    incompatible ? ControllerControlState.Failed : ControllerControlState.Active, true, true, true)
            };
            var widget = new SettingsWidget(store, new ThemeCatalog(paths), diagnostics: service);
            try
            {
                await widget.InitializeAsync(default);
                await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
                await widget.InitializationTask;
                await widget.OnActionAsync(new("open.controllers", "test"));
                await widget.OnActionAsync(new("open.controller-help", "controllers.help"));
                var snapshot = widget.Render().CreateSnapshot("settings", 1);
                var nodes = Descendants(snapshot.Root).ToArray();
                if (ViewSnapshotValidator.Validate(snapshot).Count != 0 ||
                    nodes.Any(n => n.Id is "controllers.backend" or "controllers.emulation") ||
                    nodes.Any(n => n.Id == "controllers.output.recover") != incompatible ||
                    nodes.Single(n => n.Id == "controllers.exclusive-control").IsDisabled == true != incompatible)
                    throw new Exception($"Wrong release recovery controls for {backend}/{emulation}/{enabled}.");
                foreach (var action in new[] { "controllers.backend.auto", "controllers.backend.viiper",
                    "controllers.backend.vigem", "controllers.emulation.xbox", "controllers.emulation.dual" })
                    await widget.OnActionAsync(new(action, "controllers.backend"));
                if ((await store.LoadAsync()).Controllers != original)
                    throw new Exception("Hidden selectors must not mutate saved controller settings.");
                await widget.OnActionAsync(new("controllers.output.recover", "controllers.output.recover"));
                var expected = incompatible ? original with { Backend = ControllerBackend.ViGEmBus, Emulation = EmulatedController.Xbox360 } : original;
                var restored = widget.Render().CreateSnapshot("settings", 2);
                if ((await store.LoadAsync()).Controllers != expected || service.Requests.Count != 0 ||
                    Descendants(restored.Root).Any(n => n.Id == "controllers.output.recover") ||
                    Descendants(restored.Root).Single(n => n.Id == "controllers.exclusive-control").IsDisabled == true)
                    throw new Exception("Recovery must select a compatible output without changing live ownership.");
                if (incompatible)
                {
                    await widget.OnActionAsync(new("controllers.exclusive-control.toggle", "controllers.exclusive-control"));
                    if (!service.Requests.SequenceEqual(new[] { true }))
                        throw new Exception("An explicit start after recovery must enable the new output.");
                }
            }
            finally
            {
                await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }

    public static async Task OutputSelection()
    {
        var legacy = JsonSerializer.Deserialize<ControllerSettings>("{}")!;
        if (legacy.ResolveOutput(true, true) != ControllerOutputRoute.ViGEmXbox360 ||
            JsonSerializer.Serialize(legacy).Contains("Backend"))
            throw new Exception("Existing controller profiles must keep ViGEmBus.");
        foreach (var vigem in new[] { false, true })
        foreach (var viiper in new[] { false, true })
        foreach (var backend in Enum.GetValues<ControllerBackend>())
        foreach (var emulation in Enum.GetValues<EmulatedController>())
        {
            var preference = legacy with { Backend = backend, Emulation = emulation };
            var expected = viiper && backend != ControllerBackend.ViGEmBus
                ? emulation == EmulatedController.DualSense ? ControllerOutputRoute.ViiperDualSense : ControllerOutputRoute.ViiperXbox360
                : vigem && backend != ControllerBackend.Viiper && emulation == EmulatedController.Xbox360
                    ? ControllerOutputRoute.ViGEmXbox360 : ControllerOutputRoute.Unavailable;
            if (preference.ResolveOutput(vigem, viiper) != expected)
                throw new Exception($"Incorrect route for {backend}/{emulation} with {vigem}/{viiper}.");
        }
        var root = Path.Combine(Path.GetTempPath(), "wrail-output-" + Guid.NewGuid().ToString("N"));
        var paths = new PlatformSettingsPaths(root);
        var store = new PlatformSettingsStore(paths);
        await store.UpdateAsync(p => p with { Controllers = p.Controllers with { ExclusiveControl = true, Revision = 42 } });
        var service = new ControllerService(store)
        {
            Status = new(ControllerControlState.Active, true, true, true) { ViiperSupported = true, ViiperReady = true, SelectedController = new string('A', 64) }
        };
        var widget = new SettingsWidget(store, new ThemeCatalog(paths), diagnostics: service);
        try
        {
            await widget.InitializeAsync(default);
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
            await widget.InitializationTask;
            await widget.OnActionAsync(new("open.controllers", "test"));
            await widget.OnActionAsync(new("open.controller-help", "controllers.help"));
            await widget.OnActionAsync(new("controllers.preferred.remember", "controllers.preferred"));
            var remembered = (await new PlatformSettingsStore(paths).LoadAsync()).Controllers;
            if (!JsonSerializer.Serialize(widget.Render().CreateSnapshot("settings", 1)).Contains("Preferred controller at startup") ||
                remembered.PreferredController != service.Status.SelectedController || remembered.Revision != 42 ||
                JsonSerializer.Serialize(widget.Render().CreateSnapshot("settings", 1)).Contains(service.Status.SelectedController!))
                throw new Exception("Preferred controller must persist privately without changing live ownership.");
            await widget.OnActionAsync(new("controllers.preferred.clear", "controllers.preferred"));
            if ((await store.LoadAsync()).Controllers.PreferredController is not null) throw new Exception("Cannot clear preference.");
            await widget.OnActionAsync(new("controllers.backend.auto", "controllers.backend"));
            await widget.OnActionAsync(new("controllers.emulation.dual", "controllers.emulation"));
            await widget.OnActionAsync(new("controllers.backend.vigem", "controllers.backend"));
            var saved = (await new PlatformSettingsStore(paths).LoadAsync()).Controllers;
            if (!saved.ExclusiveControl || saved.Revision != 42 || service.Requests.Count != 0 ||
                saved.Backend != ControllerBackend.Automatic || saved.Emulation != EmulatedController.DualSense)
                throw new Exception($"An active backend change must be deferred and compatible. {saved}");
            var snapshot = widget.Render().CreateSnapshot("settings", 1);
            var json = JsonSerializer.Serialize(snapshot);
            var errors = ViewSnapshotValidator.Validate(snapshot);
            if (errors.Count != 0 || !json.Contains("DualSense (advanced)") || !json.Contains("Next start") || !json.Contains("ViGEmBus") ||
                !json.Contains("Windows menus and UAC prompts") || !json.Contains("Xbox 360 (recommended)"))
                throw new Exception("Active and deferred output must both be shown. " + string.Join(", ", errors));
            await widget.OnActionAsync(new("controllers.emulation.xbox", "controllers.emulation"));
            await widget.OnActionAsync(new("controllers.backend.vigem", "controllers.backend"));
            if ((await store.LoadAsync()).Controllers.Backend != ControllerBackend.ViGEmBus)
                throw new Exception("Could not return to the original output.");
            var xbox = JsonSerializer.Serialize(widget.Render().CreateSnapshot("settings", 2));
            if (xbox.Contains("may not respond") || !xbox.Contains("even with a DualSense controller"))
                throw new Exception("Xbox output should recommend Windows compatibility without a DualSense warning.");
            var shortcut = snapshot.QuickActions.Single(a => a.OnDashboard);
            if (shortcut.Button != ControllerButton.X || shortcut.ActionId != "controllers.dashboard.off")
                throw new Exception("Missing controller emergency off shortcut.");
            await widget.OnActionAsync(new(shortcut.ActionId, "dashboard-card", shortcut.Button));
            await widget.OnActionAsync(new(shortcut.ActionId, "dashboard-card", shortcut.Button));
            if (!service.Requests.SequenceEqual(new[] { false }) ||
                (await store.LoadAsync()).Controllers.ExclusiveControl ||
                widget.Render().CreateSnapshot("settings", 2).QuickActions.Any())
                throw new Exception("Dashboard action must never toggle on or repeat after disable.");
        }
        finally
        {
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    public static async Task ActionsAndRecovery()
    {
        var root = Path.Combine(Path.GetTempPath(), "wrail-controller-settings-" + Guid.NewGuid().ToString("N"));
        var paths = new PlatformSettingsPaths(root);
        var store = new PlatformSettingsStore(paths);
        var service = new ControllerService(store);
        var widget = new SettingsWidget(store, new ThemeCatalog(paths), diagnostics: service);
        try
        {
            await widget.InitializeAsync(default);
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Visible, default);
            await widget.InitializationTask;
            await widget.OnActionAsync(new WidgetActionEvent("open.controllers", "test"));
            await widget.OnActionAsync(new WidgetActionEvent("controllers.open-shortcut.toggle", "controllers.open-shortcut"));
            var shortcutSettings = await store.LoadAsync();
            if (shortcutSettings.Controllers.OpenShortcut != ControllerOpenShortcut.Guide ||
                shortcutSettings.Controllers.ExclusiveControl || shortcutSettings.Controllers.Revision != 0)
                throw new Exception("Shortcut must save independently of driver readiness and exclusive ownership.");
            await widget.OnActionAsync(new WidgetActionEvent("controllers.open-shortcut.toggle", "controllers.open-shortcut"));
            if ((await store.LoadAsync()).Controllers.OpenShortcut != ControllerOpenShortcut.ViewMenu)
                throw new Exception("Shortcut must switch back to View + Menu.");
            await widget.OnActionAsync(new WidgetActionEvent("controllers.open-shortcut.guide", "controllers.open-shortcut"));
            await widget.OnActionAsync(new WidgetActionEvent("controllers.open-shortcut.guide", "controllers.open-shortcut"));
            if ((await store.LoadAsync()).Controllers.OpenShortcut != ControllerOpenShortcut.Guide)
                throw new Exception("Selecting the current shortcut must not toggle it.");
            await widget.OnActionAsync(new WidgetActionEvent("controllers.open-shortcut.view-menu", "controllers.open-shortcut"));
            if ((await store.LoadAsync()).Controllers.HoldDpadToScroll)
                throw new Exception("Held D-pad scrolling must be opt-in.");
            await widget.OnActionAsync(new WidgetActionEvent("controllers.hold-scroll.toggle", "controllers.hold-scroll"));
            var heldSettings = await store.LoadAsync();
            if (!heldSettings.Controllers.HoldDpadToScroll || heldSettings.Controllers.ExclusiveControl ||
                heldSettings.Controllers.OpenShortcut != ControllerOpenShortcut.ViewMenu)
                throw new Exception("Held scrolling must persist independently of shortcut and controller isolation.");
            await widget.OnActionAsync(new WidgetActionEvent("controllers.hold-scroll.toggle", "controllers.hold-scroll"));
            if ((await store.LoadAsync()).Controllers.HoldDpadToScroll)
                throw new Exception("Held scrolling can be disabled.");
            await widget.OnActionAsync(new WidgetActionEvent("controllers.exclusive-control.toggle", "controllers.exclusive-control"));
            if (service.Requests.Count != 0) throw new Exception("Stale inline exclusive action must not reach the provider.");
            var setup = WidgetIntentRequest.Create(WidgetIntentContracts.ExclusiveControl,
                JsonSerializer.SerializeToElement(new { }), WidgetIntentPresentation.OpenWidget);
            if (await widget.OnIntentAsync(setup with { Payload = JsonSerializer.SerializeToElement(new { enabled = true }) }) != WidgetIntentResult.Rejected)
                throw new Exception("Controller setup accepted an unexpected command.");
            if (await widget.OnIntentAsync(setup) != WidgetIntentResult.Accepted)
                throw new Exception("Controller setup was rejected.");
            await widget.IntentNavigationTask;
            if (widget.Render().CreateSnapshot("settings", 1).ActiveInputScopeId != "controllers.exclusive.page" ||
                service.Requests.Count != 0 || (await store.LoadAsync()).Controllers.ExclusiveControl)
                throw new Exception("Navigation must open the existing setup page without changing ownership.");
            await widget.OnActionAsync(new WidgetActionEvent("back", "settings.back"));
            if (widget.Render().CreateSnapshot("settings", 2).ActiveInputScopeId != "controllers.page")
                throw new Exception("Controller setup Back must return to Controllers.");
            await widget.OnActionAsync(new WidgetActionEvent("open.controller-help", "controllers.help"));
            await widget.OnActionAsync(new WidgetActionEvent("controllers.exclusive-control.toggle", "controllers.exclusive-control"));
            if ((await store.LoadAsync()).Controllers.ExclusiveControl) throw new Exception("Unavailable enable persisted.");
            service.Status = new(ControllerControlState.Off, true, true, true);
            await widget.OnActionAsync(new WidgetActionEvent("controllers.exclusive-control.toggle", "controllers.exclusive-control"));
            if (!(await store.LoadAsync()).Controllers.ExclusiveControl) throw new Exception("Ready enable did not persist.");
            service.Status = new(ControllerControlState.WaitingForController, true, true, true);
            await widget.OnActionAsync(new WidgetActionEvent("refresh", "controllers.refresh"));
            var waiting = widget.Render().CreateSnapshot("settings", 2);
            if (!JsonSerializer.Serialize(waiting).Contains("Reconnect the same controller") ||
                !JsonSerializer.Serialize(waiting).Contains("on another controller to switch") ||
                ViewSnapshotValidator.Validate(waiting).Count != 0)
                throw new Exception("Waiting status must explain how to reconnect the selected controller.");
            service.Status = ControllerControlStatus.Unavailable;
            await widget.OnActionAsync(new WidgetActionEvent("controllers.exclusive-control.toggle", "controllers.exclusive-control"));
            if ((await store.LoadAsync()).Controllers.ExclusiveControl) throw new Exception("Disable requires available drivers.");
            service.Status = new(ControllerControlState.RecoveryRequired, true, true, true);
            await widget.OnActionAsync(new WidgetActionEvent("refresh", "controllers.refresh"));
            var json = JsonSerializer.Serialize(widget.Render().CreateSnapshot("settings", 1));
            if (!json.Contains("Restore controller access")) throw new Exception("Recovery action is missing while already off.");
            await widget.OnActionAsync(new WidgetActionEvent("controllers.restore", "controllers.refresh"));
            if (service.Requests.Last() || (await store.LoadAsync()).Controllers.Revision != 3)
                throw new Exception("Recovery must reissue off with a new revision.");
            await store.UpdateAsync(current => current with { Controllers = current.Controllers with { ExclusiveControl = true } });
            service.Status = new(ControllerControlState.Failed, true, true, true);
            await widget.OnActionAsync(new WidgetActionEvent("refresh", "controllers.refresh"));
            json = JsonSerializer.Serialize(widget.Render().CreateSnapshot("settings", 1));
            if (json.Contains("wrail-switch--on") || !json.Contains("Normal controller input has been restored"))
                throw new Exception("Failed startup must display Off and explain ordinary input restoration.");
            await widget.OnActionAsync(new WidgetActionEvent("controllers.exclusive-control.toggle", "controllers.exclusive-control"));
            if (!service.Requests.Last()) throw new Exception("Retry after failed startup must request enable, not another disable.");
            service.Status = new(ControllerControlState.Failed, true, true, true);
            await widget.OnActionAsync(new WidgetActionEvent("refresh", "controllers.refresh"));
            await widget.OnActionAsync(new WidgetActionEvent("controllers.restore", "controllers.refresh"));
            if (service.Requests.Last() || (await store.LoadAsync()).Controllers.ExclusiveControl)
                throw new Exception("Keep off must cancel the saved enable request.");
            await widget.OnActionAsync(new WidgetActionEvent("open.controller-help", "controllers.help"));
            var previousRequests = service.Requests.Count;
            await widget.OnActionAsync(new WidgetActionEvent("controllers.restore", "controllers.refresh"));
            if (service.Requests.Count != previousRequests + 1 || service.Requests.Last())
                throw new Exception("Recovery must remain actionable from driver help.");
            await widget.OnActionAsync(new WidgetActionEvent("back", "test"));
            if (widget.CurrentPage != SettingsPage.Controllers) throw new Exception("Driver help must return to Controllers.");
            await widget.OnActionAsync(new WidgetActionEvent("back", "test"));
            if (widget.CurrentPage != SettingsPage.Root) throw new Exception("Controller page Back scope is wrong.");
        }
        finally
        {
            await widget.SetLifecycleStateAsync(WidgetLifecycleState.Background, default);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private sealed class ControllerService(PlatformSettingsStore store) : IPlatformDiagnosticsService
    {
        public ControllerControlStatus Status { get; set; } = ControllerControlStatus.Unavailable;
        public List<bool> Requests { get; } = [];
        public ValueTask<PlatformDiagnosticsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(PlatformDiagnosticsSnapshot.Unavailable() with { Controllers = Status });
        public async ValueTask<ControllerControlResult> SetExclusiveControlAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            Requests.Add(enabled);
            if (enabled && !Status.CanEnable) return new(false, Status);
            await store.UpdateAsync(current => current with
            {
                Controllers = new() { ExclusiveControl = enabled, Revision = current.Controllers.Revision + 1 },
            }, cancellationToken);
            return new(true, Status with { State = enabled ? ControllerControlState.Starting : ControllerControlState.Stopping });
        }
    }

    public static Task LayoutAndGates()
    {
        var document = PlatformSettingsDocument.Default;
        if (document.Controllers.OpenShortcut != ControllerOpenShortcut.ViewMenu ||
            JsonSerializer.Deserialize<ControllerSettings>("{\"ExclusiveControl\":true,\"Revision\":3}")?.OpenShortcut != ControllerOpenShortcut.ViewMenu)
            throw new Exception("Older settings without a shortcut and new installs must default to View + Menu.");
        if (PlatformSettingsValidator.Validate(document with
            { Controllers = new() { OpenShortcut = (ControllerOpenShortcut)99 } }).Count == 0)
            throw new Exception("Unknown shortcut values must be rejected.");
        if (document.Controllers.ExclusiveControl) throw new Exception("Exclusive control must default off.");
        foreach (var (phase, label) in new[]
        {
            (ControllerControlState.Active, "Active"),
            (ControllerControlState.Failed, "Needs attention"),
            (ControllerControlState.RecoveryRequired, "Needs attention"),
            (ControllerControlState.PausedForXboxMode, "Paused in Xbox mode"),
            (ControllerControlState.WaitingForController, "Waiting for controller"),
            (ControllerControlState.Unavailable, "Unavailable"),
            (ControllerControlState.Starting, "Starting")
        })
        {
            var enabledSettings = document with { Controllers = new() { ExclusiveControl = true } };
            var overview = ControllerSettingsPresentation.Render(new SettingsPresentationState(SettingsPage.Controllers,
                enabledSettings, new ThemeCatalogSnapshot([]), PlatformDiagnosticsSnapshot.Unavailable() with
                { Controllers = new ControllerControlStatus(phase, true, true, true) }, null, "Ready", true, false, false));
            var help = Descendants(overview.CreateSnapshot("settings", 1).Root).Single(node => node.Id == "controllers.help");
            if (help.AccessibilityLabel != "Exclusive control: " + label || help.Text != label + "  ›")
                throw new Exception("Overview should show runtime status for " + phase);
        }
        foreach (var flags in Enumerable.Range(0, 8))
        {
            var status = new ControllerControlStatus(ControllerControlState.Off,
                (flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0);
            if (status.CanEnable != (flags == 7)) throw new Exception("Prerequisites must all be ready.");
            var state = new SettingsPresentationState(SettingsPage.Controllers, document,
                new ThemeCatalogSnapshot([]), PlatformDiagnosticsSnapshot.Unavailable() with { Controllers = status },
                null, "Ready", true, false, false);
            if (!SettingsPresentation.TryRender(state, out var view)) throw new Exception("Missing Controllers page.");
            var snapshot = view.CreateSnapshot("settings", 1);
            AssertNavigation(snapshot, status.CanEnable);
            var exclusive = ControllerSettingsPresentation.Render(state, details: true).CreateSnapshot("settings", 2);
            var exclusiveNodes = Descendants(exclusive.Root).ToArray();
            var toggle = exclusiveNodes.Single(node => node.Id == "controllers.exclusive-control");
            if ((toggle.IsDisabled != true) != status.CanEnable || toggle.Focus?.Down != "controllers.refresh")
                throw new Exception("Exclusive page lost its driver gate or recovery focus path.");
            if (ViewSnapshotValidator.Validate(exclusive).Count != 0) throw new Exception("Invalid exclusive-control page.");
            var json = JsonSerializer.Serialize(snapshot) + JsonSerializer.Serialize(ControllerSettingsPresentation.Render(state, details: true).CreateSnapshot("settings", 2));
            foreach (var text in new[] { "Input behavior", "Required drivers", "Exclusive control", "HidHide", "ViGEmBus",
                "hides your selected controller", "Closing the overlay keeps Exclusive control on",
                "View HidHide releases on GitHub", "View ViGEmBus releases on GitHub",
                "https://github.com/nefarius/HidHide/releases", "https://github.com/nefarius/ViGEmBus/releases", "controller stops working in a game",
                "single controller press may register twice in Settings or the Windows app switcher",
                "Status - " })
                if (!json.Contains(text, StringComparison.Ordinal)) throw new Exception("Missing guidance: " + text);
            if (snapshot.InitialFocusId != "controllers.open-shortcut")
                throw new Exception("Shortcut must be the first option regardless of driver readiness.");
            var enabled = state with { Settings = document with { Controllers = new() { ExclusiveControl = true } } };
            SettingsPresentation.TryRender(enabled, out var enabledView);
            AssertNavigation(enabledView.CreateSnapshot("settings", 1), true);
            if (enabledView.CreateSnapshot("settings", 1).InitialFocusId != "controllers.open-shortcut")
                throw new Exception("Shortcut must retain initial focus when Exclusive control is enabled.");
        }
        if (!SettingsNavigationPolicy.TryResolve("open.controllers", SettingsPage.Root, SettingsPage.Root, out var target) ||
            target != SettingsPage.Controllers || SettingsNavigationPolicy.Parent(target, SettingsPage.Root) != SettingsPage.Root)
            throw new Exception("Controllers navigation and Back must remain scoped.");
        return Task.CompletedTask;
    }

    private static IEnumerable<ViewNode> Descendants(ViewNode node) => new[] { node }.Concat(node.Children.SelectMany(Descendants));

    private static void AssertNavigation(ViewSnapshot snapshot, bool canChange)
    {
        static IEnumerable<ViewNode> Nodes(ViewNode node) =>
            new[] { node }.Concat(node.Children.SelectMany(Nodes));
        var nodes = Nodes(snapshot.Root).ToArray();
        if (nodes.Any(node => node.Id == "controllers.exclusive-control") ||
            nodes.Single(node => node.Id == "controllers.help").ActionId != "open.controller-help")
            throw new Exception("Controllers must route to the exclusive page, not show its toggle inline.");
        if (nodes.Single(node => node.Id == "controllers.open-shortcut").Focus?.Up != "settings.back")
            throw new Exception("Shortcut must be connected to the header.");
        var errors = ViewSnapshotValidator.Validate(snapshot);
        if (errors.Count != 0) throw new Exception(string.Join(Environment.NewLine, errors));
    }
}
