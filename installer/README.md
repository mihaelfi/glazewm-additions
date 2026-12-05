# Air-gapped Glaze desktop setup

Run `Install.cmd` from the extracted release folder as the intended Windows user. Setup targets x64 Windows 10
1809 (build 17763) and later, including Windows 11. It asks about the Zebar bar, graph or compact metrics, bar height,
system-drive indexing, clipboard history, browser tabs and starting at sign-in. GlazeWM and GlazeLauncher are the
core of the setup. `Install.cmd -Defaults` enables the bar, local browser tabs and sign-in startup, with indexing and
clipboard history off. Setup launches the desktop stack after installing it.

`Install.cmd -PlanOnly` checks the entire bundle without running installers or editing the machine. For an existing
GlazeWM config, `-ReplaceGlazeConfig` explicitly selects the generated profile and saves the previous YAML next to
it. Existing launcher preferences and bar preferences take precedence over initial wizard choices. On updates,
the installer reads the previous installation's choices and leaves application data in its original locations.

The shared prerequisite installers request UAC elevation. If a prerequisite needs a reboot, restart and rerun
setup. Full bundles use the upstream default installation directories under `Program Files\glzr.io`.
Before starting GlazeWM, setup checks that Windows trusts its Authenticode signature. If the pinned GlazeWM 3.10.1
binary has a trust error, the interactive installer offers to add its verified CA certificates to the machine stores
with administrator approval. With `-Defaults`, setup reports the error and directs you to
`trust\Repair-GlazeTrust.cmd` for the separate approval. During a widget install or update, setup finds Explorer in
the Windows system directory and writes the same path into both widgets' shell permissions and their local
`dist/shell-paths.json`.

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
```

A widget release always ships the complete `dist` directory. Use `-WithWidgetManifest` for changed widget entries,
presets or shell permissions. If the collector version changes, package the widget build tested with that collector
in the same bundle. Version and compatibility checks run before any target files change.

Setup stages its per-user changes, saves replaced files or directories with a `.before-install-<id>-<timestamp>`
suffix, and checks whether the affected apps start. A handled install or startup failure restores the staged
files' previous versions and prints any backup that could not be restored. Vendor MSI/runtime installations are
separate, as are user data written by the applications. If setup loses power during a swap, retain its backups
and staged files for manual recovery.

## VM acceptance

The Windows 10 baseline media is the English x64 Enterprise LTSC 2019 evaluation ISO, build 17763.107, stored
locally at `installer/out/vm-media/Windows-10-1809-LTSC-2019-eval-x64-en-US.iso`. SHA-256 is
`668FE1AF70C2F7416328AEE3A0BB066B12DC6BBD2576F40F812B95741E18BC3A`.
[Microsoft ISO download](https://software-download.microsoft.com/download/sg/17763.107.101029-1455.rs5_release_svc_refresh_CLIENT_LTSC_EVAL_x64FRE_en-us.iso).

For the 1809 test, create a Generation 2 VM with 4 GiB RAM, two virtual processors and a 64 GiB dynamic disk.
Leave the network adapter disconnected and boot from the Windows ISO. After Windows setup, take a clean checkpoint.
Use **Basic Session** in VMConnect for the 1809 test. For a fresh run attach
`installer/out/vm-media/GlazeDesktop-1.0.2-Transfer.iso`, copy the ZIP to the guest, extract it, and run
`Install.cmd` before starting GlazeWM manually. The existing
`installer/out/vm-media/GlazeDesktop-1.0.1-Transfer.iso` carries the original 1.0.1 ZIP.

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

### 2026-12-05
- The GlazeWM template (`glazewm.yaml`) now has a `window_effects` section with GlazeWM's own borders off: GlazeLauncher
  draws the focused-window border itself on Windows 10 and 11 (see `docs/launcher.md`, Focus border). The generated
  config contains it; `Test-Setup.ps1` passes. Existing installs get it only with `-ReplaceGlazeConfig`. Not in a bundle yet.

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
