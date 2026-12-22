using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.PlatformBroker;
using WidgetRail.PlatformSettings;
using WidgetRail.WidgetBridge;
using WidgetRail.WidgetProtocol;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class OverlayShellPage
{
    // Exercise the actual trusted dialogs, never the mutation channel. No real folder or permission is touched.
    internal void EnableCaptureFoldersValidation(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var profile = Path.GetFullPath(options.SettingsRoot);
        if (!profile.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            profile.Equals(PlatformSettingsPaths.CreateDefault().RootDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Folder validation requires an isolated profile.");
        var started = false;
        Loaded += async (_, _) =>
        {
            if (started) return;
            started = true;
            var checks = new List<string>();
            string? failure = null;
            string phase = "startup";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                if (startup is not null) await startup;
                await SelectAsync("settings", true);
                await Wait(() => visible && interactive && foreground && !switching);
                var destination = new BridgeSourceRecipient("photos", "Photos",
                    new("fixture.photos", "signed." + new string('b',64), "installed.fixture"),new string('1',64),true,true,false);
                var folder = new HostSourceReview("repair", Path.Combine(directory, "screens"),
                    "fixture.photos", 26, [], 0, false);
                phase = "missing destination";
                var absent = ReviewConnectionAsync(folder, [], timeout.Token);
                await Pick(await Dialog("Choose a widget"), "catalogue");
                var browse = await absent.WaitAsync(timeout.Token);
                Check(browse.Catalogue && browse.Decision is null, "No candidates allows Catalogue without granting access");
                phase = "visit Catalogue";
                await SelectAsync("marketplace");
                await Wait(() => activeWidget == "marketplace" && !switching && !HostChoiceActive);
                // Leave without installing. The next review must explicitly choose from a fresh inventory.
                phase = "return from Catalogue";
                await SelectAsync("capture-library");
                await Wait(() => activeWidget == "capture-library" && !switching && !HostChoiceActive);
                Check(true, "Can return from Catalogue without installation");
                var other = destination with
                {
                    WidgetId = "thirdparty", Identity = new("thirdparty.photos", "signed." + new string('c', 64), "other.fixture")
                };
                var declined = ReviewConnectionAsync(folder, [destination, other], timeout.Token);
                await Pick(await Dialog("Choose a widget"), "select.thirdparty");
                await Confirm("Allow widget access?", false);
                Check((await declined.WaitAsync(timeout.Token)).Decision is null, "Declining permission leaves the folder untouched");
                var alternate = ReviewConnectionAsync(folder, [destination, other], timeout.Token);
                await Pick(await Dialog("Choose a widget"), "select.thirdparty");
                await Confirm("Allow widget access?", true);
                await Confirm("Repair connection?", true);
                Check((await alternate.WaitAsync(timeout.Token)).Decision?.Recipient == other,
                    "Matching display names still select the explicitly chosen package");
                var repair = ReviewConnectionAsync(folder, [destination], timeout.Token);
                var chooser = await Dialog("Choose a widget");
                Check(!repair.IsCompleted, "Single candidate still requires an explicit decision");
                await Pick(chooser, "select.photos");
                await Confirm("Allow widget access?", true);
                await Confirm("Repair connection?", true);
                Check((await repair.WaitAsync(timeout.Token)).Decision?.Recipient == destination,
                    "Review returns the exact installed candidate after both confirmations");
                var cleanup = ReviewConnectionAsync(folder with { Action = "cleanup", Skipped = 2,
                    Missing = Enumerable.Range(1, 12).Select(i => new HostMissingCapture($"id{i}", $"Capture {i}.png")).ToArray() },
                    null, timeout.Token);
                var selection = await Dialog("Clean up missing entries");
                await Pick(selection, "all");
                await Pick(selection, "id1");
                await Pick(selection, "review");
                await Confirm("Remove missing entries?", true);
                var result = (await cleanup.WaitAsync(timeout.Token)).Decision;
                Check(result?.Selected.Length == 11 && !result.Selected.Contains("id1") && result.Selected.Contains("id12"),
                    "Select all and deselect one preserve offscreen items");
                var disconnect = ReviewConnectionAsync(folder with { Action="disconnect" },null,timeout.Token);
                await Confirm("Disconnect capture folder?", false);
                Check((await disconnect.WaitAsync(timeout.Token)).Decision is null, "Cancelling disconnect returns no authority");
                await Wait(() => !HostChoiceActive && visible && interactive && foreground);
                Check(true, "Overlay input returns after trusted review");
            }
            catch (Exception error) { failure = phase + " " + error; }
            finally
            {
                timeout.Cancel();
                await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new { passed=failure is null, checks, error=failure,
                    physicalInput=false, mutations=0 }));
            }
            async Task Wait(Func<bool> condition)
            {
                while (!condition()) await Task.Delay(25,timeout.Token);
            }
            async Task<HostChoiceDialog> Dialog(string title)
            {
                phase = title;
                await Wait(() => hostChoiceDialog is { IsOpenForValidation: true } d && d.Title?.ToString() == title);
                return hostChoiceDialog!;
            }
            async Task Pick(HostChoiceDialog d, string id)
            {
                phase = "pick " + id;
                await Wait(() => FindControl<ListView>(d,"Host.Choice.Options") is { IsLoaded:true });
                var list = FindControl<ListView>(d,"Host.Choice.Options")!;
                var item = list.Items.OfType<ListViewItem>().Single(i => (string?)i.Tag == id);
                list.ScrollIntoView(item);
                await Wait(() => item.IsLoaded);
                if (!item.Focus(FocusState.Keyboard)) throw new InvalidOperationException(phase);
                Receive(new ControllerFrame { Connected=1 });
                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Pressed);
                await RouteButtonAsync(ControllerButton.A, ControllerEventPhase.Released);
                await Task.Delay(80,timeout.Token);
            }
            async Task Confirm(string title, bool accept)
            {
                var d = await Dialog(title);
                var id = accept ? "Host.Choice.Primary" : "Host.Choice.Close";
                await Wait(() => FindControl<Button>(d,id) is { IsEnabled:true, IsLoaded:true });
                var button = FindControl<Button>(d,id)!;
                ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();
                await Wait(() => !ReferenceEquals(d,hostChoiceDialog));
            }
            void Check(bool ok,string text)
            {
                if (!ok) throw new InvalidOperationException(text);
                checks.Add(text);
            }
        };
    }
}
