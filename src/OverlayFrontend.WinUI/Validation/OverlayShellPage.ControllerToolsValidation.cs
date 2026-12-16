using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.PlatformDiagnostics;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    internal Notifications.NotificationCenter MappingTestNotifications => EnsureNotificationCenter();
    internal bool MappingBannerVisible(string title, string body) =>
        notificationBanner is { IsVisible: true, Interactive: false } &&
        notificationBannerState.Visible.Count(slot => slot.Entry.Widget == "controller-mapper") == 1 &&
        notificationBannerState.Visible.Any(slot => slot.Entry.Widget == "controller-mapper" &&
            slot.Entry.Title == title && slot.Entry.Body == body && !slot.Entry.Pending &&
            !slot.Entry.Interactive && slot.Entry.Available);

    internal string ControllerTestProfile(string path)
    {
        var profile = Path.GetFullPath(options.SettingsRoot);
        if (!profile.StartsWith(Path.GetDirectoryName(Path.GetFullPath(path))! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            profile.Equals(PlatformSettingsPaths.CreateDefault().RootDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("An isolated validation profile is required.");
        return profile;
    }

    internal bool KeyboardChoiceReady(string id) => hostChoiceDialog is { IsOpenForValidation: true } dialog &&
        dialog.ChoiceIdsForValidation.Contains(id);
    internal void SelectKeyboardChoice(string id) => hostChoiceDialog!.CompleteChoice(id);
    internal bool DraftIsReady => gameDraft is { IsLoaded: true };
    internal void InsertTestDraft()
    {
        gameDraft!.InsertForValidation("probe");
        gameDraft.Handle(ControllerButton.RightTrigger, ControllerEventPhase.Pressed);
    }

    internal void ValidateControllerTools(string path, Func<Task> keyboard)
    {
        _ = ControllerTestProfile(path);
        // This fixture uses --shell-no-controller. Advertise controller setup
        // with simulated driver readiness, without touching physical devices.
        if (!Environment.GetCommandLineArgs().Contains("--study-dock"))
            ControllerControlStatusRequested = _ => Task.FromResult(new ControllerControlStatus(
                ControllerControlState.Off, true, true, true));
        var began = false;
        Loaded += async (_, _) =>
        {
            if (began) return;
            began = true;
            var checks = new List<string>();
            var visits = new List<object>();
            string? error = null;
            var step = "startup";
            string Focused() => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focus ?
                AutomationProperties.GetAutomationId(focus) : "none";
            Control? Find(string id) => surface is null ? null : Tree(surface).OfType<Control>().FirstOrDefault(c =>
                c.IsEnabled && c.IsLoaded && c.IsHitTestVisible && c.ActualWidth > 0 && c.ActualHeight > 0 &&
                AutomationProperties.GetAutomationId(c) == "Widget." + id);
            async Task Until(Func<bool> condition)
            {
                var start = Stopwatch.GetTimestamp();
                while (!condition())
                {
                    if (Stopwatch.GetElapsedTime(start).TotalSeconds > 8) throw new TimeoutException(
                        $"{step}, focus {Focused()}, state {activeWidget}, main {MainFocusEnabled}, {surface?.PageCacheStatus}");
                    await Task.Delay(8);
                }
            }
            async Task Focus(string id)
            {
                step = "focus " + id;
                await Until(() => MainFocusEnabled && Find(id) != null);
                var c = Find(id)!;
                c.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                c.Focus(FocusState.Keyboard);
                await Until(() => Focused() == "Widget." + id);
            }
            async Task Command(ControllerButton button)
            {
                await RouteButtonAsync(button, ControllerEventPhase.Pressed);
                await RouteButtonAsync(button, ControllerEventPhase.Released);
            }
            try
            {
                if (startup is not null) await startup;
                await Until(() => visible && foreground && !switching);
                if (Environment.GetCommandLineArgs().Contains("--study-dock"))
                {
                    await ValidateDockAsync(path);
                    return;
                }
                if (!path.EndsWith(".navigation.json", StringComparison.OrdinalIgnoreCase))
                {
                    step = "keyboard";
                    await keyboard();
                    checks.Add("Real nonactivating keyboard, five controller sessions with simulated backend, B, focus loss and disconnect");
                    step = "typing mode preference";
                    var app = new WindowsWindowActivation.ControllerApplicationIdentity(new string('C', 64), "Fixture");
                    async Task SetMode(bool remember, bool configure, string mode)
                    {
                        var choosing = ChooseGameKeyboardAsync(app, true, configure, () => true);
                        await Until(() => KeyboardChoiceReady(mode));
                        await Task.Delay(150);
                        Sample(0, 0);
                        var option = Tree(hostChoiceDialog!).OfType<CheckBox>().Single(c =>
                            AutomationProperties.GetAutomationId(c) == "Host.Choice.Remember");
                        if (option.IsChecked == remember || !option.Focus(FocusState.Keyboard))
                            throw new InvalidOperationException("Unexpected initial checkbox state or focus.");
                        await Command(ControllerButton.A);
                        if (option.IsChecked != remember) throw new InvalidOperationException("Checkbox did not toggle.");
                        SelectKeyboardChoice(mode);
                        if (await choosing != mode) throw new InvalidOperationException("Wrong keyboard mode.");
                    }
                    await SetMode(true, false, "scan");
                    if (await ChooseGameKeyboardAsync(app, true, false, () => true).WaitAsync(TimeSpan.FromSeconds(2)) != "scan")
                        throw new InvalidOperationException("Saved keyboard mode not used.");
                    var fallback = ChooseGameKeyboardAsync(app, false, false, () => true);
                    await Until(() => KeyboardChoiceReady("draft"));
                    if (KeyboardChoiceReady("scan") || KeyboardChoiceReady("live"))
                        throw new InvalidOperationException("Offered live keyboard without Exclusive control.");
                    SelectKeyboardChoice("draft");
                    if (await fallback != "draft" || await KeyboardPreferences.GetAsync(app.Key) != "scan")
                        throw new InvalidOperationException("Fallback overwrote saved preference.");
                    await SetMode(false, true, "live");
                    if (await KeyboardPreferences.GetAsync(app.Key) != null)
                        throw new InvalidOperationException("Failed to forget typing mode.");
                    checks.Add("Keyboard chooser, remember, reuse, temporary fallback, change and forget");
                    step = "draft";
                    var draft = ComposeGameDraftAsync("Fixture", "");
                    await Until(() => gameDraft is { IsLoaded: true });
                    gameDraft!.InsertForValidation("Fixture");
                    gameDraft.Handle(ControllerButton.B, ControllerEventPhase.Pressed);
                    if (await draft != null) throw new InvalidOperationException("Draft submitted on Back.");
                    checks.Add("Draft cancelled without insertion");
                    step = "mapper";
                    await SelectAsync("controller-mapper", true);
                    step = "mapper import";
                    var source = Path.GetFullPath(path + ".pfprofile");
                    using (var zip = System.IO.Compression.ZipFile.Open(source, System.IO.Compression.ZipArchiveMode.Create))
                    using (var writer = new StreamWriter(zip.CreateEntry("profile.xml").Open()))
                        writer.Write("""
                            <ProfileData><Name>Test</Name><ProfileSlotMappingSets>
                            <MappingSet><Row Target="ButtonB"><Source Descriptor="Button 0"/></Row></MappingSet>
                            <MappingSet><Row Target="ButtonB"><Source Descriptor="Axis 0"/></Row></MappingSet>
                            </ProfileSlotMappingSets></ProfileData>
                            """);
                    var original = File.ReadAllBytes(source);
                    await Focus("profiles");
                    await Command(ControllerButton.A);
                    async Task To(string from, FocusNavigationDirection direction, string to)
                    {
                        step = "move " + from + " to " + to;
                        await Until(() => Focused() == "Widget." + from);
                        surface!.MoveFocus(direction, false);
                        await Until(() => Focused() == "Widget." + to);
                    }
                    await To("dialog.profiles.new", FocusNavigationDirection.Right, "dialog.profiles.copy");
                    await To("dialog.profiles.copy", FocusNavigationDirection.Right, "dialog.profiles.import");
                    step = "select fixture";
                    await Command(ControllerButton.A);
                    await Until(() => fileBrowser is { IsLoaded: true });
                    await fileBrowser!.ChooseFileForValidationAsync(source);
                    await To("slot.0", FocusNavigationDirection.Down, "slot.1");
                    // Native pickers own A until release. RouteButtonAsync alone doesn't send
                    // the neutral frame a connected controller delivers after picker handoff.
                    Sample(0, 0);
                    if (shellGestures.Owns(ControllerButton.A))
                        throw new InvalidOperationException("Picker retained A after a neutral frame.");
                    step = "unusable slot";
                    await Command(ControllerButton.A);
                    await Until(() => Focused() == "Widget.import.cancel");
                    await Command(ControllerButton.B);
                    await To("slot.1", FocusNavigationDirection.Up, "slot.0");
                    step = "usable slot";
                    await Command(ControllerButton.A);
                    await Until(() => Focused() == "Widget.input.0");
                    await Command(ControllerButton.B);
                    await Until(() => Focused() == "Widget.slot.0");
                    await Command(ControllerButton.B);
                    await Until(() => MainFocusEnabled && Find("identify") != null);
                    using (var check = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        var actual = new byte[original.Length];
                        check.ReadExactly(actual);
                        if (!actual.SequenceEqual(original) || check.ReadByte() != -1)
                            throw new InvalidOperationException("Profile export changed.");
                    }
                    checks.Add("Mapper picker, slot focus on Back, cancellation and unchanged released source");
                    step = "controller illustration";
                    Presentation.WidgetPackageIconView? Artwork() => Tree(surface!).OfType<Presentation.WidgetPackageIconView>()
                        .SingleOrDefault(v => AutomationProperties.GetAutomationId(v) == "Widget.mapper.art");
                    await Until(() => Artwork()?.Content is Image { Source: not null });
                    var artwork = Artwork()!;
                    var bodyImage = artwork.Content;
                    var samples = 0;
                    bool flashed = false;
                    void VerifyBody(object? sender, object args)
                    {
                        samples++;
                        if (!artwork.IsLoaded || !ReferenceEquals(artwork.Content, bodyImage) ||
                            bodyImage is not Image { Source: not null } || artwork.Opacity < 1) flashed = true;
                    }
                    CompositionTarget.Rendering += VerifyBody;
                    try
                    {
                        foreach (var key in ControllerLayout.Buttons.Concat(ControllerLayout.Buttons.Reverse()))
                        {
                            await Focus("row." + key);
                            await Task.Delay(48);
                            if (key == ControllerButton.B || key == ControllerButton.LeftStick)
                                await CaptureSettingsListAsync(surface!, path + "." + key + ".png");
                        }
                    }
                    finally { CompositionTarget.Rendering -= VerifyBody; }
                    if (flashed || samples < 10 || !ReferenceEquals(Artwork(), artwork))
                        throw new InvalidOperationException($"Controller body changed during {samples} frames.");
                    checks.Add($"Controller artwork retained across 24 focus moves, {samples} frames");
                    await Focus("identify");
                    await Command(ControllerButton.A);
                    step = "wait for Identify prompt";
                    await Until(() => identifyButton is not null && hostChoiceDialog is { IsLoaded:true });
                    await Task.Delay(130);
                    void Sample(ushort down, ushort pressed)
                    {
                        var frame = ControllerFrame.Create();
                        frame.Connected = 1;
                        frame.State.Buttons = down;
                        frame.PressedButtons = pressed;
                        Receive(frame);
                    }
                    Sample(0x1000,0);
                    Sample(0,0);
                    Sample(0x3000,0x3000);
                    Sample(0,0);
                    if (identifyButton is null) throw new InvalidOperationException("Unexpected chord.");
                    Sample(0x2000,0x2000);
                    Sample(0,0);
                    step = "record destination";
                    if (identifyButton == null) throw new InvalidOperationException("Closed before destination");
                    Sample(0x0080,0x0080);
                    Sample(0,0);
                    await Until(() => Focused() == "Widget.dialog.conflict.swap");
                    checks.Add("Held opener and chord ignored, B then right stick reached swap through the broker");
                    await Command(ControllerButton.B);
                    await Until(() => Focused() == "Widget.dialog.choose.B");
                    await Command(ControllerButton.B);
                    await Focus("row.B");
                    await Command(ControllerButton.A);
                    step = "row skips source and offers manual list";
                    await Until(() => identifyButton != null && hostChoiceDialog is { IsLoaded: true });
                    await Task.Delay(160);
                    Sample(0, 0);
                    Sample(0x20, 0x20);
                    Sample(0, 0);
                    // The picker lives in a popup. Exercise the same navigation
                    // used by a controller rather than searching the main tree.
                    step = "navigate to right stick";
                    await Until(() => Focused() == "Widget.dialog.choose.B");
                    async Task Direction(FocusNavigationDirection direction, string expected)
                    {
                        surface!.MoveFocus(direction, false);
                        await Until(() => Focused() == "Widget.dialog.choose." + expected);
                    }
                    await Direction(FocusNavigationDirection.Right, "X");
                    await Direction(FocusNavigationDirection.Right, "Y");
                    await Direction(FocusNavigationDirection.Down, "RightStick");
                    await Command(ControllerButton.A);
                    step = "swap prompt";
                    await Until(() => Focused() == "Widget.dialog.conflict.swap");
                    await Command(ControllerButton.A);
                    await Until(() => Focused() == "Widget.row.B");
                    await Command(ControllerButton.X);
                    step = "reset B";
                    await Until(() => Find("row.B") is {} row && !AutomationProperties.GetName(row).Contains("unsaved"));
                    checks.Add("Controller swap, focus return and X reset");
                    await Focus("mapper.setup.open");
                    await Task.Delay(180);
                    await CaptureSettingsListAsync(surface!, path + ".setup.png");
                    step = "exclusive setup shortcut";
                    await Command(ControllerButton.A);
                    await Until(() => activeWidget == "settings" && MainFocusEnabled &&
                        (Find("controllers.exclusive-control") != null || Find("controllers.refresh") != null));
                    await Task.Delay(250);
                    await CaptureSettingsListAsync(surface!, path + ".exclusive.png");
                    if ((await new PlatformSettingsStore(new(options.SettingsRoot)).LoadAsync()).Controllers.ExclusiveControl)
                        throw new InvalidOperationException("Setup shortcut changed controller ownership");
                    checks.Add("Mapper setup opens the existing Exclusive control page without enabling it");
                    await Command(ControllerButton.B);
                    await Until(() => Find("controllers.open-shortcut") != null);
                    await Command(ControllerButton.B);
                    await Until(() => Find("category.controllers") != null);
                }
                step = "settings";
                await SelectAsync("settings", true);
                await Focus("category.controllers");
                step = "reset typing modes in Settings";
                var savedKey = new string('D', 64);
                await KeyboardPreferences.SetAsync(savedKey, "scan");
                await Command(ControllerButton.A);
                await Focus("controllers.typing");
                var opening = Command(ControllerButton.A);
                await Until(() => KeyboardChoiceReady("reset"));
                SelectKeyboardChoice("reset");
                await opening;
                await Until(() => hostChoiceDialog == null && MainFocusEnabled);
                // Closing the confirmation schedules the asynchronous profile write.
                var resetStart = Stopwatch.GetTimestamp();
                while (await KeyboardPreferences.GetAsync(savedKey) != null)
                {
                    if (Stopwatch.GetElapsedTime(resetStart).TotalSeconds > 3)
                        throw new InvalidOperationException("Reset left saved modes behind");
                    await Task.Delay(30);
                }
                checks.Add("Settings confirms and clears saved modes in the isolated profile");
                await Command(ControllerButton.B);
                await Focus("category.controllers");
                using var process = Process.GetCurrentProcess();
                var stress = Environment.GetCommandLineArgs().Contains("--settings-navigation-soak");
                foreach (var run in Enumerable.Range(0, stress ? 16 : 4))
                foreach (var section in new[] { "controllers", "appearance", "accessibility", "overlay", "diagnostics", "installed-widgets" })
                {
                    var id = "category." + section;
                    await Focus(id);
                    await Task.Delay(100);
                    foreach (var back in new[] { false, true })
                    {
                        step = section + (back ? " Back" : " open");
                        var before = Focused();
                        var started = Stopwatch.GetTimestamp();
                        await Command(back ? ControllerButton.B : ControllerButton.A);
                        await Until(() => MainFocusEnabled && Focused().StartsWith("Widget.") &&
                            Focused() != before && (back ? Find(id) != null : Find("settings.back") != null));
                        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        var focus = Focused();
                        process.Refresh();
                        visits.Add(new { run, section, back, elapsed, focus, cache = surface?.PageCacheStatus,
                            privateBytes = process.PrivateMemorySize64, handles = process.HandleCount,
                            cpuMs = process.TotalProcessorTime.TotalMilliseconds,
                            allocated = GC.GetTotalAllocatedBytes(false) });
                        await Task.Delay(350);
                        if (back && Focused() != "Widget." + id)
                            throw new InvalidOperationException($"Return to {id} focused {Focused()}");
                    }
                }
                checks.Add($"{visits.Count} controller page transitions including focus and cache observations");
            }
            catch (Exception problem) { error = step + " " + problem; }
            File.WriteAllText(path, JsonSerializer.Serialize(new { passed = error is null, checks, visits, error }));
        };
        static IEnumerable<DependencyObject> Tree(DependencyObject root)
        {
            yield return root;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
                foreach (var item in Tree(VisualTreeHelper.GetChild(root, i))) yield return item;
        }
    }
}
