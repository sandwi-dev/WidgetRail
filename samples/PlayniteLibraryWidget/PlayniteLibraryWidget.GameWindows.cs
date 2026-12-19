using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.PlayniteLibrary;

internal sealed record WindowAccessPrompt(string GameId, PlayniteWindowBinding Run, PlayniteLibraryRoute Route,
    string? Process, long? Started, CancellationToken RouteLifetime)
{
    internal string Key => "playnite.window." + Run.Session.ToString("N");
}

public sealed partial class PlayniteLibraryWidget
{
    private const string WindowAction = "playnite.window.";

    internal static IEnumerable<WidgetContextAction> GameWindowActions(PlayniteBridgeGame? game)
    {
        if (game?.GameWindow is not { } run) yield break;
        var key = WindowAction + run.Session.ToString("N");
        yield return new(key + ".choose", run.Remembered ? "Change game window…" : "Choose game window…");
        if (run.Remembered) yield return new(key + ".automatic", "Use automatic detection");
    }

    private PlayniteBridgeGame? WindowSource(PlayniteLibraryRoute route) =>
        route == PlayniteLibraryRoute.GameDetails ? _model.Value.DetailsExtras.Full?.Game :
        route == PlayniteLibraryRoute.Library && PlayingId(_model.Value) is { } id && !HiddenCards.HasFlag(PlayingCardKind.Details)
            ? playingDetails.GetSnapshot(id).Value?.Game : null;

    private bool CurrentWindowSource(WindowAccessPrompt target)
    {
        var state = _model.Value;
        return LifecycleState == WidgetLifecycleState.Interactive && !target.RouteLifetime.IsCancellationRequested &&
            target.Route == _navigation.Value.Route && state.RunningGames?.Contains(target.GameId) == true &&
            state.RunningProcesses?.GetValueOrDefault(target.GameId) == target.Process &&
            state.RunningSince?.GetValueOrDefault(target.GameId) == target.Started &&
            WindowSource(target.Route) is { } source && source.Id == target.GameId && source.GameWindow == target.Run;
    }

    private static WidgetModal WindowAccessDialog(WindowAccessPrompt target)
    {
        var key = target.Key;
        return new(key, "Choose a game window",
            UI.Stack(key + ".body",
                UI.Text("Playnite Library needs window switching access to let you choose the running game's window.", key + ".message"),
                UI.Row(key + ".actions",
                    UI.Button("Cancel", key + ".cancel", key + ".cancel"),
                    UI.Button("Allow window switching", key + ".allow", key + ".allow")).Classes("playnite-launch-actions")),
            key + ".allow", key + ".cancel") { StyleClass = "playnite-launch-confirm" };
    }

    private bool HandleGameWindow(string action, CancellationToken token)
    {
        var prompt = _model.Value.WindowAccess;
        if (prompt is not null && !CurrentWindowSource(prompt))
        {
            _model.Update(state => state with { WindowAccess = null });
            prompt = null;
        }
        if (prompt is not null && action == prompt.Key + ".cancel")
        {
            Operations.Cancel("playnite.window.selection");
            _model.Update(state => state with { WindowAccess = null });
            return true;
        }
        var allow = prompt is not null && action == prompt.Key + ".allow";
        if (prompt is not null && !allow) return true;
        if (!action.StartsWith(WindowAction, StringComparison.Ordinal)) return false;
        var navigation = _navigation.Value;
        var game = WindowSource(navigation.Route);
        if (game?.GameWindow is not { } run || !allow && !GameWindowActions(game).Any(item => item.ActionId == action))
            return true;

        var target = prompt ?? new WindowAccessPrompt(game.Id, run, navigation.Route,
            _model.Value.RunningProcesses?.GetValueOrDefault(game.Id), _model.Value.RunningSince?.GetValueOrDefault(game.Id),
            navigation.RouteCancellationToken);
        if (token.IsCancellationRequested || !CurrentWindowSource(target)) return true;
        Operations.RunSingleFlight("playnite.window.selection", async context =>
        {
            bool Current() => context.IsCurrent && CurrentWindowSource(target);
            if (Current())
                await ApplyGameWindowAsync(game.Id, game.Name, run, action == target.Key + ".automatic",
                    Current, context.CancellationToken, target, allow);
        }, WidgetOperationLifetime.State);
        return true;
    }

    private async Task<bool> ApplyGameWindowAsync(string gameId, string title, PlayniteWindowBinding run, bool automatic,
        Func<bool> current, CancellationToken token, WindowAccessPrompt? target = null, bool allow = false)
    {
        try
        {
            var permission = WidgetTaskSwitcherCapabilities.Switch.CapabilityId;
            var state = (await HostServices.Permissions.CheckAsync([permission], token)).Single().State;
            if (!current()) return false;
            if (state != WidgetPermissionState.Granted)
            {
                // Only an explicit user choice may reopen a denied window permission.
                var manual = target is not null && !automatic;
                var outcome = state == WidgetPermissionState.NotDecided || allow && state == WidgetPermissionState.Denied
                    ? await HostServices.Permissions.RequestAsync([permission], token) : WidgetPermissionOutcome.Unavailable;
                if (!current()) return false;
                if (outcome != WidgetPermissionOutcome.Granted)
                {
                    if (manual && state != WidgetPermissionState.Unavailable)
                        _model.Update(value => value with { WindowAccess = target });
                    else ShowActionToast(title, "Window switching is unavailable. Check Playnite Library permissions.", false);
                    return false;
                }
            }
            if (allow) _model.Update(value => value with { WindowAccess = null });
            if (!current()) return false;
            var caption = "Choose window for " + title;
            var match = automatic ? "automatic" : await HostServices.TaskSwitcher.ChooseWindowAsync(caption[..Math.Min(caption.Length, 120)], token);
            if (match == null || !current()) return false;
            if (!await _application.SetGameWindowAsync(gameId, run, match, token))
            {
                if (current()) ShowActionToast(title, "That game or window is no longer available. Choose the window again.", false);
                return false;
            }
            lock (_gate)
            {
                var details = _model.Value.DetailsExtras.Full;
                if (details?.Game is { } game && game.Id == gameId && game.GameWindow == run)
                    _model.Update(model => model with { DetailsExtras = model.DetailsExtras with
                    { Full = details with { Game = game with { GameWindow = run with { Remembered = !automatic } } } } });
            }
            playingDetails.Reset(invalidate: false);
            LoadPlaying();
            Invalidate();
            return true;
        }
        catch (Exception error) when (error is WidgetCapabilityException or WidgetCapabilityUnavailableException or
            PlayniteBridgeTransportException or PlayniteBridgeDataException)
        {
            if (current()) ShowActionToast(title, "Couldn’t update the game window. Check the Playnite connection and try again.", false);
            return false;
        }
    }
}
