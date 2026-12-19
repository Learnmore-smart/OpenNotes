# WinUiFluentPolishSourceTests

The fixture checks the editor's visual structure and existing automation contracts. The pen and highlighter now share a themed tray. The source test keeps the absence of separator bars and checks the drawing tray plus the two remaining spacing groups.

## 2026-12-16 V7 sync

The V7 paper treatment intentionally changes `PdfPageControl` page-card radii from `ThemeRadiusControl` to the new `ThemeRadiusPaper` token. The stale T13-A assertion was migrated to `ThemeRadiusPaper` and the comment now records the paper-vs-control distinction.
