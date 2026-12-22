using System.Text.Json;
using QuickMacro.Models;

namespace QuickMacro.Services;

public sealed record ConfigurationLoadResult(AppConfiguration Configuration, string? Warning);

public class ConfigurationRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public virtual string DirectoryPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickMacro");
    public virtual string FilePath => Path.Combine(DirectoryPath, "config.json");

    private string? _committed;
    private bool _readOnly;

    public ConfigurationLoadResult Load()
    {
        _readOnly = false;
        var result = ReadConfiguration();
        _committed = JsonSerializer.Serialize(result.Configuration, JsonOptions);
        return result;
    }

    private ConfigurationLoadResult ReadConfiguration()
    {
        if (!File.Exists(FilePath)) return new(new AppConfiguration(), null);
        try
        {
            var config = JsonSerializer.Deserialize<AppConfiguration>(File.ReadAllText(FilePath), JsonOptions)
                ?? throw new InvalidDataException("The configuration is empty.");
            config.Entries ??= [];
            config.Workspaces ??= [];
            config.Settings ??= new AppSettings();
            _readOnly = config.SchemaVersion is < 0 or > 1;
            CheckSchema(config);
            var warning = false;
            var ids = new HashSet<Guid>();
            var shortcuts = new HashSet<ShortcutBinding>();
            foreach (var entry in config.Entries)
            {
                if (entry is null) continue;
                entry.Arguments ??= "";
                entry.WorkingDirectory ??= "";
                if (!Enum.IsDefined(entry.TargetType)) entry.TargetType = LauncherTargetType.FilePath;
                if (!Enum.IsDefined(entry.ShortcutAction)) entry.ShortcutAction = ShortcutAction.Launch;
            }
            warning |= config.Entries.RemoveAll(entry => entry is null || ShortcutRules.ValidateEntry(entry) is not null || !ids.Add(entry.Id)) > 0;
            foreach (var entry in config.Entries.Where(e => e.Enabled && e.Shortcut is not null))
                if (!shortcuts.Add(entry.Shortcut!)) { entry.Enabled = false; warning = true; }

            var removedWorkspaces = config.Workspaces.RemoveAll(workspace =>
            {
                if (workspace is null || workspace.Id == Guid.Empty || ids.Contains(workspace.Id) || workspace.Items is null) return true;
                var seenItems = new HashSet<Guid>();
                if (workspace.Items.RemoveAll(item => !IsValidWorkspaceItem(item, config.Entries)
                    || !seenItems.Add(item.EntryId != Guid.Empty ? item.EntryId : item.Target!.Id)) > 0) warning = true;
                if (!Enum.IsDefined(workspace.RepeatAction) || (!workspace.OpenOnNewDesktop && workspace.RepeatAction == WorkspaceRepeatAction.CloseAppsAndDesktop))
                { workspace.RepeatAction = WorkspaceRepeatAction.Launch; warning = true; }
                if (ValidateWorkspace(workspace, config.Entries) is not null) return true;
                ids.Add(workspace.Id);
                var targetIds = workspace.Items.Where(item => item.Target is not null).Select(item => item.Target!.Id).ToArray();
                if (targetIds.Any(ids.Contains)) return true;
                ids.UnionWith(targetIds);
                if (workspace.Enabled && !shortcuts.Add(workspace.Shortcut!)) { workspace.Enabled = false; warning = true; }
                return false;
            });
            warning |= removedWorkspaces > 0;
            if (config.Settings.ThemeMode is not ("System" or "Light" or "Dark")) config.Settings.ThemeMode = "System";
            config.SchemaVersion = 1;
            if (warning)
            {
                PreserveInvalidFile();
                return new(config, "Invalid or conflicting entries were removed or disabled. The original configuration was preserved when possible.");
            }
            return new(config, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _readOnly |= ex is IOException or UnauthorizedAccessException;
            PreserveInvalidFile();
            return new(new AppConfiguration(), "The configuration file could not be read. A fresh configuration was loaded; the original file was preserved when possible. " + ex.Message);
        }
    }

    private void PreserveInvalidFile()
    {
        try { File.Copy(FilePath, FilePath + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff"), false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void CheckSchema(AppConfiguration config)
    {
        if (config.SchemaVersion is < 0 or > 1) throw new InvalidDataException("Unsupported QuickMacro configuration version.");
    }

    public void Save(AppConfiguration configuration)
    {
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (_readOnly) throw new InvalidDataException("Reload a readable, supported configuration before saving.");
            Directory.CreateDirectory(DirectoryPath);
            var json = JsonSerializer.Serialize(configuration, JsonOptions);
            File.WriteAllText(temp, json);
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak", true);
            else File.Move(temp, FilePath);
            _committed = json;
        }
        catch
        {
            if (_committed is not null)
            {
                var previous = JsonSerializer.Deserialize<AppConfiguration>(_committed, JsonOptions)!;
                configuration.Entries = previous.Entries;
                configuration.Workspaces = previous.Workspaces;
                configuration.Settings = previous.Settings;
                configuration.SchemaVersion = previous.SchemaVersion;
            }
            throw;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public AppConfiguration? Import(string path)
    {
        var imported = JsonSerializer.Deserialize<AppConfiguration>(File.ReadAllText(path), JsonOptions);
        if (imported is null || imported.Entries is null || imported.Settings is null) throw new InvalidDataException("The selected file is not a valid QuickMacro configuration.");
        CheckSchema(imported);
        imported.Workspaces ??= [];
        if (imported.Entries.Any(e => e is null || ShortcutRules.ValidateEntry(e) is not null)) throw new InvalidDataException("One or more entries are invalid.");
        if (ShortcutRules.FindDuplicateAssignments(imported.Entries).Count > 0) throw new InvalidDataException("Two or more enabled entries use the same shortcut.");
        if (imported.Workspaces.Any(workspace => ValidateWorkspace(workspace, imported.Entries) is not null)) throw new InvalidDataException("One or more workspaces are invalid.");
        var allIds = imported.Entries.Select(entry => entry.Id).Concat(imported.Workspaces.Select(workspace => workspace.Id))
            .Concat(imported.Workspaces.SelectMany(workspace => workspace.Items).Where(item => item.Target is not null).Select(item => item.Target!.Id));
        if (allIds.Distinct().Count() != imported.Entries.Count + imported.Workspaces.Count + imported.Workspaces.Sum(workspace => workspace.Items.Count(item => item.Target is not null))) throw new InvalidDataException("Each app and workspace target must have a unique ID.");
        if (imported.Workspaces.Where(workspace => workspace.Enabled && workspace.Shortcut is not null).GroupBy(workspace => workspace.Shortcut!).Any(group => group.Count() > 1)
            || imported.Workspaces.Any(workspace => workspace.Enabled && imported.Entries.Any(entry => entry.Enabled && entry.Shortcut?.Equals(workspace.Shortcut) == true))) throw new InvalidDataException("Two or more enabled apps or workspaces use the same shortcut.");
        imported.SchemaVersion = 1;
        return imported;
    }

    public void Export(string path, AppConfiguration configuration) => File.WriteAllText(path, JsonSerializer.Serialize(configuration, JsonOptions));

    private static string? ValidateWorkspace(Workspace? workspace, IReadOnlyList<LauncherEntry> entries)
    {
        if (workspace is null || workspace.Id == Guid.Empty || string.IsNullOrWhiteSpace(workspace.Name) || workspace.Shortcut is null || ShortcutRules.Validate(workspace.Shortcut) is not null || workspace.Items is null || workspace.Items.Count == 0 || !Enum.IsDefined(workspace.RepeatAction) || (workspace.RepeatAction == WorkspaceRepeatAction.CloseAppsAndDesktop && !workspace.OpenOnNewDesktop)) return "Invalid workspace fields.";
        if (workspace.Items.Any(item => !IsValidWorkspaceItem(item, entries))) return "Invalid workspace app or position.";
        var ids = workspace.Items.Select(item => item.EntryId != Guid.Empty ? item.EntryId : item.Target!.Id);
        return ids.Distinct().Count() == workspace.Items.Count ? null : "An app appears more than once.";
    }

    private static bool IsValidWorkspaceItem(WorkspaceItem? item, IReadOnlyList<LauncherEntry> entries)
    {
        if (item is null || item.X is < 0 or >= 100 || item.Y is < 0 or >= 100 || item.Width is <= 0 or > 100 || item.Height is <= 0 or > 100 || item.X + item.Width > 100 || item.Y + item.Height > 100) return false;
        if (item.EntryId != Guid.Empty)
            return item.Target is null && entries.Any(entry => entry.Id == item.EntryId && entry.TargetType != LauncherTargetType.WebsiteUrl);
        return item.Target is { Id: var id, Shortcut: null } target && id != Guid.Empty && target.TargetType != LauncherTargetType.WebsiteUrl && ShortcutRules.ValidateEntry(target) is null;
    }
}
