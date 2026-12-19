# V7 round-2 residuals remediation — "fix everything"

Status: complete
Date: 2026-12-18
Parent: 2026-12-17-v7-ultra-audit-remediation.md (complete)

Scope: every genuinely-open residual from the ultra-audit inventory, plus the
user-authorized scope expansions (WPF reopen, window-close escalation,
duplicate-path dedup). Documented-intentional items (#25-#39 in the inventory)
stay as-is except where lifted below.

## Lane W — WPF shell reopen parity (HIGH risk, shipping app)
Files: MainWindow.xaml.cs (+ MainWindow.Utilities.cs if needed), .ai mirrors
1. Ctrl+Shift+T reopen: ClosedTabSnapshot metadata-only (cap 25), recording at
   RemoveTabAfterResourcesReleased funnel with originalTabStripIndex captured
   before removal; insert-at-clamped-index; pop-then-validate consume;
   TryValidateClosedFileForReopen with typed catches + terminal catch-all +
   localized toast; recents promotion; workflow gates inside ReopenLastClosedTab.
2. Shift discrimination: Key.T+Shift branch BEFORE plain Key.T (fixes misfire).
3. Alt guard: ModifierKeys.Alt early-return (AltGr parity with WinUI).
4. e.Handled ownership parity: own the chord before workflow-gate returns.
5. Duplicate-path dedup (shared with Lane X semantics): reopen/open of an
   already-open path activates the existing tab instead of duplicating.
Constraints: keep pinned strings verbatim (`public void AddNewHomeTab(`,
`public void OpenFileInNewTab(`, `private async void CloseTab(AppTab tab)`,
ActivateTab-before-CloseTab ordering, PerformanceLifecycle pin strings).

## Lane X — WinUI shell+editor residuals (HIGH risk)
Files: OpenNotes.WinUI/MainWindow.xaml.cs, OpenNotes.WinUI/Pages/EditorPage.xaml.cs, mirrors
1. Window-close escalation: force-complete path for hung release in window-close
   continuation, mirroring the tab-close escalation (design change, authorized).
2. Transient false prepare (#8): PrepareForCloseAsync returns true when a
   release is already in flight (prepare provably completed before release
   started; admission permanently closed) instead of failing lease validation
   once. Preserve correct semantics for pre-release states.
3. Duplicate-path dedup (#24): reopen + OpenFileInNewTab + drop/external open
   paths activate the existing tab when the path is already open (ordinal-
   ignore-case normalized compare); recents still promoted; document decision.

## Lane Y — prototype residual nits
Files: prototype/winui/winui.js (+index.html/css if needed), mirrors
1. pdf-active tile click: no more silent ignore — choose product-closest mock
   semantics (open clicked document in a NEW tab) + document in README disclose.
2. Wheel deltaMode normalization in both wheel handlers.
3. Double-announce on last-tab close: single coherent live-region mutation.
4. Delete on focused .tab-close performs the close (APG).
5. Dead is-empty/data-empty hooks: implement a subtle visual empty affordance
   OR remove — reconcile with Lane E pins (is-empty may be pinned).
6. Blank/start tabs reuse file-text glyph (#30): use a suitable home/new glyph.

## Lane Z — native Home residuals
Files: OpenNotes.WinUI/Pages/HomePage.xaml.cs, HomePageDragDropHelper.cs,
OpenNotes.WinUI/Controls/PageTemplatePickerDialog.cs, mirrors
1. Mixed drops: report skipped unsupported files (toast count or dialog) when
   some files import and some don't (#5).
2. Path normalization in folder-drop membership guard: Path.GetFullPath
   canonicalization before membership compare (#6).
3. AddToSelection must not confirm+close in insert mode — implement selection-
   only semantics for ISelectionItemProvider (#7).

## Lane T — contract tests (after W/X/Y/Z)
Files: OpenNotes.Tests/*.cs as needed, mirrors
1. WPF reopen contract mirroring the WinUI pins (new fixture or extend existing).
2. WinUI dedup/escalation/prepare pins.
3. Prototype nit-fix pins; reconcile any pins Lane Y invalidates.
4. Home/Z-fix pins.

## Docs closeout (controller)
- Fix doc drift: overhaul doc still lists bookmark-sidecar fault as open
  residual — it was fixed in Lane B (inventory #20).
- Record round-2 in the integration record + PROJECT_CONTEXT.
- .arts/ RESOLVED: deliberately tracked IDE config, no action.

## Non-goals
Documented-intentional items #25-#39 remain (narrow-sidebar mock behavior,
toast-first Escape, dead theme tokens stay documented-not-deleted, etc.).
No commit/push/release. No real native-app launch.
