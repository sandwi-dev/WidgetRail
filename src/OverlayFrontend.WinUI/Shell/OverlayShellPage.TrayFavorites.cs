using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetPresentationSession;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private sealed record Favorite(string Label, string? Command = null, WidgetPresentationFrame? Frame = null,
        WidgetQuickAction? Action = null, string? FallbackFor = null, BridgeWidgetDescriptor? Prepare = null,
        TrayCaptureCommand? ExpectedCommand = null, string? Reason = null);
    private sealed record Assignable(string Group, TrayActionBinding Binding, TrayActionDefinition Definition);
    private static readonly TrayDirection[] Directions = Enum.GetValues<TrayDirection>();
    private readonly Favorite?[] displayedFavorites = new Favorite?[4];
    private readonly Dictionary<string, BridgeWidgetDescriptor> favoriteProviders = new(StringComparer.Ordinal);
    private sealed class FavoriteInvocation(TrayActionBinding binding, string label, bool keyboard, bool hidden)
    {
        internal TrayActionBinding Binding { get; } = binding;
        internal string Label { get; } = label;
        internal bool Keyboard { get; } = keyboard;
        internal bool Hidden { get; } = hidden;
        internal long? ReplayVisibility { get; set; }
        internal WidgetRail.PlatformBroker.NativeWindowPreviewTarget? ReplayTarget { get; set; }
        internal bool ShowProgress { get; set; }
    }
    private readonly Dictionary<TrayDirection, FavoriteInvocation> runningFavorites = [];
    private ushort favoriteHeld;

    private async Task ReconcileTrayAssignmentsAsync()
    {
        if (WidgetPackagePolicy.ReleaseFingerprint != null) return;
        var changed = false;
        foreach (var direction in Directions)
        {
            var binding = preferences.TrayActions.Get(direction);
            if (binding?.Publisher is not { } prior || binding.Provider != binding.Package ||
                !favoriteProviders.TryGetValue(binding.Provider, out var provider) || provider.PackageId != binding.Package ||
                provider.PublisherId is not { } current || current == prior ||
                !provider.AvailableTrayActions.Any(definition => definition.Id == binding.Action))
                continue;
            try
            {
                if (!await WidgetRail.PlatformBroker.ReviewedWidgetPreferences.SharesScopeAsync(
                    Path.Combine(options.SettingsRoot, "consent"), binding.Provider, prior, current, lifetime.Token)) continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or WidgetRail.PlatformBroker.BrokerException)
            {
                Diagnostics.FrontendFailureLog.Current.Write("tray-shortcut-update", error);
                continue;
            }
            if (retired || preferences.TrayActions.Get(direction) != binding ||
                !favoriteProviders.TryGetValue(binding.Provider, out var selected) || selected != provider) continue;
            preferences = preferences with { TrayActions = preferences.TrayActions.Assign(direction, binding with { Publisher = current }) };
            changed = true;
        }
        if (changed)
        {
            RefreshFavoriteHints();
            await SavePreferencesAsync();
        }
    }

    private Favorite? ResolveFavorite(TrayDirection direction, WidgetPresentationFrame? prepared = null)
    {
        if (preferences.TrayActions.Get(direction) is not { } binding)
            return null;
        return ResolveTrayOffer(binding, prepared);
    }

    // Desktop commands and assigned shortcuts have the same authority. The dock
    // carries its own binding and never borrows or changes a direction.
    private Favorite ResolveTrayOffer(TrayActionBinding binding, WidgetPresentationFrame? prepared = null)
    {
        if (!favoriteProviders.TryGetValue(binding.Provider, out var descriptor) || descriptor.PublisherId != binding.Publisher || descriptor.PackageId != binding.Package)
            return new(binding.Label ?? binding.Action, Reason: "The widget assigned to this shortcut is no longer available.");
        var definition = descriptor.AvailableTrayActions.FirstOrDefault(item => item.Id == binding.Action);
        if (definition is null)
            return new(binding.Label ?? binding.Action, Reason: $"{descriptor.Name} no longer provides this action.");
        if (descriptor.IsStopped)
            return new(definition.Label, Reason: $"Start {descriptor.Name} to use this action.");
        var alternate = definition.FallbackId == binding.Fallback && binding.Fallback is not null
            ? descriptor.AvailableTrayActions.FirstOrDefault(item => item.Id == binding.Fallback) : null;
        if (prepared is null && definition.StatusOperation is not null &&
            (alternate is null || alternate.StatusOperation is not null))
        {
            var recorder = ReplayStatusForHost;
            var status = TrayReplayState.From(recorder);
            if (status.CommandFor(definition.StatusOperation) is { } primary)
                return new(definition.Label, definition.Id, Prepare: descriptor, ExpectedCommand: primary);
            if (alternate is not null && status.CommandFor(alternate.StatusOperation) is { } fallbackCommand)
                return new(alternate.Label, alternate.Id, FallbackFor: binding.Action, Prepare: descriptor, ExpectedCommand: fallbackCommand);
            return new(definition.Label, Reason: ReplayUnavailableReason(recorder, definition.StatusOperation));
        }
        // A background preparation authorizes the press that requested it. A hidden
        // worker can finish work or unload without publishing another visible frame.
        var frame = prepared;
        if (frame is null && (!definition.WakeOnInvoke || LifecycleFor(descriptor.Id) != WidgetLifecycleState.Background))
            frame = owner?.Session.GetState(descriptor.Id) is { Failure: null } state ? state.LastGood : null;
        if (frame is not null && SameSurfaceOwner(frame.Descriptor, descriptor))
        {
            var actions = frame.Snapshot.QuickActions;
            var action = actions.FirstOrDefault(item => item.TrayOffer?.Id == binding.Action);
            if (action is null && binding.Fallback is { } fallback && definition.FallbackId == fallback)
                action = actions.FirstOrDefault(item => item.TrayOffer is { } offer && offer.Id == fallback && offer.AvailableAsFallbackFor == binding.Action);
            if (action?.TrayOffer is { } offer && (offer.EmbeddedSessionId is null ||
                offer.EmbeddedSessionId == frame.Snapshot.EmbeddedMediaSession?.Id && mediaOwner?.IsReady(descriptor.Id) == true))
                return new(action.Label, offer.Id, Frame: frame, Action: action, FallbackFor: offer.Id != binding.Action ? binding.Action : null);
            if (action?.TrayOffer?.EmbeddedSessionId is not null)
                return new(definition.Label, Reason: $"Open the player in {descriptor.Name} and wait for it to load.");
            if (prepared is not null || !definition.WakeOnInvoke)
            {
                var reasons = frame.Snapshot.UnavailableTrayActions;
                var reason = reasons?.GetValueOrDefault(definition.Id) ??
                    (alternate is null ? null : reasons?.GetValueOrDefault(alternate.Id));
                return new(definition.Label, Reason: reason ?? $"{descriptor.Name} cannot use this action right now.");
            }
        }
        if (!definition.WakeOnInvoke) return new(definition.Label, Reason: $"Open {descriptor.Name} to make its controls available.");
        var label = alternate is null ? definition.Label : definition.Label + " / " + alternate.Label;
        return new(label, definition.Id, Prepare: descriptor);
    }

    private static string ReplayUnavailableReason(CaptureReplayStatus? recorder, string operation) => recorder switch
    {
        null or { Issue: CaptureReplayIssue.HostUnavailable or CaptureReplayIssue.FeatureRemoved } => "Replay recording is unavailable.",
        { Saving: true } when operation == "capture.replay.save" => "A replay is already being saved.",
        { Phase: CaptureReplayPhase.Stopping } => "Replay recording is stopping.",
        { Phase: CaptureReplayPhase.Waiting } => "Replay is waiting for an approved application.",
        { Phase: CaptureReplayPhase.Starting } => "Replay recording is starting.",
        { Issue: CaptureReplayIssue.PermissionRevoked } => "Open Capture Library to grant recording access.",
        { Phase: CaptureReplayPhase.Error } => "Open Capture Library to check the recorder error.",
        { Phase: CaptureReplayPhase.Paused } when operation == "capture.replay.save" => "Resume the recording application to fill the replay buffer.",
        { Phase: CaptureReplayPhase.Recording } when operation == "capture.replay.save" => "The replay buffer is still filling.",
        _ when operation == "capture.replay.start" => "Replay recording is already enabled.",
        _ when operation == "capture.replay.save" => "Start replay recording before saving a replay.",
        _ => "Replay recording is off."
    };

    private void RefreshFavoriteHints(string? changedProvider = null)
    {
        RefreshFavoriteProgress();
        if (!RadialOpen || radialView is null) return;
        foreach (var direction in Directions)
        {
            if (changedProvider is not null && preferences.TrayActions.Get(direction)?.Provider != changedProvider)
                continue;
            var favorite = !reordering ? ResolveFavorite(direction) : null;
            displayedFavorites[(int)direction] = favorite;
            var work = runningFavorites.GetValueOrDefault(direction);
            var running = !reordering && work is not null && work.Binding == preferences.TrayActions.Get(direction);
            radialView.SetFavorite(direction, running ? work!.Label : favorite?.Label, favorite?.Command is not null);
        }
    }

    private static HostKeyboardShortcutKind KeyboardSlot(TrayDirection direction) => direction switch
    {
        TrayDirection.Up => HostKeyboardShortcutKind.TrayUp, TrayDirection.Right => HostKeyboardShortcutKind.TrayRight,
        TrayDirection.Down => HostKeyboardShortcutKind.TrayDown, TrayDirection.Left => HostKeyboardShortcutKind.TrayLeft,
        _ => throw new ArgumentOutOfRangeException(nameof(direction))
    };

    internal async Task InvokeKeyboardFavoriteAsync(HostKeyboardShortcutKind kind)
    {
        if (retired || !serviceEnabled || HostChoiceActive || reordering || switching) return;
        var direction = Directions.Single(slot => KeyboardSlot(slot) == kind);
        var wasVisible = visible;
        var visibility = visibleSince;
        // Bind zero-delay captures to the foreground at the keypress, before a cold provider wakes.
        var target = !wasVisible ? CurrentExternalCaptureTarget?.Invoke() : null;
        try
        {
            // A registered shortcut is an explicit invocation, including before the first overlay open.
            await (startup ??= StartAsync());
            if (retired || visible != wasVisible || visibility != visibleSince || !preferencesLoaded) return;
            var favorite = ResolveFavorite(direction);
            if (favorite is null)
            {
                await ShowFavoriteNoticeAsync($"Assign an action to {direction} in tray quick actions.");
                return;
            }
            if (HostChoiceActive || LocalInstallActive || SystemFilePickerOpen || PinnedInputActive) return;
            if (visible && !foreground)
            {
                await ShowFavoriteNoticeAsync("Use the quick action from the tray.");
                return;
            }
            await InvokeFavoriteAsync(direction, favorite, ControllerInputOrigin.AccessibilityAutomation, hiddenShortcut: !wasVisible,
                keyboard: true, targetAtPress: target);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Diagnostics.FrontendFailureLog.Current.Write("tray-shortcut", error);
            if (!retired) await ShowFavoriteNoticeAsync("Quick actions are unavailable. Open WidgetRail to check the connection.");
        }
    }

    private async Task InvokeFavoriteAsync(TrayDirection direction, Favorite? captured, ControllerInputOrigin origin, bool hiddenShortcut = false,
        bool keyboard = false, WidgetRail.PlatformBroker.NativeWindowPreviewTarget? targetAtPress = null)
    {
        if (IntroductionRunning && introduction.Step == "commands" && foreground && visible && !retired)
        {
            introductionDirectionHint = captured is null ? $"{direction} is empty. After the tour this opens the chooser." :
                $"{direction} is assigned to {captured.Label}.";
            RefreshIntroduction();
            return;
        }
        if (runningFavorites.TryGetValue(direction, out var currentWork) && currentWork.Binding == preferences.TrayActions.Get(direction)) return;
        bool ContextCurrent() => !retired && !reordering && !HostChoiceActive &&
            !LocalInstallActive && !SystemFilePickerOpen && !PinnedInputActive &&
            (hiddenShortcut ? !visible : visible && foreground && (keyboard || !interactive));
        if (!ContextCurrent())
            return;
        FavoriteInvocation? invocation = null;
        long? captureSequence = null;
        try
        {
            if (captured is null && preferences.TrayActions.Get(direction) is null)
            {
                if (!hiddenShortcut) await AssignFavoriteAsync(direction);
                return;
            }
            if (owner is null)
                return;
            if (hiddenShortcut && captured?.Frame is { } shown &&
                closingPanels.TryGetValue(shown.Authority.WidgetId, out var release))
            {
                var visibility = visibleSince;
                var generation = selectionVersion;
                await release;
                if (!ContextCurrent() || owner == null || visibility != visibleSince || generation != selectionVersion ||
                    runningFavorites.ContainsKey(direction) || desktopPanel?.Item.Id == shown.Authority.WidgetId ||
                    closingPanels.TryGetValue(shown.Authority.WidgetId, out var later) && later != release) return;
            }
            var latest = ResolveFavorite(direction);
            if (captured?.Command is null || latest?.Command != captured.Command || latest.Action != captured.Action ||
                latest.FallbackFor != captured.FallbackFor || latest.Prepare != captured.Prepare || latest.ExpectedCommand != captured.ExpectedCommand ||
                captured.Frame is { } original && (latest.Frame is not { } live || !SameSurfaceOwner(original.Descriptor, live.Descriptor) ||
                    original.Authority.WorkerRun != live.Authority.WorkerRun))
            {
                await ShowFavoriteNoticeAsync(latest?.Reason ?? "This shortcut changed. Press it again to use the current action.");
                return;
            }
            var slot = preferences.TrayActions.Get(direction)!;
            invocation = new(slot, captured.Label, keyboard, hiddenShortcut);
            runningFavorites[direction] = invocation;
            if (!hiddenShortcut)
            {
                if (RadialOpen) radialView?.PressFavorite(direction, FavoriteMotion);
                else DesktopFeedback.Press(FavoriteMotion);
                _ = RevealFavoriteProgressAsync(direction, invocation);
            }
            var frame = captured.Frame;
            var action = captured.Action;
            var fallbackFor = captured.FallbackFor;
            var provider = captured.Prepare ?? frame?.Descriptor;
            var interactiveShortcut = keyboard && !hiddenShortcut && interactive && activeWidget == provider?.Id;
            if (provider?.AvailableTrayActions.Any(def => def.Id == slot.Action && def.WakeOnInvoke) == true)
            {
                var selection = selectionVersion;
                var visibility = visibleSince;
                frame = await owner.Session.PrepareTrayActionAsync(owner.Session.GetTarget(provider.Id), slot.Action, lifetime.Token, interactiveShortcut);
                if (!ContextCurrent() || selection != selectionVersion ||
                    visibility != visibleSince || preferences.TrayActions.Get(direction) != slot || !SameSurfaceOwner(provider, frame.Descriptor)) return;
                var current = ResolveFavorite(direction, frame);
                if (current?.Action?.TrayOffer is { NeedsPermission: true } && (current.Command == captured.Command || current.Command == slot.Action))
                {
                    await ReviewPermissionAsync(provider, slot, current.Label);
                    return;
                }
                // A cold slot displays both labels when the user explicitly assigned a fallback.
                var offeredFallback = captured.Prepare is not null && captured.ExpectedCommand is null && current?.FallbackFor == slot.Action && current.Command == slot.Fallback;
                if (current?.Action is null || (current.Command != captured.Command && !offeredFallback) ||
                    captured.ExpectedCommand is { } expected && (current.Action.TrayOffer?.CaptureCommand != expected || current.FallbackFor != captured.FallbackFor) ||
                    action is not null && current.Action != action && action.TrayOffer?.NeedsPermission != true)
                {
                    await ShowFavoriteNoticeAsync(current?.Reason ?? "The target changed. Press the shortcut again.");
                    return;
                }
                action = current.Action;
                fallbackFor = current.FallbackFor;
            }
            if (action?.TrayOffer?.NeedsPermission == true && provider is not null)
            {
                await ReviewPermissionAsync(provider, slot, captured.Label);
                return;
            }
            var sequence = ++dashboardInputSequence;
            if (action?.TrayOffer?.CaptureCommand?.Operation == "capture.replay.start")
            {
                if (runningFavorites.Values.Any(item => item.ReplayVisibility.HasValue && item.Binding.Provider == slot.Provider)) return;
                invocation.ReplayVisibility = visibleSince;
                invocation.ReplayTarget = targetAtPress;
            }
            if (frame is not null && action?.TrayOffer?.CaptureCommand?.Operation is "capture.save-screenshot" or "capture.record-clip")
            {
                captureSequence = sequence;
                pendingTrayCaptures[sequence] = new(frame.Descriptor.Id, visibleSince, selectionVersion, keyboard, hiddenShortcut, targetAtPress);
            }
            var followQueue = frame == null ? null : nativePlayback?.PrepareQueueCommand(frame);
            var result = frame is null || action is null ? default :
                await owner.Session.RunTrayActionAsync(frame, action, sequence, origin, lifetime.Token, fallbackFor, interactiveShortcut);
            if (result.Handled && followQueue != null) await followQueue();
            if (!result.Handled && !retired && preferences.TrayActions.Get(direction) == slot)
                await ShowFavoriteNoticeAsync(result.Reason ?? "The action changed. Try again with the current target.");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Diagnostics.FrontendFailureLog.Current.Write("tray-quick-action", error);
            await ShowFavoriteNoticeAsync("The quick action could not complete.");
        }
        finally
        {
            if (captureSequence is { } sequence) pendingTrayCaptures.Remove(sequence);
            if (invocation is not null && runningFavorites.GetValueOrDefault(direction) == invocation)
                runningFavorites.Remove(direction);
            if (!retired) RefreshFavoriteHints();
        }
        async Task ReviewPermissionAsync(BridgeWidgetDescriptor provider, TrayActionBinding slot, string label)
        {
            if (hiddenShortcut)
            {
                await ShowReplayNoticeAsync("Open WidgetRail to review permission for this action.", "tray-action", label, widgetId: provider.Id);
                return;
            }
            var selection = selectionVersion;
            var visibility = visibleSince;
            runningFavorites.Remove(direction);
            RefreshFavoriteProgress();
            var choice = await ShowHostChoiceAsync("Permission needed", $"Open {provider.Name} to review access for {label}.",
                (HostDialogChoice[])[new("open", "Open " + provider.Name)], lifetime.Token, directDecisionButtons: true);
            if (choice == "open" && visible && foreground && visibleSince == visibility && selectionVersion == selection &&
                preferences.TrayActions.Get(direction) == slot && favoriteProviders.TryGetValue(provider.Id, out var installed) &&
                SameSurfaceOwner(provider, installed) && !installed.IsStopped)
                await SelectAsync(provider.Id);
        }
    }

    private Task ShowFavoriteNoticeAsync(string text) => ShowReplayNoticeAsync(text, "tray-action", "Quick actions");

    private async Task EditFavoriteSlotsAsync()
    {
        await using var pages = new HostPreferencePages();
        string? focus = null;
        while (!retired && visible && foreground)
        {
            var controllers = (await new PlatformSettingsStore(new(options.SettingsRoot)).LoadAsync(lifetime.Token)).Controllers;
            var rows = Directions.Select(direction =>
            {
                var binding = controllers.GetShortcut(KeyboardSlot(direction));
                var action = ResolveFavorite(direction)?.Label ?? "Unassigned";
                return new HostDialogChoice(direction.ToString(), direction.ToString(),
                    Value: action + (binding.Enabled ? " · " + binding.DisplayName : ""));
            }).ToList();
            var selected = await ShowHostPreferenceAsync("Tray quick actions", "", rows, lifetime.Token,
                currentChoiceId: focus, pages: pages);
            focus = selected;
            if (!Enum.TryParse<TrayDirection>(selected, out var direction)) return;
            var kind = KeyboardSlot(direction);
            var shortcut = controllers.GetShortcut(kind);
            var choice = await FavoriteChoiceAsync(pages, direction + " quick action", (HostDialogChoice[])[
                new HostDialogChoice("assign", "Assigned action", Value: ResolveFavorite(direction)?.Label ?? "Unassigned"),
                new HostDialogChoice("shortcut", "Global keyboard shortcut", Value: shortcut.Enabled ? shortcut.DisplayName : "Off") ]);
            if (choice == "shortcut")
            {
                await pages.CloseAsync();
                await EditKeyboardShortcutAsync(kind, direction + " quick action shortcut");
            }
            else if (choice == "assign") await AssignFavoriteAsync(pages, direction);
        }
    }

    private Task<string?> FavoriteChoiceAsync(HostPreferencePages pages, string title, IReadOnlyList<HostDialogChoice> choices, string? current = null) =>
        ShowHostPreferenceAsync(title, "", choices, lifetime.Token, currentChoiceId: current, pages: pages,
            listHeight: Math.Clamp(XamlRoot.Size.Height - 240, 144, 440));

    private async Task<bool> AssignFavoriteAsync(TrayDirection direction)
    {
        await using var pages = new HostPreferencePages();
        return await AssignFavoriteAsync(pages, direction);
    }

    private async Task<bool> AssignFavoriteAsync(HostPreferencePages pages, TrayDirection direction)
    {
        var current = preferences.TrayActions.Get(direction);
        var choices = favoriteProviders.Values.SelectMany(provider => provider.AvailableTrayActions.Select(def =>
                new Assignable(provider.Name, new(provider.Id, def.Id, provider.PublisherId, Package: provider.PackageId, Label: def.Label), def)))
            .OrderBy(item => item.Group, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Binding.Provider, StringComparer.Ordinal)
            .ThenBy(item => item.Definition.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
        // Page by provider so a disclosure never divides one widget's actions across pages.
        const int providersPerPage = 24;
        var slots = preferences.TrayActions;
        if (choices.Length == 0)
        {
            if (current is null)
            {
                await pages.CloseAsync();
                await ShowHostChoiceAsync("Assign " + direction, "Install a widget that offers quick actions to assign this direction.",
                    Array.Empty<HostDialogChoice>(), lifetime.Token);
                return false;
            }
            if (await FavoriteChoiceAsync(pages, "Assign " + direction, (HostDialogChoice[])[new("clear", "Clear assignment")]) != "clear" ||
                preferences.TrayActions != slots) return false;
            preferences = preferences with { TrayActions = slots.Assign(direction, null) };
            RefreshRadialChooser();
            await SavePreferencesAsync();
            return true;
        }
        var pageStarts = choices.Select((choice, index) => (choice, index)).GroupBy(x => x.choice.Binding.Provider)
            .Select(group => group.First().index).Where((_, index) => index % providersPerPage == 0).Append(choices.Length).ToArray();
        var focusIndex = Array.FindIndex(choices, choice => choice.Binding.SameAction(current));
        var page = Math.Max(0, Array.FindLastIndex(pageStarts, first => first <= focusIndex));
        while (true)
        {
            var start = pageStarts[page];
            var end = pageStarts[page + 1];
            var rows = new List<HostDialogChoice>();
            for (var i = start; i < end; i++)
            {
                var item = choices[i];
                var assigned = string.Join(", ", Directions.Where(slot => item.Binding.SameAction(slots.Get(slot))));
                rows.Add(new(i.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Definition.Label,
                    Section: new(item.Binding.Provider, item.Group),
                    Value: assigned.Length == 0 ? null : assigned));
            }
            if (start != 0)
                rows.Add(new("previous", "Previous widgets"));
            if (end < choices.Length)
                rows.Add(new("next", "More widgets"));
            if (current is not null)
                rows.Add(new("clear", "Clear assignment"));
            var selected = focusIndex >= start && focusIndex < end ? focusIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            var result = await FavoriteChoiceAsync(pages, "Assign " + direction, rows, selected);
            if (result == "previous")
            {
                page--;
                continue;
            }
            if (result == "next")
            {
                page++;
                continue;
            }
            if (result is null)
                return false;
            TrayActionBinding? binding = null;
            TrayDirection? moveFrom = null;
            if (result != "clear")
            {
                if (!int.TryParse(result, out var index) || (uint)index >= choices.Length)
                    return false;
                var choice = choices[index];
                focusIndex = index;
                binding = choice.Binding;
                if (!binding.SameAction(current))
                {
                    var existing = Directions.Where(slot => binding.SameAction(slots.Get(slot))).ToArray();
                    if (existing.Length > 0)
                    {
                        var operations = existing.Select(slot => new HostDialogChoice(slot.ToString(), $"Move from {slot}")).ToList();
                        operations.Add(new("copy", $"Also assign to {direction}"));
                        var operation = await FavoriteChoiceAsync(pages, choice.Definition.Label, operations);
                        if (operation is null)
                            continue;
                        if (Enum.TryParse<TrayDirection>(operation, out var source))
                            moveFrom = source;
                    }
                }
                if (choice.Definition.FallbackId is { } fallback)
                {
                    var alternate = choices.First(c => c.Binding.Provider == binding.Provider && c.Binding.Action == fallback);
                    var mode = await FavoriteChoiceAsync(pages, "When " + choice.Definition.Label.ToLowerInvariant() + " is unavailable",
                        (HostDialogChoice[])[new("fallback", alternate.Definition.Label), new("none", "Keep unavailable")]);
                    if (mode is null)
                        continue;
                    if (mode == "fallback")
                        binding = binding with
                        {
                            Fallback = fallback
                        };
                }
            }
            if (preferences.TrayActions != slots)
                return false;
            var updated = moveFrom is { } previous ? slots.Assign(previous, null) : slots;
            preferences = preferences with
            {
                TrayActions = updated.Assign(direction, binding)
            };
            RefreshRadialChooser();
            await SavePreferencesAsync();
            return true;
        }
    }
}
