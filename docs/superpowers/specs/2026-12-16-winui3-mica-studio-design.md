# OpenNotes V7 “Mica Studio” WinUI 3 Experience Design

> Date: 2026-12-16  
> Status: Approved by explicit user delegation (“just do whatever you want”)  
> Scope: `OpenNotes.WinUI` only. The legacy WPF shell remains untouched.

## Problem

OpenNotes V6 already has a solid WinUI 3 shell, but it still feels like a careful port rather than a flagship Windows-native note-taking app:

- Custom templates have inconsistent keyboard-focus visibility and inconsistent disabled/motion values.
- The palette uses flat web-like neutrals instead of Windows/system-accent-aware chrome.
- Motion is functional but flattened: nearly every animation resolves to one 160 ms duration, while page navigation and zoom snap instantly.
- Home and editor surfaces are polished but visually dense: radii, elevation, padding, search geometry, overlay treatment, and progressive disclosure are not fully coherent.
- Verification cannot launch or manipulate the user's Windows shell in this session; visual testing needs an isolated browser mock.

## Design direction: Mica Studio

A Fluent 2 / WinUI 3-native deepening of the existing V6 design, inspired by Windows 11 tabbed apps, WinUI Gallery, Files, PowerToys Command Palette, and Microsoft motion guidance. It is not a web-dashboard redesign and not a rewrite.

**Product truth:** OpenNotes is a paper-like PDF annotation workspace. Paper, ink, and PDF content are the heroes. Chrome should feel like Windows, recede spatially, and never tint the document bitmap or compete with ink.

## Experience principles

1. **Paper is sacred.** `ThemePaperBrush` and rendered PDF pixels are never tinted by accent, theme, or workspace decoration. Only user ink and PDF content carry color inside the page boundary.
2. **Windows-native chrome.** The shell uses Mica/acrylic cues, document tabs, system accent colors, Fluent elevation, and compact Segoe UI Variable typography.
3. **State layers, not color swaps.** Hover/pressed/checked feedback uses translucent layers and small transforms, preserving theme and high-contrast correctness.
4. **Motion hierarchy.** Fast feedback (~100 ms), base reveals (~167 ms), slow spatial movement (~280 ms). Reduced motion collapses to the same end states instantly.
5. **Input forgiveness.** Hover/focus reveals must not flicker, keyboard users get equivalent discovery, hit targets remain at least 24 DIP and preferably 32–40 DIP.
6. **Layout stability.** Motion uses transforms and overlays; it must not shift ink, page geometry, or controls under the pointer.
7. **Progressive disclosure with parity.** Advanced chrome appears on hover *and* keyboard focus, never pointer-only.
8. **Native compatibility.** Windows 10 1809+ / Windows 11, per-monitor DPI, pen/touch/mouse/keyboard, reduced motion/transparency, high contrast.

## Visual system

### Materials and elevation

- Window chrome remains the only translucent permanent region; document workspace remains opaque.
- Floating toolbar, selection bar, toasts, flyouts, and search panels use surface brushes with subtle alpha when transparency is allowed, and become opaque under high contrast or reduced transparency.
- Elevation ladder: page z4–8, rail cards z4–8, floating toolbar z16, toast z16, flyouts z32, dialogs z48+.
- PDF pages gain a small paper radius and a neutral hairline so white paper separates cleanly from the desk without heavy shadows.

### Color

- Keep existing resource key names and the in-place resource rewrite mechanism.
- Use the Windows system accent for non-high-contrast themes when available, with the existing blue palette as fallback.
- Derive hover/pressed/selection accents from that accent; never apply accent derivation in high contrast.
- Light workspace neutrals move away from blue-gray web tokens toward neutral Windows grays; dark remains deep neutral navy/graphite.
- High contrast remains system-driven and opaque.

### Typography and icons

- Continue using Segoe UI Variable through the Fluent default font chain.
- Body/control text stays 13 px; titles use the existing Fluent `TitleTextBlockStyle` ramp.
- Lucide remains the product icon language. Caption glyphs remain the OS-caption exception unless a task explicitly proves Lucide caption geometry is more native.
- Icon stroke weights stay consistent: compact tab glyphs ~13 px, toolbar glyphs ~16–18 px, no mixed icon packs.

### Geometry

- `ThemeRadiusControl` 8, `ThemeRadiusCard` 12, `ThemeRadiusPill` 12 are the base scale; the card step was softened after visual review so the library/editor surfaces read rounded rather than boxy.
- Add `ThemeRadiusPaper` (3) for PDF pages.
- Nested controls step down one radius tier; wide bars use card radius rather than stretched pill radius.

### Motion

- Add `MotionDurationFast` (100 ms), `MotionDurationBase` (167 ms), and `MotionDurationSlow` (280 ms) tokens.
- Keep `ThemeAnimationDuration` for compatibility, but new/updated code paths should request motion by class.
- Hover/press feedback remains fast; overlay/panel movement uses base/slow; page jumps may use the ScrollViewer's smooth animation when OS animation is enabled.
- Ctrl+wheel zoom remains instant because repeated input must not queue animations.
- All code-driven animation must remain interruptible or deterministic and reduced-motion safe.

## Screen composition

### Shell

- One unified 44 px Mica chrome row: brand/nav left, document tab strip center, overflow and captions right.
- Tab pills remain 32 px tall with active surface, hairline, accent indicator, truncated title, and close affordance.
- Custom templates get explicit system focus visuals (`UseSystemFocusVisuals` + appropriate `FocusVisualMargin`) so keyboard navigation is visible.
- Toast is a polite live region so save/delete/update/status messages are announced.

### Home

- Tile grid sits on the workspace/desk surface, not a white page.
- File/folder cards use paper-like proportions, hairline borders, restrained shadows, internal breathing room, and hover lift.
- Selection bar becomes a floating card with consistent radius and button hierarchy.
- Empty states remain composed: icon disc, concise title/hint, and clear action.
- Drag overlay uses card-like radius and theme-backed translucency.

### Editor

- Floating toolbar remains top-center and compact, with no horizontal scrollbar appearing inside the pill.
- Grouping is spatial, not vertical separators.
- Sidebar keeps the pinned 228/32 DIP geometry contract and existing tab/AutomationId structure.
- Search/loading overlays use gentler themed opacity and motion without blocking fast loads with flashes.
- Page navigation uses smooth scrolling when animation is enabled; zoom remains crisp and immediate.

## Non-goals

- No rewrite of PDF, ink, save, annotation, update, or localization architecture.
- No WPF visual overhaul in this pass.
- No changes to pinned AutomationIds, DEBUG invoke seams, sidebar geometry constants, or the single-window frame-per-tab model.
- No system-level Windows testing, no window manipulation, no app launch against the user's real desktop.
- No public website deployment; the browser prototype is local-only.

## Acceptance criteria

1. New source-contract tests capture the V7 token, focus, motion, shell, editor, and prototype requirements and fail before implementation.
2. WinUI builds with zero errors.
3. Relevant NUnit fixtures pass; existing uncommitted functional changes remain intact.
4. Browser mock runs locally in Ego Lite without external dependencies and demonstrates Home, Editor, light/dark/high-contrast-like states, hover/press/focus states, sidebar collapse, tab strip, toolbar, zoom/page controls, and reduced-motion behavior.
5. Final review finds no violation of the NEVER-change architecture constraints.

## Risks and mitigations

- **Dirty working tree:** existing uncommitted pen/update/editor changes are user/prior work. Preserve them; never reset or checkout files. Snapshot exists at `artifacts/pre-v7-overhaul-uncommitted-changes.patch`.
- **XAML focus behavior:** system focus visuals must compile in WinUI 3; use documented `UseSystemFocusVisuals` and `FocusVisualMargin` properties only.
- **System accent contrast:** use system accent only outside high contrast, derive conservative hover/pressed/selection states, and retain fallback palette values on failure.
- **Test brittleness:** source contracts should pin contracts, not arbitrary implementation details; update existing tests only when the visual contract intentionally changes.
