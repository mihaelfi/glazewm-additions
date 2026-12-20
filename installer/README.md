# Air-gapped Glaze desktop setup

One self-contained folder installs the whole Glaze desktop on an offline PC, including all its prerequisites:
- GlazeWM
- the Zebar bar and its collector
- GlazeLauncher with its supervisor
- GlazeIndex
- the launcher's optional browser extension for Edge and Chrome. Install the browsers separately.

Setup targets x64 Windows 10 1809 (build 17763) and later, including Windows 11. It installs for the Windows account that
runs it, and the same folder updates, reconfigures and removes the installation.

See the [standalone installer audit](../docs/audits/standalone-installer/README.md) in the source
repository for release checks and the graphical wizard design.
Run **`GUI Installer.exe`** for the graphical wizard or **`CLI Installer.cmd`** for the console. The older GitHub wizard prerelease uses `Setup.cmd` and `Install.cmd`.

The two launchers are in the extracted folder beside `Tools` and `Bundle`. Keep them together.
The GUI launcher starts Windows PowerShell without a console. For a read-only console plan in
PowerShell, use `& '.\CLI Installer.cmd' -PlanOnly`. The equivalent automation entry point is
`Tools\Install.cmd`. Build the GUI launcher with the x64 .NET Framework C# compiler on Windows.
The full desktop passed a clean offline install, reboot, normal-user reinstall and removal
on the 1809 evaluation VM. Production rollout still needs licensed acceptance and upgrade tests.

## Quick start

1. Download the full installer ZIP, checksum and notices from [GitHub Releases](https://github.com/mihaelfi/glazewm-additions/releases).
   Follow the [office transfer steps](#transfer-the-installer-through-github-releases) for the selected version.
2. Verify the ZIP before and after copying it to the offline PC.
3. Extract to a new folder. Run **`GUI Installer.exe`** as the signed-in desktop user. Approve any required vendor
   installers with the same account. See [Accounts and rights](#accounts-and-rights).
4. Save your work and close other windows. Check this PC, choose features and review.
   Hover over a warning or error for details. Focus or toggle a feature to see a local example.
   **Recommended**, **Yes to all**, **No to all** and **Undo** change available optional features.
   Review clipboard storage, indexing and browser access before applying. Trust repair, existing
   files, removal and potential loss of history each require separate decisions.
   Select a visited step in the sidebar to return without losing feature choices. Returning to
   Review recalculates the plan. Setup locks navigation while it is working. On This PC, green checks
   mark ready items, amber triangles mark items needing attention and red crosses mark errors.
5. Complete **Extensions** if it appears. On a fresh installation, browser windows keep the usual
   Windows layout. After enabling each extension, return to **Finish**. Choose sign-in startup and
   whether to start GlazeWM now. Close any remaining browser windows before starting tiling.
   You can start GlazeWM later from Start. Test Alt+Space and browser tab switching after it starts.
   Run `GUI Installer.exe` again to update, change options or remove a managed installation.

Both entry points use `Tools\Install.ps1`. The wizard runs with Windows PowerShell 5.1 and WPF before
WebView2 is available. To try the wizard without allowing installation, run
`powershell -NoProfile -STA -ExecutionPolicy Bypass -File .\Tools\Wizard.ps1 -Preview` in the extracted folder.
Planning and diagnostics preserve download marks. Apply clears marks only on selected verified payloads.

Before a planned launcher restart or full removal, setup checks clipboard preferences on disk, even when the launcher is stopped.
Session-only history, disabling history or unreadable settings trigger a warning. Enter postpones the operation.
`-PlanOnly` prints the warning without asking. With `-Defaults` or `-Force`, setup stops unless the operator explicitly
accepts the risk with `-AllowClipboardLoss`. Setup never changes retention to avoid the warning. A manual restart
outside setup still needs a separate retention check.

## What setup asks

| Question | `-Defaults` | Notes |
| --- | --- | --- |
| The Zebar status bar, then its metric style (graph or compact) and height | on, graph, 38 px | The bar's own Settings change style and height later |
| Index files on the system drive | off | GlazeIndex is always installed. This turns on indexing of the system drive and starting GlazeIndex with the launcher. Other drives are turned on in the launcher's Settings › File index |
| Clipboard history | off | Kept on this PC across restarts (text, images, copied files, up to 1 GB by default; Settings › Clipboard) |
| Local browser tabs in search | on | |
| The browser extension | no | Asked only for installed browsers: Edge, Chrome or both ([details](#browser-extension-edge-and-chrome)) |
| Start GlazeWM at sign-in | on | The wizard asks on Finish. Sign-in defaults to Yes for a new desktop. Start now requires a separate choice. |

The graphical wizard recommends a bar for the primary screen at the current Windows scale.
At 1280 logical pixels wide or less, or 800 high or less, it suggests Compact at 34 px.
At 2560 by 1440 or larger it suggests Graph at 42 px. Other screens get Graph at 38 px.
You can change either choice now or later in Zebar settings. Existing appearance settings take
precedence. **Recommended** reapplies the suggestion for a new bar. Console defaults stay fixed.

If setup reports a GlazeIndex startup failure, check `%LOCALAPPDATA%\GlazeIndex\index.log`.
After a successful rollback, retry with the updated bundle. Setup waits for a successful
`--status` before enabling the drive. An isolated failed executable matching the rollback
journal is preserved without an adoption prompt. Other program files still require review.
An empty drive list from a rolled-back first installation can be retried with indexing selected.
Existing drive choices are preserved.

Setup reads live launcher preferences and only writes changed providers. Existing bar appearance
stays under Zebar's control. The initial selection on a managed PC reflects its existing choices.

## Switches

| Switch | What it does |
| --- | --- |
| `-Defaults` | No questions: the defaults above. Setup reports a GlazeWM trust error instead of offering the repair |
| `-PlanOnly` | Noninteractive readiness check for this PC. Pass choices with `-OptionsFile` |
| `-PackageOnly` | Verify the offline package independently of the installation record |
| `-Json` | Print a versioned structured result and use noninteractive defaults. Combine with `-PlanOnly` to prevent applying |
| `-OptionsFile path.json` | A UTF-8 object, e.g. `{"index":true,"zebar":false}`. Add `-Reconfigure` for existing installations |
| `-AdoptExisting` | Accept management and future removal of existing program files on first installation |
| `-AllowClipboardLoss` | Explicitly accept losing history when warned |
| `-ApproveTrustRepair` | Permit the pinned GlazeWM certificate repair if required. Windows may request elevation |
| `-Reconfigure` | Asks the wizard's questions again on an installed PC, with the saved answers as defaults, and applies the changes ([details](#changing-the-choices-later)) |
| `-BrowserExtension Edge`, `Chrome`, `Edge,Chrome`, `None` | Sets the browser extension choice; `None` removes it |
| `-VsCodeExtension Yes` / `No` | Only for a separate experimental VS Code bundle |
| `-ReplaceGlazeConfig` | Full bundles: installs the generated GlazeWM config over an existing one (saved next to it as `config.yaml.before-install-<id>-<timestamp>`) |
| `-StartupTimeout <seconds>` | How long setup waits for each app to start (default 60). An app that still runs at the limit gets the same time again; one that exits fails at once |
| `-BundleDirectory <folder>` | Uses another bundle's `Bundle` folder with this installer |
| `-Uninstall [-Component …] [-RemoveUserData] [-RemoveVendorApps] [-Force]` | Removes the installation or parts of it ([details](#uninstall)). `Tools\Uninstall.cmd` is the same as `Tools\Install.cmd -Uninstall` |
| `-RemoveBrowserExtension` | The same as `-Uninstall -Component Browser -Force` |

For automation use the JSON `status` with the process exit code. Ready, package-only, complete and
removed return 0. Failed returns 1, blocked 2, needs-input 3, partial 4, policy restriction 5,
cancelled 6, restored 7 and reboot-needed 3010. Shell startup failures may precede a JSON result.
Manual browser steps and post-install failures require attention even if the desktop starts.

## What a full bundle contains

| Component | Contents | Installed to | Updated by |
| --- | --- | --- | --- |
| `vcredist`, `webview2` | Microsoft's VC++ v14 x64 redistributable and WebView2 Evergreen runtime installers | the system | full bundles |
| `glazewm`, `zebar` | GlazeWM 3.10.1 and Zebar 3.3.1 MSIs (hashes pinned) | `Program Files\glzr.io` | full bundles |
| `launcher` | GlazeLauncher (self-contained .NET), GlazeSupervisor, GlazeBrowserHost | `%USERPROFILE%\.glzr\launcher` | `-Include Launcher` |
| `index` | GlazeIndex | `%LOCALAPPDATA%\Programs\GlazeIndex` | `-Include Index` |
| `collector`, `widgets` | The Zebar widget pack and its collector | `%USERPROFILE%\.glzr\zebar\cpu-activity` | `-Include Collector`, `-Include Widgets` |
| `browser` | The browser extension folder and its signed CRX | `%LOCALAPPDATA%\GlazeLauncher\browser` | `-Include Browser` |
| `vscode` | Experimental VS Code extension, excluded from Full (`glazelauncher.vsix`) | VS Code's extensions folder (through `code --install-extension`) | `-Include VsCode` |
| `Tools\glazewm.yaml` | The GlazeWM config template | `%USERPROFILE%\.glzr\glazewm\config.yaml` (new installs) | every bundle carries it |
| `Tools\trust\`, `Tools\diagnostics\` | GlazeWM's pinned CA certificates and their repair; a display check, an installation check and the smoke check | stays in the folder | full bundles |

`Bundle\bundle.json` lists every payload file with its SHA-256, each component's version, and where the bundle was
built from: the commits of this repository and of the plugins repository, whether either had uncommitted changes, and
the version the programs report (the launcher's). Setup checks all of it before changing anything and prints the
commits. It refuses a downgrade and a component that doesn't match the installed ones.

Setup records the installation in `%LOCALAPPDATA%\GlazeDesktop\installation.json`: the answers, the component versions
and their commits.

## Updates

Run the update's `Tools\Install.cmd`, or pass the update's `Bundle` folder to the installed setup with `-BundleDirectory`. A
component update needs a full installation first.

- Updates keep an existing GlazeWM config except for three changes. GlazeWM's standard `ignore` window rules that the
  config lacks (Zebar, browser picture-in-picture, and PowerToys, Command Palette, Lively and Office popups) are added as
  one new rule at the top of `window_rules`. The rest of the file, comments included, stays as it is. An entry the config
  already has, in any quoting or style, isn't added again, nor is one covered by a broader entry. And when the update
  installs the launcher component, Alt+Space's `shell-exec …/.glzr/launcher/GlazeLauncher.exe --ensure` (a whole
  launcher start on every press) becomes `GlazeSupervisor.exe --ensure` from the same folder, which only checks that the
  launcher runs (since 2026-12-15; `Set-GlazeEnsureCommand`: only that exe name, only for the installed launcher folder,
  not without the launcher component, because an older supervisor doesn't know `--ensure`). The old template's (and
  GlazeWM's default) Alt+Enter binding, `- commands: ['shell-exec cmd']` with `bindings: ['alt+enter']`, is commented out
  with the template's note, so Alt+Enter goes back to apps (since 2026-12-20, on every update; `Set-GlazeAltEnterCommand`:
  only those exact two lines, any indentation; another command, key or quoting is the user's and stays). `-PlanOnly` lists the
  rules it would add and says when it would move the Alt+Space line or comment out Alt+Enter. Setup saves the previous YAML as
  `config.yaml.before-install-<id>-<timestamp>`, reloads GlazeWM
  and restarts Zebar. Its `workspaces` stay as they are too: setup only ever writes the `&groupN_monitor` anchors in a
  config it generates, and the launcher also keeps a hand-made config with a `bind_to_monitor` number on each workspace
  in step with the monitors (`docs/launcher.md`, Workspace manager).
- The full wizard defers a new or inactive desktop until **Finish**. If indexing was selected,
  GlazeIndex runs briefly to configure the drive, then stops. Closing before confirmation keeps
  startup unchanged (off on a clean install). A running desktop on a routine update stays active.
  The console and component installers retain their immediate startup checks.
- Setup stages its per-user changes, saves replaced files and folders with a `.before-install-<id>-<timestamp>` suffix,
  and checks the apps started during the swap. Failure during the swap restores previous versions and prints any
  backup it could not restore. The vendor installers and the apps' own user data are outside this. If the PC loses power
  during a swap, keep the backups and staged files for manual recovery.
- After the swap, setup registers browser integrations. Only successful installation or pending
  browser steps lead to startup choices. Setup saves the sign-in entry at confirmation and hides
  the wizard before starting GlazeWM. If startup fails, setup reopens with details. Failures
  after the swap leave installed files in place for repair.
- **Start menu shortcut** (since 2026-12-16): every run that leaves a launcher installed (first install, update,
  `-Reconfigure`) writes `GlazeLauncher.lnk` in the user's Start menu (`%APPDATA%\Microsoft\Windows\Start
  Menu\Programs`, no administrator rights), so Windows Search finds "GlazeLauncher". It runs `GlazeSupervisor.exe --open`
  from the launcher folder, which opens the launcher and, when it isn't running, starts it under the supervisor first
  (docs/launcher.md, Is it running?). The icon is the launcher's. `-PlanOnly` says whether it would create or update it;
  a failure only warns. Uninstalling everything removes it.
- A widget release always ships the complete `dist`. Widgets and the collector must match: package the widget build
  tested with that collector in the same bundle.
- Every bundle carries the installer scripts and `glazewm.yaml`, so an update also delivers installer fixes.

### Changing the choices later

`Tools\Install.cmd -Reconfigure` asks the wizard's questions again, with the current answers as defaults, and applies the
changes:
- **Indexing:** turns the launcher's file search and GlazeIndex's start with the launcher on or off. Turning it on also
  indexes the system drive.
- **Clipboard history and browser tabs:** changes the launcher's settings.
- **Browser extensions** can be added or removed. Existing experimental VS Code integrations stay unchanged in a full update.
- **Sign-in:** adds or removes the sign-in entry.
- **The bar:** turning it on installs Zebar, the widgets and the collector, so run it from a full bundle. Setup adds
  Zebar to its startup list and its start and stop commands to the GlazeWM config. Turning it off removes those entries;
  the files stay (`-Uninstall -Component Bar` removes them). The setup-managed top gap changes between
  20 px and the bar height plus 16 px. Custom and untracked gaps stay as they are.

## Uninstall

`Tools\Uninstall.cmd` (or `Tools\Install.cmd -Uninstall`) lists what it will remove and what it keeps, and asks before removing
anything (`-Force` skips the question; `-PlanOnly` only lists). It requires a valid installation record
for this user. Only recorded components are eligible. Without `-Component` it
removes everything:

| Part | `-Component` | Removes |
| --- | --- | --- |
| Sign-in entry | `Startup` | The `GlazeDesktop` value under `HKCU\...\Run` |
| Browser extension | `Browser` | The host registration (HKCU; HKLM and setup's force-install entries as administrator), `%LOCALAPPDATA%\GlazeLauncher\browser` and `browser-host` |
| VS Code extension | `VsCode` | `mihaelfi.glazelauncher`, through VS Code's command line |
| The bar | `Bar` | Zebar's startup entry for the pack, the bar's GlazeWM commands (backed up), the pack's `dist`, `zpack.json` and collector |
| GlazeIndex | `Index` | `%LOCALAPPDATA%\Programs\GlazeIndex` |
| Everything | (default, or `All`) | All of the above, the launcher (`%USERPROFILE%\.glzr\launcher`), its Start menu shortcut and setup's record. The GlazeWM config is moved to `config.yaml.before-uninstall-<id>`, so GlazeWM writes its default config at its next start |

User data stays unless `-RemoveUserData` is given:
- `%LOCALAPPDATA%\GlazeLauncher`: settings, usage, clipboard history, logs and plugins.
- `%LOCALAPPDATA%\GlazeIndex`: settings, the index snapshots and the log.
- The bar's `settings.json` and `timer.json`.

With full removal, `-RemoveVendorApps` removes only GlazeWM and Zebar MSI products matching the
product codes setup recorded when installing them. Pre-existing apps and untracked legacy MSI
installations stay. Windows asks for administrator
approval. The shared WebView2 and VC++ runtimes stay. An unpacked browser extension is removed in the browser's
extensions page. Without `-RemoveVendorApps`, GlazeWM keeps running until you sign out or press Alt+Shift+E.

## Browser extension (Edge and Chrome)

### Illustrated guides in the wizard

On **Features**, choose the Chrome or Edge extension independently of local tab search.
Features explains which browsers require manual loading. The **Extensions** stage appears
after core installation for selected manual browsers. Choose the browser guide or **Copy path**.
Setup uses the actual installed directory and checks for `manifest.json` before copying.
Automatic deployments ask you to verify after restart. Blocked browsers show a reason.
Reopen Extensions from Finish or run `GUI Installer.exe` and choose **This PC → Open installed extension guides**
on a managed installation. This checks the installed extension ID and does not apply an update.
The command-line result remains `partial` when browser-side work is pending.

Use **Play** for a 25-second walkthrough or step through the illustrations with **Next** and
**Back**. Copy the extensions page address and installed folder path with the buttons below the
illustration. Check that the extension is enabled in each intended profile and try a tab search.
The guide runs locally with WPF, respects the Windows animation preference and makes no browser
or policy changes. The original GitHub `v1.0.9-wizard-test` ZIP contains the written steps only.

### Installation and migration

The GlazeLauncher browser extension (the plugins repository's `browser/`) lists every open tab in the launcher with its
URL, and keeps pictures of tabs for the launcher's preview. The wizard offers it for the installed browsers.

**Migration to 0.3.0** uses extension ID `lhenimkiipbjidggiclmannedelekbgd` in both browsers.
For each unpacked profile, record the previous options and retain the old folder for rollback.
Disable the old copy, update the host registration and load the new folder. Check the ID,
restore the options and test tab search and switching before removing the old copy. A managed
profile needs the new ID approved. An update without a browser component leaves an older ID's
host registration in place.

Signing a CRX establishes the extension identity. Silent installation also requires an applicable browser
policy. For our off-store Windows package, [Edge's force-install policy](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/ExtensionInstallForcelist)
specifies Active Directory domain membership. The [Chromium policy definition for Chrome](https://github.com/chromium/chromium/blob/main/components/policy/resources/templates/policy_definitions/Extensions/ExtensionInstallForcelist.yaml)
lists Active Directory, Entra join or Chrome Enterprise Core enrollment. Generic MDM enrollment alone
does not confirm either path. Check the effective browser policy in the target profile. See the
[office verification handoff](../docs/audits/standalone-installer/office-browser-check.md) in the source repository.

- **Always (no administrator rights):**
  - The extension's folder goes to `%LOCALAPPDATA%\GlazeLauncher\browser\extension`.
  - GlazeBrowserHost is registered as its native messaging host for the user, under
    `HKCU\Software\Microsoft\Edge\NativeMessagingHosts\com.glazelauncher.browser` (the same under `Google\Chrome`). The
    manifest `com.glazelauncher.browser.json` sits next to the extension folder.
  - The host is `GlazeBrowserHost.exe` from the launcher component, copied to `%LOCALAPPDATA%\GlazeLauncher\browser-host\`.
    The browser keeps the host running, so it must not run from the launcher's folder. Setup copies it after the files
    are swapped and before the launcher starts. A running copy is renamed aside and the new one takes its place, and the
    launcher refreshes the copy at each start too. Setup rewrites the manifest on registration, so one from an older setup
    that still names GlazeLauncher.exe moves to the copy. Uninstalling the browser extension removes the copy (one a
    browser still runs is reported; close the browser and delete it).
- **When setup predicts policy installation:** elevated setup considers AD join for both browsers
  and Entra join for Chrome. Setup cannot infer Chrome Enterprise Core enrollment from generic MDM.
  Check central policy with IT on those machines.
  - The signed package and an update manifest go to `%ProgramData%\GlazeLauncher\browser\` (`GlazeLauncher.crx` and
    `updates.xml`, with `file:///` URLs).
  - An `ExtensionInstallForcelist` entry is added under `HKLM\SOFTWARE\Policies\...`, reusing the previous ID’s slot for the same
    local update URL when possible. Other entries stay. Verify that the browser accepts the policy, installs the expected ID and connects
    to the host. Central policy may supersede local entries.
- **Manual setup in each profile.** Select the browser integration in the wizard first so the
  native host is registered. If setup predicts manual installation, it prints the steps below.
  If policy deployment fails after setup, restart the browser and check its extensions page.
  Setup cannot automatically switch to Developer mode. Only use these steps if the extension
  is absent and office policy permits unpacked extensions. Ask IT about managed or blocked installs.

  1. Open `edge://extensions` or `chrome://extensions`.
  2. Switch on Developer mode.
  3. Choose **Load unpacked** and pick `%LOCALAPPDATA%\GlazeLauncher\browser\extension`.
  4. Verify the ID above. Open a test tab, press Alt+Space, type `^` followed by part of its
     title and confirm the launcher can switch to that tab.

  Keep Developer mode on; Chrome turns unpacked extensions off without it. Edge asks at each start whether to turn
  developer-mode extensions off: keep them.
- **Policies that block it** are read and reported, for Edge and Chrome, machine and user:
  - `ExtensionInstallBlocklist` (`*` or the id, unless allowlisted)
  - `ExtensionSettings` (`*` blocked, the id removed or blocked, `allowed_types`)
  - `ExtensionAllowedTypes`
  - `ExtensionDeveloperModeSettings` and `DeveloperToolsAvailability` (developer mode off)
  - `NativeMessagingBlocklist`
  - `NativeMessagingUserLevelHosts` (when setup runs as administrator, the host is then registered for the PC)

`-PlanOnly` shows all of this before installing:
- whether the PC is joined (domain, Entra ID, MDM)
- whether setup runs as administrator
- for each installed browser, a predicted path (force-install, load unpacked, or blocked and why), plus what setup would write.
  The preview cannot confirm that the browser will apply the policy.

Updates that carry the extension replace the folder, and the browser reloads an unpacked extension at its next start. A
policy-installed extension needs a separate update check. The force-list URL controls initial installation.
Version 0.3.0 has no `update_url` in its manifest and setup does not configure an
[`ExtensionSettings` update override](https://support.google.com/chrome/a/answer/7532015?hl=en).
Replacing `updates.xml` alone does not establish that a later version will be installed.
Dropping a browser from the choice (`-BrowserExtension` or
`-Reconfigure`) removes its registration. Choosing none removes the folders too. The extension's id is pinned by the
public key in its `manifest.json`, and the host accepts only that id.

## VS Code extension

This integration is experimental. New full builds omit the VSIX and the wizard has no
VS Code option. For development, build the plugins repository's `vscode` directory separately
and use `New-Bundle.ps1 -Include VsCode` with `Tools\Install.cmd -VsCodeExtension Yes` on a managed test desktop.
Removal of previously installed integrations remains available through `Tools\Uninstall.cmd -Component VsCode`.

The GlazeLauncher extension for VS Code (the plugins repository's `vscode/`, id `mihaelfi.glazelauncher`) gives the
launcher the open tabs of every VS Code window and the recent folders.

The experimental package looks for VS Code in this order.
1. A per-user install (`%LOCALAPPDATA%\Programs\Microsoft VS Code`).
2. A machine install (`Program Files`).
3. Its App Paths entry.

The experimental console installer offers the extension only where VS Code is found. It installs the bundled `glazelauncher.vsix` as the user with
`code --install-extension`, which needs no network, and checks that VS Code is new enough for the extension's
`engines.vscode`. New VS Code windows load the extension; reload open ones (Developer: Reload Window). A failure is
reported and retried by the next run; it doesn't undo the rest of the installation.

## Accounts and rights

Setup installs into the profile of the account that runs it, so it must run as the user of the desktop it runs on:
- Administrator rights are fine.
- Setup compares its account with the owner of Explorer in the same session, and refuses a different account, for
  example one entered in a "Run as administrator" prompt.
- If setup runs elevated while UAC is on, it warns that GlazeWM, Zebar and the launcher start with administrator rights
  until you sign out and back in. With UAC off every app runs that way, so there's no warning.

The prerequisite installers (VC++, WebView2, GlazeWM, Zebar) ask for administrator approval each time. If one needs a
reboot, restart and run setup again.

`Tools\Install.cmd` runs PowerShell with `-ExecutionPolicy Bypass` for its own scripts, so Windows' default policy (Restricted
on Windows 10) and a local RemoteSigned policy don't stop it. A Group Policy that requires signed scripts (AllSigned)
overrides that. `Tools\Install.cmd` then says so and stops: an administrator must run setup or allow local scripts.

Before starting GlazeWM, setup checks that Windows trusts GlazeWM's Authenticode signature. If the pinned GlazeWM
3.10.1 binary has a trust error, the interactive installer offers to add its verified CA certificates to the machine
stores, with administrator approval. The wizard checks the installed executable after prerequisites.
A trusted signature skips the prompt. A repairable signature pauses Install for explicit consent.
Stop or a 30-minute timeout leaves the certificates unchanged. Vendor programs already installed stay
on the PC. A mismatched untrusted executable cannot request repair. With console `-Defaults`, setup reports the error and points to
`Tools\trust\Repair-GlazeTrust.cmd` for the separate approval.

During a widget install or update, setup finds Explorer in the Windows system directory and writes the same path into
both widgets' shell permissions and their local `dist/shell-paths.json`.

## Build a release

### Everything at once

`Build-Release.ps1` runs from a checkout of this repository with the plugins repository next to it
(`..\glazelauncher-plugins`, or `-PluginsRepository`):
1. It builds every payload, stamped with the release version and the commit (the launcher's file version, GlazeIndex's
   `--version`).
2. It runs `New-Bundle.ps1 -Include Full`.
3. It zips the result (`New-ReleaseZip` in `Bundle.psm1`: every file, hidden ones too, with `/` separators and UTF-8
   names, which Windows PowerShell 5.1's `Compress-Archive` doesn't do), with a `.sha256` file:

```powershell
& .\installer\Build-Release.ps1 -ReleaseVersion 1.0.8 -ExtensionKey $extensionKeyPem `
    -WebViewVersion $webViewRuntimeVersion -VcRuntimeVersion $vcRuntimeVersion
```

`-CargoArguments` and `-NpmInstallArguments` pass registry-mirror options to cargo and npm. They are string arrays, so
call the script in PowerShell (`& .\installer\Build-Release.ps1 …`) rather than through `powershell -File`. The ZIP
lands in `installer/out/`.

Compilers embed source paths (Rust for panic messages, .NET for the PDB). `Build-Release.ps1` maps the checkout and
cargo's registry folders to neutral names (`--remap-path-prefix`, `PathMap`), so the binaries carry no user name, folder
or registry name of the build PC. `New-Bundle.ps1` warns when one of our payloads still contains the checkouts' or the
user profile's path (a payload built by hand).

### The inputs

Place these in `installer/out/dependencies`:

| Input | Source |
| --- | --- |
| `standalone-glazewm-v3.10.1-x64.msi` | [GlazeWM standalone Windows release](https://github.com/glzr-io/glazewm/releases/tag/v3.10.1) |
| `zebar-v3.3.1-opt1-x64.msi` | [Zebar Windows release](https://github.com/glzr-io/zebar/releases/tag/v3.3.1) |
| `MicrosoftEdgeWebView2RuntimeInstallerX64.exe` | [WebView2 Evergreen Standalone Installer, x64](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) |
| `vc_redist.x64.exe` | [Visual C++ v14 x64 Redistributable](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) |

- **WebView2 and VC++ versions:** pass the WebView2 **runtime** version and the VC++ version of the offline media to the
  packager. Release 1.0.2 used WebView2 `158.0.4370.61` and VC++ `14.52.37029.0`. Its ZIP contains the four vendor
  installers under `Bundle/payload/<component>/`; to reuse that exact media on another build PC, copy them to
  `installer/out/dependencies` under the names in the table. Check the vendor redistributable terms before distributing
  the finished folder.
- **Pinned hashes:** the builder verifies the two upstream MSI hashes and records SHA-256 for every payload file. When
  updating the pinned GlazeWM MSI, verify the new executable hash, signer and timestamp chain against the CA sources in
  `trust/README.txt`, and update the repair pins.
- **The extension key:** the browser extension is packed as a CRX3, signed with the PEM private key in `-ExtensionKey`.
  The packer checks that the key's public half is the one `manifest.json` pins and that the id is the one setup expects.
  Keep that key outside every repository and back it up: a new key means a new extension id. The packer is plain
  PowerShell and .NET (`Bundle.psm1`, `New-ExtensionCrx`), with no browser or store needed. The zip is written by hand
  (sorted, stored, fixed dates), so the same folder and key give the same bytes in Windows PowerShell and PowerShell 7.
- **Build without a private key** using `-SignedBrowserCrx <path-to-GlazeLauncher.crx>` in place
  of `-ExtensionKey` with either build script. Provide the matching plugins checkout. For a component
  build you can also pass `-BrowserExtension` pointing at the exact unpacked folder from the handoff.
  Setup checks the signature, expected ID, manifest pin and every file against the deterministic
  signed archive. Preserve file names and line endings. A changed extension needs a newly signed CRX.
- **Experimental component only.** `New-Bundle.ps1 -Include VsCode` packs the built `vscode` folder as a VSIX the same way
  (`New-VsCodeVsix`: `extension/` with the package, its compiled `out\` without tests and source maps, the README,
  CHANGELOG and LICENSE, plus the manifest files vsce writes). VS Code installs it like a vsce package. An extension
  with runtime dependencies needs vsce; pass its `.vsix` with `-VsCodeExtension` instead.

### Step by step

The same as `Build-Release.ps1`, by hand, from the repository root:

```powershell
dotnet publish launcher/GlazeLauncher.csproj -c Release -r win-x64 --self-contained true -o installer/out/launcher -p:Version=1.0.8
cargo build --release --locked --manifest-path supervisor/Cargo.toml
cargo build --release --locked --manifest-path browser-host/Cargo.toml
cargo build --release --locked --manifest-path indexer/Cargo.toml
cargo build --release --locked --manifest-path zebar-cpu/Cargo.toml
Push-Location zebar-cpu; npm ci; npm run build; Pop-Location
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.8 -OutputDirectory installer/out/full-1.0.8 -ExtensionKey $extensionKeyPem `
    -WebViewVersion $webViewRuntimeVersion -VcRuntimeVersion $vcRuntimeVersion
```

`New-Bundle.ps1` warns when a payload is older than the last commit to its source folder (a forgotten rebuild), when a
repository has uncommitted changes, and when the launcher wasn't built with the release version. A failed run leaves no
half-made folder.

### Component updates

Use a new release version for updated payloads, and copy only the update to the target.

```powershell
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.9 -Include Launcher -OutputDirectory installer/out/launcher-1.0.9
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.9 -Include Widgets -CollectorVersion 1.0.8 -OutputDirectory installer/out/widgets-1.0.9
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.9 -Include Widgets,Collector -WithWidgetManifest -OutputDirectory installer/out/widgets-1.0.9
.\installer\New-Bundle.ps1 -ReleaseVersion 1.0.9 -Include Browser,VsCode -ExtensionKey $extensionKeyPem -OutputDirectory installer/out/plugins-1.0.9
```

- Every widget update includes the matching manifest. `-WithWidgetManifest` is retained for older build commands.
- The browser and VS Code components take their versions from the extensions themselves.
- An index-only update fails where GlazeIndex was uninstalled; `-Reconfigure` from a full bundle brings it back.

## Testing

- `powershell -File installer\Test-Setup.ps1` (Windows PowerShell 5.1) tests the installer's logic, offline, with temp
  folders and a throwaway HKCU key. It covers:
  - the GlazeWM config edits, the wizard's answers and the component choice
  - the startup waits, rollback and the uninstall targets
  - bundle and version checks, the CRX and VSIX packers, and the browser policies
  - the release ZIP, read-only planning wrappers, and that every shipped script parses in Windows PowerShell 5.1
- `Tools\Install.cmd -PlanOnly`, with `-Reconfigure`, `-BrowserExtension`, `-VsCodeExtension` or `-Uninstall`, checks a real
  bundle on a real PC without changing it. It lists each prerequisite as installed or to install.
- `Tools\diagnostics\Check-GlazeInstall.cmd` checks an installation against the bundle it came from, read-only: the installed
  files' hashes, the prerequisites and GlazeWM's signature, the running apps, the GlazeWM config, the sign-in entry, the
  browser host and the VS Code extension. It ends with "All checks passed" or the number of failures.
- `Tools\diagnostics\Smoke-Check.cmd` checks that the running apps work together (below).

### Smoke check

If you chose to start later, start GlazeWM before running the smoke check. It tests a running desktop.

`Tools\diagnostics\Smoke-Check.cmd` (or `powershell -File installer\diagnostics\Smoke-Check.ps1` from a checkout) runs as the
desktop user in about 15 s and prints PASS, FAIL, WARN, SKIP or INFO per check; it exits 1 when a check failed. It finds
the apps where they run (so a dev setup works too), else in setup's folders; `-LauncherDirectory`, `-PackDirectory`,
`-IndexDirectory` and `-GlazeWmCli` override that. What it checks:
- **Processes and GlazeWM** (`glazewm query`, read-only): the apps run; GlazeWM manages no Zebar or launcher window; each
  monitor holds only its own group's workspaces (`workspaceOrder`); the config ignores Zebar, has Alt+Space's
  `glazelauncher-open` signal and `--ensure` (INFO when that is still `GlazeLauncher.exe --ensure`, a launcher start per
  press; commented-out lines don't count, and without the binding it's a WARN when the launcher registered Alt+Space
  itself, a FAIL otherwise), and no binding on Alt+0–9 or Alt+Shift+0–9.
- **The launcher's log and files:** power throttling off, the hotkeys and workspace keys registered since this start
  (ERROR lines are a WARN); the browser host copy matching the launcher's and the browsers' registrations naming it.
- **The launcher**, over its pipe and read back with UI Automation (the names screen readers hear): it opens, the search
  box and every row are named, the home screen, `=12*7`, math in All, `??`, `>lock`, `>recycle`, `>uefi` (none run),
  `$display`, `%temp`, `C:\win`, `!`, `>`, the clipboard count (rows not printed), `snapshot` (not blank, fits a screen),
  the plugins' state, then the settings window (pages named, `snapshot:settings`, closed again).
- **A test window of its own** (a small form, closed at the end): GlazeWM manages it, the focus border surrounds it, `#`
  opens its action list, it shows as a window row naming its workspace, and Ctrl+K offers Move to workspace.
- **GlazeIndex:** `--status`, every indexed drive ready, a new temp file found within seconds and in the launcher's file
  results, gone again once deleted.
- **The bar:** every collector endpoint's shape, 403 for another origin, 404 for an unknown path, no damaged process
  list in `collector.log`; a bar window at the top edge of every monitor.

It changes nothing of the user's: no clicks, keys, clipboard writes, network or administrator rights. It does open the
launcher and its settings window (left alone if already open), tiles its test window for a few seconds and writes one temp
file. `-NoLauncherUi`, `-NoTestWindow` and `-NoIndexFile` leave those out. What it can't see (sound, look, real apps,
docking, UAC) stays in `docs/backlog.md`, Check by hand.

### Clean-machine test

Run it on Windows 10 1809 (the oldest target) and on Windows 11, each from a checkpoint taken right after Windows setup,
with the virtual network adapter disconnected and Basic Session in VMConnect (see [VM acceptance](#vm-acceptance)).
Never on a PC someone works on.

1. **Media.** Put `GlazeDesktop-<version>-x64.zip` and its `.sha256` on an ISO and attach it. In the guest, copy the ZIP
   to the disk and check that `(Get-FileHash .\GlazeDesktop-<version>-x64.zip).Hash` matches the `.sha256` file. To
   test a downloaded ZIP too, mark it first:
   `Set-Content .\GlazeDesktop-<version>-x64.zip -Stream Zone.Identifier -Value '[ZoneTransfer]', 'ZoneId=3'`.
2. **Extract** with Explorer's Extract All to a new folder, without Unblock.
3. **Plan.** `Tools\Install.cmd -PlanOnly` must print `full bundle <version> verified`, both commits without "with
   uncommitted changes", all four prerequisites as "would install", and no warning about an existing GlazeWM config.
   The 1809 LTSC image has only the old Edge, so there is no browser question there; Windows 11 offers Edge.
4. **Install.** Run `GUI Installer.exe` as the desktop user. Answer yes to the bar, indexing, clipboard history and (Windows 11)
   the Edge extension. Expect one administrator prompt per prerequisite. Note how long it takes and any "Still waiting"
   lines.
5. **Check.** `Tools\diagnostics\Check-GlazeInstall.cmd` must end with "All checks passed", and so must
   `Tools\diagnostics\Smoke-Check.cmd` (it covers the launcher, file search, the workspaces and the bar). Then by hand:
   - Alt+Space opens the launcher. Alt+1…9 switch workspaces. The bar's popups open.
   - A copied text shows in the clipboard history.
   - Windows 11: load the extension in `edge://extensions` (the path setup printed); the open tabs show in the launcher.
6. **Sign out and back in.** GlazeWM, the bar and the launcher start by themselves; run both checks again.
7. **Reconfigure.** `Tools\Install.cmd -Reconfigure`: turn the bar off (it goes, the check passes without it), then on again.
8. **Update.** Apply a component bundle with a newer version (`-Include Launcher`, then `-Include Widgets,Collector`).
   Component bundles carry no `Tools\diagnostics\`, so run the full bundle's check against the update:
   `Check-GlazeInstall.cmd -BundleDirectory <update folder>\Bundle` passes for the updated components. The launcher's and
   the bar's settings and a running timer survive.
9. **Uninstall.** `Tools\Uninstall.cmd -PlanOnly`, then `Tools\Uninstall.cmd`: the files go, the user data stays, and the check
   reports no installation record. Restore the checkpoint and try `Tools\Uninstall.cmd -RemoveUserData -RemoveVendorApps`.

Keep for each run: the Windows build, the ZIP's SHA-256, the console text of setup and of the check, and on a failure
`%LOCALAPPDATA%\GlazeLauncher\launcher.log` and `%USERPROFILE%\.glzr\glazewm\errors.log`.

## Troubleshooting

**Interrupted setup.** Check `%LOCALAPPDATA%\GlazeDesktop\operation.json` for the last phase,
recorded changes and recovery paths. Setup keeps the prior journal as `operation.json.previous`.
A file swap interrupted in progress or a failed restore blocks retries. Preserve all staged files,
backups and the journal, compare them with the recorded destinations and recover a consistent
installation before retrying. Manual recovery is still required. Registry changes, vendor installs
and application data are outside the file rollback. See the [audit](../docs/audits/standalone-installer/findings.md)
for remaining upgrade and fault-injection tests.

- **Something doesn't work after setup:** run `Tools\diagnostics\Check-GlazeInstall.cmd` from the bundle folder. It says which
  file, prerequisite, app, entry or extension is missing or different, without changing anything. Then
  `Tools\diagnostics\Smoke-Check.cmd` says which part doesn't answer or work together (launcher, index, bar, GlazeWM).
- **Is the launcher running?** Its tray icon (the steel tile with a lens) means it runs; no icon means it doesn't. After a
  crash or a hang GlazeSupervisor starts it again by itself and the launcher says so once ("GlazeLauncher restarted").
  To start it by hand: Start menu or Windows Search, **GlazeLauncher**; or restart GlazeWM (Alt+Shift+E, then start it
  again, or sign out and in), whose startup commands start the supervisor. Reloading the config (Alt+Shift+R) doesn't run
  startup commands, so it doesn't help here. Logs: `%LOCALAPPDATA%\GlazeLauncher\launcher.log` and `supervisor.log`.
  Details: [docs/launcher.md](../docs/launcher.md#is-it-running).
- **The Zebar bar sits in the middle of the screen** (setup 1.0.5 and earlier). Zebar 3.3.1 shows each widget window
  first and only then marks it as a tool window, which GlazeWM skips. When GlazeWM 3.10.1 catches the bar in between,
  which is likelier on a busy or slow PC at sign-in, it manages the bar. The bar can't be resized, so GlazeWM makes it
  floating, and `floating.centered: true` centres it. GlazeWM's own default config has an `ignore` rule for the `zebar`
  process to prevent this.
  ([GlazeWM window management](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/commands/window/manage_window.rs),
  [Zebar widget windows](https://github.com/glzr-io/zebar/blob/v3.3.1/packages/desktop/src/widget_factory.rs).)
  - Since 1.0.6, the template has the rule, and any update adds it to an existing config.
  - To fix a PC by hand, add this line under the `GlazeLauncher` entry in `%USERPROFILE%\.glzr\glazewm\config.yaml`,
    keeping its indentation:

    ```yaml
          - window_process: { equals: 'zebar' }
    ```

  - Then press Alt+Shift+R to reload the config, and restart Zebar so the bar returns to the top: in Task Manager, end
    `zebar.exe`, then run `C:\Program Files\glzr.io\Zebar\zebar.exe`. Restarting GlazeWM (Alt+Shift+E, then start it
    again) also works, because its startup commands start Zebar.
- **"Timed out waiting for …"**: the app didn't start within `-StartupTimeout` (twice that while it still ran), and setup
  restored the previous files. On a slow PC, run setup again with `-StartupTimeout 120`. Keep the last `Waiting for…`
  lines and the error.
- **GlazeWM reports "A referral was returned from the server"**: Windows doesn't trust GlazeWM's signature (an older
  offline image). Run `Tools\trust\Repair-GlazeTrust.cmd`. See [VM acceptance](#vm-acceptance).
- **GlazeWM reports "Failed to get container to focus"** in a Hyper-V Enhanced Session: see
  [VM acceptance](#vm-acceptance) and `Tools\diagnostics\Check-GlazeDisplay.cmd`.
- **Customized GlazeWM config and the launcher's focus border:** fresh profiles use a template that turns GlazeWM's own
  borders off, so the launcher draws the focus border. Existing profiles are kept on updates: turn GlazeWM's border
  effects off in yours, or use `-ReplaceGlazeConfig` for the whole new template (with a backup).

## Design notes

These are the decisions behind the installer (they were in `docs/backlog.md` until 2026-12-07):
- **One x64 installer for Windows 10 1809 (build 17763) and later**, including Windows 11. 1809 is the oldest target
  and the first test guest; match its edition and update level to the oldest air-gapped PC. GlazeLauncher declares
  build 17763 as its minimum, and the collector's `SetProcessDpiAwarenessContext` exists from 1703. GlazeWM's own window
  borders need Windows 11, so the launcher draws the focus border (see `docs/launcher.md`).
- **Built on a connected PC; consumed offline.** The target takes only local bundles: a full one, or component updates.
- **A full bundle carries everything:**
  - the pinned GlazeWM and Zebar MSIs, and Microsoft's x64 WebView2 Evergreen Standalone installer and VC++ v14
    redistributable (the collector, supervisor, GlazeIndex, browser host and GlazeWM import `VCRUNTIME140.dll`)
  - the self-contained launcher with its supervisor and browser host, GlazeIndex, and the prebuilt widget pack and
    collector
  - the config template, the browser extension and the CA certificates GlazeWM's signature may
    need on older offline images

  The experimental VSIX is separate as of 2026-12-20.
- **A durable update format.** A versioned manifest declares the architecture, component versions, compatibility,
  hashes and provenance. The same installer handles a component bundle: it stages and verifies the complete payload,
  stops what it replaces, swaps it at the stable path, and restores the previous files if startup fails. Settings,
  usage, snapshots, timer state and local config stay out of the package and survive updates. Keep an upgrade test from
  the first supported release.
- **Widget updates** ship the complete `dist/` and declare the compatible Zebar and collector versions. They include their `zpack.json` template, whose paths setup resolves for the user. A UI that needs a new collector API
  ships with that collector.
- **Target configuration.** GlazeWM's workspace anchors, startup commands, launcher hotkey and ignore rules come from
  the template, and Zebar's startup pack from setup. Existing configs are backed up before setup changes them. Zebar
  3.3.1 compares a requested shell path with the permission as an exact string, so setup writes one detected Explorer
  path into `dist/shell-paths.json` and both popup permissions (a staged install on drive D passed).

### Transfer the installer through GitHub Releases

Use [GitHub Releases](https://github.com/mihaelfi/glazewm-additions/releases) for installer transfers.
The full **[1.0.9 Setup Test 5](https://github.com/mihaelfi/glazewm-additions/releases/tag/v1.0.9-setup-test-5)** package works offline on supported x64
Windows without a previous Glaze installation. This prerelease is for testing. Use the exact release
tag agreed for the transfer, since the latest stable release can point to a different build.

1. On a connected PC, open **Assets** on the release page. Download `GlazeDesktop-1.0.9-setup-test-5-final-x64.zip`,
   `SHA256SUMS.txt` and `SOURCE-NOTICES.txt`. The auto-generated **Source code** links omit the installer
   binaries. A **Widgets** ZIP only updates an existing installation.
2. Verify the ZIP against the expected SHA-256 below. Copy all three files to the offline PC using
   approved media and verify the ZIP there too. No Git checkout or GitHub account is needed for a
   browser download.
3. Extract all files into a new local folder on a disposable test PC. Run `& '.\CLI Installer.cmd' -PlanOnly`
   in PowerShell to check readiness and `GUI Installer.exe` to start the wizard. Keep the extracted folder for diagnostics,
   changes and removal. Follow the [browser instructions](#browser-extension-edge-and-chrome)
   for each profile. Install Chrome and Edge separately. Test 5 excludes the experimental VS Code extension.

Optional download from an empty folder on the connected PC using the GitHub CLI.

```powershell
gh release download v1.0.9-setup-test-5 --repo mihaelfi/glazewm-additions --pattern GlazeDesktop-1.0.9-setup-test-5-final-x64.zip --pattern SHA256SUMS.txt --pattern SOURCE-NOTICES.txt
if ($LASTEXITCODE) { throw 'Release download failed.' }
```

Run this verification in the download folder and again in the offline copy.

```powershell
$zip = 'GlazeDesktop-1.0.9-setup-test-5-final-x64.zip'
$expected = '2161D525562D433E408166FE8659D2140C4930BDC9C7F6FB20359B5F787B111B'
$record = (Get-Content -LiteralPath .\SHA256SUMS.txt -Raw -ErrorAction Stop).Trim()
if ($record -ne "$expected  $zip") { throw 'Wrong checksum file for this build.' }
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256 -ErrorAction Stop).Hash -ne $expected) { throw 'Unexpected ZIP hash.' }
Write-Host 'Wizard test ZIP verified.'
```

For future builds, publish the tested ZIP, its matching checksum and current notices as assets on a
new versioned GitHub release. Mark test builds as prereleases. Verify the downloads and update the
office handoff with the exact tag and checksum. Keep previous release assets unchanged.

## VM acceptance

### Graphical wizard run · 2026-12-19

Tested the wizard against the ten-component 1.0.9 test payload on the disconnected Windows 10
17763.107 evaluation VM at 1024 × 768. The elevated lab task ran the WPF entry point before
installing prerequisites. Exercised the preset controls, review and separate certificate approval.
The wizard installed all five available options and skipped absent browsers and VS Code.
Both diagnostics passed in all four bar/index combinations. Turning off clipboard history required
consent. Removing the bar cleared its dependencies, a subsequent plan succeeded and reinstall
restored the 54 px gap. A concurrent removal was blocked by the shared lock. A missing editor
gave partial status. An immediate retry hit a file lock, restored the prior desktop and prompted a
bounded retry fix. The repeated sequence passed, including live file search.

The test reused verified offline payloads with staged setup scripts. The final ZIP requires a fresh
licensed end-to-end run, including elevation prompts, real browser and VS Code profiles, interrupted
swaps and upgrade from older releases. The evaluation guest reports an expired license.

### Offline desktop run · 2026-12-19

The 1.0.9 test build installed from the full ZIP on the 17763.107 evaluation guest with no
network adapters. The interactive task used the signed-in account elevated for the first install.
Setup installed VC++, WebView2, GlazeWM and Zebar, offered its pinned certificate repair and verified
the signature after approval. Setup took 110 seconds. Individual UAC dialogs were outside this run.

All six processes returned on sign-in after a reboot. After two diagnostic fixes, 18 installation
checks and 63 smoke checks passed as the ordinary user. The browser host check was skipped.
Alt+2, Alt+1, Alt+Space, launching Notepad, clipboard lookup, live file indexing and CPU and clock
popups worked. Default uninstall retained the vendor apps and user data. The corrected installer
reinstalled in 17 seconds without elevation. Both checks passed again and the copied phrase was
still searchable. A second uninstall with `-RemoveVendorApps` removed GlazeWM and Zebar too.
The original clean checkpoint was restored and saved. The prior upgrade guest remained off.

Local evidence is in `installer/out/lab/GlazeLab-f997f598355b42c4a5b6224ae2b677e8`. Use
`installer/out/standalone-verified-test-1.0.9.zip` for follow-up tests. The corrected ZIP shares
the payload of the original and all 602 files match the media used for the reinstall. The evaluation
license was expired. Browser and VS Code installation, individual UAC prompts, upgrades and Windows 11
still need separate runs.

### Offline desktop probe

Use [Test-OfflineVM.ps1](lab/Test-OfflineVM.ps1) on the Hyper-V host with a disposable, running
Windows guest that has **zero virtual network adapters**. Sign in to the guest's console in Basic
Session first. Use a guest-local administrator with UAC enabled. [PowerShell Direct](https://learn.microsoft.com/virtualization/hyper-v-on-windows/user-guide/powershell-direct)
handles file transfers and task registration. The temporary task runs [DesktopProbe.ps1](lab/DesktopProbe.ps1)
with the signed-in user's limited token in the Explorer session. It reports the Windows build,
desktop size and installation record. With a trusted local release ZIP it also compares SHA-256
before extraction and runs only the CLI plan, using `Tools\Install.cmd` or the older root command.

```powershell
$vm = Get-VM -Name Glaze-1809-Clean
$credential = Get-Credential -UserName GlazeTest -Message 'Offline test guest'
.\installer\lab\Test-OfflineVM.ps1 -VMId $vm.Id -Credential $credential
# Repeat with -BundleZip <trusted release ZIP> to exercise setup planning.
```

The probe leaves a separate directory in the guest's `%LOCALAPPDATA%` and copies text reports into
`installer/out/lab/GlazeLab-<id>` on the host. Keep reports local. Revert the disposable guest to its
clean checkpoint between tests. The probe never restores checkpoints or runs an installation.
A successful plan verifies packaging and desktop access. Use the [clean-machine test](#clean-machine-test)
for actual installation, restart, upgrade, rollback and removal.

**Browser baseline (2026-12-20).** On `Glaze-1809-Clean`, restore
`Browser base - 17763.7558 - Chrome and Edge - before Glaze` for browser tests. It is at Windows
sign-in with no network adapter, Glaze installation or setup media. Sign in as GlazeTest for UI runs.
Chrome 159.0.8154.113 installed on the original build. Edge failed with 0x80040726 until the guest
received KB5005112 and KB5062557 offline and restarted. Edge 159.0.4402.72 then installed normally.
Both browsers require manual extension setup on this workgroup image. Validate real automatic Edge
deployment separately on an approved Active Directory machine. Keep the original pre-update checkpoint
for minimum-build tests. The evaluation license limitation below applies to both images.

**Home lab (2026-12-19).** `Glaze-1809-Clean` has four vCPUs, 4 GiB of memory, a 64 GiB dynamic
disk, Secure Boot and no NIC. The standard checkpoint `Clean desktop - 17763.107 - before Glaze`
includes a signed-in desktop. Automatic sign-in is off. Resume the saved VM with
`Start-VM -Name Glaze-1809-Clean`. On the originating host under the same Windows account, use
`$credential = Import-Clixml "$env:LOCALAPPDATA\GlazeDesktopLab\Glaze-1809-Clean\guest.xml"`
in place of the credential prompt. Keep the encrypted guest credential outside Git and the bundle.
The separate `Glaze-1809-Test` VM is for upgrades. Keep its existing disk and checkpoint intact.

**Known limitation.** This fresh offline LTSC evaluation immediately displayed an expired license
and reported zero grace minutes. Desktop probes worked. Use properly licensed media for long runs
and release acceptance. The local widget and collector ZIP was a test fixture with development
builds, not a release artifact.

### Windows 10 media and previous runs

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

### 2026-12-20 · Alt+Enter back to apps
- `glazewm.yaml` no longer binds Alt+Enter to `shell-exec cmd` (commented out with a note), and updates comment out an
  exact match of the old binding in an existing config (`Set-GlazeAltEnterCommand`, `Update-GlazeConfig
  -DisableAltEnterCmd`; staged with the usual backup and reload, listed by `-PlanOnly`; uninstall leaves it). See
  [Updates](#updates). `Test-Setup.ps1` covers the template, the update, CRLF, running twice and user-edited bindings.

### 2026-12-20 · Published Setup Test 5
- Published `v1.0.9-setup-test-5` on GitHub Releases. Downloaded and verified all three assets.
  Updated the transfer steps here, the project README, release notes and office handoff.
  The README inside the unchanged ZIP references the earlier release in its transfer example.
  Use the Test 5 release page for filenames and verification. No host installation or backup.

### 2026-12-20 · Keep the Windows layout through browser setup
- `Wizard.xaml`, `Wizard.ps1` and `BrowserGuide.ps1` explain closing windows, add diagnostic
  tooltips and move the independent sign-in and immediate startup decisions to Finish.
  `Install.ps1` defers tiling, preserves the CLI flow and checks desktop startup after confirmation.
- `GuiInstaller.cs`, `CLI Installer.cmd` and `New-Bundle.ps1` create distinct Explorer entries.
  Support scripts moved into Tools in built packages. Updated `diagnostics/Check-GlazeInstall.ps1`,
  `lab/DesktopProbe.ps1` and `Test-Setup.ps1` for the new layout and startup behavior.
- Test 5 passed two elevated wizard installs on the offline 1809 browser baseline. Neither
  started the desktop or created a sign-in entry before Extensions. Starting immediately with
  sign-in off launched the desktop after the wizard disappeared. Starting later with sign-in
  on saved the Run entry and left the desktop stopped. Both browsers still needed manual
  loading. These runs did not exercise browser controls or a subsequent sign-in.
- Retain the original Windows and browser baselines only. Removed the completed rollback and
  pre-Test 4 checkpoints. No live host config changes or backups. Check high DPI, standard-user
  elevation and upgrades on licensed Windows before release.

### 2026-12-20 · Stage navigation, extension setup and conditional trust approval
- `Wizard.xaml` and `Wizard.ps1` make visited stages clickable, distinguish checklist status
  by shape and color and show manual browser instructions after core installation.
- `Install.ps1` reports the installed extension folder. `BrowserGuide.ps1` verifies the
  manifest on open and copy. An existing installation can reopen the guides from This PC.
- `trust/Repair-GlazeTrust.ps1` asks the wizard for approval only after checking the signature,
  executable and certificate files. `Test-Setup.ps1` covers the new flow with simulated trust states.
  The offline VM's successful installation reported both browser steps pending. The new 1.0.9
  test 4 package passed read-only planning on that VM. The maintenance preview opened both
  guides with the existing manifest directory. Windows already trusted GlazeWM and the installation
  record hash stayed unchanged. Verify real approval on an image missing certificates. No live
  config changes or backups.

### 2026-12-20 · First-run feedback and indexing rollback
- `Install.ps1` and `Setup.psm1` wait for the indexer to answer before enabling a drive.
  The failed guest run reported a missing named pipe, then restored the old files.
  The temporary rollback checkpoint was retired after the retry passed.
  The revised bundle completed from this checkpoint without adoption or replacement. The previous
  executable stayed in place as a backup. The drive scan recorded 75,557 entries. Sign-in startup
  and Compact at 34 px were verified. A separate fresh 17763.107 install with the same ZIP,
  offline trust repair and startup off completed and indexed 74,075 entries. No GlazeDesktop
  Run value was present. Both tests ran the shared installer in an elevated interactive guest
  session. On the restored browser baseline, `Install.cmd -PlanOnly -Json -BrowserExtension Edge,Chrome`
  verified the package, reported ready and found both browsers in unpacked mode. The saved
  checkpoint contains no installer. Profile loading and tab switching remain manual checks.
- `Wizard.ps1` and `Wizard.xaml` add checklist icons, a sign-in question, screen-based
  recommendations, browser guides beside manual choices and a browser completion screen.
  `New-Bundle.ps1` and `Build-Release.ps1` omit the experimental VSIX from full media.
- `Test-Setup.ps1` covers rollback artifacts, existing drives, presets, recommendations,
  browser modes and pending steps. The mixed managed Edge and manual Chrome view is simulated.
  Test actual managed deployment on an approved domain PC. No host config changes or backups.

### 2026-12-20 · Illustrated Chrome and Edge setup
- Added local WPF illustrations and optional playback in `BrowserGuide.xaml` and `BrowserGuide.ps1`.
  `Wizard.xaml` and `Wizard.ps1` link to the guides before and after installation. `New-Bundle.ps1`
  includes both files. `Test-Setup.ps1` exercises navigation, replay and policy-aware completion.
- Test with real office profiles, display scaling and policies before deployment. No live config
  changes or backups. The published test ZIP is unchanged.

### 2026-12-20 · GitHub Releases for office transfers
- Published the original 1.0.9 wizard test ZIP, checksum and source notices on GitHub Releases.
  Downloaded all three assets and matched their SHA-256 hashes. The checksum example, package check
  and Windows PowerShell 5.1 regression tests passed. The host plan identified existing files and
  required consent. No installation ran on the host.
  Updated the project README, this runbook, release checklist and office handoff. Existing ZIPs stay
  unchanged. Instructions bundled in earlier ZIPs may still describe the old container transfer.
  Office validation is pending. Documentation only, with no live configuration changes or backups.

### 2026-12-19 · Office transfer
- Built the 1.0.9 wizard test ZIP for the office and verified its SHA-256. Transfer to the office and
  licensed testing are pending. Updated this runbook and the office handoff. The 1.0.5 ZIP is unchanged.

### 2026-12-19 · Graphical setup and audit fixes
- Added `Setup.cmd`, `Wizard.ps1` and `Wizard.xaml` to `New-Bundle.ps1`. The WPF wizard and CLI
  use the same checks, choices and result in `Install.ps1`. CLI wrappers preserve download marks.
- `Setup.psm1`, `Bundle.psm1`, `Install.ps1` and trust repair handle UTF-8, selective edits, separate
  approvals, managed gaps, widget metadata, MSI ownership, locking, retry and recovery. Existing backup
  suffixes remain. The operation journal records staged destinations and backups. No host config edits.
- Updated diagnostics, `lab/DesktopProbe.ps1` and `Test-Setup.ps1`. See [VM acceptance](#vm-acceptance)
  for test scope, remaining checks and manual recovery limitations.

### 2026-12-19
- **[Offline VM run](#offline-desktop-run--2026-12-19).** `diagnostics/Smoke-Check.ps1` preserves empty
  and single-row process arrays. `Bundle.psm1` provides a limited-access executable path fallback for
  `Install.ps1` and `diagnostics/Check-GlazeInstall.ps1` when PowerShell cannot read a UIAccess process
  path. `Test-Setup.ps1` covers the fallback. Original ZIP and logs retained locally. VM restored,
  no live host install or config edits. Licensed acceptance and upgrade testing remain open.
- **Browser 0.3.0.** `Build-Release.ps1` and `New-Bundle.ps1` accept a verified signed CRX.
  `Bundle.psm1` and `Install.ps1` verify unpacked parity. `Plugins.psm1` updates the ID,
  policy eligibility and old local feed migration. `Test-Setup.ps1` covers the changes.
  The full test ZIP passed planning here and in the isolated 1809 guest. Applied both handoff
  patches to clean clones and rebuilt the browser component with the identical signed CRX.
  `Get-GitSource` treats a transferred extension outside Git as having no source revision.
  The signing key and its tested local recovery copy stay outside both repos. No desktop
  install. Existing Chrome profiles retain a temporary dual-origin host with a sibling
  `.before-key-rotation-20261219-202407` backup. Managed install and updates need office tests.
- **Office browser handoff.** Documented browser-specific policy requirements and separate update
  verification here and in [the office checklist](../docs/audits/standalone-installer/office-browser-check.md).
  Simulated the current planner with elevated AD, Entra, MDM and unmanaged inputs. Office policy,
  original signing access and offline updates remain unverified. Documentation only. No keys,
  registrations, live files or policies changed. No backup needed.
- **Standalone installation audit.** [Findings, release matrix and wizard proposal](../docs/audits/standalone-installer/README.md)
  cover data preservation, offline build inputs, metadata, lifecycle and testing. A test-only ZIP
  with the four real prerequisites, current desktop and VSIX, without the browser extension, passed
  host and clean 1809 guest planning. Reproduced a blocked update with simulated post-removal state.
  Restored the guest to its saved clean checkpoint. No live install, configuration edit or host backup.
  Browser signing, a complete build and actual installation tests remain open.
- **Offline lab.** Added `lab/Test-OfflineVM.ps1` and `lab/DesktopProbe.ps1`. Verified PowerShell Direct,
  ZIP transfer, SHA-256, a limited interactive task, setup planning and report retrieval on the clean
  1809 desktop. Restored the checkpoint and repeated the probe using Windows PowerShell 5.1. Host
  setup tests and the host plan also passed. The clean checkpoint is the rollback point. No host
  configuration files or previous guest were replaced. Full installation and upgrade tests remain open.
- **A4 in source.** Added the clipboard preflight to `Install.ps1`, `Setup.psm1` and `Test-Setup.ps1`.
  Windows PowerShell 5.1 tests and `Install.cmd -PlanOnly` passed using a newly built widget update for the plan.
  The old full 1.0.5 bundle lacks GlazeBrowserHost.exe. Interactive cancellation and an actual launcher update
  remain VM checks. No installation, live edits or backups.
- **The 2026-12-17 office release was deployed at home by hand**, using `Setup.psm1` for the Alt+Space line and the Start
  menu shortcut. `Test-Setup.ps1` passed in Windows PowerShell 5.1. `Smoke-Check.ps1` passed every check; Edge's browser
  host was skipped because it isn't registered. `Install.cmd -PlanOnly` wasn't run, since no bundle was built.

### 2026-12-16 (Start menu shortcut)
- **Setup writes the Start menu shortcut `GlazeLauncher.lnk`** (`Setup.psm1`: `Get-LauncherShortcutPath`,
  `Set-LauncherShortcut`, `Get-LauncherShortcut`; `Install.ps1`: the `-PlanOnly` line and a post-install step on every run
  that leaves a launcher installed; `Get-UninstallTargets` adds it to everything's removal). Target `GlazeSupervisor.exe
  --open` (new in the supervisor, docs/launcher.md), icon from `GlazeLauncher.exe`. `Smoke-Check.ps1` checks the shortcut
  and now WARNs when no supervisor runs (a crash wouldn't be restarted). New Troubleshooting item: is the launcher
  running? Checked: `Test-Setup.ps1` (Windows PowerShell 5.1: path, target, arguments, icon, rewrite, uninstall targets),
  `Install.ps1 -PlanOnly` against the 1.0.8 full bundle (lists the shortcut) and `-Uninstall -PlanOnly`.

### 2026-12-16 (Smoke-Check: Alt+Space without GlazeWM's binding)
- **`diagnostics\Smoke-Check.ps1` reads the GlazeWM config without its commented-out lines**, so a commented-out Alt+Space
  binding no longer passes. Without the binding it WARNs when the launcher's log shows `hotkey Alt+Space registered` since
  its start (the launcher's own hotkey takes the key, docs/launcher.md) and FAILs otherwise. The log's start lookup is one
  helper for this and the launcher section. Checked live (WARN), the binding pattern against a config that has it (found);
  `Test-Setup.ps1` passes.

### 2026-12-15 (Alt+Space without a launcher start per press)
- **`glazewm.yaml`'s Alt+Space runs `GlazeSupervisor.exe --ensure`** instead of `GlazeLauncher.exe --ensure`, which
  started the whole launcher on every press (about 0.4 s and 0.35 s of CPU) only to find it running; the supervisor's
  `--ensure` checks in about 50 ms and starts the launcher only when it isn't running (`docs/launcher.md`). Updates that
  install the launcher component move an existing config's line (`Update-GlazeConfig -EnsureViaSupervisor`,
  `Set-GlazeEnsureCommand`; Updates above), with the usual backup and reload. Smoke-Check says when a config still uses
  the old line. Checked: `Test-Setup.ps1` (new cases: the move, twice, other folders and commands untouched, CRLF and BOM
  kept, nothing without the launcher component) and `Install.cmd -PlanOnly` against the 1.0.8 bundle; an update of an
  installed PC wasn't run (no installation on the work PC).

### 2026-12-12 (component bundles)
- **Component update bundles were written as full bundles** and failed their own check ("The full bundle is missing
  'webview2'"): `New-Bundle.ps1` reused `$full` as the loop variable for the build-path list. Fixed (`$fullPath`);
  checked by making a widgets + collector update bundle and running `Install.cmd -PlanOnly` on it. Full bundles were
  not affected. The new `windows` widget entry in `zebar-cpu/zpack.json` passed `Test-Setup.ps1`'s widget entry check.

### 2026-12-09
- **Ran the live smoke check at home after deploying the release.** The diagnostic recognizes supervised startup log
  lines and reports browser host registration as optional. All 63 checks passed. The browser host check was skipped
  on the home PC because the extension is not registered there.
- **Merged the office installer updates at home.** `Test-Setup.ps1` passed in Windows PowerShell 5.1. The clean offline
  VM checks are pending. Preserved the home transfer notes and backed up the two locally edited source docs
  before fast-forwarding.

### 2026-12-08 (smoke check and more automated checks)
- **`diagnostics\Smoke-Check.cmd`** (`Smoke-Check.ps1`): a live check of a running installation, see [Smoke check](#smoke-check).
  Ships in every full bundle with `diagnostics\`; setup doesn't run it (no new question, setup unchanged). Ran three
  times in a row on the work PC with every check passing (about 15 s each).
- **The release ZIP** is made by `New-ReleaseZip` (`Bundle.psm1`) instead of `Compress-Archive`, which in Windows
  PowerShell 5.1 dropped hidden files (the bundle's hash list names them, so setup would refuse such a bundle), wrote `\`
  separators and stored UTF-8 names without marking them.
- **`Test-Setup.ps1`** also checks: the release ZIP round trip through `Expand-Archive` (hidden, dot and non-ASCII files),
  that the unblock line of `Install.cmd` and the diagnostics clears a downloaded file's internet mark (and is the same in
  all three), and that every shipped script parses in Windows PowerShell 5.1 with ASCII-only code.

### 2026-12-08 (workspace bindings)
- Updates: says that setup leaves an existing config's `workspaces` alone and that the launcher keeps a hand-made one
  (a `bind_to_monitor` number per workspace, no anchors) in step with the monitors. Documentation only.

### 2026-12-08 (end-to-end check of the offline bundle)
- **A real full bundle, checked without installing.** Built 1.0.8 with `Build-Release.ps1` from this repository and the
  plugins repository, with the real GlazeWM and Zebar MSIs (pinned hashes) and the WebView2 `158.0.4370.61` and VC++
  `14.52.37029.0` installers of the 1.0.5 release (all four signed and valid). Extracted with every file marked as from
  the internet: `Install.cmd -PlanOnly` cleared the marks and verified every hash and version. The `-BrowserExtension`
  (Edge, Chrome, both, None, an invalid name), `-VsCodeExtension` and `-ReplaceGlazeConfig` plans ran as a first install
  on this PC, and the update, `-Reconfigure` and `-Uninstall` (all, components, `-RemoveBrowserExtension`) plans against
  a throwaway profile with an installed record; none changed anything. Nothing in setup or the plan uses the
  network; administrator rights are asked only by the prerequisites (and, by choice, the force-install and trust
  repair), as documented.
- **No build-PC paths in the binaries.** The Rust programs carried the build user's profile and the cargo registry's
  folder name (panic locations), and `GlazeLauncher.dll` the checkout path (its PDB path). `Build-Release.ps1` now maps
  them away (`--remap-path-prefix` through `CARGO_ENCODED_RUSTFLAGS` after a `cargo fetch`, and `PathMap`), and
  `New-Bundle.ps1` warns about a payload that still has them (`Find-BuildPaths`).
- **Fixes:** the wizard and the uninstall confirmation stopped with a null-method error when input had ended (setup run
  with redirected input); they now take the defaults and "no". Setup's registry reads threw for a missing value (turning
  the sign-in entry off where it wasn't set, a PC without `EnableLUA`, an App Paths key without a default value); they
  now read it as nothing (`Get-RegistryValue` in `Bundle.psm1`). `Test-Setup.ps1` failed on a checkout without a widget
  build; it now stands in with the zpack entries.
- **The plan says more:** each prerequisite as already installed or to install (with the administrator approval), and on
  a first install over an existing GlazeWM config, that setup stops there without `-ReplaceGlazeConfig`.
- **`diagnostics\Check-GlazeInstall.cmd`:** a read-only check of an installation against its bundle (`Compare-InstalledFiles`
  in `Bundle.psm1`), and a [clean-machine test](#clean-machine-test) checklist for 1809 and Windows 11 VMs.
- **Checked:** `Test-Setup.ps1` passes (Windows PowerShell 5.1), with cases for each fix. Not run for real on this PC; the
  clean-machine test is still to do (`docs/backlog.md`, Check by hand).

### 2026-12-08 (wording)
- The wizard says Enter keeps the answer in [brackets] and lists the choices after a wrong answer; setup's last line names
  the first keys (Alt+Space, then F1); the GlazeWM template starts with the same pointer. A plain-language pass over the
  other messages is in the backlog. `Test-Setup.ps1` passes.

### 2026-12-07 (platform polish)
- **One bundle carries everything.** `-Include Full` now adds the browser extension and the VS Code extension
  (`vscode` component, `glazelauncher.vsix`). `New-Bundle.ps1` packs the built extension folder itself (`New-VsCodeVsix`;
  checked with VS Code 1.146, which installed it like a vsce package). Setup finds VS Code, checks `engines.vscode`, asks
  in the wizard (`-Defaults`: on where VS Code is), and installs it with `code --install-extension` after the swap.
  `-VsCodeExtension Yes|No` sets the choice. This follows the user's goal of bringing everything in one go in one
  self-contained package, and replaces the earlier "VSIX separate" decision (`docs/backlog.md`).
- **Uninstall.** `-Uninstall` (and `Uninstall.cmd`) removes everything or parts of it: `-Component Startup, Browser,
  VsCode, Bar, Index`. It keeps user data unless `-RemoveUserData`, and the vendor apps unless `-RemoveVendorApps`. It
  asks first (`-Force`). `-RemoveBrowserExtension` is now `-Uninstall -Component Browser -Force`.
- **GlazeIndex is always installed.** The indexing answer only says whether it indexes the system drive and starts with
  the launcher. Earlier, "no" left GlazeIndex out, and turning file search on later couldn't work. Installations that
  lack it get it with the next bundle that carries it.
- **`-Reconfigure`** asks the wizard again and applies the changes: launcher settings, plugins, the sign-in entry, and
  the bar (Zebar's startup list and its GlazeWM commands, `Set-GlazeZebarCommands`).
- **The browser host's own copy** (from `fb1e6e1`): setup copies `GlazeBrowserHost.exe` to
  `%LOCALAPPDATA%\GlazeLauncher\browser-host\` before the launcher starts (a failure only warns), points the manifest at
  it on every run, and removes it on uninstall.
- **`-BrowserExtension None` and dropped browsers** now remove the registration (and, for none, the folders), even with
  a bundle that doesn't carry the extension. Earlier they did nothing.
- **Registry entries and plugins** are applied after the swap, not inside its check, so a failure there no longer
  leaves keys pointing at rolled-back files.
- **Startup waits** default to 60 s (`-StartupTimeout`), print progress every 10 s, give an app that still runs twice
  the time, and fail at once when it exits (`Wait-SetupCondition`).
- **Mark-of-the-Web and execution policy.** The `.cmd` launchers clear the internet-zone mark on their folder, run with
  `-ExecutionPolicy Bypass`, and explain a Group Policy that allows only signed scripts. Setup also unblocks the bundle.
- **Provenance.** `bundle.json` records the commits of both repositories, whether they had uncommitted changes, and the
  programs' versions; setup checks and prints them and keeps them in `installation.json`. `New-Bundle.ps1` warns about
  stale payloads and dirty trees, and removes a half-made output on failure.
- **`Build-Release.ps1`** builds every payload stamped with the version and commit, makes the full bundle, and writes
  the ZIP with a `.sha256` file.
- **Code layout.** The browser and VS Code functions moved to `Plugins.psm1`. `Update-GlazeIgnoreRules` is now
  `Update-GlazeConfig`. `Install.ps1` reads as one flow: what to do, install, then post-install steps. The GlazeWM config
  code stays in `Setup.psm1`, because the antivirus on the work PC removed it as a separate module.
- **README** reorganised: quick start, questions, switches, bundle contents, updates, uninstall, plugins, rights,
  building, testing, troubleshooting.
- **Checked:** `Test-Setup.ps1` passes with the new cases. A full 1.0.8 bundle (placeholder WebView2 and VC++ files) was
  built with `Build-Release.ps1` and planned with `Install.cmd -PlanOnly` (also `-Uninstall -PlanOnly`). Not run for
  real here; the uninstall, `-Reconfigure` and the VS Code install need a live run on a test PC.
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
- Built the 1.0.5 release ZIP for the office and verified its SHA-256. Transfer to the office is pending.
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
