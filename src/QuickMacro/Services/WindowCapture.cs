using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using QuickMacro.Models;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("QuickMacro.Tests")]

namespace QuickMacro.Services;

public static partial class WindowActionService
{
    private const int ExtendedStyle = -20, ToolWindow = 0x80, NoActivate = 0x08000000;
    private const int Cloaked = 14, Owner = 4;

    public static List<WorkspaceItem> CaptureWindows() => CaptureWindows(null);

    // Tests can isolate their own native windows on a shared Windows runner.
    internal static List<WorkspaceItem> CaptureWindows(IReadOnlySet<IntPtr>? testWindows)
    {
        if (Screen.PrimaryScreen is not { } screen) return [];
        var windows = new List<(LauncherEntry Target, Rectangle Frame)>();
        var handles = new Dictionary<Guid, IntPtr>();
        EnumWindows((hwnd, unused) =>
        {
            var pid = GetOwnerProcessId(hwnd);
            if (testWindows is null ? pid == Environment.ProcessId : !testWindows.Contains(hwnd)) return true;
            if (pid == 0 || !IsWindowVisible(hwnd) || IsIconic(hwnd)
                || GetWindow(hwnd, Owner) != IntPtr.Zero
                || (GetWindowLongW(hwnd, ExtendedStyle) & (ToolWindow | NoActivate)) != 0
                || ReadDwmFlag(hwnd, Cloaked, out var cloaked, sizeof(int)) != 0 || cloaked != 0
                || GetWindowTextLength(hwnd) <= 0
                || !GetWindowRect(hwnd, out var bounds)) return true;

            var frame = GetVisibleFrameBounds(hwnd, bounds);
            if (!frame.IntersectsWith(screen.WorkingArea) || GetProcessImagePath(pid) is not { } path) return true;
            var name = Path.GetFileNameWithoutExtension(path);
            if (name is "ShellExperienceHost" or "StartMenuExperienceHost" or "SearchHost" or "TextInputHost") return true;
            var id = GetWindowAppUserModelId(hwnd);
            var packaged = id?.Contains('!') == true;
            if (!packaged && name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)) return true;
            var entry = new LauncherEntry
            {
                Name = packaged ? id!.Split('!')[0].Split('_')[0] : name,
                TargetPath = packaged ? id! : path,
                TargetType = packaged ? LauncherTargetType.StoreApp : LauncherTargetType.FilePath
            };
            handles.Add(entry.Id, hwnd);
            windows.Add((entry, frame));
            return true;
        }, IntPtr.Zero);
        var items = VisibleLayout(screen.WorkingArea, windows);
        foreach (var item in items) item.LiveWindow = handles[item.Target!.Id];
        return items;
    }

    internal static List<WorkspaceItem> VisibleLayout(Rectangle area,
        IEnumerable<(LauncherEntry Target, Rectangle Frame)> windows)
    {
        // Walk front to back. Two snapped windows can jointly hide a third.
        using var uncovered = new Region(area);
        using var identity = new Matrix();
        var items = new List<WorkspaceItem>();
        foreach (var (target, frame) in windows)
        {
            var rect = Rectangle.Intersect(area, frame);
            if (rect.Width <= 0 || rect.Height <= 0) continue;
            using var exposed = uncovered.Clone();
            exposed.Intersect(rect);
            uncovered.Exclude(rect);
            if (!exposed.GetRegionScans(identity).Any(r => r.Width >= 32 && r.Height >= 32)) continue;
            int X(int x) => (int)Math.Round(100d * (x - area.Left) / area.Width);
            int Y(int y) => (int)Math.Round(100d * (y - area.Top) / area.Height);
            var left = X(rect.Left);
            var top = Y(rect.Top);
            if (X(rect.Right) <= left || Y(rect.Bottom) <= top) continue;
            items.Add(new WorkspaceItem { Target = target, X = left, Y = top,
                Capture = new CapturedFrame(rect.Left - area.Left, rect.Top - area.Top,
                    rect.Right - area.Left, rect.Bottom - area.Top, area.Width, area.Height),
                Width = X(rect.Right) - left, Height = Y(rect.Bottom) - top });
            if (items.Count == 144) break;
        }
        items.Reverse(); // The preview draws the frontmost window last.
        return items;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hwnd, int index);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int ReadDwmFlag(IntPtr hwnd, int attribute, out int value, int size);
}
