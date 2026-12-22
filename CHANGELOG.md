# Changelog

## Unreleased — stability, performance and delivery

### Fixed
- Prevent repeated hotkey activation, surface registration conflicts, and reject conflicting app/workspace shortcuts.
- Restore hidden windows through the WinUI tray and on shutdown; guard against overlapping workspace actions and unverified desktop closure.
- Preserve useful configuration data on malformed input, validate IDs, and reject invalid workspace layouts.
- Improve layout editor dragging/resizing and prevent invalid edits from changing saved shortcuts.

### Improved
- Discover installed apps off the UI thread, scan shortcuts once, and cache process-path lookups during a window scan.
- Track only observable active processes for duplicate-launch prevention and start workspace apps before waiting for their windows.
- Split WinUI source by feature and document the code map for targeted development.

- Limit repeat actions to placed session windows and require shell IDs for browser app matching.
- Reuse layout visuals while dragging, fill vacant tiles, and keep unchanged global shortcuts registered.
- Roll back failed saves and provide a manual stable-release check in WinUI settings.

### Delivery
- Cache NuGet packages and add opt-in retention for managed CI prereleases.
- Build and test automatically on each push; publish a Windows x64 installer EXE, complete portable ZIP, SHA-256 checksums and commit notes.
- Publish successful main-branch builds as prereleases; preserve intentional version-tag releases.
- Correct the local installer publish target to use the primary WinUI app.

Windows integration and performance benchmarking are still required before a stable release.

## v1.0.0-beta.3 — 2026-10-14

### Added

- WinUI 3 is the primary QuickMacro app, with the legacy WinForms build retained as a fallback.
- Added application shortcut and workspace pages with an interactive workspace layout editor.
- Added light, dark, and system appearance options, plus updated app branding.
- Added controls for enabling and disabling global macro shortcuts.
- Added installed-app discovery and browsing for applications while building workspaces.
- Added screenshots of the WinUI 3 app to the project documentation.

### Improved

- Expanded the main window and shortcut/workspace dialogs to make more room for their controls.
- Improved responsive shortcut cards and workspace editor layout.
- Refined dark-theme contrast and the add-shortcut form labels and actions.
- Updated the release workflow to build the WinUI 3 app and package the complete self-contained x64 publish folder in a ZIP.

### Notes

- This is a beta release. Window activation, minimize, close, and workspace positioning can vary by target app and Windows behavior; test your own apps before relying on a layout.
- The Windows x64 package is unsigned. Windows SmartScreen may show a warning.
