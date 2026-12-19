# V7 “Mica Studio” WinUI 3 Experience Overhaul — Integration Record

Date: 2026-12-17  
Status: complete for local-only verification, including the 2026-12-17 browser-tabs/visual-polish follow-up and the 2026-12-17/18 ultra-audit remediation; real-app smoke remains explicitly out of scope

## Scope

User-directed visual/UX overhaul of `OpenNotes.WinUI` only. The legacy WPF shell, PDF/ink/save architecture, release workflow, installer, Windows shell state, and real application windows remained out of scope. Browser verification was limited to the local static prototype in Ego Lite.

## Documents

- Design spec: `docs/superpowers/specs/2026-12-16-winui3-mica-studio-design.md`
- Implementation plan: `docs/superpowers/plans/2026-12-16-winui3-mica-studio-overhaul.md`
- RED fixture: `OpenNotes.Tests/WinUiV7ExperienceSourceTests.cs`

## Safety snapshot and preservation audit

The checkout began this overhaul with extensive uncommitted user/prior work. Snapshot artifacts:

- `artifacts/pre-v7-overhaul-uncommitted-changes.patch`
- `artifacts/pre-v7-overhaul-git-status.txt`

Final preservation audit result:

- 22 files whose snapshot hunks were outside the V7 implementation surface still have diffs exactly matching the snapshot.
- 13 files were intentionally extended by V7 work or mirror/test synchronization; none of the snapshot files is missing.
- Every substantive line added by the pre-overhaul snapshot is still present in the current tree except seven literal XAML visual values in `OpenNotes.WinUI/Pages/EditorPage.xaml`. Those seven were deliberately superseded by the approved V7 visual contracts rather than reverted: hard-coded thumbnail/toolbar/tray radii moved onto radius tokens, the toolbar background moved to `ThemeToolbarTranslucentBrush`, toolbar horizontal scrollbar chrome became hidden, and the vertical-scroll disabled attribute survived with different XML shape because the toolbar lanes now have explicit child structure.
- The important pre-existing functional hunks are intact: pen/capture isolation, thumbnail 118×146 sizing and redesigned label strip, the split toolbar lanes with centered page-jump host, selection-marquee icon update, update-check work, WPF editor/shell work, and the pre-existing untracked `WinUiFluentPolishSourceTests` mirror.
- WPF implementation files in the snapshot (`Controls/*`, `MainWindow*`, `Pages/EditorPage*`) exactly match their pre-overhaul diffs; the overhaul did not extend or revert them.
- `OpenNotes.Core/Services/UpdateCheckService.cs` also exactly matches its pre-overhaul diff. `installer.iss` and `.github/workflows/release.yml` have no diff.

## Implemented lanes

1. Theme foundation: system-aware accent derivation, contrast flooring, high-contrast/reduced-transparency fallbacks, semantic danger foreground, radius/paper/translucency tokens, and Fast/Base/Slow motion tokens.
2. Shell chrome: Mica/acrylic fallback chain, unified chrome/tab strip polish, system focus visuals, keyboard-visible close affordance, tab close/focus/storyboard lifecycle fixes, bounded title truncation, overflow/pinned-new-tab behavior, localized shell accessible names, and polite toast live region.
3. Home library: full-card activation, declarative accessible names, selection/move semantics, drop ownership before async work, honest no-op/self-drop behavior, smooth-scroll cleanup, responsive selection bar, template-picker UIA names, and visual radius/elevation polish.
4. Editor: tokenized paper/toolbar/sidebar surfaces, hidden toolbar scrollbar chrome with panning preserved, z-band ordering, smooth page jumps under OS animation, load-time interaction teardown, drop ownership, pending-jump invalidation, primary-mouse gesture gates, centralized undo/redo keyboard ownership, loading-overlay chord gates, and final snapshot undo/redo ledger ownership.
5. Prototype: dependency-free static `prototype/winui/` mock with rounded Mica Studio visuals, light/dark/high-contrast-like themes, responsive narrow layouts, selection/search/sidebar/toast interactions, keyboard/ARIA/focus-visible support, and reduced-motion behavior.
6. Correctness/UIA follow-ups: dialog gate serialization, template accessible names, localized shell names, lifecycle documentation sync, and the final `DocumentSnapshotAction` undo/redo transfer fix.

## Review evidence

- Initial RED gate: the new V7 fixture failed 9/9 before implementation, as planned.
- Parallel specialist audit lanes reviewed theme/color, shell lifecycle/focus, editor correctness, Home interactions, accessibility, Windows compatibility, prototype responsive behavior, source-contract quality, documentation drift, and final integration.
- Prototype spec and quality re-reviewers approved the polished prototype.
- The final editor correctness lane initially received NEEDS FIXES for two medium issues. Both were fixed and independently re-reviewed:
  - `DocumentSnapshotAction` is now popped into local ownership before its reload can clear the undo/redo ledgers, restored only for pre-reload refusal/fault, and transferred across undo ↔ redo after validated success.
  - Ctrl+M and Ctrl+A are blocked while the loading overlay is active.
- Follow-up spec review: PASS. Follow-up code-quality review: APPROVED. Final whole-diff blocker review: APPROVED with no blocker/critical/high-risk issue found.

## Final local verification

- `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj --no-restore -p:Platform=x64 --nologo`: PASS, 0 warnings, 0 errors.
- `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --no-restore --nologo --filter "FullyQualifiedName~WinUiV7ExperienceSourceTests"`: PASS, 28/28.
- `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --no-build --no-restore --nologo --filter "FullyQualifiedName~WinUi|FullyQualifiedName~Home|FullyQualifiedName~Localization|FullyQualifiedName~Theme"`: PASS, 162/162.
- Unfiltered `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --no-restore --nologo` was attempted. It reached 198 passed / 0 failed, then the test host aborted in the already documented pre-existing WPF `MS.Win32.HwndSubclass` recursion/NullReference teardown path. This is not counted as a green full-suite run and remains an environmental/pre-existing verification boundary.
- `node --check prototype/winui/winui.js`: PASS.
- Static external-reference scan of `prototype/winui/index.html`, `winui.css`, and `winui.js`: no `http://`, `https://`, CDN, or external font references.
- `git -c core.whitespace=cr-at-eol diff --check`: PASS, exit 0. `git diff --check -- . ':(exclude).ai/PROJECT_CONTEXT.md'`: PASS, exit 0. Plain `git diff --check` reports CR-at-EOL noise on newly added lines in `.ai/PROJECT_CONTEXT.md` because that tracked mirror is already CRLF in HEAD; no actual trailing-space defect was introduced.
- Repository hygiene: no commit, push, release, installer operation, Windows shell manipulation, or real native app launch/control was performed.

## Ego Lite prototype verification

The final static prototype was served locally and inspected only in Ego Lite. Screenshots are stored at:

- `artifacts/prototype-v7-final-home-light.png`
- `artifacts/prototype-v7-final-editor-light.png`
- `artifacts/prototype-v7-final-editor-dark.png`
- `artifacts/prototype-v7-final-home-390.png`
- `artifacts/prototype-v7-final-selection-390.png`
- `artifacts/prototype-v7-final-editor-search-390.png`

Observed evidence:

- Wide Home/Editor in light and Editor in dark at 1600×1000 rendered without horizontal overflow.
- Narrow Home/Editor/search states at 487×975 rendered without horizontal overflow; the search panel stayed inside the viewport.
- Radius tokens resolved to control 8 px, card 12 px, window 14 px, paper 3 px; active tab/tile radii were rounded as requested.
- Expanded editor sidebar measured about 184 px and the collapsed narrow sidebar about 38 px.
- The dotted Mica noise was removed; `micaUsesDots` evaluated false.
- Selection mode exposed the expected pressed/selected accessible state; library search, document search, sidebar collapse, Escape dismissal, and toast behavior passed the interaction smoke script.
- The mock has no external runtime dependency.

The Ego Lite prototype page was left available to the user in the `opennotes-v7-final-prototype` task space after validation.

## 2026-12-17 follow-up: browser-like tabs and visual polish

A second user screenshot review targeted the static prototype's heavy search-input treatment, mismatched Home/chrome fills, and non-browser-like document tabs. The follow-up plan is `docs/superpowers/plans/2026-12-17-v7-browser-tabs-visual-polish.md`; all work stayed local and uncommitted.

### Implemented follow-up behavior

- Prototype visual polish: the bare input no longer owns the heavy black focus rectangle; the rounded `.search-input-shell` owns a Fluent-like accent border/underline focus state. Light chrome/workspace/active-tab surfaces are coherent white, the Home navigation chip uses border-based separation, the toolbar slab is transparent, active document tabs use quiet white/bordered geometry, and the search flyout uses softer Fluent elevation. High-contrast/forced-colors details were tightened without changing the normal light/dark cascade.
- Prototype tabs now have an in-memory browser-like model rather than static visual buttons. Active and inactive tabs can close without first activating the inactive tab; Ctrl/Cmd+T or `+` creates a blank/start tab; Ctrl/Cmd+W closes the active tab; Ctrl/Cmd+Shift+T is checked before plain Ctrl/Cmd+T and reopens closed tabs last-closed-first at their original/index-at-close position where possible. PDF tabs surface the Editor, blank/start tabs surface Home, per-tab mock page/zoom state is restored, dynamic tabs use delegated events, keyboard focus is repaired after removal, overflow is recalculated, and zero/blank-tab states cannot misleadingly show the shared PDF editor. Tab state is deliberately memory-only.
- Native WinUI now has bounded per-window closed-tab history (25 entries) containing only metadata: file path, title, icon, and original strip index. It never retains a closed `AppTab`, `Frame`, or `EditorPage`. Ctrl+Shift+T is evaluated before plain Ctrl+T. Home tabs reopen as fresh current-locale Home tabs; file tabs reopen from their recorded path at the clamped original strip index after a single open-probe validation, with localized missing-file/access feedback. Failed or in-flight tab closes do not record history; tabs whose release succeeded before a later-aborted window close intentionally enter history as the recovery path.
- The prototype README and mirrors now document the browser-reserved-key caveat honestly: normal browser hosts may intercept real Ctrl/Cmd+T/W/Shift+T before a webpage receives them, so prototype validation used page-side synthetic key events. This caveat does not apply to the native WinUI accelerators.

### Follow-up review evidence

- Lane A prototype visuals: spec review PASS; quality review APPROVED after nine minor fixes.
- Lane B prototype tab mechanics: initial spec review found activation/zero-tab surface-coherence gaps; both were fixed. Spec re-review PASS. Quality review found focus-visibility detection, mutable deferred page restore, and duplicate page-input navigation issues; all three were fixed and quality re-review APPROVED.
- Lane C native reopen mechanics: spec review PASS. Quality review initially flagged a possible off-thread continuation, but generated WinUI startup evidence (`App.g.i.cs` installs `DispatcherQueueSynchronizationContext` before `App` construction) proved that high-severity premise false. Real low-risk items were fixed/documented; quality re-review APPROVED.
- Lane D source-contract coverage: spec review PASS for `BrowserPrototypeDocumentTabsUseBrowserLikeInMemorySemantics`; the contract pins chord ordering, LIFO/index restore, delegated events, type-coherent surfacing, focus repair, immutable deferred page restore, and the no-persistence/no-network boundary.
- Final whole-diff integration review: APPROVED, with no blocking cross-lane defect found.

### Follow-up verification

- `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj --no-restore -p:Platform=x64 --nologo`: PASS, 0 warnings, 0 errors.
- `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --no-restore --nologo --filter "FullyQualifiedName~WinUiV7ExperienceSourceTests"`: PASS, 31/31.
- `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --no-build --no-restore --nologo --filter "FullyQualifiedName~WinUi|FullyQualifiedName~Home|FullyQualifiedName~Localization|FullyQualifiedName~Theme"`: PASS, 165/165.
- `node --check prototype/winui/winui.js`: PASS.
- Static scan of `prototype/winui/*.html`, `*.css`, and `*.js`: no external URLs/CDN/import/url(), persistence, cookie, fetch, or XHR references.
- `git -c core.whitespace=cr-at-eol diff --check`: PASS, exit 0.
- Ego Lite validation used only the local static mock. Wide light/dark/high-contrast-like Home and light Editor search rendered coherently; computed light workspace/Home/active-tab/input surfaces were white, Home separation was border-based, and the focused document-search input had no black outline. At a true 390 px emulated width there was no document horizontal overflow. A 15-tab overflow smoke kept the page width contained and showed strip overflow affordances. Closing through zero tabs produced the empty Home state, live recovery text, no Editor access, and focus repair to the New Tab button; Ctrl+Shift+T then reopened the last closed PDF tab into Editor. Final behavior smoke covered inactive close, active close ordering, Ctrl+T blank/Home surfacing, Ctrl+W, LIFO original-order reopen, blank/PDF type surfacing, and PDF click activation.

Follow-up screenshots:

- `artifacts/prototype-v7-followup-home-light.png`
- `artifacts/prototype-v7-followup-home-dark.png`
- `artifacts/prototype-v7-followup-home-hc.png`
- `artifacts/prototype-v7-followup-editor-search-light.png`
- `artifacts/prototype-v7-followup-home-390.png`
- `artifacts/prototype-v7-followup-tabs-overflow-390.png`
- `artifacts/prototype-v7-followup-zero-390.png`

## 2026-12-18 ultra-audit remediation

A 50-agent read-only audit swarm re-reviewed the overhauled V7 surface end to end: prototype tab model/close/reopen/keyboard/focus/visuals/ARIA/overflow/responsive/markup/docs/no-network boundary; native reopen metadata/recording funnel/admission/index restoration/accelerators/workflow gates/threading/Home reopen/T9 protocol/rollback/focus/memory/tests; V7 regression sweeps (theme tokens, shell chrome, editor keyboard/lifecycle, home selection/drop/tiles, animation, XAML wiring); and diff hygiene, scope preservation, mirrors, requirements traceability. Confirmed false positives (gitignored artifacts/bin/obj visibility, the disproven off-thread close-continuation premise, the documented role="tab" design decision, the intentional seeded-PDF/initial-Home inspection contract, WPF-parity Ctrl+W in text inputs) were recorded as do-not-fix. The remediation plan is `docs/superpowers/plans/2026-12-17-v7-ultra-audit-remediation.md`. Work was split into lanes: A native shell correctness (`OpenNotes.WinUI/MainWindow.xaml.cs`), B editor correctness (`EditorPage.xaml.cs`), C prototype forced-colors/responsive CSS, D prototype interactions (`winui.js`/`index.html`), E contract-test hardening (`WinUiV7ExperienceSourceTests.cs`), F native Home/picker polish, and G docs alignment (this record, the prototype README disclosures, mirrors). All work stayed local and uncommitted; WPF implementation files, `UpdateCheckService`, `installer.iss`, and release workflows remained a preservation boundary, and the prototype stayed static/dependency-free/memory-only.

### Fixed defect classes

- **Timeout-race classification** — bounded release waits that lose their cancellation race to a same-instant completion now classify by the release task's own state instead of the lost wait, in both the window-close and tab-close continuations: a completed release is never treated as hung, exactly one terminal path runs, and no double force-complete is possible.
- **Close-protocol un-wedging** — a release that outlives even the bounded escalation wait is force-completed through the normal removal funnel (the T9 protocol persists the newest generation before release ever starts, so no user data is lost) instead of keeping its workflow marker forever and deadlocking every tab/file creation, open, and reopen entry point. Editor-side, a post-cleanup-failed close is now retryable: the retry resumes the remaining release instead of demanding a fresh session lease the deliberately cancelled operation session can never validate — the pre-existing permanent-zombie-tab wedge is gone.
- **Reopen validation hardening** — a terminal catch-all in the reopen probe collapses every unexpected exception shape onto the localized refusal path instead of escaping into `PreviewKeyDown` after the history entry was already consumed; reopen now also promotes the file in recents like every other open path.
- **Chord ownership and AltGr exclusion** — every shell chord branch (Ctrl+Shift+T, Ctrl+T, Ctrl+Tab ring-walk exhaustion, and workflow-gated refusals) now marks the keypress handled so chords cannot leak into focused controls mid-workflow, matching the existing Ctrl+W rule. Alt (Menu) disqualifies every shell and editor Ctrl chord because AltGr is Ctrl+Alt on AltGr layouts, so AltGr keypresses remain text/system input instead of being eaten as tab/editor actions.
- **Loading-overlay gate widening** — the editor load/reload overlay gate now also covers Ctrl+X/C/D, Delete/Back, the zoom chords, and PageUp/PageDown/Home/End, with a focused-TextBox ownership exemption mirroring the existing paste/select-all exemption, so no mutation or navigation chord can act on a half-built page tree mid-load.
- **Forced-colors correctness (prototype)** — the unselected selection-badge check keeps its painted-nothing transparency through `forced-color-adjust: none` (previously real forced colors repainted it visible and every tile read as selected), hover gains real outline hairlines that survive forced colors, the ink tray and page/zoom pills gain real borders, disabled controls map explicitly to GrayText, the qa-button active state joined the Highlight list, and the PDF pill keeps its contrasting label.
- **Prototype ARIA/keyboard repair** — tab-close buttons left the roving-tabindex sequence (`tabindex="-1"`) with arrow keys borrowing the owning tab's position, Delete closes the focused tab per the APG deletable-tablist pattern, selection-bar focus is redirected instead of dropped to the body when the focused button disables, clipped tabs scroll into view on activation and close replacement, vertical wheel scrolling drives the overflowed strip, and middle-click close was added (product parity).
- **Prototype interaction fidelity** — file-tile clicks with an active blank/start tab now convert that tab into the document (product semantics) instead of refusing, Ctrl+S no longer fires on Ctrl+Shift+S, no-op chords no longer suppress the host browser's defaults, the closed-tab history is capped at 25 like native, reduced motion no longer shortens transient toast reading time, Enter in the document search box activates the first visible result, search-panel state no longer leaks across view switches, and a stale editor rAF can no longer consume a pending page restore after a same-frame return Home.
- **Home/picker polish (native)** — external drags of non-importable files now produce unsupported-type feedback instead of a silent dead drop, folder drops gained the self-membership no-op guard, the add tile's activation surface fills its slot, duplicated accessible names in the UIA tree and the template cards' missing selection state were corrected, and the selection bar handles text-only growth with summary trimming.
- **Shell lifecycle smaller items** — programmatic activation/reopen scrolls the pill into view, the orphaned toast fade-in storyboard is stopped before reassignment, and a zero-tab shell after window-close rollback reseeds Home once workflow flags clear instead of staying gated empty.

### WPF scope decision — SUPERSEDED by round 2 (2026-12-18)

Round 1 documented the shipping WPF app's missing Ctrl+Shift+T reopen (and its misfire as plain Ctrl+T) as a preservation-boundary decision. The user then authorized round 2 with "fix everything", lifting the boundary: Lane W implemented full WPF reopen parity and Lane W2 ported the close protocol. See the round-2 section below — the misfire, the missing reopen, and the close-protocol divergence are all FIXED.

### Remediation verification (final integrated validation, 2026-12-18)

- `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64`: 0 warnings / 0 errors.
- `WinUiV7ExperienceSourceTests` after Lane E hardening: 34 `[Test]` contracts, **34/34 passed**.
- Combined `WinUiV7ExperienceSourceTests` + `WinUiSavePipelineSourceTests` filter: **45/45 passed**.
- Broad regression filter (`FullyQualifiedName~WinUi|FullyQualifiedName~Home`): **120/120 passed**.
- `node --check prototype/winui/winui.js`: PASS.
- Prototype dependency scan: no network (`http(s)://` beyond the SVG namespace), storage, or persistence references in `winui.js`/`index.html`/`winui.css`.
- Ego Lite runtime validation of the integrated prototype: middle-click close, Ctrl+T/Ctrl+W/Ctrl+Shift+T, LIFO reopen, `tabindex="-1"` on tab-close buttons, `aria-keyshortcuts`, zero-tab live-region announcement and `is-empty` state, and 390px narrow layout with 11 tabs (no horizontal overflow) all verified in the real browser.
- File-scope check: every modified file belongs to a remediation lane or the pre-audit follow-up; no WPF reference files, installer, or workflow files were touched.

## Known non-blocking residuals / boundaries

- Real WinUI rendering, Mica/acrylic composition, pen input, UIA tree behavior, Windows snap/caption behavior, installer payload behavior, and installed-app visuals still require a separate explicit user-approved Windows smoke session.
- The unfiltered test-suite testhost abort documented above predates this overhaul; targeted WinUI/Home/Localization/Theme verification is green.
- ~~Advisory only: snapshot undo/redo bookmark-sidecar fault losing the redo chain~~ — FIXED in the ultra-audit remediation (Lane B): the snapshot action is now marked succeeded as soon as the post-reload lease validates, before the bookmark sidecar restore, so a sidecar fault can no longer strand the action out of both ledgers.
- The prototype is an interaction/visual mock, not proof of native WinUI rendering.
- ~~Cosmetic/non-blocking: blank/start tab glyph~~ — FIXED in round 2 (Lane Y): blank/start tabs now carry the home glyph, file tabs the file glyph.
- ~~Rare/non-blocking native edge: zero-tab transient state after aborted window close~~ — FIXED in round 2 (Lane W `EnsureActiveTabSelection` + zero-tab reseed in the rollback sweep).

## Round-2 residuals remediation — "fix everything" (2026-12-18, complete)

After round 1 closed with three documented open-item classes, the user authorized a second remediation round covering every residual, including the previously-preserved WPF surface. Seven lanes, each spec- and quality-reviewed, all APPROVED. Plan: `docs/superpowers/plans/2026-12-18-v7-round2-residuals.md`.

### Round-2 lanes

- **Lane W — WPF reopen parity.** The shipping WPF shell now has full Ctrl+Shift+T reopen: metadata-only closed-tab history capped at 25, recorded exactly once in the removal funnel after successful tab removal, pop-then-validate consume, typed plus catch-all localized refusal, recents promotion, clamped original-index strip insertion, and duplicate-path dedup that activates the already-open tab instead of duplicating. The pre-existing misfire is fixed: Shift is discriminated so Ctrl+Shift+T no longer falls through to plain Ctrl+T, and Alt disqualifies shell chords so AltGr keypresses on AltGr layouts remain text input. `e.Handled` is owned before the workflow gates, and `EnsureActiveTabSelection` repairs a dangling `_activeTab` after overlapped active-tab closes without re-entering workflows or resurrecting dead editors.
- **Lane X — WinUI close protocol.** `PrepareForCloseAsync` now treats a provably-persisted release-in-flight editor (release already past the admission-closed boundary) as prepared instead of capturing a doomed lease — the transient false close-prepare wedge is gone. Window close gained bounded escalation: timeout-boundary task-state classification, force-completion of truly hung releases through the exactly-once removal funnel (saves are never abandoned — escalation only ever skips resource disposal), and rollback that is aware of released/force-completed editors and sweeps zombie tabs. Duplicate-path activation/dedup (ordinal-ignore-case full-path comparison) now covers reopen, open/drop, and in-place navigation.
- **Lane W2 — WPF close-protocol parity.** Everything Lane X added to WinUI, ported to the WPF shell plus WPF-specific frame-journal multi-editor helpers (`GetEditorsForTab`, `CollectEditorsForTabs`) so closing a tab prepares and releases every frame-retained editor, not just the visible one. The deep quality review caught a genuine pre-existing BLOCKER (present since the 2026-08-24 stale-operation work): `SetHostActive(false)` cancels an editor's document-operation session, so no inactive editor could ever complete close preparation — clicking X on an inactive file tab failed and window close aborted on the first inactive editor. Fixed via `EnsureCloseDocumentOperationSession`, which probes/re-begins a close-scoped session for hidden editors using live identity without activating the host, resuming rendering, or reopening mutation admission; `SetHostActive(false)` skips cancellation while close preparation is in flight, and failure rollback re-cancels the scope only when the editor is still hidden. Also fixed: queued window-close re-dispatch is now observed (`WindowCloseDispatchContext` + immutable state capture + terminal rollback sweep), and the prepare wait classifies boundary completion by task state instead of misreading raced completions as failures. Behavioral regression tests prove inactive-editor and journal-retained multi-editor closes persist real bytes to disk.
- **Lane X2 — prepare classification parity.** WinUI's CloseTab prepare wait gained the same task-state boundary classification (the WinUI port was verified line-for-line faithful; genuine in-flight timeouts still propagate uncaught — escalation never applies to the save phase), and the retired inline-await test pins were retargeted to executable shapes. The WPF timeout-classification occurrence pin was tightened from >=4 to exactly 6.
- **Lane T — round-2 contract tests.** Pinned: WPF reopen metadata/history/chord contracts, the release-in-flight prepare admission, the multi-shell timeout-classification/escalation shapes, prototype wheel-normalization/Backspace/iconography/unique-id/live-region contracts, mixed-drop unsupported-item reporting, membership canonicalization, and automation selection-verb purity. The stale `EditorTextStickySourceTests` pin (falsely invalidated by round-1 Lane B's overlay-gate widening) was repaired without weakening its assertion.
- **Lane Y — prototype residuals.** Focused-tab close accepts both Delete and Backspace, ctrl+wheel zoom normalizes line/page-mode deltas and ignores zero-vertical (horizontal-only) input, blank/start tabs carry the home glyph while file tabs carry the file glyph, generated file-tab ids are unique (`file-tab-N`), and closed/open status announcements funnel through the single live-region writer.
- **Lane Z — native Home residuals.** Mixed drops now report skipped unsupported items in both drop handlers, folder-membership probing canonicalizes both payload and stored paths, and the template picker's automation selection verbs (`Select`/`AddToSelection`) are selection-only and cannot confirm or close the dialog.

### Round-2 verification (final integrated validation, 2026-12-18)

- `dotnet build OpenNotes.csproj` (WPF) and `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64` (WinUI): both **0 warnings / 0 errors**.
- Fixture-batched test validation — every one of the 79 test fixture files green across three batches: Core/Editor/Home batch **184/184**, remaining non-WinUI batch **457/457**, `~WinUi` batch **116/116**. Includes the new behavioral regression tests `InactiveEditorCloseReestablishesCloseSessionAndSavesWithoutActivatingHost` and `JournalRetainedInactiveEditorsCanAllCompleteClosePreparation` (real byte-persistence proofs).
- The unfiltered single-host suite remains subject to the documented pre-existing random `MS.Win32.HwndSubclass` testhost teardown crash (both round-2 attempts aborted with zero test failures before the crash); fixture-batched runs are the reliable validation standard for this repo and are fully green.
- `node --check prototype/winui/winui.js`: PASS. Prototype network/persistence scan: clean (no fetch/XHR/storage/WebSocket references).
- Ego Lite runtime validation of the round-2 prototype: zero-tab tile click opens the document in a new tab, tile click with an active document opens a second tab (no conversion regression), horizontal-only ctrl+wheel no longer zooms, line-mode wheel input zooms correctly (delta normalization), blank-tab home glyph, Backspace close — all verified in the real browser.
- File-scope verification: round-2 edits confined to lane-owned files; the four root-tree files outside lane ownership (`Controls/LucideIcon.cs`, `Controls/PdfPageControl.xaml.cs`, `MainWindow.Utilities.cs`, `Pages/EditorPage.xaml`) were confirmed pre-existing dirty state from the pre-V7 snapshot with November mtimes.

## Closeout decision

The V7 Mica Studio overhaul, the 2026-12-17 browser-tabs/visual-polish follow-up, the 2026-12-17/18 ultra-audit remediation, and the 2026-12-18 round-2 residuals remediation are complete within their explicit local-only verification boundary; both rounds' final integrated validation is green as recorded in their verification sections. Do not treat this record as release approval. No production/release action has been taken or authorized.
