# OpenNotes.WinUI/Services/WinUiDialogService.cs
> Last updated: 2026-12-17 (V7 correctness closeout — specific dialog-contention HRESULT) | Protection: STANDARD

## Purpose
`public static class WinUiDialogService` — the WinUI replacement for the WPF `DialogService`/`MahApps`-style dialogs used by HomePage/MainWindow flows. Wraps `ContentDialog` with an explicit `XamlRoot` (required for unpackaged/self-contained WinUI).

## API
- `ShowInfoAsync(xamlRoot, title, content)` — single Close button.
- `ShowErrorAsync(xamlRoot, title, content)` — info dialog with the error title; kept separate so call sites mirror WPF semantics.
- `ShowDialogAsync(xamlRoot, title, content, cancelText, confirmText)` → `bool?` — `true` on primary, `false` on secondary, `null` on dismiss (matches the WPF `MessageBoxResult`-style contract used by the update prompt).
- `ShowDangerConfirmAsync(xamlRoot, title, content, cancelText, confirmText)` → `bool?` — same contract; the primary button gets a red style built dynamically from the `ThemeDangerBrush` resource (a shared resource mutation would tint EVERY later dialog). The foreground rides the paired `ThemeDangerForegroundBrush` token — dark/HC danger fills can be light, so fixed white text is illegible on them; the token is re-resolved per theme/HC by `WinUiThemeService` as black or white by WCAG contrast.
- `RunUnderDialogGateAsync<T>(Func<Task<T>>)` (internal) — runs a caller-built `ContentDialog`'s `ShowAsync` under the SAME `DialogGate` (HomePage's `PromptForInputAsync`/`PickNotebookTemplateAsync` construct their own dialogs and must serialize with service ones). Only WinUI 3's specific already-open race (`COMException` HRESULT `0x80000019`, `E_ASYNC_OPERATION_NOT_STARTED`) degrades to `default(T)` — for `ContentDialogResult` that is `None` ("dismissed"); other exceptions propagate rather than impersonating a user cancellation.

## Important Notes / NEVER Change
- A process-wide `SemaphoreSlim` serializes dialogs: WinUI allows only ONE live `ContentDialog` per `XamlRoot` — WinUI 3 reports a bypassed/non-gated concurrent show as `COMException` HRESULT `0x80000019` (`E_ASYNC_OPERATION_NOT_STARTED`). Keep the semaphore around every show; the private `ShowDialogAsync` and `RunUnderDialogGateAsync` catch ONLY that HRESULT as defense-in-depth. Never restore a blanket `InvalidOperationException` catch — it hides broken dialog code as a false cancellation.
- `xamlRoot` may arrive null (window mid-close): every method no-ops to `false`/`null` in that case — never throw.
- All call-site text flows through `LocalizationService` — this class itself keeps no literal strings.
- **Popup z-order (T9-B assessment — WPF `PopupZOrderHelper` deliberately NOT ported):** WPF popups are HWND-backed, so `PopupZOrderHelper` called `SetWindowPos(HWND_NOTOPMOST)` on each ContextMenu/ComboBox-dropdown hwnd (pulls it out of the topmost band - stays above the owner, stops floating over other apps after Alt-Tab) and added `WS_EX_NOACTIVATE` so popups never steal activation. WinUI `MenuFlyout`/`Flyout`/`ContentDialog` are XamlRoot-scoped visuals composited inside the app's swap chain — they can't be clipped by sibling HWNDs and expose no HWND to reorder, so showing on the current XamlRoot IS the topmost guarantee. The class doc comment records this mapping; no code crosses over.

## Change History
- **2026-12-16 (V7 fix pass):** the `BuildDangerButtonStyle` resource-missing fallback now sets Foreground from `ResolveDialogBrush("ThemeDangerForegroundBrush", "#FFFFFF")` instead of a hardcoded white brush — the white hex fallback deliberately pairs with the light-theme `#FFB42318` fill fallback above it. In the normal path the App.xaml `DialogDangerButtonStyle` (which binds the same token) is what actually resolves.
- **2026-12-17 (V7 correctness closeout):** dialog contention handling now catches only WinUI 3's specific `COMException` HRESULT `0x80000019` (`E_ASYNC_OPERATION_NOT_STARTED`) as an already-open dismissal. Blanket `InvalidOperationException` swallowing was removed from both the private service dialog path and `RunUnderDialogGateAsync`, so unrelated dialog failures keep their real exception identity. | Devin
