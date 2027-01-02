using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.WidgetProtocol;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using Microsoft.UI.Xaml.Input;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class WidgetCatalogItemContent
{
    internal Border SelectionMarkForTest => selectedMark;
    internal bool DockFocusPaint => framed && plate.Opacity == 1 && outline?.IsVisible == true;
    internal bool ReplayReady(double value) => replayArc?.IsLoaded == true && ringPaint?.Value == value;
    internal void CheckBounds(bool expectFocus)
    {
        if (DockFocusPaint != expectFocus || (expectFocus && selectionOwner!.UseSystemFocusVisuals))
            throw new InvalidOperationException("Unexpected dock focus presentation");
        if (badges.Scale.X != 1 || badges.Scale.Y != 1) throw new InvalidOperationException("Badges magnified");
        foreach (var part in badges.Children.OfType<Border>().Where(x => x.Visibility == Visibility.Visible))
        {
            var bounds = part.TransformToVisual(stage).TransformBounds(new(0, 0, part.ActualWidth, part.ActualHeight));
            if (bounds.X < -.5 || bounds.Y < -.5 || bounds.Right > tileSize + .5 || bounds.Bottom > tileSize - 4)
                throw new InvalidOperationException($"Clipped badge at {bounds} in {tileSize}");
        }
    }

    internal void CheckPointerLens(double expected)
    {
        if (Math.Abs(lens.Scale.X - expected) > .001 || lens.ScaleTransition != null ||
            lens.TranslationTransition != null || Math.Abs(lens.RasterizationScale - peakPaintScale) > .001)
            throw new InvalidOperationException("Dock icon is behind the pointer or changed its raster budget.");
    }
}

internal sealed partial class OverlayShellPage
{
    // Dispatch identical pointer samples independently of the actual desktop
    // cursor. Include a reversal on every pass and observe the rendered cadence.
    private async Task ValidateLensAsync(string path)
    {
        var pitch = railGeometry.TileSize + dockLayout!.Gap;
        var rendered = new List<double>(160);
        var handlers = new List<double>(160);
        var clock = Stopwatch.StartNew();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var last = clock.Elapsed;
        int frame = 0;
        long allocated = 0;
        void Tick(object? sender, object args)
        {
            if (frame >= 132) return;
            var t = clock.Elapsed;
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var sample = 0; sample < 8; sample++)
            {
                var step = (frame * 8 + sample) % 320;
                var position = .5 + 4 * (1 - Math.Abs(step / 160d - 1));
                lensPointer = position * pitch;
                UpdateDockLens();
            }
            if (frame >= 12)
            {
                handlers.Add((clock.Elapsed - t).TotalMilliseconds);
                rendered.Add((t - last).TotalMilliseconds);
                allocated += GC.GetAllocatedBytesForCurrentThread() - start;
            }
            last = t;
            if (++frame == 132) ready.TrySetResult();
        }
        CompositionTarget.Rendering += Tick;
        try { await ready.Task.WaitAsync(TimeSpan.FromSeconds(12)); }
        finally { CompositionTarget.Rendering -= Tick; }
        foreach (var at in new[] { 1, 2, 4 })
        {
            lensPointer = (at + .5) * pitch;
            UpdateDockLens();
            var active = statusTiles.Single(t => t.Descriptor == RailItems[at]);
            var peak = ProductionShellGeometry.Lens(0, RailIconSize, pitch, dock.Magnification);
            active.CheckPointerLens(1 + peak);
            pressedTile = active.Descriptor!.Id;
            UpdateDockLens();
            active.CheckPointerLens((1 + peak) * .93);
            pressedTile = null;
            UpdateDockLens();
            active.CheckPointerLens(1 + peak);
            await Task.Delay(260);
            await CaptureSettingsListAsync(ProductionLayout, path + $".{at}.png");
        }
        if (activeWidget != "settings") throw new InvalidOperationException("Hover changed widget");
        double P95(List<double> samples) => samples.Order().ElementAt(113);
        var checks = new[] { $"960 synthetic moves on {statusTiles.Count} loaded items, UI handlers {handlers.Sum():F1} ms, P95 per burst {P95(handlers):F3} ms, allocations {allocated}, P95 UI interval {P95(rendered):F2} ms" };
        File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks, rendered, handlers, allocated }));
    }

    private MenuFlyoutSubItem? TestMemberBranch(string id) =>
        trayMenu?.Flyout.Items.OfType<MenuFlyoutSubItem>().SingleOrDefault(i => Equals(i.Tag, id));

    private IEnumerable<MenuFlyoutItem> TestMemberCommands(string id)
    {
        static IEnumerable<MenuFlyoutItem> Leaves(MenuFlyoutSubItem parent)
        {
            foreach (var entry in parent.Items)
                if (entry is MenuFlyoutItem action) yield return action;
                else if (entry is MenuFlyoutSubItem nested)
                    foreach (var child in Leaves(nested)) yield return child;
        }
        return TestMemberBranch(id) is { } branch ? Leaves(branch) : Enumerable.Empty<MenuFlyoutItem>();
    }

    // Use the real command builder and item presenters without showing a popup
    // or sending input. The foreground probe below checks input and focus.
    private async Task<object> CheckHiddenGroupCommandsAsync(CancellationToken token)
    {
        var original = dock;
        var previous = activeWidget;
        var version = selectionVersion;
        var ids = new[] { "capture-library", "performance-monitor", "controller-mapper", "power" };
        var runs = new List<object>();
        // MainWindow normally registers the shell's popup theme.
        InitializeShellChrome();
        try
        {
            SetForeground(true);
            await ChangeDockAsync(ids.Aggregate(original, (layout, id) => layout.Assign(id, "Controls")));
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var representative = RailRepresentative(ids[0])!;
                var folder = dock.FolderFor(ids[0]);
                bool Current() => !retired && visible && foreground && selectionVersion == version &&
                    ReferenceEquals(folder, dock.FolderFor(ids[0]));
                var watch = Stopwatch.StartNew();
                var before = popupTheme.MenuPasses;
                var menu = new TrayMenu(representative, version, new(), Tray, [], "Controls", false, Current);
                trayMenu = menu;
                BuildTrayCommands(menu, representative, true, Current);
                menu.Navigation = new(menu.Flyout, Current);
                menu.Theme = Presentation.NativePopupTheme.Menu(menu.Flyout, this)
                    ?? throw new InvalidOperationException("Missing shell popup theme.");
                var buildMs = watch.Elapsed.TotalMilliseconds;
                var commands = 0;
                foreach (var id in ids)
                {
                    var branch = TestMemberBranch(id) ?? throw new InvalidOperationException("Missing branch " + id);
                    var open = (MenuFlyoutItem)branch.Items[0];
                    var presenter = new MenuFlyoutPresenter();
                    foreach (var action in branch.Items) presenter.Items.Add(action);
                    ProductionLayout.Children.Add(presenter);
                    try
                    {
                        while (!open.IsLoaded) await Task.Delay(10, token);
                        if (!ReferenceEquals(presenter.Style, menu.Flyout.MenuFlyoutPresenterStyle) ||
                            open.Text != "Open " + branch.Text || !open.Resources.ContainsKey("MenuFlyoutItemForeground"))
                            throw new InvalidOperationException("Incorrectly styled or routed member " + id);
                        commands += TestMemberCommands(id).Count();
                    }
                    finally { ProductionLayout.Children.Remove(presenter); presenter.Items.Clear(); }
                }
                var passes = popupTheme.MenuPasses - before;
                if (passes != 1 || !Current() || activeWidget != previous)
                    throw new InvalidOperationException($"Group inspection changed selection or styled the menu {passes} times.");
                runs.Add(new { buildMs, commands, passes });
                if (attempt == 0) CloseTrayMenu(false);
                else
                {
                    var clear = menu.Items.Single(i => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(i)
                        == "Overlay.TrayCommand.Folder.Clear");
                    await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)clear.Command).ExecuteAsync(null);
                }
            }
            if (trayMenu != null || activeWidget != previous || ids.Any(id => dock.FolderFor(id) != null ||
                RailRepresentative(id)?.Id != id))
                throw new InvalidOperationException("Ungroup did not restore the four independent tiles.");
            return new { runs, members = ids.Length, activeWidget, ungrouped = true };
        }
        finally { CloseTrayMenu(false); await ChangeDockAsync(original); DisposeShellChrome(); }
    }

    // Opt in because this test sends real keyboard events to the focused test shell.
    private async Task ValidateGroupNavigationAsync(string path)
    {
        var original = dock;
        var checks = new List<string>();
        async Task Wait(Func<bool> ready, string step)
        {
            var clock = Stopwatch.StartNew();
            while (!ready())
            {
                if (clock.Elapsed.TotalSeconds > 5)
                    throw new TimeoutException($"{step} active={activeWidget} focus={FocusedTrayWidget()?.Id} menu={trayMenu?.Folder} target={trayMenu?.Owner.Id} member={trayMenu?.Navigation?.Focused()?.Tag} interactive={interactive}");
                await Task.Delay(20);
            }
        }
        async Task Press(ControllerButton button)
        {
            await RouteButtonAsync(button, ControllerEventPhase.Pressed);
            await RouteButtonAsync(button, ControllerEventPhase.Released);
        }
        try
        {
            await SelectAsync("settings", false);
            var grouped = original.Assign("controller-mapper", "Controls").Assign("power", "Controls");
            await ChangeDockAsync(grouped, "controller-mapper");
            bool GroupFocused() => !interactive && !switching && foreground && pendingTrayFocus == null &&
                trayMenu is null && FocusedTrayWidget() is { Id: "controller-mapper" } member &&
                Tray.ContainerFromItem(member) is Control { IsLoaded: true, ActualWidth: > 0 };
            await Wait(GroupFocused, "focus group");
            foreach (var key in new[] { Windows.System.VirtualKey.Enter, Windows.System.VirtualKey.Space })
            {
                Validation.NativeContextProbeInput.PressKey(key);
                await Wait(() => trayMenu is { GroupPicker: true, Folder: "Controls" } menu && menu.Items[0].IsLoaded, key.ToString());
                await Task.Delay(180);
                await Press(ControllerButton.B);
                await Wait(GroupFocused, "Back to group");
                checks.Add($"{key} opens group and Back restores group focus");
            }
            Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Up);
            await Wait(() => trayMenu is null && MainFocusEnabled && !switching && activeWidget == "settings" &&
                FocusedTrayWidget() is null, "keyboard Up to visible widget outside the group");
            checks.Add("Keyboard Up enters the visible widget without selecting the first group member");

            await SelectAsync("power", false);
            await Wait(GroupFocused, "group projects second member");
            var frame = ControllerFrame.Create();
            frame.Connected = 1;
            frame.DpadNavigation = new() { Direction = NavigationDirection.Up, Phase = NavigationPhase.Pressed };
            Receive(frame);
            await Wait(() => trayMenu is null && MainFocusEnabled && !switching && activeWidget == "power" &&
                FocusedTrayWidget() is null, "controller Up enters second member");
            checks.Add("D-pad Up preserves the active non-leading group member");
            await SelectAsync("power", false);
            await Wait(GroupFocused, "return to group");
            await Press(ControllerButton.A);
            await Wait(() => trayMenu is { GroupPicker: true } menu && menu.Items[0].IsLoaded, "A opens group");
            checks.Add("Controller A still opens the group");
            await Press(ControllerButton.B);
            await Wait(GroupFocused, "return from picker");
            await Press(ControllerButton.Menu);
            await Wait(() => TestMemberBranch("controller-mapper")?.IsLoaded == true, "Menu opens grouped commands");
            await Task.Delay(200);
            var root = trayMenu!;
            var first = TestMemberBranch("controller-mapper")!;
            var second = TestMemberBranch("power")!;
            bool At(MenuFlyoutItemBase item) => ReferenceEquals(root, trayMenu) && item.IsLoaded && item.FocusState != FocusState.Unfocused;
            var openFirst = (MenuFlyoutItem)first.Items[0];
            var openSecond = (MenuFlyoutItem)second.Items[0];
            await Wait(() => At(first), "first group command");
            await Press(ControllerButton.A);
            await Wait(() => At(openFirst), "A enters first submenu");
            await Press(ControllerButton.B);
            await Wait(() => At(first), "B returns to first member");
            NavigateTray(FocusNavigationDirection.Down);
            await Wait(() => At(second), "D-pad Down to Power");
            NavigateTray(FocusNavigationDirection.Right);
            await Wait(() => At(openSecond), "D-pad Right to Power commands");
            var arrangement = second.Items.OfType<MenuFlyoutSubItem>().Single(i =>
                Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(i) == "Overlay.TrayGroup.Dock");
            for (int n = 0; n < second.Items.Count && !At(arrangement); n++)
            {
                NavigateTray(FocusNavigationDirection.Down);
                await Task.Delay(30);
            }
            await Wait(() => At(arrangement), "Dock in Power submenu");
            NavigateTray(FocusNavigationDirection.Right);
            await Wait(() => At(arrangement.Items[0]), "nested Dock commands");
            await Press(ControllerButton.B);
            await Wait(() => At(arrangement), "Back one level");
            NavigateTray(FocusNavigationDirection.Left);
            await Wait(() => At(second), "Left back to Power");
            if (activeWidget != "power" || requestedWidget != "power" || openSecond.Text != "Open " + second.Text)
                throw new InvalidOperationException("Inspecting a member changed the selected widget");
            checks.Add("Menu, A, B and D-pad navigate two tiers and return to the right member without switching");
            await Press(ControllerButton.B);
            await Wait(GroupFocused, "Back returns to group icon");
            Validation.NativeContextProbeInput.Keyboard(true);
            await Wait(() => TestMemberBranch("controller-mapper") is { IsLoaded: true, FocusState: not FocusState.Unfocused }, "Shift+F10");
            await Task.Delay(180);
            Validation.NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Right);
            await Wait(() => TestMemberBranch("controller-mapper")?.Items[0].IsLoaded == true, "keyboard submenu");
            Validation.NativeContextProbeInput.Escape();
            await Wait(() => TestMemberBranch("controller-mapper")?.Items[0].IsLoaded == false, "Escape one level");
            Validation.NativeContextProbeInput.Escape();
            await Wait(GroupFocused, "Escape closes the menu");
            checks.Add("Shift+F10, Right and Escape navigate the native tiers");
            var four = grouped.Assign("capture-library", "Controls").Assign("performance-monitor", "Controls");
            await ChangeDockAsync(four, "power");
            var anchor = RailRepresentative("power");
            await Wait(() => anchor != null && pendingTrayFocus == null && !switching && foreground &&
                Tray.ContainerFromItem(anchor) is Control { IsLoaded: true, ActualWidth: > 0 } &&
                FocusedTrayWidget() == anchor, "four-member group");
            var passes = popupTheme.MenuPasses;
            await Press(ControllerButton.Menu);
            var members = catalogItems.Where(item => four.FolderFor(item.Id)?.Name == "Controls").ToArray();
            if (members.Length != 4) throw new InvalidOperationException("Expected four installed members.");
            for (int index = 0; index < members.Length; index++)
            {
                var id = members[index].Id;
                if (index != 0) NavigateTray(FocusNavigationDirection.Down);
                await Wait(() => TestMemberBranch(id) is { IsLoaded: true, FocusState: not FocusState.Unfocused }, id);
                var branch = TestMemberBranch(id)!;
                NavigateTray(FocusNavigationDirection.Right);
                await Wait(() => branch.Items[0] is { IsLoaded: true, FocusState: not FocusState.Unfocused }, id + " commands");
                await Press(ControllerButton.B);
                await Wait(() => branch.FocusState != FocusState.Unfocused && !branch.Items[0].IsLoaded, id + " return");
            }
            if (popupTheme.MenuPasses != passes + 1 || activeWidget != "power" || requestedWidget != "power")
                throw new InvalidOperationException("Four-member navigation repeated styling or changed the widget.");
            await Press(ControllerButton.B);
            await Wait(() => trayMenu == null && FocusedTrayWidget() == anchor, "four-member dismissal");
            checks.Add("Four branches share one theme pass and return to the group without switching");
            await ChangeDockAsync(grouped, "power");
            await Wait(GroupFocused, "restore original pair");
            await Press(ControllerButton.Menu);
            await Wait(() => TestMemberBranch("controller-mapper") is { IsLoaded: true, FocusState: not FocusState.Unfocused }, "controller reopen");
            await Press(ControllerButton.A);
            await Wait(() => TestMemberBranch("controller-mapper")?.Items[0].FocusState is FocusState.Keyboard, "controller Open command");
            await Press(ControllerButton.A);
            await Wait(() => trayMenu == null && !switching && interactive && activeWidget == "controller-mapper",
                "controller activation of grouped command");
            checks.Add("A on Open enters the chosen member");
        }
        finally
        {
            CloseTrayMenu(false);
            await ChangeDockAsync(original);
        }
        File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
    }

    // Opt in separately because this probe uses real foreground pointer events.
    private async Task ValidateGroupPointerAsync(string path)
    {
        var original = dock;
        var checks = new List<string>();
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException($"{message} (menu={trayMenu?.Folder}, selected={Tray.SelectedIndex}, active={activeWidget}, guide={trayGuide.HelpText})");
            checks.Add(message);
        }
        async Task Click(string id, Action? whilePressed = null)
        {
            var item = (Control)Tray.ContainerFromItem(RailItems.Single(widget => widget.Id == id));
            await Validation.NativeContextProbeInput.LeftClickAsync(item, new(item.ActualWidth / 2, item.ActualHeight / 2), whilePressed);
        }
        try
        {
            var layout = original.Assign("controller-mapper", "Controls").Assign("power", "Controls")
                .Assign("marketplace", "WidgetRail").Assign("capture-library", "WidgetRail");
            await ChangeDockAsync(layout);
            await Task.Delay(400);
            await Click("controller-mapper");
            Check(trayMenu is { GroupPicker: true, Folder: "Controls" }, "Click opens Controls");
            Check(trayMenu!.Items.All(i => ToolTipService.GetToolTip(i) == null), "Picker has no obsolete secondary tooltip");
            await Click("controller-mapper");
            await Task.Delay(220);
            var anchor = (Control)Tray.ContainerFromItem(RailItems.Single(i => i.Id == "controller-mapper"));
            await Validation.NativeContextProbeInput.HoverAsync(anchor, () => Validation.NativeContextProbeInput.RightClickAsync(anchor));
            await Task.Delay(240);
            var root = trayMenu;
            var power = TestMemberBranch("power") ?? throw new InvalidOperationException("Missing Power branch");
            Check(root is { GroupPicker: false } && TestMemberBranch("controller-mapper") != null &&
                !root.Items.Any(i => i.Text == "Open Controls"), "Right-click exposes both member submenus and no duplicate group action");
            await Validation.NativeContextProbeInput.HoverAsync(power, async () =>
            {
                await Task.Delay(700);
                Check(power.Items[0] is MenuFlyoutItem { IsLoaded: true } action && action.Text == "Open " + power.Text &&
                    activeWidget == "settings" && trayMenu == root && power.IsLoaded, "Hover keeps the group visible and targets Power without selecting it");
                await Validation.NativeContextProbeInput.ClickWindowElementAsync(DesktopDockEdge.GetForegroundWindow(), power.Items[0]);
            });
            for (int n = 0; n < 100 && (activeWidget != "power" || switching || !interactive); n++) await Task.Delay(30);
            Check(trayMenu == null && activeWidget == "power" && interactive, "Click on Open enters the non-leading member");
            await SelectAsync("settings", false);
            await Task.Delay(300);
            await Click("controller-mapper");
            var guide = trayGuide.HelpText;
            await Click("marketplace", () => Check(!trayGuide.ContextualReady && trayGuide.HelpText == guide,
                "Held press retains the last guide without publishing the old group"));
            Check(trayMenu?.Folder == "WidgetRail" && trayGuide.ContextualReady && trayGuide.HelpText == guide,
                "One click replaces Controls with WidgetRail and restores the menu guide");
            await Task.Delay(800);
            Check(trayMenu?.Folder == "WidgetRail" && activeWidget == "settings" && dockMouse &&
                trayMenu.Items.Any(item => item.FocusState != FocusState.Unfocused), "Prior menu cannot reclaim focus or preview a child");
            await Click("controller-mapper");
            Check(trayMenu?.Folder == "Controls", "One click switches back");
            await Click("controller-mapper");
            Check(trayMenu is null && dockMouse && !interactive && trayGuide.HelpText != guide &&
                FocusedTrayWidget()?.Id == "controller-mapper", "Same group dismisses without reopening or forcing keyboard mode");
            await Click("marketplace");
            Check(trayMenu?.Folder == "WidgetRail", "Next independent press can open a group");
            await Click("controller-mapper", () => ((Control)Tray.ContainerFromItem(RailItems.Single(
                widget => widget.Id == "controller-mapper"))).ReleasePointerCaptures());
            Check(trayMenu is null && pressedTile is null && !SwitchingDockGroups && trayGuide.ContextualReady && trayGuide.HelpText != guide,
                "Cancelled group press restores the ordinary guide");
            await Click("marketplace");
            Check(trayMenu?.Folder == "WidgetRail", "A new group press works after capture loss");
            await Click("performance-monitor");
            for (var i = 0; i < 100 && (switching || activeWidget != "performance-monitor" || !MainFocusEnabled); ++i)
                await Task.Delay(40);
            Check(trayMenu is null && interactive && activeWidget == "performance-monitor" && MainFocusEnabled,
                "A direct widget click enters the widget without an extra click");
        }
        finally
        {
            CloseTrayMenu(false);
            await ChangeDockAsync(original);
        }
        File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks }));
    }

    // Same isolated profile, package set, rotation and dwell for all comparisons.
    private async Task ValidateDockAsync(string path)
    {
        var started = Stopwatch.GetTimestamp();
        var switches = new List<double>();
        var frames = new List<double>();
        var checks = new List<string>();
        using var process = Process.GetCurrentProcess();
        var prior = Stopwatch.GetTimestamp();
        void OnRender(object? sender, object e)
        {
            var now = Stopwatch.GetTimestamp();
            frames.Add(Stopwatch.GetElapsedTime(prior, now).TotalMilliseconds);
            prior = now;
        }
        await Task.Delay(650);
        if (Environment.GetCommandLineArgs().Contains("--group-navigation"))
        {
            await ValidateGroupNavigationAsync(path);
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--group-pointer"))
        {
            await ValidateGroupPointerAsync(path);
            return;
        }
        if (Environment.GetCommandLineArgs().Contains("--lens-only"))
        {
            await ValidateLensAsync(path);
            return;
        }
        await CaptureSettingsListAsync(ProductionLayout, path + ".rest.png");
        process.Refresh();
        var memory = process.PrivateMemorySize64;
        var cpu = process.TotalProcessorTime;
        var allocated = GC.GetTotalAllocatedBytes(false);
        prior = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRender;
        try
        {
            for (int i = 0; i < 18; i++)
            {
                var id = i % 2 == 0 ? "controller-mapper" : "settings";
                var before = Stopwatch.GetTimestamp();
                if (!await SelectAsync(id, false) || activeWidget != id)
                    throw new InvalidOperationException($"Could not preview {id}");
                while (FocusedTrayWidget()?.Id != id)
                {
                    if (Stopwatch.GetElapsedTime(before).TotalSeconds > 4) throw new TimeoutException("Tray focus lost on " + id);
                    await Task.Delay(8);
                }
                switches.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
                await Task.Delay(220);
            }
        }
        finally { CompositionTarget.Rendering -= OnRender; }
        process.Refresh();
        var delta = process.PrivateMemorySize64 - memory;
        var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
        var allocatedBytes = GC.GetTotalAllocatedBytes(false) - allocated;
        checks.Add("18 native widget switches with matching tray focus");
        await CaptureSettingsListAsync(ProductionLayout, path + ".focused.png");
        async Task Until(Func<bool> check, string note)
        {
            var t = Stopwatch.StartNew();
            while (!check())
            {
                if (t.Elapsed.TotalSeconds > 5) throw new TimeoutException($"{note} focus={FocusedTrayWidget()?.Id} interactive={interactive} reorder={reordering} selected={Tray.SelectedIndex} order={string.Join(',',RailItems.Select(x => x.Id))}");
                await Task.Delay(20);
            }
        }
        async Task Press(ControllerButton key)
        {
            await RouteButtonAsync(key, ControllerEventPhase.Pressed);
            await RouteButtonAsync(key, ControllerEventPhase.Released);
        }
        if (Environment.GetCommandLineArgs().Contains("--dock-options"))
        {
            var original = dock;
            var appearance = Appearance;
            try
            {
                Appearance = appearance with { AcrylicEffects = false };
                PaintDock();
                if (DockSurface.HasDesktopAcrylic || DockSurface.Paint.Background is not SolidColorBrush { Color.A: 255 })
                    throw new InvalidOperationException("Disabled acrylic lost the opaque dock fallback");
            }
            finally { Appearance = appearance; PaintDock(); }
            var fullCount = catalogItems.Count;
            var railCount = RailItems.Count;
            // Exercise the real preview and focus round trip. Invoking the
            // activation callback directly skips the grouped selection bug.
            var pair = original.Folders.FirstOrDefault(f => f.Members.Length >= 2)?.Members
                ?? ["settings", "controller-mapper"];
            await Until(() => pair.All(id => catalogItems.Any(item => item.Id == id)), "group members installed");
            var members = catalogItems.Where(item => pair.Contains(item.Id)).Take(2).ToArray();
            var firstMember = members[0];
            var secondMember = members[1];
            if (original.FolderFor(firstMember.Id) == null)
                await ChangeDockAsync(original.Assign(firstMember.Id, "Tools").Assign(secondMember.Id, "Tools"), firstMember.Id);
            if (activeWidget != firstMember.Id) await SelectAsync(firstMember.Id, false);
            await Until(() => !switching && activeWidget == firstMember.Id && FocusedTrayWidget() == firstMember, "first member");
            await BackFromTrayAsync();
            await Until(() => RadialOpen && radialView!.ButtonFor(firstMember.Id) is { } button &&
                ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), button), "group radial opening");
            async Task FocusRadialMember(BridgeWidgetDescriptor member, int delta)
            {
                // The built-in catalogue spans multiple pages. A group never
                // puts its members together on the wheel.
                var pageIndex = catalogItems.IndexOf(member) / RadialChooserPolicy.PageSize;
                if (radialPage == pageIndex && catalogItems.ToList().FindIndex(i => i.Id == radialSelection) + delta == catalogItems.IndexOf(member))
                    StepRadialSelection(delta > 0 ? FocusNavigationDirection.Right : FocusNavigationDirection.Left);
                else
                {
                    while (radialPage != pageIndex)
                    {
                        var previous = radialPage;
                        BrowseRadialPage(delta);
                        await Until(() => radialPage != previous, "browse wheel");
                    }
                    await Until(() => radialView!.ButtonFor(member.Id) is { IsLoaded: true }, "member on wheel");
                    radialView!.ButtonFor(member.Id)!.Focus(FocusState.Keyboard);
                }
            }
            await FocusRadialMember(secondMember, 1);
            await Until(() => !switching && activeWidget == secondMember.Id, "second member preview");
            void CheckSecond(string step)
            {
                if (!RadialOpen || radialSelection != secondMember.Id || FocusedTrayWidget()?.Id != secondMember.Id ||
                    !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), radialView!.ButtonFor(secondMember.Id)) ||
                    !Equals(Tray.SelectedItem, firstMember))
                    throw new InvalidOperationException($"{step} expected radial={secondMember.Id}, actual={radialSelection}, rail={Tray.SelectedIndex}, active={activeWidget}");
            }
            CheckSecond("Preview");
            await Press(ControllerButton.Menu);
            await Until(() => trayMenu is { Folder: null } m && m.Owner.Id == secondMember.Id &&
                m.Flyout.Items.Any(i => i.IsLoaded), "individual radial commands");
            if (TestMemberBranch(firstMember.Id) != null || TestMemberBranch(secondMember.Id) != null)
                throw new InvalidOperationException("Group submenu leaked into radial commands");
            await Press(ControllerButton.B);
            await Until(() => trayMenu == null && RadialOpen &&
                ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), radialView!.ButtonFor(secondMember.Id)), "wheel focus after menu");
            checks.Add("Radial Menu stays on the individual widget, Back restores that wheel item");
            await Press(ControllerButton.A);
            await Until(() => interactive && !RadialOpen && !switching && MainFocusEnabled && activeWidget == secondMember.Id, "open second member");
            await Task.Delay(350);
            // A fresh widget may own Back for an initial setup page. Respect
            // that action, then exercise the host's unhandled Back at its root.
            var beforeBack = surface?.CurrentBinding?.Frame.Authority.SnapshotSequence;
            await Press(ControllerButton.B);
            if (interactive)
            {
                await Until(() => !interactive || (MainFocusEnabled && !switching && activeWidget == secondMember.Id &&
                    surface?.CurrentBinding?.Frame.Authority.SnapshotSequence > beforeBack), "initial widget page Back");
                if (interactive) await Press(ControllerButton.B);
            }
            await Until(() => RadialOpen && radialView!.ButtonFor(secondMember.Id) is { } button &&
                ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), button), "second member Back");
            CheckSecond("Back");
            await FocusRadialMember(firstMember, -1);
            await Until(() => !switching && activeWidget == firstMember.Id && radialSelection == firstMember.Id, "return to first member");
            await Press(ControllerButton.A);
            await Until(() => interactive && !switching && activeWidget == firstMember.Id, "open first member");
            checks.Add($"Radial preview, A, Back and reverse switch preserve individual identity in a group ({firstMember.Id}, {secondMember.Id})");
            await SelectAsync("settings", false);
            await ChangeDockAsync(original, "settings");
            var group = original.Assign("controller-mapper", "Tools").Assign("power", "Tools");
            await ChangeDockAsync(group with { Dividers = ["controller-mapper"] }, "controller-mapper");
            await Until(() => RailItems.Count == railCount - 1 && FocusedTrayWidget()?.Id == "controller-mapper", "group projection");
            await Task.Delay(300);
            await CaptureSettingsListAsync(ProductionLayout, path + ".folder.png");
            await Press(ControllerButton.A);
            await Until(() => trayMenu?.Folder == "Tools" && trayMenu.Items.Count == 2 && trayMenu.Items[0].IsLoaded, "group opening");
            await Task.Delay(180);
            await Press(ControllerButton.B);
            await Until(() => trayMenu is null && FocusedTrayWidget()?.Id == "controller-mapper", "folder focus after B");
            checks.Add("Group projects once, opens on A and restores its native focus on Back");
            await Press(ControllerButton.A);
            await Until(() => trayMenu?.Items[0].IsLoaded == true, "reopen folder");
            await Task.Delay(180);
            await Press(ControllerButton.A);
            await Until(() => activeWidget == "controller-mapper" && interactive && !switching, "activate member");
            await SelectAsync("settings", false);
            await Until(() => FocusedTrayWidget()?.Id == "settings", "return from group");
            await ChangeDockAsync(original with { Style = "Solid", Magnification = 0, Gap = 18 }, "settings");
            await Until(() => RailItems.Count == railCount && FocusedTrayWidget()?.Id == "settings", "ungroup");
            if (DockSurface.HasDesktopAcrylic || DockSurface.Paint.Background is not SolidColorBrush { Color.A: 255 })
                throw new InvalidOperationException("Solid dock lost its opaque surface");
            checks.Add("Selecting the first group member enters its widget. Ungroup restores full catalogue.");
            await ChangeDockAsync(original);
            await Until(() => FocusedTrayWidget()?.Id == "settings" && !interactive && !switching, "focus after resize");
            if (catalogItems.Count != fullCount) throw new InvalidOperationException("Changed source catalogue");
            ToggleTrayReorder();
            MoveTrayWidget(1);
            await Until(() => RailItems[1].Id == "settings" && FocusedTrayWidget()?.Id == "settings", "move right");
            MoveTrayWidget(-1);
            FinishTrayReorder();
            await Until(() => RailItems[0].Id == "settings" && FocusedTrayWidget()?.Id == "settings", "move left");
            checks.Add("Controller reorder retains focus, guide and item identity");
            var beforeDrag = RailItems.ToArray();
            dragOrder = beforeDrag;
            RailItems.Move(1, 3);
            FinishDockDrag(false);
            if (!RailItems.SequenceEqual(beforeDrag)) throw new InvalidOperationException("Cancelled move persisted");
            checks.Add("Interrupted native reorder rolls back");
            var settings = RailItems[0];
            var frame = owner!.Session.GetState(settings.Id)!.LastGood!;
            var effect = new WidgetHostEffectAuthority(settings.Id, settings.InstanceId,
                settings.RuntimeGeneration, frame.Authority.SessionGeneration);
            var content = new RailIcon(new ViewNode { Id = "progress", Kind = ViewNodeKind.Progress,
                Value = 3, Maximum = 60, AccessibilityLabel = "Time" }, "Playback") { ProgressTimestamp = Environment.TickCount64 };
            var empty = new Dictionary<string, BridgeComputedStyleValue>();
            var report = new WidgetPresentationActivity(effect, new WidgetActivity(LocalAudio: true) { Icon = content })
            {
                WorkerRun = frame.Authority.WorkerRun ?? new BridgeWorkerRun(1, 1), Sequence = 1,
                IconStyles = new Dictionary<string, BridgeNodeRenderStyles> { ["progress"] = new() { Base = empty, Focused = empty, Pressed = empty } }
            };
            WidgetCatalogItemContent? CurrentTile() => statusTiles.FirstOrDefault(t => t.IsLoaded && t.Descriptor == settings);
            IEnumerable<DependencyObject> Walk(DependencyObject node)
            {
                yield return node;
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    foreach (var child in Walk(VisualTreeHelper.GetChild(node, i))) yield return child;
            }
            ReceiveWidgetActivity(this, new(report));
            ProgressBar? CurrentProgress() => CurrentTile() is { } target ?
                Walk(target).OfType<ProgressBar>().FirstOrDefault(p => p.Maximum == 60 && p.IsLoaded) : null;
            // A reorder can retire a container after the collection has settled.
            // Follow the current visual by widget identity, including through recycle.
            await Until(() => CurrentProgress() != null, "icon mount");
            var initial = CurrentProgress()!;
            var first = initial.Value;
            await Until(() => CurrentProgress()?.Value > first + .5, "local progress on current tile");
            if (!initial.IsLoaded && initial.Value != first)
                throw new InvalidOperationException("Retired progress still advancing");
            var progress = CurrentProgress()!;
            var tile = CurrentTile()!;
            if (FocusedTrayWidget() != settings) throw new InvalidOperationException("Icon stole focus");
            var paused = report with { Sequence = 2, Activity = new() { Icon = content with { ProgressTimestamp = null } } };
            ReceiveWidgetActivity(this, new(paused));
            await Until(() => progress.Value == 3, "paused progress");
            var railPaint = tile.CatalogIcon?.Content;
            var dockWidth = DockSurface.ActualWidth;
            var railLeft = RailControls.TransformToVisual(ProductionLayout).TransformPoint(default).X;
            var acrylic = DockSurface.HasDesktopAcrylic;
            if (Appearance.AcrylicEffects && Appearance.Transparency == WidgetRail.PlatformSettings.TransparencyPreference.Full &&
                !ShellChromePalette.Resolve(ShellPalette, Appearance).HighContrast &&
                Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported() && !acrylic)
                throw new InvalidOperationException("Floating dock did not connect desktop acrylic");
            if (acrylic && DockSurface.Paint.Background is not SolidColorBrush { Color.A: 0 })
                throw new InvalidOperationException("Dock acrylic covered by a second surface fill");
            await BackFromTrayAsync();
            await Until(() => RadialOpen && radialView!.IsLoaded, "live radial open");
            await Task.Delay(450);
            if (Math.Abs(DockSurface.ActualWidth - dockWidth) > .5 || DockSurface.HasDesktopAcrylic != acrylic ||
                Math.Abs(RailControls.TransformToVisual(ProductionLayout).TransformPoint(default).X - railLeft) > .5 ||
                FavoriteMenuButton.IsEnabled || Tray.IsEnabled || DockSurface.Opacity != 1 || RailControls.Opacity != 1 || RailControls.IsHitTestVisible ||
                !ReferenceEquals(progress, CurrentProgress()) || railPaint is null || !ReferenceEquals(railPaint, tile.CatalogIcon?.Content))
                throw new InvalidOperationException("Radial obscured the dock or replaced live or package artwork");
            checks.Add($"Rail width and position retained during radial. Desktop acrylic connected: {acrylic}");
            await CaptureSettingsListAsync(ProductionRoot, path + ".radial.png");
            await Press(ControllerButton.A);
            await Until(() => !RadialOpen && interactive && !switching, "live radial entry");
            await SelectAsync(settings.Id, false);
            await Until(() => FocusedTrayWidget() == settings && !switching, "live rail return");
            await Task.Delay(650);
            if (!Tray.IsEnabled || !RailControls.IsHitTestVisible || !ReferenceEquals(progress, CurrentProgress()) ||
                !ReferenceEquals(railPaint, tile.CatalogIcon?.Content))
                throw new InvalidOperationException("Returning from radial rebuilt the dock");
            checks.Add("Radial retains visible package and live icon instances, blocks rail hits and restores interaction on return");
            if (progress.Value != 3) throw new InvalidOperationException("Paused progress changed");
            async Task<MenuFlyoutItem> LiveIconCommand()
            {
                await ShowTrayMenuAsync(settings);
                return trayMenu!.Items.Single(item => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(item)
                    == "Overlay.TrayCommand.Dock.Live");
            }
            await ShowTrayMenuAsync(settings);
            var widthCommand = trayMenu!.Items.Single(i => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(i)
                == "Overlay.TrayCommand.Dock.Width");
            widthCommand.Command.Execute(null);
            await Until(() => hostChoiceDialog is { IsOpenForValidation: true, FocusedChoiceId: "Automatic" }, "width picker");
            hostChoiceDialog!.CompleteChoice("Wide");
            await Until(() => dock.IconWidth(settings.Id) == "Wide" && !HostChoiceActive && CurrentTile()?.ActualWidth > 64 &&
                FocusedTrayWidget() == settings, "width selection and focus");
            await ChangeDockAsync(original, settings.Id);
            await Until(() => CurrentProgress() != null && CurrentTile()?.ActualWidth <= 64, "reset width");
            checks.Add("Per-widget width picker preserves focus and live playback");
            var disable = await LiveIconCommand();
            if (!disable.IsEnabled || disable.Text != "Turn off live icon on the rail")
                throw new InvalidOperationException("Wrong live icon opt-out command");
            disable.Command.Execute(null);
            await Until(() => !progress.IsLoaded && dock.StaticIcons.Contains(settings.Id) && FocusedTrayWidget() == settings, "icon opt out");
            var enable = await LiveIconCommand();
            if (!enable.IsEnabled || enable.Text != "Turn on live icon on the rail")
                throw new InvalidOperationException("Wrong live icon opt-in command");
            enable.Command.Execute(null);
            await Until(() => CurrentProgress() != null && !dock.StaticIcons.Contains(settings.Id), "icon opt in");
            await ChangeDockAsync(original with { LiveIcons = false }, settings.Id);
            var globalOff = await LiveIconCommand();
            if (globalOff.IsEnabled || globalOff.Command.CanExecute(null))
                throw new InvalidOperationException("Widget command ignores global live icon preference");
            CloseTrayMenu(true);
            await ChangeDockAsync(original, settings.Id);
            await Until(() => CurrentProgress() != null && FocusedTrayWidget() == settings, "global live icon restore");
            checks.Add("Live icon menu turns the current widget off and on, and respects the global switch");
            ReceiveWidgetActivity(this, new(report with { Sequence = 3, Activity = new() }));
            await Until(() => !reportedActivities.ContainsKey(settings.Id), "retired activity");
            tile.SetReplayRing(.55);
            var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
            tile.SetStatus(new(Pending: 1, Recording: true), palette);
            await Task.Delay(250);
            if (!tile.ReplayReady(.55)) throw new InvalidOperationException("Missing replay readiness");
            tile.CheckBounds(true);
            await CaptureSettingsListAsync(ProductionLayout, path + ".recording.png");
            lensPointer = (railGeometry.TileSize + dock.Gap) * .5;
            UpdateDockLens();
            tile.SetStatus(new(Pending: 112, Recording: true), palette);
            await Task.Delay(200);
            tile.CheckBounds(false);
            await CaptureSettingsListAsync(ProductionLayout, path + ".recording-hover.png");
            tile.SetReplayRing(null);
            var album = new ViewNode { Kind = ViewNodeKind.Grid, Id = "playing",
                GridLayout = new() { Rows = (GridTrackDefinition[])[new(), new(GridTrackSizing.Pixel, 6)], Columns = (GridTrackDefinition[])[new(GridTrackSizing.Pixel, 5), new(), new(GridTrackSizing.Pixel, 5)] },
                Children = (ViewNode[])[
                    new() { Id = "cover", Kind = ViewNodeKind.Image, ImageSource = "https://example.org/album",
                        AccessibilityLabel = "Cover", GridCell = new(rowSpan: 2, columnSpan: 3) },
                    content.Root with { GridCell = new(row: 1, column: 1), Value = 36 }
                ] };
            var playback = report with { Sequence = 4, Activity = new(LocalAudio: true)
                { Icon = new RailIcon(album, "Now playing") },
                IconStyles = new[] { "playing", "cover", "progress" }.ToDictionary(id => id,
                    _ => new BridgeNodeRenderStyles { Base = empty, Focused = empty, Pressed = empty }) };
            var cover = new Microsoft.UI.Xaml.Media.Imaging.WriteableBitmap(64, 64);
            using (var stream = cover.PixelBuffer.AsStream())
                for (var y = 0; y < 64; ++y)
                    for (var x = 0; x < 64; ++x)
                        stream.Write([(byte)(240 - y * 3), (byte)(35 + x), (byte)(40 + y * 3), 255]);
            cover.Invalidate();
            if (!tile.SetLiveIcon(playback, cover, Appearance, true)) throw new InvalidOperationException("No album art");
            tile.SetStatus(new(Audio: true), palette);
            await Task.Delay(180);
            tile.CheckBounds(false);
            var line = CurrentProgress() ?? throw new InvalidOperationException("No playback indicator");
            checks.Add($"Native music progress {line.ActualWidth} × {line.ActualHeight}, value {line.Value}, {Appearance.ThemeId}.");
            if (line.MinHeight <= 0 || line.ActualWidth >= tile.IconSize || line.Value != 36)
                throw new InvalidOperationException("Music track has no height or overlaps the artwork corners");
            await CaptureSettingsListAsync(ProductionLayout, path + ".music-hover.png");
            lensPointer = null;
            UpdateDockLens();
            tile.SetStatus(new(Pending: 3, Audio: true), palette);
            await Task.Delay(250);
            tile.CheckBounds(true);
            await CaptureSettingsListAsync(ProductionLayout, path + ".music-focused.png");
            tile.SetLiveIcon(null, null, Appearance, false);
            tile.SetStatus(new(Audio: true), palette);
            await Task.Delay(170);
            tile.CheckBounds(true);
            checks.Add("Focus follows artwork. Replay and music badges remain fixed and inside their slots through mouse handoff and fallback.");
            var chart = album with
            {
                GridLayout = new() { Rows = (GridTrackDefinition[])[new(), new()], Columns = (GridTrackDefinition[])[new()] },
                Children = (ViewNode[])[
                    new() { Id = "reading", Kind = ViewNodeKind.Text, Text = "63%" },
                    new() { Id = "plot", Kind = ViewNodeKind.LineGraph, AccessibilityLabel = "GPU", GridCell = new(1),
                        Graph = new((GraphPoint[])[new(-2, 15), new(-1, 86), new(0, 63)], -2, 0, 0, 100) }
                ]
            };
            var graph = report with { Sequence = 5, Activity = new() { Icon = new RailIcon(chart, "GPU") },
                IconStyles = new[] { "playing", "reading", "plot" }.ToDictionary(id => id,
                    _ => new BridgeNodeRenderStyles { Base = empty, Focused = empty, Pressed = empty }) };
            if (!tile.SetLiveIcon(graph, null, Appearance, false)) throw new InvalidOperationException("Missing graph");
            tile.SetStatus(new(), palette);
            await Task.Delay(140);
            var plot = Walk(tile).OfType<Presentation.WidgetLineGraph>().Single();
            if (plot.ActualHeight < 5 || plot.ActualHeight > tile.IconSize * .6)
                throw new InvalidOperationException($"Compact graph overflowed its grid {plot.ActualHeight}");
            await CaptureSettingsListAsync(ProductionLayout, path + ".graph.png");
            tile.SetLiveIcon(null, null, Appearance, false);
            checks.Add("GPU graph stays within the compact live icon, with no full-page minimum height");
            checks.Add("Simulated activity advanced locally, paused, opted out and retired. Replay ring mounted and cleared.");
            var real = Tray.ItemsSource;
            try
            {
                foreach (var count in new[] { 20, 40 })
                {
                    var populated = new System.Collections.ObjectModel.ObservableCollection<BridgeWidgetDescriptor>(catalogItems);
                    while (populated.Count < count)
                        populated.Add(settings with { Id = "demo" + populated.Count, PackageIcon = null, IconAssets = [] });
                    Tray.ItemsSource = populated;
                    ConfigureRail(950);
                    await Until(() => trayScroll is { ScrollableWidth: > 100 } && Tray.Items.Count == count, "long rail");
                    var scroll = trayScroll!;
                    scroll.ChangeView(0, null, null, true);
                    await Until(() => scroll.HorizontalOffset < .1, "start");
                    wheelDestination = null;
                    var before = activeWidget;
                    var cpuBefore = process.TotalProcessorTime;
                    var bytesBefore = GC.GetTotalAllocatedBytes(false);
                    lensPointer = (railGeometry.TileSize + dock.Gap) * .5;
                    UpdateDockLens();
                    await Task.Delay(260);
                    await CaptureSettingsListAsync(ProductionLayout, path + ".hover" + count + ".png");
                    for (var i = 0; i < 12; ++i) { ScrollDock(-60, false); await Task.Delay(18); }
                    await Until(() => scroll.HorizontalOffset > 120, "free scroll");
                    var max = scroll.HorizontalOffset;
                    ScrollDock(60, false);
                    await Until(() => scroll.HorizontalOffset < max - 5, "wheel reversal");
                    ScrollDock(-60, true);
                    await Until(() => scroll.HorizontalOffset < max - 40, "horizontal wheel");
                    if (activeWidget != before) throw new InvalidOperationException("Wheel switched widget");
                    scroll.ChangeView(scroll.ScrollableWidth, null, null, true);
                    await Until(() => !TrayNext.IsEnabled && TrayPrevious.IsEnabled, "end");
                    await Task.Delay(160);
                    scroll.ChangeView(0, null, null, true);
                    await Until(() => !TrayPrevious.IsEnabled && TrayNext.IsEnabled, "start again");
                    checks.Add($"{count} items, simulated resting pointer and wheel reversal, both edges. CPU {(process.TotalProcessorTime - cpuBefore).TotalMilliseconds:0} ms, allocated {GC.GetTotalAllocatedBytes(false) - bytesBefore} bytes including screenshot");
                }
            }
            finally
            {
                lensPointer = null;
                Tray.ItemsSource = real;
                ConfigureRail(shellViewport.Width - 48 / Appearance.InterfaceScale);
                RequestTrayFocus(settings);
            }
            await Until(() => FocusedTrayWidget() == settings, "long rail return");
            await Until(() => Tray.ContainerFromItem(RailItems[1]) is Control { IsLoaded: true }, "restore second item");
            lensPointer = (railGeometry.TileSize + dock.Gap) * .5;
            UpdateDockLens();
            if (!((Control)Tray.ContainerFromItem(RailItems[1])).Focus(FocusState.Keyboard))
                throw new InvalidOperationException("Keyboard focus rejected");
            await Until(() => lensPointer == null && FocusedTrayWidget() == RailItems[1] && activeWidget == RailItems[1].Id && !switching,
                "keyboard ownership after pointer");
            var sample = ControllerFrame.Create();
            sample.Connected = 1;
            Receive(sample);
            sample.DpadNavigation = new() { Direction = NavigationDirection.Left, Phase = NavigationPhase.Pressed };
            Receive(sample);
            sample.DpadNavigation = default;
            Receive(sample);
            await Until(() => FocusedTrayWidget() == settings && activeWidget == settings.Id && !switching, "controller handoff");
            await Task.Delay(340);
            if (FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem target || FocusedTrayWidget() != settings)
                throw new InvalidOperationException("Controller lost focus after selection settled");
            // RenderTargetBitmap omits child composition visuals. Read the
            // existing style adapter for the ring drawn by the compositor.
            var painted = CurrentTile()?.DockFocusPaint;
            checks.Add($"Tray focus state {target.FocusState}, custom outline {painted}, system focus {target.UseSystemFocusVisuals}");
            if (painted != true && (!target.UseSystemFocusVisuals || target.FocusState != FocusState.Keyboard))
                throw new InvalidOperationException("Controller focus has no visible presentation");
            checks.Add("Keyboard focus took over pointer magnification and controller returned to the first widget");
            await CaptureSettingsListAsync(ProductionLayout, path + ".returned.png");
            var originalSource = Tray.ItemsSource;
            try
            {
                // Keep the real worker and its focus destination, with a
                // synthetic overflow list positioned far away from the target.
                var longRail = new System.Collections.ObjectModel.ObservableCollection<BridgeWidgetDescriptor>(catalogItems);
                while (longRail.Count < 40)
                    longRail.Add(settings with { Id = "filler" + longRail.Count, PackageIcon = null, IconAssets = [] });
                dock = original with { CenterSelection = false };
                Tray.ItemsSource = longRail;
                ConfigureRail(950);
                await Until(() => trayScroll is { ScrollableWidth: > 100 }, "radial overflow");
                await BackFromTrayAsync();
                await Until(() => RadialOpen && radialView!.IsLoaded, "open radial");
                var scroll = trayScroll!;
                scroll.ChangeView(scroll.ScrollableWidth, null, null, true);
                await Until(() => scroll.HorizontalOffset > 100, "offscreen before radial activation");
                var offsets = new List<double> { scroll.HorizontalOffset };
                var scrolling = false;
                void TrackScroll(object? sender, ScrollViewerViewChangedEventArgs e)
                {
                    scrolling = e.IsIntermediate;
                    offsets.Add(scroll.HorizontalOffset);
                }
                void CheckReveal(string mode)
                {
                    var lo = Math.Min(offsets[0], scroll.HorizontalOffset);
                    var hi = Math.Max(offsets[0], scroll.HorizontalOffset);
                    var intermediate = offsets.Count(offset => offset > lo + 1 && offset < hi - 1);
                    if (!DockMotion.Reduced && intermediate == 0)
                        throw new InvalidOperationException($"{mode} radial reveal skipped all intermediate offsets");
                    checks.Add($"{mode} radial reveal observed {intermediate} intermediate offsets, reduced motion {DockMotion.Reduced}");
                }
                scroll.ViewChanged += TrackScroll;
                try
                {
                    await Press(ControllerButton.A);
                    await Until(() => !RadialOpen && interactive && activeWidget == settings.Id && !switching &&
                        scroll.HorizontalOffset < 1 && MainFocusEnabled, "radial reveal");
                }
                finally { scroll.ViewChanged -= TrackScroll; }
                CheckReveal("Uncentered");
                if (FocusedTrayWidget() != null || !Equals(Tray.SelectedItem, settings))
                    throw new InvalidOperationException("Radial reveal changed input ownership");
                checks.Add("Entering Settings from radial reveals the offscreen slot and leaves focus inside Settings");

                // Use the original, ungrouped radial entries. Their rail
                // representative is deliberately in the middle of a long list.
                var mapper = catalogItems.Single(i => i.Id == "controller-mapper");
                dock = original.Assign(settings.Id, "Tools").Assign(mapper.Id, "Tools") with { CenterSelection = true };
                SetInteractive(false);
                await BackFromTrayAsync();
                await Until(() => RadialOpen && radialView!.IsLoaded, "second wheel");
                longRail.Remove(mapper);
                longRail.Move(0, 19);
                ConfigureRail(950);
                // Finish the fixture's resize and collection anchor adjustment
                // before positioning the group outside the viewport.
                var slotWidth = railGeometry.TileSize + dockLayout!.Gap;
                await Until(() => Math.Abs(scroll.ViewportWidth - railGeometry.ViewportWidth) < 1 &&
                    Math.Abs(scroll.ExtentWidth / slotWidth - longRail.Count) < .5,
                    "group layout after resize");
                scroll.ChangeView(0, null, null, true);
                await Until(() => scroll.HorizontalOffset < 1, "group offscreen");
                offsets.Clear();
                offsets.Add(scroll.HorizontalOffset);
                scroll.ViewChanged += TrackScroll;
                try
                {
                    radialView!.Activated!(mapper);
                    await Until(() => interactive && !RadialOpen && activeWidget == mapper.Id && !switching &&
                        scroll.HorizontalOffset > 100 && MainFocusEnabled, "grouped wheel navigation");
                    // The compositor can already show the centered tile while
                    // HorizontalOffset still holds an intermediate event.
                    await Until(() => !scrolling && dockReveal == null && offsets.Count > 1, "grouped reveal settled");
                }
                finally { scroll.ViewChanged -= TrackScroll; }
                CheckReveal("Centered");
                var center = dockLayout!.Mid(longRail.IndexOf(settings));
                var actual = (ListViewItem)Tray.ContainerFromItem(settings);
                if (Math.Abs(actual.TransformToVisual(Tray).TransformPoint(default).X + actual.ActualWidth / 2 - scroll.ViewportWidth / 2) > 3)
                    throw new InvalidOperationException("Centered selection is not visually centered");
                if (Math.Abs(scroll.HorizontalOffset + scroll.ViewportWidth / 2 - center) > 3 ||
                    !Equals(Tray.SelectedItem, settings) || FocusedTrayWidget() != null)
                    throw new InvalidOperationException($"Wrong grouped reveal. Expected {center}, got {scroll.HorizontalOffset + scroll.ViewportWidth / 2}");
                checks.Add("Radial activation centers the group slot and enters its selected child");
                foreach (var key in new[] { "filler8", "filler12", settings.Id, "filler31" })
                    hostDockDetails[key] = new("Live detail", "Running");
                dock = original.WithIconWidth("filler8", "Wide").WithIconWidth("filler12", "Wide")
                    .WithIconWidth(settings.Id, "Wide").WithIconWidth("filler31", "Wide") with { CenterSelection = true };
                ConfigureRail(950);
                await Task.Delay(400);
                foreach (var idx in new[] { 0, 31, 12, 38, 8, 19 })
                {
                    var entry = longRail[idx];
                    offsets.Clear();
                    scroll.ViewChanged += TrackScroll;
                    try
                    {
                        RevealDockSlot(entry);
                        // Realizing variable-width items can emit an additional
                        // non-intermediate event for an extent adjustment.
                        await Until(() => offsets.Count > 0 && !scrolling && dockReveal == null, $"mixed reveal settled {idx}");
                        await Task.Delay(100);
                    }
                    finally { scroll.ViewChanged -= TrackScroll; }
                    var element = Tray.ContainerFromItem(entry) as ListViewItem ?? throw new InvalidOperationException($"Missing slot {idx}");
                    var x = element.TransformToVisual(Tray).TransformPoint(default).X;
                    if (x < -1 || x + element.ActualWidth > scroll.ViewportWidth + 1 ||
                        Math.Abs(element.ActualWidth - dockLayout!.Width(idx)) > 1 ||
                        (idx is > 4 and < 35 && Math.Abs(x + element.ActualWidth / 2 - scroll.ViewportWidth / 2) > 3))
                        throw new InvalidOperationException($"Mixed reveal {idx}: x {x}, width {element.ActualWidth}, viewport {scroll.ViewportWidth}, offset {scroll.HorizontalOffset}, extent {scroll.ExtentWidth}");
                }
                checks.Add("Realized mixed widths center after repeated long, reversing scrolls");
            }
            finally
            {
                foreach (var key in new[] { "filler8", "filler12", settings.Id, "filler31" }) hostDockDetails.Remove(key);
                dock = original; Tray.ItemsSource = originalSource; ConfigureRail(shellViewport.Width - 48 / Appearance.InterfaceScale); }
        }
        File.WriteAllText(path, JsonSerializer.Serialize(new { passed = true, checks, switches, frames, memory, delta,
            cpuMs, allocatedBytes, elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds }));
    }
}
