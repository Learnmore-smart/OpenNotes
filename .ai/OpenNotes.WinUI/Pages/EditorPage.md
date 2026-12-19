# OpenNotes.WinUI/Pages/EditorPage.xaml(.cs)
> Last updated: 2026-12-18 (Lane X transient close-prepare residual) | Protection: STANDARD

## Purpose
`Caelum.Pages.EditorPage : Page` — the WinUI editor shell port of the WPF
`Pages/EditorPage.xaml(.cs)` layout: `PdfScrollViewer` + centered
`PagesContainer` stack of `PdfPageControl`s, floating toolbar (ported
AutomationIds + `LucideIcon`), `DocumentSidebar` overlay (Pages/Outline/
Bookmarks tabs + collapse rail, **5.2.15 228-DIP content-offset rule**),
page-jump navigator, `PdfSearchPanel`, page context `MenuFlyout`, loading
overlay. Phase-A ink (pen/highlighter/eraser + pressure + undo) is live;
Phase-B ink tools (select/transforms incl. cross-page moves, shapes,
hidden ink, laser, ruler) are live too — text/sticky/image overlays and
the Task 9 Phase A save/autosave + close/dirty protocol is live (T9-B defers settings window, version-history UI, Save-As picker).

## What It Does
- **Load/render:** `PdfService.LoadPdfAsync(filePath, CancellationToken)` on
  `OnNavigatedTo` (path param) / `UpdateCurrentPdfPath`; `GetPageSizeInDips`
  stacks `PdfPageControl`s; `RenderPageBgraAsync` → `SoftwareBitmapSource`
  assigned into `PageSource`. Debounced re-render on zoom/scroll via
  `DispatcherQueueTimer`s + `PdfRenderPolicy` scale/retention; working-set
  trim assigns `PageSource = null` off-screen. The baseline render
  (`RenderPageInitialAsync`) multiplies `_zoomLevel` by
  `XamlRoot.RasterizationScale` (fallback 1.0) so a >100% DPI monitor gets a
  sharp first paint instead of a soft 1.0 raster until first zoom.
- **Rename/rebase (`UpdateCurrentPdfPath`):** `DocumentOperationSession.Begin`
  re-leases the renamed path but cancels every prior session lease — so
  `RestartPendingDocumentPipelines()` immediately re-kicks thumbnail loads
  (`_thumbnailPagesLoading.Clear()` + `TryLoadThumbnail` for null thumbs),
  `KickViewportRender`, `InvalidateBookmarkCache` + `RefreshBookmarks`,
  `RefreshOutlineCoreAsync` (fresh lease), and re-runs the visible
  `PdfSearchTextBox` query. When the rename lands mid-load (`_pageControls`
  empty but a load pending, `_completedLoadSessionId != _loadSessionId`) it
  re-kicks `LoadPdfAsync(_currentPdfPath)` instead — otherwise the dead
  lease would exit the load early and leave `LoadingOverlay` up forever.
  No-op when released/inactive or nothing was ever loaded.
- **Zoom:** `_zoomLevel` clamped `[0.25, 8]`, ±`0.1` step;
  `ZoomAroundPoint` keeps the viewport anchor stationary via one
  `ScrollViewer.ChangeView(offsets, zoomFactor)` (offsets are in scaled
  content coordinates — the WinUI equivalent of WPF's UpdateLayout+ScrollTo
  pair). `ZoomLabel` text AND accessible name = `NN%` (UIA parity — name is
  asserted by the smoke); `ZoomTextBox` inline edit on label tap; Ctrl+wheel.
  ZoomTextBox commit parity (WPF `ApplyZoomFromTextBox`): **both Enter AND
  LostFocus commit** — `Trim().TrimEnd('%')` → `int.TryParse` → range-check
  `[ZoomMin*100, ZoomMax*100]` → `ZoomAroundPoint(pct/100, viewportCenter)`
  (NOT bare `SetZoom` — keeps the anchor); Escape discards. `ZoomLabel`
  collapses while the textbox shows and is restored by `HideZoomTextBox`
  (WPF visibility parity — they share one grid cell).
- **Sidebar geometry (NEVER-change contract):** expanded margin-left
  **228 DIP** (184 rail + 44 collapsed-rail gutter math preserved), collapsed
  **32 DIP**, auto-collapse at window width **≤375 DIP**
  (`SidebarNarrowAutoCollapseWidth`). Live margin exposed DEBUG-only via
  `PagesContainer` `HelpText` = `pages-margin-left=N`.
- **Sidebar tabs:** `Pages` (thumbnail ListView + lazy rasterized thumbs +
  selection↔scroll sync, `_isSynchronizingThumbnailSelection` guard),
  `Outline` (`TreeView` — binds `TreeViewNode.Content`, NOT the item itself;
  ItemInvoked/invoke-button jump guarded by `IsSidebarOutlineItemCurrent`),
  `Bookmarks` (`PageBookmarkService` toggle/list, BookmarkToggle in rail).
  `UpdateBookmarkButton` runs on every `ViewChanged` — it reads the memoized
  `_bookmarkPageIndexes` HashSet (`GetBookmarkPageIndexes`, keyed by
  `_bookmarksCachePath`), never `PageBookmarkService.Load` per scroll tick;
  `RefreshBookmarks` re-warms the cache, `InvalidateBookmarkCache` clears it
  on load/rename.
- **Thumbnail drag-reorder (G5, WPF parity):** `ThumbnailListBox` is a MANUAL
  drag surface — `CanDragItems`/`CanReorderItems` stay `False` (built-in
  reorder would mutate `SidebarPageItems` before the lease pipeline can
  validate). `PointerPressed`/`PointerMoved` (attached `handledEventsToo` —
  ListViewItem marks presses handled) arm a `ThumbnailDragPayload`
  (SourceIndex + session + normalized path + item ref) and lift
  `StartDragAsync` past a 4-DIP threshold; `DragStarting` stamps it into the
  package under `Caelum.ThumbnailDragPayload`. `DragOver`/`DragEnter`
  re-validate (`IsCurrentThumbnailDragPayload`) and resolve the slot via
  `TryResolveThumbnailDropSlot` — a container-walk half-item split (replaces
  the WPF `e.OriginalSource` ancestor probe; inter-item gaps now clamp to
  the nearest slot instead of "past end") — then raise
  `ThumbnailDropIndicator`. `Drop` → `MovePageAsync` runs the shared
  structural-op pipeline (payload lease → edit admission → structural latch
  → dirty flush → `ReorderPagesAsync` → fresh-session reload → focus moved
  page → `ApplyPageMove` → `DocumentSnapshotAction` undo) with
  bytes+sidecar rollback on post-write failure. Escape cancels the OS drag
  natively; `CloseTransientUi`/`LoadPdfAsync`/`SetHostActive` sweep armed
  state + indicator. Failure toast `Editor.PageReorderFailed` + `\uE783`.
- **Navigation:** prev/next buttons, editable one-based `Editor.PageJump`
  TextBox (`ApplyPageJumpFromTextBox` — parse/clamp/validation message/
  `JumpToPage`/`EndPageJumpEdit` — renamed from the misleading
  `HidePageNumberTextBox`; nothing hides, the box stays visible and re-syncs
  to the live page), PageUp/Down/Home/End/arrows,
  thumbnail/outline/bookmark/search-result jumps all funnel to `JumpToPage`.
- **Search:** Ctrl+F (page `PreviewKeyDown` + `MainWindow` window-level
  forward via `OpenSearchPanel`) opens `PdfSearchPanel`; `TextChanged`
  debounce → `GetPageTextInfoAsync` per page → `PdfSearchResult`s; select a
  result → `JumpToPage` + `SetPdfTextSelectionRects` highlight; status text.
  Enter/F3 steps via `MovePdfSearchSelection` (sync — `SelectedIndex=`
  synchronously raises `SelectionChanged`, which performs the jump; the old
  `MovePdfSearchSelectionAsync` jumped twice).
- **Context menu:** code-built `MenuFlyout` on `PdfScrollViewer.ContextFlyout`
  — Rotate current page (`RotatePageAsync` + reload + re-jump), Export current
  page PNG incl. 1× (`RenderPageBgraAsync` → PNG encode → save picker),
  **Print (live: `PrintPdfAsync` → `Win32Print` PrintDlgEx + GDI spool,
  Ctrl+P too)** + page ops entries (insert/delete/duplicate/reorder) wired to
  Core. Blank-area flyout carries Copy/Paste/SelectAll/**RefreshPage**
  (save→`ReloadDocumentForOperationAsync`)/Delete.
- **Immersive fullscreen (G6, WPF Task 16 parity):** `ToggleImmersiveMode`
  hides `ToolbarBorder`/`DocumentSidebar`/`PdfSearchPanel` via Opacity=0 +
  IsHitTestVisible=false (overlay chrome — zero reflow), resets
  `PagesContainer.Margin` to `PagesContainerDefaultMargin`, and swaps the
  window presenter via `MainWindow.SetImmersiveFullscreen`
  (`AppWindowPresenterKind.FullScreen` covers the taskbar — the piece WPF's
  borderless window got free; Default restores placement, `AppWindow_Changed`
  re-applies custom chrome/min-size). `EditorPage_PreviewKeyDown` keeps WPF
  order: F11 gated on `!textInputFocused`, immersive-Escape ahead of
  resize/tool-reset Escape; `SetHostActive(false)` also exits (the presenter
  is window-global — WPF's immersive chrome was page-local).
- **Print (G1):** `PrintPdfAsync` ports the WPF lease/validation/
  `Editor.PreparingPrint` overlay/`PrintSent` toast/`PrintFailed` dialog/OCE
  flow. `BuildPrintablePagesAsync` atomically copies the PDF into
  `%TEMP%\Caelum\Print\{guid}.pdf`, bakes annotations via
  `SaveAnnotationsToPdfAsync`, and `RenderPrintablePages` rasterizes the
  selected pages at the printer's DPI through `PdfiumRasterizerFactory` —
  bounded by Core `PrintPageGeometry.ResolvePrintRenderDpi` (96–600 DPI,
  250 MP job budget). `Services/Win32Print.cs` owns the `PrintDlgEx` sheet +
  `CreateDC`/`StartDoc`/`StretchDIBits` spool (managed copies/collate —
  DEVMODE fields lifted then reset so drivers can't double-replicate);
  WinRT `PrintManager` intentionally not used (needs packaged CoreWindow).
- **Lifecycle:** `DocumentOperationSession`/`lease` validation guards every
  async continuation (`ValidateDocumentOperationLease`,
  `IsSidebarLoadCurrent`, `_loadSessionId`); `ShutdownEditor()` remains only
  a synchronous compatibility shim into `ReleaseResources`. The real close/
  navigation protocol awaits `ReleaseResourcesAsync()` from MainWindow,
  while Unloaded/OnNavigatedFrom still funnel through `ReleaseResources` and
  the deferred tracked teardown below rather than a separate synchronous
  sweep. CTS rotation is
  **cancel-only** — a cancelled-but-unreferenced CTS is GC-collectible,
  while `Cancel()`+immediate `Dispose()` races continuations that still
  `token.Register` (ObjectDisposedException). `PdfService.DisposeAsync()`
  is awaited inside `ReleaseResourcesAsync` so native-owner faults remain
  part of the retryable release state. `RefreshLocalizedDocumentSidebar` and
  `ApplyLocalizedSidebarLabels` share `ApplyLocalizedSidebarLabelText` (the
  common 7-assignment block).
- **UIA seams (DEBUG only):** `Editor.DebugSidebarNarrow` (forced narrow
  layout), `Editor.DebugCommitJump` (runs `ApplyPageJumpFromTextBox`),
  `Editor.DebugOpenSearch` (`OpenPdfSearch`), `Editor.DebugOpenContextMenu`
  (`_pageContextMenu.ShowAt` at viewport center) — 2×2 invisible buttons;
  the smoke session cannot deliver OS input, so these invoke the same
  handlers real input would. `Editor.PageJumpGroup` `HelpText` =
  `current-page=N` (the WinUI TextBox UIA Value can stay pinned after a
  SetValue+programmatic rewrite).
- **Ink engine (Task 7 Phase A):** each `PdfPageControl` hosts an
  `InkSurface` (exposed as `page.Ink`); the page owns tool state
  (`_currentTool`/`_previousTool` `ToolType`, `_penColor`, `_penSize`,
  `_highlighterColor`, `_highlighterSize`, `_eraserSize`,
  `FreehandHighlighterOpacity`=140) and broadcasts tool + `AppSettings`
  (`PenOnlyMode`, `EnablePressure`, `WholeStrokeEraser`, `InkSimulation`,
  `ShapeRecognition`, `StrokeSmoothing`) via `ApplyToolToAllPages()`.
  `StrokeCollected` → `InkStrokeAddedAction` onto `_undoStack`;
  `StrokeRecognized` → `InkStrokeReplacedAction` (undo restores the raw
  scribble — deliberate spec change from WPF's StrokeAdded-on-fresh-stroke);
  `StrokesErased` → `InkStrokesErasedAction`; `InkMutated` → guarded
  `MarkDirty()` (suppressed under `_isLoadingAnnotations` because WinUI
  quiet mutators raise it too — WPF routes those through
  `QuietStrokeMutation`) + unconditional `InvalidateThumbnail(pageIndex)`
  (cache eviction — ink is not composited into thumbs yet).
  `PushUndoAction` records
  `_documentSaveCoordinator.RecordChange(action.LeavesDocumentDirty)` on
  BOTH the admitted path (via `ApplyDirtyStateForAction`) and the blocked
  path (the event may already have mutated the model — the generation must
  survive so the close-save loop can't release stale data). Undo/Redo are
  click-only toolbar buttons plus ONE central `PreviewKeyDown` chord path —
  Ctrl+Z undo, Ctrl+Y and Ctrl+Shift+Z redo (WPF `EditorPage_KeyDown`
  parity). The central path keeps TextBox-native undo ownership, blocks
  document history while the loading overlay is up, and still works in
  immersive mode where the toolbar is collapsed; button
  `KeyboardAccelerators` are deliberately absent because they bypassed
  those guards and could double-fire beside the old immersive fallback.
  Both
  paths consume `_undoStack`/`_redoStack` of
  `Caelum.Ink.IUndoAction` (`UndoAsync`/`RedoAsync` awaited — both
  `CancelInteraction()` on every page first so a live selection-drag
  snapshot restore or erase gesture can't re-apply/duplicate what the
  action is undoing; `LastOperationSucceeded=false` on erased/cross-page
  actions skips the stack pop;
  `UpdateUndoRedoButtons` refreshes `IsEnabled` after every mutation).
  `DocumentSnapshotAction` is the one reload-capable action: PerformUndo/
  Redo pop exactly that self-contained entry BEFORE ApplyAsync can reload
  and clear both ledgers, restore it only while the pre-reload lease still
  validates (a structural-latch refusal or pre-reload fault stays retryable),
  and transfer it to the opposite ledger after validated success. This keeps
  structural undo/redo round-trippable instead of turning the old post-reload
  Pop into a swallowed empty-stack exception; stale non-self-contained ledger
  entries are still deliberately cleared by the reload. (2026-12-17
  ultra-audit: "validated success" is the post-reload lease validating —
  the byte restore + reload IS the ledgered mutation; a bookmark sidecar
  fault after it no longer drops the action from both stacks.)
  `CancelInteraction` runs on every page before viewport re-renders/tab
  teardown so a stroke in progress can't strand pointer capture. Pen
  service: `_penService` is a REFERENCE to the single window-scoped
  `Caelum.Services.PenService` owned by `MainWindow` —
  `InitializePenService` (on `Loaded`) only pulls
  `GetMainWindow()?.GetOrCreatePenService()` and
  `PushPenServiceToPages` feeds each surface's `SetPenService`; the
  surfaces' `ProbePointer` calls accumulate `Capabilities` →
  `PenDeviceDetected`. The window routes `ToolToggleRequested` to the
  ACTIVE editor's `internal HandlePenToolToggle()` → `ToggleEraserMode`
  (eraser ↔ `_previousTool`) and the first-pen event to
  `HandlePenDeviceDetected(info)` — both gated on
  `!_isHostActive || _resourcesReleased` pre-enqueue AND inside the
  callback (WPF `IsActiveEditorPage()` parity). `ReleaseResources`
  clears the reference only — it never disposes the shared instance.
- **Localization:** `ApplyLocalization()` refreshes chrome/tooltips/context
  menu labels AND re-stamps page-chrome tooltips via `RefreshPageDeleteButtons()`
  (per-page delete + insert-gap buttons); validation message strings `Editor.PageJump*`. The page
  self-subscribes `LocalizationService.LanguageChanged` in `Loaded`
  (guarded by `_languageChangedSubscribed`) and unsubscribes inside
  `ReleaseResources` (covers Unloaded + `ShutdownEditor` + `OnNavigatedFrom`
  — a collapsed Frame's page may never raise `Unloaded`); handler →
  `ApplyLocalization()` on the UI thread. Without this, open editor tabs
  keep stale strings when the language changes — MainWindow's handler only
  reaches itself and HomePage.

## Important Notes / NEVER Change
- **228/32 DIP margin contract + ≤375 auto-collapse** is a pinned WPF
  (5.2.15) contract — do not "simplify" the constants.
- `ListView` (not `ListBox`) for sidebar lists — `ListViewItemPresenter`
  inside a `ListBoxItem` template crashes WinUI (`stowed 0xc000027b`).
- `TreeView` `ItemTemplate` binds against `TreeViewNode` — use
  `Content`/cast, never the data item directly (`WinRT.IInspectable` cast
  crash).
- Plain `Grid`/`Border`/`StackPanel` have no AutomationPeer — container
  AutomationIds must live on `Uia*` controls (`Controls/UiaPanels.cs`).
- `ShutdownEditor` must stay synchronous and idempotent as a compatibility
  shim, but it is not the primary tab-close protocol — close/navigation must
  await `ReleaseResourcesAsync()` so native teardown faults stay retryable.
- Never re-run close preparation blindly once release state proves the save
  barrier is already satisfied: `HasPostCleanupFailure` or
  (`IsReleaseInFlight` + completed close admission, with no close-prepare
  task still joinable) means the final generation is persisted and a fresh
  lease can only fail against the deliberately cancelled operation session.
  Conversely, `IsReleaseInFlight` ALONE is not sufficient proof — a release
  core can still be inside its own preparation, so the unproven path must
  keep the conservative false/full-save behavior.
- Keep `Editor.*` AutomationIds stable — the entire smoke contract keys off
  them.

## Phase B additions (2026-09-23)

- `ActivateTool` now maps all Phase-B tools (`Select`, `Shape`, `HiddenInk`,
  `Laser`) into the exclusive set; `RulerToolButton` is NOT in the set —
  `RulerToolButton_Click` → `SetRulerVisible`, matching WPF's overlay-toggle
  semantics (ruler stays on beside Pen/Highlighter). Leaving Select clears
  `_activeSelectionPage`'s selection (WPF order — `_currentTool` still holds
  the outgoing tool at that point).
- `ApplyToolToAllPages` pushes the full Phase-B state per page:
  `SetSelectionMode`/`SetSelectionShape`/`SetSelectionFilter`,
  `CustomInkInputProcessingMode.Inking` (Pen/Highlighter, `ink.Tool`
  pre-seeded), `.Erasing`, `.HiddenInk` (mask colour 199,205,212 + size 28 +
  `DefaultRevealDurationMs`), `.Shape` (`CurrentShape`/`ShapeIsDashed`/
  `ShapeColor`/`ShapeStrokeSize`), `.Laser`, `.None` (Select/Text/etc.);
  then `CancelInteraction`.
- `AddPdfPage` wires every Phase-B event: `ShapeCommittedUndoable`,
  `HiddenInkCreated`/`HiddenInksRemoved`,
  `SelectionChanged` (tracks `_activeSelectionPage`),
  `SelectionMoveCompleted` (cross-page detection via
  `FindPageAtContainerPoint` → `InkSelectionCrossPageMoveAction` with
  page-origin adjust, else `InkSelectionMoveAction`),
  `SelectionResizeCompleted`/`SelectionRotateCompleted`,
  `BlankContextRequested` → `ShowBlankContextMenu`; plus per-page
  `GetRulerGeometryInPageCoords` (viewport→page `TransformToVisual` on
  every query — scroll/zoom/drag can never serve stale edges); and the
  host-active gate pair `SetHostActive`/`SetDocumentInputEnabled` is
  propagated with `_isHostActive` BEFORE the control joins
  `_pageControls` — a doc loading while its tab is hidden must not come
  up input-enabled.
- **Ruler overlay** (`RulerOverlayCanvas`, outside the ScrollViewer so it is
  viewport-anchored): `EnsureRulerVisual` builds a `CursorGrid` 360×56
  (semi-transparent themed body, tick canvas every 10 DIP with 50-DIP
  majors, centre dot, transparent end-cap rotate zones, edge length
  handles) — WPF `Cursor=` parity needs cursor-capable element subclasses
  (`CursorGrid`): `UIElement.ProtectedCursor` is protected so a page cannot
  assign a cursor to an arbitrary child (the shape types are also sealed —
  `Grid` is the only viable wrapper base). Left-drag body = move
  (clamped to viewport), left-drag end caps OR right-drag anywhere =
  rotate with 15° snapping, handles resize 80..∞; session-only state,
  first show centres in the viewport.
- **Flyouts**: `ShowPenFlyout` (WPF `_penPopup` port — 0.5–8/0.25 size
  slider `Editor.Pen.Size`, `Editor.PopupPreview` live stroke line,
  «Recent» row + shared 12×8 HSV palette, Pressure/Ink
  Simulation/Shape Recognition persisted toggles `Editor.Pen.*`,
  `Editor.Pen.Smoothing.{0..3}` → `AppSettings.StrokeSmoothing`),
  `ShowEraserFlyout` (`Editor.Eraser.Pixel`/`Editor.Eraser.WholeStroke`
  mode row → `WholeStrokeEraser`, 4–80 `Editor.Eraser.Size` slider +
  `EraserSizePreviewEllipse` ~1.2 s flash via `_eraserPreviewCts`),
  `ShowHighlighterFlyout`, `ShowShapeFlyout` (9 shape kinds in a 3×3 `Grid` —
  `UniformGrid` does not exist in WinUI — Solid/Dashed style, 1–20 size
  slider at 0.5 steps, shared HSV palette; WPF AutomationIds preserved:
  `Editor.Shape.<Kind>`, `Editor.Shape.Style.*`, `Editor.Shape.Size`),
  `ShowSelectionFlyout`, selection action-bar flyout (style apply →
  `ApplySelectedDrawingStyle` → `InkStrokesStyleChangedAction`),
  `ShowBlankContextMenu`. All five tool flyouts are built fresh per
  `ShowAt` and tracked as `_toolFlyout`/`_toolFlyoutTool` (WPF
  `CloseToolPopups` mutual exclusion — highlighter modes share one
  bucket) as well as `_transientFlyout`; `WrapToolFlyoutContent` ports
  `EnableToolPopupScrolling` (XamlRoot height for `WorkArea`) except the
  selection flyout which WPF left unwrapped.
- **Recent colors (G4)**: `BuildRecentColorsSection` + `RefreshRecentColorsRow`
  render the «最近 Recent» swatch row (`Editor.Color.Recent.{i}`,
  22×22 swatch in a 32×32 button) above the palette in pen/highlighter/
  text surfaces; `BuildColorPalette(initial, changed, recentRow, out
  markSelected)` exposes the shared marker so picks flag recents +
  palette ring alike. List math (`MaxRecentColors=8`, dedupe
  newest-first, `#RRGGBB`/`#AARRGGBB` parse) lives in Core
  `Caelum.Services.RecentColors`; persistence via `SaveSetting` (load →
  mutate → `AppSettingsService.Save` → `_applicationSettings`). The
  cached `_textColorFlyout` refreshes the row on `FlyoutBase.Opening`.
  Shape colours stay session-only — WPF records no shape recents.
- `EditorPage_PreviewKeyDown`: Ctrl+A → arm Select + `SelectAllAnnotations`
  on the current page; Delete/Back → `DeleteSelection` — the page is
  captured FIRST (`ClearSelection` fires `SelectionChanged(false)`
  synchronously and the handler nulls `_activeSelectionPage`), then
  placements → `InkStrokesRemovedAction`; Escape → `CloseTransientUi("escape")`
  + `ActivateTool(None)` ahead of the ctrl/`textInputFocused` gates (WPF Esc
  parity — the resize-restore Escape keeps precedence; the tool switch
  commits the live edit session) — EXCEPT when focus is inside
  `ZoomTextBox`/`PageNumberTextBox`: PreviewKeyDown TUNNELS ahead of the
  focused control's bubbling KeyDown, so an unconditional sweep marked
  Escape handled before those editors ever saw it (their discard/cancel
  branches were unreachable and the later focus-loss COMMIT applied the
  very input Escape meant to abandon). A focused-instance sibling branch
  (`ReferenceEquals(escapeFocus, ZoomTextBox) || …PageNumberTextBox`)
  returns ahead of the sweep for those two editing boxes — WPF
  control-first ordering, the same ownership class as the
  `IsInteractiveEditorChrome` exemption for the nudge/delete branches
  below it — so their KeyDown handlers run the discard/cancel. The sweep
  branch itself stays byte-shaped (the immersive lane ordering-pins its
  exact opening) — the exemption must live as a sibling, not inside it;
  pinned by `PreviewKeyDownLetsTheInlineEditorsOwnEscape`.
  (2026-12-17 ultra-audit amendment: `PdfSearchTextBox` now belongs to
  the same exemption — its own Escape closes exactly the search panel
  without the sweep's tool-reset side effect; see the Lane B section.)
  (2026-12-17 AltGr amendment, Lane A shell parity: EVERY ctrl chord in
  the handler is now Alt-disqualified — Ctrl+S/Ctrl+P carry explicit
  `!alt` because they deliberately run ahead of the text-focus gate, and
  the `if (ctrl && !alt && !textInputFocused)` switch guards F/M/A/C/X/V/
  D + the zoom chords, matching the history branch's existing `!alt`. On
  AltGr layouts AltGr IS Ctrl+Alt, so AltGr+letter keypresses (ś, ŧ, þ …)
  are typed characters: PreviewKeyDown TUNNELS ahead of the focused
  control, so an unguarded chord both fired the action AND ate the
  character. The early `if (ctrl) return` catch-all deliberately stays
  alt-agnostic — it never marks the key handled (text input still
  bubbles), and ctrl+alt keypresses must not fall through to the
  modifier-blind nudge/delete/navigation branches as if they were plain
  keys. Ctrl+Alt+Tab-class system chords pass through untouched.)
- Hidden-ink load: `LoadAnnotationsIntoPages` feeds
  `pageAnnotation.HiddenInks` quietly under `_isLoadingAnnotations` (no
  undo entries, WPF loader parity); save-side `HiddenInks` writers live in
  Core `PdfService` — T9-A wires `CollectAnnotations` →
  `SaveAnnotationsToPdfAsync` so hidden masks persist through saves.
- WPF `SetResourceReference` has no WinUI equivalent — transient overlay
  brushes resolve once via `TryFindBrush` (rebuilt on next selection).

- `SetHostActive(bool)` (public) — `MainWindow.ActivateTab` calls it so
  hidden-tab editors gate page input + stop the ants timer via
  `PdfPageControl.SetHostActive`→`ApplyInputGate` (WPF parity, minimal:
  render/scroll state stays warm). `EditorPage_SizeChanged` also
  re-clamps a visible ruler's centre via `ClampRulerCenter` so a
  shrinking viewport can't strand it off-canvas.
- `CloseTransientUi(reason)` (spec fix 2026-09-23) — the WPF transient
  sweep: restore-bounds cancels for text drag/resize +
  `page.CancelInteraction()` (covers the sticky drag) + search cancel/
  close + `CancelStickyNoteEdit` + `_textColorFlyout`/`_transientFlyout`/
  `_pageContextMenu` hides + sticky-marker `ContextFlyout.Hide()` sweep +
  inline-toolbar hide. Idempotent; the text-edit session is intentionally
  excluded (commits later via LostFocus/tool-switch — WPF parity).
  `_transientFlyout` tracks the last-shown tool/options/context flyout at
  each `ShowAt` site. `SetHostActive(false)` sweeps BEFORE the no-op
  early return (WPF ordering); reactivate re-shows the toolbar over a
  still-selected box. `ReleaseResources` shares the helper
  (`CloseTransientUi("release")`). Text-resize handles carry a
  transparent `Background` — panels only hit-test through a non-null
  Background.

- **Quality pass (2026-09-23 — focus, capture ownership, gesture
  guards):** `IsInteractiveEditorChrome` walks visual ancestors in
  `PreviewKeyDown` — focus inside `_inlineTextBoxToolbar`, any
  `ButtonBase`/`ComboBox`/`SelectorItem`/`Slider`/`MenuFlyoutItem`, or a
  non-selected `TextBox` owns its keys (arrows navigate combos, Delete
  edits characters); only the selected annotation `TextBox` or plain page
  elements fall through to nudge/Delete. Resize capture is owned by the
  `TextResizeHandleElement` (`_resizingTextHandleElement` +
  `_textResizePointerId`) — `CancelTextResize` releases THAT element, not
  the container, across tool-switch/Escape/undo/teardown/capture-loss.
  `_dragPointerId` mirrors it for border-band drags (set on press,
  equality-checked in Moved/Released/Canceled/CaptureLost, cleared on
  complete/cancel). The per-box `page.SizeChanged` auto-width hook is
  lifecycle-owned: `container.Loaded`/`Unloaded` subscribe/unsubscribe a
  named handler so EVERY detach (delete, undo/redo, cross-page transfer,
  clipboard, teardown) releases it — and reparenting re-binds to the NEW
  page. `PerformUndoAsync`/`PerformRedoAsync` cancel live drag/resize
  with `restoreBounds: true` so uncommitted geometry never survives as
  phantom layout; `ActivateTool` cancels `_draggedContainer` when leaving
  Text, not just `_resizingTextContainer`. Both `ExecuteInitialTransfer`
  call sites are try/catch-guarded and the undo/redo loops also honor
  `LastOperationSucceeded` on `AnnotationItemsAdded/RemovedAction`.
  Cross-page text drops fold a `TextAnnotationGeometry.ClampToPage`
  target-page clamp into the action delta (initial transfer AND redo land
  identically); `PasteSelection` clamps text boxes the same way.
  `ApplyTextContainerBounds` drops the per-packet synchronous layout —
  `InvalidateMeasure` alone reschedules handles (they're container
  children). The text edit session carries `_textEditSessionPage` +
  `_textEditSessionId` anchors so a stale `LostFocus` can't push an undo
  for a removed/reparented/reloaded container.

## Task 8 Phase B additions (2026-09-24 — images/highlights/markups/area/PDF text selection)

- **Six-mode highlighter flyout** (`ShowHighlighterFlyout`, WPF
  `_highlighterPopup` port): `HighlighterApplyMode`
  Freehand/TextHighlight/Underline/StrikeOut/Squiggly/AreaHighlight 3×2
  grid with mode-aware preview glyphs (`BuildHighlighterModePreview` —
  squiggly's smooth-cubic `S` segments spelled out as `C` because the
  shared mini path parser has no `S`), size slider (2–48, 0.5) + shared
  palette. Selecting a mode switches the live tool immediately via
  `ActivateHighlighterModeTool` → `GetActiveHighlighterToolType`
  (Freehand→`Highlighter`, AreaHighlight→`AreaHighlight`, the rest→
  `TextHighlight`); `IsHighlighterTool` keeps the toolbar button checked
  for all three.
- **`ApplyToolToAllPages`** gained `ToolType.AreaHighlight` →
  `CustomInkInputProcessingMode.AreaHighlight` (+ `AreaHighlightColor`/
  `AreaHighlightOpacity` from the highlighter colour) and arms
  `SetPdfTextSelectionEnabled` for `None`+`TextHighlight`.
- **Real PDF text selection**: page `PdfTextSelectionPointer*` events →
  press resolves the anchor offset via
  `PdfTextSelectionGeometry.FindNearestTextOffset` (24-DIP cap on press,
  ∞ while dragging), `_pdfTextSelectionInfo` comes from
  `TryGetCachedPageTextInfo`/`GetPageTextInfoAsync`, drag threshold 4 DIP,
  `UpdatePdfTextSelectionVisuals` repaints merged quads + refreshes
  `_selectedPdfText`; the press handler captures `requestId =
  Interlocked.Increment(_pdfTextSelectionRequestId)` AFTER
  `ClearPdfTextSelection()` — the clear increments the field itself, so a
  pre-clear capture is always stale and the drag never armed (the WPF
  original has the identical dead-arm bug — fixed here); Ctrl+C copies it
  when no annotation selection is
  live (`TryCopySelectedPdfTextToClipboard` — a successful copy toasts
  `Editor.TextCopied` + `\uE8C8`/1500 ms via `GetMainWindow().ShowToast`,
  WPF parity); Escape/tool-switch/lease
  loss → `ClearPdfTextSelection` (`_pdfTextSelectionRequestId` races
  in-flight loads). Release under `TextHighlight` commits a persistent
  `HighlightAnnotation` (`AddHighlightAnnotation` + `HighlightAddedAction`)
  or a `TextMarkupAnnotation` (`BuildTextMarkupAnnotation` → `AddTextMarkup`
  + `AnnotationItemsAddedAction`). Search-jump results paint the same
  quads without persisting.
- **Image annotations**: `PasteClipboardImageAsync` (Ctrl+V image-first —
  `ClipboardImageDecoder` PNG/Bitmap/EMF legs → `AddImageAsync` → one
  `AnnotationItemsAddedAction` + auto-select), `EditorPage_DragEnter`/
  `DragOver`/`Drop` wired on `EditorRootGrid.AllowDrop` (Explorer
  png/jpg/jpeg files land under the cursor, stair-stepped 20 DIP, one undo
  for all). WinRT cannot enumerate storage items synchronously, so
  DragEnter probes paths under a deferral; when that probe proves the
  payload is editor-owned (images plus no importable PDF/Word file), Drop
  marks `e.Handled` BEFORE the first await and re-enumerates fresh
  `StorageFile`s under its own deferral. Mixed image+document payloads
  intentionally stay unhandled so the editor consumes the image half while
  `MainWindow` still imports the document half — the extension sets are
  disjoint, so this is split ownership rather than double mutation. Image
  legs in `CopySelection` (base64 JSON),
  `PasteSelection` (verbatim dims + rotation), `DuplicateSelection`
  (re-decode raw payload at +20,+20), `HasPasteableClipboard`.
- **Collectors**: `CollectAnnotations` now emits `Strokes`, `HiddenInks`,
  `Texts`, `StickyNotes`, `Highlights` (via `page.GetHighlights()`),
  `Images` (base64 + live geometry + `RotationDegrees`), `TextMarkups`
  (relative rects rescaled by container-vs-original bounds),
  `AreaHighlights` (live container rect + RGBA). Load path is
  `LoadAnnotationsIntoPagesAsync` — image decode is awaited
  (`AddImageAsync` + `ApplyAnnotationRotation`); markups/areas/highlights
  restore through the quiet adders; `_isLoadingAnnotations` guards dirty.
- **Undo**: committed area-highlight drags push one
  `AnnotationItemsAddedAction` via `PageControl_AreaHighlightCreated`;
  `PageControl_ImagesChanged` marks dirty outside loads.

- **T9 save/autosave + close/dirty protocol (Phase A, 2026-09-24):**
  `DocumentSaveCoordinator` + `DocumentEditAdmission` + `DocumentReleaseState`
  (Core, WPF-identical) now drive the editor lifecycle. `_autoSaveTimer`
  (`DispatcherQueueTimer`, repeating, `Math.Max(15, AutoSaveIntervalSeconds)`)
  arms in ctor/`EditorPage_Loaded`/`EnsureAutoSaveTimer`/`ApplySettings()`;
  `AutoSaveTimer_Tick` re-entry-guards via `Interlocked.Exchange` and gates on
  `_isHostActive`/`_resourcesReleased`/`CanResumeInteraction` + lease —
  **WinUI keeps hidden-tab sessions alive** (WPF cancelled them on
  deactivate) so the host-active check lives on the tick; close/guard paths
  call `AutoSaveAsync` directly. `SaveCurrentDocumentWithLeaseAsync` shares
  ONE `_autoSaveInFlight` task under `_saveGate` (manual save joins an
  in-flight autosave); `SaveCurrentDocumentCoreAsync` collects
  `CollectAnnotations()` on the UI dispatcher only (thread-pool
  continuations `TryEnqueue` back), awaits `SaveAnnotationsToPdfAsync`
  (atomic replace via `PdfSaveCoordinator`+`PdfAtomicFile`), THEN writes the
  version sidecar (no ghost versions on failure), revalidating the
  `DocumentOperationLease` at every boundary. Manual save:
  `SavePdf_Click`/`Ctrl+S` → `SaveAnnotationsToPdfAsync` (NoDocumentLoaded /
  SavedSuccessfully toasts, SaveFailed `ContentDialog` via
  `WinUiDialogService` — XamlRoot falls back to the window content root).
  Close protocol: `PrepareForNavigationAsync`/`PrepareForCloseAsync`
  (shared in-flight tasks under `_lifecycleGate`) → commit text/sticky
  sessions → `BeginDocumentInteractionBlockAsync` (`_editAdmission.BeginClose`
  → `IsEnabled=false` subtree block → `WaitForQuiescenceAsync` →
  `DispatcherQueueBarrierAsync` Normal-priority drain) →
  `SaveUntilCleanAsync(finalClose:true)` → `CompleteClose`.
  `ReleaseResourcesAsync` joins `_releaseResourcesInFlight`, runs
  `MarkCleanupStarted`/`MarkSucceeded`/`MarkFailed`/`ResetAfterPreReleaseFailure`,
  cancels the operation session, unsubscribes the timer, awaits
  `_pdfService.DisposeAsync`. (2026-12-17 ultra-audit: a retry after a
  POST-CLEANUP failure no longer re-enters the lease-validated prepare —
  the final generation is provably persisted and the cancelled session can
  never validate — `PrepareForCloseAsync` reports the persisted state and
  the release core skips prepare + the reattach guard, resuming exactly
  the remaining cleanup. Lane X adds the analogous in-flight-release
  proof: the existing `_closePreparationInFlight` is joined first, so
  once it is absent `IsReleaseInFlight && _editAdmission.IsClosed` can
  only mean `SaveUntilClean` completed and `CompleteClose` has closed
  admission; while release remains in flight no mutation can be admitted.
  That editor has already satisfied prepare's safe-to-close contract,
  while a fresh lease would fail against the operation session cleanup
  deliberately cancelled — direct callers therefore get true.
  `IsReleaseInFlight` WITHOUT that admission proof stays false: escalation
  must never skip a save that is still in progress or cannot yet be proven
  complete. Pre-cleanup failures keep the full protocol.)
  `CancelClosePreparation`/`ResumeDocumentInteraction`
  reopen admission+coordinator (`CancelCloseRequest`+`CancelClose`) only when
  `CanResumeInteraction`. `ReleaseResources` (Unloaded/`OnNavigatedFrom`/
  `ShutdownEditor`) now ALWAYS funnels through `DeferredTeardownAsync`:
  it joins any pending protocol task, then runs the same awaited
  `ReleaseResourcesAsync` teardown a managed close uses (save barrier +
  awaited `PdfService.DisposeAsync`), so a mid-teardown throw can no longer
  escape the Unloaded handler or leave a false "released" marker. A refused
  or faulted deferred release calls `_releaseState.MarkFailed()` — a
  detached editor has no retry path and must never silently resume. The
  deferred path carries an `_attachGeneration` captured at Unloaded:
  `EditorPage_Loaded` increments it, and the generation-aware release
  re-checks it after the save/quiescence barrier but BEFORE
  `MarkCleanupStarted`. A transient re-attach therefore aborts and reopens
  the pre-close admission instead of disposing a live editor; explicit
  managed close callers pass no generation and remain deterministic.
  `LoadPdfAsync` drains in-flight saves via `DrainInFlightDocumentSaveAsync`
  (`_autoSaveInFlight` + coordinator `InFlightSave`, the FULL task including
  the version sidecar) before `_documentSaveCoordinator.Reset()`, and
  refreshes `RecentFilesService.UpdateMetadata` after a validated load.
  Before replacing the page tree it also runs
  `PrepareInteractionStateForDocumentLoad`: transient UI + PDF text
  selection close, text-edit focus-session state is retired without a
  stale-generation commit, drag/resize/sticky/selection/paste-anchor owners
  clear, every outgoing `PdfPageControl` is detached through the exact
  inverse of `AddPdfPage` and `ReleaseResources()`d, THEN
  `PagesContainer`/`_pageControls`/undo state clear. This is the WinUI
  equivalent of WPF `DetachAllPageControlEvents`; detached pages must not
  remain reachable through editor gestures or undo/paste targets.
  `ReloadDocumentForOperationAsync` also disposes the incoming lease on
  its stale-lease early return, not only in the post-reload `finally`.
  Every async-void handler (insert clicks, debounce ticks, autosave tick)
  now has a last-resort `catch (Exception)` — there is no
  App.UnhandledException backstop. The close-prep failure path fire-and-
  forgets its error dialog (observed via OnlyOnFaulted continuation) so a
  stuck DialogGate cannot wedge `_closePreparationInFlight`; OCE surfaces
  `Editor.SaveTimedOut`.
  `TryBeginDocumentEdit` leases guard `PushUndoAction`, undo/redo,
  `InsertExternalDocumentAsync`, `RotateCurrentPage_Click`; both doc-ops
  flush a dirty doc via `AutoSaveAsync` before rewriting the binary PDF.
  Both are undoable through the private `DocumentSnapshotAction` (WPF
  parity): they snapshot the before/after PDF bytes + persisted bookmark
  list, `ReloadDocumentForOperationAsync` re-loads under the fresh session
  and hands back a new lease, and a mid-operation failure rolls the file
  bytes + bookmark sidecar back before the failure toast. Undo/redo pass
  their operation lease to the action via `SetOperationLease` and validate
  `snapshot.CompletedOperationLease` (the lease of the reloaded session).
  Because the reload clears the ordinary ledger, the action itself is popped
  into local ownership before apply and explicitly restored on pre-reload
  refusal/fault or transferred across undo ↔ redo on success.
  `ApplyDocumentSnapshotAsync` writes bytes through
  `PdfSaveCoordinator.RunExclusiveAsync` + `PdfAtomicFile` (temp → flush →
  `Replace`), reloads, restores focus, refreshes bookmarks and calls
  `RecentFilesService.UpdateMetadata`. `LeavesDocumentDirty => false` — the
  snapshot write already persisted the state.
  `_documentSaveCoordinator.Reset()` runs on each document load;
  `EditorPage_PreviewKeyDown` swallows all shortcuts while
  `_documentInteractionBlocked`.
- **Page chrome + structural ops (T9-B, WPF `CreatePageHost`/
  `CreatePageInsertGap` parity):** `AddPdfPage` wraps each page in a host
  Grid carrying a hover-only delete button (`Editor.PageDelete` AutomationId
  family) and inserts a `CreatePageInsertGap` zone BEFORE every page after
  the first plus one trailing gap (`Editor.PageInsertButton.{index}`) — the
  hover "+" opens `PageTemplatePickerDialog` (insert mode, dialog-gate
  serialized). `InsertPageAtAsync`/`DeletePageAtAsync` run the same
  lease-guarded sequence as insert-external/rotate: edit admission → dirty
  `AutoSaveAsync` flush → before/after byte snapshot → Core `InsertPageAsync`/
  `DeletePageAsync` → `ReloadDocumentForOperationAsync` (fresh-session lease)
  → `JumpToPage` + `RecentFilesService.UpdateMetadata` +
  `PageBookmarkService.ApplyPageInsert/Delete` + `RefreshBookmarks` →
  `DocumentSnapshotAction` undo → toast. Single-page documents refuse delete
  up front (`Editor.PageDeleteBlocked`); a cancelled picker disposes the
  lease without touching the document.
- **Version history (T9-B, WPF `VersionHistory_Click` parity):**
  `VersionHistoryButton` (enabled in XAML) opens a `MenuFlyout` listing
  `VersionControlService.GetVersions` entries (creation-time stamped, newest
  first, `MaxHeight=300` presenter + vertical scrollbar, `MaxVersions=50`
  sidecars). The handler captures `menuSessionId`/`menuPath` at open so a
  mid-menu document swap can't act on the replacement document. Each item's
  async click captures a `DocumentOperationLease` bound to that snapshot,
  then: `LoadVersionAsync` → `SaveVersionAsync(current annotations)` FIRST
  (restore stays reversible) → `DeselectTextBox`/`CancelStickyNoteEdit`/
  `ClearAllAnnotations()` (per-page sweep: stores clear quietly, overlay
  canvases + payload maps wiped — sticky/text chrome is closed first because
  the sweep cannot reach a root-level Popup like the WPF canvas clear did) →
  `ClearUndoRedoHistory` (old undo entries must not reinsert pre-restore
  annotations) → `_pdfService.ExtractedAnnotations = data` →
  `LoadAnnotationsIntoPagesAsync` → `Editor.RestoredVersion` toast →
  `MarkDirty`. `OperationCanceledException` and stale leases exit silently.
  The flyout registers as `_transientFlyout` so `CloseTransientUi` retires it.
- **Settings (T9-B):** `ApplySettings()` delegates to the new
  `ApplySettings(AppSettings)` overload (staged snapshot — the settings
  dialog's live preview calls this on every control change). On a
  performance-mode change it resets `_lastRenderedDpiScale`, clears
  `_pagesInitiallyRendered`/`_pagesRenderedAtScale`, trims the working set
  and `KickViewportRender()`s a re-raster under the new `PdfRenderPolicy`
  profile (WPF `RenderVisibleWorkingSetAsync` parity).

## T12-B/V7 Fluent editor chrome (current)

- **Toolbar styles are animated Fluent templates.** `ToolbarButtonStyle`,
  `ToolbarToggleButtonStyle` and `DocumentSidebarNavButtonStyle` share the
  T12-A MainWindow convention: a `StateLayer`/`NavStateLayer` Border whose
  Opacity is interpolated by generated `VisualTransition`s (hover/press
  swap a brush on the layer because brush objects cannot animate),
  `Pressed` adds a 0.96/0.97 scale squish on the root `ScaleTransform`,
  `Disabled` = root Opacity 0.55. Transitions: normal/pointer-over 120 ms,
  pressed 60 ms, checked 150 ms.
- **V7 keyboard focus:** the four custom editor chrome item styles —
  `ToolbarButtonStyle`, `ToolbarToggleButtonStyle`,
  `DocumentSidebarNavButtonStyle`, and `DocumentSidebarListBoxItemStyle` —
  explicitly set documented `UseSystemFocusVisuals=True` plus dense
  `FocusVisualMargin` values. `UndoRedoButtonStyle` and
  `PdfSearchResultItemStyle` inherit through their `BasedOn` chains. This
  is additive only: every `CommonStates` name and all combined
  `Checked*` visuals remain exactly as pinned.
- **Checked toggles** fade a `CheckedLayer` (`ThemeSelectionBrush`) and
  grow the named `ActiveBar` accent underline from 60 % width via a
  `ScaleTransform` — `ActiveBar` is a UIA/test probe, never rename it.
  **WinUI toggle VSM trap (quality-review fix):**
  `ToggleButton.ChangeVisualState` issues ONE `GoToState` with COMBINED
  names (`Checked`, `CheckedPointerOver`, `CheckedPressed`,
  `CheckedDisabled`, `Indeterminate*`) in the single CommonStates group —
  the WPF two-dimension model does not apply. All 12 stock state names
  live in `CommonStates` and every `Checked*` state carries the full
  checked visual inline (CheckedLayer + ActiveBar + the interaction
  overlay/scale for that state); a separate `CheckStates` group leaves
  Pressed visuals stuck for the whole checked lifetime.
- **Toolbar shell** stays the floating pill: `ToolbarBorder` =
  `ThemeToolbarTranslucentBrush` (the V7 token rewrites to an opaque
  toolbar brush under high contrast/reduced transparency),
  `ThemeRadiusPill`, `BorderThickness=1` `ThemeBorderBrush`,
  `ThemeShadow` + `Translation="0,0,16"`. The toolbar body is now a
  three-column grid: left/right tool lanes plus the auto-sized centered
  navigator. Both lane ScrollViewers use
  `HorizontalScrollBarVisibility="Hidden"`,
  `VerticalScrollBarVisibility="Disabled"`, and explicit
  `HorizontalScrollMode="Enabled"` — overflow still pans horizontally,
  but no scrollbar chrome can paint inside the pill. `ToolbarEntranceTransform`
  Y drives the one-time `PlayToolbarEntrance` fade+slide (V7
  `MotionSpeed.Base`, gated on `ShouldAnimate`,
  `_toolbarEntrancePlayed` once per page instance;
  `CompleteToolbarEntrance` pins the end state on re-attach). The pen +
  highlighter nested `InkToolsTray` steps down one tier to
  `ThemeRadiusCard`.
- **Zoom cluster** is a segmented pill (`ZoomSegmentPill`:
  `ThemeSurfaceAltBrush` + hairline + `ThemeRadiusCard`) containing
  `Editor.ZoomOutButton`/`Editor.ZoomLabel`/`Editor.ZoomInput`/
  `Editor.ZoomInButton` — T14-C removed the interior hairline rules
  (the pill edge alone carries the segmentation). The label opens
  `ZoomTextBox` inline editing — since the V7 editor fix pass it is a
  `ToolbarButtonStyle` **Button** (transparent/borderless at rest, so the
  pill looks unchanged) invokable via keyboard as well as pointer:
  `Tapped` stays wired for pointer parity and `Click` covers
  Enter/Space, both funnelling into the idempotent
  `ShowZoomTextBoxEditor()` (the mouse tap raises both events
  back-to-back — the visibility guard absorbs the duplicate). Its UIA
  contract is unchanged: `Editor.ZoomLabel` AutomationId and the
  accessible name IS the current percentage (`UpdateZoomLabel` writes
  `Content` + `AutomationProperties.SetName` from the same string).
- **Page navigator** (`CenteredPageJumpHost`, `Grid.Column="1"`) is the
  auto-sized center lane of the toolbar grid, flanked by star-sized tool
  lanes so it remains centered without the old overlay/reserve Border.
  It is a 5-column segmented group inside a rounded
  `ThemeSurfaceAltBrush` host: chevron buttons (32×32
  `ToolbarButtonStyle`), borderless semibold `Editor.PageJump` TextBox +
  subdued `/ N` `PageCountText`; columns 1/3 are empty `Auto` spacers
  (T14-C removed the hairline separators). `Editor.PageJumpGroup`
  HelpText keeps the DEBUG `current-page=N` probe. The center
  `ColumnDefinition` currently carries the `PageJumpReservedSpace` name
  from the layout migration — do not confuse it with the removed overlay
  spacer element.
- **T14-C no vertical separators:** `ToolbarSeparatorStyle` and all
  `ThemeMenuSeparatorBrush` usage are gone from this file — toolbar
  grouping is whitespace: `PenToolButton`/`TextToolButton`/`PenOnlyButton`
  carry `Margin="5,0,1,0"` (6-DIP group gap vs 2-DIP inner gap). The
  code-created inline text toolbar (`EnsureInlineTextBoxToolbar`) lost
  its four `Width=1` hairline Borders the same way; review nit restored
  group rhythm there too — `fontButtonGroup`, `colorButton`, and
  `_textBoldButton` carry `Margin = new Thickness(6, 0, 0, 0)` group
  gaps (combos keep their existing 4-DIP margins). Kept surface
  boundaries: pill/page/card/search `BorderThickness="1"` outlines,
  horizontal `PopupSectionDivider` rules inside tool flyouts,
  `MenuFlyoutSeparator`s, page-insert `guideLine`,
  `ThumbnailDropIndicator`.
- **T14-C hand cursor:** every interactive editor-chrome element carries
  `controls:CursorExtensions.Hand="True"` (31 XAML sites — all toolbar
  buttons/toggles, zoom ±/label, prev/next, sidebar collapse + nav
  cells, bookmark toggle, search close, `ThumbnailCardRoot`, outline
  row/invoke button, bookmark rows) or `CursorExtensions.SetHand(x, true)`
  in code (18 sites: page insert/delete, inline text toolbar buttons,
  sticky save/cancel/delete via `ApplyStickyNoteButtonMetadata`,
  `BuildGlyphToggleButton`/`BuildTextToggleButton`/
  `BuildSettingToggleButton`, highlighter-mode cells, width/swatch/
  recent/palette buttons, `PdfSearchResultsListBox` result `ListViewItem`s).
  Row-strip hit coverage (review nit): the bookmark-row `TextBlock` root
  and the outline-row `Grid` root carry `Background="Transparent"` so
  the Hand cursor covers the whole clickable strip, not just the glyph
  run (thumbnail cards already had it; buttons/ListViewItems hit-test
  natively). ComboBoxes, sliders, MenuFlyoutItems and
  ContentDialog buttons keep platform cursors.
- **DocumentSidebar** renders as one coherent floating rail instead of a
  flat block: `Margin="12,70,0,12"`, outer Border =
  `ThemeOverlayTranslucentBrush` + `ThemeBorderBrush` hairline +
  `ThemeRadiusPill` + `ThemeShadow`/`Translation="0,0,8"`. V7 preserves the
  rail's existing 12-DIP silhouette while re-tokenizing it (the wide-bar
  card-tier rule does not apply to this vertical panel); the translucent
  token resolves opaque under high contrast/reduced transparency. Header
  row = `SidebarTitleLabel` (14 px semibold, names the active tab) +
  `Editor.Sidebar.Collapse` (32×32 `ToolbarButtonStyle`,
  `SidebarCollapseIcon` Kind flips PanelLeftClose/PanelLeftOpen).
- **Icon-led segmented nav:** `SidebarNavBar` is a bordered
  `ThemeSurfaceAltBrush` group of three equal columns
  (`Editor.Sidebar.Pages/Outline/Bookmarks`). The tab TextBlock labels
  are `Visibility="Collapsed"` in XAML — localization still writes them
  for the metadata contract, but the names surface via
  `SidebarTitleLabel`, localized `ToolTipService` tooltips and
  `AutomationProperties.Name`; `SetSidebarCollapsed` must NOT flip them
  visible again. Selection = `ApplySidebarButtonState(button, selected,
  label, cue)`: `ThemeSelectionBrush` background + `ThemeAccentBrush`
  1-DIP border + semibold + accent `Foreground` (each `LucideIcon`
  Stroke binds `Foreground` — that is how the active glyph tints) +
  per-button `*NavSelectionCue` accent bar in the content.
- **Thumbnail cards:** `SidebarPageItemTemplate` wraps each
  `ThumbnailImage_Loaded` image (fixed 118×146 Uniform letterbox — the
  dirty-tree sizing correction; do not regress it) in a
  `ThemeRadiusControl` Border with `ThemeSurfaceAltBrush` fill and
  `{x:Bind CardBorderBrush}` hairline — `SidebarPageItem.IsSelected`
  flips it to `ThemeAccentBrush` (live `ResolveBrush`, same mechanism
  as `LabelForeground`) so the current page reads as an accent-ringed
  card. The root keeps the compact `Margin="2,3"` hit target and the
  accent-tick/page-label footer row; spacing must stay compact enough
  for the narrow/collapsed rail geometry.
- **Collapse/expand motion:** `UpdateSidebarChromeGeometry(bool
  animateTransition)` eases `DocumentSidebar.Width` 38↔184 with
  CubicEase EaseOut (`EnableDependentAnimation` — Width is a layout
  property). V7 routes the requested duration through
  `WinUiThemeService.GetAnimationDuration(WinUiThemeService.MotionSpeed.Base)`
  so OS reduced-motion still collapses to zero while normal motion uses
  the shared Base class rather than a hard-coded constant. The
  `PagesContainer.Margin` snaps to the 32/228 contract IMMEDIATELY so
  the `pages-margin-left` DEBUG HelpText probe always reads settled
  geometry; `PagesShiftTransform.X` compensates and eases back to 0 so
  the stack appears to slide. **Compensation uses the arrange model**
  (`PagesArrangeXForMargin`) — `PagesContainer` is
  `HorizontalAlignment="Center"`, so while content fits the viewport its
  arrange X is `mL + max(0, viewportW − mL − mR − cw)/2`, not `mL`; the
  raw margin delta would overcompensate ~2× in the dominant
  fits-viewport layout. Both legs of the storyboard run
  `EnableDependentAnimation = true` — a mid-flight direction flip
  re-reads `PagesShiftTransform.X`/`DocumentSidebar.Width`, and
  independent (compositor) animations never update the DP (the read
  would see the stale start value and snap). Rapid toggles capture live
  values before `Storyboard.Stop()` and resume — no wedge. Instant
  paths: `!ShouldAnimate`, unloaded page, `_resourcesReleased`, AND the
  ≤375 DIP narrow auto-collapse (`AutoCollapseSidebarForNarrowLayout`
  and the `Editor.DebugSidebarNarrow` seam pass
  `animateTransition:false` — layout response, not a user toggle).
- **Immersive guard:** `ToggleImmersiveMode` calls
  `CancelSidebarGeometryAnimation` + `CompleteToolbarEntrance` before
  snapshotting pre-immersive chrome state (no half-run values in the
  snapshot); `UpdatePagesContainerMarginForSidebar` returns the
  default margin while `_isImmersiveMode` so a collapse/expand behind
  the hidden rail can't re-offset the stack (exit re-applies the
  contract margin). The immersive ENTRY path also routes through that
  helper (never a direct `PagesContainer.Margin` write) so the DEBUG
  `pages-margin-left` HelpText probe refreshes on entry too — the
  source contract pins the absence of the direct write.
  `EditorPage_Unloaded` and `ReleaseResourcesAsync` call
  `StopChromeAnimations` — no chrome motion outlives teardown.
- **Theme-swap re-stamp (review fix):** `WinUiThemeService.Apply`
  REPLACES brush objects in `App.Resources` — XAML `{ThemeResource}`
  lookups re-resolve, but brushes captured imperatively
  (`ApplySidebarButtonState`'s nav-cell Background/BorderBrush/
  Foreground, `SidebarPageItem.LabelForeground`/`CardBorderBrush`)
  keep the stale palette. `EditorPage` mirrors the
  `_languageChangedSubscribed` pattern: `_themeAppliedSubscribed`
  guards a `WinUiThemeService.ThemeApplied` subscription in
  `EditorPage_Loaded`, the handler (`EditorPage_ThemeApplied`, skipped
  when `_resourcesReleased`) calls `SetSidebarTab(_sidebarTab)` to
  re-stamp the nav cells (the icon `Stroke` ElementName binding picks
  up the new Foreground automatically) and loops
  `SidebarPageItems` calling `item.RefreshThemeBrushes()` (re-raises
  `PropertyChanged` for the two captured-brush properties so the
  x:Bind OneWay consumers re-read). The handler also re-stamps the
  persistent bookmark toggle (`ApplyLocalizedBookmarkLabel`),
  `RulerIcon.Stroke`, and **rebuilds a visible ruler overlay**
  (`_rulerVisual`/`_rulerTickCanvas` are nulled, `EnsureRulerVisual`
  re-creates with fresh brushes, and `_rulerCenter`/`_rulerAngle`/
  `_rulerLength` are restored — drag/rotate/resize state is dropped
  with the old visual). Unsubscribe lives in `ReleaseResourcesAsync`
  next to the language unsubscribe. Accepted residual: per-page
  delete/insert chrome and flyout color swatches also capture
  brushes imperatively but are rebuilt on each render/open, so they
  self-heal on next interaction.
- `DocumentSidebarListBoxItemStyle` stays `ListViewItemPresenter`-based
  (native hover/selection visuals) with `ThemeRadiusControl` corners;
  `ModernTextBox`/`ModernListBox` unchanged. Every chrome color is a
  `{ThemeResource}` — a repo-side check confirmed zero unresolved keys.

## V7 Task 4 editor chrome polish (2026-12-16)

- **Radius tiering:** floating toolbar, loading pill, document rail, and
  the small circular imperative page insert/delete badges use
  `ThemeRadiusPill`; nested pen + highlighter tray, zoom/page-navigator
  groups, flyout cards, and sticky-note editor use `ThemeRadiusCard`;
  thumbnail cards, compact text-annotation chrome, and flyout preview
  wells use `ThemeRadiusControl`. Imperative CornerRadius construction
  resolves through `ResolveThemeCornerRadius` rather than hard-coded
  8/12 values.
- **Translucent surfaces:** toolbar chrome uses
  `ThemeToolbarTranslucentBrush`; search, loading overlay, sidebar,
  editor flyout presenter, inline text toolbar, and sticky-note editor
  use `ThemeOverlayTranslucentBrush`. These are surface-only swaps —
  opacity/timing/visibility logic is unchanged, and the theme service
  substitutes opaque brushes for high contrast or reduced transparency.
- **Discrete page motion:** `JumpToPage` now passes
  `disableAnimation: !WinUiThemeService.ShouldAnimate`; continuous
  zoom/re-render paths still force `disableAnimation:true` to avoid
  raster thrash. Sidebar collapse, toolbar entrance, and thumbnail lift
  use the `MotionSpeed.Base/Base/Fast` overloads respectively and retain
  their zero-duration end-state paths.
- **Preserved invariants:** `EditorChromeCarriesNoStandaloneVerticalSeparators`
  remains satisfied; no AutomationId, DEBUG HelpText seam, pointer/ink
  routing, sidebar width contract, loading-overlay timing, pen
  manipulation host, eraser gate, thumbnail reorder, or checked-state
  behavior was intentionally changed.

## V7 editor fix pass (2026-12-16 — correctness/accessibility leg)

Nine surgical fixes over the V7 Task 4 chrome work. No new localization
keys (all labels reuse `Common.Close`, `Editor.DeletePageTooltip`,
`Editor.InsertPageHereTooltip`, `Editor.ZoomEditTooltip`,
`Editor.ToolbarScroll`); every AutomationId, DEBUG HelpText seam, hand-cursor
count pin (31 XAML / 18 cs), and the WPF-parity source pins are preserved.

- **Immersive focus trap (F11 shell):** the opacity-hidden chrome used to
  stay keyboard-focusable and invokable — Tab cycled into invisible
  controls and the undo/redo accelerators could fire blind. Entering
  immersive now also removes the shell from the focus/invocation surface:
  `ToolbarBorder` **collapses** (overlay chrome — zero reflow, same as the
  opacity hide) while `DocumentSidebar`/`PdfSearchPanel` are **disabled**
  (their own Visibility state machines — open/closed search, rail geometry
  — stay untouched; `IsEnabled` coercion over the subtree is the same
  mechanism `SetDocumentInteractionBlocked` already relies on). Snapshots
  `_preImmersiveSidebarIsEnabled`/`_preImmersiveSearchIsEnabled` restore
  exactly on exit. `MoveFocusOutOfImmersiveChrome()` runs BEFORE the
  collapse and re-parks any chrome-held focus on `PdfScrollViewer` via the
  `IsWithinVisualTree` walk. Undo/redo no longer depends on toolbar
  keyboard accelerators at all: the central `PreviewKeyDown` chord branch
  works while the toolbar is collapsed in immersive mode and applies the
  same ownership rules in normal mode, so there is exactly one execution
  path and no hidden-toolbar double-fire.
- **Search panel as the immersive exception:** `OpenPdfSearch` while
  immersive un-hides/re-enables the panel (explicitly invoked chrome —
  the rest of the shell stays hidden); `ClosePdfSearch` re-hides it while
  immersive, and the immersive-exit snapshot restore owns the state
  afterwards either way. `OpenPdfSearch` also refuses while the loading
  overlay is up (MainWindow forwards Ctrl+F directly, bypassing the
  editor's PreviewKeyDown gate). Closing search moves focus back to
  `PdfScrollViewer` when focus was inside the panel — collapsing focused
  chrome used to strand the keyboard user wherever the framework dropped
  focus. (2026-12-17 ultra-audit amendment: the re-park now cascades
  scroll viewer → current page control → `EditorRootGrid` when the
  previous target refuses focus, e.g. a disabled/blocked surface.
  2026-12-18 hardening: a missing `PdfScrollViewer` skips page-index
  resolution entirely and goes straight to `EditorRootGrid` — resolving
  the current page can dereference that same viewer.)
  `PdfSearchCloseButton` gained an accessible name (`Common.Close`)
  through the standard `SetToolbarMetadata` stamp.
- **Loading-overlay keyboard gate:** the scrim swallowed pointer input but
  the keyboard kept flowing — F11 and Ctrl+S/P/F/M are swallowed
  unconditionally in `EditorPage_PreviewKeyDown` while
  `IsLoadingOverlayActive` (save/print stale bytes, focus invisible search,
  persistent bookmark writes against the outgoing page map, snapshot chrome
  state mid-load). Ctrl+V/A remain covered as paste/selection mutations on
  the half-built tree, but (2026-12-18 post-review correction) share the
  focused-TextBox exemption: inside a TextBox other than the selected
  annotation box they are pure paste/select-all editing gestures and their
  document branches are already unreachable downstream. (2026-12-17
  ultra-audit widening: Ctrl+X/C/D, the zoom chords, Delete/Back and
  PageUp/PageDown/Home/End join the gate — exempt while a TextBox other
  than the selected annotation box owns focus, where they are focus-local
  editing/navigation input and inert as document chords. See the Lane B
  section.) (2026-12-17 AltGr
  amendment: both ctrl-chord groups in the gate are now `!alt`-guarded —
  on AltGr layouts AltGr IS Ctrl+Alt, so AltGr+S/P/V/F/M/A/X/C/D/digit
  keypresses are text input the gate must not eat mid-load; with Menu
  down no editor chord can engage downstream anyway, so the keypress
  tunnels on losslessly. Delete/Back/navigation stay gated regardless of
  modifiers — AltGr never produces them as text and their downstream
  branches are modifier-blind document mutations.) The central history branch
  additionally swallows document Ctrl+Z/Y outside text inputs during load
  while leaving TextBox-native undo alone. Plain typing/scroll keys fall
  through (page input the load path already serializes) and Escape stays
  live so the immersive exit + transient sweep never dead-end.
- **Zoom editing correctness + access:** Escape in `ZoomTextBox` now
  reseeds the canonical value BEFORE `HideZoomTextBox()`, because the
  WPF-parity LostFocus path COMMITS — the commit of the unchanged zoom is
  a `ZoomAroundPoint` no-op, making the discard exact even with an
  asynchronous focus settle; Enter/Escape both return focus to the zoom
  label. Ctrl+= / Ctrl+- join the numpad Add/Subtract chords via raw key
  codes `0xBB`/`0xBD` — the curated `Windows.System.VirtualKey` enum has
  no `OemPlus`/`OemMinus` members. Reachability note: because the page's
  Escape sweep lives in the TUNNELING `PreviewKeyDown`, a focused-instance
  sibling exemption must return ahead of it while
  `ZoomTextBox`/`PageNumberTextBox` own focus or none of this ever runs —
  that exemption is part of the same invariant.
- **Checked-toggle contrast:** `ApplyToolButtonAccent` arms checked glyphs
  with `ThemeSelectionForegroundBrush` instead of `ThemeAccentBrush` —
  the glyph rides over the `ThemeSelectionBrush` wash, so only the
  selection-foreground pairing carries the contrast floor (system-derived
  under high contrast; already the HomePage + popup-toggle pairing).
- **Layering:** `ToolbarBorder` carries explicit `Canvas.ZIndex="15"`
  (rail 20 / search 25 above, page surface 0 + eraser preview 10 below —
  the band was previously implicit tree order). The loading scrim
  strengthens 0.28 → 0.45 `ThemeWindowBrush` and the loading pill gains
  the floating-chrome elevation (`Translation="0,0,16"` + `ThemeShadow`)
  so the modal input-blocking state reads as one.
- **Inline text toolbar clamp:** `PositionInlineTextBoxToolbar` clamps the
  strip horizontally inside the page overlay width — it lives in the
  page-clipped `TextOverlay` canvas, so right-edge text boxes used to push
  its buttons off-page where `PageCardClip` cut them off entirely.
  (Selection handles extending past the paper edge were reviewed and left
  as-is: they are decorative (`IsHitTestVisible=false`) — the resize hit
  math is geometry-based and unaffected by the clip, and reparenting the
  overlay outside the clip is ink/selection regression risk with no
  behavioral gain.)
- **Page delete/insert chrome keyboard reveal:** both hover-only buttons
  were `Collapsed` until pointer hover — unreachable by keyboard forever
  (no tab stop, no focus to reveal them). They now stay `Visible` but
  unrevealed (`Opacity=0` + `IsHitTestVisible=false`, so they neither
  paint nor eat strokes) and reveal on hover **or focus** — tabbing onto
  one IS the reveal gesture, and screen readers announce the newly named
  button (`AutomationProperties.SetName` from the tooltip keys, re-stamped
  in `RefreshPageDeleteButtons`). The single-page delete collapse is
  preserved as a true `Visibility.Collapsed` (deletion impossible → no
  tab stop): the count gate lives inside the visibility state machine,
  and `RefreshPageDeleteButtons` re-invokes each closure through the
  button's `Tag` after structural changes — the initial-creation count is
  always 0/1 mid-load, so only the post-load refresh settles the gate.
- **Motion/perf coherence:** `JumpToPage` pins the target page index in
  the indicator immediately (`UpdatePageNumberIndicator(int? override)`)
  — with motion on, the smooth scroll used to leave the indicator
  claiming the pre-jump page. The correctness pass generalizes that pin:
  `_pendingPageJumpIndex` is the effective page returned by
  `GetCurrentPageIndex`, so prev/next, export/insert/rotate/select-all,
  thumbnails and bookmarks all agree while `ChangeView` is animating.
  `PdfScrollViewer_ViewChanging` clears the pending target when a user
  manipulation's final rest view diverges, zoom/load clear it explicitly,
  a false `ChangeView` return clears it immediately AND reconciles the
  indicator/thumbnail/bookmark state from the live offset (2026-12-17
  ultra-audit — the viewport never moved, so the target pin would be a
  lie; the pin only runs when the jump is accepted), and the first
  settled `ViewChanged` frame is the deterministic completion/cancellation
  boundary back to live viewport truth. `PdfScrollViewer_ViewChanged` runs the
  expensive sync chain (page indicator O(pages) + thumbnail selection +
  bookmark lookup + text-toolbar visibility walk) on the SETTLED frame
  only (`!e.IsIntermediate`) instead of 60×/s through every animated
  scroll; the zoom-factor sync intentionally stays per-frame (live pinch
  tracking + the documented zoom-in-label-110 race). The thumbnail
  hover-lift `DoubleAnimation` gained `EnableDependentAnimation = true` —
  the rapid enter/exit resume logic re-reads `lift.Y` mid-flight, and an
  independent (compositor) animation never writes the DP back, so the
  "live" capture read the stale base value and snapped (the same class
  the T12-B sidebar-shift leg fixed).
- **Right overflow lane symmetry:** the right toolbar lane ScrollViewer
  is named `ToolbarItemsScrollViewerRight` with
  `AutomationProperties.AutomationId="Editor.ToolbarOverflowRight"` +
  the shared `Editor.ToolbarScroll` metadata stamp, mirroring the left
  lane's `Editor.ToolbarOverflow` contract. (The attribute order keeps
  `<ScrollViewer Grid.Column="2"` first for the separator pin.)

## 2026-12-17 editor interaction-correctness pass

Seven small correctness boundaries; no public workflow, localization key,
AutomationId, or shell geometry changed.

1. **Document-load teardown:** `PrepareInteractionStateForDocumentLoad`
   runs before page replacement. It closes transient interaction UI,
   clears PDF text selection and the pending jump, cancels text drag/resize,
   retires the text-edit focus session without committing against a dead
   generation, clears selection/paste anchors, detaches every editor
   subscription installed by `AddPdfPage`, and calls `ReleaseResources()`
   on each outgoing `PdfPageControl` before `_pageControls.Clear()`.
2. **Undo/redo keyboard ownership:** toolbar `KeyboardAccelerators` are
   gone. `PreviewKeyDown` owns Ctrl+Z/Ctrl+Y/Ctrl+Shift+Z once: TextBox
   focus returns without marking the key (native text undo wins), loading
   marks handled without mutating the document, and immersive mode uses
   the same path as normal mode. Ctrl+Shift+Y/Ctrl+Alt chords are not
   document history.
3. **Drop routing:** `EditorPage_Drop` makes its ownership decision before
   the first await whenever the DragEnter path probe has completed. Purely
   editor-owned image payloads are handled synchronously; mixed
   image+PDF/Word payloads remain unhandled so the window import fallback
   still runs. Drop re-enumerates `StorageFile`s under its own deferral
   rather than reusing probe objects.
4. **Smooth page-jump truth:** `_pendingPageJumpIndex` backs
   `GetCurrentPageIndex` during animated jumps. It is replaced by a newer
   jump, cleared immediately when `ChangeView` refuses, explicitly on
   zoom/load, early when `ViewChanging` shows a diverging user rest view,
   and deterministically on the settled `ViewChanged` frame.
5. **Mouse ink input:** see `InkSurface.md` — only a left mouse press can
   begin ink; right/middle presses return before capture/handling so
   context routing can own them. Pen/touch rules are unchanged.
6. **Lease retirement:** `ReloadDocumentForOperationAsync` disposes the
   incoming lease on the stale-lease early return as well as in the reload
   `finally`.
7. **Deferred lifecycle teardown:** `_attachGeneration` increments in
   `Loaded`; deferred unload teardown captures it and the release core
   revalidates it after the save/quiescence barrier before
   `MarkCleanupStarted`. Transient re-attach aborts safely; explicit tab/
   window close passes no generation and keeps the deterministic protocol.

## 2026-12-17 V7 ultra-audit remediation — Lane B (editor correctness)

Seven audit-confirmed fixes from `docs/superpowers/plans/2026-12-17-v7-ultra-audit-remediation.md`.
No public workflow, localization key, AutomationId, shell geometry, or
lease/session API changed; `OpenNotes.Core` was read-only by lane rule.

1. **Loading-overlay chord gate widened (MEDIUM):** the gate used to cover
   only F11 + Ctrl+S/P/V/F/M/A. Ctrl+X/C/D (cut/copy/duplicate a selection
   that can reference detached `PdfPageControl`s), the zoom chords
   (numpad Add/Subtract + raw 0xBB/0xBD + Number0/NumberPad0), Delete/Back
   (the deliberately focus-unguarded selection/empty-box deletion), and
   PageUp/PageDown/Home/End (jump navigation against mid-rebuild page
   offsets) were all still live. They are now swallowed behind the same
   `IsLoadingOverlayActive` gate — EXCEPT while a TextBox other than
   `_selectedTextBox` owns focus: those keys are plain text editing there
   (cut/copy, caret keys, character deletion) and are inert as document
   chords downstream anyway (`IsInteractiveEditorChrome` already returns
   ahead of every one of those branches), so gating them would only break
   typing in e.g. the zoom box mid-reload. The selected annotation box is
   deliberately NOT exempt — its unfocused/empty-box Delete/Back is a
   document mutation, and its content is torn down with the outgoing
   pages. Plain typing, Escape, F3 (lease-validated) and the shell-owned
   tab chords (Ctrl+T/W/Tab/Shift+T) keep flowing. (2026-12-17 AltGr
   amendment: both ctrl-chord groups in the gate are additionally
   `!altLoading`-guarded — AltGr keypresses are Ctrl+Alt text input the
   gate must not eat mid-load; see the change-history entry.)
   (2026-12-18 post-review correction: Ctrl+V/A now share the same
   exemption because paste/select-all are pure text editing in a
   non-annotation TextBox and their document branches are inert behind
   the downstream text-focus gate; Ctrl+S/P/F/M remain unconditional.
   The implementation keeps the original document-chord ordering and
   applies a `pasteOrSelectAllChord` predicate so the pre-existing
   `overlayGate < gatedPair < chordSwitch` source pin still holds.)
2. **Post-cleanup-failed release retry (MEDIUM, pre-existing T9 wedge):**
   when a release faulted AFTER `MarkCleanupStarted`, the operation session
   was already cancelled during cleanup — permanently. Any retry re-entered
   `PrepareForCloseAsync`, captured a fresh lease, failed validation
   immediately and returned false forever: the tab could never close, could
   wedge window close, and never entered reopen history. The retry no
   longer requires a fresh session lease for the save/prepare phase:
   `HasPostCleanupFailure` can only set after a fully successful close
   prepare (cleanup starts exclusively behind one), and the permanent
   input block + completed close admission make any later mutation
   impossible — so the final generation is provably persisted and
   re-saving is both unnecessary and impossible. `PrepareForCloseAsync`
   therefore reports the persisted state (true) for direct callers, and
   `ReleaseResourcesCoreAsync` skips the prepare phase AND the reattach
   guard (whose "stop before the irreversible boundary" purpose is moot
   once the boundary was crossed — the editor can never resume either way,
   finishing the native release is the only correct end state) and resumes
   exactly the remaining cleanup. The cleanup steps are idempotent under
   re-entry (CTS/timer re-cancel/re-detach, collection clears, page
   `ReleaseResources` re-run, awaited `PdfService.DisposeAsync` retry).
   The normal protocol is untouched: a pre-cleanup failure never sets
   `HasPostCleanupFailure`, so healthy/failed-save editors still run the
   full prepare + reattach-guarded path.
3. **Escape ownership symmetry (LOW):** `PdfSearchTextBox` joins the
   focused-instance Escape exemption beside `ZoomTextBox`/
   `PageNumberTextBox`. Previously the generic sweep consumed Escape ahead
   of the box, so `PdfSearchTextBox_KeyDown`'s Escape branch was dead code
   and the sweep's `ActivateTool(ToolType.None)` force-reset the active
   tool — committing a live text-edit session as a side effect of merely
   closing the search panel. The box now owns its Escape: the preview
   steps aside, the bubbling handler closes exactly the panel.
4. **`ClosePdfSearch` focus fallback (LOW):** the re-park used to be a
   bare `PdfScrollViewer?.Focus(FocusState.Programmatic)` with no fallback
   — a false return (disabled/blocked surface, e.g. the T9 interaction
   block) silently stranded the keyboard user. It now cascades: scroll
   viewer → current page control → `EditorRootGrid`, each only when the
   previous target refuses. (2026-12-18 hardening: a missing
   `PdfScrollViewer` goes straight to `EditorRootGrid` instead — the
   page-control leg needs `GetCurrentPageIndex()`, which can dereference
   that same viewer.)
5. **`JumpToPage` honesty on `ChangeView` refusal (LOW):** a refused
   `ChangeView` means the viewport never moves and no settle frame is
   coming. The old flow cleared the pending jump but still stamped the
   target into the indicator and force-recentered the thumbnail — claiming
   a page the user is not looking at. The refusal path now re-derives
   indicator/thumbnail/bookmark state from the live offset (the
   parameterless `UpdatePageNumberIndicator()` chain — verified to call
   `UpdateThumbnailSelection()` + `UpdateBookmarkButton()` internally)
   and returns; the target pin only runs when the jump was accepted.
6. **Snapshot-action ledger completion (LOW):** `DocumentSnapshotAction`
   could vanish from both undo ledgers on a post-reload partial failure —
   `PageBookmarkService.Replace`/`RefreshBookmarks` throwing AFTER the
   byte restore + reload had already succeeded left
   `LastOperationSucceeded` false, so `PerformUndo/Redo` dropped the
   action (`RestorePoppedSnapshotAction` is a deliberate no-op once the
   pre-reload lease is dead) with no redo entry and no toast even though
   the document visibly reverted. `ApplyAsync` now marks the operation
   succeeded as soon as the post-reload lease validates — the byte
   restore + reload IS the ledgered mutation; the bookmark sidecar is
   secondary persisted state — so the action transfers onto the
   destination stack. The stale-session paths are unchanged: the
   completed-lease revalidation in `PerformUndo/Redo` still drops entries
   whose session was superseded mid-apply.
7. **Danger fallback normalization (INFO):** the two sticky-note delete
   fallbacks (`EnsureStickyNotePopup` creation + the theme re-stamp) used
   the stale pre-V7 `#C42B1C`; both now fall back to `#B42318`, matching
   the `ThemeDangerBrush` token and every other `ResolveThemeBrush`
   danger fallback in the file.

## Open Threads / Resume Context
- **2026-12-18 Lane X transient close-prepare status:** implemented
  locally. `PrepareForCloseAsync` now joins an existing close preparation
  first, then treats `IsReleaseInFlight && _editAdmission.IsClosed` as proof
  that the final generation is already persisted and returns true instead of
  capturing a doomed lease against the cancelled operation session. The
  unproven release-in-flight path and every pre-release/navigation path keep
  their prior conservative behavior. Combined Lane X verification: WinUI x64
  build 0 warnings/0 errors; prescribed two-fixture filter 45/45 with NO pin
  adjustments. Runtime app smoke not run.
- **2026-12-18 Lane B post-review micro-fix status:** implemented
  locally. Ctrl+V/A now honor the loading-gate TextBox ownership
  exemption while Ctrl+S/P/F/M remain unconditional; the `JumpToPage`
  refusal comment now states precisely that the parameterless
  `UpdatePageNumberIndicator()` chain internally refreshes thumbnail
  selection + bookmark state; and `ClosePdfSearch` sends a missing
  `PdfScrollViewer` straight to `EditorRootGrid` without touching
  `GetCurrentPageIndex()`. WinUI x64 build 0 warnings/0 errors;
  `WinUiV7ExperienceSourceTests` passes 31/31 with NO pin adjustments —
  the gate keeps the pinned ordering `overlayGate < gatedPair <
  chordSwitch` by applying the V/A ownership predicate without
  reordering the document-chord list. Runtime smoke not run — needs the
  real app.
- **2026-12-17 Lane B ultra-audit remediation status:** implemented
  locally. WinUI x64 build 0 warnings/0 errors;
  `WinUiV7ExperienceSourceTests` passes 31/31 with NO pin adjustments —
  every pre-existing assertion still holds verbatim (the widened gate
  keeps the pinned ordering `overlayGate < gatedPair < chordSwitch`, and
  the Escape-exemption test asserts only the zoom/jump guards).
  Note for Lane E: the comment inside
  `PreviewKeyDownLetsTheInlineEditorsOwnEscape` still narrates "every
  other focus target — search box, annotation editors — still hits the
  sweep"; the search-box half of that narration is intentionally stale
  after fix 3 (the assertion itself is unaffected). Runtime smoke not
  run — needs the real app.
- **2026-12-17 correctness pass status:** implemented locally on top of the
  parallel dirty-tree lanes. Final verification: WinUI x64 build is
  0 warnings/0 errors; `WinUiV7ExperienceSourceTests|WinUiFluentPolishSourceTests`
  passes 36/36; `WinUiInkRenderingSourceTests|WinUiSavePipelineSourceTests|
  WinUiThumbnailReorderAndImmersiveSourceTests|WinUiParitySourceTests`
  passes 31/31; and `WinUiDialogsServicesSourceTests|WinUiPrintSourceTests|
  WinUiHomeDialogPolishSourceTests` passes 27/27. The only output noise is
  the pre-existing NU1701 PdfiumViewer target-framework compatibility warning
  in the test project.
- **V7 editor fix pass status (2026-12-16):** implemented locally.
  `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64`
  0 warnings/0 errors; the eight-fixture editor batch
  (V7Experience/FluentPolish/ThumbnailReorderAndImmersive/DialogsServices/
  Print/InkRendering/Parity/HomeDialogPolish) passes 65/65. Note: the
  broader repo was mid-refactor by a concurrent session during this pass
  (`HomePage.Utilities.cs` `RefreshRealizedTileAutomationNames` break was
  fixed externally at 21:29) — verify the build state before assuming
  baseline. Runtime smoke (`tools/winui-editor-smoke.ps1`) not re-run —
  needs the real app; the UIA contracts it pins were preserved by
  construction.
- **V7 Task 4 status (2026-12-16):** implemented locally. `dotnet build
  OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64` passes with
  0 warnings/0 errors; the four focused V7 source contracts pass 4/4.
  The broader editor fixture batch is 27/28 because
  `WinUiFluentPolishSourceTests.PageCardRoundsAndClipsToTheThemeRadius`
  still pins the superseded T13-A `ThemeRadiusControl` page-card radius
  while V7 mandates `ThemeRadiusPaper`; that test file is outside this
  task lane and must be migrated by its owner/orchestrator.
- **Status:** GREEN — `tools/winui-editor-smoke.ps1` 60/60; Tasks 7A/7B/
  8A/8B + Task 9 Phase A (save/autosave + close/dirty protocol) + Task 9
  Phase B (page insert/delete chrome, version-history restore flyout,
  `ApplySettings(AppSettings)` perf-mode re-render) + Phase B quality pass
  (thumbnail context menu, structural-op latch + rollback, picker-key crash
  fix) live; WinUI build 0 err/0 warn, headless suite green — 695 tests
  across fixture batches (known `HwndSubclass` test-host teardown flake is
  environmental) incl. `WinUiDialogsServicesSourceTests` +
  `WinUiLocalizationCoverageTests`.
- **Deferred (by design):** dormant `promptSaveAsAfterLoad` draft
  flow (no WPF caller).

## Change History
- 2026-12-18 Lane X transient close-prepare residual: `PrepareForCloseAsync`
  no longer returns a spurious false for an editor whose release is already
  in flight after a completed close admission. The ordering remains
  deliberately conservative — released/post-cleanup-failure states report
  true, an existing `_closePreparationInFlight` is joined, and only then
  does `IsReleaseInFlight && _editAdmission.IsClosed` prove that
  `SaveUntilClean` finished and no mutation can be admitted while release
  is running. Without that proof the method still returns false rather than
  weakening prepare/save correctness; navigation preparation is unchanged.
  WinUI x64 build 0 err/0 warn; prescribed two-fixture filter 45/45 with no
  pin adjustments. | Devin
- 2026-12-18 Lane B post-review micro-fixes: Ctrl+V/A in the
  loading-overlay gate now honor the same non-annotation-TextBox
  ownership exemption as the other editing chords — paste/select-all in
  the search/zoom/page-jump boxes are no longer swallowed mid-load —
  while Ctrl+S/P/F/M remain gated unconditionally. The implementation
  keeps the pinned document-chord ordering and applies a
  `pasteOrSelectAllChord` ownership predicate, so no source pin needed
  adjustment. The `JumpToPage` refusal comment now precisely documents
  the verified parameterless `UpdatePageNumberIndicator()` chain (it
  internally refreshes thumbnail selection + bookmark state), and
  `ClosePdfSearch` treats a missing `PdfScrollViewer` as a direct
  `EditorRootGrid` fallback instead of entering the page-control cascade
  whose `GetCurrentPageIndex()` call can dereference that viewer. WinUI
  x64 build 0 err/0 warn; `WinUiV7ExperienceSourceTests` 31/31 with no
  pin adjustments. | Devin
- 2026-12-17 AltGr ctrl-chord disqualification (Lane A shell parity):
  every ctrl chord in `EditorPage_PreviewKeyDown` is now Alt-excluded —
  on layouts where AltGr IS Ctrl+Alt, AltGr+letter produces text
  characters (ś/ŧ/þ …) but the tunneling preview both fired the matching
  shortcut AND ate the character ahead of the focused control. Ctrl+S and
  Ctrl+P carry explicit `!alt` (they deliberately run ahead of the
  text-focus gate, so relocation was not an option); the chord switch is
  now `if (ctrl && !alt && !textInputFocused)`; the loading-overlay
  gate's two ctrl-chord groups gained `!altLoading` so AltGr typing into
  a mid-load zoom/search/inline box still produces characters — with
  Menu down no editor chord can engage downstream anyway, making the
  pass-through lossless and the half-built tree safe (Delete/Back/
  navigation stay gated regardless of modifiers: AltGr never types them
  and their downstream branches are modifier-blind mutations). The
  `if (ctrl) return` catch-all deliberately keeps no alt test — it marks
  nothing handled and must not drop ctrl+alt keypresses into the
  modifier-blind nudge/delete/navigation branches. Document-history
  Ctrl+Z/Y were already `!alt`-guarded; no other ctrl chords exist in
  the handler (`TextResizeHandle_KeyDown` already excludes ctrl+alt;
  ctrl+wheel zoom is a pointer gesture, not a character-eating chord).
  One pin adjusted: `LoadingOverlayGateBlocksPersistentAndSelectionChords`
  now pins the switch as `if (ctrl && !alt && !textInputFocused)`. WinUI
  x64 build 0 err/0 warn; `WinUiV7ExperienceSourceTests` 31/31. | Devin
- 2026-12-17 V7 ultra-audit remediation (Lane B): loading-overlay chord
  gate widened to Ctrl+X/C/D, zoom chords, Delete/Back and
  PageUp/PageDown/Home/End with a focused-chrome-TextBox exemption
  (annotation box deliberately not exempt); post-cleanup-failed release
  retry un-wedged — `PrepareForCloseAsync` reports the provably persisted
  state when `HasPostCleanupFailure` and `ReleaseResourcesCoreAsync` skips
  prepare + reattach guard to resume exactly the remaining cleanup;
  `PdfSearchTextBox` joins the Escape ownership exemption (closes exactly
  the panel, no tool-reset side effect); `ClosePdfSearch` focus re-park
  cascades scroll viewer → page control → root grid; `JumpToPage`
  reconciles indicator/thumbnail honestly from the live offset when
  `ChangeView` refuses instead of stamping the unmoved target; snapshot
  undo/redo marks the apply complete once the post-reload lease validates
  so a bookmark-sidecar fault can no longer drop the action from both
  ledgers; the two stale `#C42B1C` sticky-note danger fallbacks normalize
  to the V7 `#B42318` token. WinUI x64 build 0 err/0 warn;
  `WinUiV7ExperienceSourceTests` 31/31 with no pin adjustments. | Devin
- 2026-12-17 editor interaction-correctness pass: centralized load-time
  interaction/page-control teardown, ownership-aware undo/redo chords with
  toolbar accelerators removed, synchronous editor drop ownership without
  swallowing document imports, pending effective page state for smooth
  jumps, left-button-only mouse ink, stale-lease disposal on the early
  reload return, and attach-generation guarding for deferred unload
  teardown. Mirrors updated with `InkSurface.md`; local verification is
  recorded in the session handoff. | Devin
- 2026-12-16 V7 editor fix pass (nine legs, see the dedicated section):
  immersive focus trap (collapse toolbar/disable rail+search, focus sweep
  onto `PdfScrollViewer`, Ctrl+Z/Y immersive fallback for the silenced
  accelerators — SUPERSEDED on 2026-12-17 by the single central
  PreviewKeyDown history path, search panel as the immersive open/close
  exception);
  loading-overlay keyboard gate (Ctrl+S/P/V/F + F11 swallowed while
  `IsLoadingOverlayActive`) + search-close focus restore + search close
  button accessible name; zoom keyboard access (ZoomLabel TextBlock →
  transparent `ToolbarButtonStyle` Button with Tapped+Click funnels,
  exact Escape discard via canonical reseed, focus back to the label,
  Ctrl+=/Ctrl+- via raw 0xBB/0xBD); checked-toggle foreground switched to
  the contrast-floored `ThemeSelectionForegroundBrush`; toolbar
  `Canvas.ZIndex=15` + loading scrim 0.45/pill elevation; inline text
  toolbar horizontal clamp inside the page clip; page delete/insert
  chrome Visible-but-unrevealed with hover-or-focus reveal + accessible
  names + count gate re-evaluated through `Tag`-carried closures in
  `RefreshPageDeleteButtons`; JumpToPage pins the target index,
  ViewChanged expensive sync gated on `!e.IsIntermediate`, thumbnail lift
  `EnableDependentAnimation=true`; right toolbar lane gained
  `Editor.ToolbarOverflowRight`. Build 0 err/0 warn, editor fixture batch
  65/65. | Devin
- 2026-09-26 T14-A review leg: `private static bool IsFinite(Point p)`
  helper + non-finite pointer-ingress guards on every raw-pointer→layout
  path (same v6.0.3 stowed E_INVALIDARG vector as the ink pipeline):
  `Ruler_PointerPressed`/`Moved` (a NaN press would poison
  `_rulerDragOffset`/`_rotateStartPointerAngle` for the whole gesture);
  `PageControl_TextOverlayPointerPressed` (before `CreateTextBox`'s
  `Canvas.SetLeft`); `PageControl_BackgroundPointerPressed` (before
  `_lastClickedPoint` — a NaN anchor would resurface at paste — and the
  sticky-note `pos` feeding `SetStickyNotePositionQuiet`); text-resize
  press + move (`UpdateTextResize` — `ClampToPage`'s `Math.Max(0, NaN)`
  lets NaN through to `ApplyTextContainerBounds`); `BeginTextBoxDrag` +
  `UpdateTextBoxDrag`. All guards swallow the degenerate event with
  `e.Handled = true` (press/captured-move precedent) or skip the update —
  finite input is behaviour-identical. Pinned by
  `WinUiInkRenderingSourceTests.EditorPagePointerIngressDropsNonFinitePositions`. | Devin
- 2026-09-26 T12-B quality-review fixes (over `d5baeb9`): (1)
  `ToolbarToggleButtonStyle` rebuilt to the stock single-group VSM
  model — WinUI `ToggleButton` emits combined `Checked*`/
  `Indeterminate*` names in `CommonStates`, so every combined state
  now carries its full visual inline (fixed: Pressed layer + 0.96
  squish stuck for the whole checked lifetime, no hover/press/disabled
  feedback on checked toggles — all 11 toolbar toggles +
  `BookmarkToggleButton`). (2) `PagesShiftTransform` compensation now
  uses `PagesArrangeXForMargin` — the centered `PagesContainer`'s
  arrange X is `mL + max(0, viewportW − mL − mR − cw)/2`, so the old
  raw-margin delta overcompensated ~2× whenever content fit the
  viewport (teleport + drift rubber-band). (3) Shift animation gained
  `EnableDependentAnimation = true` so mid-flight flips read the live
  DP instead of a stale start value (Width leg already had it).
  (4) Nits: `PageLabel` automation-name bind `OneTime`→`OneWay`
  (re-localizes), unused `xmlns:primitives` removed, duplicate
  `DocumentSidebar.Width` write dropped, `PageJumpReservedSpace`
  144→152 with a coupling comment, and `EditorPage_ThemeApplied` now
  rebuilds a visible ruler overlay so its imperative brushes re-resolve
  (centre/angle/length preserved). | Devin
- 2026-09-26 T12-B spec-review fixes (over `f2d5349`): (1) theme-swap
  staleness — `EditorPage` now subscribes `WinUiThemeService.ThemeApplied`
  in `Loaded` (`_themeAppliedSubscribed` guard, unsubscribed in
  `ReleaseResourcesAsync` beside the language unsubscribe); the handler
  re-stamps nav-cell brushes via `SetSidebarTab(_sidebarTab)` and loops
  `SidebarPageItems` → new `SidebarPageItem.RefreshThemeBrushes()`
  re-raises `PropertyChanged` for `LabelForeground`/`CardBorderBrush`
  (the two imperatively captured brushes — bound consumers were keeping
  the pre-swap palette after Light→Dark/HC). (2) Doc comments corrected:
  the 200 ms / 220 ms animation requests resolve through
  `GetAnimationDuration` to the shared `ThemeAnimationDuration` token
  (~160 ms). (3) Immersive entry now calls
  `UpdatePagesContainerMarginForSidebar()` instead of a direct
  `PagesContainer.Margin` write so the DEBUG `pages-margin-left` probe
  refreshes on entry. Source-contract test updated to pin the helper
  route (`Does.Not.Contain` the direct write). | Devin
- 2026-09-26 T12-B Fluent editor chrome: toolbar/toggle/sidebar-nav styles
  rebuilt as StateLayer + generated-`VisualTransition` templates (120 ms
  hover / 60 ms press / 150 ms checked, 0.96 press squish, 0.55 disabled),
  `ActiveBar` kept and animated; zoom cluster + page navigator re-cut as
  segmented `ThemeRadiusCard` pills with hairline separators; sidebar is
  now one `ThemeSurfaceBrush`+shadow card with an icon-led segmented nav
  (tab labels Collapsed in XAML — names live on `SidebarTitleLabel`,
  tooltips and `AutomationProperties.Name`), accent-ringed thumbnail cards
  via `SidebarPageItem.CardBorderBrush`, and `UpdateSidebarChromeGeometry`
  animates width while the 32/228 margin contract snaps instantly
  (`animateTransition:false` for the ≤375 DIP auto-collapse +
  `Editor.DebugSidebarNarrow`); immersive toggles settle chrome
  storyboards first and `UpdatePagesContainerMarginForSidebar` yields the
  default margin while `_isImmersiveMode`. Build 0 err/0 warn; targeted
  source-test fixtures green. | Devin
- 2026-09-26 G5/G6 port: thumbnail drag-reorder live — manual
  `StartDragAsync` payload drag (NOT built-in `CanReorderItems`, which would
  mutate `SidebarPageItems` ahead of the lease pipeline): `PointerPressed`/
  `PointerMoved` arm a `ThumbnailDragPayload` record (source index + session
  + normalized path + item ref), `DragStarting` stamps it under
  `Caelum.ThumbnailDragPayload`, `DragOver` re-validates + resolves the slot
  (`TryResolveThumbnailDropSlot` — container-walk half-item split; gaps
  clamp to the nearest slot, not "past end" like WPF's OriginalSource probe)
  and raises `ThumbnailDropIndicator`. `Drop` → `MovePageAsync`: the WPF
  commit sequence verbatim (payload lease → autosave-dirty flush → byte +
  bookmark snapshot → `ReorderPagesAsync` → `ReloadDocumentForOperationAsync`
  → `JumpToPage(moved)` → `ApplyPageMove` → `DocumentSnapshotAction` undo)
  PLUS the WinUI structural latch + `TryRollbackStructuralOperationAsync`
  bytes+sidecar restore shared with insert/delete/duplicate. Escape cancels
  natively; `CloseTransientUi`/`LoadPdfAsync`/`SetHostActive` clear armed
  state + indicator. F11 immersive live: `ToggleImmersiveMode` ports the WPF
  Opacity/hit-test chrome hide (toolbar/sidebar/search + default pages
  margin) and adds the window presenter swap (`SetImmersiveFullscreen` →
  `AppWindowPresenterKind.FullScreen`/`Default`); Escape exits first,
  `SetHostActive(false)` exits on tab switch. Source pins:
  `WinUiThumbnailReorderAndImmersiveSourceTests`. | Devin
- 2026-09-26 G1/G8 port: print pipeline live via `Services/Win32Print.cs`
  (Win32 `PrintDlgEx` sheet on the MainWindow HWND → patched-DEVMODE
  `CreateDC` → per-page `StretchDIBits` of pdfium BGRA at printer DPI; the
  WinRT PrintManager pipeline was rejected — packaged CoreWindow plumbing is
  fragile unpackaged). `PrintMenuItem` enabled + `Ctrl+P` parity; blank
  context menu gained `Editor.Action.RefreshPage` →
  `RefreshCurrentDocumentPreservingEditsAsync` (autosave flush → fresh-session
  reload; unlike WPF a failed save aborts the reload so edits can't be
  dropped). Pure fit/DPI math in Core `PrintPageGeometry`; source pins in
  `WinUiPrintSourceTests`, behaviour in `PrintPageGeometryTests`. | Devin
- 2026-09-25 Structural-op residuals: `ApplyDocumentSnapshotAsync` now holds
  `_structuralOperationInFlight` (undo/redo shares the byte-write+reload
  pipeline; a held latch refuses via null → `LastOperationSucceeded=false`
  keeps the action on its stack — honest, retryable). Post-mutation reload
  failures no longer silent-return: `ReloadDocumentForOperationAsync`
  retires the incoming lease in its finally, so the new
  `TryRollbackStructuralOperationAsync` re-captures a fresh lease while the
  live session still owns the path (swap → silent bail), restores
  bytes+sidecar via `RollbackStructuralOperationAsync`, and surfaces the op
  failure (`Editor.DocumentReloadFailed` {0} inside each op's failure key).
  Rotate gained the same rollback coverage (bookmarks snapshotted so the
  restore is a no-op, not a wipe). Import's inline rollback was replaced by
  the shared helper — identical shape (bytes → Replace → reload → focus →
  bookmark repaint). | Devin
- 2026-09-25 Task 9 Phase B quality pass: thumbnail `ContextRequested` menu
  (WPF `BuildThumbnailContextMenu` parity — insert-blank-before / duplicate /
  delete, `Editor.Sidebar.Page.*` automation ids, session+path captured at
  menu-open via `RunThumbnailMenuOperationAsync`); `DuplicatePageAtAsync` +
  `InsertBlankPageBeforeAsync` added (blank-before inserts directly — WPF
  routed through the picker; picker stays on the "+" gaps); insert sequence
  shared via `InsertPageCoreAsync`; mid-op failures roll back bytes +
  bookmark sidecar + reload via `RollbackStructuralOperationAsync`
  (import-op parity); `_structuralOperationInFlight` Interlocked latch
  serializes all five structural ops + `RotateCurrentPage_Click`;
  hover insert/delete click lambdas gained last-resort `try/catch`;
  `operationLease = null` default paths removed (dead code — every caller
  captures a lease). | Devin
- 2026-09-25 Task 9 Phase B: page delete chrome + insert-gap zones wired (`InsertPageAtAsync`/`DeletePageAtAsync`, template picker under the dialog gate); `VersionHistory_Click` `MenuFlyout` restore flow (reversible snapshot-first semantics); `ApplySettings(AppSettings)` overload with performance-mode re-render; `VersionHistoryButton` enabled in XAML. | Devin
- 2026-09-24 Lifecycle hardening: unload funnels through `DeferredTeardownAsync` (sync `ReleaseCoreResources` removed); save drain before `LoadPdfAsync` reset; `RecentFilesService.UpdateMetadata` on load; async-void guards on all seven handlers; close-prep error dialog is fire-and-forget; deferred-teardown failures mark `_releaseState` failed; `Editor.SaveTimedOut` label for cancelled close/nav saves. | Devin
- 2026-09-26 T14-C toolbar/chrome field-fix (6.0.3 "more broken than ever" + "no hover cursor" report): ALL standalone vertical separators removed — `ToolbarSeparatorStyle` + its 3 toolbar uses, the 2 `ZoomSegmentPill` + 2 `PageJumpGroup` hairline Borders, the 4 `Width=1` hairlines in code-created `EnsureInlineTextBoxToolbar`, and the MainWindow 3×16 brand rail. Group segmentation now rides 6-DIP leader margins (`PenToolButton`/`TextToolButton`/`PenOnlyButton` `Margin="5,0,1,0"`); surface outlines (pill borders, card hairlines) kept — pinned by `EditorChromeCarriesNoStandaloneVerticalSeparators`. Hand cursor rolled out: 31 XAML sites + 18 `CursorExtensions.SetHand` code sites here (incl. search-result `ListViewItem`s — T14-C review nit), `PdfPageControl` sticky `hitButton`, template-picker card/browse buttons, MainWindow `TabCloseButton` + caption buttons (8→12 shell sites) — `EditorChromeRollsOutTheHandCursor` pins counts. Verified live: env-gated `RenderTargetBitmap` seam rendered the 1824×104 toolbar PNG (seam removed after); pixel scan = zero interior hairlines, all icon glyphs uniform 18-DIP. `winui-editor-smoke` 60/61 — `zoom-in-label-110` fails identically on HEAD (documented ViewChanged race, not a regression). Cursor glyph unobservable in this session (GetCursorInfo returns the default arrow even for TextBox I-beam/window edges); `ProtectedCursor=InputSystemCursor` verified SET via in-app reflection readback. Review fixups: search-result `ListViewItem` SetHand (18 code sites), inline-toolbar 6-DIP group gaps on `fontButtonGroup`/`colorButton`/`_textBoldButton`, `Background="Transparent"` on bookmark-row TextBlock + outline-row Grid so the hand covers the full row strip. | Devin

- 2026-11-18: Bind the page stack as the parent manipulation host. Refresh toolbar glyphs and page-strip visual structure with theme resources, matching the existing command and automation contracts.

- The drawing flyouts show two common swatch rows by default. The full palette can expand in place, keeping swatch IDs and live selection.

- 2026-12-16 V7 Task 4 editor chrome polish: custom toolbar/sidebar item
  styles explicitly opt into documented system focus visuals with dense
  margins; toolbar/search/loading/sidebar/flyout/sticky-note surfaces move
  to the translucent theme tokens with opaque reduced-transparency/high-
  contrast fallbacks; floating/nested/thumbnail radii normalize onto the
  pill/card/control tiers (including imperative page insert/delete badges);
  both toolbar lane ScrollViewers hide scrollbar chrome while retaining
  horizontal panning; `JumpToPage` uses smooth discrete scrolling only
  when OS animation is enabled while zoom paths stay instant; sidebar
  collapse, toolbar entrance, and thumbnail lift route through the
  Base/Base/Fast motion classes. AutomationIds, DEBUG probes, checked-state
  VSM names, sidebar geometry, ink/eraser routing, loading timing, and the
  zero-vertical-separator rule are unchanged. Build 0 err/0 warn; focused
  V7 contracts 4/4; broader fixture batch 27/28 with only the stale T13-A
  `PageCardClip` radius pin failing. | Devin

- 2026-12-17 final correctness follow-up: `DocumentSnapshotAction` undo/redo
  now pops exactly the self-contained action into local ownership before its
  byte-write reload can clear both ledger stacks, restores it only while the
  pre-reload lease validates (retryable structural-latch/fault refusal), and
  transfers it across undo ↔ redo after validated success — structural undo
  no longer dies as a swallowed empty-stack `Pop`. Non-snapshot transfers are
  reference-guarded. The loading-overlay keyboard gate now also blocks
  Ctrl+M/Ctrl+A so persistent bookmark writes and selection mutations cannot
  run against the half-built page tree. `ShutdownEditor` documentation synced
  to its current compatibility-shim role; close/navigation ownership remains
  the awaited `ReleaseResourcesAsync` path. WinUI x64 build 0 err/0 warn;
  V7 source fixture 28/28. | Devin
