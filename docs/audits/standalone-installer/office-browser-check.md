# Office Claude handoff · Chrome and Edge

**Can the office deploy GlazeLauncher's browser extension offline without anyone enabling Developer
mode or clicking Load unpacked? Can it update the same extension later?** Answer separately for
each browser. Using Developer mode previously tells us how it was installed that time.

## Wizard test ZIP · 2026-12-20

Use [GitHub Releases · v1.0.9-setup-test-5](https://github.com/mihaelfi/glazewm-additions/releases/tag/v1.0.9-setup-test-5) for the office transfer.
Download `GlazeDesktop-1.0.9-setup-test-5-final-x64.zip`, `SHA256SUMS.txt` and `SOURCE-NOTICES.txt`
from **Assets**. Follow the [transfer and verification steps](../../../installer/README.md#transfer-the-installer-through-github-releases).
Test 5 ZIP SHA-256 is `2161D525562D433E408166FE8659D2140C4930BDC9C7F6FB20359B5F787B111B`.
Use these instructions in place of the earlier transfer example inside the ZIP.
Verify the copy on the offline machine before opening `GUI Installer.exe` in a disposable lab VM.
The package contains both browser installation options. If automatic installation does not take
effect, check the profile and policy first. Where permitted, use the [manual installation steps](../../../installer/README.md#browser-extension-edge-and-chrome).
The signed CRX and matching unpacked files are in `Bundle/payload/browser/`. Both GitHub repositories
carry the source changes on `main`. Skip the earlier source patches when using those revisions.

## Decision and transfer · 2026-12-19

We rotated the signing key. Both browsers use the same 0.3.0 extension.

| Item | Value |
|---|---|
| New ID for registration and IT approval | `lhenimkiipbjidggiclmannedelekbgd` |
| Retired 0.2.0 ID | `dbefjjpmfkaeoiojfjhlkgnhanbaijke` |
| SHA-256 of this 0.3.0 `GlazeLauncher.crx` | `FEBE530ED4AA0170FB51CB42D4715C1CAD127EDA6A3833EED8810A16B8B77E77` |

The home build PC signs releases. Keep the PEM and recovery copy private. Never send a private key in
chat, Git, a ZIP or installation media. Send source changes back for signing whenever extension
files change. Do not generate another key. The old ID cannot receive this as an in-place update.

The separate browser-only transfer ZIP is for development and approval. It includes this checklist, `GlazeLauncher.crx`,
the exact `extension` folder and two source patches. Verify the transfer against a trusted checksum.
Check both repositories before applying patches. Skip changes already present. If needed, use
`git apply --check` before `git apply` from each matching root. `installer.patch` targets
desktop base `45b2791` and `plugins.patch` targets plugins base `5559819`. Preserve any office changes.
Use an isolated checkout for the review, especially if existing profiles load directly from source.

## First pass · read only

1. Confirm the new ID matches the public key in the updated manifest, `Register-Host.ps1` and
   `Plugins.psm1`. Check the CRX hash above. Report any mismatch and stop before installation.
2. Record installed Chrome and Edge versions, which profile is being tested (work or personal),
   and the extension's current ID, version and installation source. Check AD domain membership,
   Entra join, generic MDM and Chrome Enterprise Core enrollment separately. Report yes/no/unknown.
3. In the relevant profile inspect `chrome://policy` or `edge://policy`. Check the effective source,
   status and any errors for `ExtensionInstallForcelist`, `ExtensionSettings`, installation allow/block
   lists, extension developer mode and native messaging restrictions. Check whether
   `com.glazelauncher.browser` is allowed and whether a per-user registration is accepted.
   Report only the relevant conclusions. Omit full policy dumps, tenant names, profile identifiers
   and internal URLs.
4. Ask IT whether the **new** ID and the offline deployment source are permitted, whether policy must be
   delivered centrally, and whether an approved update location exists. Do not change office policy,
   switch on Developer mode, remove the current extension or install anything for this check.

| Return one row per browser | Current source and version | Silent install eligibility and evidence | Native host allowed | Update path | Remaining question for IT |
|---|---|---|---|---|---|
| Chrome | | | | | |
| Edge | | | | | |

## Interpret the evidence

- [Edge on Windows](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/ExtensionInstallForcelist)
  limits off-store force installation to AD domain-joined instances. Entra alone is insufficient evidence.
- [Chrome's policy definition](https://github.com/chromium/chromium/blob/main/components/policy/resources/templates/policy_definitions/Extensions/ExtensionInstallForcelist.yaml)
  lists AD, Entra join and Chrome Enterprise Core. [Google's Windows guide](https://support.google.com/chrome/a/answer/7532015?hl=en)
  describes AD. Check the actual browser version, enrollment and policy status. Generic MDM alone
  does not establish eligibility.
- [Setup](../../../installer/Plugins.psm1) now treats elevated AD join as a candidate for both,
  Entra alone for Chrome only, and generic MDM alone for neither. Enterprise Core-only devices
  require separate verification. Record **already connected**, **policy candidate**,
  **manual setup permitted**, **blocked** or **unknown / needs IT**.
- The [installer](../../../installer/Install.ps1) points the force list at a local XML file.
  The initial policy URL does not guarantee future updates. The current extension manifest has
  no `update_url`. Check for an effective IT-managed override and test a later version.
  Keep the signed CRX, its unpacked counterpart and the native host's allowed origin consistent.

## Separate validation after IT approval

Use a disposable managed test device or profile that represents the office. Start with no copy of
the extension and Developer mode off. Verify an approved signed package installs without browser
clicks, remains enabled after restart, connects to the native host and activates a harmless test tab.
Use a second, higher version signed by the same identity. Verify the browser actually advances
offline, retains the ID and reconnects. Report first install and update independently. Confirm
the procedure for an existing unpacked profile before migrating anyone.

## Rebuild and verify without the PEM

From the desktop repository root, set `$transfer` to the extracted handoff and `$plugins` to the
updated plugins checkout. Use a fresh output directory. This builds a test component for an
existing installation. The 1.0.9 label is local test data. Do not release it.

```powershell
$crx = Join-Path $transfer 'GlazeLauncher.crx'
Get-FileHash -LiteralPath $crx -Algorithm SHA256
Push-Location (Join-Path $plugins 'browser')
try { npm test } finally { Pop-Location }
powershell -NoProfile -File .\installer\Test-Setup.ps1
.\installer\New-Bundle.ps1 -Include Browser -ReleaseVersion 1.0.9 `
    -PluginsRepository $plugins -SignedBrowserCrx $crx -OutputDirectory installer/out/office-check
& '.\installer\out\office-check\CLI Installer.cmd' -PlanOnly -BrowserExtension Chrome,Edge
```

Only proceed after successful checks. If the checkout differs, compare it to the transferred
folder byte for byte. Use `-BrowserExtension (Join-Path $transfer 'extension')` to package the
exact signed files. Full builds accept `-SignedBrowserCrx` in place of `-ExtensionKey`.
At home, isolated Chrome for Testing and Edge profiles each added a tab to the running launcher.
That verified the unpacked extension and native host. Managed deployment
and updates still need the tests above.

## Approved migration of existing profiles

1. Record options, capture exclusions and the old extension path. Keep a copy of the old
   folder and host manifest. Coordinate the switch across profiles sharing one native host.
2. For unpacked installs disable the old copy. Install the new browser component using approved
   media or run the updated `browser/Register-Host.ps1` for the selected browser on a manual
   setup. Use **Load unpacked** with the new folder. For managed copies, have IT migrate
   policy and allowed IDs. Leave organization-managed entries to IT.
3. Verify ID and settings in every profile. Restore any exclusions before using sensitive tabs.
   Find and switch to a harmless tab with `^` and plain search. Repeat after restart. Remove
   disabled old copies only after success. For rollback, restore the old host and folder
   together, then re-enable the old extension. Report results by browser.
