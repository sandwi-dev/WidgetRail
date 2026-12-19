using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.DisplayProfiles;

public sealed partial class DisplayProfilesWidget : Widget
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private readonly WidgetToastSlot _toast;
    private readonly WidgetTimedMutation _countdown;
    private WidgetDisplayProfilesState? _state;
    private string? _error, _editor, _selected, _confirm, _outcome;
    private bool _readAccessRequired;
    private string _editorText = "";
    private string _focus = "display.save";
    private long _busyOwner, _nextBusyOwner;
    private bool _busy => _busyOwner != 0 || Operations.IsBusy("display.restore");
    // Caller holds _gate. Ownership survives asynchronous completion, while a
    // lifecycle transition retires reads without letting them clear newer work.
    private long BeginBusy() => _busyOwner = ++_nextBusyOwner;
    private void EndBusy(long owner) { if (_busyOwner == owner) _busyOwner = 0; }
    private long _generation;
    private Task _watch = Task.CompletedTask;
    private string? _deadlineRefreshId;

    public DisplayProfilesWidget()
    {
        _toast = CreateToastSlot();
        _countdown = CreateTimedMutation();
    }

    protected override async ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        long generation;
        lock (_gate) { generation = ++_generation; _editor = _confirm = null; _busyOwner = 0; }
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _watch = WatchAsync(generation, activeLifetime, ready);
        // Reopening during an admitted restore may await the provider's transaction
        // lock. Retain the last view while the subscription fetches the result.
        lock (_gate) if (_state is not null) ready.TrySetResult();
        await ready.Task.WaitAsync(activeLifetime).ConfigureAwait(false);
    }
    private async Task WatchAsync(long generation, CancellationToken token, TaskCompletionSource ready)
    {
        try
        {
            await using var subscription = await HostServices.Capabilities.OpenSubscriptionAsync(
                WidgetDisplayProfilesCapabilities.Changed, token).ConfigureAwait(false);
            await LoadObservedAsync(generation, token).ConfigureAwait(false);
            ready.TrySetResult();
            await foreach (var _ in subscription.ReadAllAsync(token).ConfigureAwait(false))
                await LoadObservedAsync(generation, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lock (_gate) if (generation == _generation) ReadFailed(error);
            Invalidate();
        }
        finally { ready.TrySetResult(); }
    }
    private static bool ReadBlocked(Exception error) =>
        error is WidgetCapabilityException { ErrorCode: "permission_denied" or "capability_revoked" };

    private void ReadFailed(Exception error)
    {
        _readAccessRequired = ReadBlocked(error);
        _error = _readAccessRequired ? "Allow Display Controls to read your displays and saved setups." : Message(error);
        if (_readAccessRequired && _state?.PendingRestore is null)
        {
            // Retire choices backed by the revoked read. Keep/Revert always takes precedence.
            _state = null;
            _editor = _confirm = null;
            _controls = null;
            _controlsOpen = false;
            ++_controlsReadSequence;
            _toast.Clear();
        }
        if (_state is null) _focus = "display.retry";
    }

    private async Task LoadObservedAsync(long generation, CancellationToken token)
    {
        // Display enumeration can briefly fail during a mode switch. A failed
        // read must not dispose the subscription that delivers the final outcome.
        for (var attempt = 0; ; ++attempt)
        {
            try { await LoadAsync(generation, token).ConfigureAwait(false); return; }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (attempt < 2 && error is WidgetCapabilityException capability && capability.ErrorCode is
                    "display_mode_unavailable" or "display_changing" or "request_timeout")
                { await Task.Delay(250, token).ConfigureAwait(false); continue; }
                lock (_gate) if (generation == _generation) ReadFailed(error);
                Invalidate();
                return;
            }
        }
    }
    private async Task LoadAsync(long generation, CancellationToken token)
    {
        await _refresh.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var state = await HostServices.DisplayProfiles.GetAsync(token).ConfigureAwait(false);
            bool readControls;
            lock (_gate)
            {
                readControls = generation == _generation && _controlsOpen && state.PendingRestore is null;
                if (generation == _generation) Adopt(state);
            }
            if (readControls)
            {
                long readSequence;
                lock (_gate) readSequence = ++_controlsReadSequence;
                try
                {
                    var controls = await HostServices.DisplayProfiles.GetControlsAsync(token).ConfigureAwait(false);
                    lock (_gate) if (CurrentControlsRead(generation, readSequence)) AdoptControls(controls);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    lock (_gate) if (CurrentControlsRead(generation, readSequence))
                    {
                        if (ReadBlocked(error)) ReadFailed(error);
                        else { _controls = null; Toast(Message(error), ToastTone.Danger); }
                    }
                }
            }
            Invalidate();
        }
        finally { _refresh.Release(); }
    }
    private void Adopt(WidgetDisplayProfilesState state)
    {
        var priorPending = _state?.PendingRestore?.Id;
        if (_readAccessRequired) _toast.Clear();
        _readAccessRequired = false;
        _state = state; _error = null;
        if (_focus == "display.retry") _focus = "display.save";
        if (state.PendingRestore is { } pending)
        {
            _editor = _confirm = null;
            if (priorPending != pending.Id) _focus = "display.revert";
            TickCountdown();
        }
        else
        {
            _countdown.Cancel();
            if (priorPending is not null)
            {
                if (_controlsOpen) { _controls = null; _modeId = null; ++_controlsReadSequence; }
                _focus = _controlsOpen ? "display.control.refresh" : ProfileFocus(_selected);
            }
        }
        if (state.Outcome is { } outcome && outcome != _outcome)
        {
            _outcome = outcome;
            Toast(outcome switch
            {
                "kept" => "Display setup kept.",
                "reverted" => "Previous display setup restored.",
                "preview-changed" => "The display setup changed before it could be kept. The previous setup was restored. Try again.",
                "rollback-failed" => "Windows couldn't restore the previous setup. Open Windows Display settings.",
                _ => "Windows couldn't finish the display change.",
            }, outcome is "kept" or "reverted" ? ToastTone.Info : ToastTone.Danger);
        }
    }
    private void TickCountdown()
    {
        _countdown.ScheduleLatest(TimeSpan.FromSeconds(1), () =>
        {
            lock (_gate)
            {
                if (_state?.PendingRestore is not { } pending) return;
                if (pending.Deadline <= DateTimeOffset.UtcNow && _deadlineRefreshId != pending.Id)
                {
                    var generation = _generation;
                    var operation = Operations.RunSingleFlight("display.confirmation-refresh",
                        context => new ValueTask(LoadObservedAsync(generation, context.CancellationToken)));
                    if (operation.IsAccepted) _deadlineRefreshId = pending.Id;
                }
                TickCountdown();
            }
            Invalidate();
        });
    }
    protected override async ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        lock (_gate) { ++_generation; _busyOwner = 0; _toast.Clear(); _countdown.Cancel(); }
        await _watch.ConfigureAwait(false);
    }
    public override ValueTask<bool> OnControllerInputAsync(ControllerInputEvent input, CancellationToken cancellationToken = default)
    {
        lock (_gate) if (input.FocusedElementId is { } id) _focus = id;
        return base.OnControllerInputAsync(input, cancellationToken);
    }
    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default) =>
        WidgetRail.Widgets.WidgetPermissionAction.RunAsync(HostServices.Permissions, Operations, ActionPermissions(action),
            token => OnAuthorizedActionAsync(action, token), PermissionFeedback, cancellationToken);

    private async ValueTask OnAuthorizedActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        if (await HandleControlsAsync(action, cancellationToken).ConfigureAwait(false)) return;
        string? id, editor, confirmation;
        WidgetDisplayControlRequest? controlRequest;
        long generation, busyOwner;
        lock (_gate)
        {
            if (_busy || Operations.IsBusy("display.restore")) return;
            generation = _generation;
            if (action.FocusedElementId is { } focused && focused.StartsWith("display.profile.", StringComparison.Ordinal))
                _selected = focused["display.profile.".Length..];
            if (action.ActionId == "name-new")
            { _editor = "save"; _editorText = ""; _focus = "display.name"; Invalidate(); return; }
            if (action.ActionId == "cancel")
            { _editor = _confirm = null; _focus = ProfileFocus(_selected); Invalidate(); return; }
            var split = action.ActionId.Split('.', 2);
            if (split.Length == 2 && split[0] is "rename" or "replace" or "delete" or "apply")
            {
                _selected = split[1];
                var profile = _state?.Profiles.FirstOrDefault(profile => profile.Id == _selected);
                if (profile is null) return;
                if (split[0] == "rename")
                { _editor = "rename"; _editorText = profile.Name; _focus = "display.name"; Invalidate(); return; }
                if (split[0] is "replace" or "delete")
                { _confirm = split[0]; _focus = "display.cancel"; Invalidate(); return; }
                if (!profile.Available || profile.MatchesCurrent)
                { Toast(profile.UnavailableReason ?? "This display setup is already active.", ToastTone.Info); Invalidate(); return; }
            }
            id = _selected; editor = _editor; confirmation = _confirm;
            if (action.ActionId == "commit-name")
            {
                if (action.CommittedText is not { } text) return;
                _editorText = text;
            }
            controlRequest = action.ActionId is "controls-apply" or "controls-hdr" ? ControlRequest(action.ActionId) : null;
            if (action.ActionId is "controls-apply" or "controls-hdr")
            {
                if (controlRequest is null) return;
                ++_controlsReadSequence; // Retire capability observations predating this admitted choice.
            }
            busyOwner = BeginBusy();
        }
        Invalidate();
        if (action.ActionId.StartsWith("apply.", StringComparison.Ordinal) || action.ActionId is "keep" or "revert" or "controls-apply" or "controls-hdr")
        {
            var operation = Operations.RunSingleFlight("display.restore",
                context => ExecuteActionAsync(action, id, editor, confirmation, controlRequest, generation, busyOwner, context.CancellationToken),
                WidgetOperationLifetime.Widget);
            if (!operation.IsAccepted)
            {
                lock (_gate) { EndBusy(busyOwner); if (generation == _generation) Toast("The display change couldn't start. Try again.", ToastTone.Danger); }
                Invalidate();
            }
            return;
        }
        await ExecuteActionAsync(action, id, editor, confirmation, controlRequest, generation, busyOwner, cancellationToken);
    }
    private async ValueTask ExecuteActionAsync(WidgetActionEvent action, string? id, string? editor,
        string? confirmation, WidgetDisplayControlRequest? controlRequest, long generation, long busyOwner, CancellationToken cancellationToken)
    {
        string? restoreRequested = null;
        try
        {
            WidgetDisplayProfilesState state;
            if (action.ActionId == "retry")
            {
                if (_watch.IsCompleted)
                {
                    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _watch = WatchAsync(generation, ActiveCancellationToken, ready);
                    await ready.Task.WaitAsync(cancellationToken);
                    return;
                }
                await LoadObservedAsync(generation, cancellationToken).ConfigureAwait(false);
                return;
            }
            else if (action.ActionId is "controls-apply" or "controls-hdr")
            {
                if (controlRequest is null) return;
                state = await HostServices.DisplayProfiles.ApplyControlAsync(controlRequest, cancellationToken);
            }
            else if (action.ActionId == "commit-name")
                state = editor == "save"
                    ? await HostServices.DisplayProfiles.SaveAsync(action.CommittedText!, cancellationToken)
                    : await HostServices.DisplayProfiles.RenameAsync(id!, action.CommittedText!, cancellationToken);
            else if (action.ActionId == "confirm" && confirmation is not null)
                state = confirmation == "delete"
                    ? await HostServices.DisplayProfiles.DeleteAsync(id!, cancellationToken)
                    : await HostServices.DisplayProfiles.ReplaceAsync(id!, cancellationToken);
            else if (action.ActionId.StartsWith("apply.", StringComparison.Ordinal))
                state = await HostServices.DisplayProfiles.ApplyAsync(id!, cancellationToken);
            else if (action.ActionId is "keep" or "revert")
            {
                WidgetDisplayProfileRestore? pending;
                lock (_gate) pending = _state?.PendingRestore;
                if (pending is null) return;
                restoreRequested = pending.Id;
                state = pending.Deadline <= DateTimeOffset.UtcNow
                    ? await HostServices.DisplayProfiles.GetAsync(cancellationToken)
                    : action.ActionId == "keep"
                        ? await HostServices.DisplayProfiles.KeepAsync(pending.Id, cancellationToken)
                        : await HostServices.DisplayProfiles.RevertAsync(pending.Id, cancellationToken);
            }
            else return;
            lock (_gate)
            {
                if (generation != _generation) return;
                Adopt(state);
                if (action.ActionId is "commit-name" or "confirm")
                {
                    _editor = _confirm = null;
                    if (editor == "save") _selected = state.Profiles.LastOrDefault()?.Id;
                    _focus = ProfileFocus(_selected);
                    Toast(action.ActionId == "commit-name" ? "Profile saved." :
                        confirmation == "delete" ? "Profile deleted." : "Profile replaced with the current setup.", ToastTone.Info);
                }
            }
            bool refreshControls;
            lock (_gate) refreshControls = generation == _generation && _controlsOpen && state.PendingRestore is null && _controls is null;
            if (refreshControls)
            {
                long readSequence;
                lock (_gate) readSequence = ++_controlsReadSequence;
                var controls = await HostServices.DisplayProfiles.GetControlsAsync(cancellationToken).ConfigureAwait(false);
                lock (_gate) if (CurrentControlsRead(generation, readSequence)) AdoptControls(controls);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (WidgetCapabilityException error) when (error.ErrorCode == "display_restore_expired" &&
            action.ActionId is "keep" or "revert")
        {
            // The guard can finish between rendering a button and pressing it.
            // Its expired reply is authoritative; discard that dialog even if
            // the fresh display read is briefly unavailable.
            lock (_gate) if (generation == _generation && _state is { } current && current.PendingRestore?.Id == restoreRequested)
                Adopt(current with { PendingRestore = null });
            await LoadObservedAsync(generation, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { lock (_gate) if (generation == _generation) Toast(Message(error), ToastTone.Danger); }
        finally
        {
            lock (_gate) EndBusy(busyOwner);
            Invalidate();
        }
    }
    private string ProfileFocus(string? id) => id is not null && _state?.Profiles.Any(profile => profile.Id == id) == true
        ? "display.profile." + id : "display.save";
    private void Toast(string text, ToastTone tone)
    {
        _toast.Show(UI.Toast("Display Controls", text, tone, "display.toast"));
    }
    private static string Message(Exception error) => (error as WidgetCapabilityException)?.ErrorCode switch
    {
        "permission_denied" or "capability_revoked" =>
            "Display access was denied. Select the action again to review access.",
        "invalid_payload" => "Enter a profile name of 1 to 60 characters.",
        "display_profile_name_exists" => "A profile with this name already exists. Choose another name.",
        "display_profile_limit" => "You can save up to 24 profiles. Delete one before saving another.",
        "display_profile_missing" => "This profile no longer exists.",
        "display_monitor_missing" => "A required monitor is disconnected. Connect it and try again.",
        "display_monitor_ambiguous" => "Windows cannot identify a saved monitor reliably. Reconnect it or save a new profile.",
        "display_topology_unavailable" or "display_mode_unavailable" =>
            "The connected displays do not support this setup. Check Windows Display settings and save the profile again.",
        "display_layout_unavailable" => "This arrangement needs Windows Display settings for resolution changes. Refresh rate and HDR controls remain available.",
        "display_control_unavailable" => "This control is not available for the current display setup.",
        "display_busy" => "Another display change is still finishing. Keep or revert it, then try again.",
        "display_restore_expired" => "This display confirmation has ended.",
        "display_guard_unavailable" => "Windows couldn't start the restore safety check. Start WidgetRail normally and try again.",
        "display_restore_failed" => "Windows couldn't complete the display change. Check your setup and try again.",
        "display_restore_unstable" => "The displays didn't finish waking up. The previous setup was restored. Try again once the monitors are awake.",
        "display_rollback_failed" => "Windows couldn't restore the previous setup. Open Windows Display settings.",
        "display_profile_invalid" or "display_profile_store_invalid" =>
            "Saved display profiles could not be read. Your existing data has been kept.",
        "display_profile_io" => "Display profiles could not be saved or read. Check disk space and folder access.",
        "display_denied" => "Windows isn't allowing display access in this session.",
        "display_changing" => "The displays are still changing. Try again shortly.",
        _ => "Display profiles are unavailable. Try again.",
    };

    public override WidgetView Render()
    {
        lock (_gate)
        {
            var children = new List<WidgetElement>();
            var scope = "display.main";
            if (_state?.PendingRestore is { } pending)
            {
                scope = "display.restore." + pending.Id;
                var seconds = Math.Max(0, (int)Math.Ceiling((pending.Deadline - DateTimeOffset.UtcNow).TotalSeconds));
                children.Add(UI.Stack("display.confirmation",
                    UI.Text("Keep this display setup?", "display.pending.title").Classes("display-dialog-title"),
                    UI.Text(pending.ProfileName, "display.pending.name"),
                    UI.Text(seconds > 0 ? $"Reverting in {seconds} seconds" : "Restoring the previous setup…", "display.countdown").Classes("display-countdown"),
                    UI.Row("display.pending.actions",
                        UI.Button("Keep changes", "keep", "display.keep").Busy(_busy).Disabled(seconds == 0),
                        UI.Button("Revert", "revert", "display.revert").Busy(_busy)).Classes("display-actions")).Classes("display-dialog"));
                if (_error is not null)
                    children.Add(UI.Button("Refresh status", "retry", "display.retry").Busy(_busy));
            }
            else if (_controlsOpen)
            {
                scope = "display.controls";
                children.Add(ControlsView());
            }
            else if (_editor is not null)
            {
                scope = "display.editor." + _editor;
                children.Add(UI.Stack("display.editor",
                    UI.Text(_editor == "save" ? "Save current display setup" : "Rename profile", "display.editor.title").Classes("display-dialog-title"),
                    UI.TextEntry(_editorText, "Profile name", "commit-name", "display.name", 60).Disabled(_busy).Classes("display-name"),
                    UI.Button("Cancel", "cancel", "display.cancel").Busy(_busy)).Classes("display-dialog"));
            }
            else if (_confirm is not null)
            {
                scope = "display.manage." + _confirm;
                children.Add(UI.Stack("display.management",
                    UI.Text(_confirm == "delete" ? "Delete this profile?" : "Replace with your current setup?", "display.manage.title").Classes("display-dialog-title"),
                    UI.Text(_state?.Profiles.FirstOrDefault(profile => profile.Id == _selected)?.Name ?? "Profile", "display.manage.name"),
                    UI.Row("display.manage.actions",
                        UI.Button("Cancel", "cancel", "display.cancel"),
                        UI.Button(_confirm == "delete" ? "Delete profile" : "Replace profile", "confirm", "display.confirm").Busy(_busy)).Classes("display-actions")).Classes("display-dialog"));
            }
            else
            {
                children.Add(UI.Row("display.header",
                    UI.Text("Display Controls", "display.title").Classes("display-title"),
                    UI.ActionSurface("name-new", "display.save", "Save current display setup", ActionSurfaceOrientation.Horizontal,
                        UI.ControllerHint(ControllerButton.Y, "Save current setup", "display.save.hint"))
                        .Busy(_busy).Disabled(_state is null).Classes("display-save")).Classes("display-header"));
                if (Operations.IsBusy("display.restore"))
                    children.Add(UI.Row("display.applying",
                        UI.LoadingIndicator("display.applying.indicator", "Waking displays"),
                        UI.Text("Waking displays and waiting for a stable setup…", "display.applying.text")
                            .Classes("display-applying-label")).Classes("display-applying"));
                if (_state is { } state)
                {
                    children.Add(UI.Stack("display.current",
                        UI.Text($"Current setup · {state.Profiles.FirstOrDefault(profile => profile.MatchesCurrent)?.Name ?? state.Mode}",
                            "display.current.title").Classes("display-section-title"),
                        MonitorStrip(state.Displays, "display.current.monitors"),
                        UI.Text(Summary(state.Displays), "display.current.summary").Classes("display-summary")).Classes("display-current"));
                    children.Add(UI.Button("Adjust displays", "controls-open", "display.adjust").Busy(_busy));
                    children.Add(state.Profiles.Count == 0
                        ? UI.Stack("display.empty", UI.Text("Your setups, one press away", "display.empty.title").Classes("display-profile-name"),
                            UI.Text("Set up your displays in Windows, then save them here as Desk, TV gaming or another profile.", "display.empty.help").Classes("display-summary")).Classes("display-empty")
                        : UI.VerticalScroll("display.profiles", state.Profiles.Select(ProfileCard).ToArray()).Classes("display-list"));
                }
                else children.Add(UI.Text(_error ?? "Reading your displays…", "display.loading").Classes("display-summary"));
                if (_error is not null)
                    children.Add(UI.Button(_readAccessRequired ? "Allow display access" : "Try again", "retry", "display.retry")
                        .Busy(_busy || Operations.IsBusy("permissions.action")));
                children.Add(UI.Text("Windows manages scaling. Monitor VRR changes can make saved profiles incompatible.",
                    "display.warning").Classes("display-help", "display-warning"));
            }
            if (_toast.Current is { } toast) children.Add(toast);
            var root = UI.Stack("display.root", children.ToArray()).InputScope(scope).Classes("display-widget");
            if (_state?.PendingRestore is not null) root = root.Shortcut(ControllerButton.B, "revert", "Revert");
            else if (_controlsOpen) root = root.Shortcut(ControllerButton.B, "controls-back", "Back");
            else if (_editor is not null || _confirm is not null) root = root.Shortcut(ControllerButton.B, "cancel", "Cancel");
            else if (_state is not null) root = root.Shortcut(ControllerButton.Y, "name-new", "Save current setup");
            return new(root.TransitionContent("display.pages", scope,
                _state?.PendingRestore is not null ? 2 : _editor is not null || _confirm is not null ? 1 : 0),
                _focus, ActiveInputScopeId: scope, Surface: new WidgetSurfaceHints
            { Appearance = WidgetSurfaceAppearance.DesktopAcrylic, HeightMode = WidgetSurfaceAxisMode.Content, PreferredWidth = 780, PreferredHeight = 700, MinimumWidth = 640, MinimumHeight = 420 });
        }
    }
    private WidgetElement ProfileCard(WidgetDisplayProfileSummary profile)
    {
        var id = "display.profile." + profile.Id;
        return UI.ActionSurface("apply." + profile.Id, id, "Apply " + profile.Name, ActionSurfaceOrientation.Horizontal,
            MonitorStrip(profile.Displays, id + ".monitors"),
            UI.Stack(id + ".copy", UI.Text(profile.Name, id + ".name").Classes("display-profile-name"),
                UI.Text(profile.Mode + " · " + Summary(profile.Displays), id + ".summary").Classes("display-summary"),
                UI.Text(profile.MatchesCurrent ? "Matches current setup" : profile.UnavailableReason ?? "Ready to apply", id + ".status")
                    .Classes(profile.MatchesCurrent ? "display-current-badge" : profile.Available ? "display-summary" : "display-unavailable")).Classes("display-card-copy"))
            .Busy(_busy).ContextMenuShortcut(ControllerButton.Menu)
            .ContextAction("rename." + profile.Id, "Rename")
            .ContextAction("replace." + profile.Id, "Replace with current setup")
            .ContextAction("delete." + profile.Id, "Delete profile", WidgetContextActionStyle.Danger).Classes("display-card");
    }
    // Source sizes are already in desktop orientation. Keep one coordinate space for negative
    // origins, mixed orientations and stacked monitors, including the provider limit of 16.
    private static WidgetElement MonitorStrip(IReadOnlyList<WidgetDisplayProfileMonitor> displays, string id)
    {
        if (displays.Count == 0 || displays.Any(d => d.Width <= 0 || d.Height <= 0))
            return UI.Text("Layout unavailable", id).Classes("display-summary");
        var left = displays.Min(d => d.X);
        var top = displays.Min(d => d.Y);
        var width = displays.Max(d => (double)d.X + d.Width) - left;
        var height = displays.Max(d => (double)d.Y + d.Height) - top;
        var scale = Math.Min(140 / width, 52 / height);
        var primary = new List<DrawingCommand>();
        var others = new List<DrawingCommand>();
        bool duplicated = false, overlapping = false;
        var groups = displays.GroupBy(d => (d.X, d.Y, d.Width, d.Height)).ToArray();
        for (int i = 0; i < groups.Length; ++i)
        {
            var group = groups[i];
            var d = group.Key;
            duplicated |= group.Count() > 1;
            overlapping |= groups.Take(i).Any(other => d.X < (long)other.Key.X + other.Key.Width &&
                other.Key.X < (long)d.X + d.Width && d.Y < (long)other.Key.Y + other.Key.Height &&
                other.Key.Y < (long)d.Y + d.Height);
            var path = group.Any(screen => screen.IsPrimary) ? primary : others;
            var x = 72 + ((double)d.X - left - width / 2) * scale;
            var y = 28 + ((double)d.Y - top - height / 2) * scale;
            var w = d.Width * scale;
            var h = d.Height * scale;
            var inset = Math.Min(1.5, Math.Min(w, h) / 5);
            path.Add(new(DrawingVerb.Move, x + inset, y + inset));
            path.Add(new(DrawingVerb.Line, x + w - inset, y + inset));
            path.Add(new(DrawingVerb.Line, x + w - inset, y + h - inset));
            path.Add(new(DrawingVerb.Line, x + inset, y + h - inset));
            path.Add(new(DrawingVerb.Close));
        }
        var layers = new List<DrawingLayer>();
        if (others.Count > 0)
            layers.Add(new("extended", DrawingShape.Path, Stroke: DrawingPaint.Muted, StrokeWidth: 1.5, Commands: others));
        if (primary.Count > 0)
        {
            layers.Add(new("tint", DrawingShape.Path, DrawingPaint.Foreground, Opacity: .18, Commands: primary));
            layers.Add(new("primary", DrawingShape.Path, Stroke: DrawingPaint.Foreground, StrokeWidth: 2.5, Commands: primary));
        }
        var map = UI.Drawing(new(144, 56, layers), id + ".map").Classes("display-map");
        var caption = (duplicated, overlapping) switch
        {
            (true, true) => "Mirrored and overlapping",
            (true, false) => "Mirrored displays",
            (false, true) => "Overlapping displays",
            _ => null
        };
        return caption is null ? map : UI.Stack(id, map, UI.Text(caption, id + ".caption").Classes("display-monitor-label"));
    }

    private static string Summary(IReadOnlyList<WidgetDisplayProfileMonitor> displays) => string.Join(" · ",
        displays.Select(display => $"{display.Name}{(display.IsPrimary ? " (primary)" : "")} " +
            $"{display.Width}×{display.Height} {display.RefreshRate:0.###} Hz {display.Orientation}"));
}
