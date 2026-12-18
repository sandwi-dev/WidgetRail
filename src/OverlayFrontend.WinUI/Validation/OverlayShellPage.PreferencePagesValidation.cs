using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    private async Task ValidatePreferencePagesAsync(string path, List<string> checks)
    {
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            checks.Add(name);
        }
        async Task Until(Func<bool> ready, string stage)
        {
            var start = Environment.TickCount64;
            while (!ready())
            {
                if (Environment.TickCount64 - start > 5000)
                    throw new TimeoutException($"{stage} title={hostChoiceDialog?.Title} focus={hostChoiceDialog?.FocusedChoiceId} utility={utilityPanel?.FocusedId}");
                await Task.Delay(16);
            }
        }
        var original = dock;
        var slotEditor = EditFavoriteSlotsAsync();
        await Until(() => hostChoiceDialog is { IsOpenForValidation: true, FocusedChoiceId: not null }, "quick action directions");
        var slots = hostChoiceDialog!;
        slots.CompleteChoice("Right");
        await Until(() => slots.FocusedChoiceId == "assign", "assignment options");
        slots.ControllerAdmission.Observe(new() { Connected = 1 }, ownsInput: true);
        slots.Handle(ControllerButton.B, ControllerEventPhase.Pressed);
        await Until(() => slots.FocusedChoiceId == "Right", "quick action return");
        Check(ReferenceEquals(hostChoiceDialog, slots), "Quick actions keep the same native dialog across Back");
        slots.ControllerAdmission.Observe(new() { Connected = 1 }, ownsInput: true);
        slots.Handle(ControllerButton.B, ControllerEventPhase.Pressed);
        await slotEditor.WaitAsync(TimeSpan.FromSeconds(4));
        var editor = EditDockAsync();
        await Until(() => hostChoiceDialog is { IsOpenForValidation: true, FocusedChoiceId: "style" }, "dock open");
        var dialog = hostChoiceDialog!;
        var closed = 0;
        dialog.Closed += (_, _) => ++closed;
        var list = FindControl<ListView>(dialog, "Host.Choice.Options")!;
        ListViewItem Row(string id) => list.Items.Cast<ListViewItem>().Single(r => (string)r.Tag == id);
        async Task Page(string title, string focus)
        {
            await Until(() => (string)dialog.Title == title && dialog.FocusedChoiceId == focus, title + " " + focus);
            Check(ReferenceEquals(dialog, hostChoiceDialog) && dialog.IsOpenForValidation && closed == 0,
                $"Retained native dialog at {title} / {focus}");
        }
        var toggle = Row("center");
        dialog.CompleteChoice("center");
        await Until(() => dock.CenterSelection != original.CenterSelection, "toggle saved");
        await Page("Rail and dock appearance", "center");
        Check(ReferenceEquals(toggle, Row("center")), "Toggle keeps row instance");
        dialog.CompleteChoice("size");
        await Page("Icon size", "40");
        dialog.ControllerAdmission.Observe(new() { Connected = 1 }, ownsInput: true);
        dialog.Handle(ControllerButton.B, ControllerEventPhase.Pressed);
        await Page("Rail and dock appearance", "size");
        Check(dock.Size == original.Size, "Controller Back leaves value unchanged");
        dialog.CompleteChoice("spacing");
        await Page("Spacing", "14");
        dialog.CompleteChoice("18");
        await Page("Rail and dock appearance", "spacing");
        Check(dock.Gap == 18, "Nested value persisted");
        dialog.CompleteChoice("style");
        await Page("Appearance", "Floating");
        var button = FindControl<Button>(dialog, "Host.Choice.Close")!;
        await NativeContextProbeInput.LeftClickAsync(button, new(button.ActualWidth / 2, button.ActualHeight / 2));
        await Page("Rail and dock appearance", "style");
        var size = Row("size");
        await NativeContextProbeInput.LeftClickAsync(size, new(size.ActualWidth / 2, size.ActualHeight / 2));
        await Page("Icon size", "40");
        NativeContextProbeInput.PressKey(Windows.System.VirtualKey.Escape);
        await Page("Rail and dock appearance", "size");
        dialog.ControllerAdmission.Observe(new() { Connected = 1 }, ownsInput: true);
        dialog.Handle(ControllerButton.B, ControllerEventPhase.Pressed);
        await editor.WaitAsync(TimeSpan.FromSeconds(4));
        Check(closed == 1 && !HostChoiceActive, "One final close");
        await ChangeDockAsync(original);

        await using (var pages = new HostPreferencePages())
        {
            var pending = ShowHostPreferenceAsync("Sites", "Settings", (HostDialogChoice[])[new("one", "One", Group: "One"), new("two", "Two", Group: "Two")],
                lifetime.Token, pages: pages, currentChoiceId: "two");
            await Until(() => hostChoiceDialog is { IsOpenForValidation: true, FocusedChoiceId: "two" }, "grouped options");
            var menu = hostChoiceDialog!;
            menu.CompleteChoice("two");
            Check(await pending == "two", "Grouped selection");
            var next = ShowHostPreferenceAsync("Options", "", (HostDialogChoice[])[new("a", "First"), new("b", "Second")], lifetime.Token, pages: pages);
            await Until(() => menu.FocusedChoiceId == "a", "ungrouped options");
            menu.CompleteChoice("a");
            Check(await next == "a", "Switch from grouped to ordinary options");
            var sections = ShowHostPreferenceAsync("Widgets", "", (HostDialogChoice[])[new("action", "Play", Section: new("music", "Music"))],
                lifetime.Token, pages: pages, currentChoiceId: "action");
            await Until(() => menu.FocusedChoiceId == "action", "expand section");
            menu.CompleteChoice("action");
            Check(await sections == "action", "Section focus and selection");
            var cancel = ShowHostPreferenceAsync("Cancel", "", (HostDialogChoice[])[new("ok","OK")], lifetime.Token, pages: pages);
            menu.Hide();
            Check(await cancel is null && !HostChoiceActive, "External dismissal ends session");
        }
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
        using var probe = Environment.GetCommandLineArgs().Contains("--close-feedback-probe")
            ? System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(Path.GetDirectoryName(path)!, "apps", "ControllerForegroundProbe.exe"),
                UseShellExecute = false,
                ArgumentList = { Environment.ProcessId.ToString(), hwnd.ToString(), "close-feedback" }
            }) : null;
        if (probe != null) await Until(() => { probe.Refresh(); return probe.MainWindowHandle != 0; }, "close probe window");
        FocusUtility(ShellUtility.Tasks);
        await Until(() => utilityPanel != null && utilityWindows.Count > 0, "task list");
        var panel = utilityPanel!;
        var tasks = FindControl<ListView>(panel, "Overlay.Utility.List")!;
        var rows = tasks.Items.Cast<ListViewItem>();
        var key = rows.Single(row => (string)row.Tag == GameKeyboardId);
        Check(FindControl<Button>(key, "Host.Keyboard.Mode") == null, "No cog in Game keyboard");
        var target = rows.First(row => ((ShellUtilityRowContent)row.Content).Body is ShellTaskWindowRow);
        var id = (string)target.Tag;
        var indicator = panel.BeginWindowClose(id)!;
        Check(indicator.Closing && panel.BeginWindowClose(id) == null && AutomationProperties.GetItemStatus(target) == "Closing",
            "Row signals close and rejects duplicate requests");
        await RefreshUtilityTasksAsync(panel, lifetime.Token);
        Check(indicator.Closing && ReferenceEquals(indicator, target.Content), "Window refresh keeps pending indicator");
        panel.EndWindowClose(id, indicator);
        Check(!indicator.Closing && AutomationProperties.GetItemStatus(target) == "", "Close state clears");
        if (probe != null)
        {
            // Only the disposable window created above can be sent a close request.
            var owned = utilityWindows.Single(w => w.PreviewTarget?.ProcessId == probe.Id &&
                w.Title == "WidgetRail close feedback test");
            var item = rows.Single(r => (string)r.Tag == owned.WindowId);
            var content = (ShellUtilityRowContent)item.Content;
            tasks.ScrollIntoView(item);
            await Until(() => item.IsLoaded && item.ActualWidth > 0, "close row visible");
            var request = DismissUtilityItemAsync(panel, ShellUtility.Tasks, owned.WindowId);
            await Task.Delay(140);
            Check(content.Closing && !probe.HasExited && !panel.Busy && item.IsLoaded,
                "Slow close shows in-row feedback while other tasks stay available");
            await request.WaitAsync(TimeSpan.FromSeconds(5));
            await Until(() => probe.HasExited && !rows.Contains(item), "closed window retired");
            Check(probe.ExitCode == 0 && !content.Closing, "Only the owned test window closed and its row retired");
            tasks.ScrollIntoView(key);
        }
        var previous = GameKeyboardRequested;
        var changed = 0;
        try
        {
            GameKeyboardRequested = configure => { if (configure) ++changed; return Task.CompletedTask; };
            await Until(() => key.IsLoaded && key.ActualWidth > 0 && key.ActualHeight > 0, "keyboard row layout");
            await NativeContextProbeInput.ClickWindowElementAsync(hwnd, key, right: true);
            await Until(() => changed == 1 && utilityPanel is null, "right click mode");
            checks.Add("Right click opens typing modes once");
        }
        finally { GameKeyboardRequested = previous; CloseUtilityPanel(); }
    }
}
