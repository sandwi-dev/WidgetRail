using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using WidgetRail.OverlayFrontend.WinUI.Presentation;

namespace WidgetRail.OverlayFrontend.WinUI.Input;

internal enum GameInputResult { Delivered, WrongWindow, KeyboardBusy, Unsupported, Rejected, Partial }

internal static partial class GuardedKeyboardChord
{
    // Host-only. No HWND, scan code or arbitrary key from a widget.
    internal static GameInputResult TypeGame(KeyboardEdit edit, bool scanCodes, Func<bool> current) =>
        TypeGame(edit, scanCodes, current, IsDown, batch =>
            SendInput((uint)batch.Length, batch, Marshal.SizeOf<NativeInput>()),
            () => (GetKeyState(0x14) & 1) == 0
                ? GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _)) : 0);

    internal static GameInputResult TypeGame(KeyboardEdit edit, bool scanCodes, Func<bool> current,
        Func<int, bool> held, Func<NativeInput[], uint> send, Func<nint> keyboardLayout)
    {
        if (!current()) return GameInputResult.WrongWindow;
        if (edit.Modifiers != 0 || edit.Wordwise) return GameInputResult.Unsupported;
        var events = new List<NativeInput>();
        var keys = new HashSet<int>();
        if (edit.Kind == KeyboardEditKind.Key)
        {
            // Only a deliberate key can submit. Text never emits control characters.
            (int vk, int scan) = edit.Key switch
            {
                "Backspace" => (8, 14), "ArrowLeft" => (37, 75), "ArrowRight" => (39, 77),
                "Enter" => (13, 28), _ => (0, 0)
            };
            if (vk == 0 || edit.KeyCode != vk) return GameInputResult.Unsupported;
            keys.Add(vk);
            Pair(scanCodes ? 0 : vk, scanCodes ? scan : 0, (scanCodes ? 8u : 0u) | (vk is 37 or 39 ? 1u : 0u));
        }
        else if (edit.Kind == KeyboardEditKind.Insert && edit.Text is { Length: > 0 and <= 256 } text)
        {
            var rest = text.AsSpan();
            while (!rest.IsEmpty)
            {
                if (Rune.DecodeFromUtf16(rest, out var rune, out var length) != OperationStatus.Done ||
                    Rune.IsControl(rune) || rune.Value is 0x2028 or 0x2029) return GameInputResult.Unsupported;
                rest = rest[length..];
            }
            var layout = scanCodes ? keyboardLayout() : 0;
            if (scanCodes && (layout & 0xffff) != 0x0409) return GameInputResult.Unsupported;
            foreach (var c in text)
            {
                if (!scanCodes) { Pair(0, c, 4); continue; }
                if (c is < ' ' or > '~') return GameInputResult.Unsupported;
                var key = VkKeyScanExW(c, layout);
                var vk = key & 255;
                // Allow only printable US keys with optional Shift. Reject
                // dead keys, Ctrl, AltGr, OS shortcuts and unmappable input.
                if ((key >> 8) is not (0 or 1) ||
                    vk is not (32 or >= 48 and <= 57 or >= 65 and <= 90 or >= 186 and <= 192 or >= 219 and <= 222))
                    return GameInputResult.Unsupported;
                var code = MapVirtualKeyExW((uint)vk, 0, layout);
                if (code is 0 or > 127 || (MapVirtualKeyExW((uint)vk, 2, layout) & 0x80000000) != 0)
                    return GameInputResult.Unsupported;
                keys.Add(vk);
                if (key > 255) events.Add(Input(0, 42, 8));
                Pair(0, (int)code, 8);
                if (key > 255) events.Add(Input(0, 42, 10));
            }
        }
        else return GameInputResult.Unsupported;

        var batch = events.ToArray();
        if (modifiers.Any(held) || keys.Any(held)) return GameInputResult.KeyboardBusy;
        if (!current()) return GameInputResult.WrongWindow;
        var count = send(batch);
        if (count == batch.Length) return GameInputResult.Delivered;
        if (count == 0) return GameInputResult.Rejected;
        // A prefix can leave a key and/or Shift down. Only send matching
        // releases. Never automatically retry text, even with another method.
        var pending = new Stack<NativeInput>();
        foreach (var item in batch.AsSpan(0, (int)count))
        {
            if ((item.Data.Keyboard.Flags & 2) == 0)
            {
                var release = item;
                release.Data.Keyboard.Flags |= 2;
                pending.Push(release);
            }
            else pending.Pop();
        }
        if (pending.Count > 0) _ = send(pending.ToArray());
        return GameInputResult.Partial;

        void Pair(int key, int scan, uint flags)
        {
            events.Add(Input(key, scan, flags));
            events.Add(Input(key, scan, flags | 2));
        }
        static NativeInput Input(int key, int scan, uint flags) => new()
        {
            Type = 1,
            Data = new() { Keyboard = new() { VirtualKey = (ushort)key, Scan = (ushort)scan, Flags = flags } }
        };
    }

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetKeyboardLayout(uint thread);
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint MapVirtualKeyExW(uint code, uint mode, nint layout);
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial short VkKeyScanExW(ushort value, nint layout);
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetForegroundWindow();
    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial short GetKeyState(int key);
}
