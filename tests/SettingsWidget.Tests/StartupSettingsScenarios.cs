using System.Text.Json;
using WidgetRail.FirstPartyWidgets.Settings;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetProtocol;
using WidgetRail.WidgetSdk;

internal static class StartupSettingsScenarios
{
    public static async Task Run()
    {
        var service = new Startup();
        var widget = new SettingsWidget(startup: service);
        await widget.OnActionAsync(new WidgetActionEvent("open.overlay", "category.overlay"));
        var view = widget.Render();
        if (view.InitialFocusId != "overlay.home-widget") throw new Exception("Startup took initial focus.");
        var json = JsonSerializer.Serialize(view.CreateSnapshot("settings", 1));
        if (!json.Contains("Start WidgetRail when I sign in") || !json.Contains("Status")) throw new Exception("Startup control or status missing.");
        foreach (var mode in new[] { StartupMode.Early, StartupMode.Standard, StartupMode.Off })
        {
            var option = mode.ToString().ToLowerInvariant();
            if (!json.Contains("startup." + option)) throw new Exception("Missing mode " + option);
            await widget.OnActionAsync(new WidgetActionEvent("startup." + option, "overlay.startup"));
            if (service.Status.Mode != mode) throw new Exception("Wrong Windows startup mode");
        }
        service.Status = new(StartupMode.Early, false, "Access unavailable");
        await widget.OnActionAsync(new WidgetActionEvent("startup.off", "wrong-owner"));
        if (service.Writes != 3) throw new Exception("Wrong owner mutated startup.");
        await widget.OnActionAsync(new WidgetActionEvent("back", "test"));
        if (widget.CurrentPage != SettingsPage.Root) throw new Exception("Startup page trapped Back.");
    }
    private sealed class Startup : IStartupRegistration
    {
        public StartupRegistrationStatus Status = new(StartupMode.Off, true, "Off");
        public int Writes;
        public StartupRegistrationStatus Read() => Status;
        public StartupRegistrationStatus SetMode(StartupMode mode)
        { Writes++; return Status = new(mode, true, mode.ToString()); }
    }
}
