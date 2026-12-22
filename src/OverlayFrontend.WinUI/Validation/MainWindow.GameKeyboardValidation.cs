using WidgetRail.OverlayFrontend.WinUI.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayFrontend.WinUI.Shell;
using WidgetRail.OverlayFrontend.WinUI.Validation;
using WidgetRail.OverlayPlatformClient;
using WidgetRail.WindowsWindowActivation;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    private PinnedWidgetWindow? keyboardTestPeer;

    private async Task TestGameKeyboardAsync(OverlayShellPage page, string result)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var backend = new ReplayNativePlatform { ControlState = PlatformControllerControlState.Active };
        using var pump = new PlatformInputPump(DispatcherQueue, hwnd, backend, result + ".log");
        var edits = new List<KeyboardEdit>();
        var received = 0;
        pump.FrameReceived += _ => received++;
        var target = new TaskWindowTarget((ulong)hwnd, 0, 0, "validation");
        bool valid = true;
        try
        {
            for (var i = 0; i < 5; ++i)
            {
                valid = true;
                edits.Clear();
                pump.SetVisible(true);
                var compatibility = i == 3;
                StartDirectKeyboard(page, pump, target, "Isolated keyboard test", compatibility,
                    () => valid && pump.IsForeground, (edit, scan, current) =>
                    {
                        if (!current()) throw new InvalidOperationException("Destination changed.");
                        if (scan != compatibility) throw new InvalidOperationException("Typing mode changed");
                        edits.Add(edit);
                        return GameInputResult.Delivered;
                    });
                await Task.Delay(i == 0 ? 2800 : 150);
                if (stopGameKeyboard is null || !pump.IsForeground || received > 0)
                    throw new InvalidOperationException("Keyboard lost containment.");
                if (i == 4)
                {
                    var peer = keyboardTestPeer!;
                    var key = WidgetStylesValidationPage.PanelChildren(peer.Child!).OfType<Microsoft.UI.Xaml.Controls.Button>()
                        .Single(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button) == "Widget.TextEntry.Key.10");
                    await NativeContextProbeInput.ClickWindowElementAsync(peer.Handle, key);
                    if (Shell.DesktopDockEdge.GetForegroundWindow() != hwnd || edits.Count != 1 || edits[0].Text != "q")
                        throw new InvalidOperationException("Pointer key stole foreground or delivered an incorrect edit");
                }
                else backend.Activate();
                backend.Move(NavigationDirection.Right);
                backend.Activate();
                void Press(ushort mask)
                {
                    var f = ControllerFrame.Create();
                    f.Connected = 1;
                    f.State.Buttons = f.PressedButtons = mask;
                    backend.Enqueue(f);
                }
                Press(0x8000);
                Press(0x4000);
                await Task.Delay(260);
                if (edits.Count != 4 || edits[0].Text != "q" || edits[1].Text != "w" ||
                    edits[2].Text != " " || edits[3].Key != "Backspace")
                    throw new InvalidOperationException($"Unexpected edits {edits.Count}.");
                if (i is 0 or 3 && System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en")
                {
                    // From W, type "we". Up twice reaches the first dictionary
                    // choice through the numeric row. "web" should send just b.
                    backend.Activate();
                    backend.Move(NavigationDirection.Right);
                    backend.Activate();
                    await Task.Delay(150);
                    backend.Move(NavigationDirection.Up);
                    backend.Move(NavigationDirection.Up);
                    backend.Activate();
                    await Task.Delay(190);
                    if (!edits.Skip(4).Select(edit => edit.Text).SequenceEqual(new[] { "w", "e", "b" }) ||
                        edits.Skip(4).Any(edit => edit.Kind != KeyboardEditKind.Insert))
                        throw new InvalidOperationException("Completion did not send exactly the missing suffix.");
                    edits.RemoveRange(4, 3);
                }
                if (i == 1) valid = false;
                else if (i == 2) { var lost = ControllerFrame.Create(); backend.Enqueue(lost); }
                else Press(i == 4 ? (ushort)0x3000 : (ushort)0x2000);
                await Task.Delay(120);
                if (stopGameKeyboard is not null || pump.IsActive || edits.Count != 4 || received != 0)
                    throw new InvalidOperationException("Keyboard leaked a frame or committed on exit.");
            }
        }
        finally { CloseGameKeyboard(); }
    }
}
