using System.Runtime.InteropServices;

namespace QuickMacro.Services;

public sealed record BrowserAppChoice(string Name, string ShortcutPath, string BrowserName)
{
    public override string ToString() => $"{Name}  ·  {BrowserName}";
}

public static class BrowserAppCatalog
{
    public static IReadOnlyList<BrowserAppChoice> GetInstalledApps()
    {
        var shortcuts = EnumerateShortcutPaths();
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return [];
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null) return [];
            dynamic shellObject = shell;
            var choices = new List<BrowserAppChoice>();
            foreach (var shortcutPath in shortcuts)
            {
                object? shortcut = null;
                try
                {
                    shortcut = shellObject.CreateShortcut(shortcutPath);
                    dynamic link = shortcut;
                    string target = link.TargetPath;
                    string arguments = link.Arguments;
                    var choice = Classify(shortcutPath, target, arguments);
                    if (choice is not null) choices.Add(choice);
                }
                catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                finally { if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut); }
            }
            return choices.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        finally { if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell); }
    }

    internal static BrowserAppChoice? Classify(string shortcutPath, string target, string arguments)
    {
        var browser = FindBrowserName(target);
        if (browser is null) return null;
        var parent = Path.GetFileName(Path.GetDirectoryName(shortcutPath)) ?? "";
        if (!parent.Contains("Apps", StringComparison.OrdinalIgnoreCase) &&
            !arguments.Contains("--app", StringComparison.OrdinalIgnoreCase)) return null;
        return new BrowserAppChoice(Path.GetFileNameWithoutExtension(shortcutPath), shortcutPath, browser);
    }

    internal static IEnumerable<string> EnumerateShortcutPaths()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            // Skip inaccessible subdirectories and junctions without abandoning a whole root.
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            string[] paths;
            try { paths = Directory.GetFiles(root, "*.lnk", options); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
            foreach (var path in paths)
                if (seen.Add(path)) yield return path;
        }
    }

    private static string? FindBrowserName(string targetPath)
    {
        var executable = Path.GetFileName(targetPath) ?? "";
        if (executable.Equals("brave.exe", StringComparison.OrdinalIgnoreCase) || executable.Equals("brave_proxy.exe", StringComparison.OrdinalIgnoreCase)) return "Brave";
        if (executable.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase) || executable.Equals("chrome_proxy.exe", StringComparison.OrdinalIgnoreCase)) return "Chrome";
        if (executable.Equals("msedge.exe", StringComparison.OrdinalIgnoreCase) || executable.Equals("msedge_proxy.exe", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        return null;
    }
}
