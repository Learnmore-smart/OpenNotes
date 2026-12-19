# WinUI V7 follow-up: browser-like tabs + visual polish

Date: 2026-12-17
Status: complete local-only follow-up
Scope: WinUI shell plus static browser prototype. No commit, push, release, installer work, or real-app launch.

## User-visible goals

1. Remove the heavy/black boxed treatment around the editor document-search input in the prototype and make the flyout feel like a soft Fluent surface.
2. Make the light chrome/workspace family visually coherent: white surfaces rather than mismatched gray fills; the Home section should be delineated by a clean border instead of an ugly fill mismatch.
3. Prototype document tabs must behave like browser tabs in-memory:
   - close any tab, active or inactive;
   - Ctrl+T creates a new tab;
   - Ctrl+W closes the active tab;
   - Ctrl+Shift+T reopens the most recently closed tab in its original order with its mock per-tab state;
   - activation and keyboard focus remain correct after every mutation.
4. Native WinUI document tabs must gain the real browser-like reopen mechanism:
   - existing Ctrl+T and Ctrl+W behavior stays intact;
   - Ctrl+Shift+T reopens the most recently closed tab;
   - file tabs reopen from their saved file path after the close protocol auto-save/resource release has completed;
   - Home tabs reopen as Home tabs;
   - original tab-strip index is restored when possible;
   - in-flight closes, window close, navigation workflows, missing files, and focus repair remain safe.
5. Validate the static prototype only in Ego Lite. Do not launch the real WinUI app.

## Lane ownership

### Lane A — prototype visual polish
Owns:
- `prototype/winui/index.html` only if search/tab markup hooks are needed
- `prototype/winui/winui.css`
- `.ai/prototype/winui/index.md`
- `.ai/prototype/winui/winui.css.md`

Must not edit `prototype/winui/winui.js` except if unavoidable; prefer leaving behavior to Lane B.

### Lane B — prototype browser-tab mechanics
Owns:
- `prototype/winui/winui.js`
- `prototype/winui/index.html` only for tab semantics/hooks after Lane A settles if overlap is needed
- `.ai/prototype/winui/winui.js.md`

Must not edit `prototype/winui/winui.css` except class hooks already styled by Lane A are insufficient; coordinate through controller if so.

### Lane C — native WinUI browser-like tab mechanics
Owns:
- `OpenNotes.WinUI/MainWindow.xaml.cs`
- `OpenNotes.WinUI/Models/AppTab.cs` only if metadata must live there (prefer a private MainWindow record)
- `OpenNotes.Tests/WinUiV7ExperienceSourceTests.cs`
- `OpenNotes.Tests/WinUiParitySourceTests.cs` only if existing comments/assertions become inaccurate
- `.ai/OpenNotes.WinUI/MainWindow.md`
- `.ai/OpenNotes.WinUI/Models/AppTab.md` if AppTab changes
- `.ai/OpenNotes.Tests/WinUiV7ExperienceSourceTests.md`
- `.ai/OpenNotes.Tests/WinUiParitySourceTests.md` if that fixture changes

Must preserve the T9 close protocol: successful removal is the only point that records a closed tab; failed/timed-out closes must not record prematurely.

## Required workflow per lane

1. Implementer subagent makes changes, self-reviews, and reports DONE.
2. Independent spec reviewer checks exact user-visible requirements.
3. Independent quality reviewer checks maintainability, focus/keyboard behavior, async/ownership risks, and prototype/native conventions.
4. Controller resolves findings and re-reviews as needed.
5. Final whole-diff reviewer verifies integration and scope preservation.

## Verification gates

- `node --check prototype/winui/winui.js`
- no external network references in `prototype/winui/*`
- Ego Lite static prototype smoke: search input visual, Home/chrome visual, close active/inactive tab, Ctrl+T, Ctrl+W, Ctrl+Shift+T ordering/state, narrow overflow, dark/high-contrast sanity
- `dotnet build OpenNotes.WinUI/OpenNotes.WinUI.csproj --no-restore -p:Platform=x64 --nologo`
- focused tests: `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --no-restore --nologo --filter "FullyQualifiedName~WinUiV7ExperienceSourceTests"`
- broad filter if native code changes: `dotnet test OpenNotes.Tests/OpenNotes.Tests.csproj --no-build --no-restore --nologo --filter "FullyQualifiedName~WinUi|FullyQualifiedName~Home|FullyQualifiedName~Localization|FullyQualifiedName~Theme"`
- `git -c core.whitespace=cr-at-eol diff --check`

## Explicit non-goals

- No real WinUI runtime launch or UIA smoke.
- No WPF feature work.
- No commit/push/release/installer/update-machine changes.
- No persistent prototype storage; reopen state is in-memory only.
