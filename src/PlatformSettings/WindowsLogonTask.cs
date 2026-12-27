using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace WidgetRail.PlatformSettings;

/// <summary>Task Scheduler 2.0, current user only. No password or elevation.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsLogonTask
{
    // The install key carries only the task locator for Inno. Enabled state is
    // always read from Windows. Require the exact owner, action and logon trigger.
    private const string Locator = "StartupTaskSid";
    private const string Prefix = "WidgetRail Startup - ";
    private const int InteractiveToken = 3, Logon = 9, Exec = 0, CreateOnly = 2;
    private readonly string sid;
    private readonly string root;
    private readonly string name;
    private readonly dynamic folder;
    private readonly dynamic service;

    internal WindowsLogonTask(string root, string? testName = null)
    {
        using var current = WindowsIdentity.GetCurrent();
        sid = current.User!.Value;
        this.root = root;
        name = testName ?? Prefix + sid;
        service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        folder = service.GetFolder(@"\");
    }

    // The scheduler can return the same principal as a SID, bare local
    // account or qualified name. Compare the resolved SID in all cases.
    private bool CurrentUser(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (value == sid) return true;
        try { return new NTAccount(value).Translate(typeof(SecurityIdentifier)).Value == sid; }
        catch (IdentityNotMappedException) { return false; }
    }

    private dynamic? Find()
    {
        try { return folder.GetTask(name); }
        catch (COMException e) when (e.HResult == unchecked((int)0x80070002)) { return null; }
        catch (FileNotFoundException) { return null; }
    }

    private bool Owns(dynamic definition)
    {
        if (definition.RegistrationInfo.Source != name || definition.Actions.Count != 1 ||
            definition.Triggers.Count != 1 || definition.Principal.LogonType != InteractiveToken ||
            definition.Principal.RunLevel != 0 || !CurrentUser(definition.Principal.UserId)) return false;
        var action = definition.Actions.Item(1);
        var trigger = definition.Triggers.Item(1);
        return action.Type == Exec && trigger.Type == Logon && trigger.Enabled &&
            CurrentUser(trigger.UserId) && string.IsNullOrEmpty((string?)trigger.Delay) &&
            string.Equals((string)action.Path, Path.Combine(root, "OverlayFrontend.WinUI.exe"), StringComparison.OrdinalIgnoreCase) &&
            string.Equals((string)action.WorkingDirectory, root, StringComparison.OrdinalIgnoreCase) &&
            action.Arguments == "--hidden";
    }

    internal LogonTaskState State()
    {
        var task = Find();
        if (task is null) return LogonTaskState.Absent;
        if (!Owns(task.Definition)) return LogonTaskState.Foreign;
        return task.Enabled ? LogonTaskState.Enabled : LogonTaskState.Disabled;
    }

    internal void Transition(LogonTaskState expected, LogonTaskState next)
    {
        var task = Find();
        if (task is null)
        {
            if (expected != LogonTaskState.Absent || next != LogonTaskState.Disabled)
                throw new IOException("Startup task disappeared.");
            var definition = service.NewTask(0);
            definition.RegistrationInfo.Source = name;
            definition.RegistrationInfo.Description = "Start WidgetRail quietly when this user signs in.";
            definition.Principal.UserId = sid;
            definition.Principal.LogonType = InteractiveToken;
            definition.Principal.RunLevel = 0;
            var settings = definition.Settings;
            settings.Enabled = false;
            settings.Priority = 5; // Normal interactive priority, matching a manual launch.
            settings.DisallowStartIfOnBatteries = false;
            settings.StopIfGoingOnBatteries = false;
            settings.ExecutionTimeLimit = "PT0S";
            settings.MultipleInstances = 2; // TASK_INSTANCES_IGNORE_NEW
            var trigger = definition.Triggers.Create(Logon);
            trigger.UserId = sid;
            var action = definition.Actions.Create(Exec);
            action.Path = Path.Combine(root, "OverlayFrontend.WinUI.exe");
            action.Arguments = "--hidden";
            action.WorkingDirectory = root;
            folder.RegisterTaskDefinition(name, definition, CreateOnly, sid, null, InteractiveToken, null);
            return;
        }

        if (expected is not (LogonTaskState.Disabled or LogonTaskState.Enabled) ||
            !Owns(task.Definition) || (bool)task.Enabled != (expected == LogonTaskState.Enabled))
            throw new IOException("Startup task changed.");
        if (next == LogonTaskState.Absent) folder.DeleteTask(name, 0);
        else task.Enabled = next == LogonTaskState.Enabled;
    }

    internal static LogonTaskState Read(string root)
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistration.InstallKey);
        if (key?.GetValue(Locator) is not { } marker) return LogonTaskState.Absent;
        var task = new WindowsLogonTask(root);
        return marker as string == task.sid ? task.State() : LogonTaskState.Foreign;
    }

    internal static void Change(string root, LogonTaskState expected, LogonTaskState next)
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRegistration.InstallKey, writable: true)
            ?? throw new IOException("Installation missing.");
        var task = new WindowsLogonTask(root);
        if (expected == LogonTaskState.Absent)
        {
            if (key.GetValue(Locator) is { } marker && marker as string != task.sid)
                throw new IOException("Startup task owner changed.");
            task.Transition(expected, next);
            try { key.SetValue(Locator, task.sid); }
            catch
            {
                task.Transition(LogonTaskState.Disabled, LogonTaskState.Absent);
                throw;
            }
            return;
        }
        if (key.GetValue(Locator) as string != task.sid) throw new IOException("Startup task owner changed.");
        if (next == LogonTaskState.Absent)
        {
            key.DeleteValue(Locator, false);
            try { task.Transition(expected, next); }
            catch
            {
                key.SetValue(Locator, task.sid);
                throw;
            }
        }
        else task.Transition(expected, next);
    }
}
