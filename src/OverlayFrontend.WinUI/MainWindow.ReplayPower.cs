using WinUIEx.Messaging;

namespace WidgetRail.OverlayFrontend.WinUI;

public sealed partial class MainWindow
{
    private WindowMessageMonitor? replayPowerMessages;
    private void InitializeReplayPower()
    {
        replayPowerMessages = new(this);
        replayPowerMessages.WindowMessageReceived += (_, args) =>
        {
            // WM_POWERBROADCAST is observed through the existing window monitor;
            // no new window procedure or input router is installed.
            if (cleanupStarted || args.Message.MessageId != 0x0218) return;
            var powerEvent = unchecked((uint)(nint)args.Message.WParam);
            // PBT_APMSUSPEND, PBT_APMRESUMESUSPEND and PBT_APMRESUMEAUTOMATIC.
            // The input owner is resident even before a shell page exists.
            if (powerEvent is not (0x04 or 0x07 or 0x12)) return;
            var suspended = powerEvent == 0x04;
            input?.SetControllerSuspended(suspended);
            if (RootFrame.Content is Shell.OverlayShellPage page) page.SetReplaySuspended(suspended);
        };
    }
}
