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
                var profile = new ControllerProfile(Guid.NewGuid(), "Test", layout, new(app.Key, app.DisplayName));
                var saved = await store.SaveAsync(Guid.Empty, profile);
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
                await RefreshProfilesAsync(page, false);
                if (count != 1 || !backend.GameplayMap.SequenceEqual(layout.Compile()))
                    throw new InvalidOperationException("Same profile reapplication notified or lost its map");
                checks.Add("Repeated observation and same-app handoff kept the original notice");
                var ticket = mappingContext.Ticket;
                File.WriteAllText(result + ".other", "");
                stage = "second app automatic reset";
                await Until(() => mappingContext.Name == "WRailControllerProbeB" && backend.GameplayMap.Length == 0);
                if (ticket == mappingContext.Ticket) throw new InvalidOperationException("Same ticket across windows.");
                await Until(() => page.MappingBannerVisible("Default controls restored", "WRailControllerProbeB"));
                if (count != 2) throw new InvalidOperationException("Wrong default transition count");
                checks.Add("An unrelated executable with the same title restored default controls and replaced the banner");
                File.WriteAllText(result + ".return", "");
                stage = "foreground returns";
                await Until(() => backend.GameplayMap.SequenceEqual(layout.Compile()));
                if (ticket == mappingContext.Ticket) throw new InvalidOperationException("Reused the previous visit ticket.");
                await Until(() => page.MappingBannerVisible("Controller layout active", "Test · WRailControllerProbeA"));
                if (count != 3) throw new InvalidOperationException("Wrong auto-return count");
                checks.Add("New instance resolved same profile with fresh ticket and one return banner");
                manualLayout = new(mappingContext.Ticket, Guid.Empty, layouts.Revision);
                ReconcileMapping(page);
                if (count != 3 || backend.GameplayMap.Length != 0)
                    throw new InvalidOperationException("Manual selection notified or did not apply");
                manualLayout = null;
                backend.RejectGameplayMap = true;
                ReconcileMapping(page);
                if (count != 3 || backend.GameplayMap.Length != 0)
                    throw new InvalidOperationException("Failed output produced a success banner");
                backend.RejectGameplayMap = false;
                ReconcileMapping(page);
                if (count != 4 || !backend.GameplayMap.SequenceEqual(layout.Compile()))
                    throw new InvalidOperationException("Failed output consumed the next success");
                checks.Add("Manual selection and failed map are silent, confirmed retry notifies");
                stage = "waiting controller";
                backend.ControlState = PlatformControllerControlState.WaitingForController;
                var waitingDoc = await store.SaveAsync(saved.Revision, profile with { Automatic = false });
                await RefreshProfilesAsync(page, false);
                if (backend.GameplayMap.Length != 0 || count != 4)
                    throw new InvalidOperationException("Default reset announced while waiting");
                saved = await store.SaveAsync(waitingDoc.Revision, profile);
                await RefreshProfilesAsync(page, false);
                if (!backend.GameplayMap.SequenceEqual(layout.Compile()) || count != 4)
                    throw new InvalidOperationException("Waiting profile announced or failed to stage");
                var read = mappingRead;
                backend.ControlState = PlatformControllerControlState.Active;
                backend.ReportControllerEvent(PlatformEventKind.ExclusiveControlActivated);
                await Until(() => mappingRead > read);
                await RefreshProfilesAsync(page, false);
                if (!backend.GameplayMap.SequenceEqual(layout.Compile()) || count != 4)
                    throw new InvalidOperationException("Reconnect replayed a waiting change or lost its map");
                checks.Add("Waiting suppresses default and profile banners. Reconnect preserves the pending map silently");
                await notices.Preferences.SetAsync("controller-mapper", Notifications.NotificationPresentation.Off, default);
                var manualOnly = await store.SaveAsync(saved.Revision, profile with { Automatic = false });
                await RefreshProfilesAsync(page, false);
                if (backend.GameplayMap.Length != 0 || count != 4)
                    throw new InvalidOperationException("Manual-only became active or disabled banner escaped");
                checks.Add("Controller Mapper notification preference suppresses the reset banner");
                stage = "desktop session";
                var desktop = new ControllerProfile(Guid.NewGuid(), "Desktop", ControllerLayout.Desktop, Automatic: false);
                var desktopDoc = await store.SaveAsync(manualOnly.Revision, desktop);
                await RefreshProfilesAsync(page, false);
                if (backend.GameplayMap.Length != 0) throw new InvalidOperationException("Desktop started on save");
                manualLayout = new(null, null, desktopDoc.Revision, desktop.Id);
                ReconcileMapping(page);
                if (!backend.GameplayMap.SequenceEqual(desktop.Layout.Compile()))
                    throw new InvalidOperationException("Missing extended desktop output");
                manualLayout = null;
                ReconcileMapping(page);
                if (backend.GameplayMap.Length != 0) throw new InvalidOperationException("Desktop continued after Stop");
                checks.Add("Desktop stayed manual, used the extended map on activation and reset on Stop");
                SetMappingControl(false);
                if (mappingHook != 0) throw new InvalidOperationException("Leaked foreground hook.");
                checks.Add("Automatic off retired mapping, disabled input retired foreground observer");
                if (Environment.GetCommandLineArgs().Contains("--test-game-handoff"))
                {
                    var destination = mappingWindows.CaptureForegroundTarget()!;
                    var events = new List<Presentation.KeyboardEdit>();
                    typeInForeground = (edit, _, current) =>
                    {
                        if (!current() || !mappingWindows.IsExactForeground(destination))
                            throw new InvalidOperationException("Attempted delivery outside the approved destination.");
                        events.Add(edit);
                        return Input.GameInputResult.Delivered;
                    };
                    foreach (var mode in new[] { "live", "draft" })
                    {
                        stage = mode + " overlay activation";
                        if (!mappingWindows.IsExactForeground(destination)) throw new InvalidOperationException("Probe lost foreground.");
                        events.Clear();
                        ShowOverlay();
                        // ReplayNativePlatform simulates acquisition. The foreground
                        // fixture explicitly hands its window back to this test shell.
                        File.WriteAllText(result + ".activate-" + mode, "");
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
                            page.InsertTestDraft();
                        }
                        stage = mode + " returns to game";
                        await typing.WaitAsync(TimeSpan.FromSeconds(5));
                        await Until(() => !AppWindow.IsVisible && mappingWindows.IsExactForeground(destination));
                        if (mode == "live")
                        {
                            stage = "direct typing";
                            await Task.Delay(220);
                            backend.Activate();
                            await Until(() => events.Count > 0);
                            var close = ControllerFrame.Create();
                            close.Connected = 1;
                            close.State.Buttons = close.PressedButtons = 0x2000;
                            backend.Enqueue(close);
                            await Until(() => stopGameKeyboard is null);
                        }
                        if (events.Count != 1 || events[0].Text != (mode == "live" ? "q" : "probe") ||
                            !mappingWindows.IsExactForeground(destination) || input.IsActive)
                            throw new InvalidOperationException("Unexpected delivery, focus or controller ownership.");
                        checks.Add(mode + " returned the exact foreground, delivered once to an observer and retired input");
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
