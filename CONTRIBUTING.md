# Contributing to VncHarbor

## Structure

- `src/VncHarbor.Core/`: domain models, storage and platform-independent logic; `src/VncHarbor.App/`: WPF UI, ViewModels and Windows integration.
- `tests/VncHarbor.Core.Tests/`: behavior-oriented unit tests; `tests/VncHarbor.RfbFixture/`: independent loopback RFB peer, not part of the application.
- `scripts/`: portable packaging and extracted-app checks; `.github/`: workflows and issue templates.
- `docs/`: [usage guide](docs/USAGE.md), [UI guidelines](docs/UI_GUIDELINES.md) and synthetic README illustration.

Read [AGENTS.md](AGENTS.md) for repository conventions and keep documentation aligned with the current implementation. Product requirements and acceptance criteria live in GitHub Issues; changes and verification belong in focused PRs. No real remote desktop screenshots, credentials or user connection data may enter the repository.

## Build and verification

On Windows, install the SDK pinned by `global.json` and the .NET 10 Desktop Runtime. Follow [README](README.md) build instructions. Packaging requires a clean committed checkout to record the matching Git revision and create its source archive. From an extracted source archive without Git metadata, build the application with `dotnet publish src/VncHarbor.App/VncHarbor.App.csproj -c Release -r win-x64 --self-contained false`. The SDK supports SHA-256 Git/SourceLink, while the application targets .NET 10 LTS.

Ordinary PR CI builds, runs unit tests, publishes and extracts a clean framework-dependent portable ZIP, verifies normal launch and data preservation, and exercises Windows UI, credentials, session lifecycle, actual capture and official Viewer loopback when available. The test peer is bound only to ephemeral loopback ports with synthetic credentials and desktop colors. It does not test the user's actual server or monitor/DPI behavior.

The manual **Windows cloud build** workflow accepts:
- `screenshots`: defaults to `none`; use exact comma-separated PNG names from the smoke log or `all`.
- `upload_portable`: export candidate ZIP, corresponding source ZIP and checksums; temporary artifacts retained for 7 days.
- `require_real_viewer`: require official test Viewer and actual WGC capture of authenticated loopback desktops.

`--preview-data` uses an in-memory demonstration catalogue. `--smoke-test` runs test scenarios on isolated temporary storage; optionally use `--screenshot-dir <path>` and `--screenshot-select <names>`. The official fixture uses `VNCHARBOR_TEST_VIEWER` and `VNCHARBOR_TEST_RFB_PORTS`; see CI workflow. All layouts and interactions are tested regardless of screenshot export.

## Release checklist

- Verify the exact candidate commit, clean build, test evidence, archive layout, runtime notices and checksums. Confirm real-user desktop behavior and authorized server authentication separately when possible.
- A release includes GPL-3.0-only license and matching corresponding source (including build scripts and project files); publish source and object code from the same committed revision. Keep the source accessible alongside the binary.
- Independently review applicable third-party binary distribution terms, including [Microsoft's Windows .NET licensing information](https://github.com/dotnet/core/blob/main/license-information-windows.md). Maintain a source license without assuming it changes runtime-component licenses. The release ZIP excludes the .NET Desktop Runtime; users install it independently. Its Windows graphics capture feature requires Microsoft.Windows.SDK.NET.dll and WinRT.Runtime.dll from the resolved Windows SDK projection pack. Preserve package provenance, applicable Windows SDK terms and C#/WinRT MIT notice; confirm redistribution rights and compatibility with GPLv3's System Libraries clause before public binary distribution.
- Review public history, issues, PRs, logs and retained artifacts for private data before changing visibility. Release publication and repository visibility are maintainer decisions.
