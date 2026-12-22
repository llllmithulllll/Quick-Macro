# QuickMacro code map
Start here for small, targeted changes. Paths are relative to the repository root; no generated binaries or screenshots are needed for most code tasks.

| Task | Open first | Related files / symbols |
|---|---|---|
| App lifecycle, tray, hotkeys | `src/QuickMacro.WinUI/MainWindow.xaml.cs` | `App.xaml.cs`; `GlobalHotkeyService.Replace`, `OnHotkey`, `Cleanup` |
| Shortcut cards/editor | `src/QuickMacro.WinUI/MainWindow.Shortcuts.cs` | `ShortcutRules`, `LauncherEntry` |
| Workspaces/editor | `src/QuickMacro.WinUI/MainWindow.Workspaces.cs` | `WorkspaceLayoutEditor.cs`, `WorkspaceLayout`, `WorkspaceService` |
| Settings, backup | `src/QuickMacro.WinUI/MainWindow.Settings.cs` | `ConfigurationRepository`, `StartupService`, `MainWindow.Updates.cs` |
| Shared UI building blocks | `src/QuickMacro.WinUI/MainWindow.Layout.cs` | `MainWindow.xaml` |
| Launch and duplicate detection | `src/QuickMacro/Services/LauncherService.cs` | `WindowActionService.TryApply`, `ShortcutRules.ValidateEntry` |
| Win32 window discovery/placement | `src/QuickMacro/Services/WindowActionService.cs` | `Scan.Snapshots`, `PlaceWindow`, virtual desktop methods |
| App discovery | `src/QuickMacro/Services/InstalledAppCatalog.cs` | `BrowserAppCatalog.cs`, StoreAppCatalog in LauncherService |
| Configuration and JSON compatibility | `src/QuickMacro/Models/LauncherEntry.cs` | `ConfigurationRepository.cs`, `ShortcutRules.cs`, tests |
| Legacy WinForms | `src/QuickMacro/UI/MainForm.cs` | `EntryDialog.cs`, `WorkspaceDialog.cs`, `GlobalHotkeyService.cs` |
| Distribution | `packaging/Publish-Windows.ps1` | `QuickMacro.iss`, `.github/workflows/release.yml` (CI/CD) |

Flow: UI or WM_HOTKEY → launcher/workspace service → Win32/shell → UI/tray feedback.
Both frontends share services and config. Keep persisted enum numbers and schema defaults compatible.
Prefer searching symbols (e.g. `rg -n 'TryApply|PlaceWindow' src`) and reading only touched methods/dependencies. Avoid `bin/`, `obj/`, screenshots, and unrelated legacy files unless a shared-service change requires them. Use `git diff --stat`, then `git diff -- <path>` for review. Add a regression test for changed logic. Run the Windows build/tests before release. Keep this map updated only when responsibilities or paths change.
