# OpenNotes V7 “Mica Studio” browser prototype

This folder is a **local-only, dependency-free visual verification mock** for the WinUI 3 V7 design direction. It is plain HTML/CSS/JavaScript: no package install, no CDN, no external font, no network image, no build step, no telemetry, and no persistent storage.

## Run it

From the repository root, either open the file directly:

```text
prototype/winui/index.html
```

or serve the repository locally with any static file server. One simple Python option:

```powershell
python -m http.server 8765 --bind 127.0.0.1
```

Then open the local path under `prototype/winui/` in a browser. If Node is preferred and a static server is already available locally, that is also fine; this prototype itself does not require Node or any package.

The prototype can also be opened directly from disk because every asset is local and inline or adjacent to `index.html`.

## Built-in QA controls

The strip above the mocked window switches:

- **Home / Editor** — also `Alt+1` and `Alt+2` when an active PDF tab makes Editor inspection meaningful
- **Browser-like document tabs** — click a tab to activate it, close active or inactive tabs with their X buttons or by middle-clicking the tab, use `Ctrl+T`/`Cmd+T` or the + button for a start tab, `Ctrl+W`/`Cmd+W` to close the active tab, and `Ctrl+Shift+T`/`Cmd+Shift+T` to reopen closed tabs in last-closed-first order
- **Light / Dark / High contrast** — click the buttons, or cycle with `Alt+3`
- **Sidebar** expansion/collapse — `Alt+S` or the Sidebar QA button; the pressed state means the expanded sidebar state is active. Like every Editor entry, both are guarded to an active PDF tab — with a blank/start tab or no tab active, the chord and the button only raise the explanatory guard toast
- **Search panel** — `Alt+F` or the Search QA button, or `Ctrl+F`/`Cmd+F`; all three share the same active-PDF-tab guard and only perform when Editor inspection is meaningful
- **Mock save feedback** — `Ctrl+S`/`Cmd+S` while inspecting the editor
- **Toast / InfoBar-like example** — `Alt+T`
- **Reduced motion simulation** — `Alt+R`
- **Escape** dismisses the toast first, then search or selection mode only when that transient state belongs to the currently visible view

Real operating-system reduced-motion preference is also honored through the CSS `prefers-reduced-motion` media query. The in-page reduced-motion button is only a deterministic QA convenience. In the Editor mock, `Ctrl+wheel` adjusts the zoom pill without persisting state.

## What this can verify

Use it to inspect the **visual and interaction-state contract**:

- Fluent 2-inspired neutrals, system-accent-family blues, black-alpha/white-alpha state layers, approximately 8 px control radii, 12 px card/tile/panel/selection-bar radii, a distinct 14 px outer-window radius, 3 px paper radius, restrained elevation, and stronger 14 px body/page-title hierarchy.
- Unified 44 px chrome row composition: brand/navigation cluster, floating all-corner-rounded document-tab visuals with subtle inactive separators/state layers, active/hover/close affordances, overflow fade affordances, more button, rounded-corner-aware caption close hover, and lighter caption-button geometry.
- In-memory browser-like document-tab mechanics: active and inactive close without first activating the inactive tab, browser-style replacement selection, delegated keyboard/pointer handling for dynamically created tabs, roving tab focus, original-position LIFO reopen, per-tab mock page/zoom state, screen-reader-only zero-tab recovery copy, and type-coherent surfaces (PDF tabs reveal Editor; blank/start tabs reveal Home). Ordinary browsers may reserve the real Ctrl/Cmd tab chords before a webpage receives them; those chords are implementation contracts validated with page-side synthetic key events, not a claim that every browser host will deliver them.
- Mica-like flattened chrome texture versus the opaque neutral workspace, using nearly imperceptible large-scale luminance variation rather than a visible periodic dot/speckle pattern. This is only a CSS approximation.
- Light, dark, and high-contrast-like palette relationships, including distinct focus/selection/danger colors. A small `forced-colors: active` adaptation is present as a best-effort progressive enhancement, but it is not proof of correct Windows forced-colors behavior.
- Hover, pressed, checked, disabled, keyboard-focus, focus-within, and reduced-motion end states.
- Home density: aligned title/grid gutter, search/select/sort row, responsive library tile grid, file/folder/add art, selection badges and live selection count, empty state, bottom clearance, and the elevated selection command bar.
- Editor hierarchy: opaque desk, white rendered pages with paper radius/hairline, floating pill toolbar grouping with rounder inner tool buttons, quiet segmented page/zoom fills, a left-docked sidebar rail that clamps on narrow widths (184 px maximum expanded, 38 px collapsed), search panel elevation, and a top-right InfoBar/teaching-tip-like toast surface that sits below the floating toolbar while an open search panel shifts downward to stay clear.
- Keyboard and assistive-technology affordances in the browser DOM: logical focus movement when views/panels hide or switch, focus return to the corresponding search input when filtering hides a focused tile/result, roving tabindex in the real sidebar tablist, honest group semantics for simple command containers, `aria-controls`/`aria-expanded` disclosure relationships, selection-mode tile names that use select/deselect language, live search/selection counts, repeatable live-region mutation for identical toast messages, `aria-current` on current page/search-location examples, and view-scoped Escape dismissal.
- Responsive layout down to narrow widths around 320-390 px, including container-relative page sizing, narrow-layout sidebar auto-collapse, toast width that preserves the collapsed rail's visual affordance in Editor, short-window-safe search height capping and toolbar clearance, `100dvh` viewport fallback behavior, and guarded horizontal overflow.

## Product vs. prototype

The mock presents browser-like tab semantics for inspection, but it is not a behavioral copy of the WinUI product. The known intentional divergences are:

- **Tab floor.** The product never settles at zero tabs: the tab-close X is hidden once only one tab remains, middle-click close is a no-op there, and closing the final tab any other way (for example `Ctrl+W`) reseeds a fresh Home tab as the close completes. The prototype deliberately keeps the close affordance available on the last tab so the zero-tab shell can be inspected — an emptied strip over the Home surface, with Editor entry refused. The zero-tab recovery copy ("No document tabs are open…") is screen-reader-only: it is announced through the visually hidden live region, and nothing visible renders in the emptied strip.
- **Opening a file.** In the product, activating a library file converts the tab being browsed in place — the Home tab is retitled and navigated to the document rather than spawning a second tab (new-tab creation is reserved for drop/external open flows). The prototype now mirrors that conversion for blank/start tabs: a file-tile click with an active blank tab retitles it and converts it into a PDF tab with a fresh mock state. The remaining differences are mock fidelity: with a PDF tab already active — or with no tabs open — a tile click opens the document in a NEW PDF tab titled per the tile with fresh mock state, since the single shared document surface cannot swap content; all PDF tabs share that one surface distinguished only by per-tab mock page/zoom state; and there is no duplicate-open dedup, because the mock has no file identity to compare — repeat clicks of the same tile open additional tabs, while the native product activates the already-open tab instead.
- **Replacement selection.** After the active tab closes, the prototype activates the tab that shifted into the closed slot — the right neighbor, or the new last tab when the closed tab was rightmost — which is browser-like. The product instead activates the last (rightmost) live tab that is not itself closing, regardless of where the closed tab sat.
- **Reopen state.** The product's `Ctrl+Shift+T` history is metadata-only — file path, title, icon, and original strip index — so a reopened file tab reloads exactly like a fresh open with no page or zoom state carried over, and a reopened Home tab is a fresh current-locale Home surface. The prototype restores the mock per-tab page/zoom on reopen purely so view-state restoration can be inspected.
- **Middle-click close** is parity, not divergence: both the prototype and the product close the clicked tab on middle-click. Only the floor differs — the product no-ops at one tab, while the prototype closes into its deliberate zero-tab state.
- **New-tab identity.** In the product `Ctrl+T` creates a real Home tab — the same library surface as the initial tab. The prototype creates a mock blank/start tab titled "New tab" that surfaces the shared Home mock and serves as the convertible target for file-tile clicks.

## What this cannot verify

This is not the product and must not be treated as proof of production correctness. It cannot verify:

- Real Windows Mica/acrylic compositing, per-monitor DPI behavior, system caption hit-testing, or window dragging.
- PDF rendering, bitmap fidelity, print output, text extraction, annotation stripping/re-writing, ink latency/pressure/eraser geometry, or save correctness.
- WinUI focus visual implementation details, UI Automation names/AutomationIds, screen-reader behavior of the native control tree, or keyboard hooks inside WinUI.
- Production document-tab lifecycle, persistence, file reopen validation, autosave/close protocols, or native per-document content switching. The browser mock now exercises its own in-memory tab model, but that model is still not evidence of production WinUI tab semantics.
- Real Windows high-contrast/forced-colors behavior. The QA “High contrast” button is a palette simulation, and the small forced-colors CSS block still needs real OS verification before any support claim.
- Real localization, file system/library state, version history, autosave, close/dirty protocols, updates, or deployment packaging.
- Performance, memory usage, pen/touch digitizer behavior, or interaction with Windows accessibility settings beyond this mock's approximation.

Use it as a visual reference for the native implementation, then verify the real WinUI app separately in the approved environment.
