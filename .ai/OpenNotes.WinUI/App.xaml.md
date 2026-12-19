# OpenNotes.WinUI/App.xaml
> Last updated: 2026-12-16 (V7 visual-review radius pass) | Protection: STANDARD

## Purpose
WinUI 3 `Microsoft.UI.Xaml.Application` markup — merges `XamlControlsResources` for Fluent control themes and carries the ported WPF chrome palette.

## What It Contains
- `AppGlass*` overlay brushes at root level (theme-independent — WPF defines them identically and never switches them).
- All `Theme*Brush` keys at root level with **ThemeService LightPalette** values (pure-white #FFFFFF window/surface — NOT the #F3F4F6/#E5E7EB pre-theme placeholder the WPF App.xaml root carries; at runtime WPF overwrites those placeholders with the same LightPalette values used here), plus semantic aliases + `ThemeDangerBrush`/`ThemeDangerForegroundBrush`, `ThemeAnimationDuration` (`Duration`), `ThemeSurfaceOpacity`/`ThemeShadowOpacity` (`x:Double`). `WinUiThemeService.Apply` replaces these in place, exactly like the WPF `ThemeService` does — that in-place rewrite is the ONLY palette-switch mechanism.
- **T12-A Fluent chrome tokens:** `ThemeChromeBrush` (semi-transparent `#B3FFFFFF` chrome-band tint — resolved by `MainWindow.ApplyChromeSurface` ONLY while a `SystemBackdrop` is installed; `Apply` rewrites it per palette and flips it to the opaque toolbar brush under high contrast / ReduceTransparency) and the static `CornerRadius` geometry set — `ThemeRadiusControl` (8) / `ThemeRadiusCard` (12) / `ThemeRadiusPill` (12), all three consumed across shell/editor/home chrome, cards, flyouts, and pill surfaces.
- **Danger foreground token (2026-12-16 fix pass):** `ThemeDangerForegroundBrush` is the legible foreground paired with the `ThemeDangerBrush` fill. The light-theme placeholder `#FFFFFF` is correct for the dark-red light fill, but the dark fill (`#FFFF8A8A`) and the HC fills (static yellow / system accent) are LIGHT — fixed white text is illegible on them. `Apply` re-resolves the token per theme/HC as black or white by WCAG contrast against the live fill. `DialogDangerButtonStyle`'s Foreground setter binds it via `{ThemeResource}`; never restore a fixed `Value="White"`.
- **V7 Mica Studio tokens (2026-12-16, Task 1):** root-level Light-theme placeholders, all rewritten in place by `WinUiThemeService.Apply` on every apply:
  - `ThemeRadiusPaper` (`CornerRadius` 3) — the small PDF page radius.
  - `ThemePaperBorderBrush` (`#33000000` neutral black @ 20%) — the paper hairline; NEUTRAL in every theme, must never carry accent/ink color or tint the page bitmap. Apply falls it back to the opaque `ThemeBorderBrush` object under high contrast / ReduceTransparency.
  - `ThemeToolbarTranslucentBrush` (`#E6FFFFFF` white @ 90%) — floating-toolbar surface alpha token; opaque `ThemeToolbarBrush` fallback under HC/ReduceTransparency.
  - `ThemeOverlayTranslucentBrush` (`#D9FFFFFF` white @ 85%) — search/loading/drag overlay surface alpha token; opaque `ThemeSurfaceBrush` fallback under HC/ReduceTransparency.
  - `MotionDurationFast`/`MotionDurationBase`/`MotionDurationSlow` (`Duration` 100/167/280 ms) — the V7 motion hierarchy (fast hover/press feedback, base reveals, slow spatial movement). Apply rewrites them alongside `ThemeAnimationDuration` (kept for compatibility) and ZEROES all four under reduced motion. They are consumed ONLY by code-driven storyboards through `WinUiThemeService.GetAnimationDuration(MotionSpeed)` — XAML visual-state transitions CANNOT consume them (`GeneratedDuration` accepts only a fixed literal), so the template transitions in this file and the shell/editor styles keep their own short constant durations. Do not claim otherwise in comments.
  - Translucent-brush count: exactly FOUR brushes share the opaque-fallback contract under high contrast / ReduceTransparency — `ThemeChromeBrush`, `ThemePaperBorderBrush`, `ThemeToolbarTranslucentBrush`, `ThemeOverlayTranslucentBrush`.

## Important Notes / NEVER Change
- **NO `ResourceDictionary.ThemeDictionaries` for these keys, deliberately.** Root-level keys always win `{ThemeResource}` lookup (Current → Merged → Theme), so dictionaries holding the same keys were unreachable dead code — a `RequestedTheme` flip could never resolve them. Do not re-add theme dictionaries for `Theme*` keys; `WinUiThemeService.Apply` writing root resources is the sole switch path (Fluent control defaults still theme-switch via `XamlControlsResources`'s own dictionaries — those stay).
- Keep `x:Class="Caelum.App"` (RootNamespace compatibility).
- Keep the key NAMES identical to WPF — ported XAML binds `{ThemeResource Theme*Brush}` and must not be edited.
- `ThemePopupAnimation` is intentionally absent (WPF-only enum token).

## Open Threads / Resume Context
- **Status:** complete for the theme-token port; shared control styles (ToolbarButton etc.) port alongside their consumers in later tasks.
- **2026-12-16 V7 Task 1 (done):** Mica Studio token placeholders added (see What It Contains). Consumers arrive in later V7 tasks — Task 4 wires `ThemeRadiusPaper`/`ThemePaperBorderBrush` into `PdfPageControl.xaml` page cards and the translucent tokens into toolbar/overlay surfaces.

## Change History
- **2026-12-16 (V7 visual review):** raised `ThemeRadiusCard` 10→12 after the user rejected the prototype as too boxy; card-like library/editor/dialog surfaces should now read rounded while controls remain 8 and pill surfaces remain 12. Runtime fallbacks in `EditorPage`/`PageTemplatePickerDialog` and their source pins were updated with the token.
- **2026-12-16 (V7 fix pass):** added `ThemeDangerForegroundBrush` and bound `DialogDangerButtonStyle`'s Foreground to it (was fixed `White` — illegible on the light dark/HC danger fills). Corrected stale comments: `ThemeRadiusCard`/`ThemeRadiusPill` are consumed across shell/editor/home (no longer "reserved for T12-B"); the opaque-fallback translucent set is four brushes (chrome + paper hairline + toolbar + overlay); `MotionDuration*` tokens serve code-driven storyboards only — XAML `VisualTransition.GeneratedDuration` cannot bind resources, so template transitions keep fixed literals.
