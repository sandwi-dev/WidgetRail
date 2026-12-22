using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetSdk;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.FirstPartyWidgets.Settings;

internal static class ControllerSettingsPresentation
{
    internal static bool NeedsOutputRecovery(ControllerSettings settings, ControllerControlStatus status) =>
        status.State != ControllerControlState.Unavailable && !status.ViiperSupported &&
        (settings.Backend == ControllerBackend.Viiper || settings.Emulation == EmulatedController.DualSense);

    public static WidgetView Render(SettingsPresentationState state, bool details = false)
    {
        var requested = state.Settings.Controllers.ExclusiveControl;
        var status = state.Diagnostics.Controllers;
        var failed = status.State == ControllerControlState.Failed;
        var displayedOn = requested && !failed;
        var preference = state.Settings.Controllers;
        var route = preference.ResolveOutput(status.ViGEmBusReady, status.ViiperReady);
        var canEnable = status.CanEnable && route != ControllerOutputRoute.Unavailable;
        var canChange = displayedOn || canEnable;
        var unsupported = NeedsOutputRecovery(preference, status);
        var showPicker = status.ViiperSupported;
        var toggle = SettingsPresentation.Field("Exclusive control", UI.Switch("Exclusive control", displayedOn,
                "controllers.exclusive-control.toggle", "controllers.exclusive-control", isDisabled: false, showLabel: false)
            .Busy(state.Busy).Disabled(!canChange).AddClasses("setting-row"),
            "WidgetRail hides your selected controller and gives games a virtual controller. While the overlay is open, your controls stay in WidgetRail.");
        var recovery = status.State == ControllerControlState.RecoveryRequired;
        var refresh = UI.Button(recovery ? "Restore controller access" : failed ? "Keep Exclusive control off" : "Check again",
                recovery || failed ? "controllers.restore" : "refresh", "controllers.refresh")
            .Busy(state.Busy).Classes("setting-row");
        var statusText = status.State switch
        {
            ControllerControlState.Off => "Off",
            ControllerControlState.PausedForXboxMode => requested
                ? "Paused in Xbox mode. Returns automatically on the Windows desktop." : "Off",
            ControllerControlState.Starting => "Starting — release the controller controls",
            ControllerControlState.Stopping => "Turning off…",
            ControllerControlState.Failed => "Exclusive control is inactive. Normal controller input has been restored. Turn this on to try again.",
            ControllerControlState.Active => "Active",
            ControllerControlState.WaitingForController => preference.OpenShortcut == ControllerOpenShortcut.Guide
                ? "Reconnect the same controller or press Guide / PS on another controller to switch."
                : "Reconnect the same controller or press View + Menu / Create + Options on another controller to switch.",
            ControllerControlState.RecoveryRequired => "Controller access needs to be restored. Select Restore controller access to turn this off and retry cleanup.",
            _ => "Controller status unavailable",
        };
        if (unsupported && !recovery)
            statusText = "This build cannot use your saved VIIPER output. Select Xbox 360 via ViGEmBus to continue.";
        if (showPicker && status.State is ControllerControlState.Active or ControllerControlState.WaitingForController)
            statusText += " · " + (status.UsingViiper ? "VIIPER" : "ViGEmBus") +
                (status.UsingDualSense ? " · DualSense" : " · Xbox 360");
        var features = state.HostFeatures ?? new();
        if (!details)
        {
            var navigation = new List<WidgetElement>
            {
                UI.Text("Controllers", "controllers.heading").Classes("page-heading"),
                UI.Text("Open WidgetRail", "controllers.open-heading").Classes("section-heading"),
                SettingsPresentation.Field("Controller shortcut", (UI.Select("Controller shortcut", [
                    new("guide", "Guide", "controllers.open-shortcut.guide", IsSelected: state.Settings.Controllers.OpenShortcut == ControllerOpenShortcut.Guide),
                    new("view-menu", "View + Menu", "controllers.open-shortcut.view-menu", IsSelected: state.Settings.Controllers.OpenShortcut == ControllerOpenShortcut.ViewMenu)
                ], "controllers.open-shortcut").Busy(state.Busy) with { ShowLabel = false }), "Open and close the overlay with the selected shortcut."),
                SettingsPresentation.Field("Overlay keyboard shortcut", UI.Button(
                    (state.Settings.Controllers.EffectiveOverlayShortcut.Enabled ? "" : "Off · ") + state.Settings.Controllers.EffectiveOverlayShortcut.DisplayName + "  ›",
                    "controllers.keyboard-shortcut.edit", "controllers.keyboard-shortcut").Busy(state.Busy).Classes("setting-row"),
                    "Choose a keyboard shortcut to open and close WidgetRail from any application."),
                SettingsPresentation.Field("Save replay shortcut", UI.Button(
                    (state.Settings.Controllers.EffectiveReplaySaveShortcut.Enabled ? "" : "Off · ")+state.Settings.Controllers.EffectiveReplaySaveShortcut.DisplayName+"  ›",
                    "controllers.replay-shortcut.edit","controllers.replay-shortcut").Busy(state.Busy).Classes("setting-row"),
                    "Save the current replay buffer without opening the overlay. Start replay recording in Capture Library first."),
                SettingsPresentation.Field("Tray quick actions", UI.Button("Configure…", "controllers.tray-actions.edit", "controllers.tray-actions")
                    .Classes("setting-row"), "Choose each direction’s action and optional global keyboard shortcut."),
            };
            if (features.HeldDpadScroll) navigation.AddRange([
                UI.Text("Input behavior", "controllers.input-heading").Classes("section-heading"),
                SettingsPresentation.Field("Hold D-pad to scroll", UI.Switch("Hold D-pad to scroll", state.Settings.Controllers.HoldDpadToScroll,
                    "controllers.hold-scroll.toggle", "controllers.hold-scroll", isDisabled: false, showLabel: false).Busy(state.Busy), "Tap to move focus. Hold Up or Down to scroll, then release to focus a visible item.")]);
            var controlLabel = recovery || unsupported || failed ? "Needs attention" : status.State switch
            {
                ControllerControlState.Active => "Active",
                ControllerControlState.Starting => "Starting",
                ControllerControlState.Stopping => "Turning off",
                ControllerControlState.WaitingForController => "Waiting for controller",
                ControllerControlState.PausedForXboxMode when requested => "Paused in Xbox mode",
                ControllerControlState.Unavailable => "Unavailable",
                _ => "Off"
            };
            if (features.ExclusiveControllerControl) navigation.AddRange([
                SettingsPresentation.Field("Exclusive control", (UI.Button(controlLabel + "  ›",
                    "open.controller-help", "controllers.help") with { AccessibilityLabel = $"Exclusive control: {controlLabel}" }).Classes("setting-row"),
                    "Keep overlay controls out of your game and apply Controller Mapper profiles.")]);
            // Draft mode can be remembered even without exclusive controller support.
            navigation.Add(SettingsPresentation.Field("Game keyboard", UI.Button("Reset saved modes…", "controllers.typing.reset", "controllers.typing")
                    .Busy(state.Busy).Classes("setting-row"), "Forget the typing mode for every app. To change one, right-click Game keyboard in Task Switcher or focus it and press X."));
            return SettingsPresentation.View(SettingsPresentation.Header(state),
                SettingsPresentation.PageScope("controllers.page", navigation.ToArray()), "controllers.open-shortcut", "controllers.page");
        }
        if (!features.ExclusiveControllerControl)
            return SettingsPresentation.View(SettingsPresentation.Header(state),
                SettingsPresentation.PageScope("controllers.exclusive.page",
                    UI.Text("Exclusive control", "controllers.exclusive.heading").Classes("page-heading"),
                    UI.Text("Exclusive control is unavailable on this host.", "controllers.help.unavailable").Classes("page-help")),
                "settings.back", "controllers.exclusive.page");
        return SettingsPresentation.View(SettingsPresentation.Header(state),
            SettingsPresentation.PageScope("controllers.exclusive.page", [
                UI.Text("Exclusive control", "controllers.exclusive.heading").Classes("page-heading"),
                toggle,
                UI.Text($"Status - {statusText}", "controllers.status").Classes("settings-status", "controllers-status"),
                .. unsupported && !recovery ? new WidgetElement[] {
                    SettingsPresentation.Field("Compatible output",
                        UI.Button("Use ViGEmBus with Xbox 360", "controllers.output.recover", "controllers.output.recover")
                            .Busy(state.Busy).Classes("setting-row"),
                        "Replaces the saved output only. Your controller profiles and preferred controller are kept.")
                } : [],
                refresh,
                .. OutputFields(state, showPicker, route),
                UI.Text("Required drivers", "controllers.drivers-heading").Classes("section-heading"),
                Driver("HidHide", "controllers.hidhide", status.HidHideReady,
                    "Hides the physical controller from games.", "https://github.com/nefarius/HidHide/releases"),
                showPicker && (route is ControllerOutputRoute.ViiperXbox360 or ControllerOutputRoute.ViiperDualSense ||
                    preference.Backend == ControllerBackend.Viiper || preference.Emulation == EmulatedController.DualSense)
                    ? Driver("VIIPER", "controllers.viiper", status.ViiperReady,
                        "Requires the local VIIPER helper and USBip driver.")
                    : Driver("ViGEmBus", "controllers.vigem", status.ViGEmBusReady,
                        "Provides a virtual Xbox 360 controller. The upstream repository is archived.", "https://github.com/nefarius/ViGEmBus/releases"),
                UI.Text(!status.InputReady ? "Windows controller support is unavailable. Check again before turning this on."
                    : unsupported && status.CanEnable ? "The drivers for ViGEmBus are ready."
                    : !canEnable ? "Exclusive control is unavailable until the required drivers are ready."
                    : "The required drivers are ready.", "controllers.requirements-help").Classes("page-help"),
                UI.Text("Using exclusive control", "controllers.usage-heading").Classes("section-heading"),
                UI.Text("Closing the overlay keeps Exclusive control on. Games use your Controller Mapper layout. You can still navigate WidgetRail and edit profiles with this off.",
                    "controllers.mapping-help").Classes("page-help", "controllers-help"),
                UI.Text("Turn this off if your controller stops working in a game or you notice unexpected input.",
                    "controllers.disable-help").Classes("page-help", "controllers-help"),
                UI.Text("Known issue: a single controller press may register twice in Settings or the Windows app switcher. Turn Exclusive control off if this happens.",
                    "controllers.compatibility-warning").Classes("page-help", "controllers-help", "controllers-warning"),
                UI.Text("Games and apps that are already open may keep using the previous controller setup. Close and reopen them after changing this setting.",
                    "controllers.restart-help").Classes("page-help", "controllers-help")]),
            unsupported && !recovery ? "controllers.output.recover" :
                canChange ? "controllers.exclusive-control" : "controllers.refresh", "controllers.exclusive.page");
    }

    private static IEnumerable<WidgetElement> OutputFields(SettingsPresentationState state, bool show, ControllerOutputRoute route)
    {
        var settings = state.Settings.Controllers;
        var saved = settings.PreferredController is not null;
        if (saved || settings.ExclusiveControl && state.Diagnostics.Controllers.State == ControllerControlState.Active &&
            ControllerSettings.IsControllerKey(state.Diagnostics.Controllers.SelectedController))
        {
            yield return SettingsPresentation.Field("Preferred controller at startup", UI.Switch("Preferred controller at startup", saved,
                saved ? "controllers.preferred.clear" : "controllers.preferred.remember", "controllers.preferred",
                isDisabled: false, showLabel: false).Busy(state.Busy).AddClasses("setting-row"),
                saved ? "Wait for the saved controller at startup. Switching controllers during a session keeps this preference."
                      : "Remember the current controller for future starts. Otherwise, use an available controller.");
        }
        if (!show) yield break;
        var sony = settings.Emulation == EmulatedController.DualSense;
        var next = route switch
        {
            ControllerOutputRoute.ViGEmXbox360 => "ViGEmBus · Xbox 360",
            ControllerOutputRoute.ViiperDualSense => "VIIPER · DualSense",
            ControllerOutputRoute.ViiperXbox360 => "VIIPER · Xbox 360",
            _ => "Unavailable",
        };
        yield return SettingsPresentation.Field("Controller backend", UI.Select("Controller backend", [
            new("auto", "Automatic", "controllers.backend.auto", IsSelected: settings.Backend == ControllerBackend.Automatic),
            new("vigem", "ViGEmBus", "controllers.backend.vigem", IsSelected: settings.Backend == ControllerBackend.ViGEmBus, IsDisabled: sony),
            new("viiper", "VIIPER", "controllers.backend.viiper", IsSelected: settings.Backend == ControllerBackend.Viiper,
                IsDisabled: !state.Diagnostics.Controllers.ViiperSupported)
        ], "controllers.backend").Busy(state.Busy) with { ShowLabel = false },
            settings.ExclusiveControl ? $"Next start · {next}. Turn off and back on to apply." : $"Next start · {next}");
        var status = state.Diagnostics.Controllers;
        var runningSony = status.UsingDualSense &&
            status.State is ControllerControlState.Active or ControllerControlState.WaitingForController;
        var advice = sony
            ? "Use only if a game requires DualSense. Windows menus and UAC prompts may not respond."
            : runningSony
                ? "DualSense is still active. Windows menus and UAC prompts may not respond. Restart Exclusive control to switch."
                : "Use Xbox 360 for Windows menus and UAC prompts, even with a DualSense controller. DualSense output requires VIIPER.";
        yield return SettingsPresentation.Field("Emulated controller", UI.Select("Emulated controller", [
            new("xbox", "Xbox 360 (recommended)", "controllers.emulation.xbox", IsSelected: !sony),
            new("dual", "DualSense (advanced)", "controllers.emulation.dual", IsSelected: sony,
                IsDisabled: !state.Diagnostics.Controllers.ViiperSupported || settings.Backend == ControllerBackend.ViGEmBus)
        ], "controllers.emulation").Busy(state.Busy) with { ShowLabel = false }, advice);
    }

    private static WidgetElement Driver(string name, string id, bool ready, string help, string? releases = null)
    {
        var items = new List<WidgetElement>
        {
            UI.Text($"{name}: {(ready ? "Ready" : "Unavailable")}", id + ".status",
                $"{name} driver {(ready ? "ready" : "unavailable")}"),
            UI.Text(help, id + ".help", help).Classes("page-help")
        };
        if (releases is not null)
            items.Add(UI.Button("View GitHub releases ↗", id + ".releases", id + ".releases")
                .OpenIntent(WidgetIntentContracts.Web, WidgetIntentPayload.Web(releases))
                .Classes("secondary-button") with { AccessibilityLabel = $"View {name} releases on GitHub" });
        return UI.Stack(id, items.ToArray()).Classes("controller-driver");
    }
}
