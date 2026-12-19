# OpenNotes.Tests/MainWindowTabChromeSourceTests.cs

> Last updated: 2026-12-18 (round-2 Lane W — WPF Ctrl+Shift+T closed-tab reopen contracts; CloseTab prepare-classification pin retarget) | Protection: STANDARD

## Purpose

Source contracts for tab chrome hit-testing: inactive-tab close must not depend on a rebuilt Click handler, and close must still work after inking when WPF stops promoting stylus to mouse. Since 2026-12-18 the fixture also pins the WPF browser-like closed-tab reopen (Ctrl+Shift+T) shell contracts.

## Open Threads / Resume Context

- **Status:** complete — 5/5 pass in the five-fixture filtered run on 2026-12-18 (combined filter 68/68 with `WinUiV7ExperienceSourceTests` 37, `WinUiSavePipelineSourceTests` 13, `PerformanceLifecycleSourceTests` 5, `TabDragCoordinatorTests` 8).
- **Intent:** Tab X handles PreviewStylusDown, disables press-and-hold, CloseTab releases pointer captures, and PrepareForClose is WaitAsync-bounded behind a retained task whose timeout-boundary completion is classified by task state (`when (prepareTask.IsCompleted)`), never by the lost wait.

## Round-2 reopen contracts (2026-12-18, Lane W)

- `ClosedTabReopenHistoryIsMetadataOnlyAndRecordedAfterSuccessfulRemoval` — `ClosedTabHistoryCapacity = 25` bounded per-window instance state; the `ClosedTabSnapshot` record carries only FilePath/Title/Icon/TabStripIndex (never AppTab/Frame/EditorPage); oldest-entry eviction; the pre-removal strip index captured BEFORE `_tabs.Remove(tab)`; `RecordClosedTab` invoked exactly once inside `RemoveTabAfterResourcesReleased` conditioned on successful removal (2 total occurrences: declaration + funnel call), with close-tab/force-complete paths reaching the funnel but never recording themselves; `RebuildTabBar` + `EnsureActiveTabSelection` in the funnel.
- `CtrlShiftTReopenChordOwnsHandledBeforeGatesAndRestoresStripOrder` — Ctrl probe then Alt/AltGr exclusion before any `e.Handled` ownership; Shift+T strictly ahead of plain T ahead of Ctrl+W ahead of Ctrl+Tab in one exclusive else-if chain; both T branches mark handled BEFORE their workflow-gate returns; reopen enforces the full window/navigation/tab-close gate, pops history before anything else (so a consumed entry cannot trap older entries), dedups against open tabs BEFORE validation (a live document is never refused for its disk state — WinUI parity), promotes in recents inside the dedup branch and again after validation for genuinely-new opens, clamps the original strip index (`Math.Min(closedTab.TabStripIndex, _tabs.Count)`), recomputes Home title/icon in the current locale (null metadata) versus restoring the recorded file metadata snapshot, and activates the restored tab; validation probes with `File.OpenRead`, typed missing/access exception filters collapsing into one terminal catch-all with localized refusal feedback; `CreateAndInsertTab` clamps insertion, inserts at the restored index, rebuilds the strip, and navigates Home/Editor frames; dedup probe `FindOpenFileTabIndex` compares both raw-vs-raw and normalized-vs-normalized ordinal-ignore-case pairs through `NormalizeOpenFilePathForComparison` (`Path.GetFullPath`), wired into reopen, `OpenFileInNewTab`, and `NavigateActiveTabToFile`.

## Important Notes / NEVER Change

- Keep `PreviewMouseLeftButtonDown` on the close button; stylus handling is additive.

## Change History

- **2026-12-18 (prepare-classification retarget, small parity lane):** `TabCloseWorksAfterWritingWithoutMousePromotion` no longer pins the inline `PrepareForCloseAsync(timeout.Token).WaitAsync(timeout.Token)` chain inside the sliced `closeBody` — after the WPF Lane W2/A6 port that shape retired from executable code. The replacement pins verify the executable classified shape inside the same slice (it lives in the same `CloseTab` method, lines covered by the slice): the retained `prepareTask = editor.PrepareForCloseAsync(timeout.Token)` capture, the bounded `await prepareTask.WaitAsync(timeout.Token)` observation, and the `catch (OperationCanceledException) when (prepareTask.IsCompleted)` boundary-race filter. Verified 5/5 within the 68/68 five-fixture filtered run. | Devin
- **2026-12-18 (round-2 Lane W coverage, Lane T):** added the two reopen contracts listed above. Verified 5/5. | Devin
