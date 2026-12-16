using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WidgetRail.WindowsWindowActivation;

public sealed record ControllerApplicationIdentity(string Key, string DisplayName);

public sealed partial class WindowsTaskWindowActivation
{
    // Resolve using a handle to the exact process lifetime previously observed.
    // No window titles, executable paths or command lines leave the resolver.
    public unsafe ControllerApplicationIdentity? ResolveControllerApplication(TaskWindowTarget target)
    {
        if (!IsCurrent(target)) return null;
        using var process = OpenProcess(0x1000, 0, target.ProcessId);
        if (process.IsInvalid || GetProcessTimes(process, out var started, out _, out _, out _) == 0 ||
            started != target.ProcessCreated) return null;
        char* pathBuffer = stackalloc char[2048];
        uint count = 2048;
        if (QueryFullProcessImageNameW(process, 0, pathBuffer, ref count) == 0 || count is 0 or > 2048) return null;
        var path = new string(pathBuffer, 0, (int)count);
        var name = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160 || name.Any(char.IsControl)) return null;
        // ApplicationFrameHost and shared launchers cannot be attributed by
        // executable to one specific app. Never bind all their children.
        if (name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("rundll32", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("dllhost", StringComparison.OrdinalIgnoreCase)) return null;
        char* app = stackalloc char[256];
        uint length = 256;
        var status = GetApplicationUserModelId(process, ref length, app);
        const int NoApplicationIdentity = 15703;
        const int NoPackage = 15700;
        string identity;
        if (status == 0 && length is > 1 and <= 256)
            identity = "app:" + new string(app, 0, (int)length - 1);
        else if (status is NoApplicationIdentity or NoPackage && Path.IsPathFullyQualified(path))
            identity = "file:" + path;
        else return null;
        if (!IsCurrent(target)) return null;
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant()))), name);
    }

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* path, ref uint length);
    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, char* appId);
}
