using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QuickMacro.Models;
using QuickMacro.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WinForms = System.Windows.Forms;
using WinRT.Interop;

namespace QuickMacro.WinUI;

public sealed partial class MainWindow
{
    private void ShowSettings()
    {
        PageHost.Children.Clear();
        var page = NewPage("Settings", "Choose how QuickMacro looks and works on your PC.");
        var tiles = TileGrid();
        var appearanceCard = Card(); appearanceCard.Padding = new Thickness(20); appearanceCard.Margin = new Thickness(0);
        var options = new StackPanel { Spacing = 14 };
        options.Children.Add(new TextBlock { Text = "Appearance & startup", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) });
        var theme = new ComboBox { Header = "Appearance", Width = 320, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = new[] { "System", "Light", "Dark" } };
        theme.SelectedItem = App.Configuration.Settings.ThemeMode;
        theme.SelectionChanged += (_, _) => { App.Configuration.Settings.ThemeMode = theme.SelectedItem?.ToString() ?? "System"; ApplyTheme(); SaveConfiguration(); ShowSettings(); };
        options.Children.Add(theme);
        var startup = new ToggleSwitch { Header = "Launch when I sign in to Windows", IsOn = App.Startup.IsEnabled };
        startup.Toggled += (_, _) => { try { App.Startup.SaveWithStartup(App.Repository, App.Configuration, startup.IsOn); } catch (Exception ex) { ShowSettings(); Notify("Startup setting failed", ex.Message, WinForms.ToolTipIcon.Error); } };
        options.Children.Add(startup);
        AddSettingToggle(options, "Start minimized", App.Configuration.Settings.StartMinimized, value => App.Configuration.Settings.StartMinimized = value);
        AddSettingToggle(options, "Hide in the system tray when closed", App.Configuration.Settings.MinimizeToTray, value => App.Configuration.Settings.MinimizeToTray = value);
        appearanceCard.Child = options; AddTile(tiles, appearanceCard, 0);

        var behaviorCard = Card(); behaviorCard.Padding = new Thickness(20); behaviorCard.Margin = new Thickness(0);
        var behavior = new StackPanel { Spacing = 14 };
        behavior.Children.Add(new TextBlock { Text = "Shortcuts & actions", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 3) });
        var shortcuts = new ToggleSwitch { Header = "Enable global shortcuts", IsOn = App.Configuration.Settings.EnableAllShortcuts };
        shortcuts.Toggled += (_, _) => { App.Configuration.Settings.EnableAllShortcuts = shortcuts.IsOn; SaveConfiguration(); RefreshHotkeys(); };
        behavior.Children.Add(shortcuts);
        AddSettingToggle(behavior, "Show notifications after an action", App.Configuration.Settings.ShowLaunchNotifications, value => App.Configuration.Settings.ShowLaunchNotifications = value);
        AddSettingToggle(behavior, "Prevent duplicate launches", App.Configuration.Settings.PreventDuplicateLaunches, value => App.Configuration.Settings.PreventDuplicateLaunches = value);
        behaviorCard.Child = behavior; AddTile(tiles, behaviorCard, 1);

        var backupCard = Card(); backupCard.Padding = new Thickness(20); backupCard.Margin = new Thickness(0);
        var backupContent = new StackPanel { Spacing = 12 };
        backupContent.Children.Add(new TextBlock { Text = "Backup & restore", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        backupContent.Children.Add(new TextBlock { Text = "Keep a copy of your shortcuts and workspace setup.", Opacity = .68, FontSize = 12 });
        var backup = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var export = new Button { Content = "Export backup…" }; export.Click += async (_, _) => await ExportBackup();
        var restore = new Button { Content = "Restore backup…" }; restore.Click += async (_, _) => await ImportBackup();
        backup.Children.Add(export); backup.Children.Add(restore); backupContent.Children.Add(backup);
        backupCard.Child = backupContent; AddTile(tiles, backupCard, 2);
        var updates = Card();
        updates.Margin = new Thickness(0);
        var updateContent = new StackPanel { Spacing = 12 };
        updateContent.Children.Add(new TextBlock { Text = "Updates", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        AddUpdateCheck(updateContent);
        updates.Child = updateContent;
        AddTile(tiles, updates, 3);
        page.Children.Add(tiles); PageHost.Children.Add(PageScroll(page));
    }

    private void AddSettingToggle(Panel parent, string label, bool value, Action<bool> update)
    {
        var toggle = new ToggleSwitch { Header = label, IsOn = value };
        toggle.Toggled += (_, _) => { update(toggle.IsOn); SaveConfiguration(); };
        parent.Children.Add(toggle);
    }

    private async Task ExportBackup()
    {
        var picker = new Windows.Storage.Pickers.FileSavePicker();
        InitializeWithWindow.Initialize(picker, _hwnd);
        picker.SuggestedFileName = "QuickMacro-backup"; picker.FileTypeChoices.Add("QuickMacro backup", new List<string> { ".json" });
        var file = await picker.PickSaveFileAsync();
        if (file is not null) { try { App.Repository.Export(file.Path, App.Configuration); await ShowMessage("Backup saved", file.Path); } catch (Exception ex) { Notify("Backup could not be saved", ex.Message, WinForms.ToolTipIcon.Error); } }
    }

    private async Task ImportBackup()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        InitializeWithWindow.Initialize(picker, _hwnd); picker.FileTypeFilter.Add(".json");
        var file = await picker.PickSingleFileAsync(); if (file is null) return;
        try
        {
            var imported = App.Repository.Import(file.Path);
            if (imported is not null) { App.Repository.Save(imported); WindowActionService.RestoreAllHiddenWindows(); App.Configuration = imported; ApplyTheme(); RefreshHotkeys(); RefreshCurrentPage(); }
        }
        catch (Exception ex) { await ShowMessage("Backup could not be restored", ex.Message); }
    }
}
