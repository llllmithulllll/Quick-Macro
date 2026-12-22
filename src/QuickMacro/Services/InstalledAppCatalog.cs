using System.Runtime.InteropServices;
using QuickMacro.Models;

namespace QuickMacro.Services;

public sealed record InstalledAppChoice(string Name, string TargetPath, LauncherTargetType TargetType, string Arguments = "", string WorkingDirectory = "")
{
    public string DisplayName => $"{Name}   ·   {LauncherTargetTypeLabels.Get(TargetType)}";
    public override string ToString() => DisplayName;
}

public static class InstalledAppCatalog
{
    public static IReadOnlyList<InstalledAppChoice> GetInstalledApps()
    {
        var choices = new Dictionary<string, InstalledAppChoice>(StringComparer.OrdinalIgnoreCase);
        var links = BrowserAppCatalog.EnumerateShortcutPaths();
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is not null)
        {
            object? shell = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                if (shell is not null)
                {
                    dynamic shellObject = shell;
                    foreach (var path in links)
                    {
                        object? shortcut = null;
                        try
                        {
                            shortcut = shellObject.CreateShortcut(path);
                            dynamic link = shortcut;
                            string target = link.TargetPath;
                            string arguments = link.Arguments;
                            if (BrowserAppCatalog.Classify(path, target, arguments) is { } browser)
                                choices[path] = new InstalledAppChoice(browser.Name, path, LauncherTargetType.BrowserAppShortcut);
                            else if (TryReadAppUserModelId(arguments, out var appUserModelId))
                                choices["store:" + appUserModelId] = new InstalledAppChoice(Path.GetFileNameWithoutExtension(path), appUserModelId, LauncherTargetType.StoreApp);
                            else if (!string.IsNullOrWhiteSpace(target))
                            {
                                var name = Path.GetFileNameWithoutExtension(path);
                                choices[path] = new InstalledAppChoice(name, path, LauncherTargetType.FilePath);
                            }
                        }
                        catch (Exception ex) when (ex is COMException or IOException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                        finally { if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut); }
                    }
                }
            }
            finally { if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell); }
        }

        try
        {
            foreach (var app in StoreAppCatalog.GetInstalledApps())
                choices["store:" + app.AppUserModelId] = new InstalledAppChoice(app.Name, app.AppUserModelId, LauncherTargetType.StoreApp);
        }
        catch { /* Keep the Start Menu/Desktop results if the Store catalog is unavailable. */ }
        return choices.Values.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    // Shell automation is apartment-threaded. Keep expensive discovery off the UI
    // thread while preserving STA access to Windows Shell COM objects.
    public static Task<IReadOnlyList<InstalledAppChoice>> GetInstalledAppsAsync()
    {
        var completion = new TaskCompletionSource<IReadOnlyList<InstalledAppChoice>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { completion.SetResult(GetInstalledApps()); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task;
    }

    private static bool TryReadAppUserModelId(string arguments, out string appUserModelId)
    {
        const string prefix = "shell:AppsFolder\\";
        appUserModelId = "";
        var start = arguments.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return false;
        start += prefix.Length;
        var end = arguments.IndexOfAny(['"', '\'', ' ', '\t'], start);
        appUserModelId = (end < 0 ? arguments[start..] : arguments[start..end]).TrimEnd('"', '\'');
        return appUserModelId.Contains('!') && appUserModelId.Length < 300;
    }
}
