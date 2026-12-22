using System.Diagnostics;
using QuickMacro.Models;
using System.Runtime.InteropServices;

namespace QuickMacro.Services;

public sealed class LauncherService
{
    // Only track live, observable processes when duplicate prevention is enabled.
    private readonly Dictionary<string, Process> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _inFlight = [];
    private bool _stopping;

    public Task LaunchAsync(LauncherEntry entry, bool preventDuplicates, bool forceLaunch = false)
    {
        lock (_inFlight)
            if (_stopping || !_inFlight.Add(entry.Id)) return Task.CompletedTask;
        return Task.Run(() =>
        {
            try { Launch(entry, preventDuplicates, forceLaunch); }
            finally
            {
                lock (_inFlight)
                {
                    _inFlight.Remove(entry.Id);
                    if (_stopping) WindowActionService.RestoreAllHiddenWindows();
                }
            }
        });
    }

    public void StopAndRestoreWindows()
    {
        lock (_inFlight) _stopping = true;
        WindowActionService.RestoreAllHiddenWindows();
    }

    private void Launch(LauncherEntry entry, bool preventDuplicates, bool forceLaunch)
    {
        var validation = ShortcutRules.ValidateEntry(entry);
        if (validation is not null) throw new InvalidOperationException(validation);
        if (!forceLaunch && WindowActionService.TryApply(entry)) return;
        var isFile = entry.TargetType is LauncherTargetType.FilePath or LauncherTargetType.BrowserAppShortcut;
        var target = isFile ? Environment.ExpandEnvironmentVariables(entry.TargetPath) : entry.TargetPath;
        if (isFile && !File.Exists(target))
            throw new FileNotFoundException($"Could not find {entry.Name}. Check its path and edit the entry.", target);

        var track = preventDuplicates && !forceLaunch && isFile;
        var key = track ? Path.GetFullPath(target) : null;
        var start = entry.TargetType == LauncherTargetType.StoreApp
            ? new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                $"shell:AppsFolder\\{target}") { UseShellExecute = true }
            : new ProcessStartInfo(target) { Arguments = isFile ? entry.Arguments ?? "" : "", UseShellExecute = true };
        if (isFile && !string.IsNullOrWhiteSpace(entry.WorkingDirectory))
            start.WorkingDirectory = Environment.ExpandEnvironmentVariables(entry.WorkingDirectory);

        if (!track)
        {
            // Shell activation can succeed without handing back a process (URLs, shortcuts).
            Process.Start(start)?.Dispose();
            return;
        }
        lock (_running)
        {
            if (_running.TryGetValue(key!, out var existing))
            {
                if (!existing.HasExited) return;
            }
            var process = Process.Start(start);
            if (process is null) return;
            _running[key!] = process;
            _ = ObserveExitAsync(key!, process);
        }
    }

    private async Task ObserveExitAsync(string key, Process process)
    {
        try { await process.WaitForExitAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally
        {
            lock (_running)
            {
                if (_running.TryGetValue(key, out var current) && ReferenceEquals(current, process))
                    _running.Remove(key);
                process.Dispose();
            }
        }
    }
}

public sealed record StoreAppChoice(string Name, string AppUserModelId)
{
    public override string ToString() => Name;
}

public static class StoreAppCatalog
{
    private const string AppsFolder = "shell:::{4234d49b-0245-4df3-b780-3893943456e1}";

    public static IReadOnlyList<StoreAppChoice> GetInstalledApps()
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("Windows Shell application listing is unavailable.");
        object? shell = null; object? folder = null; object? items = null;
        try
        {
            shell = Activator.CreateInstance(shellType) ?? throw new InvalidOperationException("Could not open Windows app list.");
            dynamic shellObject = shell;
            folder = shellObject.Namespace(AppsFolder);
            if (folder is null) throw new InvalidOperationException("Windows could not open the installed apps folder.");
            dynamic folderObject = folder;
            items = folderObject.Items();
            dynamic itemCollection = items;
            var count = (int)itemCollection.Count;
            var choices = new List<StoreAppChoice>();
            for (var i = 0; i < count; i++)
            {
                object? rawItem = null;
                try
                {
                    rawItem = itemCollection.Item(i);
                    dynamic item = rawItem;
                    string name = item.Name;
                    string appId = item.Path;
                    if (appId.Contains('!') && !string.IsNullOrWhiteSpace(name)) choices.Add(new StoreAppChoice(name, appId));
                }
                catch (Exception ex) when (ex is COMException or ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidOperationException) { }
                finally { if (rawItem is not null && Marshal.IsComObject(rawItem)) Marshal.FinalReleaseComObject(rawItem); }
            }
            return choices.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        finally
        {
            if (items is not null && Marshal.IsComObject(items)) Marshal.FinalReleaseComObject(items);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.FinalReleaseComObject(folder);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    public static bool IsInstalled(string appUserModelId) => GetInstalledApps().Any(a => string.Equals(a.AppUserModelId, appUserModelId, StringComparison.OrdinalIgnoreCase));
}
