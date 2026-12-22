using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.PlatformBroker;
using WidgetRail.OverlayFrontend.WinUI.Presentation;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private bool ShowingSampleTrack() =>
        surface is not null &&
        FindIntroductionTarget(surface, "media.track-title") is TextBlock { Text: "After the Rain" } &&
        FindIntroductionTarget(surface, "media.track-artist") is TextBlock { Text: "Midnight Orchestra" } &&
        FindIntroductionTarget(surface, "media.source") is TextBlock { Text: "Google Chrome" or "Microsoft Edge" } &&
        FindIntroductionTarget(surface, "media.artwork") is { IsLoaded: true } &&
        FindIntroductionTarget(surface, "media.session-scroll") is null &&
        FindIntroductionTarget(surface, "media.follow") is null;

    // Capture only the isolated widget presenter. Never take pixels from
    // desktop windows or from a user profile behind its acrylic material.
    private async Task SaveGalleryImageAsync(string path)
    {
        _ = ControllerTestProfile(path);
        var presenter = surface ?? throw new InvalidOperationException("No widget");
        var panel = (Panel)presenter.Content;
        var original = panel.Background;
        try
        {
            var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
            panel.Background = ShellChromePalette.Brush(palette.Surface with { A = 255 });
            await Task.Delay(550);
            if (presenter != surface || !presenter.IsLoaded || switching || RecoveryVisible)
                throw new InvalidOperationException("Unstable gallery capture");
            if (activeWidget == "widgetrail.firstparty.media-sessions" && !ShowingSampleTrack())
                throw new InvalidOperationException("Expected the single local sample player.");
            await CaptureSettingsListAsync(presenter, path + ".png");
        }
        finally { panel.Background = original; }
    }

    internal void EnableGalleryImageValidation(string path)
    {
        _ = ControllerTestProfile(path);
        var id = FrontendArguments.Value(Environment.GetCommandLineArgs(), "--gallery-widget");
        if (id is not ("widgetrail.firstparty.games-apps" or "widgetrail.firstparty.audio-mixer" or "power" or "controller-mapper" or "performance-monitor" or "marketplace" or
                       "widgetrail.firstparty.media-sessions" or "task-switcher" or "widgetrail.samples.media-player" or "widgetrail.samples.display-profiles" or
                       "widgetrail.firstparty.network-controls" or "widgetrail.samples.poe2-companion" or "widgetrail.samples.poe1-companion"))
            throw new InvalidOperationException("Unsupported gallery fixture");
        var started = false;
        Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            string? error = null;
            try
            {
                if (startup is not null) await startup;
                var target = id == "task-switcher" ? "settings" : id;
                await SelectAsync(target, true);
                var until = Environment.TickCount64 + 15000;
                while (switching || activeWidget != target || surface?.CurrentBinding is null || !MainFocusEnabled)
                {
                    if (Environment.TickCount64 > until || RecoveryVisible) throw new TimeoutException(id);
                    await Task.Delay(80);
                }
                Browser.BrowserSurface? treePreview = null;
                if (id is "widgetrail.samples.poe1-companion" or "widgetrail.samples.poe2-companion")
                {
                    var profile = Path.GetFullPath(options.SettingsRoot);
                    var game = id == "widgetrail.samples.poe1-companion" ? 1 : 2;
                    if (!string.Equals(Environment.GetEnvironmentVariable($"WIDGETRAIL_POB{game}_DATA"),
                        Path.Combine(profile, $"pob{game}"), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Expected a disposable planning build");
                    var entry = game == 1 ? "pob.skill.name" : Environment.GetCommandLineArgs().Contains("--gallery-items")
                        ? "pob.item-manage" : "pob.stat.CombinedDPS";
                    await WebAppUntil(() => surface is not null &&
                        FindIntroductionTarget(surface, entry) is { IsLoaded:true });
                    if (game == 1 && Environment.GetCommandLineArgs().Contains("--gallery-tree"))
                    {
                        var tree = FindControl<Button>(surface!, "Widget.pob.tab.1")!;
                        var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(tree);
                        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(
                            Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
                        await WebAppUntil(() => FindSlot(surface)?.Surface is { IsReady:true, IsNavigationInProgress:false });
                        var browser = FindSlot(surface)!.Surface!;
                        browser.SetPresentation(true, true);
                        browser.Enter();
                        await WebAppUntilScript(browser, "document.querySelectorAll('.node').length>0");
                        await browser.EvaluateFixtureAsync("document.getElementById('in').click();document.getElementById('in').click();");
                        await browser.HoverTreeNodeForValidationAsync();
                        await WebAppUntilScript(browser, "!document.getElementById('tooltip').hidden && document.getElementById('tooltip-name').textContent.length>0");
                        treePreview = browser;
                    }
                }
                if (id == "widgetrail.firstparty.games-apps")
                {
                    if (!File.Exists(Path.Combine(options.InstallationRoot, "runtime", "Bridge", "catalogue-native-fixture.json")) ||
                        !File.Exists(Path.Combine(options.SettingsRoot, "example-games.json")))
                        throw new InvalidOperationException("Expected an isolated game catalogue.");
                    await WebAppUntil(() => surface is not null && FindIntroductionTarget(surface, "games.refresh-catalog")
                        is Control { IsLoaded: true, IsEnabled: true });
                    await Task.Delay(1000);
                }
                if (id == "widgetrail.firstparty.audio-mixer")
                {
                    if (!File.Exists(Path.Combine(options.InstallationRoot, "runtime", "Bridge", "catalogue-native-fixture.json")))
                        throw new InvalidOperationException("The mixer screenshot requires simulated applications and devices.");
                    await WebAppUntil(() => surface is not null &&
                        FindIntroductionTarget(surface, "audio.sessions.count") is TextBlock { Text: "2 apps" });
                }
                if (id == "widgetrail.firstparty.media-sessions")
                    await WebAppUntil(ShowingSampleTrack);
                if (id == "widgetrail.samples.display-profiles")
                    await WebAppUntil(() => surface is not null &&
                        FindIntroductionTarget(surface, "display.profiles") is ScrollViewer { IsLoaded:true });
                if (id == "widgetrail.firstparty.network-controls")
                {
                    await WebAppUntil(() => surface is not null &&
                        FindIntroductionTarget(surface, "network.connection.title") is TextBlock { IsLoaded:true });
                    // No connection identifiers, nearby networks or paired devices.
                    if (FindIntroductionTarget(surface!, "network.connection.title") is not TextBlock { Text:"Wired connection" } ||
                        FindIntroductionTarget(surface!, "network.wifi.state.title") is not TextBlock { Text:"Ready to scan" })
                        throw new InvalidOperationException("Requires anonymous wired status before scanning");
                }
                if (treePreview is not null)
                {
                    // RenderTargetBitmap omits the composed web layer. Save the
                    // actual packaged tree viewport alone, without desktop pixels.
                    await Task.Delay(550);
                    if (FindSlot(surface)?.Surface != treePreview || switching || RecoveryVisible)
                        throw new InvalidOperationException("Tree viewport changed during capture");
                    using var png = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                    await ((WebView2)treePreview.CompositionRoot).CoreWebView2.CapturePreviewAsync(
                        Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, png);
                    png.Seek(0);
                    using var input = png.AsStreamForRead();
                    await using var output = File.Create(path + ".png");
                    await input.CopyToAsync(output);
                }
                else if (id == "task-switcher")
                    await CaptureTaskPanelAsync(path);
                else
                    await SaveGalleryImageAsync(path);
            }
            catch (Exception ex) { error = ex.ToString(); }
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { passed = error == null, id, error }));
        };
    }

    private async Task CaptureTaskPanelAsync(string path)
    {
        // Use synthetic app names, no HWNDs, thumbnails or activation handlers.
        using var panel = new ShellUtilityPanel { Width = 440 };
        var palette = ShellChromePalette.Resolve(ShellPalette, Appearance);
        panel.Configure("Task Switcher", "Refresh", iconCommand: true);
        panel.Apply(palette, PreviewFrameStyle.Resolve(ShellPalette, palette, Appearance), Appearance.TextScale, 660);
        TaskWindowSummary[] windows = [new("1", "Playnite", "Playnite", false),
            new("2", "File Explorer", "Captures", false), new("3", "Notepad", "Game notes", true)];
        panel.SetCount(windows.Length);
        panel.SetStatus("");
        panel.Update((ShellUtilityEntry[])[SystemTaskViewEntry(), GameKeyboardEntry(),
            .. windows.Select(w => new ShellUtilityEntry(w.WindowId, w.Title, w,
                () => new ShellTaskWindowRow(w), DismissLabel: "Close"))]);
        panel.VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center;
        ShellOverlayLayer.Children.Add(panel);
        try
        {
            await Task.Delay(450);
            await CaptureSettingsListAsync(panel, path + ".png");
        }
        finally { ShellOverlayLayer.Children.Remove(panel); }
    }
}
