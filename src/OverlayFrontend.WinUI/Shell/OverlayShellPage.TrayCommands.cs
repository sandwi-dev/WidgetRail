using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WidgetRail.WidgetBridge;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private readonly TrayHoldGesture trayHold = new();
    private readonly Input.ControllerGestureOwnership shellGestures = new();
    private bool reordering;
    private long quickActionSequence;
    private TrayMenu? trayMenu;
    private object? trayMenuRequest;
    private sealed record TrayMenu(BridgeWidgetDescriptor Owner, long Selection, MenuFlyout Flyout,
        Control Anchor, List<MenuFlyoutItem> Items, string? Folder, bool GroupPicker, Func<bool>? ContextCurrent = null)
    {
        internal NativeMenuNavigator? Navigation;
        internal IDisposable? Theme;
    }

    private void InitializeTrayCommands()
    {
        InitializeTrayGuide();
        InitializeSemanticGuide();
        Tray.ContextRequested += (sender, args) =>
        {
            var target = FindTrayWidget(args.OriginalSource as DependencyObject) ?? FocusedTrayWidget();
            if (target is null) return;
            args.Handled = true;
            _ = ShowTrayMenuAsync(target, railContext: true);
        };
        Tray.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.F2)
            { ToggleTrayReorder(); args.Handled = true; }
            else if (reordering && args.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)
            { MoveTrayWidget(args.Key == Windows.System.VirtualKey.Left ? -1 : 1); args.Handled = true; }
            else if (reordering && args.Key is Windows.System.VirtualKey.Escape or Windows.System.VirtualKey.Enter)
            { FinishTrayReorder(); args.Handled = true; }
            else if (!reordering && trayMenu is null && args.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right &&
                NavigateNotificationBell(args.Key == Windows.System.VirtualKey.Left ? FocusNavigationDirection.Left : FocusNavigationDirection.Right))
            { args.Handled = true; }
            else if (!reordering && trayMenu is null && args.Key == IntoContentKey && FocusedTrayWidget() is { } widget)
            { args.Handled = true; EnterTrayPreview(widget); }
            else if (args.Key == Windows.System.VirtualKey.Escape && trayMenu is null)
            { _ = BackFromTrayAsync(); args.Handled = true; }
        };
    }

    private BridgeWidgetDescriptor? FindTrayWidget(DependencyObject? element)
    {
        for (; element is not null && !ReferenceEquals(element, Tray); element = VisualTreeHelper.GetParent(element))
            if (element is ListViewItem item && Tray.ItemFromContainer(item) is BridgeWidgetDescriptor descriptor) return descriptor;
        return null;
    }

    private object? TrayGestureIdentity => UtilityIconFocused && visible && foreground ? ("utility", shownUtility) : !retired && visible && foreground && !interactive && trayMenu is null &&
        FocusedTrayWidget() is { } widget ? (widget.Id, widget.InstanceId, widget.RuntimeGeneration,
            widget.PresentationGeneration, selectionVersion) : null;

    private void ResetTrayInteraction()
    {
        secondaryTrayPress = null;
        trayHold.Cancel();
        CloseTrayMenu(restoreFocus: false);
        FinishTrayReorder();
    }

    private void ToggleTrayReorder()
    {
        if (retired || !visible || interactive || FocusedTrayWidget() is null) return;
        reordering = !reordering;
        UpdateTrayHelp();
        if (!reordering) _ = SavePreferencesAsync();
    }
    private void FinishTrayReorder()
    {
        if (!reordering) return;
        reordering = false;
        UpdateTrayHelp();
        _ = SavePreferencesAsync();
    }
    private void UpdateTrayHelp()
    {
        RefreshRadialChooser();
        PublishControllerGuide();
        AutomationProperties.SetHelpText(Tray, trayGuide.HelpText);
        // Keep the native layout slot stable when focus enters/leaves the tray.
        TrayHelp.Visibility = DesktopPinHelpVisible ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetAccessibilityView(TrayHelp, AccessibilityView.Content);
    }

    private void MoveTrayWidget(int delta)
    {
        if (!reordering || FocusedTrayWidget() is not { } widget) return;
        var items = RadialOpen ? catalogItems : RailItems;
        var index = items.IndexOf(widget);
        var destination = index + delta;
        if (index < 0 || destination < 0 || destination >= items.Count) return;
        items.Move(index, destination);
        if (RadialOpen) { RememberRailOrder(); ProjectDock(); }
        else
        {
            CommitRailOrder();
            if (railAvailable > 0) ConfigureRail(railAvailable);
        }
        Tray.SelectedItem = RailRepresentative(widget.Id);
        RequestTrayFocus(widget);
    }

    private Task RunTrayHoldAsync(TrayHoldAction action)
    {
        if (action == TrayHoldAction.ToggleReorder) ToggleTrayReorder();
        else if (action == TrayHoldAction.OpenUtility)
        {
            FocusUtility(HasPendingNotifications ? ShellUtility.Notifications : ShellUtility.Tasks);
            EnterUtility();
        }
        return Task.CompletedTask;
    }

    private bool TrayOwnerCurrent(BridgeWidgetDescriptor captured, long selection) =>
        !retired && visible && foreground && !interactive && selectionVersion == selection &&
        requestedWidget == captured.Id && catalogItems.FirstOrDefault(item => item.Id == captured.Id) is { } current &&
        SameSurfaceOwner(captured, current) && captured.QuickActions.SequenceEqual(current.QuickActions);

    private async Task RestartWidgetAsync(BridgeWidgetDescriptor widget, long selection, Func<bool>? railContext = null,
        Func<bool>? sameRun = null)
    {
        if (widget.IsStopped) { await ChangeWidgetStoppedAsync(widget.Id, stopped: false, admission: railContext); return; }
        if (owner is null) return;
        var requestOwner = owner;
        var failureCurrent = railContext ?? CaptureTrayOperationGuard(widget, selection);
        try
        {
            await transitions.WaitAsync(lifetime.Token);
            try
            {
                if (!failureCurrent() || sameRun?.Invoke() == false) return;
                if (activeWidget == widget.Id) interactionAdmission.Invalidate();
                await requestOwner.Session.RestartAsync(requestOwner.Session.GetTarget(widget.Id), lifetime.Token);
            }
            finally { transitions.Release(); }
            if (requestedWidget == widget.Id && failureCurrent()) await SelectAsync(widget.Id, enterWidget: interactive);
        }
        catch (OperationCanceledException) when (retired) { }
        catch (WidgetPresentationSessionException error) when (error.Code is "catalog_stale" or "presentation_stale" or "unknown_widget") { }
        catch (Exception error) { ReportOperationFailure(error, failureCurrent); }
    }

    private async Task InvokeTrayQuickActionAsync(BridgeWidgetDescriptor widget, BridgeQuickActionDescriptor action, long selection)
    {
        if (owner is null) return;
        var requestOwner = owner;
        var presentationCurrent = CapturePresentationFailureGuard();
        var trayCurrent = CaptureTrayOperationGuard(widget, selection);
        bool Current() => presentationCurrent() && trayCurrent();
        try
        {
            await transitions.WaitAsync(lifetime.Token);
            try
            {
                if (!Current()) return;
                // Dashboard quick actions use Visible authority. They must not
                // move focus into the widget or synthesize an ordinary action.
                var target = requestOwner.Session.GetTarget(widget.Id);
                await requestOwner.Session.InvokeQuickActionAsync(target, action.Id, ++quickActionSequence,
                    checked(Environment.TickCount64 * 1000), lifetime.Token);
            }
            finally { transitions.Release(); }
        }
        catch (OperationCanceledException) when (retired) { }
        catch (WidgetPresentationSessionException error) when (error.Code is "catalog_stale" or "presentation_stale" or "unknown_quick_action" or "unknown_widget") { }
        catch (Exception error) { ReportOperationFailure(error, Current); }
    }

    // Restart intentionally retires its own presentation binding. Keep the tray
    // command's selection/session owner without requiring the old widget frame.
    private Func<bool> CaptureTrayOperationGuard(BridgeWidgetDescriptor widget, long selection)
    {
        var requestOwner = owner;
        var visibleSession = visibleSince;
        return () => ReferenceEquals(owner, requestOwner) && visibleSince == visibleSession && TrayOwnerCurrent(widget, selection);
    }

    private bool TrayMenuCurrent(TrayMenu menu) => menu.ContextCurrent?.Invoke() ?? (menu.Folder is null
        ? TrayOwnerCurrent(menu.Owner, menu.Selection)
        : !retired && visible && foreground && !interactive && !RadialOpen && menu.Selection == selectionVersion &&
            RailItems.Contains(menu.Owner) && dock.FolderFor(menu.Owner.Id)?.Name == menu.Folder);

    private async Task ShowTrayMenuAsync(BridgeWidgetDescriptor descriptor, bool folderOnly = false, bool railContext = false)
    {
        var request = new object();
        TrayMenu? openedMenu = null;
        Func<bool> failureCurrent = CapturePresentationFailureGuard();
        try
        {
            if (retired || !visible || owner is null) return;
            CloseTrayMenu(false);
            FinishTrayReorder(); trayHold.Cancel();
            // Selection resets tray interaction synchronously. Claim this opening
            // afterward, before awaiting, so later close/open requests retire it.
            var folder = RadialOpen ? null : dock.FolderFor(descriptor.Id);
            if (folderOnly && folder is null) return;
            if (folder is not null && interactive && !railContext) SetInteractive(false);
            // The selected Commands menu and radial previews use selection
            // authority. A context request only inspects the clicked item.
            var selectionTask = !railContext && folder == null && (requestedWidget != descriptor.Id || interactive)
                ? SelectAsync(descriptor.Id, enterWidget: false) : Task.CompletedTask;
            trayMenuRequest = request;
            var selection = selectionVersion;
            var sessionOwner = owner;
            var openedAt = visibleSince;
            bool ContextCurrent() => !retired && visible && foreground && !RadialOpen &&
                ReferenceEquals(owner, sessionOwner) && visibleSince == openedAt && selection == selectionVersion &&
                CanOpenDesktopTile(descriptor) && ReferenceEquals(RailRepresentative(descriptor.Id), descriptor) &&
                ReferenceEquals(folder, dock.FolderFor(descriptor.Id));
            var trayCurrent = CaptureTrayOperationGuard(descriptor, selection);
            failureCurrent = () => ReferenceEquals(trayMenuRequest, request) && (railContext ? ContextCurrent() : folder == null ? trayCurrent() :
                !retired && visible && foreground && !interactive && !RadialOpen && selection == selectionVersion &&
                RailItems.Contains(descriptor) && ReferenceEquals(folder, dock.FolderFor(descriptor.Id)));
            await selectionTask;
            if (!failureCurrent() || (RadialOpen ? radialView?.ContextAnchor(descriptor.Id) : Tray.ContainerFromItem(descriptor)) is not Control anchor) return;
            var menu = new TrayMenu(descriptor, selection, new MenuFlyout { Placement = RailFlyoutPlacement }, anchor, [], folder?.Name, folderOnly, railContext ? ContextCurrent : null);
            // A click on a different tile dismisses the picker and follows
            // ordinary rail routing. Keep the underlying widget protected.
            if (folderOnly) menu.Flyout.OverlayInputPassThroughElement = Tray;
            openedMenu = menu;
            Input.GamepadKeyBoundary.ObserveFlyout(menu.Flyout, anchor);
            trayMenu = menu;
            if (railContext) surface?.SetAutomaticFocusEnabled(false);
            BuildTrayCommands(menu, descriptor, railContext, ContextCurrent);
            menu.Navigation = new(menu.Flyout, () => ReferenceEquals(trayMenu, menu) && TrayMenuCurrent(menu));
            menu.Flyout.Opened += (_, _) => OnTrayMenuOpened(menu);
            menu.Flyout.Closed += (_, _) =>
            {
                menu.Theme?.Dispose(); menu.Navigation?.Dispose();
                if (!ReferenceEquals(trayMenu, menu)) return;
                trayMenu = null;
                QueueWidgetStatusRefresh();
                if (ReferenceEquals(trayMenuRequest, request)) trayMenuRequest = null;
                UpdateTrayHelp();
                // Light dismiss already restores the anchor. Forcing keyboard
                // focus here can pull selection back from the next pointer target.
                if (railContext) surface?.SetAutomaticFocusEnabled(MainFocusEnabled);
                else if (!folderOnly && TrayMenuCurrent(menu)) RequestTrayFocus(descriptor);
            };
            UpdateTrayHelp();
            menu.Theme = NativePopupTheme.Menu(menu.Flyout, this);
            menu.Flyout.ShowAt(anchor);
        }
        catch (OperationCanceledException) when (retired) { }
        catch (Exception error) { ReportTrayMenuFailure(error, request, openedMenu, failureCurrent); }
    }

    // Each branch captures its own descriptor, worker and command lifetime.
    // The slot is only the anchor. Inspecting a sibling never selects it.
    private void BuildTrayCommands(TrayMenu menu, BridgeWidgetDescriptor descriptor, bool railContext,
        Func<bool> ContextCurrent, MenuFlyoutSubItem? branchRoot = null)
    {
        var items = branchRoot?.Items ?? menu.Flyout.Items;
        var folder = branchRoot == null && menu.Folder != null ? dock.FolderFor(descriptor.Id) : null;
        var folderOnly = menu.GroupPicker;
        var anchor = menu.Anchor;
        var selection = menu.Selection;
        var running = railContext && folder == null ? LiveFrame()?.Authority : null;
        bool SameRun() => running != null && ContextCurrent() && LiveFrame() is { } now &&
            now.Authority.WorkerRun == running.WorkerRun && now.Authority.SessionGeneration == running.SessionGeneration;
        if (folder is not null)
        {
            var members = catalogItems.Where(x => folder.Members.Contains(x.Id)).ToArray();
            if (folderOnly)
            {
                foreach (var member in members)
                {
                    Add(member.Name, "Member." + member.Id, async () =>
                    {
                        if (catalogItems.Contains(member) && dock.FolderFor(member.Id) == folder) await SelectAsync(member.Id);
                    });
                    menu.Items[^1].Tag = member.Id;
                }
            }
            else
            {
                // The picker launches on one click. The context menu keeps
                // the group open while browsing each member's own commands.
                foreach (var member in members)
                {
                    var branch = Group(member.Name, "Member." + member.Id);
                    branch.Tag = member.Id;
                    bool MemberCurrent() => ContextCurrent() && CanOpenDesktopTile(member) &&
                        ReferenceEquals(folder, dock.FolderFor(member.Id)) &&
                        ReferenceEquals(RailRepresentative(member.Id), descriptor);
                    BuildTrayCommands(menu, member, true, MemberCurrent, branch);
                }
                items.Add(new MenuFlyoutSeparator());
                Add("Rename group", "Folder.Rename", async () =>
                {
                    var name = await FolderNameAsync(folder.Name);
                    if (name is not null && dock.Folders.Contains(folder))
                        await ChangeDockAsync(dock with { Folders = dock.Folders.Select(f => f == folder ? f with { Name = name } : f).ToArray() }, descriptor.Id);
                });
                var group = Group("Move out of group", "Folder.Remove");
                foreach (var member in members)
                    Add(member.Name, "Remove." + member.Id, () => ChangeDockAsync(dock.Assign(member.Id, null), member.Id), group: group);
                Add("Ungroup widgets", "Folder.Clear", () =>
                    ChangeDockAsync(dock with { Folders = dock.Folders.Where(f => f != folder).ToArray() }, descriptor.Id));
                Add("Reorder widgets", "Reorder", () => { anchor.Focus(FocusState.Keyboard); ToggleTrayReorder(); return Task.CompletedTask; });
            }
        }
        else
        {
            if (railContext && !descriptor.IsStopped)
            {
                Add("Open " + descriptor.Name, "Widget.Open", () => SelectAsync(descriptor.Id));
                if (running != null)
                {
                    foreach (var command in DesktopCommands(descriptor, SameRun))
                    {
                        if (command.Invoke is not { } invoke) continue;
                        Add(command.Name, "Offer." + command.Id, async () =>
                        {
                            var result = await invoke();
                            if (!result.Handled && ContextCurrent())
                                await ShowFavoriteNoticeAsync(result.Reason ?? "The action is no longer available.");
                        });
                    }
                }
            }
            if (railContext && descriptor.IsStopped)
                Add("Start widget", "Restart", () => RestartWidgetAsync(descriptor, selection, ContextCurrent));
            var pinStart = items.Count;
            AddPinnedCommands(descriptor, (label, id, action) =>
            {
                Add(label, id, action, id == "Pin.Interact" ? ControllerButton.View : null);
            }, railContext ? SameRun : null);
            if (railContext && items.Count > pinStart && pinStart > 0)
                items.Insert(pinStart, new MenuFlyoutSeparator());
            if (railContext) items.Add(new MenuFlyoutSeparator());
            var preferencesGroup = Group("Preferences", "Preferences");
            if (browserOwner?.PermissionTargets(descriptor.Id).Length > 0)
                Add("Website settings", "Browser.Permissions", () => ManageBrowserPermissionsAsync(descriptor), group: preferencesGroup);
            if (ExtensionTargets(descriptor.Id).Length > 0)
                Add("Extensions", "Browser.Extensions", () => ManageWidgetExtensionsAsync(descriptor.Id), group: preferencesGroup);
            if (notificationCenter is not null)
                Add("Notification preferences", "Notification.Preferences", () => ShowNotificationPreferencesAsync(descriptor), group: preferencesGroup);
            if (preferencesGroup.Items.Count == 0) items.Remove(preferencesGroup);
            var widgetGroup = railContext ? null : Group("Widget", "Widget");
            if (descriptor.CanManage)
                Add("Manage widget", "Widget.Manage", () => descriptor.IsUserWebApp ? EditUserWebAppAsync(descriptor.Id) : InvokeIntentCoreAsync(prepareNotification: token =>
                    owner!.Session.PrepareWidgetSettingsIntentAsync(owner.Session.GetTarget(descriptor.Id), token)), group: widgetGroup);
            if (!railContext)
            {
                Add("Reorder widgets", "Reorder", () => { anchor.Focus(FocusState.Keyboard); ToggleTrayReorder(); return Task.CompletedTask; }, ControllerButton.Y, group: widgetGroup);
                Add(descriptor.IsStopped ? "Start widget" : "Restart widget", "Restart", () => RestartWidgetAsync(descriptor, selection), group: widgetGroup);
                var quickActionStart = items.Count;
                if (DashboardFrame(descriptor) is { } displayed)
                    foreach (var action in displayed.Snapshot.QuickActions.Where(action => action.OnDashboard))
                        Add(action.Label, "Dashboard." + action.Button,
                            () => InvokeDashboardButtonAsync(descriptor, action.Button, ControllerInputOrigin.AccessibilityAutomation),
                            TrayShortcutAvailable(action.Button) ? action.Button : null);
                foreach (var action in descriptor.IsStopped ? [] : descriptor.QuickActions)
                    Add(action.Label, "Quick." + action.Id, () => InvokeTrayQuickActionAsync(descriptor, action, selection),
                        action.ControllerButton is { } button && TrayShortcutAvailable(button) &&
                        DashboardFrame(descriptor)?.Snapshot.QuickActions.Any(item => item.OnDashboard && item.Button == button) != true
                            ? button : null);
                if (items.Count > quickActionStart)
                    items.Insert(quickActionStart, new MenuFlyoutSeparator());
                if (browserOwner is { } notificationOwner)
                {
                    items.Add(new MenuFlyoutSeparator());
                    Add($"Notifications ({notificationOwner.Notifications.Entries.Count})", "Browser.Notifications", ShowNotificationsAsync,
                        HasPendingNotifications ? ControllerButton.Y : null, hold: true);
                }
                Add("Task Switcher", "Shell.TaskSwitcher", () => { FocusUtility(ShellUtility.Tasks); return Task.CompletedTask; },
                    HasPendingNotifications ? null : ControllerButton.Y, hold: true);
                if (RadialOpen) Add("Assign quick action…", "Shell.AssignFavorite", EditFavoriteSlotsAsync);
                if(ReplayStatusForHost is {} replay && (replay.Settings.Enabled || replay.SessionId is not null || replay.Saving))
                {
                    if(replay.SessionId is {} replaySession&&!replay.Saving&&replay.BufferedDurationSeconds>0&&replay.Phase is CaptureReplayPhase.Recording or CaptureReplayPhase.Paused)
                        Add("Save replay","Shell.SaveReplay",()=>SaveReplayFromHostAsync(replaySession));
                    Add(replay.Phase==CaptureReplayPhase.Stopping?"Stopping replay recording…":"Stop replay recording","Shell.StopReplay",
                        ()=>StopReplayFromHostAsync(replay.SessionId),enabled:replay.Phase!=CaptureReplayPhase.Stopping);
                }
                if (introductionLoaded && !introduction.Finished)
                    Add("Continue introduction", "Shell.Introduction", () => { ContinueIntroduction(); return Task.CompletedTask; });
                if (descriptor.CanStop && !descriptor.IsStopped)
                    Add("Stop widget", "Widget.Stop", () => StopWidgetAsync(descriptor));
            }
        }
        if (!folderOnly)
        {
            var arrangement = Group("Rail and dock", "Dock");
            if (folder == null)
            {
                if (railContext && branchRoot == null)
                    Add("Reorder widgets", "Reorder", () => { anchor.Focus(FocusState.Keyboard); ToggleTrayReorder(); return Task.CompletedTask; }, group: arrangement);
                Add("Move to group…", "Dock.Group", () => AssignFolderAsync(descriptor), group: arrangement);
                var liveLabel = !dock.LiveIcons ? "Live icons are off in Rail and dock appearance" :
                    dock.StaticIcons.Contains(descriptor.Id) ? "Turn on live icon on the rail" : "Turn off live icon on the rail";
                Add("Rail icon width · " + dock.IconWidth(descriptor.Id), "Dock.Width", () => ChooseIconWidthAsync(descriptor),
                    group: arrangement, enabled: dock.LiveIcons && !dock.StaticIcons.Contains(descriptor.Id));
                Add(liveLabel, "Dock.Live",
                    () => ChangeDockAsync(dock with { StaticIcons = ToggleDockItem(dock.StaticIcons, descriptor.Id) }, descriptor.Id),
                    group: arrangement, enabled: dock.LiveIcons);
            }
            if (branchRoot == null)
                Add(dock.Dividers.Contains(descriptor.Id) ? "Remove divider" : "Add divider before", "Dock.Divider",
                    () => ChangeDockAsync(dock with { Dividers = ToggleDockItem(dock.Dividers, descriptor.Id) }, descriptor.Id), group: arrangement);
            Add("Customize rail and dock…", "Dock.Options", EditDockAsync, group: arrangement);
        }
        WidgetPresentationFrame? LiveFrame() => !descriptor.IsStopped &&
            owner!.Session.GetState(descriptor.Id) is { Failure: null, LastGood: { } frame } &&
            SameSurfaceOwner(descriptor, frame.Descriptor) ? frame : null;

        if (running != null)
        {
            items.Add(new MenuFlyoutSeparator());
            Add("Restart widget", "Restart", () => RestartWidgetAsync(descriptor, selection, ContextCurrent, SameRun));
            if (descriptor.CanStop)
                Add("Stop widget", "Widget.Stop", () => StopWidgetAsync(descriptor, SameRun));
        }
        bool TrayShortcutAvailable(ControllerButton button) => button is not (ControllerButton.A or ControllerButton.B or ControllerButton.Y or ControllerButton.Menu) &&
            (button != ControllerButton.View || !HasInteractivePins);

        MenuFlyoutSubItem Group(string label, string id)
        {
            var group = new MenuFlyoutSubItem { Text = label };
            AutomationProperties.SetAutomationId(group, "Overlay.TrayGroup." + id);
            items.Add(group);
            return group;
        }

        void Add(string label, string id, Func<Task> action, ControllerButton? shortcut = null, bool hold = false, MenuFlyoutSubItem? group = null, bool enabled = true)
        {
            var command = new AsyncRelayCommand(async () =>
            {
                if (!ReferenceEquals(trayMenu, menu) || !TrayMenuCurrent(menu) || branchRoot != null && !ContextCurrent()) return;
                CloseTrayMenu(true);
                await action();
            }, () => enabled);
            var item = new MenuFlyoutItem { Text = label, Command = command, IsEnabled = enabled };
            if (shortcut is { } button) ApplyTrayCommandShortcut(item, button, hold);
            AutomationProperties.SetAutomationId(item, "Overlay.TrayCommand." + id);
            menu.Items.Add(item); (group?.Items ?? items).Add(item);
        }
    }

    private static void ApplyTrayCommandShortcut(MenuFlyoutItem item, ControllerButton button, bool hold)
    {
        var prompt = ControllerGuideModel.Prompt(button);
        var icon = new FontIcon();
        item.Icon = icon;
        item.KeyboardAcceleratorTextOverride = hold ? "Hold" : string.Empty;
        void Update()
        {
            WidgetGlyphs.Apply(icon, new() { Id = "tray.shortcut", Kind = ViewNodeKind.ControllerGlyph,
                ControllerPrompt = prompt }, WidgetControllerPrompts.PlayStation);
            AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
            AutomationProperties.SetHelpText(item, "Tray shortcut: " + (hold ? "Hold " : string.Empty) +
                WidgetGlyphs.AccessibleName(prompt, WidgetControllerPrompts.PlayStation) + ".");
        }
        var subscribed = false;
        item.Loaded += (_, _) =>
        {
            if (!subscribed) { WidgetControllerPrompts.Changed += Update; subscribed = true; }
            Update();
        };
        item.Unloaded += (_, _) =>
        {
            if (subscribed) { WidgetControllerPrompts.Changed -= Update; subscribed = false; }
        };
        Update();
    }

    private void OnTrayMenuOpened(TrayMenu menu)
    {
        if (ReferenceEquals(trayMenu, menu) && TrayMenuCurrent(menu))
        {
            if (menu.GroupPicker && menu.Folder is { } name &&
                lastFolderItem.GetValueOrDefault(name) is { } last &&
                menu.Items.FirstOrDefault(item => Equals(item.Tag, last)) is { } prior)
                menu.Navigation?.FocusItem(prior);
            else menu.Navigation?.FocusFirst();
        }
        else if (ReferenceEquals(trayMenu, menu)) CloseTrayMenu(false);
        else menu.Flyout.Hide();
    }

    private void ReportTrayMenuFailure(Exception error, object request, TrayMenu? openedMenu, Func<bool> failureCurrent)
    {
        var report = failureCurrent();
        if (ReferenceEquals(trayMenuRequest, request) && ReferenceEquals(trayMenu, openedMenu)) CloseTrayMenu(false);
        ReportOperationFailure(error, () => report);
    }

    private void CloseTrayMenu(bool restoreFocus)
    {
        trayMenuRequest = null;
        if (trayMenu is not { } menu) return;
        trayMenu = null;
        UpdateTrayHelp();
        menu.Flyout.Hide();
        menu.Theme?.Dispose(); menu.Navigation?.Dispose();
        if (menu.ContextCurrent != null) surface?.SetAutomaticFocusEnabled(MainFocusEnabled);
        else if (restoreFocus && TrayMenuCurrent(menu)) RequestTrayFocus(menu.Owner);
    }

    private void EnterTrayPreview(BridgeWidgetDescriptor slot)
    {
        // Focusing a group leaves the displayed widget alone. Its rail
        // representative can be a completely different widget.
        var id = dock.FolderFor(slot.Id) is null ? slot.Id : activeWidget ?? requestedWidget;
        if (id is not null) _ = SelectAsync(id);
    }

    private bool NavigateTray(FocusNavigationDirection direction)
    {
        KeyboardDock();
        if (trayMenu is { } menu)
        {
            if (!TrayMenuCurrent(menu)) { CloseTrayMenu(false); return true; }
            menu.Navigation?.Move(direction);
            return true;
        }
        if (RadialOpen) { StepRadialSelection(direction); return true; }
        if (!reordering && NavigateNotificationBell(direction)) return true;
        if (!reordering)
        {
            if (direction == IntoContent && FocusedTrayWidget() is { } widget)
            { EnterTrayPreview(widget); return true; }
            return false;
        }
        if (direction is FocusNavigationDirection.Left or FocusNavigationDirection.Right)
            MoveTrayWidget(direction == FocusNavigationDirection.Left ? -1 : 1);
        return true;
    }

    private async Task RouteTrayButtonAsync(ControllerButton button, ControllerEventPhase phase, ControllerInputOrigin origin)
    {
        if (phase == ControllerEventPhase.Repeated && trayMenu is null && !reordering && FocusedTrayWidget() is { } repeatedWidget)
        { await InvokeDashboardButtonAsync(repeatedWidget, button, origin, phase); return; }
        if (phase != ControllerEventPhase.Pressed) return;
        shellGestures.Claim(button);
        if (trayMenu is { } menu)
        {
            if (button == ControllerButton.Menu || button == ControllerButton.B && menu.Navigation?.Back() != true)
                CloseTrayMenu(true);
            else if (button == ControllerButton.A && TrayMenuCurrent(menu) && menu.Navigation is { } navigation) await navigation.ActivateAsync();
            return;
        }
        if (UtilityListFocused)
        {
            if (button == ControllerButton.B) ReturnToUtilityIcon();
            else if (button == ControllerButton.A && utilityPanel is { } panel && shownUtility is { } kind)
            { if (panel.FocusedId is { } id) await ActivateUtilityItemAsync(panel, kind, id); else panel.Activate(); }
            else if (button == ControllerButton.X && utilityPanel is { FocusedId: { } dismissId } target && shownUtility is { } dismissKind)
                await DismissUtilityItemAsync(target, dismissKind, dismissId);
            return;
        }
        if (UtilityIconFocused && button != ControllerButton.Y)
        {
            if (button == ControllerButton.A) EnterUtility();
            else if (button == ControllerButton.B) await BackFromTrayAsync();
            return;
        }
        if (button == ControllerButton.Y && TrayGestureIdentity is { } identity)
        { trayHold.Press(identity, !reordering, Environment.TickCount64); return; }
        if (reordering)
        {
            if (button is ControllerButton.A or ControllerButton.B) FinishTrayReorder();
            return;
        }
        if (button == ControllerButton.B)
        {
            // The shell owns the entire gesture even after focus returns to the
            // widget. Its release must not cancel the newly requested entry.
            shellGestures.Claim(button);
            await BackFromTrayAsync();
        }
        else if (FocusedTrayWidget() is { } widget)
        {
            if (button == ControllerButton.A) { if (!TryOpenFolder(widget)) await SelectAsync(widget.Id); }
            else if (!RadialOpen && dock.FolderFor(widget.Id) is not null && button != ControllerButton.Menu) return;
            else if (button == ControllerButton.Menu) await ShowTrayMenuAsync(widget);
            else if (await InvokeDashboardButtonAsync(widget, button, origin)) { }
            else if (widget.QuickActions.FirstOrDefault(action => action.ControllerButton == button) is { } action)
                await InvokeTrayQuickActionAsync(widget, action, selectionVersion);
        }
    }
}
