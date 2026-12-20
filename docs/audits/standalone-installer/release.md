# Release inputs and acceptance

[Audit and order](README.md) · [Findings](findings.md) · [Wizard](wizard.md)

## Setup Test 5 · 2026-12-20

Use [v1.0.9-setup-test-5](https://github.com/mihaelfi/glazewm-additions/releases/tag/v1.0.9-setup-test-5) for office transfers.
Download `GlazeDesktop-1.0.9-setup-test-5-final-x64.zip` and follow the
[verification steps](../../../installer/README.md#transfer-the-installer-through-github-releases).
The published ZIP matched SHA-256 `2161D525562D433E408166FE8659D2140C4930BDC9C7F6FB20359B5F787B111B`.
The release includes the new wizard and excludes the experimental VS Code extension.
The tag identifies the base commit. The packaged wizard contains local changes.

## Original wizard test build · 2026-12-19

For the historical build see [GitHub Releases · v1.0.9-wizard-test](https://github.com/mihaelfi/glazewm-additions/releases/tag/v1.0.9-wizard-test)
and the [download and verification steps](../../../installer/README.md#transfer-the-installer-through-github-releases).
The asset `GlazeDesktop-1.0.9-wizard-test-x64.zip` matches the original local artifact
`installer/out/standalone-wizard-test-1.0.9.zip` with SHA-256
`C2725360AD3931F42F650B7FF52FDFA7714A4B184B857DA2CEFB07FF11DE9A4A`.
This fixture uses uncommitted sources. All 578 payload file paths and hashes match the original
ten-component lab media. The final 25 setup and support files (excluding the README and bundle)
matched the guest at teardown. The clean install used staged scripts, with subsequent improvements
tested during maintenance. Run the exact release ZIP from scratch on licensed Windows before shipping.

- Windows PowerShell 5.1 regression suite passed, including WPF load and a temporary file lock.
  Package verification succeeded. The host plan requested approval to adopt existing programs
  and replace the existing config, with no host install.
- Offline 17763.107 guest at 1024 × 768. Graphical first install used the signed-in user's elevated
  task. A regular user launched `Setup.cmd`, viewed maintenance choices and cancelled.
  Both diagnostics passed for every combination of bar and indexing. The setup lock blocked a second
  operation. A missing editor returned partial and its retry passed after a file-lock fix.
- A removal plan with user data requested consent. Actual removal kept settings and a YAML backup
  and removed both tracked MSI apps. A second removal plan was blocked without a managed record.
  The clean checkpoint was restored and saved with zero network adapters. The upgrade guest stayed off.

## Supply everything on one trip

| Input | What to put on the media | What to verify |
|---|---|---|
| Setup | Entry point, PowerShell modules, install and uninstall commands, template, license, help, diagnostics and trust repair | Entry point starts from extracted local media on stock Windows before installing any dependencies. Include relevant third-party notices and confirm distribution terms with the release owner. |
| Machine prerequisites | VC++ x64 14.52.37029.0, WebView2 x64 runtime 158.0.4370.61, GlazeWM 3.10.1 and Zebar 3.3.1 MSIs in this audit | Verify vendor identity, version and expected hashes. The wrapper EXE's file version is not the WebView2 runtime version. Check existing installations and reboot codes. Omit Zebar and WebView2 installation when the bar is off. |
| Desktop | Self-contained win-x64 GlazeLauncher including .NET Desktop and SQLite, GlazeSupervisor, GlazeBrowserHost and GlazeIndex | A fresh guest needs no SDK. Check the supervisor's shortcut, Alt+Space, monitor groups, focus border, workspace keys, and optional index startup. |
| Bar | Built Solid widget files, matching collector and widget manifest, target-local Explorer and collector paths | Check all nine entries including the window picker. Validate monitor placement, popups, settings and timer survival. |
| Browser | Extension folder, signed CRX with the 0.3.0 ID, native host and registration instructions | Test installed Edge and Chrome separately on the target management policy. Distinguish unpacked setup, policy deployment and blocked states. The setup package does not provide browsers. |
| VS Code | Compatible offline VSIX | Detect a compatible editor, run its CLI, verify the exact extension version and a real tab search. The editor itself is external. |
| Recovery and provenance | ZIP checksum, source revisions, per-component manifest, versions, diagnostic tools, offline help and documented rollback limits | Verify the delivered artifact against a trusted release record before execution. Include the installer and support files in release-level verification. Keep local logs and personal data out of the ZIP. |

The home signer produces the 0.3.0 CRX. The office can reuse it with `-SignedBrowserCrx`
and the exact matching unpacked files. See the [transfer and migration guide](office-browser-check.md).
The VS Code extension remains at 0.2.0. Both integrations ship even if a user declines them.
Keep the signing key and its recovery copy outside all repositories and media.

## Build and verify

1. Choose a release number later than any deployed component that it replaces. Record clean revisions
   of both repositories. Include approved lab/installer changes before producing release media.
2. On the build PC use the [release recipe](../../../installer/README.md#build-a-release).
   Confirm the .NET SDK and win-x64 runtime packs, Rust toolchain and locked crates for all four
   binaries, Node/npm with lockfiles, PowerShell and the four offline prerequisites. Network access for
   build tools is separate from the offline target. Use a new output folder and protect prior releases.
3. Run Windows PowerShell 5.1 setup tests, app and plugin tests, and a fresh release build.
   Treat dirty commits, embedded local build paths, stale binaries, unexpected versions and missing
   components as release failures. Some are only warnings in [New-Bundle.ps1](../../../installer/New-Bundle.ps1).
4. Upload the tested installer ZIP, `SHA256SUMS.txt` and `SOURCE-NOTICES.txt` to a versioned
   GitHub release. Mark test builds as prereleases. Download the assets and verify their digests,
   then record the tag, filename and trusted SHA-256 in the office handoff.
   Validate the exact final artifact after transfer. Verify the ZIP hash via the release record,
   manifest coverage, browser identity, VSIX identity, support files and trust materials. Test media
   extracted from a browser download and a read-only source copied locally. Record free-space needs
   for extraction, staging, backups and rollback separately from the download size.
5. Run the matrix below. Keep the exact tested ZIP and checksum, installation reports, source IDs and
   known limitations. Produce component updates from matching builds with their setup files.

## Evidence from the local audit

| Check | Result |
|---|---|
| Source and vendor files | Desktop `45b2791` with local changes, clean plugins `5559819`. Four cached inputs matched the 1.0.5 vendor hashes. Both MSI pins matched. Five bundled certificate files verified. Trust installation was not attempted. |
| Builds | Windows PowerShell setup tests and 46 bar tests passed. Self-contained launcher published with .NET and Windows Desktop 10.0.16. All four Rust release builds succeeded using locked offline dependencies. VS Code and bar builds succeeded with installed npm dependencies. A fresh two-repository release build remains open. |
| Signed test package | The 1.0.9 test build used the 0.3.0 signed CRX without a PEM on the packaging path. All ten components passed the bundle reader. Host planning with both browsers selected and offline guest planning with default options passed. Guest SHA-256 matched. Clean checkpoint restored. |
| Full VM run | 17763.107 offline, no adapters. The signed package installed in 110 seconds including the approved trust repair. First run elevated, then a full reboot and ordinary sign-in. The normal-user tests passed after correcting GPU array handling and the UIAccess path lookup. Keyboard, Notepad, clipboard search, live indexing and bar popups worked. |
| Removal and reinstall | Default uninstall preserved preferences, index, clipboard and vendor programs. Reinstalled as a normal user in 17 seconds. The earlier copied phrase was searchable. Both checks passed. Removing vendor apps also passed. Clean guest restored and saved. |
| Browser relay | Chrome for Testing 149 and Edge 159 each connected as 0.3.0 using separate disposable profiles. The live launcher gained and lost one tab per test. Normal profiles and managed browser policies were not migrated. |
| Earlier diagnostic package | Built the current launcher, index, widgets, collector and VSIX through the component packager. Added the four matching prerequisites, diagnostics and trust files to a local test fixture. Used the reader's supported optional-browser format. The normal full builder and browser signing step were not exercised. |
| Size and transfer | 595 files, 414,218,762 bytes compressed (about 395 MiB), SHA-256 `50B2DD8E731F727344B359DFBE736F67F4E58E3D740145BC0F4F6565B7BBDC6C`. Test-only build marked dirty. This hash is not a release checksum. |
| Initial guest plan | Windows 10 Enterprise LTSC 2019 Evaluation 17763.107, zero network adapters, 1024×768, limited desktop user. Direct transfer hash matched. Plan recognized all four missing prerequisites, no existing installation, no supported browser/editor, and proposed the shortcut. No apps were installed. |
| Follow-ups | F2, F3 and F4 reproduced with synthetic files or state in the same guest. F4 failed with stale requirements, passed with just those cleared. Restored the guest's clean checkpoint and saved it. The prior upgrade guest remained off. |
| Historical media | The current reader rejects the old 1.0.5 bundle because it lacks GlazeBrowserHost.exe. Use an installed 1.0.5 system for upgrade tests. This result alone says nothing about upgrading an installed desktop. |

The corrected test ZIP `installer/out/standalone-verified-test-1.0.9.zip` has SHA-256
`4BD7E19F25D7F857BE940A20D03B93BA19021DAA8A7677D9F24387AAE939AB53`. All 602 files match
the staged reinstall media. Only `Bundle.psm1`, `Install.ps1` and the two diagnostic scripts differ
from the first install's ZIP. Keep this a test build. Reports and screenshots are local in
`installer/out/lab/GlazeLab-f997f598355b42c4a5b6224ae2b677e8`.

Earlier evidence is ignored by Git under `installer/out/standalone-audit-20261219` and
`installer/out/lab/GlazeLab-4ddb552bf39442fd8bf56ca95a67677b`. The clean guest reports an expired
evaluation. Use licensed images for release acceptance. Never run the real install on a working PC.

## Acceptance matrix

Use [VM acceptance](../../../installer/README.md#vm-acceptance) and the
[step-by-step clean test](../../../installer/README.md#clean-machine-test). These are open release
checks. Passing the plan is only the first step.

| Case | Run | Pass condition |
|---|---|---|
| Clean baseline | Licensed x64 1809 and Windows 11, offline throughout, Basic Session, no prior vendor apps | Launch from extracted media. Approve prerequisites. Handle trust explicitly. Desktop starts, no download dependency, both diagnostics pass. Sign out and back in. |
| Minimal | Decline every optional feature, then enable the bar and indexing separately | No unnecessary bar/runtime prompts. Correct gap, correct enabled checks, no unexpected clipboard capture. |
| Full features | Choose all available options, then review individually | Index a new file. Check clipboard with disposable content. Verify bar and picker on narrow and mixed-DPI screens, monitor changes, keyboard profiles, Alt+Space, Ctrl numbers and Present mode. |
| Upgrade | Snapshot a known existing 1.0.5 desktop and a recent installation. Include custom YAML and multilingual settings | No downgrade. User keys, settings, timer, aliases, ranking, clipboard and index survive. Launcher, manifest, ignore rules, sign-in and shortcut work after reboot. |
| Component updates | Launcher alone, widgets plus collector, bar removal then launcher update, reinstall bar | Matching versions succeed. Incompatible versions fail before shutdown. Unselected features stay unchanged. |
| Manual install | Existing GlazeWM config, an existing launcher profile, no setup record | Offer explicit backup/adoption or safe cancel. Do not silently claim ownership or replace user files. |
| Integrations | Workgroup and managed office test guests with supported browsers, VS Code and representative policies | Correct install or explicit manual/blocked status. Check tab activation and extension version. Reconfigure and remove cleanly. |
| Failure and retry | Corrupt ZIP, missing file, insufficient space, denied elevation, reboot required, locked file, slow start, failed startup, interruption | Report precise reasons, preserve data, recover or resume, and identify any already-installed prerequisites. Verify the prior desktop still starts after rollback. |
| Removal | Remove each optional component, then everything with default retention. Separately test explicit data/vendor removal on disposable fixtures | No orphan startup entries, wrong desktop ownership or lost retained data. Reinstall works. Shared runtimes and unrelated settings survive. |

For each run keep the exact build, OS and context, effective choices, timings, result per component,
exit codes, sanitized logs and screenshots of failures. Never collect passwords, clipboard bodies,
browser titles or copied files as routine evidence.
