# Contributing to VncHarbor

## Structure

- `src/VncHarbor.Core/`: domain models, storage and platform-independent logic; `src/VncHarbor.App/`: WPF UI, ViewModels and Windows integration.
- `tests/VncHarbor.Core.Tests/`: behavior-oriented unit tests; `tests/VncHarbor.RfbFixture/`: independent loopback RFB peer, not part of the application.
- `scripts/`: portable packaging and extracted-app checks; `.github/`: workflows and issue templates.
- `docs/`: [usage guide](docs/USAGE.md), [UI guidelines](docs/UI_GUIDELINES.md), [connection exchange format](docs/EXCHANGE_FORMAT.md), and synthetic README illustration.

Read [AGENTS.md](AGENTS.md) for repository conventions and keep documentation aligned with the current implementation. Product requirements and acceptance criteria live in GitHub Issues; changes and verification belong in focused PRs. No real remote desktop screenshots, credentials or user connection data may enter the repository.

## UI translations

Application-visible and accessibility strings belong in `src/VncHarbor.App/Localization/` resource sets (`AppStrings`, `MainStrings`, `SettingsStrings`). The neutral `.resx` contains English; add the same semantic keys to `.zh-Hans.resx` for Simplified Chinese. Keep placeholders and formatting arguments consistent; the built-in .NET resource fallback supplies English when a translation is absent. Use the live `{loc:Text Key}` and `{loc:Culture}` bindings in WPF and `Loc.Get`/`Loc.Format` for messages; update existing dynamically generated labels/menus on `Loc.LanguageChanged`. Never use localized text as model identity or persisted value, translate user-supplied data or diagnostic event names, or depend on translated labels as test selectors. Check both languages, narrow/normal layouts, keyboard focus and theme/DPI behavior; add languages through resources and the small culture selector, not duplicated views.

## Build and verification

On Windows, install the SDK pinned by `global.json` and the .NET 10 Desktop Runtime. Follow [README](README.md) build instructions. Packaging requires a clean committed checkout to record the matching Git revision and create its source archive. From an extracted source archive without Git metadata, build the application with `dotnet publish src/VncHarbor.App/VncHarbor.App.csproj -c Release -r win-x64 --self-contained false`. The application targets .NET 10 LTS.

Ordinary PR CI builds and verifies distinct boundaries rather than targeting a test count:
- Core unit tests: domain validation, catalogue and preference persistence, credential transactions and batch retirement/recovery, exchange-format validation and authenticated encryption, and Viewer argument/security policy.
- `scripts/test-portable.ps1`: actual argument-free packaged startup from another working directory, default settings, no automatic Viewer/catalogue creation, safe lifecycle logs, upgrade/data preservation and unusable data-directory errors.
- Named Windows smoke suites: test-only path isolation, app icon and native theme/settings/notification-area behavior, Shell and editor accessibility/geometry, keyboard routing, batch selection/actions and import/export, Viewer discovery/managed selection, Windows credentials and process lifecycle, preview storage/identity and WGC, diagnostics privacy/rotation/concurrency, single-instance and persisted restart.
- Independent loopback RFB and official Viewer integration: actual protocol/authentication failure, manual cancellation, successful retry, distinct framebuffer capture and preservation of the prior preview during unauthenticated windows. The peer listens only on ephemeral loopback ports using synthetic credentials and desktops. This does not test a production server or physical monitor/DPI switching.

Each named smoke suite emits a result and duration; missing optional capture/legacy fixtures are explicitly reported, and strict acceptance requires a genuine primary Viewer and WGC. Test orchestration logs sanitized subprocess output even on failure, places its manager and peer in an owned Windows process group (Job Object), terminates only those test-created processes and cleans isolated temporary data, including after a parent failure. CI caches only two fixed official Viewer executables with independent version/SHA-256 keys, no fallback restores; every restored/downloaded executable is checked against its exact digest before use. Cache rejection falls back to an official HTTPS download and never saves unverified bytes. These CI pins do not constrain the application's supported Viewer versions. PR caches are scoped to that PR's merge reference; to share fixtures between PRs, use the next approved strict run on the default branch to populate its cache. An invalid immutable cache entry is safely ignored and redownloaded; a maintainer can remove the exact invalid key/reference in GitHub Actions Caches before rebuilding it.

The manual **Windows cloud build** workflow accepts:
- `screenshots`: defaults to `none`; use exact comma-separated PNG names from the smoke log or `all`.
- `upload_portable`: export candidate ZIP, corresponding source ZIP and checksums; temporary artifacts retained for 7 days.
- `require_real_viewer`: require official test Viewer and actual WGC capture of authenticated loopback desktops.

`--preview-data` uses an in-memory demonstration catalogue. To exercise a packaged candidate use `./scripts/test-portable.ps1 -ZipPath <zip>` and `./scripts/test-smoke.ps1 -ZipPath <zip>` (build the optional RFB fixture if testing the real Viewer). The latter accepts `-ScreenshotSelection <names>` and `-RequireRealViewer`; the workflow supplies the fixed, verified fixtures and handles selective artifact upload. For a local real-Viewer check, set `VNCHARBOR_TEST_VIEWER` and optionally `VNCHARBOR_TEST_LEGACY_VIEWER` to the pinned official executable files (versions and digests are in the workflow); the script creates the isolated peer and fixture copies. Raw test-only app flags are guarded: if invoking `--smoke-test` directly, create a fresh, empty, ordinary direct subdirectory of the OS temp folder named `VncHarbor-screenshots-*` and pass it to `--screenshot-dir` with `--screenshot-select <names>`, using exact screenshot names from the smoke inventory. Child-instance/lifecycle and RFB readiness paths are limited to their designated isolated temp directories. All layouts and interactions are tested regardless of screenshot export.

## Release checklist

- Verify the exact candidate commit, clean build, test evidence, archive layout, runtime notices and checksums. Confirm real-user desktop behavior and authorized server authentication separately when possible.
- A release includes GPL-3.0-only license and matching corresponding source (including build scripts and project files); publish source and object code from the same committed revision. Keep the source accessible alongside the binary.
- Independently review applicable third-party binary distribution terms, including [Microsoft's Windows .NET licensing information](https://github.com/dotnet/core/blob/main/license-information-windows.md). Maintain a source license without assuming it changes runtime-component licenses. The release ZIP excludes the .NET Desktop Runtime; users install it independently. Its Windows graphics capture feature requires Microsoft.Windows.SDK.NET.dll and WinRT.Runtime.dll from the resolved Windows SDK projection pack. Preserve package provenance, applicable Windows SDK terms and C#/WinRT MIT notice; confirm redistribution rights and compatibility with GPLv3's System Libraries clause before public binary distribution.
- Review public history, issues, PRs, logs and retained artifacts for private data before changing visibility. Release publication and repository visibility are maintainer decisions.
