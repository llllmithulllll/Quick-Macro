using System.Runtime.InteropServices;
using QuickMacro.Models;

namespace QuickMacro.Services;

public static partial class WindowActionService
{
    public sealed record HiddenWindow(Guid EntryId, string EntryName, string WindowTitle, IntPtr Handle, uint ProcessId);
    public sealed record WindowSnapshot(IntPtr Handle, Rectangle Bounds, string Title, bool IsMinimized);

    internal sealed record Target(string? Path, string? AppId)
    {
        public static Target Resolve(LauncherEntry entry) => entry.TargetType switch
        {
            LauncherTargetType.FilePath => new(ResolveExecutablePath(entry.TargetPath), null),
            LauncherTargetType.StoreApp => new(null, entry.TargetPath),
            LauncherTargetType.BrowserAppShortcut => new(null, GetShortcutAppUserModelId(entry.TargetPath)),
            _ => new(null, null)
        };

        public bool CanMatch => !string.IsNullOrWhiteSpace(Path) || !string.IsNullOrWhiteSpace(AppId);
    }

    // A scan lives for one discovery pass. Never retain process/window metadata between polls.
    internal sealed class Scan
    {
        private readonly Dictionary<string, List<IntPtr>> _byPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<IntPtr>> _byApp = new(StringComparer.OrdinalIgnoreCase);

        public Scan(IEnumerable<Target> targets)
        {
            foreach (var target in targets)
            {
                if (!string.IsNullOrWhiteSpace(target.Path)) _byPath.TryAdd(target.Path, []);
                if (!string.IsNullOrWhiteSpace(target.AppId)) _byApp.TryAdd(target.AppId, []);
            }
            if (_byPath.Count + _byApp.Count == 0) return;
            var paths = new Dictionary<uint, string?>();
            EnumWindows((handle, unused) =>
            {
                if (!IsWindowVisible(handle)) return true;
                if (_byPath.Count > 0)
                {
                    var pid = GetOwnerProcessId(handle);
                    if (pid != 0 && !paths.ContainsKey(pid)) paths[pid] = GetProcessImagePath(pid);
                    if (pid != 0 && paths[pid] is { } path && _byPath.TryGetValue(path, out var matches))
                        matches.Add(handle);
                }
                if (_byApp.Count > 0)
                {
                    // Require the exact shell identity. A browser tab title is not an app ID.
                    var appId = GetWindowAppUserModelId(handle);
                    if (!string.IsNullOrWhiteSpace(appId))
                    {
                        if (_byApp.TryGetValue(appId, out var matches)) matches.Add(handle);
                    }
                    else EnumChildWindows(handle, (child, data) =>
                    {
                        var id = GetWindowAppUserModelId(child);
                        if (id is not null && _byApp.TryGetValue(id, out var found) && !found.Contains(handle))
                            found.Add(handle);
                        return true;
                    }, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
        }

        public IReadOnlyList<IntPtr> Handles(Target target)
        {
            if (target.Path is not null && _byPath.TryGetValue(target.Path, out var paths)) return paths;
            if (target.AppId is not null && _byApp.TryGetValue(target.AppId, out var apps)) return apps;
            return [];
        }

        public IEnumerable<WindowSnapshot> Snapshots(Target target)
        {
            var windows = new List<WindowSnapshot>();
            foreach (var handle in Handles(target))
                if (GetWindowRect(handle, out var bounds))
                    windows.Add(new(handle, GetVisibleFrameBounds(handle, bounds), GetWindowCaption(handle), IsIconic(handle)));
            return windows.OrderByDescending(window => !string.IsNullOrWhiteSpace(window.Title))
                .ThenByDescending(window => window.Bounds.Width * (long)window.Bounds.Height);
        }
    }

    public static IReadOnlyList<IntPtr> FindMatchingWindows(LauncherEntry entry)
    {
        var target = Target.Resolve(entry);
        return new Scan([target]).Handles(target);
    }

    public static string? PlaceWindow(IntPtr handle, int xPercent, int yPercent, int widthPercent, int heightPercent, CapturedFrame? capture = null)
    {
        if (!IsWindow(handle)) return "The app window closed before it could be arranged.";
        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.FromHandle(handle).WorkingArea;
        var width = Math.Max(240, (int)Math.Round(area.Width * Math.Clamp(widthPercent, 1, 100) / 100d));
        var height = Math.Max(180, (int)Math.Round(area.Height * Math.Clamp(heightPercent, 1, 100) / 100d));
        width = Math.Min(width, area.Width); height = Math.Min(height, area.Height);
        var x = area.Left + Math.Min((int)Math.Round(area.Width * Math.Clamp(xPercent, 0, 99) / 100d), area.Width - width);
        var y = area.Top + Math.Min((int)Math.Round(area.Height * Math.Clamp(yPercent, 0, 99) / 100d), area.Height - height);
        if (capture?.Bounds(area) is { Width: > 0, Height: > 0 } exact)
            (x, y, width, height) = (exact.X, exact.Y, exact.Width, exact.Height);
        ShowWindow(handle, SwRestore);
        GetWindowRect(handle, out var outerBefore);
        var visibleBefore = GetVisibleFrameBounds(handle, outerBefore);
        // GetWindowRect includes invisible resize borders on modern Windows.
        // Compensate so the visible frame aligns to the canvas cell and screen edge.
        var leftInset = Math.Max(0, visibleBefore.Left - outerBefore.Left);
        var topInset = Math.Max(0, visibleBefore.Top - outerBefore.Top);
        var rightInset = Math.Max(0, outerBefore.Right - visibleBefore.Right);
        var bottomInset = Math.Max(0, outerBefore.Bottom - visibleBefore.Bottom);
        var setX = x - leftInset; var setY = y - topInset;
        var setWidth = width + leftInset + rightInset; var setHeight = height + topInset + bottomInset;
        if (!SetWindowPos(handle, IntPtr.Zero, setX, setY, setWidth, setHeight, 0x0014))
        {
            var error = Marshal.GetLastWin32Error();
            return $"Windows could not move or resize this app (error {error}). Try running QuickMacro with the same permission level as the app.";
        }
        if (GetWindowRect(handle, out var actual))
        {
            var visibleActual = GetVisibleFrameBounds(handle, actual);
            // Many apps (Discord included) enforce a minimum or fixed window size.
            // Keep a window in its workspace when it accepts the position, even if
            // its own sizing rules reject our requested dimensions.
            if (Math.Abs(visibleActual.Left - x) > 12 || Math.Abs(visibleActual.Top - y) > 12)
                return $"The app did not accept the requested window position. Windows reports its visible frame at {visibleActual.Left}, {visibleActual.Top} instead of {x}, {y}. Try running QuickMacro with the same permission level as the app.";
        }
        return null;
    }

    /// <summary>Raises a placed workspace window without changing its layout rectangle.</summary>
    public static void RaiseWindow(IntPtr handle)
    {
        if (!IsWindow(handle)) return;
        ShowWindowAsync(handle, SwRestore);
        SetWindowPos(handle, HwndTop, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow | SwpNoActivate);
        BringWindowToTop(handle);
    }

    /// <summary>Creates and switches to a Windows virtual desktop using the built-in Win+Ctrl+D shortcut.</summary>
    public static void CreateAndSwitchToNewVirtualDesktop()
    {
        const byte vkLWin = 0x5B, vkControl = 0x11, vkD = 0x44;
        keybd_event(vkLWin, 0, 0, UIntPtr.Zero);
        keybd_event(vkControl, 0, 0, UIntPtr.Zero);
        keybd_event(vkD, 0, 0, UIntPtr.Zero);
        keybd_event(vkD, 0, KeyEventKeyUp, UIntPtr.Zero);
        keybd_event(vkControl, 0, KeyEventKeyUp, UIntPtr.Zero);
        keybd_event(vkLWin, 0, KeyEventKeyUp, UIntPtr.Zero);
    }

    public static void ActivateWindow(IntPtr handle)
    {
        if (!IsWindow(handle)) return;
        ShowWindowAsync(handle, SwRestore);
        BringWindowToTop(handle);
        SetForegroundWindow(handle);
    }

    public static bool IsMinimized(IntPtr handle) => IsWindow(handle) && IsIconic(handle);

    public static void MinimizeWindow(IntPtr handle)
    {
        if (IsWindow(handle) && !ShowWindowAsync(handle, SwMinimize))
            PostMessage(handle, WmSysCommand, ScMinimize, IntPtr.Zero);
    }

    public static void CloseWindow(IntPtr handle)
    {
        if (IsWindow(handle)) PostMessage(handle, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    public static void CloseCurrentVirtualDesktop()
    {
        const byte vkLWin = 0x5B, vkControl = 0x11, vkF4 = 0x73;
        keybd_event(vkLWin, 0, 0, UIntPtr.Zero);
        keybd_event(vkControl, 0, 0, UIntPtr.Zero);
        keybd_event(vkF4, 0, 0, UIntPtr.Zero);
        keybd_event(vkF4, 0, KeyEventKeyUp, UIntPtr.Zero);
        keybd_event(vkControl, 0, KeyEventKeyUp, UIntPtr.Zero);
        keybd_event(vkLWin, 0, KeyEventKeyUp, UIntPtr.Zero);
    }

    public static bool IsOnCurrentVirtualDesktop(IntPtr handle)
    {
        IVirtualDesktopManager? manager = null;
        try
        {
            manager = (IVirtualDesktopManager)new VirtualDesktopManager();
            return manager.IsWindowOnCurrentVirtualDesktop(handle, out var onCurrentDesktop) >= 0 && onCurrentDesktop;
        }
        catch { return false; }
        finally { if (manager is not null) Marshal.ReleaseComObject(manager); }
    }

    public static bool IsOpen(IntPtr handle) => IsWindow(handle);

    public static Guid? GetForegroundDesktopId() => GetVirtualDesktopId(GetForegroundWindow());

    public static Guid? GetVirtualDesktopId(IntPtr handle)
    {
        if (!IsWindow(handle)) return null;
        IVirtualDesktopManager? manager = null;
        try
        {
            manager = (IVirtualDesktopManager)new VirtualDesktopManager();
            return manager.GetWindowDesktopId(handle, out var id) >= 0 && id != Guid.Empty ? id : null;
        }
        catch { return null; }
        finally { if (manager is not null) Marshal.ReleaseComObject(manager); }
    }

    private static Rectangle GetVisibleFrameBounds(IntPtr handle, NativeRect fallback)
    {
        var result = DwmGetWindowAttribute(handle, 9, out var visible, Marshal.SizeOf<NativeRect>());
        return result == 0 && visible.Right > visible.Left && visible.Bottom > visible.Top
            ? Rectangle.FromLTRB(visible.Left, visible.Top, visible.Right, visible.Bottom)
            : Rectangle.FromLTRB(fallback.Left, fallback.Top, fallback.Right, fallback.Bottom);
    }

    private const int SwMinimize = 6;
    private const int SwHide = 0;
    private const int SwRestore = 9;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private const uint WmSysCommand = 0x0112;
    private static readonly IntPtr ScMinimize = new(0xF020);
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint WmClose = 0x0010;
    private static readonly object HiddenWindowsLock = new();
    private static readonly Dictionary<Guid, List<HiddenWindow>> HiddenWindows = [];
    private static readonly Guid PropertyStoreId = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private static readonly PropertyKey AppUserModelIdKey = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    /// <summary>Applies a configured action to visible top-level windows. Returns true if a matching window was found.</summary>
    public static bool TryApply(LauncherEntry entry)
    {
        var previouslyHidden = TakeHiddenWindows(entry.Id);
        previouslyHidden.RemoveAll(window => !IsSameWindow(window));
        if (entry.ShortcutAction == ShortcutAction.Minimize && previouslyHidden.Count > 0)
        {
            RestoreWindows(previouslyHidden, activateFirst: true);
            return true;
        }
        if (entry.ShortcutAction == ShortcutAction.Launch || entry.TargetType == LauncherTargetType.WebsiteUrl)
        {
            RestoreWindows(previouslyHidden, activateFirst: false);
            return false;
        }

        var windows = previouslyHidden.Select(window => window.Handle)
            .Concat(FindMatchingWindows(entry)).Distinct().ToList();

        // Enumerable.All returns true for an empty collection. With no running
        // window, the caller must continue to launch the app instead of trying
        // to restore windows[0].
        if (windows.Count == 0) return false;

        if (entry.ShortcutAction == ShortcutAction.Minimize)
        {
            // Treat the same shortcut as a toggle: minimize visible instances, and
            // restore/foreground one when every matching instance is already minimized.
            if (windows.All(IsIconic))
            {
                foreach (var window in windows) ShowWindowAsync(window, SwRestore);
                SetForegroundWindow(windows[0]);
            }
            else
            {
                if (entry.MinimizeToSystemTray)
                {
                    HideWindowsInTray(entry, windows);
                }
                else foreach (var window in windows)
                {
                    // Some applications ignore an asynchronous show-state request.
                    // Queue the standard system minimize command as a fallback too.
                    if (!ShowWindowAsync(window, SwMinimize)) PostMessage(window, WmSysCommand, ScMinimize, IntPtr.Zero);
                }
            }
        }
        else if (entry.ShortcutAction == ShortcutAction.Close)
            foreach (var window in windows) PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);
        // A matching window means the configured action was handled. Do not launch a
        // second copy just because ShowWindowAsync reports its prior visibility state.
        return windows.Count > 0;
    }

    public static IReadOnlyList<HiddenWindow> GetHiddenWindows()
    {
        lock (HiddenWindowsLock)
        {
            foreach (var entry in HiddenWindows.ToArray())
            {
                entry.Value.RemoveAll(window => !IsSameWindow(window));
                if (entry.Value.Count == 0) HiddenWindows.Remove(entry.Key);
            }
            return HiddenWindows.Values.SelectMany(windows => windows).ToArray();
        }
    }

    public static void RestoreHiddenWindow(IntPtr handle)
    {
        HiddenWindow? hidden = null;
        lock (HiddenWindowsLock)
        {
            foreach (var entry in HiddenWindows.ToArray())
            {
                var index = entry.Value.FindIndex(window => window.Handle == handle);
                if (index < 0) continue;
                hidden = entry.Value[index];
                entry.Value.RemoveAt(index);
                if (entry.Value.Count == 0) HiddenWindows.Remove(entry.Key);
                break;
            }
        }

        if (hidden is not null && IsSameWindow(hidden))
        {
            ShowWindowAsync(hidden.Handle, SwRestore);
            SetForegroundWindow(hidden.Handle);
        }
    }

    public static void RestoreAllHiddenWindows()
    {
        List<HiddenWindow> hidden;
        lock (HiddenWindowsLock)
        {
            hidden = HiddenWindows.Values.SelectMany(windows => windows).ToList();
            HiddenWindows.Clear();
        }
        RestoreWindows(hidden, activateFirst: true);
    }

    public static void RestoreHiddenWindowsForEntry(Guid entryId)
    {
        var hidden = TakeHiddenWindows(entryId);
        RestoreWindows(hidden, activateFirst: false);
    }

    private static List<HiddenWindow> TakeHiddenWindows(Guid entryId)
    {
        lock (HiddenWindowsLock)
        {
            if (!HiddenWindows.Remove(entryId, out var windows)) return [];
            return windows;
        }
    }

    private static void HideWindowsInTray(LauncherEntry entry, IEnumerable<IntPtr> windows)
    {
        var hidden = windows.Where(IsWindow).Distinct()
            .Select(handle => new HiddenWindow(entry.Id, entry.Name, GetWindowCaption(handle), handle, GetOwnerProcessId(handle)))
            .ToList();
        foreach (var window in hidden) ShowWindowAsync(window.Handle, SwHide);
        if (hidden.Count == 0) return;

        lock (HiddenWindowsLock)
        {
            if (!HiddenWindows.TryGetValue(entry.Id, out var current)) HiddenWindows[entry.Id] = current = [];
            foreach (var window in hidden)
                if (current.All(existing => existing.Handle != window.Handle)) current.Add(window);
        }
    }

    internal static uint GetOwnerProcessId(IntPtr handle)
    {
        GetWindowThreadProcessId(handle, out var processId);
        return processId;
    }

    private static bool IsSameWindow(HiddenWindow window)
        => window.ProcessId != 0 && IsWindow(window.Handle) && GetOwnerProcessId(window.Handle) == window.ProcessId;

    private static void RestoreWindows(IEnumerable<HiddenWindow> windows, bool activateFirst)
    {
        var ordered = windows.Where(IsSameWindow).ToArray();
        foreach (var window in ordered) ShowWindowAsync(window.Handle, SwRestore);
        if (activateFirst && ordered.Length > 0) SetForegroundWindow(ordered[0].Handle);
    }

    private static string? GetProcessImagePath(uint processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process.IsInvalid) return null;
        var buffer = new System.Text.StringBuilder(512);
        var size = (uint)buffer.Capacity;
        if (QueryFullProcessImageName(process, 0, buffer, ref size)) return buffer.ToString();
        if (Marshal.GetLastWin32Error() != 122) return null;
        buffer.EnsureCapacity(32768);
        size = (uint)buffer.Capacity;
        return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : null;
    }

    private static string? ResolveExecutablePath(string targetPath)
    {
        try
        {
            if (!string.Equals(Path.GetExtension(targetPath), ".lnk", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(Environment.ExpandEnvironmentVariables(targetPath));
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return null;
            object? shell = null; object? shortcut = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                if (shell is null) return null;
                dynamic shellObject = shell;
                shortcut = shellObject.CreateShortcut(targetPath);
                dynamic shortcutObject = shortcut;
                string path = shortcutObject.TargetPath;
                return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));
            }
            finally
            {
                if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
                if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
            }
        }
        catch { return null; }
    }

    private static string? GetWindowAppUserModelId(IntPtr window)
    {
        IPropertyStore? store = null;
        PropVariant value = default;
        try
        {
            var propertyStoreId = PropertyStoreId;
            if (SHGetPropertyStoreForWindow(window, ref propertyStoreId, out store) < 0 || store is null) return null;
            var key = AppUserModelIdKey;
            if (store.GetValue(ref key, out value) < 0 || value.Type != 31) return null; // VT_LPWSTR
            return Marshal.PtrToStringUni(value.Pointer);
        }
        catch { return null; }
        finally
        {
            PropVariantClear(ref value);
            if (store is not null) Marshal.ReleaseComObject(store);
        }
    }

    private static string? GetShortcutAppUserModelId(string shortcutPath)
    {
        IPropertyStore? store = null;
        PropVariant value = default;
        try
        {
            var iid = PropertyStoreId;
            if (SHGetPropertyStoreFromParsingName(shortcutPath, IntPtr.Zero, 0, ref iid, out store) < 0 || store is null) return null;
            var key = AppUserModelIdKey;
            if (store.GetValue(ref key, out value) < 0 || value.Type != 31) return null;
            return Marshal.PtrToStringUni(value.Pointer);
        }
        catch { return null; }
        finally
        {
            PropVariantClear(ref value);
            if (store is not null) Marshal.ReleaseComObject(store);
        }
    }

    private static string GetWindowCaption(IntPtr window)
    {
        var length = GetWindowTextLength(window);
        if (length <= 0) return string.Empty;
        var caption = new System.Text.StringBuilder(length + 1);
        return GetWindowText(window, caption, caption.Capacity) > 0 ? caption.ToString() : string.Empty;
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsCallback callback, IntPtr lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int size);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, System.Text.StringBuilder imageName, ref uint size);
    [DllImport("shell32.dll", PreserveSig = true)] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, out IPropertyStore propertyStore);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)] private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, uint flags, ref Guid iid, out IPropertyStore propertyStore);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant propVariant);

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
        [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
    }

    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"), ClassInterface(ClassInterfaceType.None)]
    private class VirtualDesktopManager { }

    private delegate bool EnumWindowsCallback(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    private sealed class SafeProcessHandle : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
    {
        private SafeProcessHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint propertyCount);
        [PreserveSig] int GetAt(uint propertyIndex, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
        public PropertyKey(Guid formatId, uint propertyId) { FormatId = formatId; PropertyId = propertyId; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }
}
