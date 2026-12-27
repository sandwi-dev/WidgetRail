using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.FirstPartyWidgets.Power;

public sealed partial class PowerWidget : Widget
{
    private readonly object _gate = new();
    private readonly WidgetToastSlot _toast;
    private WidgetPowerAvailability _availability = new(false, false, false);
    private enum ReadFailure { None, Access, Unsupported, Transient }
    private ReadFailure _readFailure;
    private bool _loaded;
    private bool _busy;
    private long _generation;
    private string? _pending;
    private string? _focus = "power.sleep";

    public PowerWidget() => _toast = CreateToastSlot();

    protected override async ValueTask OnActivatedAsync(CancellationToken activeLifetime)
    {
        long generation;
        lock (_gate)
        {
            generation = ++_generation; _pending = null; _focus = "power.sleep";
            _loaded = false; _readFailure = ReadFailure.None;
        }
        await LoadAsync(generation, activeLifetime).ConfigureAwait(false);
    }

    protected override ValueTask OnDeactivatedAsync(CancellationToken transitionToken)
    {
        lock (_gate) { ++_generation; _pending = null; _toast.Clear(); }
        return ValueTask.CompletedTask;
    }

    private async ValueTask LoadAsync(long generation, CancellationToken token)
    {
        try
        {
            var availability = await HostServices.Power.GetAvailabilityAsync(token).ConfigureAwait(false);
            lock (_gate)
            {
                if (generation != _generation || token.IsCancellationRequested) return;
                if (_readFailure != ReadFailure.None) _toast.Clear();
                _readFailure = ReadFailure.None;
                _availability = availability;
                _focus = availability.CanSleep ? "power.sleep" :
                    availability.CanRestart ? "power.restart" : availability.CanShutDown ? "power.shutdown" : null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lock (_gate) if (generation == _generation)
            {
                _availability = new(false, false, false);
                _readFailure = (error as WidgetCapabilityException)?.ErrorCode switch
                {
                    "permission_denied" or "capability_revoked" => ReadFailure.Access,
                    "capability_not_declared" or "unsupported_capability" => ReadFailure.Unsupported,
                    _ => ReadFailure.Transient,
                };
                _focus = "power.check";
                _toast.Clear();
            }
        }
        finally
        {
            lock (_gate) if (generation == _generation) _loaded = true;
            Invalidate();
        }
    }

    public override ValueTask OnActionAsync(WidgetActionEvent action, CancellationToken cancellationToken = default)
    {
        long generation;
        lock (_gate)
        {
            if (!IsActive || _busy || !_loaded ||
                (action.ActionId == "check" && _pending is not null) ||
                (action.ActionId == "sleep" && (_pending is not null || !_availability.CanSleep)) ||
                (action.ActionId.StartsWith("confirm.", StringComparison.Ordinal) &&
                    (_pending is null || action.ActionId != "confirm." + _pending)))
                return ValueTask.CompletedTask;
            generation = _generation;
        }
        return RunPermissionActionAsync(ActionPermissions(action),
            token => OnAuthorizedActionAsync(action, generation, token), issue => PermissionFeedback(generation, issue.DefaultMessage()), cancellationToken,
            isCurrent: () => { lock (_gate) return _generation == generation && !_busy && _loaded; });
    }

    private async ValueTask OnAuthorizedActionAsync(WidgetActionEvent action, long generation, CancellationToken cancellationToken)
    {
        string? command = null;
        lock (_gate)
        {
            if (_busy || !_loaded || !IsActive || generation != _generation || cancellationToken.IsCancellationRequested) return;
            if (action.ActionId == "cancel" && _pending is not null)
            {
                _focus = "power." + _pending; _pending = null;
            }
            else if (_pending is not null && action.ActionId == "confirm." + _pending && Available(_pending))
            {
                command = _pending; _pending = null; _focus = "power." + command; _busy = true;
            }
            else if (_pending is null && action.ActionId == "sleep" && _availability.CanSleep)
            {
                command = "sleep"; _busy = true;
            }
            else if (_pending is null && action.ActionId == "check") _busy = true;
            else return;
        }
        Invalidate();
        if (command is null && action.ActionId != "check") return;
        try
        {
            if (command == "shutdown") await HostServices.Power.ShutDownAsync(cancellationToken).ConfigureAwait(false);
            else if (command == "restart") await HostServices.Power.RestartAsync(cancellationToken).ConfigureAwait(false);
            else if (command == "sleep") await HostServices.Power.SleepAsync(cancellationToken).ConfigureAwait(false);
            else await LoadAsync(generation, cancellationToken).ConfigureAwait(false);
            lock (_gate) if (generation == _generation && command is "shutdown" or "restart")
                ShowToastLocked("Request sent to Windows. An open app may ask you to save your work.", ToastTone.Info);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lock (_gate) if (generation == _generation) ShowToastLocked(FriendlyError(error), ToastTone.Danger);
        }
        finally
        {
            // A power command can outlive a visibility change. Keep it single-flight
            // across reactivation until Windows returns.
            lock (_gate) _busy = false;
            Invalidate();
        }
    }

    private bool Available(string command) => command switch
    {
        "shutdown" => _availability.CanShutDown, "restart" => _availability.CanRestart,
        "sleep" => _availability.CanSleep, _ => false,
    };

    private void ShowToastLocked(string text, ToastTone tone)
    {
        _toast.Show(UI.Toast("Power", text, tone, "power.toast"));
    }

    private static string FriendlyError(Exception error) => (error as WidgetCapabilityException)?.ErrorCode switch
    {
        "permission_denied" or "capability_revoked" => "Allow PC power control in this widget's permissions in Settings, then try again.",
        "power_denied" => "Windows isn't allowing this power option. Try it from the Windows Start menu.",
        "power_unavailable" => "This power option isn't available on your PC right now.",
        "power_busy" => "A power request is already in progress. Please wait.",
        _ => "Windows couldn't complete the request. Try again or use the Windows Start menu.",
    };

    public override WidgetView Render()
    {
        lock (_gate)
        {
            var children = new List<WidgetElement>
            {
                UI.Text("Power", "power.title").Classes("power-title"),
                UI.Text(_pending is null ? "Sleep, restart or shut down your PC." : "Save your work before continuing.", "power.subtitle").Classes("power-subtitle"),
            };
            string scope;
            var checkLabel = _readFailure switch
            {
                ReadFailure.Access => "Allow access",
                ReadFailure.None => "Refresh",
                _ => "Try again",
            };
            if (_pending is not null)
            {
                var restart = _pending == "restart";
                children.Add(UI.Text(restart ? "Restart your PC?" : "Shut down your PC?", "power.question").Classes("power-question"));
                children.Add(UI.Text(restart ? "Closes your apps and starts Windows again." :
                    "Closes your apps and turns off your PC.", "power.explanation").Classes("power-help"));
                children.Add(UI.Row("power.confirmation",
                    UI.Button("Cancel", "cancel", "power.cancel").FocusRight("power.confirm").Classes("power-cancel"),
                    UI.Button(restart ? "Restart PC" : "Shut down PC", "confirm." + _pending, "power.confirm")
                        .FocusLeft("power.cancel").Classes("power-confirm")).Classes("power-actions"));
                scope = "power.confirm." + _pending;
            }
            else if (_readFailure != ReadFailure.None)
            {
                var help = _readFailure switch
                {
                    ReadFailure.Access => "Allow Power to check which options are available on this PC.",
                    ReadFailure.Unsupported => "This version of Power or WidgetRail doesn't support checking power options. Check for updates.",
                    _ => "Power couldn't check which options are available on this PC.",
                };
                children.Add(UI.Text(help, "power.help").Classes("power-help"));
                children.Add(UI.Button(checkLabel, "check", "power.check")
                    .Busy(_busy || PermissionRequestPending));
                scope = "power";
            }
            else
            {
                children.Add(UI.Row("power.options",
                    Option("Sleep", "Keep your apps open", "sleep", WidgetGlyph.Pause),
                    Option("Restart", "Start Windows again", "restart", WidgetGlyph.Refresh, BeginRestart),
                    Option("Shut down", "Turn off your PC", "shutdown", WidgetGlyph.Settings, BeginShutdown)).Classes("power-options"));
                children.Add(UI.Text(!_loaded ? "Checking power options..." : _busy ? "Waiting for Windows..." :
                    !_availability.CanSleep && !_availability.CanRestart && !_availability.CanShutDown ? "Windows power options are unavailable. Refresh to check again." :
                    !_availability.CanSleep ? "Sleep isn't available on this PC right now." :
                    "Shut down and Restart will ask you to confirm.", "power.help").Classes("power-help"));
                scope = "power";
            }
            if (_toast.Current is { } toast) children.Add(toast);
            var root = UI.Stack("power.root", children.ToArray()).InputScope(scope).Classes("power-widget");
            if (_pending is not null) root = root.Shortcut(ControllerButton.B, "cancel");
            else root = root.Shortcut(ControllerButton.Y, "check", label: checkLabel);
            return new(root.TransitionContent("power.pages", scope, _pending is null ? 0 : 1), _focus, Surface: new WidgetSurfaceHints
            {
                Mode = WidgetSurfaceMode.Standard, PreferredWidth = 680, PreferredHeight = 380,
                Appearance = WidgetSurfaceAppearance.DesktopAcrylic,
                MinimumWidth = 540, MinimumHeight = 380,
            });
        }
    }

    private void BeginRestart() => BeginConfirmation("restart");
    private void BeginShutdown() => BeginConfirmation("shutdown");

    // These buttons can only open a confirmation. The separate confirm
    // action still checks generation, exact intent and broker permission.
    private void BeginConfirmation(string operation)
    {
        lock (_gate)
        {
            if (!IsActive || _busy || !_loaded || _pending != null || !Available(operation)) return;
            _pending = operation;
            _focus = "power.cancel";
            _toast.Clear();
        }
        Invalidate();
    }

    private ActionSurfaceElement Option(string title, string hint, string action, WidgetGlyph fallback, Action? open = null)
    {
        var id = "power." + action;
        WidgetElement[] contents =
        [
            UI.Icon(WidgetIcon.PackageSvg(id, WidgetPackageIconColorMode.ThemeTint, fallback),
                id + ".icon", title).Classes("power-icon"),
            UI.Text(title, id + ".title").Classes("power-option-title"),
            UI.Text(hint, id + ".hint").Classes("power-option-hint")
        ];
        var option = open is null
            ? UI.ActionSurface(action, id, title + " PC", ActionSurfaceOrientation.Vertical, contents)
            : UI.ActionSurface(open, id, title + " PC", ActionSurfaceOrientation.Vertical, contents);
        return option.Disabled(!_loaded || !Available(action)).Busy(_busy).Classes("power-option");
    }
}
