using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

namespace WidgetRail.Samples.PlayniteLibrary;

public sealed partial class PlayniteLibraryWidget
{
    internal const string SettingsOpen = "playnite.settings.open";
    private const string CheckIntegrations = "playnite.settings.check";

    private const string ShowTrailers = "playnite.settings.trailers";
    private const string AutoplayTrailers = "playnite.settings.autoplay";

    private async ValueTask<bool> HandleTrailerPreferenceAsync(string action, CancellationToken token)
    {
        if (action is not (ShowTrailers + ".on" or ShowTrailers + ".off" or AutoplayTrailers + ".on" or AutoplayTrailers + ".off"))
            return false;
        var route = _navigation.Value;
        if (route.Route != PlayniteLibraryRoute.Settings || LifecycleState != WidgetLifecycleState.Interactive) return true;
        var saved = await SaveStateAsync(state => action switch
        {
            ShowTrailers + ".on" => PlayniteLibraryStateMutation.Apply(state with { HideTrailers = false }),
            ShowTrailers + ".off" => PlayniteLibraryStateMutation.Apply(state with { HideTrailers = true }),
            _ when state.HideTrailers => PlayniteLibraryStateMutation.Reject(state),
            _ => PlayniteLibraryStateMutation.Apply(state with { DisableTrailerAutoplay = action == AutoplayTrailers + ".off" }),
        }, token);
        if (!saved.Saved && !route.RouteCancellationToken.IsCancellationRequested)
            ShowActionToast("Game trailers", "Could not save this change. Try again.", false);
        Invalidate();
        return true;
    }

    private WidgetView RenderSettings(WidgetNavigationSnapshot<PlayniteLibraryRoute> navigation, PlayniteLibraryRenderState state)
    {
        const string id = "playnite.settings";
        var setup = state.Setup;
        var switches = PlayingCardSwitches();
        var connectionStatus = setup.Connected ? "Connected" : setup.Plan?.Title ?? setup.Message ?? "Connection unavailable";
        var body = UI.VerticalScroll(id + ".content",
            UI.SectionHeader("Currently Playing cards", id + ".cards.title", description: "Show these cards when their content is available."),
            UI.ResponsiveGrid(id + ".cards", 220, 2, switches).Classes("playing-card-switches"),
            NextActivityCountSetting(),
            UI.Button("Allow Discord activity", DiscordPermissionAction, id + ".discord-access"),
            UI.SectionHeader("Game Details", id + ".details.title"),
            UI.Switch("Show trailers", !_organization.HideTrailers,
                ShowTrailers + (_organization.HideTrailers ? ".on" : ".off"), ShowTrailers),
            UI.Switch("Autoplay trailers", !_organization.DisableTrailerAutoplay && !_organization.HideTrailers,
                AutoplayTrailers + (_organization.DisableTrailerAutoplay ? ".on" : ".off"), AutoplayTrailers, _organization.HideTrailers),
            UI.SectionHeader("Playnite integrations", id + ".integrations.title"),
            UI.Row(id + ".bridge", UI.Text("WidgetRail for Playnite", id + ".bridge.name").Classes("playnite-library-setup-stage"),
                UI.Text(connectionStatus, id + ".bridge.status").Classes("playnite-library-setup-hint")).Classes("playnite-settings-heading"),
            UI.Button("Connection settings", PlayniteOpenActionId, id + ".connection").Disabled(setup.Busy),
            Addon(PlayniteOptionalAddon.Achievements, "Playnite Achievements", "Achievement progress, unlocks and tracked goals.", id + ".achievements"),
            Addon(PlayniteOptionalAddon.GameActivity, "GameActivity", "Play sessions, playtime charts and session highlights.", id + ".sessions"),
            UI.Button("Check again", CheckIntegrations, id + ".check").Disabled(setup.Busy || _setupService is null))
            .Classes("playnite-library-playnite-content");
        var root = UI.Stack(id,
            UI.Stack(id + ".shell", UI.Row(id + ".header",
                UI.Text("Playnite settings", id + ".title").Classes("playnite-library-title"),
                UI.Button("Back", navigation.BackActionId!, id + ".back")).Classes("playnite-library-playnite-header"),
                body).Classes("playnite-library-playnite-shell")).Classes("playnite-library-playnite");
        var content = state.ActionFeedback is { Succeeded: false } feedback && feedback.ScopeId == navigation.InputScopeId
            ? root with { Children = [.. root.Children, UI.Toast(feedback.Title, feedback.Message, ToastTone.Warning, id + ".feedback")] }
            : root;
        var scoped = _navigation.Scope(navigation, content);
        return new(scoped, ResolveInitialFocus(scoped, navigation.InitialFocusId, switches[0].Id, navigation.InputScopeId, false),
            ActiveInputScopeId: navigation.InputScopeId, Surface: new WidgetSurfaceHints
            { Mode = WidgetSurfaceMode.Standard, WidthMode = WidgetSurfaceAxisMode.FillAvailable,
                HeightMode = WidgetSurfaceAxisMode.FillAvailable, Appearance = WidgetSurfaceAppearance.Transparent });

        WidgetElement Addon(PlayniteOptionalAddon addon, string name, string description, string key)
        {
            var status = !setup.Connected || setup.Plan is not { } plan || plan.UncheckedAddons.HasFlag(addon)
                ? "Status unavailable" : plan.MissingAddons.HasFlag(addon) ? "Missing" : "Installed";
            var rows = new List<WidgetElement>
            {
                UI.Row(key + ".heading", UI.Text(name, key + ".name").Classes("playnite-library-setup-stage"),
                    UI.Text(status, key + ".status").Classes("playnite-library-setup-hint")).Classes("playnite-settings-heading"),
                UI.Text(description, key + ".description").Classes("playnite-library-details-copy"),
            };
            if (MissingAddon(setup, addon, key + ".installer") is { } installer) rows.Add(installer);
            return UI.Stack(key + ".section", rows.ToArray()).Classes("playnite-settings-integration");
        }
    }
}
