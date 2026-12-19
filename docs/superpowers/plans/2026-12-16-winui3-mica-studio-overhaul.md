# OpenNotes V7 “Mica Studio” WinUI 3 Experience Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deepen the existing WinUI 3 shell into a flagship Windows-native “Mica Studio” experience: system-aware Fluent color, coherent radii/elevation, visible keyboard focus, motion hierarchy, smoother document navigation, polished Home/Editor surfaces, and a local browser prototype for safe visual verification.

**Architecture:** Preserve the existing WinUI 3 app and in-place theme-token rewrite system. Implement V7 as targeted XAML/C# surface work in `OpenNotes.WinUI`, verified through NUnit source contracts/builds plus a dependency-free static prototype under `prototype/winui/` for Ego Lite visual inspection. Do not touch the legacy WPF shell, PDF/ink/save architecture, installer, release workflow, or Windows system state.

**Tech Stack:** .NET 8, WinUI 3 / Windows App SDK 1.8, XAML, C#, NUnit source-contract tests, static HTML/CSS/JS for the prototype, Ego Lite for browser-only visual verification.

**Spec:** `docs/superpowers/specs/2026-12-16-winui3-mica-studio-design.md`

**Working-tree safety rule:** The checkout already contains uncommitted user/prior work in WPF, WinUI, Core, tests, and `.ai` mirrors. A snapshot exists at `artifacts/pre-v7-overhaul-uncommitted-changes.patch`. NEVER run `git reset`, `git checkout --`, `git restore`, or broad cleanup. Preserve all existing hunks. Do not commit unless the user explicitly asks later.

**File Guardian rule:** Before editing any source file, read its `.ai` mirror and update that mirror with the planned V7 change/open thread. After implementation, sync the same mirror. Controller will update `.ai/PROJECT_CONTEXT.md` centrally to avoid multi-agent conflicts.

---

## Task 0: V7 source-contract tests (controller)

**Files:**
- Create: `OpenNotes.Tests/WinUiV7ExperienceSourceTests.cs`
- Create: `.ai/OpenNotes.Tests/WinUiV7ExperienceSourceTests.md`

- [x] **Step 1: Write failing tests** covering these contracts:
  - `App.xaml` declares `ThemeRadiusPaper`, `ThemePaperBorderBrush`, `ThemeToolbarTranslucentBrush`, `ThemeOverlayTranslucentBrush`, `MotionDurationFast`, `MotionDurationBase`, and `MotionDurationSlow`.
  - `WinUiThemeService.cs` exposes a motion-class overload (`MotionSpeed` + `GetAnimationDuration(MotionSpeed)`), writes all three motion tokens, and consults `UIColorType.Accent` outside high contrast with a fallback path.
  - MainWindow/Editor custom button styles use documented system focus visuals (`UseSystemFocusVisuals` and `FocusVisualMargin`).
  - Toast markup includes `AutomationProperties.LiveSetting="Polite"`.
  - `PdfPageControl.xaml` uses `ThemeRadiusPaper` and `ThemePaperBorderBrush` for page cards.
  - Editor toolbar scroll viewers do not permit scrollbars inside the floating pill (`HorizontalScrollBarVisibility="Auto"` removed from the toolbar slice).
  - `JumpToPage` uses `disableAnimation: !WinUiThemeService.ShouldAnimate` so page navigation is smooth only when OS animation is enabled.
  - `prototype/winui/index.html`, `winui.css`, and `winui.js` exist and contain no external `http://`/`https://` dependencies.
- [x] **Step 2: Run the focused fixture and watch it fail:**
  - `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --filter FullyQualifiedName~WinUiV7ExperienceSourceTests`
  - Expected: failures because V7 tokens/prototype do not exist yet.
- [x] **Step 3: Leave tests uncommitted but intact as the RED contract for implementers.**

---

## Task 1: Theme foundation + motion hierarchy + system accent

**Files:**
- Modify: `OpenNotes.WinUI/App.xaml`
- Modify: `OpenNotes.WinUI/Services/WinUiThemeService.cs`
- Modify: `.ai/OpenNotes.WinUI/App.xaml.md`
- Modify: `.ai/OpenNotes.WinUI/Services/WinUiThemeService.md`

**Requirements:**
1. Add placeholder resources in `App.xaml`:
   - `<CornerRadius x:Key="ThemeRadiusPaper">3</CornerRadius>`
   - translucent/alpha-capable brushes `ThemePaperBorderBrush`, `ThemeToolbarTranslucentBrush`, `ThemeOverlayTranslucentBrush`
   - `<Duration x:Key="MotionDurationFast">0:0:0.1</Duration>`, `<Duration x:Key="MotionDurationBase">0:0:0.167</Duration>`, `<Duration x:Key="MotionDurationSlow">0:0:0.28</Duration>`
2. Extend `WinUiThemeService.Apply` so every new brush token is rewritten for light/dark/high contrast. High contrast and reduced transparency must use opaque/neutral safe values. Paper border remains a neutral hairline and must never tint the page bitmap.
3. Add a nested or sibling `MotionSpeed` enum (`Fast`, `Base`, `Slow`) and `GetAnimationDuration(MotionSpeed speed)` that reads the matching token and returns `TimeSpan.Zero` under reduced motion. Keep the existing `GetAnimationDuration(TimeSpan)` overload for compatibility.
4. Rewrite `ThemeAnimationDuration` plus the three motion tokens on every apply.
5. Add system-accent derivation for non-high-contrast themes:
   - Use `UISettings.GetColorValue(UIColorType.Accent)` inside a best-effort helper with fallback to the existing palette accent.
   - Derive accent hover/pressed, selection wash, selection foreground, and ink accent through small pure color-blending helpers.
   - Never override high-contrast/system-high-contrast mappings.
   - Color derivation must be deterministic and must not throw when UISettings is unavailable.
6. Preserve all existing key names, palette rewrite mechanics, and WPF compatibility comments.

**Verification:**
- `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64`
- `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --filter "FullyQualifiedName~WinUiV7ExperienceSourceTests|FullyQualifiedName~WinUiParitySourceTests|FullyQualifiedName~WinUiFluentPolishSourceTests"`

---

## Task 2: Shell chrome, focus, and tab-strip accessibility polish

**Files:**
- Modify: `OpenNotes.WinUI/MainWindow.xaml`
- Modify: `OpenNotes.WinUI/MainWindow.xaml.cs` only if needed for transition gating or focus/tab behavior
- Modify: `OpenNotes.WinUI/Models/AppTab.cs` only if implementing focus-aware close reveal
- Modify: `.ai/OpenNotes.WinUI/MainWindow.xaml.md`
- Modify: `.ai/OpenNotes.WinUI/MainWindow.md`
- Modify: `.ai/OpenNotes.WinUI/Models/AppTab.md` if the model changes

**Requirements:**
1. Add `UseSystemFocusVisuals` and a suitable `FocusVisualMargin` to custom shell button/item styles (`NavButtonStyle`, `TabCloseButtonStyle`, `TitleBarButtonStyle`, `CloseButtonStyle`, `TabListViewItemStyle`, and other shell custom styles present). Use documented WinUI properties; do not invent custom focus rectangles unless system visuals cannot apply.
2. Normalize shell visual-state durations to the established Fluent rhythm: hover/normal ~120 ms, press ~60–80 ms; normalize disabled opacity to 0.55 where it is currently 0.3.
3. Toast becomes a polite live region (`AutomationProperties.LiveSetting="Polite"` on the stable toast element/text container) without changing AutomationIds.
4. Make the home search field flexible (`MinWidth`/`MaxWidth` instead of fixed-only 180 px) and normalize the Home toolbar spacing rhythm without changing element names/ids.
5. Refine the active tab indicator and tab pill metrics within the existing template: keep 32 px height, active surface, hover tint, close reveal, title truncation, drag/reorder behavior, and `AppTab` bindings. Do not rename anything.
6. Implement keyboard parity for inactive-tab close affordances: add an `IsKeyboardFocusWithin` chrome-state property to `AppTab` and use `FocusManager.GettingFocus` in `MainWindow` to track whether the newly focused element belongs to a tab inside `TabStrip`. Include focus in the same opacity/hit-test predicates as hover (`active || pointer || keyboard focus`), keep `IsCloseButtonVisible` as the outer gate, subscribe/unsubscribe without leaking the window, and never make an opacity-0 close button keyboard-focusable before it is revealed.
7. Gate tab-strip `ItemContainerTransitions` on `WinUiThemeService.ShouldAnimate` by mirroring the existing `ApplyNavigationTransitions` lifecycle pattern; if the transition collection cannot be detached safely, leave XAML unchanged and document the concrete WinUI limitation in the `.ai` mirror.
8. Do not change the caption-button AutomationIds, presenter setup, transparency rule, or `OverlappedPresenter.SetBorderAndTitleBar` behavior.

**Verification:**
- `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64`
- Focused source tests named in Task 0 plus existing WinUI shell/home source fixtures.

---

## Task 3: Home library surface polish

**Files:**
- Modify: `OpenNotes.WinUI/Pages/HomePage.xaml`
- Modify: `OpenNotes.WinUI/Pages/HomePage.xaml.cs` only where motion/elevation behavior must change
- Modify: `.ai/OpenNotes.WinUI/Pages/HomePage.xaml.md`
- Modify: `.ai/OpenNotes.WinUI/Pages/HomePage.md`

**Requirements:**
1. Add system focus visuals to Home custom button styles, especially tile/invisible buttons and selection actions, without breaking tile hit testing or `Tag="{x:Bind}"` contracts.
2. Normalize nested radii: tile art/cards use token tiers consistently; selection bar uses card-like radius rather than a stretched pill where appropriate; drag overlay uses coherent radius.
3. Improve tile ergonomics: add internal breathing room, preserve the 204×232 `UniformGridLayout` contract, keep all five art paths `Stretch="None"`, and preserve label clipping fixes.
4. Deepen hover/active feedback within existing conventions: hover lift remains transform-based, press settle remains interruptible/reduced-motion-safe, and recycled tiles reset state cleanly.
5. Polish empty/search states so primary and secondary actions share coherent Fluent sizing/radius; preserve localized bindings and AutomationIds.
6. Do not alter folder/file context-menu behavior, drag/drop rules, selection filtering, or localized string keys.

**Verification:**
- `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64`
- Focused source tests plus existing `WinUiHomeDialogPolishSourceTests`/`HomePageLibrarySourceTests` where applicable.

---

## Task 4: Editor chrome, paper treatment, and motion polish

**Files:**
- Modify: `OpenNotes.WinUI/Pages/EditorPage.xaml`
- Modify: `OpenNotes.WinUI/Pages/EditorPage.xaml.cs`
- Modify: `OpenNotes.WinUI/Controls/PdfPageControl.xaml`
- Modify: `.ai/OpenNotes.WinUI/Pages/EditorPage.md`
- Modify: `.ai/OpenNotes.WinUI/Controls/PdfPageControl.md`

**Requirements:**
1. Add system focus visuals to custom editor button/list styles (`ToolbarButtonStyle`, `UndoRedoButtonStyle` inherits, `ToolbarToggleButtonStyle`, sidebar nav/list styles) while preserving VSM state names and checked-state behavior.
2. Normalize editor radii to token tiers: floating toolbar/overlay surfaces use pill/card tokens, nested trays step down, thumbnail cards use control/card tokens consistently. Keep the existing T14-C zero-vertical-separator rule.
3. Prevent scrollbars from appearing inside the floating toolbar pill: toolbar ScrollViewers must use hidden/disabled horizontal scrollbar chrome while retaining horizontal scroll/panning for overflow.
4. PDF page cards use the new `ThemeRadiusPaper` and `ThemePaperBorderBrush` hairline plus existing `ThemeShadow`/z elevation. Do not tint `PageGrid` or PDF bitmap content.
5. `JumpToPage` must pass `disableAnimation: !WinUiThemeService.ShouldAnimate`; ctrl+wheel zoom stays instant.
6. Route the existing editor toolbar/sidebar code-driven motion helpers through the new motion-class overload where they already centralize duration selection (`Base` for toolbar/sidebar entrances, `Fast` for hover/press-like fades). Do not refactor independent one-off storyboards outside those helpers.
7. Leave loading-overlay timing/visibility semantics unchanged; polish only its theme-backed surface/opaque fallback if already represented by tokens. Do not add delayed-show logic in this pass because the pinned loading contract is source-tested.
8. Preserve every AutomationId, DEBUG invoke seam, sidebar 228/32/≤375 geometry contract, pen-input manipulation fix currently in the dirty tree, and existing uncommitted thumbnail sizing changes.

**Verification:**
- `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64`
- Focused source tests plus `WinUiFluentPolishSourceTests`, `WinUiParitySourceTests`, `WinUiToolFlyoutsSourceTests`, `WinUiThumbnailReorderAndImmersiveSourceTests`.

---

## Task 5: Local browser prototype for Ego Lite visual verification

**Files:**
- Create: `prototype/winui/index.html`
- Create: `prototype/winui/winui.css`
- Create: `prototype/winui/winui.js`
- Create: `prototype/winui/README.md`
- Create: `.ai/prototype/winui/index.md`
- Create: `.ai/prototype/winui/winui.css.md` (or `.ai/prototype/winui/winui-css.md` if extension mirroring is awkward)
- Create: `.ai/prototype/winui/winui.js.md`

**Requirements:**
1. Build a dependency-free static high-fidelity interaction mock of the Mica Studio direction. No CDN, external fonts, network images, package installs, localStorage writes, or deployment coupling.
2. Represent the exact product model: unified chrome row, brand/nav cluster, tab strip with active/hover/close states, caption buttons, Home library grid, Editor paper stack, floating toolbar, sidebar in expanded/collapsed states, zoom/page pills, search panel/toast examples.
3. Implement light/dark/high-contrast-like themes using copied token values, hover/pressed/focus-visible states, reduced-motion media behavior, responsive widths down to 375 px, keyboard navigable controls, and aria labels.
4. Include an in-page control or keyboard shortcut to switch Home/Editor and theme states for visual QA.
5. Serve locally (`python -m http.server` or `npx serve`) and test only through Ego Lite. Do not use IDE browser tools and do not touch the Windows shell.

**Verification:**
- Open the local URL in Ego Lite, capture screenshots or DOM/interaction evidence for Home and Editor in at least light and dark themes, keyboard focus state, hover/pressed state, sidebar collapse, and reduced-motion emulation where possible.

---

## Task 6: Integration verification, review, and documentation sync

**Files:**
- Modify: `.ai/PROJECT_CONTEXT.md`
- Modify: `.ai/docs/2026-12-16-v7-mica-studio-overhaul.md` (create as the integration record)
- Modify: any source-contract tests that intentionally changed visual contracts

**Requirements:**
1. Run the full relevant verification set:
   - `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj -p:Platform=x64`
   - `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --filter FullyQualifiedName~WinUiV7ExperienceSourceTests`
   - Focused existing WinUI fixtures impacted by the work
   - Broader `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj` if time and stability permit
   - `git diff --check`
2. Compare final `git diff` against the pre-overhaul snapshot and confirm no pre-existing hunks were reverted.
3. Perform two-stage review for each implementer task (spec then quality), then a final whole-diff review.
4. Sync `.ai` mirrors and `PROJECT_CONTEXT.md` with durable decisions/open threads.
5. Do not commit, push, release, or launch the native app. Report exactly what was verified and what remains for a real Windows smoke session.

---

## Self-review notes

- Coverage: tokens/theme, shell, home, editor, motion, accessibility, prototype, verification, and mirror documentation each have a task.
- The plan intentionally avoids functional PDF/ink/update work; existing dirty hunks in those areas must be preserved.
- Some fine-grained implementation choices are delegated to implementers because XAML focus visibility and WinUI animation lifecycles must be validated against actual compilation. They must escalate rather than inventing invasive rewrites.
