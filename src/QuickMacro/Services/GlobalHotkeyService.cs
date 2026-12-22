using System.Runtime.InteropServices;
using QuickMacro.Models;

namespace QuickMacro.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private readonly Func<IntPtr> _handle;
    private readonly Dictionary<int, (Guid Target, ShortcutBinding Binding)> _registrations = [];
    private int _nextId = 0x5100;
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 1, ModControl = 2, ModShift = 4, ModWin = 8, ModNoRepeat = 0x4000;

    public GlobalHotkeyService(Form owner) => _handle = () => owner.Handle;
    public GlobalHotkeyService(IntPtr hwnd) => _handle = () => hwnd;
    public event Action<Guid>? Triggered;
    public event Action<string>? RegistrationFailed;

    public void Replace(IEnumerable<LauncherEntry> entries, IEnumerable<Workspace> workspaces, bool globallyEnabled)
    {
        var desired = new Dictionary<Guid, ShortcutBinding>();
        if (globallyEnabled)
        {
            foreach (var entry in entries)
                if (entry.Enabled && entry.Shortcut is not null) desired[entry.Id] = entry.Shortcut;
            foreach (var workspace in workspaces)
                if (workspace.Enabled && workspace.Shortcut is not null) desired[workspace.Id] = workspace.Shortcut;
        }
        foreach (var (id, registered) in _registrations.ToArray())
        {
            if (desired.TryGetValue(registered.Target, out var binding) && binding.Equals(registered.Binding))
            {
                desired.Remove(registered.Target);
                continue;
            }
            UnregisterHotKey(_handle(), id);
            _registrations.Remove(id);
        }
        foreach (var (target, binding) in desired)
        {
            var error = ShortcutRules.Validate(binding);
            if (error is not null) { RegistrationFailed?.Invoke($"{binding}: {error}"); continue; }
            if (_registrations.Count >= 0xBFFF) { RegistrationFailed?.Invoke("Too many shortcuts."); break; }
            int id;
            do
            {
                id = _nextId++;
                if (_nextId > 0xBFFF) _nextId = 1;
            } while (_registrations.ContainsKey(id));
            uint mods = ModNoRepeat;
            if (binding.Alt) mods |= ModAlt;
            if (binding.Control) mods |= ModControl;
            if (binding.Shift) mods |= ModShift;
            if (binding.Windows) mods |= ModWin;
            if (RegisterHotKey(_handle(), id, mods, (uint)binding.Key))
                _registrations.Add(id, (target, binding));
            else RegistrationFailed?.Invoke($"{binding} is already in use or unavailable.");
        }
    }

    public bool HandleMessage(ref Message message)
        => message.Msg == WmHotkey && Dispatch(message.WParam.ToInt32());

    public bool Dispatch(int id)
    {
        if (!_registrations.TryGetValue(id, out var registered)) return false;
        Triggered?.Invoke(registered.Target);
        return true;
    }

    public void Clear()
    {
        foreach (var id in _registrations.Keys) UnregisterHotKey(_handle(), id);
        _registrations.Clear();
    }
    public void Dispose() => Clear();

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
