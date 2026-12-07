# Air-gapped Glaze desktop setup

Run `Install.cmd` from the extracted release folder as the intended Windows user. Setup targets x64 Windows 10
1809 (build 17763) and later, including Windows 11. It asks about the Zebar bar, graph or compact metrics, bar height,
system-drive indexing, clipboard history, browser tabs, the browser extension (Edge and Chrome, see below) and starting
at sign-in. GlazeWM and GlazeLauncher are the
core of the setup. `Install.cmd -Defaults` enables the bar, local browser tabs and sign-in startup, with indexing and
clipboard history off. Clipboard history, when enabled, is kept on this PC across restarts (text, images and copied
files, up to 1 GB by default; the launcher's Settings › Clipboard page changes that). Setup launches the desktop stack
after installing it.

`Install.cmd -PlanOnly` checks the entire bundle without running installers or editing the machine. For an existing
GlazeWM config, `-ReplaceGlazeConfig` explicitly selects the generated profile and saves the previous YAML next to
it. Existing launcher preferences and bar preferences take precedence over initial wizard choices. On updates,
the installer reads the previous installation's choices and leaves application data in its original locations.
Updates keep an existing GlazeWM config except for one addition: GlazeWM's standard `ignore` window rules that the config
lacks (Zebar, browser picture-in-picture, and PowerToys, Command Palette, Lively and Office popups) are added as one new
rule at the top of `window_rules`. The rest of the file, comments included, stays as it is. `-PlanOnly` lists the rules
it would add. Setup saves the previous YAML as `config.yaml.before-install-<id>-<timestamp>`, reloads GlazeWM and restarts
Zebar. An entry the config already has, in any quoting or style, isn't added again, nor is one covered by a broader entry.

The shared prerequisite installers request UAC elevation. If a prerequisite needs a reboot, restart and rerun
setup. Full bundles use the upstream default installation directories under `Program Files\glzr.io`.
Setup installs into the profile of the account that runs it, so it must run as the user of the desktop it runs on.
Administrator rights are fine. It compares its account with the owner of Explorer in the same session and refuses a
different account, for example one entered in a "Run as administrator" prompt. If setup runs elevated while UAC is on,
it warns that GlazeWM, Zebar and the launcher start with administrator rights until you sign out and back in. With UAC
off, every app runs that way, so there's no warning.
Before starting GlazeWM, setup checks that Windows trusts its Authenticode signature. If the pinned GlazeWM 3.10.1
binary has a trust error, the interactive installer offers to add its verified CA certificates to the machine stores
with administrator approval. With `-Defaults`, setup reports the error and directs you to
`trust\Repair-GlazeTrust.cmd` for the separate approval. During a widget install or update, setup finds Explorer in
the Windows system directory and writes the same path into both widgets' shell permissions and their local
`dist/shell-paths.json`.

## Browser extension (Edge and Chrome)

The GlazeLauncher browser extension (the plugins repository's `browser/`) lists every open tab in the launcher with its URL
and keeps pictures of tabs for the launcher's preview. The wizard offers it for the browsers that are installed (Edge,
Chrome, both, or no; `-Defaults`: no). `-BrowserExtension Edge`, `Chrome`, `Edge,Chrome` or `None` sets the choice on
the command line and changes a saved one. The bundle carries the extension when it was built with `-Include Browser`.

How it gets into the browser depends on the PC, because Chrome and Edge force-install an extension from outside their
stores only on a managed PC (joined to an AD domain or Entra ID, or enrolled in MDM). Policy written by a local
administrator on a workgroup PC isn't enough; the browsers ignore it.

- **Always (no administrator rights):** the extension's folder goes to `%LOCALAPPDATA%\GlazeLauncher\browser\extension`,
  and GlazeBrowserHost is registered as its native messaging host for the user
  (`HKCU\Software\Microsoft\Edge\NativeMessagingHosts\com.glazelauncher.browser`, the same under `Google\Chrome`), with
  the manifest `com.glazelauncher.browser.json` next to the folder. The host is `GlazeBrowserHost.exe` from the launcher
  component, copied to `%LOCALAPPDATA%\GlazeLauncher\browser-host\` (the browser keeps it running, so it must not run from
  the launcher's folder); a running copy is renamed aside and the new one takes its place. The launcher refreshes the
  copy at each start too.
- **Managed PC and setup running as administrator:** the signed package and an update manifest go to
  `%ProgramData%\GlazeLauncher\browser\` (`GlazeLauncher.crx`, `updates.xml`, `file:///` URLs), and an
  `ExtensionInstallForcelist` entry is added under `HKLM\SOFTWARE\Policies\...` (the next free number; other entries
  stay). The browser installs it at its next start. A Group Policy that manages the same list may remove the entry.
  Edge's documentation names AD-joined PCs only, so on an Entra- or MDM-only PC check that it appears.
- **Otherwise:** setup prints the steps: open `edge://extensions` or `chrome://extensions`, switch on Developer mode,
  Load unpacked, pick the folder above. Keep Developer mode on (Chrome turns unpacked extensions off without it); Edge
  asks at each start whether to turn developer-mode extensions off: keep them.
- **Policies that block it** are read and reported (Edge and Chrome, machine and user): `ExtensionInstallBlocklist`
  (`*` or the id, unless allowlisted), `ExtensionSettings` (`*` blocked, the id removed or blocked, `allowed_types`),
  `ExtensionAllowedTypes`, `ExtensionDeveloperModeSettings` and `DeveloperToolsAvailability` (developer mode off),
  `NativeMessagingBlocklist`, and `NativeMessagingUserLevelHosts` (then the host is registered for the PC when setup runs
  as administrator).

`Install.cmd -PlanOnly` shows all of it before installing: whether the PC is joined (domain, Entra ID, MDM), whether setup
runs as administrator, and per installed browser the path (force-install, load unpacked, or blocked and why), plus what it
would write. Updates that carry the extension replace the folder (the browser reloads an unpacked extension at its next
start) or the package (a force-installed one updates from `updates.xml`). `Install.cmd -RemoveBrowserExtension` removes the
host registration, setup's policy entries (as administrator) and the folders, and clears the choice; remove an unpacked
copy in the browser's extensions page. The extension's id is pinned by the public key in its `manifest.json`; the host
accepts only that id.

## Make a release folder on the build PC

From the repository root, build the payloads before creating the bundle:

```powershell
dotnet publish launcher/GlazeLauncher.csproj -c Release -r win-x64 --self-contained true -o installer/out/launcher
cargo build --release --locked --manifest-path supervisor/Cargo.toml
cargo build --release --locked --manifest-path indexer/Cargo.toml
cargo build --release --locked --manifest-path zebar-cpu/Cargo.toml
Push-Location zebar-cpu
npm ci
npm run build
Pop-Location
```

Place these inputs in `installer/out/dependencies`:

| Input | Source |
| --- | --- |
| `standalone-glazewm-v3.10.1-x64.msi` | [GlazeWM standalone Windows release](https://github.com/glzr-io/glazewm/releases/tag/v3.10.1) |
| `zebar-v3.3.1-opt1-x64.msi` | [Zebar Windows release](https://github.com/glzr-io/zebar/releases/tag/v3.3.1) |
| `MicrosoftEdgeWebView2RuntimeInstallerX64.exe` | [WebView2 Evergreen Standalone Installer, x64](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) |
| `vc_redist.x64.exe` | [Visual C++ v14 x64 Redistributable](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) |

Pass the WebView2 **runtime** version and VC++ version of the offline media to the packager. Release 1.0.2 used
WebView2 `158.0.4370.61` and VC++ `14.52.37029.0`. Its ZIP contains the four vendor installers under
`Bundle/payload/<component>/`. To reuse that exact media on another build PC, copy those files to
`installer/out/dependencies` using the names in the table. Check the vendor redistributable terms before
distributing the finished folder.
The builder verifies the two upstream MSI hashes and records SHA-256 for every payload file. Full bundles also
carry the pinned GlazeWM trust certificates in `trust/`. When updating the pinned GlazeWM MSI, verify the new
executable hash, signer and timestamp chain against the CA sources in `trust/README.txt` and update the repair
pins accordingly. Transfer the finished folder using your approved offline media. The manifest checks integrity
against that source.

```powershell
# Set these to the actual versions in the runtime media above.
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.0 -OutputDirectory installer/out/full-1.0.0 `
    -WebViewVersion $webViewRuntimeVersion -VcRuntimeVersion $vcRuntimeVersion
Compress-Archive -Path installer/out/full-1.0.0/* -DestinationPath installer/out/GlazeDesktop-1.0.0-x64.zip
```

## Package an update

The installer and format stay the same. Copy only the completed update to the target, and run its `Install.cmd` or
pass the update's `Bundle` folder to the existing installer with `-BundleDirectory`. Use a new release version for
updated payloads. Run the appropriate build command above before packaging.

```powershell
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.1 -Include Launcher -OutputDirectory installer/out/launcher-1.0.1
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.2 -Include Widgets -CollectorVersion 1.0.0 -OutputDirectory installer/out/widgets-1.0.2
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.3 -Include Widgets,Collector -WithWidgetManifest -OutputDirectory installer/out/widgets-1.0.3
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.8 -Include Launcher,Browser -OutputDirectory installer/out/browser-1.0.8 `
    -BrowserExtension ..\glazelauncher-plugins\browser\extension -ExtensionKey $extensionKeyPem
```

`-Include Browser` (alone, with update components, or with `Full`) packs the extension folder as a CRX3 signed with the
PEM private key in `-ExtensionKey`, after checking that the key's public half is the one `manifest.json` pins and that
the id is the one setup expects. Keep that key outside every repository and back it up: a new key means a new
extension id. The packer is plain PowerShell and .NET (`Bundle.psm1`, `New-ExtensionCrx`), with no browser or store
needed: the zip is written by hand (sorted, stored, fixed dates), so the same folder and key give the same bytes in
Windows PowerShell and PowerShell 7. The bundle's version for the component is the extension's own.

A widget release always ships the complete `dist` directory. Use `-WithWidgetManifest` for changed widget entries,
presets or shell permissions. If the collector version changes, package the widget build tested with that collector
in the same bundle. Version and compatibility checks run before any target files change.

Every bundle carries the installer scripts and `glazewm.yaml`, so an update can also deliver installer fixes. Release
1.0.6 changes only those: the Zebar ignore rule above, and setup accepting administrators who install for their own
desktop (until 1.0.5 it refused any account with an administrator token, which on PCs with UAC off is every
administrator). Its smallest carrier on a 1.0.5 installation is a widget-only update
of the current widgets (`-Include Widgets -CollectorVersion 1.0.5`). The collector alone doesn't work, because the
installed widgets require collector 1.0.5. An index-only update fails where indexing was turned off.

Setup stages its per-user changes, saves replaced files or directories with a `.before-install-<id>-<timestamp>`
suffix, and checks whether the affected apps start. A handled install or startup failure restores the staged
files' previous versions and prints any backup that could not be restored. Vendor MSI/runtime installations are
separate, as are user data written by the applications. If setup loses power during a swap, retain its backups
and staged files for manual recovery.

## Full release 1.0.5

`installer/out/GlazeDesktop-1.0.5-x64.zip` uses the same application payloads as 1.0.4, including the launcher
focus border and workspace actions and Zebar's Processes tabs and matching collector. Setup starts Zebar and
GlazeSupervisor independently of its console, waits for each vendor installer's own exit, and starts GlazeWM
if it is closed during a full upgrade. Setup verifies the local WebView2 runtime before telling Zebar's
MSI to use it.

Extract the ZIP and run `Install.cmd` for a fresh installation or to upgrade an installer-managed profile.
Fresh profiles use the template that disables GlazeWM's own borders so the launcher draws the focus border.
Existing GlazeWM profiles are preserved on upgrade. Use `-ReplaceGlazeConfig` only if you want to install the full
new template with a backup. To keep a customized profile and use the launcher border, disable GlazeWM's own
border effects in that profile.

## Known issue: the Zebar bar moves to the middle of the screen (fixed in 1.0.6)

Up to 1.0.5, the GlazeWM template ignored only GlazeLauncher. Zebar 3.3.1 shows each widget window first and only then
marks it as a tool window, which GlazeWM skips. When GlazeWM 3.10.1 catches the bar in between, which is likelier on a
busy or slow PC at sign-in, it manages the bar. The bar can't be resized, so GlazeWM makes it floating, and
`floating.centered: true` centres it. GlazeWM's own default config has an `ignore` rule for the `zebar` process to prevent this.
[GlazeWM window management](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/commands/window/manage_window.rs),
[Zebar widget windows](https://github.com/glzr-io/zebar/blob/v3.3.1/packages/desktop/src/widget_factory.rs).

The 1.0.6 template has the rule, and any 1.0.6 or later update adds it to an existing config (see above). To fix a PC by
hand, add this line under the `GlazeLauncher` entry in `%USERPROFILE%\.glzr\glazewm\config.yaml`, keeping its indentation:

```yaml
      - window_process: { equals: 'zebar' }
```

Then press Alt+Shift+R to reload the config, and restart Zebar so the bar returns to the top: in Task Manager, end
`zebar.exe`, then run `C:\Program Files\glzr.io\Zebar\zebar.exe`. Restarting GlazeWM (Alt+Shift+E, then start it again)
also works, because its startup commands start Zebar.

## VM acceptance

The Windows 10 baseline media is the English x64 Enterprise LTSC 2019 evaluation ISO, build 17763.107, stored
locally at `installer/out/vm-media/Windows-10-1809-LTSC-2019-eval-x64-en-US.iso`. SHA-256 is
`668FE1AF70C2F7416328AEE3A0BB066B12DC6BBD2576F40F812B95741E18BC3A`.
[Microsoft ISO download](https://software-download.microsoft.com/download/sg/17763.107.101029-1455.rs5_release_svc_refresh_CLIENT_LTSC_EVAL_x64FRE_en-us.iso).

For the 1809 test, create a Generation 2 VM with 4 GiB RAM, two virtual processors and a 64 GiB dynamic disk.
Leave the network adapter disconnected and boot from the Windows ISO. After Windows setup, take a clean checkpoint.
Use **Basic Session** in VMConnect for the 1809 test. Attach
`installer/out/vm-media/GlazeDesktop-1.0.5-Transfer.iso` to the guest's DVD drive. Copy the ZIP to the guest's
disk, extract it to a new folder, and run `Install.cmd` as the same Windows user. On a clean guest, run setup
before starting GlazeWM manually. For an existing installation, setup reads that user's saved state and upgrades
the enabled components. The 1.0.1, 1.0.2 and 1.0.4 transfer ISOs remain available to reproduce earlier tests.

During the 1.0.4 VM upgrade, the user reported that setup did not finish while Zebar was running. The desktop
came up after closing the blocked run and starting GlazeWM manually. The user reported that setup worked on
the 1.0.5 retry in the existing Windows 10 1809 VM. If a startup check times out on another run, capture the
last `Waiting for...` line and the error in that console.

On the disconnected Windows 10 1809 guest (build 17763.107), 1.0.2 brought up GlazeWM, the custom Zebar bar
and GlazeLauncher in Basic Session. The retry used `Install.cmd -ReplaceGlazeConfig` because a GlazeWM YAML
already existed after starting GlazeWM on its own. Setup installs the profile that starts Zebar and the
launcher, and saves the replaced YAML as `config.yaml.before-install-<id>-<timestamp>` next to the new config.
The replacement flag is for profiles where the full installer encounters an existing YAML.

On the existing 1809 test VM, the 1.0.1 installer reached GlazeWM startup and Windows returned
`A referral was returned from the server`. Windows requires a trusted Authenticode signature for GlazeWM's UIAccess
manifest. Microsoft added the binary's GlobalSign signing root to its root program in 2021, after this test media
was built. The 1.0.2 run confirmed the missing trust root and verified the signature after repair.
[Microsoft UIAccess requirements](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-securityoverview).
[Microsoft February 2021 root update](https://learn.microsoft.com/en-us/security/trusted-root/2021/feb2021).

In Enhanced Session, the first 1.0.2 attempt hit GlazeWM's `Failed to get container to focus` error and timed
out waiting for IPC. GlazeWM raises this during initialization after discovering no usable workspace. On Windows,
it skips a monitor if its native properties cannot be read, including when no active monitor device is reported
for that display. The exact Win32 result in Enhanced Session is still unknown.
[GlazeWM 3.10.1 initialization](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/wm_state.rs#L103-L150).

If you see the error in Enhanced Session, dismiss the dialog, switch to Basic Session and retry the same
extracted `Install.cmd`. Setup reuses registered vendor packages at the expected versions. To investigate a
session that still fails, attach `installer/out/vm-media/GlazeWM-Display-Check.iso` and run
`Check-GlazeDisplay.cmd` from the guest DVD drive in the same session. Capture its monitor count, active monitor
device counts and DPI results. The check runs as the desktop user and prints its results locally.
[VMConnect session modes](https://learn.microsoft.com/en-us/windows-server/virtualization/hyper-v/enhanced-session-mode#check-the-session-type).

The standalone `GlazeWM-3.10.1-Trust-Repair.iso` is available for a machine that already has GlazeWM installed
and still needs the missing certificates. For a failed startup, setup restores the previous profile. The
1809 attempt showed a backup of the original Zebar `settings.json` before the swap.

If the DVD reports that its boot loader failed, restart with VMConnect open and press Space as soon as the
`Press any key to boot from CD or DVD` prompt appears. A missed prompt can reach the same boot summary. The
1809 ISO has a verified EFI boot entry and a Microsoft Windows Production PCA 2011 signature. If the DVD
still fails immediately, check the VM's Microsoft Windows Secure Boot template and test with Secure Boot off
on the offline guest to isolate a signing-policy issue.

On both Windows 10 1809 and Windows 11, disconnect the virtual NIC and use a fresh checkpoint. Verify a full bundle
with missing prerequisites, then install it as a desktop user and sign out and back in. Exercise Alt+Space,
workspace keys, Zebar's bar and popup, and indexing if selected. Apply launcher-only and widget-only updates.
Check that profiles, timer and user settings survive and that a failed startup restores the previous release.

## Change log

### 2026-12-07
- **The browser extension in the offline installer** (user request: "the air-gapped installer must also deploy the
  browser extension for both Edge and Chrome"; the user's decision: both paths). Chrome and Edge force-install an
  off-store extension only on a domain-, Entra- or MDM-managed PC (Chromium's policy loader marks such entries
  `[BLOCKED]` elsewhere; Edge documents AD-joined PCs), so setup always installs the unpacked folder and the per-user
  host, force-installs through `ExtensionInstallForcelist` with a local `file:///` update manifest only on a managed PC
  when it runs as administrator, and otherwise prints the Load unpacked steps. It detects and reports the join state
  and the blocking policies, in `-PlanOnly` too. New: `-BrowserExtension`, `-RemoveBrowserExtension`, the wizard
  question (installed browsers only), the `browser` bundle component (optional in full bundles), and a CRX3 packer and
  reader (`New-ExtensionCrx`, `Read-ExtensionCrx`; reproducible bytes, the key checked against the manifest's pin,
  checked against a package made by Edge's own packer). `Setup.psm1`: the policy, plan, manifest and registry functions
  (each registry function takes its root, so tests use a throwaway key). Tests in `Test-Setup.ps1` (Windows PowerShell
  5.1, pass). Checked on this PC: a browser-only bundle built with `New-Bundle.ps1` and `-PlanOnly` (with and without
  `-BrowserExtension Edge,Chrome` through `Install.cmd`, and `-RemoveBrowserExtension -PlanOnly`). Not run for real here;
  the force-install path needs an administrator on a managed PC and is unchecked live.
- **Administrators can run setup for their own desktop.** On the air-gapped PCs, a regular sign-in has a full
  administrator token (UAC off or similar), so 1.0.5's check refused it, and the install worked once the check was removed by
  hand. `Install.ps1` now refuses only an account other than the owner of Explorer in setup's session, because per-user
  files and the startup entry would go to the wrong profile. Elevated with UAC on, it warns that the apps start with
  administrator rights until the next sign-in. The decision is `Get-SetupIdentityDecision` in `Setup.psm1`, with cases in
  `Test-Setup.ps1` (pass). A read-only probe of the Explorer owner lookup on a test PC passed. Part of release 1.0.6;
  checking it on the air-gapped PC is pending.

### 2026-12-06
- **GlazeWM now ignores Zebar's windows** (the user's report from the air-gapped PC: the bar sometimes slid to the middle
  of the screen). `glazewm.yaml` adds GlazeWM 3.10.1's standard ignore entries next to GlazeLauncher: Zebar, browser
  picture-in-picture, and PowerToys, Command Palette, Lively and Office popups. `Setup.psm1`'s `Update-GlazeIgnoreRules`
  adds missing ones to an existing config on updates; `Install.ps1` stages it like other changes (backup and rollback),
  reports it in `-PlanOnly`, reloads GlazeWM and restarts Zebar. New cases in `Test-Setup.ps1` (Windows PowerShell 5.1)
  pass; the patched configs parse as YAML with the rules in place. The cause matches GlazeWM's and Zebar's source; it
  could not be confirmed from logs on the air-gapped PC. Ship it as release 1.0.6; a live update there is pending.

### 2026-12-05
- Updated `Install.ps1` and `Setup.psm1` for 1.0.5. Resident launch avoids inheriting console handles,
  GlazeWM CLI checks have a timeout, and the installer prints the current wait step. The host console-detachment
  fixture and bundle plan passed. The user reported success on the Hyper-V Windows 10 1809 retry. Clean-checkpoint
  installation, component-only upgrades, and Windows 11 acceptance remain pending.
- Created the 1.0.4 VM transfer ISO and verified that the SHA-256 of its embedded ZIP matches the release ZIP.
  The 1.0.2 to 1.0.4 upgrade plan passed on the host. A live upgrade inside the VM is pending.
- Built the full 1.0.4 ZIP from source through `031561e`. The update bundles the new launcher and GlazeWM
  template with the matching Zebar widgets and collector. The offline vendor installers are the same as 1.0.2.
  Offline guest acceptance is pending.
- The GlazeWM template (`glazewm.yaml`) now has a `window_effects` section with GlazeWM's own borders off: GlazeLauncher
  draws the focused-window border itself on Windows 10 and 11 (see `docs/launcher.md`, Focus border). The generated
  config contains it; `Test-Setup.ps1` passes. Existing installs get the new template only with `-ReplaceGlazeConfig`.

- Documented how to assemble the full ZIP and reuse the same four vendor installers on another build PC.
- Recorded the 1809 guest successfully running GlazeWM, the custom Zebar bar and GlazeLauncher in Basic
  Session after a retry with `-ReplaceGlazeConfig`. Clean-checkpoint installation, sign-in startup,
  feature checks and component upgrades on 1809 are pending, along with Windows 11 acceptance.
- The 1809 guest's full 1.0.2 run confirmed the certificate repair. GlazeWM then failed during monitor and
  workspace initialization in Enhanced Session. Added the read-only display check in `diagnostics/`, built a
  small transfer ISO, and added the check to the installer startup failure output. The check ran on the host.
- Added a GlazeWM 3.10.1 trust preflight and offline repair in `Install.ps1`, `New-Bundle.ps1` and `trust/`.
  Built full 1.0.2 and the standalone repair ISO. Repair media and certificate integrity checks passed,
  including rejection of an altered certificate.
- Prepared a verified read-only transfer ISO for the 1.0.1 bundle. Hyper-V denied this session's VM inventory
  request outside the sandbox. The user later created the guest and completed Windows setup.
- Downloaded the Microsoft Windows 10 1809 x64 evaluation ISO. Checked its size, archived checksum, and x64
  evaluation and EFI boot files. Windows 11 media and guest verification are pending.
- Setup now configures Explorer for Storage and Network using the target's Windows directory. Packed a revised
  1.0.1 full bundle and added an installer test for a Windows directory with spaces on drive D.
- Added the Windows PowerShell 5.1 setup wizard, local bundle builder, config template, and swap and rollback tests.
  Built the x64 1.0.0 full bundle with GlazeWM 3.10.1, Zebar 3.3.1, WebView2 158.0.4370.61 and VC++ 14.52.37029.0.
  Verified the manifest and component updates in plan mode. Full installation and upgrades on both VM builds are pending.
