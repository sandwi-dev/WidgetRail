using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using WidgetRail.WidgetProtocol;
using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // Real Settings worker, broker, preference storage and UI controls; only the
    // native controller boundary is fake. Never connects a physical input stream.
    internal void EnableExclusiveControlValidation(string path, PlatformInputPump mockPump, ReplayNativePlatform backend)
    {
        var resultDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var profile = Path.GetFullPath(options.SettingsRoot);
        if (!profile.StartsWith(resultDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(profile, PlatformSettingsPaths.CreateDefault().RootDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Exclusive-control validation requires an isolated SettingsRoot below its result directory.");
        var started = false;
        Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            var checks = new List<string>();
            var store = new PlatformSettingsStore(new(profile));
            PlatformSettingsDocument? original = null;
            Exception? failure = null;
            Exception? pumpFailure = null;
            mockPump.Failed += error => pumpFailure = error;
            try
            {
                // A cold isolated installation can still be admitting its
                // catalog. Do not mistake the connecting view for recovery.
                if (startup is not null) await startup;
                var discoveryBackend = new ReplayNativePlatform { FastGuidePolling = false };
                var toggles = 0;
                using (var discovery = new PlatformInputPump(DispatcherQueue, (nint)hostWindow, discoveryBackend, path + ".discovery.log"))
                {
                    discovery.ToggleRequested += () => toggles++;
                    await Task.Delay(1250);
                    Check(discoveryBackend.GuidePollCalls is >=1 and <=2 && discoveryBackend.ReadControllerCalls == 0,
                        "hidden startup discovers XInput once per second without reading ordinary navigation");
                    discoveryBackend.FastGuidePolling = true; // Read succeeded; no GameInput notification.
                    await Task.Delay(1250);
                    var polls = discoveryBackend.GuidePollCalls;
                    await Task.Delay(200);
                    Check(discoveryBackend.GuidePollCalls >= polls + 3,
                        "successful discovery promotes Guide cadence without a device notification");
                    discoveryBackend.Toggle();
                    await Until(() => toggles == 1);
                    await Task.Delay(200);
                    Check(toggles == 1, "one queued Guide edge delivers one toggle while hidden");
                    discovery.SetVisible(true);
                    discoveryBackend.Toggle();
                    await Until(() => toggles == 2);
                    Check(toggles == 2, "Guide remains available while the overlay is visible");
                    discovery.SetVisible(false);
                    discoveryBackend.FastGuidePolling = false;
                    await Task.Delay(100);
                    polls = discoveryBackend.GuidePollCalls;
                    await Task.Delay(1250);
                    Check(discoveryBackend.GuidePollCalls - polls is >=1 and <=2,
                        "disconnect returns to bounded discovery while hidden");
                }
                var stoppedPolls = discoveryBackend.GuidePollCalls;
                await Task.Delay(1100);
                Check(discoveryBackend.DestroyCalls == 1 && discoveryBackend.GuidePollCalls == stoppedPolls,
                    "disposing the input owner stops the discovery timer");
                original = await store.LoadAsync();
                Check(!original.Controllers.ExclusiveControl, "isolated profile starts with exclusive control off");
                if (startup is not null) await startup;
                await SelectAsync("settings", true);
                await Until(() => Find("Widget.category.controllers") is Control { IsEnabled: true } && MainFocusEnabled);
                await Invoke("Widget.category.controllers");
                await Until(() => Find("Widget.controllers.help") is Control { IsEnabled: true });
                await Invoke("Widget.controllers.help");
                await Until(() => Find("Widget.controllers.exclusive-control") is Control { IsEnabled: true } && StatusContains("Off"));
                Check(TextContains("Widget.controllers.hidhide.status", "Ready") && TextContains("Widget.controllers.vigem.status", "Ready"),
                    "actual Controllers page displays native prerequisite readiness and actionable exclusive control");
                if (Environment.GetCommandLineArgs().Contains("--verify-driver-links"))
                {
                    var window = (MainWindow)App.Window!;
                    var requests = new List<Uri>();
                    window.CaptureDriverLaunches(requests);
                    var before = backend.ExclusiveControlCalls;
                    if (Environment.GetCommandLineArgs().Contains("--internal-driver-links"))
                    {
                        const string browserId = "widgetrail.samples.browser";
                        await Until(() => catalogItems.Any(item => item.Id == browserId));
                        foreach (var (button, repo, navigation) in new[] { ("hidhide", "HidHide", 2), ("vigem", "ViGEmBus", 3) })
                        {
                            var target = "Widget.controllers." + button + ".releases";
                            await FocusReady(target);
                            if (navigation == 2) NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Enter);
                            else
                            {
                                // PlatformInputPump supplies current level as well as
                                // edges. Feed the same idle, press, release sequence.
                                var owned = shellGestures.Owns(ControllerButton.A);
                                var frame = ControllerFrame.Create();
                                frame.Connected = 1;
                                Receive(frame);
                                Check(!shellGestures.Owns(ControllerButton.A),
                                    $"Neutral after keyboard launch allows new A press (prior claim={owned})");
                                frame.PressedButtons = frame.State.Buttons = 0x1000;
                                Receive(frame);
                                frame.PressedButtons = frame.State.Buttons = 0;
                                frame.ReleasedButtons = 0x1000;
                                Receive(frame);
                            }
                            WebBrowserDocument? Document(ViewNode node) =>
                                node.WebBrowser ?? node.Children.Select(Document).FirstOrDefault(value => value is not null);
                            await Until(() => requests.Count > 0 || HostChoiceActive ||
                                (activeWidget == browserId && !switching && surface?.CurrentBinding is { } binding &&
                                    Document(binding.View.Root)?.Url == "https://github.com/nefarius/" + repo + "/releases"));
                            Check(requests.Count == 0 && !HostChoiceActive && activeWidget == browserId &&
                                Document(surface!.CurrentBinding!.View.Root)?.NavigationId == navigation,
                                $"{repo} reached the installed Browser once without external handoff");
                            await SelectAsync("settings", true);
                            await Until(() => MainFocusEnabled && activeWidget == "settings" &&
                                Find(target) is Control { IsLoaded:true, IsEnabled:true });
                        }
                        Check((await store.LoadAsync()).Controllers == original.Controllers &&
                            backend.ExclusiveControlCalls == before, "Returning from Browser did not change controller settings");
                        return;
                    }
                    async Task MoveToLink(NavigationDirection direction, string id)
                    {
                        var frame = ControllerFrame.Create();
                        frame.Connected = 1;
                        frame.DpadNavigation = new() { Direction = direction, Phase = NavigationPhase.Pressed };
                        Receive(frame);
                        await Until(() => Find(id) is Control link && link.IsLoaded &&
                            ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), link));
                        Check(true, $"D-pad {direction} reaches {id}");
                    }
                    var hidhide = await FocusReady("Widget.controllers.hidhide.releases");
                    // Reproduce a late focus notification in the exact interval
                    // between Enter and its queued focus callback. The same
                    // RememberFocus path runs when capturing the live page.
                    var presenter = surface!;
                    var fallback = (Control)Find("Widget.settings.back")!;
                    var other = (Control)Find("Widget.controllers.vigem.releases")!;
                    foreach (var chooseOther in new[] { false, true })
                    {
                        presenter.SetAutomaticFocusEnabled(false);
                        Check(fallback.Focus(FocusState.Keyboard), "Native fallback focused while suspended");
                        presenter.SetAutomaticFocusEnabled(true);
                        presenter.Enter(restoreNativeFocus:true);
                        if (chooseOther) Check(other.Focus(FocusState.Keyboard), "New focus choice during return");
                        var expected = chooseOther ? other : hidhide;
                        var saved = presenter.CapturePresentationState();
                        Check(saved?.Focus.Any(item => item.Scope == "controllers.exclusive.page" &&
                            "Widget." + item.Id == AutomationProperties.GetAutomationId(expected)) == true,
                            chooseOther ? "New choice supersedes entry" : "Delayed fallback cannot replace entry");
                        await Task.Delay(150);
                        Check(ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), expected), "Settled on the intended control");
                    }
                    await MoveToLink(NavigationDirection.Up, "Widget.controllers.hidhide.releases");
                    await MoveToLink(NavigationDirection.Down, "Widget.controllers.vigem.releases");
                    await MoveToLink(NavigationDirection.Up, "Widget.controllers.hidhide.releases");
                    Check(AutomationProperties.GetName(hidhide) == "View HidHide releases on GitHub",
                        "Accessible HidHide action");
                    await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                    await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                    await Until(() => hostChoiceDialog is { IsLoaded: true });
                    Check(requests.Count == 1 && requests[0].AbsoluteUri == "https://github.com/nefarius/HidHide/releases" &&
                        hostChoiceDialog!.Title?.ToString() == "Could not open browser",
                        $"Controller requested HidHide once and launch failure is visible (calls={requests.Count}, title={hostChoiceDialog?.Title})");
                    hostChoiceDialog!.ControllerAdmission.Observe(new() { Connected = 1 }, ownsInput: true);
                    hostChoiceDialog.Handle(ControllerButton.B, ControllerEventPhase.Pressed);
                    await Until(() => !HostChoiceActive && MainFocusEnabled && !switching);
                    // The resumed worker may replace the original native button.
                    // Assert the live control in this scope, after dialog teardown.
                    string FocusedId() => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused
                        ? AutomationProperties.GetAutomationId(focused) : "none";
                    var immediate = FocusedId();
                    await Task.Delay(400);
                    var currentLink = Find("Widget.controllers.hidhide.releases");
                    Check(currentLink is Control { IsLoaded: true, IsEnabled:true } &&
                        ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), currentLink),
                        $"Back restores the failed link (immediate={immediate}, settled={FocusedId()}, " +
                        $"sameButton={currentLink == hidhide}, scope={surface?.CurrentBinding?.View.ActiveInputScopeId})");
                    var vigem = await FocusReady("Widget.controllers.vigem.releases");
                    Check(AutomationProperties.GetName(vigem) == "View ViGEmBus releases on GitHub",
                        "Accessible ViGEmBus action");
                    var point = new Windows.Foundation.Point(vigem.ActualWidth * .5, vigem.ActualHeight * .5);
                    await Until(() => VisualTreeHelper.FindElementsInHostCoordinates(
                        vigem.TransformToVisual(null).TransformPoint(point), surface).Contains(vigem));
                    await NativeContextProbeInput.LeftClickAsync(vigem, point);
                    await Until(() => !window.AppWindow.IsVisible || HostChoiceActive);
                    Check(!HostChoiceActive && requests.Count == 2 &&
                        requests[1].AbsoluteUri == "https://github.com/nefarius/ViGEmBus/releases",
                        "One pointer activation hands off the ViGEmBus release page and closes the overlay");
                    window.ShowOverlay();
                    await Until(() => visible && MainFocusEnabled && activeWidget == "settings");
                    Check((await store.LoadAsync()).Controllers == original.Controllers &&
                        backend.ExclusiveControlCalls == before, "Neither action changes controller settings");
                    return;
                }
                await FocusReady("Widget.controllers.hidhide.releases");
                await FocusReady("Widget.controllers.vigem.releases");
                Check(backend.ExclusiveControlCalls == 1 && backend.ExclusiveControlRequests[0] == 0,
                    "initial off receipt checks native recovery of policy left by a crashed owner");
                backend.ControllerPrerequisiteFlags = 0;
                await Until(() => Find("Widget.controllers.exclusive-control") is Control { IsEnabled: false } &&
                    TextContains("Widget.controllers.hidhide.status", "Unavailable") && TextContains("Widget.controllers.vigem.status", "Unavailable"));
                Check(backend.ExclusiveControlCalls == 1, "missing prerequisites disable enablement without additional policy changes");
                backend.ControllerPrerequisiteFlags = 7;
                await Until(() => Find("Widget.controllers.exclusive-control") is Control { IsEnabled: true });

                await Invoke("Widget.controllers.exclusive-control");
                await Settled(true, PlatformControllerControlState.Active, 1);
                await Until(() => StatusContains("Active"));
                var enabled = (await store.LoadAsync()).Controllers;
                Check(enabled.Revision > original.Controllers.Revision, "Settings persists a new enable revision through production broker");
                mockPump.ApplyControllerControlPreference(enabled);
                await Task.Delay(1200);
                Check(backend.ExclusiveControlCalls == 2, "repeated status exchanges and duplicate revisions do not reapply enable");
                await Invoke("Widget.settings.back");
                await Until(() => Find("Widget.controllers.open-shortcut") is Control { IsEnabled: true });
                await Choose("open-shortcut", enabled.OpenShortcut == ControllerOpenShortcut.Guide ? "view-menu" : "guide");
                await UntilAsync(async () => (await store.LoadAsync()).Controllers.OpenShortcut != enabled.OpenShortcut);
                await Task.Delay(1200);
                Check(backend.ExclusiveControlCalls == 2, "changing the ordinary opening shortcut does not reapply isolation");
                await Invoke("Widget.controllers.help");

                await Until(() => Find("Widget.controllers.exclusive-control") is Control { IsEnabled: true });
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(false, PlatformControllerControlState.Off, 2);
                await Until(() => StatusContains("Off"));
                Check(backend.ExclusiveControlRequests.SequenceEqual(new uint[] { 0, 1, 0 }), "actual switch enables and disables the same native owner exactly once");

                backend.ExclusiveControlResult = PlatformStatus.ControllerIsolationUnavailable;
                backend.FailedControlState = PlatformControllerControlState.Failed;
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(true, PlatformControllerControlState.Failed, 3);
                await Until(() => StatusContains("Normal controller input has been restored") && Find("Widget.controllers.exclusive-control") is Control { IsEnabled: true });
                var failedRevision = (await store.LoadAsync()).Controllers.Revision;
                Check(pumpFailure is null && backend.DestroyCalls == 0, "expected setup failure retains the controller owner and Settings retry control");
                backend.ExclusiveControlResult = PlatformStatus.Ok;
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(true, PlatformControllerControlState.Active, 4);
                Check((await store.LoadAsync()).Controllers.Revision > failedRevision, "explicit Settings retry creates a new revision even while intent remains enabled");
                await Until(() => StatusContains("Active"));
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(false, PlatformControllerControlState.Off, 5);
                await Until(() => StatusContains("Off"));

                backend.ExclusiveControlResult = PlatformStatus.ControllerIsolationUnavailable;
                backend.FailedControlState = PlatformControllerControlState.RecoveryRequired;
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(true, PlatformControllerControlState.RecoveryRequired, 6);
                await Until(() => StatusContains("needs to be restored") && Find("Widget.controllers.refresh") is Control { IsEnabled: true });
                mockPump.SetVisible(true);
                var blockedReads = backend.ReadControllerCalls;
                await Task.Delay(100);
                Check(mockPump.PrepareShow() && backend.ReadControllerCalls == blockedReads && backend.DestroyCalls == 0,
                    "recovery-required owner remains alive and keyboard-openable while polling is blocked");
                Check(mockPump.AcquireForeground(), "native foreground acquisition remains available during controller recovery");
                var recoveryRevision = (await store.LoadAsync()).Controllers.Revision;
                await Invoke("Widget.controllers.refresh");
                await Settled(false, PlatformControllerControlState.Off, 7);
                await Until(() => backend.ReadControllerCalls > blockedReads && StatusContains("Off"));
                Check((await store.LoadAsync()).Controllers.Revision > recoveryRevision && pumpFailure is null,
                    "Restore controller access persists a new off revision and resumes ordinary polling");
                backend.PrepareVisibleResult = PlatformStatus.ControllerIsolationUnavailable;
                Check(!mockPump.PrepareShow() && backend.DestroyCalls == 0, "neutral-entry timeout cancels opening without disposing the owner");
                backend.PrepareVisibleResult = PlatformStatus.Ok;
                Check(mockPump.PrepareShow() && pumpFailure is null, "a later opening can succeed on the retained owner");
                backend.ExclusiveControlResult = PlatformStatus.Ok;
                backend.ControllerPrerequisiteFlags = 31;
                await Until(() => Find("Widget.controllers.backend") is Control { IsEnabled: true });
                await Choose("backend", "viiper");
                await UntilAsync(async () => (await store.LoadAsync()).Controllers.Backend == ControllerBackend.Viiper);
                await Choose("emulation", "dual");
                await UntilAsync(async () => (await store.LoadAsync()).Controllers.Emulation == EmulatedController.DualSense);
                await Until(() => TextContains("Widget.controllers.viiper.status", "Ready") &&
                    TextContains("Widget.controllers.emulation.row.description", "UAC prompts may not respond"));
                await FocusReady("Widget.controllers.emulation");
                await CaptureSettingsListAsync(surface!, path + ".dual.png");
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(true, PlatformControllerControlState.Active, 8);
                await Until(() => StatusContains("VIIPER") && StatusContains("DualSense"));
                Check(backend.RequestedOutput == PlatformControllerOutput.ViiperDualSense, "selected DualSense reaches the native owner");
                await Invoke("Widget.controllers.preferred");
                await UntilAsync(async () => (await store.LoadAsync()).Controllers.PreferredController is not null);
                await Choose("emulation", "xbox");
                await UntilAsync(async () => (await store.LoadAsync()).Controllers.Emulation == EmulatedController.Xbox360);
                await Task.Delay(1200);
                Check(TextContains("Widget.controllers.emulation.row.description", "still active"), "warning stays while DualSense output is still active");
                Check(backend.ExclusiveControlCalls == 9 && StatusContains("DualSense"), "changing emulation defers until next start");
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(false, PlatformControllerControlState.Off, 9);
                await Until(() => StatusContains("Off"));
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(true, PlatformControllerControlState.Active, 10);
                await Until(() => StatusContains("Xbox 360"));
                await Until(() => TextContains("Widget.controllers.emulation.row.description", "even with a DualSense"));
                Check(backend.RequestedOutput == PlatformControllerOutput.ViiperXbox360 &&
                    backend.PreferredKey == string.Concat(Enumerable.Repeat("AB", 32)), "deferred output and preferred controller reach the next start");
                await Invoke("Widget.controllers.preferred");
                await UntilAsync(async () => (await store.LoadAsync()).Controllers.PreferredController is null);
                await Until(() => TextContains("Widget.controllers.preferred.row.description", "Remember the current controller"));
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(false, PlatformControllerControlState.Off, 11);
                // Same profile on a release host. Only the test backend's
                // capabilities change, never touch the user's drivers.
                backend.ControllerPrerequisiteFlags = 7;
                await Until(() => Find("Widget.controllers.output.recover") is Control { IsEnabled: true });
                Check(Find("Widget.controllers.backend") is null && Find("Widget.controllers.emulation") is null &&
                    Find("Widget.controllers.exclusive-control") is Control { IsEnabled: false } &&
                    StatusContains("saved VIIPER"), "unavailable output offers recovery without unusable selectors");
                await FocusReady("Widget.controllers.output.recover");
                await CaptureSettingsListAsync(surface!, path + ".recovery.png");
                await Invoke("Widget.controllers.output.recover");
                await UntilAsync(async () => (await store.LoadAsync()).Controllers.Backend == ControllerBackend.ViGEmBus);
                await Until(() => Find("Widget.controllers.output.recover") is null &&
                    Find("Widget.controllers.exclusive-control") is Control { IsEnabled: true });
                Check(backend.ExclusiveControlCalls == 12, "choosing a compatible output does not start the controller");
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(true, PlatformControllerControlState.Active, 12);
                Check(backend.RequestedOutput == PlatformControllerOutput.ViGEmXbox360,
                    "explicit retry selects ViGEmBus with Xbox output");
                await Until(() => StatusContains("Active"));
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(false, PlatformControllerControlState.Off, 13);
                await Until(() => StatusContains("Off"));
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(true, PlatformControllerControlState.Active, 14);
                var beforeXbox = (await store.LoadAsync()).Controllers;
                mockPump.SetXboxMode(true);
                mockPump.SetXboxMode(true);
                await Settled(true, PlatformControllerControlState.Off, 15);
                await Until(() => StatusContains("Paused in Xbox mode"));
                Check((await store.LoadAsync()).Controllers.Revision == beforeXbox.Revision,
                    "Xbox mode pauses the actual Settings status without changing the saved preference");
                mockPump.SetXboxMode(false);
                await Settled(true, PlatformControllerControlState.Active, 16);
                await Until(() => StatusContains("Active"));
                mockPump.SetXboxMode(true);
                await Until(() => StatusContains("Paused in Xbox mode"));
                await Invoke("Widget.controllers.exclusive-control");
                await Settled(false, PlatformControllerControlState.Off, 18);
                mockPump.SetXboxMode(false);
                await Until(() => StatusContains("Off"));
                Check(backend.ExclusiveControlCalls == 19, "Turning off while paused cancels desktop resume");

                var hiddenBackend = new ReplayNativePlatform { ControllerPrerequisiteFlags = 7, ExclusiveControlResult = PlatformStatus.Ok };
                using (var hidden = new PlatformInputPump(DispatcherQueue, (nint)hostWindow, hiddenBackend, path + ".xbox.log"))
                {
                    var delayed = new TaskCompletionSource<ControllerSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var reads = 0;
                    hidden.SetXboxMode(true);
                    hidden.InitializeControllerSettings(() => ++reads == 2 ? delayed.Task : Task.FromResult(beforeXbox));
                    Check((await hidden.ReadControllerControlAsync(lifetime.Token)).State == PlatformDiagnostics.ControllerControlState.PausedForXboxMode &&
                        hiddenBackend.ExclusiveControlRequests.SequenceEqual(new uint[] { 0 }), "Hidden Xbox startup performs only recovery");
                    hidden.SetXboxMode(false);
                    hidden.SetXboxMode(true);
                    delayed.SetResult(beforeXbox);
                    await Task.Yield();
                    Check(hiddenBackend.ExclusiveControlCalls == 1, "A late desktop read cannot start in Xbox mode");
                    hidden.SetXboxMode(false);
                    Check(hiddenBackend.ExclusiveControlRequests.SequenceEqual(new uint[] { 0, 1 }), "Hidden desktop return resumes once");
                }
                var coldBackend = new ReplayNativePlatform { ControllerPrerequisiteFlags = 7, ExclusiveControlResult = PlatformStatus.Ok };
                using (var cold = new PlatformInputPump(DispatcherQueue, (nint)hostWindow, coldBackend, path + ".cold.log"))
                {
                    var preference = new TaskCompletionSource<ControllerSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
                    cold.InitializeControllerSettings(() => preference.Task);
                    var report = cold.ReadControllerControlAsync(lifetime.Token);
                    Check(!report.IsCompleted, "first broker status waits for the saved startup preference");
                    preference.SetResult(new() { ExclusiveControl = true, Revision = 4, OpenShortcut = ControllerOpenShortcut.Guide });
                    var status = await report;
                    Check(!cold.IsActive && status.State == PlatformDiagnostics.ControllerControlState.Active &&
                        coldBackend.ExclusiveControlRequests.SequenceEqual(new uint[] { 1 }),
                        "saved exclusive control initializes once while the overlay and widget service stay unopened");

                    var center = EnsureNotificationCenter();
                    await center.Ready;
                    HideNotificationBanner();
                    uint requestedSwitch = 0;
                    cold.ControllerSwitchRequested += ticket => requestedSwitch = ticket;
                    coldBackend.ReportControllerEvent(PlatformEventKind.ControllerSwitchRequested, 165);
                    await Until(() => requestedSwitch != 0);
                    Check(requestedSwitch == 165 && !cold.IsActive, "replacement request reaches the host with its original ticket");
                    var activeNotices = 0;
                    cold.ExclusiveControlActivated += () => { ++activeNotices; NotifyExclusiveControlActive(); };
                    cold.ExclusiveControlPaused += NotifyExclusiveControlPaused;
                    coldBackend.ReportControllerEvent(PlatformEventKind.ExclusiveControlActivated);
                    await Until(() => activeNotices == 1 && notificationBanner?.IsVisible == true &&
                        notificationBannerState.Visible.Count == 1);
                    var active = notificationBannerState.Visible.Single();
                    Check(active.Entry.Title == "Exclusive control active" && active.Entry.Body.Contains("restart the game") &&
                        !active.Entry.Pending && !notificationBanner!.Interactive, "activation is informational, banner only and non-activating");
                    HideNotificationBanner();
                    coldBackend.ReportControllerEvent(PlatformEventKind.ExclusiveControlActivated);
                    await Until(() => activeNotices == 2 && notificationBanner?.IsVisible == true);
                    Check(notificationBannerState.Visible.Count == 1, "reconnect with the same key still displays one banner");
                    HideNotificationBanner();
                    var master = center.Preferences.Get("settings");
                    try
                    {
                        await center.Preferences.SetAsync("settings", Notifications.NotificationPresentation.Off, lifetime.Token);
                        coldBackend.ReportControllerEvent(PlatformEventKind.ExclusiveControlActivated);
                        await Until(() => activeNotices == 3);
                        Check(notificationBannerState.Visible.Count == 0 && !notificationBanner!.IsVisible,
                            "disabled Settings notices suppress activation banners");
                    }
                    finally { await center.Preferences.SetAsync("settings", master, CancellationToken.None); }
                    coldBackend.ControlState = PlatformControllerControlState.Failed;
                    coldBackend.ReportControllerEvent(PlatformEventKind.ExclusiveControlPaused);
                    await Until(() => notificationBanner?.IsVisible == true && notificationBannerState.Visible.Count == 1);
                    cold.ApplyControllerControlPreference(await preference.Task);
                    Check(coldBackend.ExclusiveControlCalls == 1 && notificationBannerState.Visible.Single().Entry.Title == "Exclusive control paused",
                        "one pause banner without automatic enablement replay");
                    HideNotificationBanner();
                }
                Check(coldBackend.DestroyCalls == 1, "hidden-startup controller owner retires through normal cleanup");
            }
            catch (Exception error) { failure = error; }
            finally
            {
                mockPump.SetVisible(false);
                if (original is not null)
                {
                    try { await store.ReplaceAsync(original); }
                    catch (Exception error) { failure ??= error; }
                }
                backend.ExclusiveControlResult = PlatformStatus.Ok;
                backend.SetExclusiveControl(1, 0); // Explicitly fake boundary cleanup only.
                Directory.CreateDirectory(resultDirectory);
                File.WriteAllText(path, JsonSerializer.Serialize(new
                {
                    passed = failure is null, checks, error = failure?.ToString(),
                    requests = backend.ExclusiveControlRequests, nativeBackend = nameof(ReplayNativePlatform),
                    profile, physicalInput = false
                }));
            }

            void Check(bool condition, string description)
            {
                if (!condition) throw new InvalidOperationException(description);
                checks.Add(description);
            }
            async Task Choose(string field, string choice)
            {
                var id = "Widget.controllers." + field;
                var option = id + ".Option." + choice;
                await Invoke(id);
                await Until(() => Popup(option) is Control { IsLoaded: true, IsEnabled: true } &&
                    FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused &&
                    AutomationProperties.GetAutomationId(focused).StartsWith(id + ".Option.", StringComparison.Ordinal));
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(Popup(option)!);
                ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
                await Until(() => surface is { HasTransientControl: false } && Popup(option) is null);
            }
            async Task Settled(bool requested, PlatformControllerControlState state, int calls)
            {
                ++calls; // First Off receipt performs startup recovery before these user actions.
                await UntilAsync(async () => (await store.LoadAsync()).Controllers.ExclusiveControl == requested &&
                    backend.ControlState == state && backend.ExclusiveControlCalls >= calls);
                Check(backend.ExclusiveControlCalls == calls, $"request {calls} applied once and reported {state}");
            }
            FrameworkElement? Find(string id) => surface is null ? null : Descendants(surface).OfType<FrameworkElement>()
                .FirstOrDefault(element => AutomationProperties.GetAutomationId(element) == id);
            FrameworkElement? Popup(string id) => VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot)
                .SelectMany(p => Descendants(p.Child)).OfType<FrameworkElement>()
                .FirstOrDefault(element => AutomationProperties.GetAutomationId(element) == id);
            bool TextContains(string id, string text) => Find(id) is TextBlock block && block.Text.Contains(text, StringComparison.OrdinalIgnoreCase);
            bool StatusContains(string text) => TextContains("Widget.controllers.status", text);
            async Task<Control> FocusReady(string id)
            {
                await Until(() => MainFocusEnabled && surface is { HasTransientControl: false } &&
                    Find(id) is Control { IsHitTestVisible: true, IsLoaded: true, IsEnabled: true, ActualWidth: > 0, ActualHeight: > 0 });
                var control = (Control)Find(id)!;
                Check(control.Focus(FocusState.Keyboard), $"keyboard focus reaches {id}");
                control.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                await Until(() =>
                {
                    var bounds = control.TransformToVisual(surface).TransformBounds(new(0, 0, control.ActualWidth, control.ActualHeight));
                    return bounds.Top >= -1 && bounds.Bottom <= surface!.ActualHeight + 1 && MainFocusEnabled &&
                        ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), control);
                });
                return control;
            }
            async Task Invoke(string id)
            {
                var element = await FocusReady(id);
                if (id == "Widget.controllers.exclusive-control")
                {
                    Check(await surface!.HandleControllerButtonAsync(ControllerButton.A), "controller activates exclusive control");
                    await surface.HandleControllerButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                    return;
                }
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(element);
                if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) toggle.Toggle();
                else if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
                else throw new InvalidOperationException("Missing activation pattern " + id);
            }
            Task Until(Func<bool> condition) => UntilAsync(() => Task.FromResult(condition()));
            async Task UntilAsync(Func<Task<bool>> condition)
            {
                var deadline = Environment.TickCount64 + 20000;
                while (!await condition())
                {
                    if (RecoveryVisible || validationFailure is not null || pumpFailure is not null)
                        throw new InvalidOperationException($"Exclusive-control validation failed (recovery={RecoveryVisible}, message={Status.Text})", validationFailure ?? pumpFailure);
                    if (Environment.TickCount64 > deadline)
                        throw new TimeoutException($"Exclusive-control validation did not settle; state={backend.ControlState}, calls={backend.ExclusiveControlCalls}");
                    await Task.Delay(25);
                }
            }
        };
        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var node in Descendants(VisualTreeHelper.GetChild(root, i))) yield return node;
        }
    }
}
