# V7 Ultra-Audit Remediation Plan

> Date: 2026-12-17
> Status: complete — all lanes A–G APPROVED; final integrated validation green 2026-12-18 (build 0/0; 45/45 targeted; 120/120 broad regression; prototype runtime-verified in Ego Lite; no commit/push/release)
> Scope: fix confirmed defects from the 50-agent audit swarm over the V7
> Mica Studio overhaul and the browser-tabs/visual-polish follow-up.
> Constraints: local only — no commit, push, release, installer work, or
> real native-app launch. WPF implementation files, UpdateCheckService,
> installer.iss, and release workflows remain a preservation boundary
> (do not touch). Prototype stays static/dependency-free/memory-only.

## Audit outcome summary

50 read-only audit agents covered: prototype tab model/close/reopen/keyboard/
focus/visuals/ARIA/overflow/responsive/markup/docs/no-network boundary;
native reopen metadata/recording funnel/admission/index restoration/
accelerators/workflow gates/threading/Home reopen/T9 protocol/rollback/
focus/memory/tests; V7 regression sweeps (theme tokens, shell chrome,
editor keyboard, editor lifecycle, home selection/drop/tiles, animation,
XAML wiring); diff hygiene, scope preservation, mirrors, requirements
traceability.

### Confirmed false positives — do not re-report or fix

- "Missing artifacts" — artifacts/ exists on disk (35 files) but is
  gitignored; explore agents cannot see ignored paths.
- "No bin/obj" — same cause.
- Timed-out close continuations resume off-thread — disproven earlier;
  DispatcherQueueSynchronizationContext is installed by generated main.
- role="tab" without tabpanel/aria-controls in prototype document strip —
  accepted design decision (no real per-tab panels); documented.
- Prototype initial load shows Home despite seeded active PDF tab —
  intentional inspection-surface contract.
- Ctrl+W inside text inputs (native) — WPF parity, intentional.

### Requirements traceability (agent A50)

- Prototype + WinUI: all 7 user requirements met.
- WPF shipping app: no Ctrl+Shift+T reopen (out of scope — WPF is a
  preservation boundary). Pre-existing: Ctrl+Shift+T misfires as Ctrl+T
  in WPF. Flagged to user as a scope decision; not fixed in this plan.

## Lane A — native shell correctness (MainWindow.xaml.cs)

Files: OpenNotes.WinUI/MainWindow.xaml.cs, .ai/OpenNotes.WinUI/MainWindow.md

1. MEDIUM: TryValidateClosedFileForReopen lacks terminal catch-all —
   unexpected exception escapes into PreviewKeyDown → crash, after the
   history entry was already popped. Fix: terminal catch returning false
   with access-denied toast.
2. MEDIUM: RootGrid_PreviewKeyDown gated branches (Ctrl+Shift+T, Ctrl+T,
   Ctrl+Tab, ring-walk exhaustion) return without e.Handled → chords leak
   into focused controls mid-workflow. Ctrl+W already marks handled —
   make symmetric.
3. MEDIUM: hung ReleaseResourcesAsync permanently deadlocks ALL tab/file
   creation (marker never cleared; comment about retry-join is wrong).
   Fix: bounded second escalation in ContinueTimedOutTabCloseAsync —
   after a further timeout, force-remove the tab (save already completed
   before release started, so no data loss) and drop the marker.
4. LOW: zero-tab shell after window-close rollback zombie sweep —
   AddNewHomeTab gated while _windowCloseWorkflowActive still true.
   Fix: deferred reseed once workflow flags clear.
5. LOW: programmatic activation/reopen doesn't ScrollIntoView — off-screen
   pill. Fix: scroll active tab into view on activation paths.
6. LOW: reopen doesn't promote file in recents (every other open path
   does). Fix: RecentFilesService.AddOrPromote after validation.
7. LOW: toast fade-in storyboard orphaned in AnimateToastOut — HoldEnd
   permanently pins ToastBorder.Opacity, accumulates storyboards.
   Fix: stop prior storyboard before reassigning field.

## Lane B — editor correctness (EditorPage.xaml.cs)

Files: OpenNotes.WinUI/Pages/EditorPage.xaml.cs, .ai mirror

1. MEDIUM: loading-overlay chord gate incomplete — Ctrl+X/D/C, Delete/Back,
   zoom chords, PageUp/Down/Home/End still mutate/navigate half-built page
   tree (Ctrl+M/A were fixed; siblings missed). Fix: extend gate.
2. MEDIUM (pre-existing T9): post-cleanup-failed release can never be
   retried — permanently unclosable zombie tab, can wedge window close.
   PrepareForCloseAsync re-entry fails lease validation because the
   operation session was cancelled during cleanup. Fix: retry path must
   not require a fresh session lease for an already-cleaned-up editor.
3. LOW: PdfSearchTextBox not in Escape ownership exemption — generic sweep
   closes panel AND force-resets active tool; dead handler code.
4. LOW: ClosePdfSearch focus re-park can silently fail — add fallback.
5. LOW: JumpToPage stamps indicator even when ChangeView refuses.
6. LOW: DocumentSnapshotAction can vanish from both undo ledgers on a
   post-reload partial failure (bookmark sidecar exception after byte
   restore succeeded) — undo produces no redo entry and no toast.
7. INFO: stale #C42B1C danger fallbacks (2 sites) — normalize to B42318.

## Lane C — prototype forced-colors + responsive CSS

Files: prototype/winui/winui.css, .ai/prototype/winui/winui.css.md

1. HIGH(UX): real forced-colors strips color:transparent → every tile
   looks selected. Fix: forced-color-adjust:none on unselected badge icon.
2. HIGH(UX): no hover indication for most controls in real FC (state-layer
   backgrounds forced to Canvas). Fix: FC hover hairline rules.
3. MEDIUM: ink-tray loses all separation (HC + FC). Fix: border.
4. MEDIUM: disabled states lack explicit GrayText mapping in FC.
5. MEDIUM: simulated-HC hover near-invisible on uncovered controls
   (chrome/tool/caption/tab-close/zoom/qa/secondary/danger).
6. LOW: qa-button.is-active omitted from FC Highlight list; pdf-pill
   fills collapse in FC; selection badge FC representation.
7. RESPONSIVE MEDIUM: expanded sidebar at 320px squeezes document to
   ~76px — calc(100% - 120px) reserve never actually protects the
   document. Fix reserve math and/or collapse threshold.
8. LOW: toast-open search-panel metrics override narrow layout metrics
   (specificity conflict); search-panel no positive height floor;
   app-window height depends on flex stretch alone; dead .prototype-note
   font rule.
9. NIT: tab separator off-center (-3px vs -2.5px); simulated-HC active
   tab close affordance uses --disabled color; dead --window/--canvas
   tokens (verify unused before removal).
10. Document (no code change): wide-tab collapses to same width ≤700px —
    intentional narrow-layout adaptation.

## Lane D — prototype interactions (winui.js + index.html)

Files: prototype/winui/winui.js, prototype/winui/index.html,
.ai/prototype/winui/winui.js.md, .ai/prototype/winui/index.md

1. MEDIUM(ARIA): .tab-close buttons are permanent Tab stops inside a
   roving-tabindex tablist; arrow keys dead when focus on close button.
   Fix: tabindex=-1 + arrow keys jump to owning tab-select.
2. MEDIUM-LOW(ARIA): no Delete-key close for focused tab. Add it.
3. MEDIUM(focus): Clear in selection bar disables the focused button →
   focus drops to body. Fix: redirect focus.
4. MEDIUM(UX): clicking a clipped tab doesn't scrollIntoView; no wheel
   scrolling for overflowed strip. Fix both (+ replacement scroll on close).
5. MEDIUM(mock fidelity): file tile click with active blank tab refuses —
   product converts the current tab into the document. Implement
   conversion (blank → pdf, retitle).
6. LOW: Ctrl+S fires on Ctrl+Shift+S (missing !shiftKey).
7. LOW: Ctrl+W/Ctrl+Shift+T/Ctrl+F preventDefault before no-op guards —
   reorder so default isn't suppressed when action can't run.
8. LOW: middle-click close missing (auxclick) — browser+product parity.
9. LOW: closedTabs unbounded — cap at 25 like native.
10. LOW: reduced-motion transient toast display time is SHORTER (900ms vs
    2600) — inverted. Display duration should not shrink.
11. LOW: Enter in documentSearchInput is a dead end — activate first result.
12. LOW: search panel state leaks across view switches — collapse on exit.
13. LOW: stale editor rAF consumes pendingDocumentPageRestore after
    same-frame return Home — re-check state.view in the rAF.
14. LOW: aria-keyshortcuts "Control+T" incomplete — add Meta+T; consider
    announcements on tab open/close/reopen in tabStripStatus live region.
15. LOW(HTML): zoom-label missing type="button"; footer chord list omits
    Ctrl+S/Ctrl+F; dead i-folder-open symbol (remove).
16. Document (no code change): transient-toast-first Escape ordering —
    deliberate topmost-first; narrow auto-collapse — intentional.

## Lane E — contract test hardening (after lanes A, B, D)

Files: OpenNotes.Tests/WinUiV7ExperienceSourceTests.cs, .ai mirror

1. HIGH(test-infra): SliceMethodBody misses internal/protected member
   boundaries → slices bleed into neighbors (silent-pass hazard across
   ~15 tests). Add boundaries.
2. Prototype contract gaps: pin `return false` bailout, empty-stack
   guard, editorView.hidden immediate-vs-deferred branch, delegation
   invocations scoped to slices, fail-closed slicer (string.Empty).
3. Native contract gaps: pin else-if exclusivity + e.Handled on chords,
   originalTabStripIndex pre-removal capture, full workflow gate,
   pop-before-validate consumption, Lane A behavior changes (catch-all,
   escalation, scroll-into-view, recents promotion), Lane B gate widening.
4. Scope positional-ordering assertions to method slices where cheap.

## Lane F — native Home/picker polish

Files: OpenNotes.WinUI/Pages/HomePage.xaml{,.cs},
OpenNotes.WinUI/Controls/PageTemplatePickerDialog.cs, mirrors

1. LOW-MED: silent dead drop — external drag of non-importable files gets
   positive Copy affordance then nothing. Show unsupported-type feedback.
2. LOW: FolderTile_Drop lacks self-membership no-op guard (page drop has
   it); MoveToFolder can fabricate phantom entry for deleted file.
3. LOW: add tile activation surface doesn't fill its slot (~48px dead).
4. LOW: duplicated accessible names in UIA tree (Border + inner Button).
5. LOW: template-picker cards expose no selection state to UIA.
6. LOW: selection-bar reflow ignores text-only growth (language change);
   SelectionSummaryText has no trimming.
   Skip/document (debatable): Move-vs-Copy advertisement, NavigateUp
   selection evaporation, OS animation-toggle live detection (WinUI has no
   notification API; document as known platform limitation).

## Lane G — docs alignment (after all lanes)

Files: prototype/winui/README.md, .ai/prototype/winui/README.md,
.ai/docs/2026-12-16-v7-mica-studio-overhaul.md, .ai/PROJECT_CONTEXT.md,
this plan's closeout

1. Product-vs-prototype semantic disclosures (A33): product enforces ≥1
   tab (close hidden at one tab; last close → fresh Home tab); product
   opens files INTO the current Home tab; product replacement selection
   is rightmost-last vs prototype right-neighbor; native reopen restores
   no view state (prototype restores mock page/zoom); middle-click close.
2. README: Alt+S/Alt+F and QA Sidebar/Search buttons share the PDF-tab
   guard caveat; zero-tab copy is SR-only.
3. Integration record: ultra-audit remediation section + final counts.
4. WPF Ctrl+Shift+T gap: document scope decision.

## Non-goals

- No WPF implementation changes (preservation boundary).
- No template-picker/design changes beyond the listed polish.
- No commit/push/release. No real native-app launch.
- Dead-token removal only where tests don't pin them (verify first;
  ThemeSurfaceOpacity/ThemeWindowOutlineBrush are referenced by token
  contracts — prefer documenting over deleting).
