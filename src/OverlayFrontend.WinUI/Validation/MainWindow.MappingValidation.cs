using System.Text.Json;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    // The runner opens two isolated test executables with identical window
    // titles. Neither activation nor controller input is synthesized here.
    private void ValidateForegroundMapping(OverlayShellPage page, string result)
    {
        var root = page.ControllerTestProfile(result);
        var started = false;
        page.Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            var checks = new List<string>();
            string? error = null;
            var stage = "initialize";
            try
            {
                if (input is not null || File.Exists(new ControllerProfileStore(new(root)).FilePath))
                    throw new InvalidOperationException("A fresh profile and simulated input are required.");
                await Task.Delay(1200);
                var backend = new ReplayNativePlatform { ControlState = PlatformControllerControlState.Active };
                input = new(DispatcherQueue, WinRT.Interop.WindowNative.GetWindowHandle(this), backend, result + ".log");
                InitializeMapping(page, root);
                var store = mappingStore!;
                File.WriteAllText(result + ".ready", "");
                stage = "wait for controller probe A";
                await Until(() => mappingWindows.CaptureForegroundTarget() is { } window &&
                    mappingWindows.ResolveControllerApplication(window)?.DisplayName == "WRailControllerProbeA");
                var first = mappingWindows.CaptureForegroundTarget()!;
                var app = mappingWindows.ResolveControllerApplication(first)!;
                if (app.DisplayName != "WRailControllerProbeA" ||
                    mappingWindows.IsCurrent(first with { ProcessCreated = first.ProcessCreated + 1 }) ||
                    mappingWindows.ResolveControllerApplication(first with { ProcessId = 0 }) != null)
                    throw new InvalidOperationException("Stale foreground identity accepted.");
                checks.Add("Resolved exact external process, rejected recycled PID and start time");
                var layout = ControllerLayout.Default.Assign(ControllerButton.B, ControllerButton.RightStick, true);
                var profile = new ControllerProfile(Guid.NewGuid(), "Test", layout);
                var targetApp = new ControllerApplication(app.Key, app.DisplayName);
                var saved = await store.SaveAsync(Guid.Empty, profile, targetApp);
                var notices = page.MappingTestNotifications;
                await notices.Ready;
                var count = 0;
                notices.BannerRequested += (entry, _) => { if (entry.Widget == "controller-mapper") count++; };
                SetMappingControl(true);
                stage = "first automatic mapping";
                await Until(() => backend.GameplayMap.SequenceEqual(layout.Compile()));
                await Until(() => page.MappingBannerVisible("Controller layout active", "Test · WRailControllerProbeA"));
                if (count != 1 || !mappingWindows.IsExactForeground(first))
                    throw new InvalidOperationException("Initial layout banner duplicated or took foreground");
                checks.Add("Automatic activation showed one non-activating banner with layout and app");
                ReconcileMapping(page);
                ApplyLayout(null); // temporary reset during handoff, not a new foreground selection
                await RefreshProfilesAsync(page);
                if (count != 1 || !backend.GameplayMap.SequenceEqual(layout.Compile()))
                    throw new InvalidOperationException("Same profile reapplication notified or lost its map");
                checks.Add("Repeated observation and same-app handoff kept the original notice");
                var ticket = mappingContext.Ticket;
                stage = "foreground hint before activation";
                var own = WinRT.Interop.WindowNative.GetWindowHandle(this);
                var observed = mappingObservation;
                void Announce(nint hwnd) => mappingEvent!(mappingHook, 3, hwnd, 0, 0, 0, 0);
                Announce(own);
                await Until(() => mappingObservation > observed);
                if (!mappingWindows.IsExactForeground(first) || backend.GameplayMap.Length != 0 ||
                    count != 1 || confirmedProfile != profile.Id)
                    throw new InvalidOperationException("A disputed foreground left the old map active or announced a switch.");
                // The hinted window never takes foreground. Fall back to a
                // verified current app without a second activation event.
                await Until(() => backend.GameplayMap.SequenceEqual(layout.Compile()));
                if (count != 1 || mappingContext.Ticket != ticket || appliedAppKey != app.Key)
                    throw new InvalidOperationException("An obsolete hint changed the confirmed app or banner.");
                observed = mappingObservation;
                Announce(own);
                Announce((nint)(nuint)first.Handle);
                await Until(() => mappingObservation > observed);
                if (!backend.GameplayMap.SequenceEqual(layout.Compile()) || count != 1)
                    throw new InvalidOperationException("An earlier hint replaced the latest queued foreground.");
                checks.Add("Delayed and superseded foreground events preserved the confirmed app without a false banner");
                var beforeSwitch = mappingObservation;
                File.WriteAllText(result + ".other", "");
                stage = "second app automatic reset";
                try
                {
                    await Until(() => mappingContext.Name == "WRailControllerProbeB" && backend.GameplayMap.Length == 0);
                }
                catch (TimeoutException)
                {
                    var actual = mappingWindows.CaptureForegroundTarget();
                    var isB = actual != null && mappingWindows.ResolveControllerApplication(actual)?.DisplayName == "WRailControllerProbeB";
                    throw new TimeoutException($"Expected probe B. Foreground={isB}, observed={actual == mappingWindow}, " +
                        $"observer={mappingHook != 0}, active={mappingActive}, visible={mappingOverlay}, " +
                        $"queued={mappingQueued}, observations={mappingObservation - beforeSwitch}, map={backend.GameplayMap.Length}.");
                }
                if (ticket == mappingContext.Ticket) throw new InvalidOperationException("Same ticket across windows.");
                await Until(() => page.MappingBannerVisible("Default controls restored", "WRailControllerProbeB"));
                if (count != 2) throw new InvalidOperationException("Wrong default transition count");
                checks.Add("An unrelated executable with the same title restored default controls and replaced the banner");
                var otherApp = new ControllerApplication(mappingContext.Key!, mappingContext.Name!);
                File.WriteAllText(result + ".back", "");
                stage = "foreground returns";
                await Until(() => backend.GameplayMap.SequenceEqual(layout.Compile()));
                if (ticket == mappingContext.Ticket) throw new InvalidOperationException("Reused the previous visit ticket.");
                await Until(() => page.MappingBannerVisible("Controller layout active", "Test · WRailControllerProbeA"));
                if (count != 3) throw new InvalidOperationException("Wrong auto-return count");
                checks.Add("New instance resolved same profile with fresh ticket and one return banner");
                stage = "shared profile across two applications";
                saved = await store.AssignAsync(saved.Revision, otherApp, profile.Id);
                await RefreshProfilesAsync(page);
                foreach (var (signal, target) in new[] { ("shared", otherApp), ("return", targetApp) })
                {
                    var previousVisit = mappingContext.Ticket;
                    File.WriteAllText(result + "." + signal, "");
                    await Until(() => mappingContext.Key == target.Key && appliedAppKey == target.Key &&
                        mappingContext.Ticket != previousVisit && backend.GameplayMap.SequenceEqual(layout.Compile()));
                    if (count != 3) throw new InvalidOperationException("Switching apps sharing a profile announced " + target.Name);
                }
                checks.Add("Two different apps sharing one profile kept the map and requested no new banners in either direction");
                saved = await store.AssignAsync(saved.Revision, otherApp, Guid.Empty);
                await RefreshProfilesAsync(page);
                saved = await store.SetModeAsync(saved.Revision, ControllerMappingMode.Default);
                await RefreshProfilesAsync(page);
                if (count != 3 || backend.GameplayMap.Length != 0)
                    throw new InvalidOperationException("Manual selection notified or did not apply");
                saved = await store.SetModeAsync(saved.Revision, ControllerMappingMode.Auto);
                backend.RejectGameplayMap = true;
                await RefreshProfilesAsync(page);
                if (count != 3 || backend.GameplayMap.Length != 0)
                    throw new InvalidOperationException("Failed output produced a success banner");
                backend.RejectGameplayMap = false;
                ReconcileMapping(page);
                if (count != 4 || !backend.GameplayMap.SequenceEqual(layout.Compile()))
                    throw new InvalidOperationException("Failed output consumed the next success");
                checks.Add("Manual selection and failed map are silent, confirmed retry notifies");
                stage = "waiting controller";
                backend.ControlState = PlatformControllerControlState.WaitingForController;
                var waitingDoc = await store.AssignAsync(saved.Revision, targetApp, Guid.Empty);
                await RefreshProfilesAsync(page);
                if (backend.GameplayMap.Length != 0 || count != 4)
                    throw new InvalidOperationException("Default reset announced while waiting");
                saved = await store.AssignAsync(waitingDoc.Revision, targetApp, profile.Id);
                await RefreshProfilesAsync(page);
                if (!backend.GameplayMap.SequenceEqual(layout.Compile()) || count != 4)
                    throw new InvalidOperationException("Waiting profile announced or failed to stage");
                var read = mappingRead;
                backend.ControlState = PlatformControllerControlState.Active;
                backend.ReportControllerEvent(PlatformEventKind.ExclusiveControlActivated);
                await Until(() => mappingRead > read);
                await RefreshProfilesAsync(page);
                if (!backend.GameplayMap.SequenceEqual(layout.Compile()) || count != 4)
                    throw new InvalidOperationException("Reconnect replayed a waiting change or lost its map");
                checks.Add("Waiting suppresses default and profile banners. Reconnect preserves the pending map silently");
                await notices.Preferences.SetAsync("controller-mapper", Notifications.NotificationPresentation.Off, default);
                var manualOnly = await store.AssignAsync(saved.Revision, targetApp, Guid.Empty);
                await RefreshProfilesAsync(page);
                if (backend.GameplayMap.Length != 0 || count != 4)
                    throw new InvalidOperationException("Manual-only became active or disabled banner escaped");
                checks.Add("Controller Mapper notification preference suppresses the reset banner");
                stage = "Desktop mode";
                var desktopDoc = await store.SetModeAsync(manualOnly.Revision, ControllerMappingMode.Desktop);
                await RefreshProfilesAsync(page);
                if (!backend.GameplayMap.SequenceEqual(desktopDoc.Desktop.Layout.Compile()))
                    throw new InvalidOperationException("Missing extended desktop output");
                await store.SetModeAsync(desktopDoc.Revision, ControllerMappingMode.Default);
                await RefreshProfilesAsync(page);
                if (backend.GameplayMap.Length != 0) throw new InvalidOperationException("Desktop continued in Default");
                checks.Add("Desktop applied the built-in layout and Default restored original controls");
                SetMappingControl(false);
                if (mappingHook != 0) throw new InvalidOperationException("Leaked foreground hook.");
                checks.Add("Automatic off retired mapping, disabled input retired foreground observer");
                if (Environment.GetCommandLineArgs().Contains("--test-game-handoff"))
                {
                    var destination = mappingWindows.CaptureForegroundTarget()!;
                    var events = new List<Presentation.KeyboardEdit>();
                    var receiver = Environment.GetCommandLineArgs().Contains("--test-receiver-input");
                    var compare = receiver && Environment.GetCommandLineArgs().Contains("--compare-keyboard-input");
                    if (receiver)
                    {
                        using var targetProcess = System.Diagnostics.Process.GetProcessById((int)destination.ProcessId);
                        var expected = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(result))!, "WRailControllerProbeA.exe");
                        if (!string.Equals(targetProcess.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Only the isolated receiver may accept test input.");
                    }
                    Input.GameInputResult? simulatedResult = null;
                    bool compatibility = false;
                    typeInForeground = (edit, scan, current) =>
                    {
                        if (!current() || !mappingWindows.IsExactForeground(destination))
                            throw new InvalidOperationException("Attempted delivery outside the approved destination.");
                        events.Add(edit);
                        if (!receiver) return Input.GameInputResult.Delivered;
                        if (events.Count != 1 || scan != compatibility || edit.Text is not ("q" or "probe"))
                            throw new InvalidOperationException("Unexpected test input");
                        // Exercise host recovery without synthesizing a failed
                        // Windows input call or writing a partial string.
                        if (simulatedResult is { } simulated) return simulated;
                        return Input.GuardedKeyboardChord.TypeGame(edit, scan,
                            () => current() && mappingWindows.IsExactForeground(destination));
                    };
                    string[] attempts = compare ? ["live", "mouse", "scan", "rejected", "draft", "partial"] :
                        receiver ? ["live", "rejected", "draft", "partial"] : ["live", "draft"];
                    foreach (var attempt in attempts)
                    {
                        simulatedResult = attempt switch
                        {
                            "rejected" => Input.GameInputResult.Rejected,
                            "partial" => Input.GameInputResult.Partial,
                            _ => null
                        };
                        compatibility = attempt == "scan";
                        var mode = attempt switch { "live" or "mouse" => "live", "scan" => "scan", _ => "draft" };
                        stage = attempt + " overlay activation";
                        if (!mappingWindows.IsExactForeground(destination)) throw new InvalidOperationException("Probe lost foreground.");
                        events.Clear();
                        ShowOverlay();
                        // ReplayNativePlatform simulates acquisition. The foreground
                        // fixture explicitly hands its window back to this test shell.
                        File.WriteAllText(result + ".activate-" + attempt, "");
                        await Until(() => page.HasForeground && input.IsForeground && foregroundReturnTarget == destination);
                        await Task.Delay(540);
                        stage = mode + " prompt";
                        var typing = OpenGameKeyboardAsync(page);
                        await Until(() => page.KeyboardChoiceReady(mode));
                        page.SelectKeyboardChoice(mode);
                        if (mode == "draft")
                        {
                            stage = "draft opens";
                            await Until(() => page.DraftIsReady);
                            await Task.Delay(220);
                            page.InsertTestDraft(reuse: receiver && attempt == "draft");
                        }
                        stage = mode + " returns to game";
                        await typing.WaitAsync(TimeSpan.FromSeconds(5));
                        await Until(() => !AppWindow.IsVisible && mappingWindows.IsExactForeground(destination));
                        if (mode != "draft")
                        {
                            stage = attempt + " typing";
                            await Task.Delay(220);
                            if (attempt == "mouse")
                            {
                                if (keyboardTestPeer is not { } peer || !mappingWindows.IsExactForeground(destination))
                                    throw new InvalidOperationException("Keyboard or external receiver lost before click.");
                                await NativeContextProbeInput.ClickGameKeyboardLetterAsync(peer,
                                    () => keyboardTestPeer == peer && mappingWindows.IsExactForeground(destination));
                            }
                            else backend.Activate();
                            await Until(() => events.Count > 0);
                            if (stopGameKeyboard is null || !input.CanTypeInGame || !mappingWindows.IsExactForeground(destination))
                                throw new InvalidOperationException("Letter ended the typing session.");
                            var close = ControllerFrame.Create();
                            close.Connected = 1;
                            close.State.Buttons = close.PressedButtons = 0x2000;
                            backend.Enqueue(close);
                            await Until(() => stopGameKeyboard is null);
                        }
                        if (events.Count != 1 || events[0].Text != (mode == "draft" ? "probe" : "q") ||
                            !mappingWindows.IsExactForeground(destination) || input.IsActive)
                            throw new InvalidOperationException("Unexpected delivery, focus or controller ownership.");
                        if (attempt == "rejected")
                        {
                            if (unsentDraft?.Target != destination || unsentDraft.Text != "probe" ||
                                File.Exists(result + ".received-draft") || File.Exists(result + ".unexpected"))
                                throw new InvalidOperationException("Rejected insert did not preserve a private same-target draft.");
                            checks.Add("Rejected insert kept the draft for the original window without typing");
                            continue;
                        }
                        if (unsentDraft is not null) throw new InvalidOperationException("Stale automatic draft after " + attempt);
                        if (attempt == "partial")
                        {
                            await Task.Delay(200);
                            if (events.Count != 1 || File.Exists(result + ".unexpected"))
                                throw new InvalidOperationException("Partial insert was retried");
                            checks.Add("Simulated partial insert did not replay or retain a draft");
                            continue;
                        }
                        if (receiver)
                        {
                            var receipt = result + ".received-" + attempt;
                            await Until(() => File.Exists(receipt));
                            if (File.Exists(result + ".unexpected"))
                                throw new InvalidOperationException("Unexpected input reached the receiver");
                        }
                        checks.Add(attempt + " returned the exact foreground, delivered once to " +
                            (receiver ? "the isolated receiver" : "an observer") + " and retired input");
                    }
                }
            }
            catch (Exception problem) { error = stage + " " + problem; }
            finally
            {
                CloseGameKeyboard();
                typeInForeground = Input.GuardedKeyboardChord.TypeGame;
                SetMappingControl(false);
                input?.Dispose();
                input = null;
            }
            File.WriteAllText(result, JsonSerializer.Serialize(new { passed = error is null, checks, error }));
        };
        static async Task Until(Func<bool> ready)
        {
            var deadline = Environment.TickCount64 + 12000;
            while (!ready())
            {
                if (Environment.TickCount64 > deadline) throw new TimeoutException("Foreground validation timed out.");
                await Task.Delay(40);
            }
        }
    }
}
