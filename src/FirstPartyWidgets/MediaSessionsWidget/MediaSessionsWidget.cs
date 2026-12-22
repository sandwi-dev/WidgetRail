using System.Security.Cryptography;
using System.Text;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.FirstPartyWidgets.MediaSessions;

public enum MediaSessionsViewState
{
    Initial,
    Loading,
    Ready,
    Empty,
    PermissionDenied,
    LifecycleDenied,
    ServiceUnavailable,
    ChannelClosed,
    Error,
}

/// <summary>
/// Compact controller-first Windows now-playing surface. It consumes only
/// sanitized GSMTC DTOs and interpolates progress locally between native events.
/// </summary>
public sealed partial class MediaSessionsWidget : Widget
{
    private enum FailureStage
    {
        SnapshotRead,
        SubscriptionOpen,
        SubscriptionRead,
    }

    private sealed record FailureProjection(
        MediaSessionsViewState State,
        string Code,
        string LoadStatus,
        string RetainedStatus);

    private static readonly WidgetQuickActionCapability DashboardMediaControl = new(
        WidgetMediaCapabilities.Control.CapabilityId,
        WidgetMediaCapabilities.Control.OperationId);
    private static readonly WidgetSurfaceHints CompactSurface = new()
    {
        Mode = WidgetSurfaceMode.Compact,
        Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
        PreferredWidth = 580,
        PreferredHeight = 400,
        HeightMode = WidgetSurfaceAxisMode.Content,
        MinimumWidth = 360,
        MinimumHeight = 260,
    };

    private readonly TimeProvider _timeProvider;
    private readonly WidgetModel<State> _model;
    private readonly WidgetOptimisticCommand<
        State,
        TransportRequest,
        CommandExecution,
        bool> _transportCommand;
    private readonly WidgetToastSlot _toast;
    private Task? _progressLoop;
    private long _runGeneration;

    private sealed record State(
        IReadOnlyList<WidgetMediaSession> Sessions,
        string? SelectedSessionId,
        WidgetMediaSessionCommand? PendingCommand,
        MediaSessionsViewState ViewState,
        string Status,
        long SnapshotRevision,
        bool LiveUpdatesAvailable,
        bool ReloadInFlight)
    {
        public bool FollowWindows { get; init; } = true;
        public Dictionary<string, int> SourceOrdinals { get; init; } = new(StringComparer.Ordinal);
        public string? Feedback { get; init; }
        internal static State Initial { get; } = new(
            [],
            null,
            null,
            MediaSessionsViewState.Initial,
            "Media sessions load when this widget becomes visible",
            0,
            false,
            false);
    }

    public MediaSessionsWidget(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _toast = CreateToastSlot();
        _model = CreateModel(State.Initial);
        _model.Changed += (_, _) => UpdateSessionTile();
        _transportCommand = CreateOptimisticCommand(
            "media.transport",
            _model,
            new WidgetOptimisticCommandOptions<
                State,
                TransportRequest,
                CommandExecution,
                bool>
            {
                Policy = WidgetCommandPolicy.SingleFlight,
                Apply = PrepareCommand,
                Execute = async (execution, context) =>
                {
                    await HostServices.Media.ControlAsync(
                        execution.Session!.SessionId,
                        execution.Command,
                        context.CancellationToken)
                        .ConfigureAwait(false);
                    return true;
                },
                Reconcile = (state, execution, _) =>
                    !IsCommandCurrent(state, execution)
                        ? state
                        : state with
                        {
                            PendingCommand = null,
                            Status = "Updated by Windows media controls",
                        },
                Rollback = RollBackCommand,
                MapError = MapCommandError,
                Fail = FailCommand,
            });
    }

    public MediaSessionsViewState ViewState => _model.Value.ViewState;
    public string? SelectedSessionId => _model.Value.SelectedSessionId;
    public IReadOnlyList<WidgetMediaSession> Sessions => _model.Value.Sessions;
    public string Status => _model.Value.Status;
    public bool LiveUpdatesAvailable => _model.Value.LiveUpdatesAvailable;

    public override WidgetView Render()
    {
        var model = _model.Value;
        var selectedId = model.SelectedSessionId;
        var sessions = model.Sessions;
        var canFollow = sessions.Count > 1 && sessions.Any(item => item.WidgetPlayerId == null);
        var pending = model.PendingCommand;
        var state = model.ViewState;
        var reloadInFlight = model.ReloadInFlight;
        var heading = new List<WidgetElement>
        {
            UI.Text("Now Playing", "media.title", "Now Playing").Classes("media-title")
        };
        if (canFollow)
            heading.Add(UI.Button(model.FollowWindows ? "Following Windows" : "Follow Windows",
                    "media.follow", "media.follow").Selected(model.FollowWindows)
                .FocusDown(SessionElementId(selectedId!)).Classes("media-follow"));
        else if (sessions.Count == 1 && TrackTitle(sessions[0]) != SourceName(sessions[0]))
            heading.Add(UI.Text(SourceName(sessions[0]), "media.source").Classes("media-source"));
        var header = UI.Stack("media.header",
            UI.Row("media.heading", heading.ToArray()).Classes("media-heading")).Classes("media-header");

        if (state != MediaSessionsViewState.Ready || sessions.Count == 0)
            return RenderState(header, state, reloadInFlight);

        var selected = sessions.FirstOrDefault(item =>
            string.Equals(item.SessionId, selectedId, StringComparison.Ordinal)) ?? sessions[0];
        var selectedPill = SessionElementId(selected.SessionId);
        var pillIds = sessions.Select(item => SessionElementId(item.SessionId)).ToArray();
        var headerAction = canFollow ? "media.follow" : null;
        var pills = new WidgetElement[sessions.Count];
        for (var index = 0; sessions.Count > 1 && index < sessions.Count; index++)
        {
            var session = sessions[index];
            var id = pillIds[index];
            var source = SourceName(session);
            var occurrence = model.SourceOrdinals[PlayerIdentity(session)];
            var name = occurrence == 1 ? source : $"{source} {occurrence}";
            var title = TrackTitle(session);
            // These are presentation clues only. A Windows session and a
            // widget may share a timeline without sharing command authority.
            var generic = session.WidgetPlayerId == null && source is "Browser audio" or "Media player";
            if (generic && session.DurationMilliseconds > 0)
                name = $"{name} · {FormatTime(session.DurationMilliseconds)}";
            var description = title == source ? name : $"{name}. {title}";
            var pill = UI.Button(name, "media.select", id)
                .Icon(session.PlaybackStatus == WidgetMediaPlaybackStatus.Playing
                    ? WidgetGlyph.Pause : WidgetGlyph.Music,
                    $"{description}. Select this session.")
                .PersistFocusAs(SessionElementId(PlayerIdentity(session)) + ".focus")
                .Selected(string.Equals(session.SessionId, selected.SessionId, StringComparison.Ordinal))
                .FocusLeft(pillIds[Math.Max(0, index - 1)])
                .FocusRight(pillIds[Math.Min(sessions.Count - 1, index + 1)])
                .FocusDown("media.play-toggle")
                .Classes("media-session-pill",
                    session.PlaybackStatus == WidgetMediaPlaybackStatus.Playing
                        ? "is-playing" : "is-idle");
            pills[index] = headerAction == null ? pill : pill.FocusUp(headerAction);
        }
        var position = ProjectPosition(selected);
        var duration = Math.Max(0, selected.DurationMilliseconds);
        var toggleEnabled = CanToggle(selected);
        var toggleLabel = selected.PlaybackStatus == WidgetMediaPlaybackStatus.Playing
            ? "Pause" : "Play";
        // A one-way player reports the inverse action only after playback changes.
        // Keep its focused button in place until then. SingleFlight guards repeat presses.
        var togglePending = CanProjectToggle(selected) && pending is (WidgetMediaSessionCommand.TogglePlayPause or
            WidgetMediaSessionCommand.Play or WidgetMediaSessionCommand.Pause);
        var reconnectId = model.LiveUpdatesAvailable ? null : "media.retry.live";
        var previous = UI.Button("", "media.previous", "media.previous")
            .Icon(WidgetGlyph.Previous, selected.CanPrevious ? "Previous track" : "Previous unavailable")
            .Disabled(!selected.CanPrevious || pending == WidgetMediaSessionCommand.Previous)
            .Busy(pending == WidgetMediaSessionCommand.Previous)
            .FocusRight("media.play-toggle")
            .Classes("media-transport", "media-previous");
        var toggle = UI.Button("", "media.toggle", "media.play-toggle")
            .Icon(selected.PlaybackStatus == WidgetMediaPlaybackStatus.Playing
                ? WidgetGlyph.Pause : WidgetGlyph.Play,
                toggleEnabled ? toggleLabel : "Play or pause unavailable")
            .Disabled(!toggleEnabled || togglePending)
            .Busy(togglePending)
            .FocusLeft("media.previous").FocusRight("media.next")
            .Classes("media-play", selected.PlaybackStatus == WidgetMediaPlaybackStatus.Playing
                ? "is-playing" : "is-paused");
        var next = UI.Button("", "media.next", "media.next")
            .Icon(WidgetGlyph.Next, selected.CanNext ? "Next track" : "Next unavailable")
            .Disabled(!selected.CanNext || pending == WidgetMediaSessionCommand.Next)
            .Busy(pending == WidgetMediaSessionCommand.Next)
            .FocusLeft("media.play-toggle")
            .Classes("media-transport", "media-next");
        var up = sessions.Count > 1 ? selectedPill : headerAction;
        if (up != null)
        {
            previous = previous.FocusUp(up);
            toggle = toggle.FocusUp(up);
            next = next.FocusUp(up);
        }
        if (reconnectId is not null)
        {
            previous = previous.FocusDown(reconnectId);
            toggle = toggle.FocusDown(reconnectId);
            next = next.FocusDown(reconnectId);
        }

        WidgetElement artwork = string.IsNullOrWhiteSpace(selected.ArtworkPngBase64)
            ? UI.Icon(WidgetGlyph.Music, "media.artwork-placeholder",
                    $"No artwork available for {TrackTitle(selected)}")
                .Classes("media-artwork", "media-artwork-placeholder")
            : UI.InlinePngImage(
                    selected.ArtworkPngBase64,
                    "media.artwork",
                    $"Artwork for {TrackTitle(selected)}",
                    ImageFit.Cover)
                .Classes("media-artwork", "media-artwork-image");

        var details = new List<WidgetElement>
        {
            UI.Text(TrackTitle(selected), "media.track-title").Classes("media-track-title"),
            UI.Text(TrackDetail(selected), "media.track-artist").Classes("media-track-artist")
        };
        if (duration > 0)
            details.Add(UI.Row("media.timeline",
                    UI.Text(FormatTime(position), "media.position", "Current position").Classes("media-time"),
                    UI.Progress(position, duration, "media.progress", $"{FormatTime(position)} of {FormatTime(duration)}")
                        .Classes("media-progress"),
                    UI.Text(FormatTime(duration), "media.duration", "Duration").Classes("media-time", "is-duration"))
                .Classes("media-timeline"));
        var content = new List<WidgetElement> { header };
        if (sessions.Count > 1)
            content.Add(UI.HorizontalScroll("media.session-scroll", pills)
                .RememberChildFocus(selectedPill).Classes("media-session-list") with { ShowScrollbar = false });
        content.Add(UI.Row("media.now-playing", artwork,
                UI.Stack("media.track-details", details.ToArray()).Classes("media-track-details"))
            .Classes("media-now-playing"));
        content.Add(UI.Row("media.controls", previous, toggle, next).Classes("media-controls"));
        if (_toast.Current is { } notice) content.Add(notice);
        if (reconnectId is not null)
            content.Add(UI.Button(state == MediaSessionsViewState.PermissionDenied ? "Allow access" : "Try again", "media.retry", reconnectId)
                .Icon(WidgetGlyph.Refresh, "Reconnect live media updates")
                .FocusUp("media.play-toggle")
                .Classes("media-retry"));
        var root = UI.Stack("media.root", content.ToArray())
            .InputScope("media-sessions")
            .Classes("media-sessions-widget");
        if (selected.CanPrevious)
            root = root.Shortcut(
                ControllerButton.LeftBumper, "media.previous", label: "Previous track");
        if (toggleEnabled)
            root = root.Shortcut(ControllerButton.X, "media.toggle", label: "Play or pause");
        if (selected.CanNext)
            root = root.Shortcut(
                ControllerButton.RightBumper, "media.next", label: "Next track");

        var quickActions = new List<WidgetQuickAction>();
        if (selected.CanPrevious)
            quickActions.Add(new(
                ControllerButton.LeftBumper, "media.previous", "Previous track",
                DashboardMediaControl) { TrayOffer = Offer("previous") });
        if (toggleEnabled)
        {
            var offer = Offer("play-pause");
            quickActions.Add(new(ControllerButton.X, "media.toggle", toggleLabel, DashboardMediaControl)
            {
                TrayOffer = offer,
                DockSelected = offer is null ? null : selected.PlaybackStatus == WidgetMediaPlaybackStatus.Playing
            });
        }
        if (selected.CanNext)
            quickActions.Add(new(
                ControllerButton.RightBumper, "media.next", "Next track",
                DashboardMediaControl) { TrayOffer = Offer("next") });
        TrayActionOffer? Offer(string id)
        {
            var command = TrayCommand(id, selected);
            return pending is null && command is { } exact && Supports(selected, exact)
                ? new(id, selected.SessionId) { MediaCommand = new(selected.SessionId, exact.ToString()) } : null;
        }
        return new WidgetView(root, "media.play-toggle", QuickActions: quickActions,
            Surface: CompactSurface)
        {
            PinnedLayouts = [WidgetView.PinnedLayout("media.player", "Player",
                CompactSurface with { PreferredWidth = 420, MinimumHeight = 180 },
                UI.Stack("media.player.body", content.Where(item => item is not ToastElement).ToArray())
                    .InputScope("media-sessions").Classes("media-sessions-widget"), "media.play-toggle", "media-sessions")]
        }.WithUnavailableTrayActions(pending is null
                ? "The selected player does not support this control." : "Wait for the current playback command to finish.",
                "play-pause", "previous", "next");
    }

    private static WidgetMediaSessionCommand? TrayCommand(string id, WidgetMediaSession session) => id switch
        {
            "previous" => WidgetMediaSessionCommand.Previous, "next" => WidgetMediaSessionCommand.Next,
            "play-pause" when session.PlaybackStatus == WidgetMediaPlaybackStatus.Playing => WidgetMediaSessionCommand.Pause,
            "play-pause" => WidgetMediaSessionCommand.Play, _ => (WidgetMediaSessionCommand?)null
        };

    protected override async ValueTask<TrayActionResult> OnTrayActionAsync(TrayActionOffer offer, CancellationToken token)
    {
        var state = _model.Value;
        if (state.PendingCommand is not null || Selected(state) is not { } session || session.SessionId != offer.TargetKey ||
            TrayCommand(offer.Id, session) is not { } exact || !Supports(session, exact) ||
            offer.MediaCommand != new TrayMediaCommand(session.SessionId, exact.ToString()))
            return TrayActionResult.Unavailable("The selected media session changed or stopped supporting this control.");
        try
        {
            var generation = Interlocked.Read(ref _runGeneration);
            await HostServices.Media.ControlAsync(session.SessionId, exact, token).ConfigureAwait(false);
            // A background tray gesture authorizes one explicit operation, not a
            // session read. Some players also acknowledge without sending events.
            // Reflect that acknowledgement only while this exact observation is
            // current. A provider event or lifecycle transition takes precedence.
            if (exact is WidgetMediaSessionCommand.Play or WidgetMediaSessionCommand.Pause)
                _model.Update(current =>
                {
                    if (generation != Interlocked.Read(ref _runGeneration) || current.SnapshotRevision != state.SnapshotRevision ||
                        current.PendingCommand != null || Selected(current) != session) return current;
                    var projection = PrepareCommand(current, new(session.SessionId, exact, session.PlaybackStatus));
                    return projection.ShouldExecute ? current with { Sessions = projection.State.Sessions } : current;
                });
            return TrayActionResult.Success;
        }
        catch (WidgetCapabilityException error)
        {
            // A refused dock gesture is a normal command result. Propagating it
            // as a worker exception hides the provider's recovery route.
            return TrayActionResult.Unavailable(error.ErrorCode switch
            {
                "permission_denied" or "capability_revoked" or "consent_required" or "capability_not_granted" =>
                    "Allow playback control in Now Playing.",
                "lifecycle_denied" => "Open Now Playing to control this player.",
                "resource_not_found" => "That player closed. Choose another player.",
                "not_supported" => "The player no longer supports this action.",
                _ => "Couldn’t confirm playback. Open Now Playing to check."
            });
        }
        catch (WidgetCapabilityUnavailableException)
        {
            return TrayActionResult.Unavailable("Windows media controls are unavailable.");
        }
    }

    protected override ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        StartActiveRun();
        _progressLoop = RunPeriodicUpdatesWhileActiveAsync(
            TimeSpan.FromMilliseconds(250),
            _ =>
            {
                var selected = Selected(_model.Value);
                if (selected?.PlaybackStatus != WidgetMediaPlaybackStatus.Playing ||
                    selected.DurationMilliseconds <= 0) return ValueTask.CompletedTask;
                Invalidate();
                return ValueTask.CompletedTask;
            },
            invalidateAfterTick: false);
        return ValueTask.CompletedTask;
    }

    protected override ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        _progressLoop = null;
        _toast.Clear();
        return ClearSessionTile();
    }

    protected override ValueTask OnDestroyingAsync(CancellationToken shutdownToken)
    {
        _progressLoop = null;
        _toast.Clear();
        return ValueTask.CompletedTask;
    }

    protected override ValueTask OnLifecycleStateChangedAsync(
        WidgetLifecycleState previous,
        WidgetLifecycleState current,
        CancellationToken stateLifetime)
    {
        if (previous is WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive ||
            current is WidgetLifecycleState.Visible or WidgetLifecycleState.Interactive)
            Invalidate();
        return ValueTask.CompletedTask;
    }

    private readonly record struct TransportRequest(string SessionId, WidgetMediaSessionCommand Command,
        WidgetMediaPlaybackStatus Status);

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        // Selection and direction can change while a consent prompt is open.
        // Only the original request can cross that boundary.
        var selected = Selected(_model.Value);
        var command = action.ActionId switch
        {
            "media.previous" => WidgetMediaSessionCommand.Previous,
            "media.next" => WidgetMediaSessionCommand.Next,
            "media.toggle" => ResolveToggleCommand(selected),
            _ => (WidgetMediaSessionCommand?)null,
        };
        TransportRequest? request = command is { } operation && selected != null
            ? new(selected.SessionId, operation, selected.PlaybackStatus) : null;
        return WidgetRail.Widgets.WidgetPermissionAction.RunAsync(HostServices.Permissions, Operations, ActionPermissions(action),
            token => OnAuthorizedActionAsync(action, request, token), PermissionFeedback, cancellationToken);
    }

    private async ValueTask OnAuthorizedActionAsync(WidgetActionEvent action,
        TransportRequest? request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (action.ActionId == "media.retry")
        {
            if (IsActive) StartActiveRun();
            return;
        }
        if (action.ActionId == "media.follow")
        {
            _model.Update(state =>
            {
                var windows = state.Sessions.Where(item => item.WidgetPlayerId == null).ToArray();
                return state.Sessions.Count < 2 || windows.Length == 0 ? state : state with
                {
                    FollowWindows = !state.FollowWindows,
                    SelectedSessionId = state.FollowWindows ? state.SelectedSessionId : WindowsChoice(windows),
                    PendingCommand = null
                };
            });
            return;
        }
        if (action.ActionId == "media.select")
        {
            _model.Update(state =>
            {
                var selected = state.Sessions.FirstOrDefault(item => string.Equals(
                    SessionElementId(item.SessionId), action.SourceElementId,
                    StringComparison.Ordinal));
                return selected is null ? state : state with
                {
                    SelectedSessionId = selected.SessionId,
                    FollowWindows = false,
                    PendingCommand = null,
                    Status = $"Selected {selected.AppName}",
                };
            });
            return;
        }

        if (request is not { } issued) return;
        cancellationToken.ThrowIfCancellationRequested();
        var handle = _transportCommand.Run(issued);
        if (handle.Admission != WidgetOperationAdmission.Joined)
        {
            await handle.Completion.ConfigureAwait(false);
            if (IsActive && _model.Value.Feedback is { } message)
                _toast.Show(UI.Toast("Now Playing", message, ToastTone.Warning, "media.toast"));
        }
    }

    private WidgetCommandProjection<State, CommandExecution> PrepareCommand(
        State state,
        TransportRequest request)
    {
        var command = request.Command;
        var generation = Interlocked.Read(ref _runGeneration);
        var session = Selected(state);
        var execution = new CommandExecution(
            session,
            command,
            generation,
            state.SnapshotRevision);
        if (state.PendingCommand is not null)
            return new(state, execution, ShouldExecute: false);
        if (session == null || session.SessionId != request.SessionId ||
            command is WidgetMediaSessionCommand.Play or WidgetMediaSessionCommand.Pause or WidgetMediaSessionCommand.TogglePlayPause &&
                session.PlaybackStatus != request.Status || !Supports(session, command))
            return new(state with
            {
                Status = "That action is not available for this media session",
            }, execution, ShouldExecute: false);

        var sessions = state.Sessions;
        if (CanProjectToggle(session) && command is (WidgetMediaSessionCommand.Play or
            WidgetMediaSessionCommand.Pause or WidgetMediaSessionCommand.TogglePlayPause))
        {
            var projected = ProjectPosition(session);
            var targetStatus = command switch
            {
                WidgetMediaSessionCommand.Play => WidgetMediaPlaybackStatus.Playing,
                WidgetMediaSessionCommand.Pause => WidgetMediaPlaybackStatus.Paused,
                _ => session.PlaybackStatus == WidgetMediaPlaybackStatus.Playing
                    ? WidgetMediaPlaybackStatus.Paused
                    : WidgetMediaPlaybackStatus.Playing,
            };
            sessions = state.Sessions.Select(item => item.SessionId == session.SessionId
                ? item with
                {
                    PlaybackStatus = targetStatus,
                    PositionMilliseconds = projected,
                    CapturedAtUnixMilliseconds = _timeProvider.GetUtcNow()
                        .ToUnixTimeMilliseconds(),
                }
                : item).ToArray();
        }

        return new(state with
        {
            Sessions = sessions,
            PendingCommand = command,
            Feedback = null,
            Status = command switch
            {
                WidgetMediaSessionCommand.Previous => "Going to previous track…",
                WidgetMediaSessionCommand.Next => "Going to next track…",
                WidgetMediaSessionCommand.Pause => "Pausing…",
                _ => "Resuming playback…",
            },
        }, execution);
    }

    private State RollBackCommand(State state, State baseline, CommandExecution execution)
    {
        if (!IsCommandCurrent(state, execution)) return state;
        var sessions = state.Sessions;
        if (state.SnapshotRevision == execution.SnapshotRevision &&
            execution.Session is { } session &&
            baseline.Sessions.FirstOrDefault(item => item.SessionId == session.SessionId)
                is { } prior)
        {
            sessions = state.Sessions.Select(item => item.SessionId == session.SessionId
                ? prior
                : item).ToArray();
        }
        return state with
        {
            Sessions = sessions,
            PendingCommand = null,
            Status = baseline.Status,
        };
    }

    private State FailCommand(
        State state,
        State baseline,
        CommandExecution execution,
        WidgetCommandError error) =>
        !IsCommandCurrent(state, execution)
            ? state
            : RollBackCommand(state, baseline, execution) with
            {
                Status = error.Message,
                Feedback = error.Message,
            };

    private bool IsCommandCurrent(State state, CommandExecution execution) =>
        Interlocked.Read(ref _runGeneration) == execution.RunGeneration &&
        state.SnapshotRevision == execution.SnapshotRevision &&
        execution.Session is { } admitted &&
        string.Equals(Selected(state)?.SessionId, admitted.SessionId,
            StringComparison.Ordinal);

    private static WidgetCommandError MapCommandError(Exception exception)
    {
        var message = exception switch
        {
            WidgetCapabilityUnavailableException => "Media control service unavailable",
            WidgetCapabilityException capability => capability.ErrorCode switch
            {
                "permission_denied" or "capability_revoked" =>
                    "Media control permission is off",
                "lifecycle_denied" => "Enter the widget before controlling playback",
                "resource_not_found" => "That media session ended",
                "not_supported" => "That action is no longer supported",
                _ => "Windows rejected the media action",
            },
            _ => "Windows rejected the media action",
        };
        return new("media_command_failed", message);
    }

    private sealed record CommandExecution(
        WidgetMediaSession? Session,
        WidgetMediaSessionCommand Command,
        long RunGeneration,
        long SnapshotRevision);

    private WidgetOperationHandle StartActiveRun()
    {
        return Operations.RunSingleFlight(
            "media.reload",
            async context =>
            {
                var generation = context.Generation;
                Interlocked.Exchange(ref _runGeneration, generation);
                _model.Update(state => state with
                {
                    ReloadInFlight = true,
                    ViewState = state.Sessions.Count == 0
                        ? MediaSessionsViewState.Loading
                        : MediaSessionsViewState.Ready,
                    Status = state.Sessions.Count == 0
                        ? "Loading Windows media sessions…"
                        : "Refreshing current media…",
                    LiveUpdatesAvailable = false,
                });
                try
                {
                    await ObserveAsync(generation, context.CancellationToken)
                        .ConfigureAwait(false);
                }
                finally
                {
                    _model.Update(state =>
                        Interlocked.Read(ref _runGeneration) == generation &&
                        state.ReloadInFlight
                            ? state with { ReloadInFlight = false }
                            : state);
                }
            },
            WidgetOperationLifetime.Active);
    }

    private async Task ObserveAsync(long generation, CancellationToken cancellationToken)
    {
        IWidgetCapabilitySubscription<WidgetMediaSessionsChanged>? subscription = null;
        try
        {
            subscription = await HostServices.Media
                .OpenSubscriptionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception subscriptionError)
        {
            // A current-state read and the live event channel are independent
            // transports. A transient subscription failure must not suppress a
            // valid Windows snapshot that is already available to the widget.
            await LoadSnapshotWithoutLiveUpdatesAsync(
                    generation, subscriptionError, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (subscription is null) return;
        await using (subscription.ConfigureAwait(false))
        {
            var hasCurrentSnapshot = false;
            try
            {
                var sessions = await HostServices.Media.GetSessionsAsync(cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                Apply(sessions, generation, liveUpdatesAvailable: true);
                hasCurrentSnapshot = true;
                await foreach (var change in subscription.ReadAllAsync(cancellationToken)
                                   .WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Apply(change.Sessions, generation, liveUpdatesAvailable: true);
                }
                SetLiveUpdateFailure(
                    new WidgetCapabilityException("channel_closed", "Media service disconnected."),
                    generation,
                    FailureStage.SubscriptionRead);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception exception)
            {
                if (hasCurrentSnapshot)
                    SetLiveUpdateFailure(exception, generation, FailureStage.SubscriptionRead);
                else
                    SetLoadFailure(exception, generation, FailureStage.SnapshotRead);
            }
        }
    }

    private async Task LoadSnapshotWithoutLiveUpdatesAsync(
        long generation,
        Exception subscriptionError,
        CancellationToken cancellationToken)
    {
        try
        {
            var sessions = await HostServices.Media.GetSessionsAsync(cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            Apply(sessions, generation, liveUpdatesAvailable: false);
            SetLiveUpdateFailure(subscriptionError, generation, FailureStage.SubscriptionOpen);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception readError)
        {
            SetLoadFailure(readError, generation, FailureStage.SnapshotRead);
        }
    }

    private void Apply(
        IReadOnlyList<WidgetMediaSession>? incoming,
        long generation,
        bool liveUpdatesAvailable = true)
    {
        var normalized = Normalize(incoming);
        _model.Update(state =>
        {
            if (Interlocked.Read(ref _runGeneration) != generation) return state;
            // Use provider priority for selection, never to reorder existing tabs.
            var prior = Selected(state);
            var retained = prior == null ? null : normalized.FirstOrDefault(item => SamePlayer(item, prior));
            var windows = normalized.Where(item => item.WidgetPlayerId == null).ToArray();
            var preferred = normalized.FirstOrDefault(item => item.WidgetPlayerId != null &&
                item.PlaybackStatus == WidgetMediaPlaybackStatus.Playing);
            var follow = windows.Length > 0 && (retained == null ? preferred == null : state.FollowWindows);
            var selectedSessionId = follow ? WindowsChoice(windows) :
                retained?.SessionId ?? preferred?.SessionId ?? normalized.FirstOrDefault()?.SessionId;
            var byId = normalized.ToDictionary(PlayerIdentity, StringComparer.Ordinal);
            var ordered = new List<WidgetMediaSession>(normalized.Count);
            foreach (var old in state.Sessions)
                if (byId.Remove(PlayerIdentity(old), out var next)) ordered.Add(next);
            ordered.AddRange(normalized.Where(item => byId.ContainsKey(PlayerIdentity(item))));
            // Stable partition only. Never infer shared ownership from matching metadata.
            ordered = ordered.OrderBy(item => item.WidgetPlayerId == null).ToList();
            return state with
            {
                Sessions = ordered,
                SourceOrdinals = SourceOrdinals(state, ordered),
                FollowWindows = follow,
                Feedback = null,
                SnapshotRevision = state.SnapshotRevision + 1,
                LiveUpdatesAvailable = liveUpdatesAvailable,
                SelectedSessionId = selectedSessionId,
                PendingCommand = null,
                ReloadInFlight = false,
                ViewState = normalized.Count == 0
                    ? MediaSessionsViewState.Empty
                    : MediaSessionsViewState.Ready,
                Status = normalized.Count == 0 ? "No active Windows media sessions" :
                normalized.Count == 1 ? "1 active media session · live" :
                $"{normalized.Count} active media sessions · live",
            };
        });
    }

    // Number matching display labels across the whole player strip. Closing the first
    // anonymous tab must not silently give its label to a different player.
    private static Dictionary<string, int> SourceOrdinals(State previous, List<WidgetMediaSession> ordered)
    {
        var result = new Dictionary<string, int>(ordered.Count, StringComparer.Ordinal);
        foreach (var group in ordered.GroupBy(SourceName, StringComparer.OrdinalIgnoreCase))
        {
            var used = new HashSet<int>();
            foreach (var item in group)
            {
                var id = PlayerIdentity(item);
                if (previous.SourceOrdinals.TryGetValue(id, out var ordinal) && used.Add(ordinal))
                    result.Add(id, ordinal);
            }
            var available = 1;
            foreach (var item in group)
            {
                var id = PlayerIdentity(item);
                if (result.ContainsKey(id)) continue;
                while (!used.Add(available)) available++;
                result.Add(id, available);
            }
        }
        return result;
    }

    private static string PlayerIdentity(WidgetMediaSession session) =>
        session.WidgetPlayerId is { } player ? "widget:" + player : session.SessionId;

    private static bool SamePlayer(WidgetMediaSession current, WidgetMediaSession prior) =>
        prior.WidgetPlayerId != null ? prior.WidgetPlayerId == current.WidgetPlayerId : prior.SessionId == current.SessionId;

    private static string? WindowsChoice(IReadOnlyList<WidgetMediaSession> sessions) =>
        (sessions.FirstOrDefault(item => item.IsCurrent) ??
         sessions.FirstOrDefault(item => item.PlaybackStatus == WidgetMediaPlaybackStatus.Playing) ??
         sessions.FirstOrDefault())?.SessionId;

    // These are display fallbacks only. Never infer player identity from labels.
    private static string SourceName(WidgetMediaSession session) => session.AppName.ToLowerInvariant() switch
    {
        "msedgewebview2" or "msedgewebview2.exe" => "Browser audio",
        "app" or "media app" => "Media player",
        "overlayfrontend.winui" or "overlayfrontend.winui.exe" => "WidgetRail",
        _ => session.AppName,
    };

    private static string TrackTitle(WidgetMediaSession session) =>
        session.Title is "Unknown title" or "A site is playing media" ? SourceName(session) : session.Title;

    private static string TrackDetail(WidgetMediaSession session) =>
        session.Artist == "Unknown artist" ? session.PlaybackStatus.ToString() : session.Artist;

    private static IReadOnlyList<WidgetMediaSession> Normalize(
        IReadOnlyList<WidgetMediaSession>? incoming)
    {
        if (incoming is null) return [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<WidgetMediaSession>(Math.Min(incoming.Count, 32));
        foreach (var item in incoming.Take(32))
        {
            if (item is null || string.IsNullOrWhiteSpace(item.SessionId) ||
                !ids.Add(item.SessionId))
                throw new WidgetCapabilityException(
                    "invalid_backend_data", "Media session identity was invalid.");
            normalized.Add(NormalizeSession(item));
        }
        return normalized;
    }

    private static WidgetMediaSession NormalizeSession(WidgetMediaSession item)
    {
        var duration = Math.Clamp(item.DurationMilliseconds, 0,
            (long)TimeSpan.FromDays(7).TotalMilliseconds);
        return item with
        {
            AppName = Clean(item.AppName, "Media app"),
            Title = Clean(item.Title, "Unknown title"),
            Artist = Clean(item.Artist, "Unknown artist"),
            DurationMilliseconds = duration,
            PositionMilliseconds = Math.Clamp(item.PositionMilliseconds, 0, duration),
            PlaybackRate = double.IsFinite(item.PlaybackRate)
                ? Math.Clamp(item.PlaybackRate, 0, 16) : 1,
        };
    }

    private static string Clean(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var clean = new string(value.Trim().Where(character => !char.IsControl(character)).ToArray());
        return clean.Length switch { 0 => fallback, <= 160 => clean, _ => clean[..160] };
    }

    private long ProjectPosition(WidgetMediaSession session)
    {
        var position = session.PositionMilliseconds;
        if (session.PlaybackStatus == WidgetMediaPlaybackStatus.Playing &&
            session.CapturedAtUnixMilliseconds > 0)
        {
            var elapsed = Math.Max(0,
                _timeProvider.GetUtcNow().ToUnixTimeMilliseconds() - session.CapturedAtUnixMilliseconds);
            position += (long)Math.Round(elapsed * session.PlaybackRate);
        }
        return Math.Clamp(position, 0, Math.Max(0, session.DurationMilliseconds));
    }

    private static WidgetMediaSessionCommand? ResolveToggleCommand(WidgetMediaSession? session)
    {
        if (session is null) return null;
        var direction = TrayCommand("play-pause", session);
        if (direction is { } exact && Supports(session, exact)) return exact;
        return session.CanTogglePlayPause ? WidgetMediaSessionCommand.TogglePlayPause : null;
    }

    // A widget acknowledgement means queued, not observed. Inverting just the
    // status would leave the session advertising the wrong allowed direction.
    private static bool CanProjectToggle(WidgetMediaSession session) =>
        session.WidgetPlayerId == null && session.CanPlay && session.CanPause;

    private static bool CanToggle(WidgetMediaSession session) => ResolveToggleCommand(session) != null;

    private static bool Supports(WidgetMediaSession session, WidgetMediaSessionCommand command) =>
        command switch
        {
            WidgetMediaSessionCommand.Play => session.CanPlay,
            WidgetMediaSessionCommand.Pause => session.CanPause,
            WidgetMediaSessionCommand.TogglePlayPause => session.CanTogglePlayPause,
            WidgetMediaSessionCommand.Previous => session.CanPrevious,
            WidgetMediaSessionCommand.Next => session.CanNext,
            _ => false,
        };

    private static WidgetMediaSession? Selected(State state) =>
        state.Sessions.FirstOrDefault(item => string.Equals(
            item.SessionId, state.SelectedSessionId, StringComparison.Ordinal));

    private WidgetView RenderState(
        StackElement header,
        MediaSessionsViewState state,
        bool reloadInFlight)
    {
        var (title, help) = state switch
        {
            MediaSessionsViewState.Initial or MediaSessionsViewState.Loading =>
                ("Listening for media", "Widget and Windows players will appear automatically."),
            MediaSessionsViewState.Empty =>
                ("Nothing is playing", "Start playback in a widget or a Windows media app."),
            MediaSessionsViewState.PermissionDenied =>
                ("Media access is off", "Select Allow access to approve media access here."),
            MediaSessionsViewState.LifecycleDenied =>
                ("Media access paused", "Return to this widget to resume live media updates."),
            MediaSessionsViewState.ServiceUnavailable =>
                ("Windows media controls unavailable", "This Windows session did not expose GSMTC."),
            MediaSessionsViewState.ChannelClosed =>
                ("Media service disconnected", "Retry the trusted Windows media service."),
            _ => ("Media unavailable", "Try again; no app identity or process details were exposed."),
        };
        var retryLabel = reloadInFlight ? "Loading…"
            : state == MediaSessionsViewState.PermissionDenied ? "Allow access" : "Try again";
        var retry = UI.Button(retryLabel, "media.retry", "media.retry")
            .Icon(WidgetGlyph.Refresh, retryLabel)
            .Disabled(!IsActive || reloadInFlight)
            .Busy(reloadInFlight)
            .Classes("media-retry");
        var root = UI.Stack("media.root", header,
                UI.Stack("media.state",
                        UI.Icon(WidgetGlyph.Music, "media.state.icon", "Media")
                            .Classes("media-state-icon"),
                        UI.Text(title, "media.state.title", title).Classes("media-state-title"),
                        UI.Text(help, "media.state.help", help).Classes("media-state-help"),
                        retry)
                    .Classes("media-state-card"))
            .InputScope("media-sessions")
            .Classes("media-sessions-widget", "has-state");
        return new WidgetView(root, "media.retry", Surface: CompactSurface)
            .WithUnavailableTrayActions(state == MediaSessionsViewState.Empty ? help : title, "play-pause", "previous", "next");
    }

    private void SetLoadFailure(
        Exception exception,
        long generation,
        FailureStage stage)
    {
        var failure = ClassifyFailure(exception);
        _model.Update(current =>
        {
            if (Interlocked.Read(ref _runGeneration) != generation) return current;
            if (current.Sessions.Count != 0 && failure.State != MediaSessionsViewState.PermissionDenied)
                return current with
                {
                    ViewState = MediaSessionsViewState.Ready,
                    Status = FormatFailure(failure.RetainedStatus, stage, failure.Code),
                    PendingCommand = null,
                    LiveUpdatesAvailable = false,
                    ReloadInFlight = false,
                };
            return current with
            {
                ViewState = failure.State,
                Status = FormatFailure(failure.LoadStatus, stage, failure.Code),
                Sessions = [],
                SourceOrdinals = new(StringComparer.Ordinal),
                SelectedSessionId = null,
                PendingCommand = null,
                LiveUpdatesAvailable = false,
                ReloadInFlight = false,
            };
        });
    }

    private void SetLiveUpdateFailure(
        Exception exception,
        long generation,
        FailureStage stage)
    {
        var failure = ClassifyFailure(exception);
        if (failure.State == MediaSessionsViewState.PermissionDenied)
        {
            SetLoadFailure(exception, generation, stage);
            return;
        }
        _model.Update(state =>
        {
            if (Interlocked.Read(ref _runGeneration) != generation) return state;
            return state with
            {
                LiveUpdatesAvailable = false,
                Status = state.Sessions.Count == 0
                    ? FormatFailure(
                        "No active Windows media sessions · live updates unavailable",
                        stage,
                        failure.Code)
                    : FormatFailure(failure.RetainedStatus, stage, failure.Code),
            };
        });
    }

    private static FailureProjection ClassifyFailure(Exception exception)
    {
        if (exception is WidgetCapabilityUnavailableException)
            return new(
                MediaSessionsViewState.ServiceUnavailable,
                "capability_unavailable",
                "Media service unavailable",
                "Current media shown · live updates unavailable");
        if (exception is TimeoutException)
            return new(
                MediaSessionsViewState.ChannelClosed,
                "request_timeout",
                "Media request timed out",
                "Current media shown · refresh timed out");
        if (exception is OperationCanceledException)
            return new(
                MediaSessionsViewState.ChannelClosed,
                "request_canceled",
                "Media request was canceled",
                "Current media shown · refresh was canceled");
        if (exception is not WidgetCapabilityException capability)
            return new(
                MediaSessionsViewState.Error,
                "unexpected_failure",
                "Media sessions could not be loaded",
                "Current media shown · live updates unavailable");
        return capability.ErrorCode switch
        {
            "permission_denied" or "capability_revoked" or "consent_required" or "capability_not_granted" =>
                new(MediaSessionsViewState.PermissionDenied, capability.ErrorCode,
                    "Media access is off", "Current media shown · live update access is off"),
            "lifecycle_denied" => new(MediaSessionsViewState.LifecycleDenied,
                "lifecycle_denied", "Media access is paused",
                "Current media shown · live updates are paused"),
            "channel_closed" or "request_canceled" or "request_limit" =>
                new(MediaSessionsViewState.ChannelClosed, capability.ErrorCode,
                    "Media service disconnected",
                    "Current media shown · live updates disconnected"),
            "platform_unavailable" => new(MediaSessionsViewState.ServiceUnavailable,
                "platform_unavailable", "Windows media controls unavailable",
                "Current media shown · live updates unavailable"),
            "malformed_event" or "malformed_response" or "unsupported_protocol" or
                "protocol_violation" or "invalid_backend_data" or "response_too_large" =>
                new(MediaSessionsViewState.Error, capability.ErrorCode,
                    "Media response was invalid",
                    "Current media shown · live update response was invalid"),
            _ => new(MediaSessionsViewState.Error, "capability_failure",
                "Media sessions could not be loaded",
                "Current media shown · live updates unavailable"),
        };
    }

    private static string FormatFailure(
        string message,
        FailureStage stage,
        string code) =>
        $"{message} · {stage switch
        {
            FailureStage.SnapshotRead => "snapshot-read",
            FailureStage.SubscriptionOpen => "subscription-open",
            FailureStage.SubscriptionRead => "subscription-read",
            _ => "unknown-stage",
        }}/{code}";

    private static string SessionElementId(string opaqueId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(opaqueId));
        return "media.session." + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static string FormatTime(long milliseconds)
    {
        var seconds = Math.Max(0, milliseconds / 1000);
        return $"{seconds / 60}:{seconds % 60:00}";
    }
}
