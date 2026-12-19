# Findings and acceptance tests

**2026-12-19 implementation update.** These findings describe the original audit baseline.
See [the installer runbook](../../../installer/README.md) for current behavior. F1–F6 have first
fixes and regression tests. F7–F9 have a shared lock, removal checks, an operation journal, diagnostics
that respect disabled features and structured outcomes. Test older releases, unmanaged profiles,
interrupted swaps and real integration policies before closing the checklist. Recovery from an
interrupted file swap still requires a human review.

[Audit and order](README.md) · [Release checklist](release.md) · [Wizard](wizard.md)

References below refer to the source reviewed on 19 December. **Reproduced** means the specific
effect was observed with the indicated fixture. **Code review** means the branch was inspected
without changing a live installation. Use disposable profiles and synthetic history for all tests.

## F1 · Reconfiguration can silently change clipboard behavior — fix first

**Reproduced with the settings helper.** Start from the wizard defaults with clipboard off and
tabs on. In the launcher, turn clipboard on with retention and turn tabs off. Now choose only
indexing in setup. [Update-LauncherPreferences](../../../installer/Setup.psm1#L659) wrote files on,
tabs **on** and clipboard **off**. Setup compares the new answers with old wizard answers and then
writes the entire group. First-install preferences can also differ from the recorded answers when
a settings file already exists.

**Impact by code review.** [Confirm-LauncherStop](../../../installer/Install.ps1#L273) returns
immediately if the launcher isn't running. [Startup](../../../launcher/App.Composition.cs#L144)
applies the new switch and [ClipboardHistory.Configure](../../../launcher/ClipboardHistory.cs#L176)
wipes stored history when disabled. No real history was erased in this audit.

- Read effective live preferences before offering defaults. Distinguish explicit edits from
  untouched fields, patch only edited fields, preserve unknown fields and show old and new values.
- Evaluate clipboard loss at shutdown **and next start**, including stopped launchers, retained
  history, pinned images, disabled history and unreadable settings. Recheck before applying.
  Cancel before writing. Keep the existing explicit unattended loss acknowledgement separate.
- Test indexing-only, tabs-only and clipboard-only changes with a running and a stopped launcher.
  Verify synthetic history and image hashes after restart. A pre-existing profile must survive a
  first install and an unrelated reconfigure. Check cancel, defaults and force separately.

## F2 · Unicode can be damaged by a settings rewrite — fix first

**Reproduced the read failure on Windows PowerShell 5.1.17763.1.** Wrote a BOM-less UTF-8 JSON
file with a Hebrew alias. The same `Get-Content -Raw | ConvertFrom-Json` used by
[Install.ps1](../../../installer/Install.ps1#L800) returned different text. Adding
`-Encoding UTF8` preserved it. [Write-SetupJson](../../../installer/Bundle.psm1#L4) emits UTF-8
without a BOM. This is a synthetic read test, not evidence of a damaged user profile.

- Centralize JSON reads with explicit UTF-8 and fail clearly on invalid input. Cover settings,
  state, manifests, browser paths, diagnostics and uninstall. Preserve the YAML reader's BOM handling.
- Round-trip Hebrew, accented and CJK names, emoji, spaces and apostrophes through setup under
  Windows PowerShell 5.1 and PowerShell 7. Compare untouched values after a one-field edit.

## F3 · A successful plan does not mean setup can proceed

**Reproduced.** The clean guest accepted a component plan with no installation record. A real
run rejects that combination. On the host, a full plan succeeded with a warning that the existing
config would block installation. [Install.ps1](../../../installer/Install.ps1#L562) also skips
identity and custom-config checks for plans. Plans on fresh systems substitute defaults.
[Install.cmd](../../../installer/Install.cmd#L5) recursively unblocks files even for a plan. In
the VM an inert text file in the extraction folder had a download mark before the plan and none after.

- Separate package validation from target readiness. Return explicit ready, blocked, needs input,
  and package-only states with machine-readable reasons. Reuse the same option resolution and
  checks for plan and apply. Preserve a package-only check for build hosts.
- Defer unblocking to an approved apply step scoped to verified files. Test blocked, cancel and
  plan paths for identical file contents, alternate streams, registry, services and settings.
- Verify component-on-clean, existing YAML, missing dependency, unsupported OS, custom config,
  wrong account and policy restrictions. The wizard must show the remedy before enabling Install.

## F4 · Removing the bar can block future updates

**Reproduced in the guest with a synthetic installation record.** [Uninstall](../../../installer/Install.ps1#L523)
removes widget and collector versions and disables the bar but keeps `widgetRequires`.
[Dependency validation](../../../installer/Install.ps1#L630) still checks those requirements.
A full plan with the bar off, Zebar 3.3.1 recorded, no collector and stale collector 1.0.5
requirements exited 1. Clearing only the requirements yielded exit 0. The module-level
launcher-only selection failed for the same reason. No real uninstall was run.

- Clear obsolete requirements and component build entries on successful removal. Migrate old
  records on read when the widgets are actually absent. Keep dependency checks for retained
  widgets, including when the bar is merely hidden.
- Test removal → launcher-only update → full update with bar off → enable bar → reboot. Include
  a failed removal and prove missing required files still fail checks.

## F5 · Older widget manifests can lose the window picker

**Reproduced with real manifests.** The 1.0.5 manifest's eight entries pass
[Assert-WidgetEntries](../../../installer/Setup.psm1#L823) against today's output even though
today's ninth entry, `windows`, is absent. [Widget updates](../../../installer/Install.ps1#L828)
reuse the installed manifest when the package omits one. Full bundles already include it.

- Ship the matching manifest by default. Validate required widget names, entry pages, target-local
  shell paths and compatible collector version together. Check preserved user settings separately.
- Upgrade an eight-widget guest. Right-click a workspace and open the picker from a process row.
  Verify both after sign-in. Reject an incomplete update before stopping the bar.

## F6 · Enabling Zebar after a no-bar installation leaves too little space

**Reproduced on generated YAML.** [Get-GlazeConfig](../../../installer/Setup.psm1#L233) reserves
20 px without the bar. Enabling Zebar with [Update-GlazeConfig](../../../installer/Setup.psm1#L503)
added the commands but retained 20 px. A fresh 38 px bar would get 54 px. Actual visual overlap
has not been tested. On re-enable, existing bar preferences can override newly offered height/style.

- Track whether setup owns the gap. On bar transitions update an unchanged managed value using
  the effective height. Preview any custom gap and preserve it absent explicit approval.
  Test 34, 38 and 52 px, a custom gap, disabling and re-enabling, and mixed display scaling.

## F7 · Uninstall and rollback need ownership and recovery checks

**Code review.** [Invoke-Uninstall](../../../installer/Install.ps1#L402) can compute removal
targets without a state record, and full removal can move existing GlazeWM YAML. It collects
errors but can remove the record despite failures. Uninstall runs before the install lock.
[Swap rollback](../../../installer/Setup.psm1#L859) covers staged files and startup. Vendor
installers, application data, later registration and abrupt power loss have separate outcomes.

- Require evidence of ownership or an explicit adoption/recovery flow before removing unmanaged
  files. Preserve a recovery record on partial failure. Serialize install, update and removal.
- Retain an operation journal and resume/retry instructions for interruption or reboot. Show
  what was restored and what remains. Never silently overwrite a user's original configuration.
- Test missing state, a manually managed profile, a locked file, a failed startup, an interrupted
  swap, a second installer, retry, and default removal with user data retained. Test destructive
  options only on disposable data. Verify the user's other applications remain intact.

## F8 · Diagnostics can reject a valid installation

**Code review.** [Smoke-Check](../../../installer/diagnostics/Smoke-Check.ps1#L158) infers an
enabled bar and file index from files on disk. Indexing defaults off while the executable ships.
Reconfiguration can disable the bar while retaining files. The checker later describes a stopped
index as skipped after already marking it failed. [Check-GlazeInstall](../../../installer/diagnostics/Check-GlazeInstall.ps1#L73)
requires WebView2 when the full bundle contains it even if the bar was declined.

- Resolve enabled, installed, unavailable and user-disabled separately. Consult current effective
  settings and the setup record. Keep a fallback for hand-managed desktops. Flag a missing enabled
  component even if its file is gone. Exercise all four bar/index combinations and a deliberately
  stopped enabled collector. Verify the actual bar position, picker and shortcut targets.

## F9 · Success can include unfinished work

**Code review.** [Post-install steps](../../../installer/Install.ps1#L870) can collect warnings
for sign-in registration, the shortcut, browser registration or VS Code. Setup still prints a
completion message. A blocked browser, missing host application or manual extension load requires
a different explanation from a completed installation. The normal [lab probe](../../../installer/lab/DesktopProbe.ps1)
checks an exit code and a verification line. Neither proves that a real install would start.

- Report each component as installed, skipped by choice, unavailable, pending user action,
  failed or restored. Distinguish partial success from complete success in CLI, GUI and reports.
  Keep retryable state and give the user a targeted way to finish. Test a denied approval, a
  blocked browser policy, an absent editor, a failing editor CLI and a failed shortcut write.
