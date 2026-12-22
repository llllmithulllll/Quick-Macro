using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using QuickMacro.Models;
using QuickMacro.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WinForms = System.Windows.Forms;
using WinRT.Interop;

namespace QuickMacro.WinUI;

public sealed partial class MainWindow
{
    private void ShowShortcuts()
    {
        PageHost.Children.Clear();
        var page = NewPage("Your shortcuts", "Launch apps, websites, and browser apps with a key press.");
        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Children.Add(new TextBlock { Text = $"{App.Configuration.Entries.Count} shortcuts", VerticalAlignment = VerticalAlignment.Center, Opacity = .68 });
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, VerticalAlignment = VerticalAlignment.Center };
        var macroKeys = new ToggleSwitch { Header = "Macro keys", IsOn = App.Configuration.Settings.EnableAllShortcuts, OnContent = "On", OffContent = "Off", VerticalAlignment = VerticalAlignment.Center };
        macroKeys.Toggled += (_, _) => { App.Configuration.Settings.EnableAllShortcuts = macroKeys.IsOn; SaveConfiguration(); RefreshHotkeys(); };
        var add = PrimaryButton("＋  Add shortcut"); add.Click += async (_, _) => await EditEntry(null);
        commands.Children.Add(macroKeys); commands.Children.Add(add);
        Grid.SetColumn(commands, 1); toolbar.Children.Add(commands); page.Children.Add(toolbar);
        if (App.Configuration.Entries.Count == 0)
        {
            page.Children.Add(InfoCard("No shortcuts yet", "Add an app or website to get started."));
        }
        else
        {
            var tiles = TileGrid();
            var entries = App.Configuration.Entries.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                var card = Card(); card.Padding = new Thickness(16, 14, 16, 13); card.Margin = new Thickness(0);
                var layout = new Grid { RowSpacing = 13 };
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var details = new StackPanel { Spacing = 4 };
                details.Children.Add(new TextBlock { Text = entry.Name, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                var targetTag = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                targetTag.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = TargetBrush(entry.TargetType), VerticalAlignment = VerticalAlignment.Center });
                targetTag.Children.Add(new TextBlock { Text = LauncherTargetTypeLabels.Get(entry.TargetType), Foreground = TargetBrush(entry.TargetType), FontSize = 12 });
                details.Children.Add(targetTag);
                details.Children.Add(new TextBlock { Text = ActionLabel(entry), Opacity = .58, FontSize = 12 });
                layout.Children.Add(details);
                var shortcut = new Border { Background = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["ControlFillColorSecondaryBrush"], CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 7, 11, 7), VerticalAlignment = VerticalAlignment.Top };
                shortcut.Child = new TextBlock { Text = entry.Shortcut?.ToString() ?? "Not set", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
                Grid.SetColumn(shortcut, 1); layout.Children.Add(shortcut);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, HorizontalAlignment = HorizontalAlignment.Right };
                var enabled = new ToggleSwitch { OnContent = "Enabled", OffContent = "Disabled", IsOn = entry.Enabled, VerticalAlignment = VerticalAlignment.Center };
                enabled.Toggled += (_, _) =>
                {
                    if (enabled.IsOn && ShortcutRules.IsAssigned(App.Configuration, entry.Id, entry.Shortcut))
                    { enabled.IsOn = false; Notify("Shortcut already assigned", "Choose a different shortcut before enabling this app.", WinForms.ToolTipIcon.Warning); return; }
                    entry.Enabled = enabled.IsOn; SaveConfiguration(); RefreshHotkeys();
                };
                var run = new Button { Content = "Run", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"] }; run.Click += async (_, _) => await RunEntry(entry);
                var edit = new Button { Content = "Edit" }; edit.Click += async (_, _) => await EditEntry(entry);
                var remove = new Button { Content = "Remove" }; remove.Click += async (_, _) => await DeleteEntry(entry);
                buttons.Children.Add(enabled); buttons.Children.Add(run); buttons.Children.Add(edit); buttons.Children.Add(remove);
                Grid.SetRow(buttons, 1); Grid.SetColumnSpan(buttons, 2); layout.Children.Add(buttons);
                card.Child = layout; AddTile(tiles, card, i);
            }
            page.Children.Add(tiles);
        }
        PageHost.Children.Add(PageScroll(page));
    }

    private async Task EditEntry(LauncherEntry? original)
    {
        if (_editing || _exiting) return;
        _editing = true;
        try { await EditEntryCore(original); }
        catch (Exception ex) { Notify("Editor failed", ex.Message, WinForms.ToolTipIcon.Error); }
        finally { _editing = false; if (!_exiting) RefreshHotkeys(); }
    }

    private async Task EditEntryCore(LauncherEntry? original)
    {
        var name = new TextBox { Text = original?.Name ?? "", PlaceholderText = "For example, Discord", MinWidth = 220 };
        var kind = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        kind.ItemsSource = Enum.GetValues<LauncherTargetType>().Select(value => new Choice<LauncherTargetType>(LauncherTargetTypeLabels.Get(value), value)).ToList();
        kind.SelectedIndex = Math.Max(0, (int)(original?.TargetType ?? LauncherTargetType.FilePath));
        var path = new TextBox { Text = original?.TargetPath ?? "", PlaceholderText = "Select a file or enter a website URL" };
        var args = new TextBox { Text = original?.Arguments ?? "" };
        var working = new TextBox { Text = original?.WorkingDirectory ?? "" };
        var targetHelp = new TextBlock { Opacity = .68, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var targetBrowse = new Button { Content = "Browse for app…", MinWidth = 142 };
        var installedApps = new ComboBox { PlaceholderText = "Select an installed app…", Visibility = Visibility.Collapsed };
        var browseWorking = new Button { Content = "Browse…", MinWidth = 100 };
        browseWorking.Click += async (_, _) =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FolderPicker();
                InitializeWithWindow.Initialize(picker, _hwnd);
                picker.FileTypeFilter.Add("*");
                var folder = await picker.PickSingleFolderAsync();
                if (folder is not null) working.Text = folder.Path;
            }
            catch (Exception ex) { targetHelp.Text = $"Could not browse folders: {ex.Message}"; }
        };
        var shortcut = new TextBox { Text = original?.Shortcut?.ToString() ?? "Not set", IsReadOnly = true, MinWidth = 190 };
        var windowsKey = new CheckBox { Content = "Windows key", IsChecked = original?.Shortcut?.Windows ?? false, VerticalAlignment = VerticalAlignment.Center };
        ShortcutBinding? captured = original?.Shortcut;
        shortcut.GotFocus += (_, _) => _hotkeys.Service.Clear();
        shortcut.LostFocus += (_, _) => RefreshHotkeys();
        shortcut.KeyDown += (_, e) =>
        {
            e.Handled = true;
            var vk = (int)e.Key;
            var binding = new ShortcutBinding { Key = (System.Windows.Forms.Keys)vk, Control = IsKeyDown(0x11), Alt = IsKeyDown(0x12), Shift = IsKeyDown(0x10), Windows = windowsKey.IsChecked == true || IsKeyDown(0x5B) || IsKeyDown(0x5C) };
            var error = ShortcutRules.Validate(binding);
            if (error is not null) { targetHelp.Text = error; return; }
            captured = binding; shortcut.Text = binding.ToString();
        };
        var action = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        action.ItemsSource = Enum.GetValues<ShortcutAction>().Select(value => new Choice<ShortcutAction>(value switch { ShortcutAction.Launch => "Always launch a new instance", ShortcutAction.Minimize => "Launch / minimize / restore", _ => "Launch, or close if open" }, value)).ToList();
        var actionIndex = (int)(original?.ShortcutAction ?? ShortcutAction.Launch);
        action.SelectedIndex = actionIndex >= 0 && actionIndex < action.Items.Count ? actionIndex : 0;
        var minimizeTray = new CheckBox { Content = "Minimize the app to the system tray", IsChecked = original?.MinimizeToSystemTray ?? false };
        var enabled = new CheckBox { Content = "Shortcut enabled", IsChecked = original?.Enabled ?? true };
        var setShortcut = new Button { Content = "Set shortcut", MinWidth = 116 };
        var clearShortcut = new Button { Content = "Clear", MinWidth = 76 };
        setShortcut.Click += (_, _) => { shortcut.Text = "Press a key combination…"; shortcut.Focus(FocusState.Programmatic); };
        clearShortcut.Click += (_, _) => { captured = null; shortcut.Text = "Not set"; };
        var fields = new Grid { MinWidth = 760, MaxWidth = 1180, Margin = new Thickness(8, 4, 8, 8), HorizontalAlignment = HorizontalAlignment.Stretch, RowSpacing = 11, ColumnSpacing = 14 };
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(138) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var i = 0; i < 12; i++) fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void AddRow(int row, string label, FrameworkElement control, int span = 1)
        {
            var rowLabel = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Opacity = .86 };
            Grid.SetRow(rowLabel, row); fields.Children.Add(rowLabel);
            Grid.SetRow(control, row); Grid.SetColumn(control, 1); Grid.SetColumnSpan(control, span); fields.Children.Add(control);
        }
        var intro = new TextBlock { Text = "Choose what the shortcut should open, then set how the hotkey behaves.", Opacity = .68, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) };
        Grid.SetColumnSpan(intro, 3); fields.Children.Add(intro);
        AddRow(1, "Name", name, 2);
        AddRow(2, "Opens", kind, 2);
        Grid.SetRow(targetHelp, 3); Grid.SetColumn(targetHelp, 1); Grid.SetColumnSpan(targetHelp, 2); fields.Children.Add(targetHelp);
        AddRow(4, "Target", path);
        Grid.SetRow(targetBrowse, 4); Grid.SetColumn(targetBrowse, 2); fields.Children.Add(targetBrowse);
        Grid.SetRow(installedApps, 5); Grid.SetColumn(installedApps, 1); Grid.SetColumnSpan(installedApps, 2); fields.Children.Add(installedApps);
        AddRow(6, "Arguments", args, 2);
        AddRow(7, "Working folder", working);
        Grid.SetRow(browseWorking, 7); Grid.SetColumn(browseWorking, 2); fields.Children.Add(browseWorking);
        var shortcutControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        shortcutControls.Children.Add(setShortcut); shortcutControls.Children.Add(clearShortcut); shortcutControls.Children.Add(shortcut); shortcutControls.Children.Add(windowsKey);
        AddRow(8, "Global shortcut", shortcutControls, 2);
        AddRow(9, "Hotkey action", action, 2);
        Grid.SetRow(minimizeTray, 10); Grid.SetColumn(minimizeTray, 1); Grid.SetColumnSpan(minimizeTray, 2); fields.Children.Add(minimizeTray);
        Grid.SetRow(enabled, 11); Grid.SetColumn(enabled, 1); Grid.SetColumnSpan(enabled, 2); fields.Children.Add(enabled);
        void UpdateTargetType()
        {
            var targetType = (kind.SelectedItem as Choice<LauncherTargetType>)?.Value ?? LauncherTargetType.FilePath;
            targetHelp.Text = targetType switch
            {
                LauncherTargetType.FilePath => "Choose a Windows program or shortcut file on this PC.",
                LauncherTargetType.StoreApp => "Select an installed Microsoft Store app.",
                LauncherTargetType.WebsiteUrl => "Enter a web address; QuickMacro opens it in your default browser.",
                LauncherTargetType.BrowserAppShortcut => "Select an app shortcut installed by Chrome, Edge, or Brave.",
                _ => string.Empty
            };
            path.PlaceholderText = targetType == LauncherTargetType.WebsiteUrl ? "https://example.com" : targetType == LauncherTargetType.StoreApp ? "Select a Microsoft Store app" : targetType == LauncherTargetType.BrowserAppShortcut ? "Select a browser-installed app" : "Select an .exe or .lnk file";
            targetBrowse.Content = targetType switch { LauncherTargetType.StoreApp => "Choose Store app…", LauncherTargetType.BrowserAppShortcut => "Choose browser app…", LauncherTargetType.WebsiteUrl => "Website URL", _ => "Browse for app…" };
            targetBrowse.IsEnabled = targetType != LauncherTargetType.WebsiteUrl;
            targetBrowse.Visibility = targetType == LauncherTargetType.WebsiteUrl ? Visibility.Collapsed : Visibility.Visible;
            if (targetType == LauncherTargetType.WebsiteUrl) action.SelectedIndex = (int)ShortcutAction.Launch;
            action.IsEnabled = targetType != LauncherTargetType.WebsiteUrl;
            minimizeTray.Visibility = targetType != LauncherTargetType.WebsiteUrl && action.SelectedIndex == (int)ShortcutAction.Minimize ? Visibility.Visible : Visibility.Collapsed;
            installedApps.Visibility = Visibility.Collapsed;
        }
        kind.SelectionChanged += (_, _) => UpdateTargetType();
        action.SelectionChanged += (_, _) => UpdateTargetType();
        targetBrowse.Click += async (_, _) =>
        {
            try
            {
                var targetType = (kind.SelectedItem as Choice<LauncherTargetType>)?.Value ?? LauncherTargetType.FilePath;
                if (targetType == LauncherTargetType.FilePath)
                {
                    var picker = new Windows.Storage.Pickers.FileOpenPicker();
                    InitializeWithWindow.Initialize(picker, _hwnd);
                    foreach (var extension in new[] { ".exe", ".lnk", ".bat", ".cmd" }) picker.FileTypeFilter.Add(extension);
                    var file = await picker.PickSingleFileAsync();
                    if (file is null) return;
                    path.Text = file.Path;
                    if (string.IsNullOrWhiteSpace(name.Text)) name.Text = Path.GetFileNameWithoutExtension(file.Name);
                }
                else
                {
                    // Keep selection in this dialog. Opening a second ContentDialog
                    // while this one is active can crash WinUI.
                    targetBrowse.IsEnabled = false;
                    targetHelp.Text = "Loading installed apps…";
                    var apps = (await InstalledAppCatalog.GetInstalledAppsAsync()).Where(app => app.TargetType == targetType).ToList();
                    if ((kind.SelectedItem as Choice<LauncherTargetType>)?.Value != targetType) return;
                    targetHelp.Text = "Choose an installed app.";
                    installedApps.ItemsSource = apps;
                    installedApps.DisplayMemberPath = nameof(InstalledAppChoice.DisplayName);
                    installedApps.SelectedItem = null;
                    installedApps.Visibility = Visibility.Visible;
                    installedApps.IsDropDownOpen = apps.Count > 0;
                    if (apps.Count == 0) targetHelp.Text = "No matching installed apps were found on this PC.";
                }
            }
            catch (Exception ex) { targetHelp.Text = $"Could not load apps: {ex.Message}"; }
            finally { targetBrowse.IsEnabled = (kind.SelectedItem as Choice<LauncherTargetType>)?.Value != LauncherTargetType.WebsiteUrl; }
        };
        installedApps.SelectionChanged += (_, _) =>
        {
            if (installedApps.SelectedItem is not InstalledAppChoice choice) return;
            name.Text = choice.Name; path.Text = choice.TargetPath;
            targetHelp.Text = $"Selected: {choice.DisplayName}";
            installedApps.Visibility = Visibility.Collapsed;
        };
        var dialogWidth = Math.Max(600, Math.Min(1240, Content.XamlRoot.Size.Width - 64));
        var dialog = new ContentDialog { Title = original is null ? "Add a shortcut" : "Edit shortcut", Content = new ScrollViewer { Content = fields, MaxHeight = Math.Max(400, Content.XamlRoot.Size.Height - 160), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, PrimaryButtonText = "Save shortcut", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, FullSizeDesired = true, Width = dialogWidth, MaxWidth = dialogWidth, XamlRoot = Content.XamlRoot };
        dialog.RequestedTheme = Navigation.RequestedTheme;
        UpdateTargetType();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var entry = new LauncherEntry { Id = original?.Id ?? Guid.NewGuid() };
        entry.Name = name.Text.Trim(); entry.TargetPath = path.Text.Trim(); entry.TargetType = (kind.SelectedItem as Choice<LauncherTargetType>)?.Value ?? LauncherTargetType.FilePath;
        entry.Arguments = args.Text; entry.WorkingDirectory = working.Text.Trim(); entry.Shortcut = captured;
        entry.ShortcutAction = (action.SelectedItem as Choice<ShortcutAction>)?.Value ?? ShortcutAction.Launch;
        entry.MinimizeToSystemTray = entry.ShortcutAction == ShortcutAction.Minimize && minimizeTray.IsChecked == true;
        entry.Enabled = enabled.IsChecked == true;
        var validation = ShortcutRules.ValidateEntry(entry);
        if (validation is not null) { await ShowMessage("Check the shortcut", validation); return; }
        if (ShortcutRules.IsAssigned(App.Configuration, entry.Id, entry.Shortcut, entry.Enabled)) { await ShowMessage("Shortcut already assigned", "Choose a shortcut not used by an enabled app or workspace."); return; }
        if (entry.TargetType == LauncherTargetType.WebsiteUrl && App.Configuration.Workspaces.Any(w => w.Items.Any(i => i.EntryId == entry.Id)))
        { await ShowMessage("App used in a workspace", "Remove the app from its workspaces before changing it to a website."); return; }
        if (original is null) App.Configuration.Entries.Add(entry);
        else
        {
            WindowActionService.RestoreHiddenWindowsForEntry(original.Id);
            App.Configuration.Entries[App.Configuration.Entries.IndexOf(original)] = entry;
        }
        SaveConfiguration(); RefreshHotkeys(); ShowShortcuts();
    }

    private async Task DeleteEntry(LauncherEntry entry)
    {
        if (_editing) return;
        var dialog = new ContentDialog { Title = $"Remove {entry.Name}?", Content = "This removes the shortcut from QuickMacro.", PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, XamlRoot = Content.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        WindowActionService.RestoreHiddenWindowsForEntry(entry.Id);
        App.Configuration.Entries.Remove(entry);
        foreach (var workspace in App.Configuration.Workspaces) workspace.Items.RemoveAll(item => item.EntryId == entry.Id);
        App.Configuration.Workspaces.RemoveAll(workspace => workspace.Items.Count == 0);
        SaveConfiguration(); RefreshHotkeys(); ShowShortcuts();
    }
}
