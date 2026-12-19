# Standalone Glaze Desktop installer audit

19 December 2026 · Desktop source `45b2791` plus local lab and handoff changes · Plugins `5559819`

**Hold the office release.** The desktop passed a clean offline install, reboot and reinstall
on the 1809 evaluation VM. The first wizard build includes fixes for the audit findings.
Licensed upgrade, interruption and real browser and editor deployment tests remain open.

| If you need to… | Start here |
|---|---|
| Fix a confirmed problem or reproduce a test | [Findings and acceptance tests](findings.md) |
| Build and qualify the release | [Contents, evidence and test matrix](release.md) |
| Design the graphical wizard | [Wizard and setup decisions](wizard.md) |
| Migrate browser profiles and verify office deployment | [Office Claude checklist](office-browser-check.md) |
| Run setup, the VM probe or recovery tools | [Installer operations](../../../installer/README.md) |

## What standalone means here

A user takes **one complete package** to an offline x64 Windows 10 1809 or Windows 11 machine.
They can see what will change before consenting. No SDK, Git checkout, package manager, internet
connection or preinstalled .NET Desktop runtime should be necessary. Include the bar, index and
optional integrations on the same media. Allow narrow component updates for subsequent visits.
The target may still need administrator approval, a reboot or a browser action.

The extracted folder contains the graphical `Setup.cmd` and console `Install.cmd`.
Both use the same PowerShell implementation. A self-extracting EXE remains a future option. Keep the verified folder and command line usable for unattended installs,
troubleshooting and environments that restrict executable packaging.

## What was actually proven

- Windows PowerShell 5.1 setup tests passed. Built a self-contained launcher, all four Rust binaries,
  the bar and VS Code extension. All 46 widget tests passed.
- A local **diagnostic ZIP** passed the existing bundle reader and plan on the host and inside
  a freshly installed Windows 10 1809 guest with zero network adapters. The guest expected all four
  prerequisites locally. The host recognized its existing GlazeWM config and warned about replacement.
- The diagnostic ZIP omitted the browser extension and used uncommitted source. Its test version
  `1.0.9` is a fixture label. No release has been assigned. That initial diagnostic run covered planning only. The clean VM was restored and saved.
- A subsequent full test ZIP included all ten components and passed planning on the host
  (both browsers selected) and offline 1809 guest (neither browser installed). The guest hash
  matched and its original checkpoint was restored. Isolated Chrome for Testing and Edge
  profiles each added one tab to the running launcher. Office policy and upgrades remain open.
- [A real offline run](release.md) installed all four prerequisites, exercised the desktop
  after reboot, and passed both uninstall modes and a normal-user reinstall. Tests found
  two diagnostic issues, now fixed. No supported browser or VS Code was present.
- A simulated post-uninstall plan failed in the guest. Clearing only the stale widget dependency
  made the same plan succeed. The [findings](findings.md) distinguish this from code inspection.

- The [graphical setup](../../../installer/README.md#vm-acceptance) installed the full desktop with
  all available options on the offline guest. Removing the bar left an update plan ready, and
  enabling the bar restored its managed gap. A retry after a partial installation exercised rollback.

## Implementation order

| Order | Deliverable | Done when |
|---|---|---|
| 1 | Preserve user data and make planning accurate · F1–F3 | Changing one option leaves others untouched. Unicode survives. A blocked plan cannot look installable. |
| 2 | Repair update and removal state · F4–F7 | Remove/reinstall the bar, update the launcher alone, preserve custom gaps and handle missing or partial installs safely. |
| 3 | Make diagnostics follow the selected options · F8–F9 | Bar-off and index-off are valid configurations. A broken enabled component still fails. Partial success is actionable. |
| 4 | Build a real release candidate · [release inputs](release.md) | Both source revisions are clean, the real signed browser package is included and every artifact is verified. |
| 5 | Exercise the existing installer in disposable VMs | Fresh install, upgrade, startup, rollback and uninstall pass the [matrix](release.md#acceptance-matrix). Keep this as the regression baseline. |
| 6 | Qualify the visual wizard. Keyboard profiles follow next release | GUI and CLI generate the same plan and share one executor. Repeat the matrix through the new entry point before shipping it. |

In parallel with the fixes, arrange offline recovery for the signing key, secure licensed
test images and confirm the office deployment restrictions. None of those requires changing the
working desktop. General bar styling improvements can stay in the [backlog](../../backlog.md).
