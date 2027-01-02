using System.Text.Json.Nodes;
using WidgetRail.PlatformSettings;

namespace WidgetRail.OverlayFrontend.WinUI
{
    public sealed partial class MainWindow
    {
        private async Task ValidateHiddenStartupAsync(string resultPath)
        {
            var checks = new JsonArray();
            var result = new JsonObject { ["pid"] = Environment.ProcessId, ["checks"] = checks };
            void Check(bool passed, string description)
            {
                if (!passed) throw new InvalidOperationException(description);
                checks.Add(description);
            }
            try
            {
                await Task.Delay(500);
                var page = (Shell.OverlayShellPage)RootFrame.Content;
                Check(startHidden && !AppWindow.IsVisible && desktopBackdrop?.IsVisible != true,
                    "Hidden startup leaves both native windows hidden");
                Check(page.NativeStartupIsIdle, "Hidden loaded tree does not start Bridge, widgets or automatic update checks");
                if (hiddenStartupShortcut is null)
                    Check(input is not null && !input.IsActive, "Guide adapter exists without visible navigation polling");
                else
                    Check(input is null, "Opening shortcut works independently of controller polling");
                await ToggleAsync(show: true);
                await page.WaitForNativeStartupAsync().WaitAsync(TimeSpan.FromSeconds(45));
                Check(AppWindow.IsVisible && (input?.IsActive ?? hiddenStartupShortcut is not null), "First show activates the window and any navigation owner");
                Check(page.NativeStartupHasContent, "First show starts and commits the real initial widget");
                var identity = page.NativeStartupIdentity;
                await ToggleAsync(show: false);
                var hideDeadline = Environment.TickCount64 + 5_000;
                while ((AppWindow.IsVisible || input?.IsActive == true) && Environment.TickCount64 < hideDeadline)
                    await Task.Delay(25);
                Check(!AppWindow.IsVisible && input?.IsActive != true, "Hide suspends visible input");
                await ToggleAsync(show: true);
                await Task.Delay(500);
                Check(AppWindow.IsVisible && page.NativeStartupIdentity == identity, "Reopen preserves the one Bridge startup");
                result["passed"] = true;
            }
            catch (Exception error) { result["passed"] = false; result["error"] = error.ToString(); }
            async Task ToggleAsync(bool show)
            {
                if (hiddenStartupShortcut is null)
                {
                    if (show) ShowOverlay();
                    else HideOverlay();
                    return;
                }
                // Only inject a fixed test chord registered to this window.
                ushort key = hiddenStartupShortcut switch
                {
                    "default" => 0x70, // Shift+F1
                    "custom" => 0x78,  // Shift+F9
                    _ => throw new ArgumentException("Expected default or custom opening shortcut.")
                };
                var deadline = Environment.TickCount64 + 5_000;
                while (keyboardShortcut is null && Environment.TickCount64 < deadline) await Task.Delay(25);
                Check(keyboardShortcut is { IsRegistered: true, Shortcut.Modifiers: OverlayShortcutModifiers.Shift }
                    && keyboardShortcut.Shortcut.Key == key, $"Host owns Shift+F{key - 0x6F} before sending input");
                InjectKey(0x10, false);
                try { InjectKey(key, false); }
                finally { try { InjectKey(key, true); } finally { InjectKey(0x10, true); } }
                deadline = Environment.TickCount64 + 5_000;
                while (AppWindow.IsVisible != show && Environment.TickCount64 < deadline) await Task.Delay(25);
                Check(AppWindow.IsVisible == show, $"Windows shortcut sets visibility to {show}");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(resultPath))!);
            await File.WriteAllTextAsync(resultPath, result.ToJsonString());
        }
    }
}

namespace WidgetRail.OverlayFrontend.WinUI.Shell
{
    internal sealed partial class OverlayShellPage
    {
        // Exercise the real shell and owned process in an unactivated window,
        // without a controller, global hotkey registration or the live profile.
        internal static async Task<object> CheckStartupAsync(Microsoft.UI.Xaml.Window window,
            string installation, string scenario)
        {
            if (scenario is not ("cold" or "during" or "after" or "quit" or "exhausted" or "groups"))
                throw new ArgumentException("Unknown startup case.");
            var profile = Path.GetFullPath("startup-profile");
            if (Directory.Exists(profile)) throw new IOException("Choose an empty validation directory.");
            Directory.CreateDirectory(profile);
            Diagnostics.StartupTiming.Attach(profile);
            var docked = scenario is not ("cold" or "groups");
            await new RailPreferencesStore(new(profile)).SaveAsync(new() { DesktopDock = docked });
            await using var page = new OverlayShellPage(new(Path.GetFullPath(installation), profile,
                Path.Combine(profile, "widgets"), "settings"), initiallyVisible: false);
            var connections = 0;
            page.BridgeReady += () => ++connections;
            window.Content = page;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(65));
            async Task Until(Func<bool> ready)
            {
                while (!ready()) await Task.Delay(25, timeout.Token);
            }
            await Until(() => page.IsLoaded);
            if (!page.NativeStartupIsIdle) throw new InvalidOperationException("Loading alone started a worker.");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var hidden = page.StartHiddenDesktopDockAsync();
            if (docked) await Until(() => page.startup is not null);
            else
            {
                await hidden;
                if (!page.NativeStartupIsIdle) throw new InvalidOperationException("Dock-disabled shell started a bridge.");
            }
            if (scenario is "after" or "exhausted") await hidden.WaitAsync(timeout.Token);
            if (scenario == "quit")
            {
                await Task.Delay(500);
                await page.DisposeAsync();
                await hidden;
                if (connections != 0) throw new InvalidOperationException("Connected during quit.");
                return new { scenario, connections, elapsed = watch.ElapsedMilliseconds };
            }
            var opening = watch.ElapsedMilliseconds;
            page.SetVisible(true);
            var first = page.startup ?? throw new InvalidOperationException("First open did not start.");
            if (scenario == "exhausted")
            {
                if (page.owner != null || connections != 0 || !page.RecoveryVisible ||
                    page.Retry.Visibility != Microsoft.UI.Xaml.Visibility.Visible ||
                    page.Status.Text != "The widget service took too long to respond. Try again.")
                    throw new InvalidOperationException("Expected timeout recovery with a manual Retry.");
                page.SetVisible(false);
                page.SetVisible(true);
                if (!ReferenceEquals(first, page.startup))
                    throw new InvalidOperationException("Reopening after exhaustion relaunched the bridge.");
                var retry = page.RetryPresentationAsync();
                await page.RetryPresentationAsync();
                await retry.WaitAsync(timeout.Token);
                first = page.startup!;
            }
            else if (scenario != "after")
            {
                if (!page.startupPresentationPending)
                    throw new InvalidOperationException("Missing progress state.");
                await page.RetryPresentationAsync();
                await page.StartHiddenDesktopDockAsync();
            }
            page.SetVisible(false);
            page.SetVisible(true);
            await Task.WhenAll(first, hidden).WaitAsync(timeout.Token);
            if (page.owner is null) throw new InvalidOperationException("Opening retained a connection failure.");
            await Until(() => page.NativeStartupHasContent && !page.startupPresentationPending);
            if (!ReferenceEquals(page.startup, first) || connections != 1 || page.activeWidget != "settings" ||
                page.catalogItems.Count == 0 || page.Retry.Visibility == Microsoft.UI.Xaml.Visibility.Visible ||
                window.AppWindow.IsVisible)
                throw new InvalidOperationException("Expected a single session, tray and usable Settings without Retry.");
            if (scenario == "groups")
            {
                await Until(() => page.catalogItems.Any(item => item.Id == "power"));
                var result = await page.CheckHiddenGroupCommandsAsync(timeout.Token);
                if (window.AppWindow.IsVisible) throw new InvalidOperationException("Group test became visible.");
                return result;
            }
            return new { scenario, connections, opening, ready = watch.ElapsedMilliseconds, count = page.catalogItems.Count,
                process = page.owner.ProcessId };
        }

        internal bool NativeStartupIsIdle => startup is null && owner is null && startupUpdateCheck is null;
        internal bool NativeStartupHasContent => owner is not null && activeWidget is not null && !switching;
        internal object? NativeStartupIdentity => owner;
        internal async Task WaitForNativeStartupAsync()
        {
            while (startup is null && !retired) await Task.Delay(20);
            if (startup is not null) await startup;
        }
    }
}
