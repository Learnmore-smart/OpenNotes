# MainWindow.Utilities

> V5.1.2 settings notifications flow through the shared Lucide toast renderer.

## Purpose

Shared settings, localization, tab refresh, and settings-dialog orchestration for the main window.

## Constraints

- Settings previews must be reversible when the dialog is cancelled.
- Persist settings only after the user confirms Save.
- Open editor tabs receive live settings changes without reloading document content.

## Open Threads

- `CheckForUpdatesMenuItem` uses the existing `ApplyLocalization()` refresh path and retains the checking-state label across language changes.
- The busy-state conditional wraps two literal `LocalizationService.Get` calls so `tools/verify-i18n.ps1` can statically prove both catalog keys.
- Localize `CheckForUpdatesMenuItem` through the existing `ApplyLocalization()` refresh path.
- Keep this mirror synchronized when settings or theme propagation changes.

## V5 Completion Status

- Settings preview applies language and ThemeService resources immediately, propagates the complete settings snapshot to open EditorPage tabs, and restores the original snapshot on cancel.
- Wave5 preview passes `WorkspaceBackdrop` to `ThemeService` so the editor surround changes live while PDF page/image layers remain untouched; save/reopen persists the value through `AppSettingsService`.
- Localization refresh no longer overwrites a live preview with persisted settings.

- 2026-11-18: The update command continues to advertise available releases after a language change.
