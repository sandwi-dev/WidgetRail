using System.Diagnostics;
using System.Runtime.InteropServices;

internal static partial class Program
{
    // Three launches from two executables deliberately share a title.
    // No command injection or controller access. Only the last foreground
    // probe grants its own activation back to the paired validation window.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[0], out var pid) ||
            !long.TryParse(args[1], out var handle)) return 2;
        using var shell = Process.GetProcessById(pid);
        if (shell.ProcessName != "OverlayFrontend.WinUI" ||
            GetWindowThreadProcessId((nint)handle, out var owner) == 0 || owner != pid) return 3;
        using var form = new Form { Text = "WidgetRail keyboard test", Width = 640, Height = 190 };
        var field = new TextBox { Multiline = true, Dock = DockStyle.Fill };
        form.Controls.Add(field);
        var deadline = Environment.TickCount64 + 90000;
        var requests = new Queue<string>(["live", "draft"]);
        using var timer = new System.Windows.Forms.Timer { Interval = 40 };
        timer.Tick += (_, _) =>
        {
            if (Environment.TickCount64 > deadline || shell.HasExited)
            {
                form.Close();
                return;
            }
            if (args[2] == "observe" || !requests.TryPeek(out var mode) || GetForegroundWindow() != form.Handle ||
                !File.Exists(args[2] + ".activate-" + mode)) return;
            if (GetWindowThreadProcessId((nint)handle, out var current) != 0 && current == pid &&
                SetForegroundWindow((nint)handle) != 0) requests.Dequeue();
        };
        form.Shown += (_, _) => { form.Activate(); field.Focus(); timer.Start(); };
        Application.Run(form);
        return 0;
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
