# OpenNotes.Core/Services/UpdateCheckService.cs

> Last updated: 2026-09-25 (V6: User-Agent reports caller version) | Protection: STANDARD

## Purpose

Check the latest stable OpenNotes GitHub release and verify its installer download. The desktop windows own update notifications and user confirmation.

## Public API

- `UpdateCheckService.CheckAsync(Version, CancellationToken)` returns the installed version, normalized latest version, trusted release URI, and availability comparison.
- `UpdateCheckException.Kind` categorizes network, timeout, HTTP status, and invalid-response failures.
- `IsTrustedReleaseUri` is reused by MainWindow immediately before browser launch.
- `DownloadInstallerAsync` stages the version-matched asset only after its byte count and SHA-256 match GitHub's release metadata. `LaunchInstaller` opens the verified setup without force-close or system restart.

## Important Notes / NEVER Change

- Keep the service UI-free and accept an injected `HttpClient` for deterministic tests.
- Accept HTTPS releases in `Learnmore-smart/OpenNotes` and its legacy `Windows-Notes` repository. Installer assets must match the exact tag and platform filename.
- Normalize both versions to four non-negative numeric components; never treat parse/network failure as up to date.
- Preserve caller cancellation; the internal request timeout is 10 seconds.

## Open Threads / Resume Context

- **Status:** complete for service scope
- **Result:** injected HTTP client, 10-second linked timeout, GitHub headers, strict JSON/tag parsing, four-part comparison, trusted release URL validation, and categorized failures are implemented without UI or process-launch ownership.

## Change History

| Date | Change | Author |
|---|---|---|
| 2026-09-25 | V6 Task 10: `SendLatestReleaseRequestAsync` takes the caller's normalized installed version so the `OpenNotes/{version}` User-Agent distinguishes the WPF 5.x and WinUI 6.x channels (previously pinned to `ProductInfo.Version`); `UpdateCheckServiceTests` asserts `OpenNotes/5.2.7.0`. | Devin |
| 2026-09-01 | Implemented the fail-closed GitHub latest-release service; focused tests pass 22/22. | Codex |
| 2026-09-01 | Created before the update-check service implementation. | Codex |

- 2026-11-18: Added trusted asset selection, streamed size and digest verification, and installer launch for both desktop editors.
