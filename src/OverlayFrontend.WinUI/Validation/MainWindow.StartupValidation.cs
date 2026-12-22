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
