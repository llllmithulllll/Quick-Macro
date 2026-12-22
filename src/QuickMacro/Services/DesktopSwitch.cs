using System.Runtime.InteropServices;

namespace QuickMacro.Services;

public static partial class WindowActionService
{
    // Win32 INPUT is a union. Include the mouse member so its stride is correct on x86 and x64.
    [StructLayout(LayoutKind.Sequential)]
    internal struct DesktopInput
    {
        public uint Type;
        public InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct InputData
    {
        [FieldOffset(0)] public KeyboardData Keyboard;
        [FieldOffset(0)] public MouseData Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardData
    {
        public ushort Key, Scan;
        public uint Flags, Time;
        public UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseData
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public UIntPtr Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] DesktopInput[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    private static bool ShortcutHeld() =>
        GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0 ||
        GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0 || GetAsyncKeyState(0x44) < 0;

    private static bool RequestDesktop()
    {
        const ushort win = 0x5B, ctrl = 0x11, d = 0x44;
        static DesktopInput Key(ushort key, uint flags = 0) => new()
        {
            Type = 1,
            Data = new InputData { Keyboard = new KeyboardData { Key = key, Flags = flags } }
        };
        const uint extended = 1;
        DesktopInput[] keys = [Key(win, extended), Key(ctrl), Key(d),
            Key(d, KeyEventKeyUp), Key(ctrl, KeyEventKeyUp), Key(win, extended | KeyEventKeyUp)];
        var size = Marshal.SizeOf<DesktopInput>();
        var sent = SendInput((uint)keys.Length, keys, size);
        if (sent == keys.Length) return true;
        if (sent > 0) SendInput(3, keys[3..], size);
        return false;
    }

    // A new desktop can have no foreground app, or Explorer can keep the same shell
    // window focused. Use a fresh unowned, transparent window without taking focus.
    private sealed class DesktopProbe : Form
    {
        protected override bool ShowWithoutActivation => true;
        public DesktopProbe()
        {
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(0, 0, 1, 1);
            Opacity = 0;
        }
    }

    private static Guid? ReadActiveDesktop()
    {
        using var probe = new DesktopProbe();
        probe.Show();
        if (IsOnCurrentVirtualDesktop(probe.Handle) && GetVirtualDesktopId(probe.Handle) is Guid desktop)
            return desktop;
        var foreground = GetForegroundWindow();
        return IsWindow(foreground) && IsOnCurrentVirtualDesktop(foreground)
            ? GetVirtualDesktopId(foreground) : null;
    }

    internal static Task<(Guid? Desktop, string? Error)> CreateDesktopAsync() =>
        SwitchDesktopAsync(ShortcutHeld, ReadActiveDesktop, RequestDesktop, Task.Delay);

    internal static async Task<(Guid? Desktop, string? Error)> SwitchDesktopAsync(
        Func<bool> held, Func<Guid?> read, Func<bool> send, Func<int, Task> delay)
    {
        for (var i = 0; held(); i++)
        {
            if (i >= 100) return (null, "Release the shortcut keys and try again.");
            await delay(30);
        }
        if (read() is not Guid before)
            return (null, "QuickMacro could not identify the active Windows desktop. No apps were launched.");
        if (!send())
            return (null, "Windows blocked the desktop shortcut. Try Win+Ctrl+D manually.");

        // Send once only. Wait for two consistent observations after the animation.
        await delay(350);
        Guid? candidate = null;
        for (var i = 0; i < 25; i++)
        {
            var current = read();
            if (current.HasValue && current != before && current == candidate) return (current, null);
            candidate = current;
            await delay(200);
        }
        return (null, "Could not verify a new desktop. Check Win+Ctrl+D and any Windows-key lock. No apps were launched.");
    }
}
