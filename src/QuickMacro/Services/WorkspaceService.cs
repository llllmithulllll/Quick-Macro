using QuickMacro.Models;

namespace QuickMacro.Services;

public sealed class WorkspaceService(LauncherService launcher)
{
    private readonly SemaphoreSlim _operation = new(1, 1);
    private sealed record Member(IntPtr Handle, uint Pid, WindowActionService.Target Target);
    private sealed record Session(Guid? Desktop, Member[] Members);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Workspace, Session> _sessions = new();

    public Task<IReadOnlyList<string>> LaunchAsync(Workspace workspace, IReadOnlyCollection<LauncherEntry> entries)
        => RunExclusiveAsync(() => LaunchCoreAsync(workspace, entries.ToArray()));

    public Task<IReadOnlyList<string>> HandleShortcutAsync(Workspace workspace, IReadOnlyCollection<LauncherEntry> entries)
        => RunExclusiveAsync(() => HandleShortcutCoreAsync(workspace, entries.ToArray()));

    private async Task<IReadOnlyList<string>> RunExclusiveAsync(Func<Task<IReadOnlyList<string>>> action)
    {
        if (!await _operation.WaitAsync(0)) return ["A workspace is already being arranged. Try again when it finishes."];
        try { return await action(); }
        finally { _operation.Release(); }
    }

    private async Task<IReadOnlyList<string>> HandleShortcutCoreAsync(Workspace workspace, IReadOnlyCollection<LauncherEntry> entries)
    {
        if (workspace.RepeatAction == WorkspaceRepeatAction.Launch)
            return await LaunchCoreAsync(workspace, entries);

        if (!_sessions.TryGetValue(workspace, out var session))
            return await LaunchCoreAsync(workspace, entries);

        var targets = workspace.Items.Select(item => item.Target ?? entries.FirstOrDefault(e => e.Id == item.EntryId))
            .OfType<LauncherEntry>().Select(WindowActionService.Target.Resolve).ToHashSet();
        var scan = new WindowActionService.Scan(targets);
        var windows = session.Members.Where(m => m.Pid != 0 && targets.Contains(m.Target)
            && WindowActionService.GetOwnerProcessId(m.Handle) == m.Pid && scan.Handles(m.Target).Contains(m.Handle))
            .Select(m => m.Handle).ToArray();
        if (windows.Length == 0)
        {
            if (session.Members.Any(m => m.Pid != 0 && WindowActionService.GetOwnerProcessId(m.Handle) == m.Pid))
                return ["Cannot verify the original windows. Use Launch to arrange the workspace again."];
            _sessions.Remove(workspace);
            return await LaunchCoreAsync(workspace, entries);
        }
        if (windows.Any(handle => !WindowActionService.IsOnCurrentVirtualDesktop(handle)))
            return ["Switch to the workspace desktop before using its shortcut again."];

        if (workspace.RepeatAction == WorkspaceRepeatAction.MinimizeRestore)
        {
            if (windows.All(WindowActionService.IsMinimized))
            {
                foreach (var handle in windows.Reverse()) WindowActionService.ActivateWindow(handle);
                return [];
            }
            foreach (var handle in windows) WindowActionService.MinimizeWindow(handle);
            return [];
        }

        if (workspace.RepeatAction == WorkspaceRepeatAction.CloseApps)
        {
            foreach (var handle in windows) WindowActionService.CloseWindow(handle);
            return [];
        }

        if (windows.Length != session.Members.Length || !workspace.OpenOnNewDesktop || session.Desktop is not Guid expectedDesktop
            || !windows.All(handle => WindowActionService.GetVirtualDesktopId(handle) == expectedDesktop))
            return ["Switch to the desktop created by this workspace before requesting its closure."];

        foreach (var handle in windows) WindowActionService.CloseWindow(handle);
        // Allow save/confirmation dialogs; never move a still-open app to another desktop.
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (windows.Any(WindowActionService.IsOpen) && timer.Elapsed < TimeSpan.FromSeconds(5))
            await Task.Delay(250);
        if (windows.Any(WindowActionService.IsOpen))
            return ["Some workspace apps are still open. The desktop was left intact."];
        if (WindowActionService.GetForegroundDesktopId() != expectedDesktop)
            return ["The original workspace desktop could not be verified. Close it manually if needed."];
        WindowActionService.CloseCurrentVirtualDesktop();
        _sessions.Remove(workspace);
        return [];
    }

    private async Task<IReadOnlyList<string>> LaunchCoreAsync(Workspace workspace, IReadOnlyCollection<LauncherEntry> entries)
    {
        var errors = new List<string>();
        var items = workspace.Items.ToArray();
        var currentDesktopOnly = workspace.OpenOnNewDesktop;
        var entriesById = entries.ToDictionary(entry => entry.Id);
        var resolved = new Dictionary<WorkspaceItem, WindowActionService.Target>();
        var members = new Dictionary<IntPtr, Member>();
        _sessions.Remove(workspace);
        var usedWindows = new HashSet<IntPtr>();
        var windowsToPlace = new List<(IntPtr Handle, WorkspaceItem Item, string Name)>();

        Guid? createdDesktop = null;
        if (workspace.OpenOnNewDesktop)
        {
            var previousDesktop = WindowActionService.GetForegroundDesktopId();
            WindowActionService.CreateAndSwitchToNewVirtualDesktop();
            // Give Explorer time to create the desktop and finish switching before
            // app matching or launching starts.
            await Task.Delay(900);
            var current = WindowActionService.GetForegroundDesktopId();
            if (current.HasValue && previousDesktop.HasValue)
            {
                if (current == previousDesktop) return ["Windows did not switch to a new desktop; no apps were launched."];
                createdDesktop = current;
            }
        }

        bool IsEligibleWindow(IntPtr handle) => !currentDesktopOnly ||
            (WindowActionService.IsOnCurrentVirtualDesktop(handle) &&
                (!createdDesktop.HasValue || WindowActionService.GetVirtualDesktopId(handle) == createdDesktop));
        var pending = new List<(LauncherEntry Entry, WorkspaceItem Item)>();
        foreach (var item in items)
        {
            var entry = item.Target ?? entriesById.GetValueOrDefault(item.EntryId);
            if (entry is null) { errors.Add($"{workspace.Name}: missing workspace app."); continue; }
            WindowActionService.RestoreHiddenWindowsForEntry(entry.Id);
            var target = WindowActionService.Target.Resolve(entry);
            if (!target.CanMatch) { errors.Add($"{entry.Name}: no reliable window identity. Check the shortcut."); continue; }
            resolved.Add(item, target);
        }
        var initial = new WindowActionService.Scan(resolved.Values);
        foreach (var (item, target) in resolved)
        {
            var entry = item.Target ?? entriesById[item.EntryId];
            try
            {
                var matches = initial.Snapshots(target).Where(s => !usedWindows.Contains(s.Handle)
                    && IsEligibleWindow(s.Handle));
                if (item.Capture is not null)
                {
                    // Prefer the captured frame while it lives. After restart use proximity, never document titles.
                    var area = Screen.PrimaryScreen?.WorkingArea ?? Rectangle.Empty;
                    var frame = item.Capture.Bounds(area) ?? Rectangle.Empty;
                    matches = matches.Where(s => !string.IsNullOrWhiteSpace(s.Title))
                        .OrderByDescending(s => s.Handle == item.LiveWindow)
                        .ThenBy(s => s.IsMinimized)
                        .ThenBy(s => Math.Abs((long)s.Bounds.Left - frame.Left) + Math.Abs((long)s.Bounds.Top - frame.Top));
                }
                var window = matches.Select(s => s.Handle).FirstOrDefault();
                if (window == IntPtr.Zero)
                {
                    await launcher.LaunchAsync(entry, preventDuplicates: false, forceLaunch: true);
                    pending.Add((entry, item));
                    continue;
                }
                members[window] = new(window, WindowActionService.GetOwnerProcessId(window), target);
                usedWindows.Add(window);
                windowsToPlace.Add((window, item, entry.Name));
            }
            catch (Exception ex) { errors.Add($"{entry.Name}: {ex.Message}"); }
        }

        // Launch missing programs before waiting. A single deadline bounds slow
        // or missing windows rather than accumulating a 25-second timeout per app.
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var stable = new Dictionary<WorkspaceItem, (WindowActionService.WindowSnapshot Window, TimeSpan Since)>();
        while (pending.Count > 0 && timer.Elapsed < TimeSpan.FromSeconds(25))
        {
            var scan = new WindowActionService.Scan(pending.Select(pair => resolved[pair.Item]));
            foreach (var (entry, item) in pending.ToArray())
            {
                var current = scan.Snapshots(resolved[item]).FirstOrDefault(snapshot =>
                    !usedWindows.Contains(snapshot.Handle) && !snapshot.IsMinimized &&
                    snapshot.Bounds.Width >= 120 && snapshot.Bounds.Height >= 90 &&
                    IsEligibleWindow(snapshot.Handle));
                if (current is null) { stable.Remove(item); continue; }
                if (!stable.TryGetValue(item, out var previous) || previous.Window.Handle != current.Handle || previous.Window.Bounds != current.Bounds)
                { stable[item] = (current, timer.Elapsed); continue; }
                if (timer.Elapsed - previous.Since < TimeSpan.FromSeconds(1)) continue;
                members[current.Handle] = new(current.Handle, WindowActionService.GetOwnerProcessId(current.Handle), resolved[item]);
                usedWindows.Add(current.Handle);
                windowsToPlace.Add((current.Handle, item, entry.Name));
                pending.Remove((entry, item));
            }
            if (pending.Count > 0) await Task.Delay(300);
        }
        foreach (var (entry, _) in pending) errors.Add($"Could not find a stable window for {entry.Name} after launching it.");
        if (windowsToPlace.Count == 0) return errors;
        // Preserve configured layout/foreground ordering even when programs open at different speeds.
        windowsToPlace.Sort((left, right) => Array.IndexOf(items, left.Item).CompareTo(Array.IndexOf(items, right.Item)));

        // Launch all workspace members first. Some apps reposition or resize
        // themselves during startup, so arrange every visible frame in two passes
        // after all of them have finished opening.
        bool StillOwned(IntPtr handle) => members[handle].Pid != 0 &&
            WindowActionService.GetOwnerProcessId(handle) == members[handle].Pid && IsEligibleWindow(handle);
        var placementErrors = new Dictionary<IntPtr, string>();
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var (handle, item, name) in windowsToPlace)
            {
                if (!StillOwned(handle))
                { placementErrors[handle] = $"{name}: switched away from the workspace desktop."; continue; }
                var error = WindowActionService.PlaceWindow(handle, item.X, item.Y, item.Width, item.Height, item.UneditedCapture());
                if (error is null) placementErrors.Remove(handle);
                else placementErrors[handle] = $"{name}: {error}";
            }
            if (pass == 0) await Task.Delay(450);
        }
        errors.AddRange(placementErrors.Values);

        // Put workspace windows above unrelated windows after apps have completed
        // their own startup and layout changes. Activate the first configured app
        // last so the workspace opens with a predictable foreground window.
        var foregroundFirst = items.Any(i => i.Capture is not null) ? windowsToPlace.AsEnumerable().Reverse().ToList() : windowsToPlace;
        foreach (var (handle, _, _) in foregroundFirst.AsEnumerable().Reverse())
            if (StillOwned(handle)) WindowActionService.RaiseWindow(handle);
        if (windowsToPlace.Count > 0 && StillOwned(foregroundFirst[0].Handle))
            WindowActionService.ActivateWindow(foregroundFirst[0].Handle);

        var placed = windowsToPlace.Where(w => !placementErrors.ContainsKey(w.Handle) && StillOwned(w.Handle))
            .Select(w => members[w.Handle]).ToArray();
        if (placed.Length > 0) _sessions.Add(workspace, new Session(createdDesktop, placed));
        return errors;
    }

}
