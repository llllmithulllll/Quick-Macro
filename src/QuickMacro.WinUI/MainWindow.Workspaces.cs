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
    private void ShowWorkspaces()
    {
        PageHost.Children.Clear();
        var page = NewPage("Workspaces", "Bring your go-to apps together in one shortcut.");
        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Children.Add(new TextBlock { Text = $"{App.Configuration.Workspaces.Count} workspaces", VerticalAlignment = VerticalAlignment.Center, Opacity = .68 });
        var add = PrimaryButton("＋  Create workspace"); add.Click += async (_, _) => await EditWorkspace(null); Grid.SetColumn(add, 1); toolbar.Children.Add(add); page.Children.Add(toolbar);
        if (App.Configuration.Workspaces.Count == 0) page.Children.Add(InfoCard("No workspaces yet", "Create a workspace from your configured app shortcuts."));
        else
        {
            var tiles = TileGrid();
            var workspaces = App.Configuration.Workspaces.ToArray();
            for (var i = 0; i < workspaces.Length; i++)
            {
                var workspace = workspaces[i];
                var card = Card(); card.Padding = new Thickness(16, 14, 16, 13); card.Margin = new Thickness(0);
                var layout = new Grid { RowSpacing = 13 };
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new StackPanel { Spacing = 4 };
                text.Children.Add(new TextBlock { Text = workspace.Name, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock { Text = $"{workspace.Items.Count} apps", Opacity = .68, FontSize = 12 });
                layout.Children.Add(text);
                var key = new Border { Background = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["ControlFillColorSecondaryBrush"], CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 7, 11, 7), VerticalAlignment = VerticalAlignment.Top };
                key.Child = new TextBlock { Text = workspace.Shortcut?.ToString() ?? "Not set", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
                Grid.SetColumn(key, 1); layout.Children.Add(key);
                var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, HorizontalAlignment = HorizontalAlignment.Right };
                var launch = new Button { Content = "Launch", Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"] }; launch.Click += async (_, _) => await RunWorkspace(workspace);
                var edit = new Button { Content = "Edit" }; edit.Click += async (_, _) => await EditWorkspace(workspace);
                var remove = new Button { Content = "Remove" }; remove.Click += async (_, _) => await DeleteWorkspace(workspace);
                var enable = new ToggleSwitch { IsOn = workspace.Enabled, OnContent = "Enabled", OffContent = "Disabled" };
                enable.Toggled += (_, _) =>
                {
                    if (enable.IsOn && ShortcutRules.IsAssigned(App.Configuration, workspace.Id, workspace.Shortcut))
                    { enable.IsOn = false; Notify("Shortcut already assigned", "Choose another shortcut before enabling this workspace.", WinForms.ToolTipIcon.Warning); return; }
                    workspace.Enabled = enable.IsOn; SaveConfiguration(); RefreshHotkeys();
                };
                commands.Children.Add(enable); commands.Children.Add(launch); commands.Children.Add(edit); commands.Children.Add(remove); Grid.SetRow(commands, 1); Grid.SetColumnSpan(commands, 2); layout.Children.Add(commands);
                card.Child = layout; AddTile(tiles, card, i);
            }
            page.Children.Add(tiles);
        }
        PageHost.Children.Add(PageScroll(page));
    }

    private async Task EditWorkspace(Workspace? original)
    {
        if (_editing || _exiting) return;
        _editing = true;
        try { await EditWorkspaceCore(original); }
        catch (Exception ex) { Notify("Editor failed", ex.Message, WinForms.ToolTipIcon.Error); }
        finally { _editing = false; if (!_exiting) RefreshHotkeys(); }
    }

    private async Task EditWorkspaceCore(Workspace? original)
    {
        var name = new TextBox { Header = "Workspace name", Text = original?.Name ?? "" };
        var openOnNewDesktop = new CheckBox { Content = "Open this workspace on a new Windows desktop", IsChecked = original?.OpenOnNewDesktop ?? false };
        var repeatAction = new ComboBox { Header = "When shortcut is pressed again", Width = 320 };
        repeatAction.Items.Add("Launch / arrange again");
        repeatAction.Items.Add("Minimize / restore apps");
        repeatAction.Items.Add("Close workspace apps");
        repeatAction.Items.Add("Close apps and this desktop");
        repeatAction.SelectedIndex = Math.Clamp((int)(original?.RepeatAction ?? WorkspaceRepeatAction.Launch), 0, 3);
        void UpdateRepeatActionAvailability()
        {
            if (openOnNewDesktop.IsChecked != true && repeatAction.SelectedIndex == (int)WorkspaceRepeatAction.CloseAppsAndDesktop)
                repeatAction.SelectedIndex = (int)WorkspaceRepeatAction.Launch;
        }
        openOnNewDesktop.Checked += (_, _) => UpdateRepeatActionAvailability();
        openOnNewDesktop.Unchecked += (_, _) => UpdateRepeatActionAvailability();
        repeatAction.SelectionChanged += (_, _) => UpdateRepeatActionAvailability();
        UpdateRepeatActionAvailability();
        var windowsKey = new CheckBox { Content = "Windows key", IsChecked = original?.Shortcut?.Windows ?? false };
        var shortcut = new TextBox { Header = "Global shortcut", Text = original?.Shortcut?.ToString() ?? "", IsReadOnly = true, PlaceholderText = "Click here, then press a shortcut" };
        ShortcutBinding? binding = original?.Shortcut;
        shortcut.GotFocus += (_, _) => _hotkeys.Service.Clear();
        shortcut.LostFocus += (_, _) => RefreshHotkeys();
        shortcut.KeyDown += (_, e) =>
        {
            e.Handled = true;
            var value = new ShortcutBinding { Key = (System.Windows.Forms.Keys)(int)e.Key, Control = IsKeyDown(0x11), Alt = IsKeyDown(0x12), Shift = IsKeyDown(0x10), Windows = windowsKey.IsChecked == true || IsKeyDown(0x5B) || IsKeyDown(0x5C) };
            if (ShortcutRules.Validate(value) is null) { binding = value; shortcut.Text = value.ToString(); }
        };
        var appChecks = new StackPanel { Spacing = 6 };
        var candidates = new List<(string Name, Guid EntryId, LauncherEntry? Target)>();
        foreach (var entry in App.Configuration.Entries.Where(entry => entry.TargetType != LauncherTargetType.WebsiteUrl))
            candidates.Add((entry.Name, entry.Id, null));
        foreach (var item in original?.Items.Where(item => item.EntryId == Guid.Empty && item.Target is not null) ?? [])
            candidates.Add((item.Target!.Name, Guid.Empty, CopyWorkspaceTarget(item.Target)));
        try
        {
            foreach (var choice in (await InstalledAppCatalog.GetInstalledAppsAsync()).Where(choice => choice.TargetType != LauncherTargetType.WebsiteUrl))
            {
                var configured = App.Configuration.Entries.Any(entry => entry.TargetType == choice.TargetType && string.Equals(entry.TargetPath, choice.TargetPath, StringComparison.OrdinalIgnoreCase));
                var alreadyInWorkspace = original?.Items.Any(item => item.Target is not null && item.Target.TargetType == choice.TargetType && string.Equals(item.Target.TargetPath, choice.TargetPath, StringComparison.OrdinalIgnoreCase)) == true;
                if (configured || alreadyInWorkspace) continue;
                candidates.Add((choice.Name, Guid.Empty, new LauncherEntry { Name = choice.Name, TargetPath = choice.TargetPath, TargetType = choice.TargetType, Arguments = choice.Arguments, WorkingDirectory = choice.WorkingDirectory }));
            }
        }
        catch { /* Keep configured shortcuts available if the installed app catalog is unavailable. */ }
        candidates = candidates.OrderBy(candidate => candidate.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var placementItems = new List<WorkspaceItem>();
        foreach (var candidate in candidates)
        {
            var existing = original?.Items.FirstOrDefault(item => candidate.EntryId != Guid.Empty ? item.EntryId == candidate.EntryId : item.EntryId == Guid.Empty && item.Target?.Id == candidate.Target?.Id);
            var item = new WorkspaceItem { EntryId = candidate.EntryId, Target = candidate.EntryId == Guid.Empty ? CopyWorkspaceTarget(candidate.Target) : null, Capture = existing?.Capture, LiveWindow = existing?.LiveWindow ?? IntPtr.Zero, X = existing?.X ?? 0, Y = existing?.Y ?? 0, Width = existing?.Width ?? 100, Height = existing?.Height ?? 100 };
            if (existing is not null) placementItems.Add(item);
            appChecks.Children.Add(new CheckBox { Content = candidate.Name, Tag = item, IsChecked = existing is not null });
        }
        if (original is not null)
        {
            int Index(WorkspaceItem i) => original.Items.FindIndex(t => i.EntryId != Guid.Empty
                ? t.EntryId == i.EntryId : t.Target?.Id == i.Target?.Id);
            placementItems.Sort((a, b) => Index(a).CompareTo(Index(b)));
        }
        var preview = new WorkspaceLayoutEditor(placementItems, item => item.EntryId != Guid.Empty ? candidates.FirstOrDefault(candidate => candidate.EntryId == item.EntryId).Name ?? "App" : item.Target?.Name ?? "App");
        var selectedCount = new TextBlock { Opacity = .7, VerticalAlignment = VerticalAlignment.Center };
        bool batching = false, manualLayout = original is not null;
        void UpdateSelectedCount() => selectedCount.Text = $"{placementItems.Count} selected";
        void WireAppChoice(CheckBox box)
        {
            box.Checked += (_, _) =>
            {
                if (batching || box.Tag is not WorkspaceItem item || placementItems.Contains(item)) return;
                if (placementItems.Count >= 144) { box.IsChecked = false; selectedCount.Text = "Layout full"; return; }
                if (!manualLayout) placementItems.Add(item);
                else WorkspaceLayout.Add(placementItems, item);
                if (!manualLayout) WorkspaceLayout.Arrange(placementItems);
                preview.RefreshItems();
                UpdateSelectedCount();
            };
            box.Unchecked += (_, _) =>
            {
                if (batching || box.Tag is not WorkspaceItem item || !placementItems.Remove(item)) return;
                if (!manualLayout) WorkspaceLayout.Arrange(placementItems);
                preview.RefreshItems();
                UpdateSelectedCount();
            };
        }
        foreach (var box in appChecks.Children.OfType<CheckBox>())
            WireAppChoice(box);
        UpdateSelectedCount();
        var search = new TextBox { PlaceholderText = "Search apps", Margin = new Thickness(0, 8, 0, 4) };
        search.TextChanged += (_, _) =>
        {
            foreach (var box in appChecks.Children.OfType<CheckBox>())
                box.Visibility = box.Content?.ToString()?.Contains(search.Text, StringComparison.CurrentCultureIgnoreCase) != false ? Visibility.Visible : Visibility.Collapsed;
        };
        var selectionActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        void ReplaceLayout(List<WorkspaceItem> captured)
        {
            search.Text = "";
            batching = true;
            try
            {
                var choices = new Dictionary<string, Queue<CheckBox>>(StringComparer.OrdinalIgnoreCase);
                var entries = App.Configuration.Entries.ToLookup(e => e.Id);
                foreach (var box in appChecks.Children.OfType<CheckBox>())
                {
                    box.IsChecked = false;
                    var item = (WorkspaceItem)box.Tag;
                    var entry = item.Target ?? entries[item.EntryId].FirstOrDefault();
                    if (entry is not null && string.IsNullOrWhiteSpace(entry.Arguments))
                    {
                        if (!choices.TryGetValue(entry.TargetPath, out var queue))
                            choices[entry.TargetPath] = queue = new();
                        queue.Enqueue(box);
                    }
                }
                placementItems.Clear();
                manualLayout = captured.Count > 0;
                foreach (var window in captured)
                {
                    var target = window.Target!;
                    if (!choices.TryGetValue(target.TargetPath, out var queue) || !queue.TryDequeue(out var box))
                    {
                        box = new CheckBox { Content = target.Name, Tag = window };
                        WireAppChoice(box);
                        appChecks.Children.Insert(0, box);
                    }
                    var item = (WorkspaceItem)box.Tag;
                    item.Capture = window.Capture;
                    item.LiveWindow = window.LiveWindow;
                    (item.X, item.Y, item.Width, item.Height) = (window.X, window.Y, window.Width, window.Height);
                    placementItems.Add(item);
                    box.IsChecked = true;
                }
            }
            finally { batching = false; }
            preview.RefreshItems();
            UpdateSelectedCount();
        }
        var capture = new Button { Content = "Capture windows" };
        capture.Click += (_, _) =>
        {
            var windows = WindowActionService.CaptureWindows();
            if (windows.Count == 0) { selectedCount.Text = "No windows found"; return; }
            ReplaceLayout(windows);
        };
        var clearSelection = new Button { Content = "Clear" };
        clearSelection.Click += (_, _) => ReplaceLayout([]);
        selectionActions.Children.Add(capture);
        selectionActions.Children.Add(clearSelection);
        var browse = new Button { Content = "Browse for an app…", HorizontalAlignment = HorizontalAlignment.Stretch };
        browse.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            InitializeWithWindow.Initialize(picker, _hwnd);
            foreach (var extension in new[] { ".exe", ".lnk", ".bat", ".cmd" }) picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            var existingChoice = appChecks.Children.OfType<CheckBox>().FirstOrDefault(box => box.Tag is WorkspaceItem item && (item.Target?.TargetPath.Equals(file.Path, StringComparison.OrdinalIgnoreCase) == true || item.EntryId != Guid.Empty && App.Configuration.Entries.FirstOrDefault(entry => entry.Id == item.EntryId)?.TargetPath.Equals(file.Path, StringComparison.OrdinalIgnoreCase) == true));
            if (existingChoice is not null) { existingChoice.IsChecked = true; existingChoice.Visibility = Visibility.Visible; return; }
            var target = new LauncherEntry { Name = Path.GetFileNameWithoutExtension(file.Name), TargetPath = file.Path, TargetType = LauncherTargetType.FilePath };
            var workspaceItem = new WorkspaceItem { Target = target, X = 0, Y = 0, Width = 100, Height = 100 };
            candidates.Add((target.Name, Guid.Empty, target));
            var box = new CheckBox { Content = target.Name, Tag = workspaceItem };
            WireAppChoice(box);
            appChecks.Children.Add(box);
            box.IsChecked = true;
            UpdateSelectedCount();
        };

        var narrowDialog = Content.XamlRoot.Size.Width < 1120;
        FrameworkElement identityFields;
        if (narrowDialog)
        {
            var identityStack = new StackPanel { Spacing = 6 };
            identityStack.Children.Add(name);
            identityStack.Children.Add(shortcut);
            identityFields = identityStack;
        }
        else
        {
            var identity = new Grid { ColumnSpacing = 18, Margin = new Thickness(0, 0, 0, 12) };
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            identity.Children.Add(name); Grid.SetColumn(shortcut, 1); identity.Children.Add(shortcut);
            identityFields = identity;
        }

        var appHeading = new Grid { ColumnSpacing = 8 };
        appHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        appHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        appHeading.Children.Add(new TextBlock { Text = "Apps", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(selectedCount, 1); appHeading.Children.Add(selectedCount);
        var appPanel = new StackPanel { Spacing = 7 };
        appPanel.Children.Add(appHeading);
        appPanel.Children.Add(new TextBlock { Text = "Capture replaces the selection with visible apps on your primary screen. You can also choose apps manually.", Opacity = .7, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        appPanel.Children.Add(search);
        appPanel.Children.Add(selectionActions);
        appPanel.Children.Add(browse);
        appPanel.Children.Add(new ScrollViewer { Content = appChecks, Height = narrowDialog ? 235 : 480, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var appCard = Card(); appCard.Padding = new Thickness(16); appCard.Margin = new Thickness(0); appCard.Child = appPanel;

        var layoutPanel = new StackPanel { Spacing = 8 };
        layoutPanel.Children.Add(new TextBlock { Text = "Desktop layout", FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        layoutPanel.Children.Add(new TextBlock { Text = "Drag a window to move it. Grab any edge or corner to resize; nearby edges snap together.", Opacity = .7, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        preview.Height = narrowDialog ? 320 : Math.Min(620, Math.Max(430, (Content.XamlRoot.Size.Width - 430) * 9 / 16 + 36));
        layoutPanel.Children.Add(preview);
        var layoutCard = Card(); layoutCard.Padding = new Thickness(14); layoutCard.Margin = new Thickness(0); layoutCard.Child = layoutPanel;
        FrameworkElement workspaceEditor;
        if (narrowDialog)
        {
            var editorStack = new StackPanel { Spacing = 12 };
            editorStack.Children.Add(appCard);
            editorStack.Children.Add(layoutCard);
            workspaceEditor = editorStack;
        }
        else
        {
            var editorColumns = new Grid { ColumnSpacing = 16, VerticalAlignment = VerticalAlignment.Stretch };
            editorColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
            editorColumns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            editorColumns.Children.Add(appCard); Grid.SetColumn(layoutCard, 1); editorColumns.Children.Add(layoutCard);
            workspaceEditor = editorColumns;
        }
        var fields = new StackPanel { Spacing = 10 };
        fields.Children.Add(identityFields);
        fields.Children.Add(windowsKey);
        fields.Children.Add(openOnNewDesktop);
        fields.Children.Add(repeatAction);
        fields.Children.Add(workspaceEditor);
        var workspaceDialogWidth = Math.Max(700, Math.Min(1500, Content.XamlRoot.Size.Width - 64));
        var dialog = new ContentDialog { Title = original is null ? "Create workspace" : "Edit workspace", Content = new ScrollViewer { Content = fields, MaxHeight = Math.Max(360, Content.XamlRoot.Size.Height - 130), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, PrimaryButtonText = "Save workspace", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, FullSizeDesired = true, Width = workspaceDialogWidth, MaxWidth = workspaceDialogWidth, XamlRoot = Content.XamlRoot };
        dialog.RequestedTheme = Navigation.RequestedTheme;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var selected = placementItems;
        if (string.IsNullOrWhiteSpace(name.Text) || binding is null || selected.Count == 0) { await ShowMessage("Workspace incomplete", "Enter a name, set a shortcut, and select at least one app."); return; }
        if (ShortcutRules.IsAssigned(App.Configuration, original?.Id ?? Guid.Empty, binding, original?.Enabled ?? true)) { await ShowMessage("Shortcut already assigned", "Choose a shortcut not used by an enabled app or workspace."); return; }
        var workspace = new Workspace { Id = original?.Id ?? Guid.NewGuid() }; workspace.Name = name.Text.Trim(); workspace.Shortcut = binding; workspace.Enabled = original?.Enabled ?? true; workspace.OpenOnNewDesktop = openOnNewDesktop.IsChecked == true; workspace.RepeatAction = (WorkspaceRepeatAction)Math.Clamp(repeatAction.SelectedIndex, 0, 3);
        workspace.Items = selected.Select(item => new WorkspaceItem { EntryId = item.EntryId, Target = item.Target, Capture = item.UneditedCapture(), LiveWindow = item.LiveWindow, X = item.X, Y = item.Y, Width = item.Width, Height = item.Height }).ToList();
        if (original is null) App.Configuration.Workspaces.Add(workspace);
        else App.Configuration.Workspaces[App.Configuration.Workspaces.IndexOf(original)] = workspace;
        SaveConfiguration(); RefreshHotkeys(); ShowWorkspaces();
    }

    private async Task DeleteWorkspace(Workspace workspace)
    {
        if (_editing) return;
        var dialog = new ContentDialog { Title = $"Remove {workspace.Name}?", PrimaryButtonText = "Remove", CloseButtonText = "Cancel", XamlRoot = Content.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        App.Configuration.Workspaces.Remove(workspace); SaveConfiguration(); RefreshHotkeys(); ShowWorkspaces();
    }

    private static LauncherEntry? CopyWorkspaceTarget(LauncherEntry? source) => source is null ? null : new LauncherEntry
    {
        Id = source.Id == Guid.Empty ? Guid.NewGuid() : source.Id,
        Name = source.Name,
        TargetPath = source.TargetPath,
        Arguments = source.Arguments,
        WorkingDirectory = source.WorkingDirectory,
        TargetType = source.TargetType,
        Shortcut = null,
        Enabled = true
    };
}
