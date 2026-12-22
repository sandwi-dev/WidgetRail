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
        bool compare = args.Length == 4 && args[3] == "--compare";
        bool receiver = compare || (args.Length == 4 && args[3] == "--receiver");
        if ((!receiver && args.Length != 3) || !int.TryParse(args[0], out var pid) ||
            !long.TryParse(args[1], out var handle)) return 2;
        using var shell = Process.GetProcessById(pid);
        if (shell.ProcessName != "OverlayFrontend.WinUI" ||
            GetWindowThreadProcessId((nint)handle, out var owner) == 0 || owner != pid) return 3;
        if (args[2] == "close-feedback")
        {
            using var window = new DelayedWindow { Text = "WidgetRail close feedback test", Width = 320, Height = 120 };
            using var closeTimer = new System.Windows.Forms.Timer { Interval = 40 };
            var end = Environment.TickCount64 + 20000;
            var closing = false;
            window.FormClosing += (_, e) =>
            {
                if (shell.HasExited || Environment.TickCount64 >= end) return;
                e.Cancel = true;
                if (!closing) end = Environment.TickCount64 + 650;
                closing = true;
            };
            closeTimer.Tick += (_, _) => { if (shell.HasExited || Environment.TickCount64 >= end) window.Close(); };
            closeTimer.Start();
            Application.Run(window);
            return closing ? 0 : 1;
        }
        using var form = new Form { Text = "WidgetRail keyboard test", Width = 640, Height = 190 };
        var field = new TextBox { Name = "KeyboardReceiver", Multiline = true, Dock = DockStyle.Fill };
        form.Controls.Add(field);
        if (receiver)
        {
            // Report the result only. Never persist keys or edited text.
            var result = Path.GetFullPath(args[2]);
            if (!string.Equals(Path.GetDirectoryName(result), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                    StringComparison.OrdinalIgnoreCase) || Path.GetFileName(result) != "result.json") return 4;
            var expected = compare ? "qqqprobe" : "qprobe";
            var scanKeyDown = false;
            field.TextChanged += (_, _) =>
            {
                if (!expected.StartsWith(field.Text, StringComparison.Ordinal)) File.WriteAllText(result + ".unexpected", "");
                else if (field.Text == "q") File.WriteAllText(result + ".received-live", "");
                else if (compare && field.Text == "qq") File.WriteAllText(result + ".received-mouse", "");
                else if (compare && field.Text == "qqq" && scanKeyDown) File.WriteAllText(result + ".received-scan", "");
                else if (field.Text == expected) File.WriteAllText(result + ".received-draft", "");
            };
            field.KeyDown += (_, e) =>
            {
                if (compare && field.Text == "qq" && e.KeyCode == Keys.Q) scanKeyDown = true;
                if (e.KeyCode == Keys.Enter) File.WriteAllText(result + ".unexpected", "");
            };
        }
        var deadline = Environment.TickCount64 + 90000;
        var requests = new Queue<string>(compare ? ["live", "mouse", "scan", "rejected", "draft", "partial"] :
            receiver ? ["live", "rejected", "draft", "partial"] : ["live", "draft"]);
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

    private sealed class DelayedWindow : Form
    {
        protected override bool ShowWithoutActivation => true;
    }
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SetForegroundWindow(nint hwnd);
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
