using WidgetRail.PlatformSettings;

internal static class StartupRegistrationTests
{
    public static Task Run()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WidgetRail startup fixture", "app"));
        var store = new Store { Root = root };
        var startup = new StartupRegistration(store, root);
        void Expect(StartupMode mode)
        {
            var state = startup.Read();
            Check(state.Mode == mode && !state.Error && state.CanChange, "Readback " + mode);
            Check((store.TaskState == LogonTaskState.Enabled) == (mode == StartupMode.Early), "Wrong task status");
            Check((store.Command != null) == (mode == StartupMode.Standard), "Wrong Run status");
        }
        Expect(StartupMode.Off);
        Check(store.Writes == 0, "Reads must be passive");
        foreach (var from in Enum.GetValues<StartupMode>())
        foreach (var to in Enum.GetValues<StartupMode>())
        {
            startup.SetMode(from);
            Expect(from);
            var before = store.Writes;
            Check(!startup.SetMode(to).Error, $"Transition {from} to {to}");
            Expect(to);
            if (from == to) Check(store.Writes == before, "Rewrote an unchanged registration");
        }
        startup.SetMode(StartupMode.Standard);
        Check(store.Command == $"\"{Path.Combine(root, "OverlayFrontend.WinUI.exe")}\" --hidden", "Quote the whole path and explicitly start hidden.");
        store.Approval = [3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        Check(startup.Read().Message.StartsWith("Disabled in Windows"), "Disabled Run entry");
        Check(startup.SetMode(StartupMode.Early).Error, "Bypassed Windows disablement");
        Expect(StartupMode.Standard);
        store.Approval = [99];
        Check(startup.Read().Message.StartsWith("Registered.") && startup.SetMode(StartupMode.Early).Error, "Unknown approval");
        store.Approval = null;
        foreach (var failure in new[] { "Disabled", "Run", "Enabled" })
        {
            store.Failure = failure;
            Check(startup.SetMode(StartupMode.Early).Error, "Should fail " + failure);
            Expect(StartupMode.Standard);
        }
        startup.SetMode(StartupMode.Early);
        foreach (var failure in new[] { "Disabled", "Run", "Absent" })
        {
            store.Failure = failure;
            Check(startup.SetMode(StartupMode.Standard).Error, "Should fail " + failure);
            Expect(StartupMode.Early);
        }
        store.TaskState = LogonTaskState.Disabled;
        Check(startup.Read().Message.StartsWith("Disabled in Windows") &&
            startup.SetMode(StartupMode.Standard).Error && store.TaskState == LogonTaskState.Disabled, "Disabled Early");
        startup.SetMode(StartupMode.Off);
        Expect(StartupMode.Off);
        store.TaskState = LogonTaskState.Foreign;
        var writes = store.Writes;
        Check(!startup.SetMode(StartupMode.Off).CanChange && store.Writes == writes, "Changed foreign task");
        store.TaskState = LogonTaskState.Absent;
        store.Command = "another application";
        Check(!startup.SetMode(StartupMode.Early).CanChange && store.Writes == writes, "Changed foreign Run entry");
        store.Command = null;
        store.Root = root + "-old";
        Check(!startup.SetMode(StartupMode.Early).CanChange && store.Writes == writes, "Uninstalled copy");
        store.Root = root;
        store.FailRead = true;
        Check(!startup.Read().CanChange && !startup.SetMode(StartupMode.Standard).CanChange, "Read failure");
        return Task.CompletedTask;
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new Exception(message); }

    private sealed class Store : IStartupRegistrationStore
    {
        public string? Root;
        public string? Command;
        public byte[]? Approval;
        public int Writes;
        public bool FailRead;
        public string? Failure;
        public LogonTaskState TaskState;
        public LogonTaskState ReadTask(string root) => TaskState;
        public void ChangeTask(string root, LogonTaskState expected, LogonTaskState next)
        {
            Check(root == Root && TaskState == expected, "Task changed");
            Fail(next.ToString());
            Check(next != LogonTaskState.Enabled || Command == null, "Duplicate startup");
            TaskState = next;
            Writes++;
        }
        private void Fail(string operation)
        {
            if (operation != Failure) return;
            Failure = null;
            throw new IOException("injected");
        }
        public string? ReadInstallRoot() => FailRead ? throw new IOException("fixture") : Root;
        public string? ReadCommand() => Command;
        public byte[]? ReadApproval() => Approval;
        public void ChangeOwnedCommand(string command, bool enabled)
        {
            Fail("Run");
            Check(!enabled || TaskState != LogonTaskState.Enabled, "Duplicate startup");
            Writes++;
            Command = enabled ? command : null;
        }
    }
}
