using WidgetRail.WidgetRuntime;
using WidgetRail.WidgetSdk;

if (args is ["--native-player", ..])
{
    if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ||
        System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault) return 2;
    return await WidgetApplicationBootstrap.RunAsync(args[1..], () => new NativePlayerWidget());
}

return await WidgetApplicationBootstrap.RunAsync(args, () => new BetaWidget());

file sealed class BetaWidget : Widget
{
    public override WidgetView Render() => new(UI.Stack("beta-root",
        UI.Text("Independent beta application", "beta-title", "Fixture title"),
        UI.Text($"os={Environment.OSVersion.Platform};user={Environment.UserInteractive}",
            "beta-result", "Operating system result")));
}
