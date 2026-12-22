using Microsoft.UI.Dispatching;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using QuickMacro.Models;
using QuickMacro.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using WinForms = System.Windows.Forms;
using Windows.System;
using WinRT.Interop;

namespace QuickMacro.WinUI;

public sealed partial class MainWindow : Microsoft.UI.Xaml.Window
{
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly HotkeyWindow _hotkeys;
    private readonly WinForms.NotifyIcon _tray;
    private bool _exiting;
    private bool _firstActivation = true;
    private bool _darkTheme;
    private bool _editing;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

    public MainWindow()
    {
        InitializeComponent();
        ApplyTheme();
        Navigation.ActualThemeChanged += (_, _) => { ApplyThemeSurfaces(); if (_tray is not null && !_editing && Navigation.SelectedItem is not null) RefreshCurrentPage(); };
        ExtendsContentIntoTitleBar = false;
        _hwnd = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(_hwnd));
        var iconPath = Path.Combine(AppContext.BaseDirectory, "QuickMacro.ico");
        if (File.Exists(iconPath)) _appWindow.SetIcon(iconPath);
        _appWindow.Resize(new Windows.Graphics.SizeInt32(1600, 950));
        _appWindow.Closing += OnAppClosing;
        Closed += (_, _) => Cleanup();
        _tray = CreateTrayIcon();
        _hotkeys = new HotkeyWindow(_hwnd, OnHotkey);
        _hotkeys.Service.RegistrationFailed += message => Notify("Shortcut unavailable", message, WinForms.ToolTipIcon.Warning);
        Activated += (_, _) =>
        {
            if (!_firstActivation) return;
            _firstActivation = false;
            if (App.Configuration.Settings.StartMinimized) _appWindow.Hide();
            if (App.LoadWarning is not null) Notify("QuickMacro configuration", App.LoadWarning, WinForms.ToolTipIcon.Warning);
        };
        Navigation.SelectedItem = Navigation.MenuItems[0] as NavigationViewItem;
        RefreshHotkeys();
    }

    private WinForms.NotifyIcon CreateTrayIcon()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open QuickMacro", null, (_, _) => _dispatcher.TryEnqueue(ShowMainWindow));
        menu.Items.Add("Workspaces", null, (_, _) => _dispatcher.TryEnqueue(() => NavigateTo("workspaces")));
        var hidden = new WinForms.ToolStripMenuItem("Hidden apps");
        hidden.DropDownOpening += (_, _) =>
        {
            foreach (WinForms.ToolStripItem item in hidden.DropDownItems.Cast<WinForms.ToolStripItem>().ToArray()) { hidden.DropDownItems.Remove(item); item.Dispose(); }
            foreach (var window in WindowActionService.GetHiddenWindows())
                hidden.DropDownItems.Add($"{window.EntryName} — {window.WindowTitle}", null, (_, _) => WindowActionService.RestoreHiddenWindow(window.Handle));
            if (hidden.DropDownItems.Count == 0) hidden.DropDownItems.Add("No hidden apps").Enabled = false;
        };
        menu.Items.Add(hidden);
        menu.Items.Add("Reload configuration", null, (_, _) => _dispatcher.TryEnqueue(ReloadConfiguration));
        menu.Items.Add("Settings", null, (_, _) => _dispatcher.TryEnqueue(() => NavigateTo("settings")));
        menu.Items.Add("Enable/disable shortcuts", null, (_, _) => _dispatcher.TryEnqueue(ToggleShortcuts));
        menu.Items.Add("Exit", null, (_, _) => _dispatcher.TryEnqueue(ExitApplication));
        var icon = new WinForms.NotifyIcon();
        icon.Text = "QuickMacro";
        var iconPath = Path.Combine(AppContext.BaseDirectory, "QuickMacro.ico");
        icon.Icon = File.Exists(iconPath) ? new System.Drawing.Icon(iconPath) : System.Drawing.SystemIcons.Application;
        icon.ContextMenuStrip = menu;
        icon.Visible = true;
        icon.DoubleClick += (_, _) => _dispatcher.TryEnqueue(ShowMainWindow);
        return icon;
    }

    private void OnAppClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_exiting && App.Configuration.Settings.MinimizeToTray)
        {
            args.Cancel = true;
            sender.Hide();
        }
    }

    private void Cleanup()
    {
        _exiting = true;
        _hotkeys.Dispose();
        App.Launcher.StopAndRestoreWindows();
        _tray.Visible = false;
        var menu = _tray.ContextMenuStrip;
        _tray.Dispose();
        menu?.Dispose();
    }

    private void NavigateTo(string page)
    {
        ShowMainWindow();
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>().First(item => Equals(item.Tag, page));
    }

    private void ReloadConfiguration()
    {
        if (_editing) { Notify("QuickMacro", "Finish editing before reloading."); return; }
        var load = App.Repository.Load();
        WindowActionService.RestoreAllHiddenWindows();
        App.Configuration = load.Configuration;
        ApplyTheme();
        RefreshHotkeys();
        RefreshCurrentPage();
        if (load.Warning is not null) Notify("QuickMacro configuration", load.Warning, WinForms.ToolTipIcon.Warning);
    }

    private void RefreshCurrentPage()
    {
        switch ((Navigation.SelectedItem as NavigationViewItem)?.Tag as string)
        {
            case "workspaces": ShowWorkspaces(); break;
            case "settings": ShowSettings(); break;
            default: ShowShortcuts(); break;
        }
    }

    private void Notify(string title, string message, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info)
    {
        if (!_exiting) _tray.ShowBalloonTip(4000, title, message, icon);
    }

    private void ShowMainWindow() { _appWindow.Show(); Activate(); }
    private void ExitApplication() { _exiting = true; Close(); }

    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer?.Tag is not string page) return;
        switch (page)
        {
            case "shortcuts": ShowShortcuts(); break;
            case "workspaces": ShowWorkspaces(); break;
            case "settings": ShowSettings(); break;
        }
    }

    private async Task RunEntry(LauncherEntry entry)
    {
        try
        {
            await App.Launcher.LaunchAsync(entry, App.Configuration.Settings.PreventDuplicateLaunches);
            if (App.Configuration.Settings.ShowLaunchNotifications) Notify("QuickMacro", $"Shortcut action completed for {entry.Name}");
        }
        catch (Exception ex) { Notify("Could not run shortcut", ex.Message, WinForms.ToolTipIcon.Error); }
    }

    private async Task RunWorkspace(Workspace workspace)
    {
        try
        {
            var errors = await App.Workspaces.LaunchAsync(workspace, App.Configuration.Entries);
            if (errors.Count > 0) Notify($"Workspace {workspace.Name}", string.Join(Environment.NewLine, errors), WinForms.ToolTipIcon.Warning);
        }
        catch (Exception ex) { Notify("Could not launch workspace", ex.Message, WinForms.ToolTipIcon.Error); }
    }

    private void OnHotkey(Guid id)
    {
        if (_editing || _exiting) return;
        var entry = App.Configuration.Entries.FirstOrDefault(value => value.Id == id);
        if (entry is not null) { _ = RunEntry(entry); return; }
        var workspace = App.Configuration.Workspaces.FirstOrDefault(value => value.Id == id);
        if (workspace is not null) _ = RunWorkspaceShortcut(workspace);
    }

    private async Task RunWorkspaceShortcut(Workspace workspace)
    {
        try
        {
            var errors = await App.Workspaces.HandleShortcutAsync(workspace, App.Configuration.Entries);
            if (errors.Count > 0) Notify($"Workspace {workspace.Name}", string.Join(Environment.NewLine, errors), WinForms.ToolTipIcon.Warning);
        }
        catch (Exception ex) { Notify("Could not run workspace shortcut", ex.Message, WinForms.ToolTipIcon.Error); }
    }

    private void RefreshHotkeys()
    {
        if (_exiting) return;
        var config = App.Configuration;
        _hotkeys.Service.Replace(config.Entries, config.Workspaces, config.Settings.EnableAllShortcuts);
    }

    private void ToggleShortcuts() { App.Configuration.Settings.EnableAllShortcuts = !App.Configuration.Settings.EnableAllShortcuts; SaveConfiguration(); RefreshHotkeys(); RefreshCurrentPage(); }
    private void SaveConfiguration() { try { App.Repository.Save(App.Configuration); } catch (Exception ex) { ApplyTheme(); RefreshCurrentPage(); RefreshHotkeys(); Notify("Could not save settings", ex.Message, WinForms.ToolTipIcon.Error); } }
    private void ApplyTheme()
    {
        var theme = App.Configuration.Settings.ThemeMode switch { "Dark" => ElementTheme.Dark, "Light" => ElementTheme.Light, _ => ElementTheme.Default };
        Navigation.RequestedTheme = theme;
        PageHost.RequestedTheme = theme;
        _darkTheme = theme == ElementTheme.Dark || theme == ElementTheme.Default && Navigation.ActualTheme == ElementTheme.Dark;
        ApplyThemeSurfaces();
    }

    private void ApplyThemeSurfaces()
    {
        if (App.Configuration.Settings.ThemeMode == "System") _darkTheme = Navigation.ActualTheme == ElementTheme.Dark;
        Navigation.Background = new SolidColorBrush(_darkTheme ? ColorHelper.FromArgb(255, 13, 19, 29) : Colors.White);
        PageHost.Background = new SolidColorBrush(_darkTheme ? ColorHelper.FromArgb(255, 15, 21, 32) : ColorHelper.FromArgb(255, 246, 248, 251));
    }

    private async Task ShowMessage(string title, string message)
    {
        var dialog = new ContentDialog { Title = title, Content = message, CloseButtonText = "OK", XamlRoot = Content.XamlRoot };
        await dialog.ShowAsync();
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private static bool IsKeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    private sealed class HotkeyWindow : IDisposable
    {
        private const uint WmHotkey = 0x0312;
        private const nuint SubclassId = 0x514D;
        private readonly IntPtr _hwnd;
        public GlobalHotkeyService Service { get; }
        private readonly SubclassProc _proc;
        private bool _disposed;

        public HotkeyWindow(IntPtr hwnd, Action<Guid> invoke)
        {
            _hwnd = hwnd; Service = new GlobalHotkeyService(hwnd); Service.Triggered += invoke; _proc = WindowProc;
            if (!SetWindowSubclass(hwnd, _proc, SubclassId, IntPtr.Zero)) throw new InvalidOperationException("Could not attach QuickMacro keyboard shortcuts to the window.");
        }

        private IntPtr WindowProc(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam, UIntPtr subclass, IntPtr data)
        {
            if (message == WmHotkey && Service.Dispatch(unchecked((int)wParam.ToUInt64()))) return IntPtr.Zero;
            return DefSubclassProc(hwnd, message, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return; _disposed = true;
            Service.Dispose(); RemoveWindowSubclass(_hwnd, _proc, SubclassId);
        }

        private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam, UIntPtr subclass, IntPtr data);
        [DllImport("comctl32.dll", SetLastError = true)] private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc callback, UIntPtr id, IntPtr data);
        [DllImport("comctl32.dll", SetLastError = true)] private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc callback, UIntPtr id);
        [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, UIntPtr wParam, IntPtr lParam);
    }
}
