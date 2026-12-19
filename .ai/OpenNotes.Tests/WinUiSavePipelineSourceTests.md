# OpenNotes.Tests/WinUiSavePipelineSourceTests.cs
> Last updated: 2026-12-18 (round-2 window-close escalation + prepare-admission contracts; LF normalization in the Read helper; CloseTab prepare-classification pin retarget) | Protection: STANDARD

## Purpose

Source contract pinning the WinUI save/load pipeline and close/dirty
protocol so a later refactor cannot silently drop the pieces the WPF
editor relies on. Reads the `OpenNotes.WinUI` tree (not the WPF sources);
the behavioural half lives in `DocumentSaveCoordinatorTests` because the
coordinator/admission/release/navigation types are shared Core services.

## What It Pins

- `EditorPageExposesTheSharedSaveAndAutosavePipeline` — coordinator stack
  fields (`DocumentSaveCoordinator`/`DocumentEditAdmission`/
  `DocumentReleaseState`/`_lifecycleGate`/`_saveGate`/`_autoSaveInFlight`),
  repeating `DispatcherQueueTimer` + `Interlocked` tick guard + 15s floor,
  `ApplySettings()` re-arm, `AutoSaveAsync`/`SaveCurrentDocumentWithLeaseAsync`/
  `SaveCurrentDocumentCoreAsync`, atomic `SaveAnnotationsToPdfAsync` +
  version sidecar ordering, `SavePdf_Click` + Ctrl+S, the five localized
  toast/dialog keys, coordinator `Reset()` on document load.
- `EditorPageImplementsTheCloseProtocol` — `PrepareForNavigationAsync`/
  `PrepareForCloseAsync`/`ReleaseResourcesAsync`/`CancelClosePreparation`/
  `ResumeDocumentInteraction`, admission close → quiescence →
  `DispatcherQueueBarrierAsync` → `SaveUntilCleanAsync(finalClose:true)` →
  `CompleteClose` ordering, release-state transitions, awaited
  `_pdfService.DisposeAsync`, session cancel, `DeferredTeardownAsync`.
- `EditorPageGuardsDocumentMutatingOperations` — `TryBeginDocumentEdit`
  leases inside `PushUndoAction`/`PerformUndoAsync`/`PerformRedoAsync`/
  `InsertExternalDocumentAsync`/`RotateCurrentPage_Click` plus the
  `_documentSaveCoordinator.IsDirty` flush before binary PDF rewrites.
- `PushUndoActionRecordsDirtyStateOnBothPaths` — the spec-fix contract:
  `_documentSaveCoordinator.RecordChange(action.LeavesDocumentDirty)` on
  the blocked path AND `ApplyDirtyStateForAction(action)` on the admitted
  path (helper pins `RecordChange` + `SyncDirtyStateMirror`).
- `InkMutatedMarksDirtyOutsideAnnotationLoad` — `MarkDirty()` inside
  `if (!_isLoadingAnnotations)` with unconditional
  `InvalidateThumbnail(page.PageIndex)` after it.
- `StructuralOperationsPushDocumentSnapshotUndo` — `DocumentSnapshotAction`
  class surface (`SetOperationLease`/`CompletedOperationLease`/
  `LeavesDocumentDirty => false`), `ApplyDocumentSnapshotAsync`/
  `WriteDocumentBytesAsync`/`ReloadDocumentForOperationAsync`,
  `RecentFilesService.UpdateMetadata`, `PageBookmarkService.Replace`, the
  insert method's before/after byte + bookmark snapshots and rollback
  writes, rotate's snapshot push, and the undo/redo
  `SetOperationLease`/`CompletedOperationLease` handoff.
- `MainWindowRunsTheTabAndWindowCloseProtocol` — workflow markers,
  `AppWindow.Closing` intercept + `args.Cancel`, bounded prepare/release
  waits, timed-out continuations, `RemoveTabAfterResourcesReleased`,
  `NavigationCloseCoordinator.TryNavigateBackAsync`, `Main.FileAutoSaved`,
  `ResumeDocumentInteraction` on re-activation. Since 2026-12-18 the tab-close
  prepare pin targets the executable classified shape — the retained
  `prepareTask = editor.PrepareForCloseAsync(timeout.Token)` capture, the
  `await prepareTask.WaitAsync(timeout.Token)` bounded observation, and the
  `catch (OperationCanceledException) when (prepareTask.IsCompleted)`
  boundary-race filter — instead of the retired inline direct-await chain.
- `WindowCloseEscalationForceCompletesHungReleases` — round-2 contract:
  a timed-out window-close release hands off to the bounded
  `ContinueTimedOutWindowCloseAsync` continuation, which grants one further
  shared escalation budget, classifies genuine timeouts for the primary and
  suffix release waits by the release task's own completion state
  (`when (!releaseTask.IsCompleted)` / `when (!suffixReleaseTask.IsCompleted)`)
  beside an unfiltered completion-race sibling catch, and force-completes
  the WINDOW close through `ForceCompleteHungWindowClose` (exactly two call
  sites) — which queues `QueueWindowCloseAfterProtocol()` and never removes
  individual tabs, because the window is the resource boundary.
- `PrepareForCloseAdmitsAProvablyPersistedReleaseInFlight` — round-2
  prepare-fix contract in `EditorPage.xaml.cs`: the `PrepareForCloseAsync`
  admission gate reports `Task.FromResult(true)` for both provably-persisted
  states — a post-cleanup failure (`_releaseState.HasPostCleanupFailure`,
  which can only occur after a fully successful close preparation crossed
  the irreversible boundary) and an in-flight release with completed close
  admission (`_releaseState.IsReleaseInFlight && _editAdmission.IsClosed`) —
  instead of spuriously failing lease validation against the cancelled
  operation session, while pre-release states keep the honest
  `!CanResumeInteraction` refusal, the cannot-prove-completion path still
  returns false, and an already-running prepare is still joined through
  `_closePreparationInFlight`.
- `CollectAnnotationsCoversAllEightCollections` — strokes, hidden inks,
  texts, sticky notes, highlights, images, text markups, area highlights.
- `OperationReloadAndDeferredTeardownRetireStaleOwnership` — the
  structural-reload stale-lease early return disposes the incoming lease,
  and deferred unload teardown carries the Loaded attach generation through
  to a pre-cleanup reattach guard.
- `SaveButtonIsWiredInXaml` — `SavePdfButton` carries `Click` and no
  longer ships `IsEnabled="False"`.
- `NavigationCloseCoordinatorLivesInCore` — the type moved to
  `OpenNotes.Core/Services/`; the WPF facade copy is deleted.

## Open Threads / Resume Context

- **Status:** GREEN — 13/13 pass in the five-fixture filtered run on 2026-12-18 after the CloseTab prepare-classification retarget (combined filter total 68/68 with `WinUiV7ExperienceSourceTests` 37, `MainWindowTabChromeSourceTests` 5, `PerformanceLifecycleSourceTests` 5, `TabDragCoordinatorTests` 8).

## Change History
- 2026-12-18 CloseTab prepare-classification retarget (small parity lane):
  `MainWindowRunsTheTabAndWindowCloseProtocol` no longer pins the inline
  `PrepareForCloseAsync(timeout.Token).WaitAsync(timeout.Token)` chain — the
  WinUI `CloseTab` prepare boundary was ported to the WPF Lane W2/A6
  task-state classification shape in the same session, retiring that string
  from executable code. The replacement pins target the live shape: the
  retained-task capture, the bounded `prepareTask.WaitAsync(timeout.Token)`
  observation, and the `when (prepareTask.IsCompleted)` boundary-race filter
  (a completed prepare owns the outcome — true proceeds into the release
  classification, false keeps the self-recovered abort, a fault rethrows —
  while genuine in-flight timeouts propagate because escalation never applies
  to the save phase). Verified 68/68 in the five-fixture filtered run. | Devin
- 2026-12-18 Round-2 coverage lane (Lane T): added
  `WindowCloseEscalationForceCompletesHungReleases` and
  `PrepareForCloseAdmitsAProvablyPersistedReleaseInFlight` (the latter later
  strengthened same-day to also pin the `HasPostCleanupFailure` admission)
  plus the `SliceMethodBody`/`CountOccurrences`/`IndexOfMatch` slicer helpers.
  LINE-ENDING NOTE: the WinUI sources have flipped between LF and CRLF
  across editing sessions (verified CRLF as of this entry). Every pin in
  this fixture is therefore deliberately single-line or regex/formatting
  tolerant (`\s` classes), and the slicer terminators (`\n` + member
  indentation) match inside both `\n` and `\r\n` — keep it that way; if a
  future pin ever needs a multi-line literal, normalize the `Read` helper
  with `.Replace("\r\n", "\n")` at that time rather than pinning raw
  newlines. | Devin
- 2026-12-17 Added the operation-lease early-return disposal and deferred
  reattach-generation guard contract. | Devin
- 2026-09-25 Residual pass: insert-rollback asserts repointed at the shared
  `RollbackStructuralOperationAsync` body (import now calls
  `TryRollbackStructuralOperationAsync`); rotate body asserts adjusted for
  hoisted rollback state + gained a `TryRollback` pin; dirty-flush window
  widened for the hoisted declarations. | Devin
