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
    private Task? mappingDeliveryForValidation;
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
    internal void InsertTestDraft(bool reuse)
    {
        if (!reuse) gameDraft!.InsertForValidation("probe");
        gameDraft!.Handle(ControllerButton.RightTrigger, ControllerEventPhase.Pressed);
    }

    internal void ValidateControllerTools(string path, Func<Task> keyboard)
    {
        _ = ControllerTestProfile(path);
        // This fixture uses --shell-no-controller. Advertise controller setup
        // with simulated driver readiness, without touching physical devices.
        var mapperListing = Environment.GetCommandLineArgs().Contains("--mapper-listing");
        var taskFocus = Environment.GetCommandLineArgs().Contains("--verify-mapper-task-focus");
        var profileOptions = mapperListing || Environment.GetCommandLineArgs().Contains("--study-profile-options");
        if (!Environment.GetCommandLineArgs().Contains("--study-dock"))
            ControllerControlStatusRequested = _ => Task.FromResult(new ControllerControlStatus(
                profileOptions ? ControllerControlState.Active : ControllerControlState.Off, true, true, true));
        var began = false;
        Loaded += async (_, _) =>
        {
            if (began) return;
            began = true;
            var checks = new List<string>();
            var visits = new List<object>();
            void UseSolidBackdrop()
            {
                // RenderTargetBitmap captures the widget alone, with no desktop behind its acrylic.
                var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
                ((Panel)surface!.Content).Background = ShellChromePalette.Brush(palette.Surface with { A = 255 });
            }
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
                if (Environment.GetCommandLineArgs().Contains("--verify-mapper-reopen"))
                {
                    bool Shows(string name) => activeWidget == ControllerMapperId && !switching && surface != null &&
                        Tree(surface).OfType<TextBlock>().Any(t => t.Text == name && t.IsLoaded && t.ActualWidth > 0);
                    WidgetRail.WidgetBridge.BridgeMappingTarget Target(char key, string name) =>
                        new(Guid.NewGuid(), new string(key, 64), name, null, false);
                    step = "select mapper over app A";
                    await ExchangeMappingAsync(Target('A', "Probe A"));
                    await SelectAsync(ControllerMapperId);
                    await Until(() => Shows("Probe A") && Find("mapper.assign") != null);
                    checks.Add(step);
                    foreach (var (key, name) in new[] { ('B', "Probe B"), ('A', "Probe A") })
                    {
                        step = "retire target before reopening";
                        SetVisible(false);
                        await transitions.WaitAsync(lifetime.Token);
                        transitions.Release();
                        await ExchangeMappingAsync(new(null, null, null, null, false));
                        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        mappingDeliveryForValidation = release.Task;
                        var publication = ExchangeMappingAsync(Target(key, name));
                        try
                        {
                            step = "withhold app while restoring " + name;
                            SetVisible(true);
                            await Task.Delay(300);
                            if (!switching || Shows("Not identified"))
                                throw new InvalidOperationException("Mapper activated before the new target was acknowledged.");
                        }
                        finally
                        {
                            mappingDeliveryForValidation = null;
                            release.TrySetResult();
                        }
                        if (await publication == null) throw new InvalidOperationException("Target rejected.");
                        step = "show " + name + " and Assign profile without manual refresh";
                        await Until(() => Shows(name) && Find("mapper.assign") != null);
                        checks.Add(step);
                    }
                    step = "unknown app clears the old action";
                    SetVisible(false);
                    await transitions.WaitAsync(lifetime.Token);
                    transitions.Release();
                    await ExchangeMappingAsync(new(null, null, null, null, true));
                    SetVisible(true);
                    await Until(() => Shows("Not identified") && Find("mapper.assign") == null);
                    checks.Add(step);
                    File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--rail-context"))
                {
                    await Focus("category.appearance");
                    await Task.Delay(750);
                    var target = catalogItems.Single(t => t.Id == "audio-mixer");
                    var item = (Control)Tray.ContainerFromItem(target);
                    long version = selectionVersion;
                    double offset = trayScroll!.HorizontalOffset;
                    void Check(bool pass, string message)
                    {
                        if (!pass) throw new InvalidOperationException($"{message}, active={activeWidget}, focus={Focused()}, selection={selectionVersion}, offset={trayScroll.HorizontalOffset}");
                        checks.Add(message);
                    }
                    string[] Items() => trayMenu!.Items.Select(i => AutomationProperties.GetAutomationId(i)).ToArray();
                    async Task OpenMenu()
                    {
                        step = "right-click Mixer";
                        await Validation.NativeContextProbeInput.HoverAsync(item, () => Validation.NativeContextProbeInput.RightClickAsync(item));
                        await Until(() => trayMenu?.Items[0].IsLoaded == true);
                        Check(trayMenu!.Owner == target && Items()[0] == "Overlay.TrayCommand.Widget.Open" &&
                            !Items().Any(i => i.Contains(".Shell.") || i.EndsWith(".Browser.Notifications")), "Menu targets Mixer without shell commands");
                    }
                    Check(owner!.Session.GetState(target.Id)?.LastGood == null, "Mixer starts cold");
                    await OpenMenu();
                    Check(activeWidget == "settings" && interactive && selectionVersion == version &&
                        !Items().Any(i => i.Contains(".Pin.") || i.Contains(".Offer.") || i.EndsWith(".Restart")), "Cold menu preserves Settings and omits runtime commands");
                    var stale = trayMenu!.Items[0].Command!;
                    Validation.NativeContextProbeInput.Escape();
                    await Until(() => trayMenu == null);
                    await Task.Delay(300);
                    stale.Execute(null);
                    Check(Focused() == "Widget.category.appearance" && selectionVersion == version &&
                        Math.Abs(offset - trayScroll.HorizontalOffset) < 1 && owner.Session.GetState(target.Id)?.LastGood == null,
                        "Dismissal and stale Open preserve focus, scroll and the cold worker");
                    await OpenMenu();
                    await Command(ControllerButton.A);
                    step = "explicit Open Mixer";
                    await Until(() => activeWidget == target.Id && MainFocusEnabled && !switching);
                    checks.Add("Explicit Open enters Mixer");
                    await SelectAsync("settings", enterWidget:false);
                    radialRequested = false;
                    RefreshRadialChooser();
                    FocusTray();
                    step = "focus Settings tile";
                    await Until(() => FocusedTrayWidget()?.Id == "settings");
                    version = selectionVersion;
                    offset = trayScroll.HorizontalOffset;
                    await OpenMenu();
                    Check(selectionVersion == version && activeWidget == "settings" && Items().Any(i=>i.EndsWith(".Pin.mixer.levels")),
                        "Running Mixer exposes published layouts without switching");
                    await Command(ControllerButton.B);
                    await Until(() => trayMenu == null);
                    await Task.Delay(250);
                    Check(FocusedTrayWidget()?.Id == "settings" && Math.Abs(offset - trayScroll.HorizontalOffset)<1 &&
                        selectionVersion == version, "Back restores the selected rail item without a scroll");
                    await Validation.NativeContextProbeInput.LeftClickAsync(item, new(item.ActualWidth/2, item.ActualHeight/2));
                    step = "left-click Mixer";
                    await Until(() => activeWidget == target.Id && !switching && interactive);
                    checks.Add("Left click still enters Mixer");
                    if (Environment.GetCommandLineArgs().Contains("--group-live"))
                        Check(catalogItems.Any(i=>i.Id=="widgetrail.tests.discord-ui"), "Voice fixture is present");
                    if (catalogItems.SingleOrDefault(i=>i.Id=="widgetrail.tests.discord-ui") is { } voice)
                    {
                        await SelectAsync(voice.Id);
                        step = "fixture voice call";
                        string? MuteLabel() => owner.Session.GetState(voice.Id)?.LastGood?.Snapshot.QuickActions
                            .FirstOrDefault(a=>a.TrayOffer?.Id=="mute")?.Label;
                        await Until(() => MuteLabel() != null);
                        await SelectAsync("settings");
                        await Focus("category.appearance");
                        await Task.Delay(250);
                        var label = MuteLabel();
                        version = selectionVersion;
                        step = "voice menu";
                        var voiceItem = (Control)Tray.ContainerFromItem(voice);
                        await Validation.NativeContextProbeInput.HoverAsync(voiceItem, () => Validation.NativeContextProbeInput.RightClickAsync(voiceItem));
                        await Until(() => trayMenu?.Items[0].IsLoaded == true);
                        var offer = trayMenu!.Items.Single(i=>AutomationProperties.GetAutomationId(i)=="Overlay.TrayCommand.Offer.mute");
                        Check(offer.Text == label,"Menu label comes from current voice offer");
                        bool grouped = Environment.GetCommandLineArgs().Contains("--group-live");
                        async Task OpenGroupedVoice()
                        {
                            var slot = RailRepresentative(voice.Id)!;
                            Check(slot.Id != voice.Id, "Voice is a non-leading member");
                            await Until(() => Tray.ContainerFromItem(slot) is Control { IsLoaded: true });
                            await ShowTrayMenuAsync(slot, railContext: true);
                            await Until(() => TestMemberBranch(voice.Id)?.IsLoaded == true);
                            var branch = TestMemberBranch(voice.Id)!;
                            trayMenu!.Navigation!.FocusItem(branch);
                            trayMenu.Navigation.Move(FocusNavigationDirection.Right);
                            await Until(() => branch.Items[0].IsLoaded);
                        }
                        if (grouped)
                        {
                            step = "compare live grouped actions";
                            var expected = Items().Where(id => !id.EndsWith(".Reorder") && !id.EndsWith(".Dock.Divider")).ToArray();
                            CloseTrayMenu(false);
                            await ChangeDockAsync(dock.Assign("marketplace", "Mixed").Assign(voice.Id, "Mixed"));
                            await Task.Delay(300);
                            await OpenGroupedVoice();
                            Check(TestMemberCommands(voice.Id).Select(i => AutomationProperties.GetAutomationId(i)).Order()
                                .SequenceEqual(expected.Order()), "Grouped menu retains every widget command and both pin layouts");
                            var staleOffer = offer.Command!;
                            staleOffer.Execute(null);
                            Check(TestMemberBranch(voice.Id) != null && MuteLabel() == label, "Discarded standalone command is inert");
                            offer = TestMemberCommands(voice.Id).Single(i=>AutomationProperties.GetAutomationId(i)=="Overlay.TrayCommand.Offer.mute");
                            version = selectionVersion;
                        }
                        offer.Command!.Execute(null);
                        step = "background voice change";
                        await Until(() => MuteLabel()!=null && MuteLabel()!=label);
                        Check(activeWidget=="settings" && (grouped || interactive) && selectionVersion==version, "Background mute preserves current selection");

                        async Task VoiceCommand(string id)
                        {
                            step = "voice command " + id;
                            var descriptor = catalogItems.Single(t=>t.Id==voice.Id);
                            if (grouped) await OpenGroupedVoice();
                            else
                            {
                                await Until(() => Tray.ContainerFromItem(descriptor) is Control { IsLoaded:true, ActualWidth:>0, ActualHeight:>0 });
                                var tile = (Control)Tray.ContainerFromItem(descriptor);
                                await Validation.NativeContextProbeInput.HoverAsync(tile, () => Validation.NativeContextProbeInput.RightClickAsync(tile));
                                await Until(() => trayMenu?.Items[0].IsLoaded == true);
                            }
                            var commands = grouped ? TestMemberCommands(voice.Id) : trayMenu!.Items;
                            var entry = commands.Single(i=>AutomationProperties.GetAutomationId(i)=="Overlay.TrayCommand."+id);
                            if (id == "Restart")
                                Check(entry.Text == "Start widget" && !commands.Select(i => AutomationProperties.GetAutomationId(i)).Any(i=>i.Contains(".Pin.") || i.Contains(".Offer.") || i.EndsWith(".Widget.Open")),
                                    "Stopped menu offers Start without playback or pin commands");
                            entry.Command!.Execute(null);
                        }
                        await VoiceCommand("Pin.discord.people");
                        await Until(() => pins.Any(p=>p.WidgetId==voice.Id && p.LayoutId=="discord.people" && p.IsCurrent));
                        Check(activeWidget=="settings" && selectionVersion==version, "Pin background participants from Settings");
                        await VoiceCommand("Pin.Remove");
                        await Until(() => pins.All(p=>p.WidgetId!=voice.Id));
                        Check(activeWidget=="settings" && selectionVersion==version, "Unpin only the target widget");
                        if (voice.CanStop)
                        {
                            await ChangeWidgetStoppedAsync(voice.Id, true);
                            await Until(() => catalogItems.Any(t=>t.Id==voice.Id && t.IsStopped));
                            await VoiceCommand("Restart");
                            await Until(() => catalogItems.Any(t=>t.Id==voice.Id && !t.IsStopped));
                            Check(activeWidget=="settings" && selectionVersion==version, "Starting the stopped target preserves Settings");
                        }
                    }
                    File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--cold-appearance"))
                {
                    await Focus("category.appearance");
                    var open = Stopwatch.GetTimestamp();
                    await Command(ControllerButton.A);
                    await Until(() => Find("appearance.acrylic-effects") is { IsEnabled: true } && MainFocusEnabled);
                    checks.Add($"Cold Appearance reached enabled controls in {Stopwatch.GetElapsedTime(open).TotalMilliseconds:F0} ms");
                    await Focus("appearance.acrylic-effects");
                    await Task.Delay(800);
                    if (Focused() != "Widget.appearance.acrylic-effects") throw new InvalidOperationException("Focus moved after load");
                    File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--study-preferences"))
                {
                    await ValidatePreferencePagesAsync(path, checks);
                    File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--theme-detail-navigation"))
                {
                    await SelectAsync("marketplace", true);
                    await Focus("marketplace.tab.themes");
                    await Command(ControllerButton.A);
                    step = "load theme cards";
                    string? Featured() => Tree(surface!).OfType<Control>().Select(AutomationProperties.GetAutomationId)
                        .FirstOrDefault(id => id?.StartsWith("Widget.theme.feature.") == true);
                    await Until(() => Featured() != null);
                    var card = Featured()![7..];
                    await Focus(card);
                    await Command(ControllerButton.A);
                    step = "show theme";
                    await Until(() => Find("theme.try") != null);
                    UseSolidBackdrop();
                    await Task.Delay(1500);
                    await CaptureSettingsListAsync(surface!, path + ".theme.png");
                    const string thumb = "MediaPlayer.Thumbnail.scene-";
                    async Task Navigate(FocusNavigationDirection direction, string target)
                    {
                        step = direction + " to " + target;
                        surface!.MoveFocus(direction, false);
                        await Task.Delay(250);
                        await Until(() => Focused() == target);
                        checks.Add(step);
                    }
                    await Until(() => Focused() == thumb + "0");
                    await Navigate(FocusNavigationDirection.Right, thumb + "1");
                    await Navigate(FocusNavigationDirection.Right, thumb + "2");
                    await Navigate(FocusNavigationDirection.Down, thumb + "2");
                    await Navigate(FocusNavigationDirection.Right, "Widget.theme.try");
                    await Navigate(FocusNavigationDirection.Down, "Widget.theme.install");
                    await Navigate(FocusNavigationDirection.Left, thumb + "2");
                    await Navigate(FocusNavigationDirection.Up, "Widget.theme.back");
                    await Navigate(FocusNavigationDirection.Down, thumb + "2");
                    step = "open and close full screen";
                    await Command(ControllerButton.A);
                    await Until(() => IsMediaFullscreen);
                    await Task.Delay(450);
                    await Command(ControllerButton.B);
                    await Until(() => !IsMediaFullscreen && Focused() == thumb + "2");
                    checks.Add("Fullscreen returned to the same thumbnail");
                    await Task.Delay(400);
                    await Command(ControllerButton.B);
                    await Until(() => Focused() == "Widget." + card);
                    checks.Add("Back restored theme card");
                    File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                    return;
                }
                if (taskFocus || profileOptions || Environment.GetCommandLineArgs().Contains("--study-mapper-layout"))
                {
                    var store = new ControllerProfileStore(new(options.SettingsRoot));
                    var appName = mapperListing ? "Browser" : "ChatGPT";
                    var fixtureTarget = new WidgetRail.WidgetBridge.BridgeMappingTarget(Guid.NewGuid(), new string('C', 64), appName, null, false);
                    if (profileOptions)
                    {
                        var app = new ControllerApplication(new string('C', 64), appName);
                        var initial = await store.LoadAsync();
                        var saved = mapperListing ? await store.AssignAsync(Guid.Empty, app, initial.Desktop.Id) :
                            await store.SaveAsync(Guid.Empty, new(Guid.NewGuid(), "Desk controls", ControllerLayout.Default), app);
                        fixtureTarget = fixtureTarget with { AppliedProfile = saved.Resolve(app.Key)!.Id, AppliedRevision = saved.Revision };
                        await owner!.Session.ExchangeControllerControlAsync(new(ControllerControlState.Active, true, true, true));
                        if (await ExchangeMappingAsync(fixtureTarget) is null)
                            throw new InvalidOperationException("Profile validation target was rejected");
                    }
                    if (taskFocus)
                    {
                        await owner!.Session.ExchangeControllerControlAsync(new(ControllerControlState.Active, true, true, true));
                        if (await ExchangeMappingAsync(new(null, null, null, null, true)) is null)
                            throw new InvalidOperationException("Unknown foreground target was rejected");
                    }
                    await SelectAsync("controller-mapper", true);
                    await Focus("row.A");
                    await Task.Delay(300);
                    async Task Move(FocusNavigationDirection direction, string id)
                    {
                        step = "navigate to " + id;
                        surface!.MoveFocus(direction, false);
                        await Until(() => Focused() == "Widget." + id);
                        await Task.Delay(185);
                    }
                    if (taskFocus)
                    {
                        await Focus("mapper.tasks");
                        await Move(FocusNavigationDirection.Down, "row.A");
                        await Move(FocusNavigationDirection.Down, "row.B");
                        await Move(FocusNavigationDirection.Up, "row.A");
                        await Move(FocusNavigationDirection.Up, "mapper.tasks");
                        await Move(FocusNavigationDirection.Down, "row.A");
                        checks.Add("Task switcher enters the first mapping and can be revisited");
                        await Move(FocusNavigationDirection.Down, "row.B");
                        await Move(FocusNavigationDirection.Left, "mapper.refresh");
                        await Move(FocusNavigationDirection.Right, "row.B");
                        checks.Add("Toolbar returns to the last mapping when Task switcher is present");
                        File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                        return;
                    }
                    if (mapperListing)
                    {
                        UseSolidBackdrop();
                        async Task Capture(string name)
                        {
                            await Task.Delay(450);
                            await CaptureSettingsListAsync(surface!, path + "." + name + ".png");
                            checks.Add("Captured " + name);
                        }
                        await Capture("buttons");
                        foreach (var key in ControllerLayout.Inputs.Skip(1))
                        {
                            await Move(FocusNavigationDirection.Down, "row." + key);
                            if (key == ControllerButton.RightTrigger) await Capture("triggers");
                        }
                        await Move(FocusNavigationDirection.Down, "mapper.stick.left");
                        await Move(FocusNavigationDirection.Down, "mapper.stick.right");
                        await Capture("sticks");
                        File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                        return;
                    }
                    if (profileOptions) UseSolidBackdrop();
                    await Move(FocusNavigationDirection.Left, "mapper.refresh");
                    await Move(FocusNavigationDirection.Right, "row.A");
                    await CaptureSettingsListAsync(surface!, path + ".buttons.png");
                    foreach (var key in ControllerLayout.Inputs.Skip(1))
                        await Move(FocusNavigationDirection.Down, "row." + key);
                    await Move(FocusNavigationDirection.Down, "mapper.stick.left");
                    await Move(FocusNavigationDirection.Down, "mapper.stick.right");
                    await CaptureSettingsListAsync(surface!, path + ".sticks.png");
                    await Command(ControllerButton.A);
                    await Task.Delay(250);
                    surface!.MoveFocus(FocusNavigationDirection.Down, false);
                    await Task.Delay(220);
                    await Command(ControllerButton.A);
                    await Until(() => Find("mapper.review") != null);
                    await Task.Delay(300);
                    await Move(FocusNavigationDirection.Left, "mapper.review");
                    await CaptureSettingsListAsync(surface!, path + ".review.png");
                    await Move(FocusNavigationDirection.Right, "mapper.stick.right");
                    await Move(FocusNavigationDirection.Up, "mapper.stick.left");
                    await Move(FocusNavigationDirection.Up, "row.RightTrigger");
                    if (profileOptions)
                    {
                        await Focus("options");
                        await Command(ControllerButton.A);
                        await Until(() => Focused() == "Widget.dialog.edit.name");
                        FrameworkElement OptionsLayer()
                        {
                            // Modal content lives in the shell portal, outside the page subtree.
                            var node = (DependencyObject)FocusManager.GetFocusedElement(XamlRoot);
                            while (node is not Presentation.WidgetModalPanel && VisualTreeHelper.GetParent(node) is { } parent)
                                node = parent;
                            return node as Presentation.WidgetModalPanel ??
                                throw new InvalidOperationException("The focused mapper dialog is unavailable.");
                        }
                        async Task CaptureModal(string name)
                        {
                            await Task.Delay(300);
                            await CaptureSettingsListAsync(OptionsLayer(), path + "." + name + ".png");
                        }
                        async Task CheckCommit(bool pending)
                        {
                            var label = pending ? "Save" : "Done";
                            var loops = pending && !DockMotion.Reduced ? 1 : 0;
                            step = $"{label} with {loops} active pulses";
                            await Until(() =>
                            {
                                var actual = Tree(OptionsLayer()).OfType<Button>().FirstOrDefault(b =>
                                    AutomationProperties.GetAutomationId(b) == "Widget.dialog.edit.done")?.Content as TextBlock;
                                step = $"Expected {label}/{loops}, got {actual?.Text}/{surface!.RunningAnimations}";
                                return string.Equals(actual?.Text, label, StringComparison.OrdinalIgnoreCase) &&
                                    surface.RunningAnimations == loops;
                            });
                            if (Focused() != "Widget.dialog.edit.name")
                                throw new InvalidOperationException("Options changed focus while updating Save");
                        }
                        async Task Rename(string name)
                        {
                            await Command(ControllerButton.A);
                            await Until(() => surface!.ControllerTextEntry is { IsLoaded: true });
                            var dialog = surface!.ControllerTextEntry!;
                            // Buffered text uses the native TextBox selection. Ctrl+A via
                            // the live-edit keyboard handler only selects in browser dialogs.
                            var inputBox = Descendants(dialog).OfType<TextBox>().Single();
                            inputBox.SelectAll();
                            dialog.InsertForValidation(name);
                            if (inputBox.Text != name) throw new InvalidOperationException("The profile name was not replaced.");
                            dialog.HandleKeyboardKey(Windows.System.VirtualKey.Enter);
                            await Until(() => surface.ControllerTextEntry == null && Focused() == "Widget.dialog.edit.name");
                        }
                        await CaptureModal("clean");
                        await CheckCommit(false);
                        await Rename("Game controls");
                        await CheckCommit(true);
                        await Task.Delay(560);
                        await CaptureModal("pending");
                        await Rename("Desk controls");
                        await CheckCommit(false);
                        await Rename("Game controls");
                        await CheckCommit(true);
                        checks.Add("Save follows edits and reverts without stealing focus, motion policy " + Appearance.Motion);
                        await Move(FocusNavigationDirection.Up, "dialog.edit.dismiss");
                        await Move(FocusNavigationDirection.Right, "dialog.edit.done");
                        await Command(ControllerButton.A);
                        step = "options save with remap pending";
                        await Until(() => MainFocusEnabled && Find("mapper.review") != null && !Focused().StartsWith("Widget.dialog."));
                        await Task.Delay(360);
                        var saved = (await store.LoadAsync()).Items.Single();
                        if (saved.Name != "Game controls" || saved.Layout.Controls.Active || surface!.RunningAnimations != 0)
                            throw new InvalidOperationException("Save left a pulse running or failed to isolate the pending remap");
                        await CaptureSettingsListAsync(surface!, path + ".saved.png");
                        await Focus("undo");
                        await Command(ControllerButton.A);
                        await Until(() => Find("mapper.review") == null && Find("options") != null);
                        checks.Add("Rename saved directly, pending stick change remained undoable");

                        await Focus("profiles");
                        await Command(ControllerButton.A);
                        await Until(() => Focused() == "Widget.dialog.profiles.load." + saved.Id.ToString("N"));
                        await CaptureModal("profiles");
                        await Command(ControllerButton.B);
                        async Task ChangeMode(ControllerMappingMode mode)
                        {
                            await Focus("mapper.mode." + mode);
                            await Command(ControllerButton.A);
                            await Until(() => Find("mapper.mode." + mode) is { } control &&
                                AutomationProperties.GetName(control).EndsWith(", Selected", StringComparison.Ordinal));
                            var current = await store.LoadAsync();
                            if (current.Mode != mode || current.Items.Single().Id != saved.Id ||
                                current.AssignmentFor(fixtureTarget.Key)?.ProfileId != saved.Id)
                                throw new InvalidOperationException("Mode switch changed the app mapping or saved layout");
                        }
                        await ChangeMode(ControllerMappingMode.Desktop);
                        await CaptureSettingsListAsync(surface!, path + ".global.png");
                        await ChangeMode(ControllerMappingMode.Default);
                        await CaptureSettingsListAsync(surface!, path + ".default.png");
                        await ChangeMode(ControllerMappingMode.Auto);
                        await Focus("mapper.assign");
                        await Command(ControllerButton.A);
                        await Until(() => Focused() == "Widget.dialog.assign.dismiss");
                        await CaptureModal("activate");
                        await Move(FocusNavigationDirection.Down, "dialog.assign.new.app");
                        await Command(ControllerButton.A);
                        await Until(() => Focused() == "Widget.dialog.create.name");
                        await CaptureModal("create");
                        await Command(ControllerButton.B);
                        await Until(() => Focused().StartsWith("Widget.dialog.assign."));
                        await Command(ControllerButton.B);
                        await Until(() => MainFocusEnabled);
                        await Focus("mapper.mappings");
                        await Command(ControllerButton.A);
                        await Until(() => Focused() == "Widget.dialog.mappings.dismiss");
                        await CaptureModal("mappings");
                        await Command(ControllerButton.B);
                        await Until(() => MainFocusEnabled);
                        var final = await store.LoadAsync();
                        if (final.Items.Length != 1 || final.Assignments.Single().ProfileId != saved.Id)
                            throw new InvalidOperationException("Cancelling creation changed the existing app assignment");
                        checks.Add("Default, Desktop and Auto preserve the editing profile and app assignment. App creation cancels cleanly");
                        foreach (var decision in new uint[] { 3, 0, 2, 4 })
                        {
                            step = "replacement controller confirmation " + decision;
                            uint response = 1;
                            bool opened = false;
                            int accepted = 0;
                            var progress = ControllerSwitchProgress.Switching;
                            uint Reply(ControllerSwitchOperation operation)
                            {
                                if (operation == ControllerSwitchOperation.Open) opened = true;
                                if (operation == ControllerSwitchOperation.Accept) ++accepted;
                                if (operation == ControllerSwitchOperation.Progress) return (uint)progress;
                                return operation == ControllerSwitchOperation.Poll ? response : 1u;
                            }
                            var confirmation = ConfirmControllerSwitchAsync(decision == 3, Reply);
                            await Until(() => opened && HostChoiceActive);
                            await Task.Delay(210);
                            await Until(() => Focused() == "Host.Choice.Primary");
                            if (decision != 0)
                                await CaptureSettingsListAsync(hostChoiceDialog!, path + $".switch{decision}.png");
                            response = decision == 4 ? 2u : decision;
                            if (response == 2)
                            {
                                await Until(() => accepted == 1 && hostChoiceDialog?.CloseButtonText == "Hide");
                                var prompt = hostChoiceDialog!;
                                prompt.CompleteChoice("switch");
                                await Task.Delay(420);
                                var loading = Descendants(prompt).OfType<ProgressBar>().Single(p =>
                                    AutomationProperties.GetAutomationId(p) == "Host.Choice.Progress");
                                if (!ReferenceEquals(prompt, hostChoiceDialog) || !loading.IsIndeterminate ||
                                    prompt.IsPrimaryButtonEnabled || confirmation.IsCompleted || accepted != 1)
                                    throw new InvalidOperationException("Pending switch lost its dialog or submitted twice");
                                await CaptureSettingsListAsync(prompt, path + ".switch-loading.png");
                                if (decision == 4)
                                {
                                    progress = ControllerSwitchProgress.Unavailable;
                                    await Until(() => !loading.IsIndeterminate && prompt.CloseButtonText == "Close");
                                    prompt.Hide();
                                }
                                else
                                {
                                    progress = ControllerSwitchProgress.AwaitingRelease;
                                    await Until(() => Descendants(prompt).OfType<TextBlock>()
                                        .Any(t => t.Text.Contains("center both sticks")));
                                    progress = ControllerSwitchProgress.Active;
                                }
                            }
                            await confirmation.WaitAsync(TimeSpan.FromSeconds(4));
                            if (accepted != (response == 2 ? 1 : 0) || HostChoiceActive)
                                throw new InvalidOperationException("Incorrect replacement decision or modal teardown");
                        }
                        checks.Add("Replacement dialog cancels, expires, stays open during switching and release, and reports failure");
                    }
                    checks.Add("All fourteen mappings, stick selection, header actions and focus return");
                    File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                    return;
                }
                if (Environment.GetCommandLineArgs().Contains("--study-live-artwork"))
                {
                    await ValidateLiveArtworkAsync(path, checks);
                    File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
                    return;
                }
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
                    string? linkedKey = null;
                    if (uint.TryParse(FrontendArguments.Value(Environment.GetCommandLineArgs(), "--mapper-target-pid"), out var pid))
                    {
                        step = "verify application identity";
                        var native = (await TaskWindows.GetWindowsAsync(lifetime.Token)).Select(w => w.PreviewTarget)
                            .First(t => t?.ProcessId == pid)!;
                        var windows = new WindowsWindowActivation.WindowsTaskWindowActivation();
                        var identity = windows.ResolveControllerApplication(new(Convert.ToUInt64(native.Handle, 16), pid,
                            Convert.ToUInt64(native.ProcessCreated, 16), native.ClassName)) ?? throw new InvalidOperationException("Unverified application");
                        linkedKey = identity.Key;
                        if (await ExchangeMappingAsync(new(Guid.NewGuid(), identity.Key, identity.DisplayName, null, false)) is null)
                            throw new InvalidOperationException("App ticket rejected");
                        checks.Add("Verified running application and supplied its return ticket — " + identity.DisplayName);
                    }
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
                    var originalLayout = "dialog.profiles.load." + Guid.Empty.ToString("N");
                    await To(originalLayout, FocusNavigationDirection.Right, "dialog.profiles.new");
                    await To("dialog.profiles.new", FocusNavigationDirection.Down, "dialog.profiles.copy");
                    await To("dialog.profiles.copy", FocusNavigationDirection.Down, "dialog.profiles.import");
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
                    void Sample(ushort down, ushort pressed, NavigationDirection direction = NavigationDirection.None, bool stick = false)
                    {
                        var frame = ControllerFrame.Create();
                        frame.Connected = 1;
                        frame.State.Buttons = down;
                        frame.PressedButtons = pressed;
                        if (direction != NavigationDirection.None)
                        {
                            var nav = new NavigationEvent { Direction = direction, Phase = NavigationPhase.Pressed };
                            if (stick) frame.StickNavigation = nav;
                            else frame.DpadNavigation = nav;
                        }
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
                    var guard = DialogMouseSession ?? throw new InvalidOperationException("No overlay mouse session");
                    guard.Begin();
                    step = "row skips source and offers manual list";
                    await Until(() => identifyButton != null && hostChoiceDialog is { IsLoaded: true });
                    await Task.Delay(160);
                    Sample(0, 0);
                    if (guard.WaitingForMovement && Validation.OverlayMouseValidationPage.CursorVisible())
                        throw new InvalidOperationException("Opening the editor exposed a stationary mouse");
                    checks.Add(guard.WaitingForMovement ? "Stationary mouse hidden over the controller editor" : "Physical pointer moved during editor check");
                    guard.End();
                    step = "browse controller assignments";
                    var editor = hostChoiceDialog!;
                    await Until(() => editor.FocusedChoiceId == "pad");
                    await CaptureSettingsListAsync((FrameworkElement)editor.Content, path + ".editor.png");
                    Sample(0x1000, 0x1000);
                    Sample(0, 0);
                    await Until(() => editor.FocusedChoiceId == "record");
                    Sample(0x2000, 0x2000);
                    Sample(0, 0);
                    await Until(() => editor.FocusedChoiceId == "pad");
                    Sample(2, 2, NavigationDirection.Down);
                    Sample(0, 0);
                    await Until(() => editor.FocusedChoiceId == "mouse");
                    guard.End();
                    Sample(0, 0);
                    if (guard.WaitingForMovement) throw new InvalidOperationException("Idle controller stole pointer ownership");
                    Sample(0, 0, NavigationDirection.Up, stick:true);
                    Sample(0, 0);
                    await Until(() => editor.FocusedChoiceId == "pad");
                    if (!guard.WaitingForMovement)
                        throw new InvalidOperationException("Stick did not reclaim pointer ownership");
                    // GetCursorInfo can still report the previous arrow in the
                    // same dispatcher turn as SetCursor. Bound the visibility
                    // check to one mouse guard tick, without delaying ownership.
                    var cursorDeadline = Environment.TickCount64 + 33;
                    while (guard.WaitingForMovement && Validation.OverlayMouseValidationPage.CursorVisible() &&
                           Environment.TickCount64 < cursorDeadline)
                        await Task.Delay(1);
                    if (!guard.WaitingForMovement || Validation.OverlayMouseValidationPage.CursorVisible())
                        throw new InvalidOperationException($"Stick failed to hide cursor, guard={guard.WaitingForMovement}, {Validation.OverlayMouseValidationPage.NativeHit()}");
                    checks.Add("A opens Controller, B goes back, D-pad and stick navigate immediately without View");
                    checks.Add("Idle frames leave the mouse available and stick navigation hides it again");
                    Sample(0x1000, 0x1000);
                    Sample(0, 0);
                    await Until(() => editor.FocusedChoiceId == "record");
                    foreach (var key in ControllerLayout.Buttons.Take(8))
                    {
                        Sample(2, 2, NavigationDirection.Down);
                        Sample(0, 0);
                        await Until(() => editor.FocusedChoiceId == "pad." + key);
                    }
                    Sample(0x1000, 0x1000);
                    Sample(0, 0);
                    step = "swap prompt";
                    await Until(() => Focused() == "Widget.dialog.conflict.swap");
                    await Command(ControllerButton.A);
                    await Until(() => Focused() == "Widget.row.B");
                    await Command(ControllerButton.X);
                    step = "reset B";
                    await Until(() => Find("row.B") is {} row && !AutomationProperties.GetName(row).Contains("unsaved"));
                    checks.Add("Controller swap, focus return and X reset");
                    foreach (var (category, actions, expected) in new[]
                    {
                        ("mouse", new[] { "key.2" }, "Right click"),
                        ("keys", new[] { "ctrl", "letters", "key.67" }, "Ctrl + C")
                    })
                    {
                        step = "assign " + category;
                        await Command(ControllerButton.A);
                        await Until(() => identifyButton != null && hostChoiceDialog is { IsLoaded:true, IsOpenForValidation:true });
                        var picker = hostChoiceDialog!;
                        foreach (var id in actions.Prepend(category))
                        {
                            await Until(() => picker.ChoiceIdsForValidation.Contains(id));
                            if (hostChoiceDialog != picker) throw new InvalidOperationException("Editor replaced");
                            Sample(0, 0);
                            var ids = picker.ChoiceIdsForValidation.ToList();
                            await Until(() => picker.FocusedChoiceId is not null);
                            var index = ids.IndexOf(picker.FocusedChoiceId!);
                            var destination = ids.IndexOf(id);
                            while (index != destination)
                            {
                                var down = index < destination;
                                var mask = (ushort)(down ? 2 : 1);
                                Sample(mask, mask, down ? NavigationDirection.Down : NavigationDirection.Up);
                                Sample(0, 0);
                                index += down ? 1 : -1;
                                await Until(() => picker.FocusedChoiceId == ids[index]);
                            }
                            Sample(0x1000, 0x1000);
                            Sample(0, 0);
                            await Task.Delay(90);
                        }
                        await Until(() => Focused() == "Widget.row.B" && Find("row.B") is { } row &&
                            AutomationProperties.GetName(row).Contains(expected));
                        await Command(ControllerButton.X);
                        await Until(() => Find("row.B") is {} row && !AutomationProperties.GetName(row).Contains("unsaved"));
                        checks.Add("Unified editor returned " + expected + " and restored focus");
                    }
                    await Focus("identify");
                    await Command(ControllerButton.A);
                    step = "identify trigger";
                    await Until(() => identifyButton != null && hostChoiceDialog is { IsOpenForValidation:true });
                    Sample(0, 0);
                    var pull = ControllerFrame.Create();
                    pull.Connected = 1;
                    pull.State.RightTrigger = 100;
                    pull.RightTriggerPressed = 1;
                    Receive(pull);
                    Sample(0, 0);
                    await Until(() => hostChoiceDialog?.FocusedChoiceId == "mouse");
                    Sample(0x1000, 0x1000);
                    Sample(0, 0);
                    await Until(() => hostChoiceDialog?.FocusedChoiceId == "key.1");
                    Sample(0x1000, 0x1000);
                    Sample(0, 0);
                    step = "trigger maps to click";
                    await Until(() => Find("row.RightTrigger") is { } trigger &&
                        AutomationProperties.GetName(trigger).Contains("Left click"));
                    await Focus("row.RightTrigger");
                    await Command(ControllerButton.X);
                    await Until(() => Find("row.RightTrigger") is { } trigger &&
                        !AutomationProperties.GetName(trigger).Contains("Left click"));
                    checks.Add("RT press, mouse picker, left click and reset to analog");
                    await Focus("profiles");
                    await Command(ControllerButton.A);
                    // The profiles menu restores its last focused action (Import).
                    await To("dialog.profiles.import", FocusNavigationDirection.Up, "dialog.profiles.copy");
                    await To("dialog.profiles.copy", FocusNavigationDirection.Up, "dialog.profiles.new");
                    await Command(ControllerButton.A);
                    // Resetting the individual rows kept our unsaved profile copy.
                    await To("dialog.discard.dismiss", FocusNavigationDirection.Down, "dialog.discard.discard");
                    await Command(ControllerButton.A);
                    step = "new profile with desktop starting layout";
                    await Until(() => Focused() == "Widget.dialog.create.name");
                    // The wide name field straddles the two starting layouts.
                    // XY focus may enter either segment, depending on DPI rounding.
                    surface!.MoveFocus(FocusNavigationDirection.Down, false);
                    await Until(() => Focused() is "Widget.dialog.create.default" or "Widget.dialog.create.desktop");
                    if (Focused() == "Widget.dialog.create.default")
                        await To("dialog.create.default", FocusNavigationDirection.Right, "dialog.create.desktop");
                    await To("dialog.create.desktop", FocusNavigationDirection.Left, "dialog.create.default");
                    await To("dialog.create.default", FocusNavigationDirection.Right, "dialog.create.desktop");
                    await Command(ControllerButton.A);
                    await To("dialog.create.desktop", FocusNavigationDirection.Down, "dialog.create.create.save");
                    await Command(ControllerButton.A);
                    await Until(() => MainFocusEnabled && Find("mapper.refresh") != null && !Focused().StartsWith("Widget.dialog."));
                    if (linkedKey != null)
                    {
                        var id = (await new ControllerProfileStore(new(options.SettingsRoot)).LoadAsync()).Items.Single().Id;
                        await Focus("mapper.assign");
                        await Command(ControllerButton.A);
                        await To("dialog.assign.dismiss", FocusNavigationDirection.Down, "dialog.assign.new.app");
                        await To("dialog.assign.new.app", FocusNavigationDirection.Down,
                            "dialog.assign.bind." + ControllerProfiles.Empty.Desktop.Id.ToString("N"));
                        await To("dialog.assign.bind." + ControllerProfiles.Empty.Desktop.Id.ToString("N"), FocusNavigationDirection.Down,
                            "dialog.assign.bind." + id.ToString("N"));
                        await Command(ControllerButton.A);
                        await Until(() => MainFocusEnabled && !Focused().StartsWith("Widget.dialog."));
                    }
                    await Focus("row.B");
                    await Command(ControllerButton.X);
                    await Until(() => Find("mapper.review") != null);
                    await Focus("row.B");
                    await Task.Delay(200);
                    await To("row.B", FocusNavigationDirection.Up, "row.A");
                    await Task.Delay(120);
                    await To("row.A", FocusNavigationDirection.Left, "mapper.review");
                    await Task.Delay(140);
                    await CaptureSettingsListAsync(surface!, path + ".review.png");
                    await To("mapper.review", FocusNavigationDirection.Left, "undo");
                    await To("undo", FocusNavigationDirection.Right, "mapper.review");
                    await To("mapper.review", FocusNavigationDirection.Right, "row.A");
                    foreach (var row in new[] { "row.LeftBumper", "row.RightTrigger" })
                    {
                        await Focus(row);
                        await Task.Delay(220);
                        await To(row, FocusNavigationDirection.Left, "mapper.review");
                        await To("mapper.review", FocusNavigationDirection.Right, row);
                    }
                    await To("row.RightTrigger", FocusNavigationDirection.Down, "mapper.stick.left");
                    await To("mapper.stick.left", FocusNavigationDirection.Down, "mapper.stick.right");
                    await Task.Delay(240);
                    await CaptureSettingsListAsync(surface!, path + ".sticks.png");
                    await To("mapper.stick.right", FocusNavigationDirection.Left, "mapper.review");
                    await To("mapper.review", FocusNavigationDirection.Right, "mapper.stick.right");
                    await To("mapper.stick.right", FocusNavigationDirection.Left, "mapper.review");
                    checks.Add("Buttons, triggers and inline stick selectors reach header and restore remembered rows");
                    await Command(ControllerButton.A);
                    step = "review the pending reset without changing the saved desktop preset";
                    await Until(() => Focused() == "Widget.dialog.review.save");
                    await Command(ControllerButton.B);
                    await Focus("undo");
                    await Command(ControllerButton.A);
                    await Until(() => MainFocusEnabled && Find("mapper.refresh") != null);
                    var savedMappings = await new ControllerProfileStore(new(options.SettingsRoot)).LoadAsync();
                    var savedDesktop = savedMappings.Items.Single();
                    if (savedMappings.Assignments.SingleOrDefault()?.Application.Key != linkedKey ||
                        savedMappings.Mode != ControllerMappingMode.Auto ||
                        !savedDesktop.Layout.Compile().SequenceEqual(ControllerLayout.Desktop.Compile()))
                        throw new InvalidOperationException("Desktop profile changed during round trip");
                    checks.Add(linkedKey is null ? "Desktop preset saved through the native editor without assigning an app" :
                        "Assigned the verified app through controller navigation and retained all bindings");
                    await Focus("profiles");
                    await Command(ControllerButton.A);
                    await Until(() => Focused().StartsWith("Widget.dialog.profiles."));
                    await Task.Delay(250);
                    var panel = (DependencyObject)FocusManager.GetFocusedElement(XamlRoot);
                    while (VisualTreeHelper.GetParent(panel) is { } parent && parent is FrameworkElement { ActualWidth: >0 and <1000 })
                        panel = parent;
                    if (panel is FrameworkElement profilesBody)
                        await CaptureSettingsListAsync(profilesBody, path + ".profiles.png");
                    await Command(ControllerButton.B);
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
