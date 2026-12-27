using Microsoft.Win32;
using System.Runtime.Versioning;

namespace WidgetRail.PlatformSettings;

public enum StartupMode { Off, Standard, Early }
public enum LogonTaskState { Absent, Disabled, Enabled, Foreign }
public sealed record StartupRegistrationStatus(StartupMode Mode, bool CanChange, string Message, bool Error = false);

public interface IStartupRegistration
{
    StartupRegistrationStatus Read();
    StartupRegistrationStatus SetMode(StartupMode mode);
}

// Windows owns the registration. Do not mirror the selected mode in settings.json.
public sealed class StartupRegistration : IStartupRegistration
{
    public const string EntryName = "WidgetRail";
    public const string InstallKey = @"Software\WidgetRail\Installation";
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private readonly IStartupRegistrationStore _store;
    private readonly string _applicationRoot;

    public StartupRegistration(IStartupRegistrationStore store, string applicationRoot)
    {
        _store = store;
        _applicationRoot = Path.GetFullPath(applicationRoot).TrimEnd(Path.DirectorySeparatorChar);
    }

    public static IStartupRegistration CreateForSettingsWorker() => OperatingSystem.IsWindows()
        ? new StartupRegistration(new WindowsStartupRegistrationStore(),
            Path.Combine(AppContext.BaseDirectory, "..", ".."))
        : new UnavailableStartupRegistration();

    private string? OwnedCommand()
    {
        var root = _store.ReadInstallRoot();
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) ||
            root.Contains('"') || !string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                _applicationRoot, StringComparison.OrdinalIgnoreCase)) return null;
        return $"\"{Path.Combine(_applicationRoot, "OverlayFrontend.WinUI.exe")}\" --hidden";
    }

    private static StartupRegistrationStatus Unavailable(string message, bool error = false) =>
        new(StartupMode.Off, false, message, error);

    public StartupRegistrationStatus Read()
    {
        try { return Inspect().Status; }
        catch (Exception ex) when (IsStorageFailure(ex))
        { return Unavailable("Windows startup settings could not be read. Try again.", true); }
    }

    private sealed record Registration(StartupRegistrationStatus Status, string? Command = null,
        bool Standard = false, LogonTaskState Task = LogonTaskState.Absent, bool Blocked = false);

    private Registration Inspect()
    {
        var expected = OwnedCommand();
        if (expected is null) return new(Unavailable("Available when using an installed copy of WidgetRail."));
        var current = _store.ReadCommand();
        if (current != null && !string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
            return new(Unavailable("Another startup entry uses the WidgetRail name."));
        var task = _store.ReadTask(_applicationRoot);
        if (task == LogonTaskState.Foreign)
            return new(Unavailable("The startup task was changed outside WidgetRail. Check Task Scheduler."));
        var standard = current != null;
        var mode = task != LogonTaskState.Absent ? StartupMode.Early : standard ? StartupMode.Standard : StartupMode.Off;
        var approval = _store.ReadApproval();
        var allowed = approval is null || approval.Length == 12 && approval[0] is 2 or 6;
        var disabled = approval?.Length == 12 && approval[0] is 3 or 7;
        var message = mode switch
        {
            _ when standard && task != LogonTaskState.Absent => "Two startup entries detected. Select Off to clear both.",
            StartupMode.Early when task == LogonTaskState.Disabled => "Disabled in Windows. Check Task Scheduler.",
            StartupMode.Early => "Early — asks Windows to start quietly at sign-in. Timing varies.",
            StartupMode.Standard when disabled => "Disabled in Windows. Enable WidgetRail in Settings > Apps > Startup.",
            StartupMode.Standard when !allowed => "Registered. Check Windows Settings > Apps > Startup.",
            StartupMode.Standard => "Standard — starts quietly with Windows startup apps.",
            _ => "Off — open WidgetRail manually."
        };
        return new(new(mode, true, message), expected, standard, task,
            !allowed || task == LogonTaskState.Disabled || standard && task != LogonTaskState.Absent);
    }

    public StartupRegistrationStatus SetMode(StartupMode mode)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((int)mode, (int)StartupMode.Early);
        ArgumentOutOfRangeException.ThrowIfNegative((int)mode);
        try
        {
            var before = Inspect();
            if (!before.Status.CanChange || before.Status.Mode == mode) return before.Status;
            // Recreating a disabled Run entry leaves it disabled and visible in
            // Startup Apps, where the user can explicitly enable it again.
            if (mode != StartupMode.Off && before.Blocked &&
                !(before.Status.Mode == StartupMode.Off && mode == StartupMode.Standard))
                return before.Status with { Error = true,
                    Message = "Check Windows startup permissions and Task Scheduler before switching modes." };
            Change(before, mode);
            var after = Inspect().Status;
            return after.Mode == mode && after.CanChange ? after :
                after with { Error = true, Message = "Windows did not confirm the startup change. Check Startup settings." };
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            return Read() with { Message = "Could not change startup. Check Windows startup permissions and Task Scheduler.", Error = true };
        }
    }

    private void Change(Registration before, StartupMode mode)
    {
        var command = before.Command!;
        var task = before.Task;
        var standard = before.Standard;
        void SetTask(LogonTaskState next)
        {
            _store.ChangeTask(_applicationRoot, task, next);
            task = next;
        }
        void SetStandard(bool enabled)
        {
            _store.ChangeOwnedCommand(command, enabled);
            standard = enabled;
        }

        // Stage a disabled task first. Never enable both launch paths while switching.
        try
        {
            if (mode == StartupMode.Early || task == LogonTaskState.Enabled)
                SetTask(LogonTaskState.Disabled);
            if (standard != (mode == StartupMode.Standard)) SetStandard(!standard);
            if (mode == StartupMode.Early) SetTask(LogonTaskState.Enabled);
            else if (task != LogonTaskState.Absent) SetTask(LogonTaskState.Absent);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            if (standard != before.Standard) SetStandard(before.Standard);
            if (task != before.Task) SetTask(before.Task);
            throw;
        }
    }

    private static bool IsStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or NotSupportedException or System.Runtime.InteropServices.COMException;

    private sealed class UnavailableStartupRegistration : IStartupRegistration
    {
        public StartupRegistrationStatus Read() => Unavailable("Available on Windows when WidgetRail is installed.");
        public StartupRegistrationStatus SetMode(StartupMode mode) => Read();
    }
}

public interface IStartupRegistrationStore
{
    string? ReadInstallRoot();
    string? ReadCommand();
    byte[]? ReadApproval();
    void ChangeOwnedCommand(string command, bool enabled);
    LogonTaskState ReadTask(string root);
    void ChangeTask(string root, LogonTaskState expected, LogonTaskState next);
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsStartupRegistrationStore : IStartupRegistrationStore
{
    public LogonTaskState ReadTask(string root) => WindowsLogonTask.Read(root);
    public void ChangeTask(string root, LogonTaskState expected, LogonTaskState next)
    {
        if (!string.Equals(ReadInstallRoot(), root, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Installation changed.");
        WindowsLogonTask.Change(root, expected, next);
    }

    public string? ReadInstallRoot()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistration.InstallKey);
        return key?.GetValue("ApplicationRoot", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }
    public string? ReadCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistration.RunKey);
        var value = key?.GetValue(StartupRegistration.EntryName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value is null ? null : value as string ?? "invalid-entry";
    }
    public byte[]? ReadApproval()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistration.ApprovalKey);
        var value = key?.GetValue(StartupRegistration.EntryName);
        return value is null ? null : value as byte[] ?? [];
    }
    public void ChangeOwnedCommand(string command, bool enabled)
    {
        if (ReadInstallRoot() is not { } root ||
            !string.Equals(command, $"\"{Path.Combine(root, "OverlayFrontend.WinUI.exe")}\" --hidden", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Installation changed.");
        using var key = Registry.CurrentUser.CreateSubKey(StartupRegistration.RunKey);
        var current = key.GetValue(StartupRegistration.EntryName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (current is not null && (current is not string text ||
            !string.Equals(text, command, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Startup entry changed.");
        if (enabled) key.SetValue(StartupRegistration.EntryName, command, RegistryValueKind.String);
        else key.DeleteValue(StartupRegistration.EntryName, throwOnMissingValue: false);
    }
}
