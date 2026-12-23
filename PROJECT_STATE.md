# Hyprland-style Windows desktop: GlazeWM + Zebar + GlazeLauncher

Shared state for anyone (person or agent) working in this folder. This file is loaded into every
agent session, so it holds only the overview, the rules and the gotchas that apply everywhere.
Details for each part live in `docs/` and are read only when you work on that part.

Last updated: 2026-12-19

## Goal

A Hyprland-like tiling desktop on Windows 10 (1809 and later) and Windows 11: GlazeWM tiles the windows, a
custom Zebar top bar shows workspaces (with app icons), drive free space and rates, CPU, RAM, GPU and network
graphs (each card as a graph or compact, per screen setup), a clock with a timer, and system status, and a custom
workspace-aware launcher (**GlazeLauncher**, WPF / .NET 10) opens on Alt+Space, searching apps, windows, tabs, files
(through **GlazeIndex**), the clipboard and plugins. `README.md` is the public overview.

## Which doc to read

The [project guide by conversation topic](docs/workstreams.md) maps the seven workstreams to code,
tests and prior decisions. Use it when switching topics or handing work to another chat.

| Working on | Read |
|---|---|
| GlazeWM config and keybindings | [`docs/glazewm.md`](docs/glazewm.md) |
| The Zebar bar or any popup (CPU, RAM, GPU, storage, clock, settings), build and deploy | [`docs/zebar.md`](docs/zebar.md) |
| The Rust collector: sampling, endpoints, settings and timer storage | [`docs/zebar-collector.md`](docs/zebar-collector.md) (plus `zebar.md`) |
| GlazeLauncher | [`docs/launcher.md`](docs/launcher.md) |
| Launcher plugins: the protocol other programs implement, and the sample plugin | [`docs/plugins.md`](docs/plugins.md) (plus `launcher.md`) |
| The file index (`indexer/`, GlazeIndex): file search and folder sizes | [`docs/indexer.md`](docs/indexer.md) |
| Offline installation, release bundles and component updates | [`installer/README.md`](installer/README.md) |
| Picking new work, or an idea or bug report from the user | [`docs/backlog.md`](docs/backlog.md) |

Each area doc has its current state, known issues, backups and its own change log.

## Rules that apply everywhere

- **Performance comes first.** The widgets use **Solid**, not React, on purpose: no virtual DOM,
  fine-grained signals. Graphs draw to `<canvas>`. All sampling happens in one small native Rust
  collector shared by every bar, not in the webviews. No React or other heavy frameworks, no chart
  libraries, no per-widget polling loops that duplicate the collector. The launcher follows the same
  idea: resident, pushed updates from GlazeWM instead of polling, shell work on one background thread.
- **GlazeWM command strings must not quote arguments.** GlazeWM keeps the quotes as part of the
  value, so `focus --workspace "12"` looks for a workspace named `"12"`. Write `focus --workspace 12`.
- **Back up live files before editing.** The live configs are outside this folder and not in Git
  (`%USERPROFILE%\.glzr\…`). Copy the file next to itself with a `.before-<change>-<yyyyMMdd-HHmmss>`
  suffix, or move an installed folder aside the same way. Each area doc lists its backups.
- **Child processes must not inherit handles.** Zebar's `shellSpawn` and GlazeWM's `shell-exec` start
  children with handle inheritance on. A resident child then keeps the parent's sockets alive (this
  once broke Zebar restarts). The collector and the launcher both relaunch themselves detached on start;
  anything new that stays resident must do the same.

## Where things live

| What | Path | Notes |
|---|---|---|
| GlazeWM config (live) | `%USERPROFILE%\.glzr\glazewm\config.yaml` | Edited in place; GlazeWM reads it from here |
| Zebar settings | `%USERPROFILE%\.glzr\zebar\settings.json` | Picks which widget pack starts |
| Installed widget pack | `%USERPROFILE%\.glzr\zebar\cpu-activity\` | Built output + collector exe; Zebar loads from here |
| Widget settings | `%USERPROFILE%\.glzr\zebar\cpu-activity\settings.json` | Written by the collector when Settings changes; missing = defaults |
| Timer state | `%USERPROFILE%\.glzr\zebar\cpu-activity\timer.json` | Collector-owned active deadline, duration, and alarm timestamp |
| Widget pack source | `zebar-cpu\` | Solid + TypeScript + Vite with a Rust collector in `native/` |
| GlazeWM installer | `glazewm-v3.10.1.exe` in the repository root | Version in use: GlazeWM 3.10.1 (ignored by Git) |
| Launcher source | `launcher\` | WPF, .NET 10 (`GlazeLauncher.csproj`) |
| Index source | `indexer\` | Rust: `GlazeIndex.exe` (runs as the user) and the measuring probe |
| Installed index | `%LOCALAPPDATA%\Programs\GlazeIndex\GlazeIndex.exe` | Runs as the user (`--user`, no admin); the launcher starts it. Update: `--stop`, copy, then a new search in the launcher starts it (`glazewm command shell-exec` works but searched about 2× slower, `docs/indexer.md`) |
| Index data | `%LOCALAPPDATA%\GlazeIndex\` | `settings.json`, `index.log`, `data\` snapshots; pipe `\\.\pipe\GlazeIndex` |
| Launcher tests | `launcher.Tests\` | xUnit, `dotnet test launcher.Tests`; the indexer and collector have `cargo test`, the widgets `npm test` |
| Browser host source | `browser-host\` | Rust (`GlazeBrowserHost.exe`): the browser extension's native messaging host; runs from a copy in `%LOCALAPPDATA%\GlazeLauncher\browser-host\` the launcher refreshes, so browsers never lock the launcher's folder |
| Supervisor source | `supervisor\` | Rust (`GlazeSupervisor.exe`); restarts the launcher after a crash or hang |
| Installed launcher | `%USERPROFILE%\.glzr\launcher\` | Published output plus `GlazeSupervisor.exe`; GlazeWM starts the supervisor from here |
| Installer source | `installer\` | `Install.cmd` / `Uninstall.cmd` (setup, update, `-Reconfigure`, `-Uninstall`), `Build-Release.ps1` and `New-Bundle.ps1` (release bundles), `Test-Setup.ps1` (tests, Windows PowerShell 5.1); see `installer/README.md` |
| Installation record | `%LOCALAPPDATA%\GlazeDesktop\installation.json` | Written by setup: the wizard's answers, component versions and commits |
| Launcher data | `%LOCALAPPDATA%\GlazeLauncher\` | `launcher.log`, `supervisor.log`, `settings.json` (launcher settings), `ranking.db` (usage, what was picked for which typed text, and a local pick log; imported once from `usage.json`, which is left as it was), `clipboard.db` and `clipboard-images\` (clipboard history: SQLite with a full-text index, images as PNG; this account only, up to `clipboard.maxSizeMB`), `search-history.db` (recent searches, the `;` scope; this account only), `workspace-merges.json`, `snapshot.png` (debug), `cache\` (copies of browser databases for site icons; deleted on exit), `plugins\` (stdio plugin manifests, see `docs/plugins.md`), `browser-host\` and `browser\` (the browser extension's host copy and manifest) |

Versions: GlazeWM 3.10.1, Zebar 3.3.1 (npm `zebar@3.3.1`), `glazewm@1.7.0` JS client, Solid 1.9, Vite 7, .NET SDK 10.0.115 (desktop runtime 10.0.15).

Startup order (from GlazeWM's `startup_commands`): Zebar, then GlazeSupervisor, which starts GlazeLauncher and restarts it
after a crash or hang. Zebar's bar starts the collector itself when its feed fails. GlazeLauncher starts GlazeIndex
(`fileIndex.autoStart`). GlazeWM's `alt+space` binding turns the `glazelauncher-open` binding mode on and off (the launcher
opens on that signal) and runs `GlazeLauncher.exe --ensure`; see `docs/glazewm.md`. By hand, the Start menu's **GlazeLauncher**
(`GlazeSupervisor.exe --open`, written by setup) opens it, starting it under the supervisor when it's down (`docs/launcher.md`,
Is it running?).

**Workspaces follow the monitors.** Each monitor owns ten workspaces (primary `11`–`19` and `10`, then `21`–`29` and `20` …
left to right, up to six monitors). GlazeLauncher owns Alt+0…9, Alt+Shift+0…9 and Ctrl+Alt+R and keeps GlazeWM's config in step when
monitors change, so those keys stop working while the launcher is down. Details: `docs/launcher.md` (Workspace manager).

## Repository

Source paths above are relative to the repository root. `launcher/`, `launcher.Tests/`, `supervisor/`, `browser-host/`, `indexer/`,
`zebar-cpu/` and these docs share one Git repository. The public GitHub remote is
[`mihaelfi/glazewm-additions`](https://github.com/mihaelfi/glazewm-additions), with `main` as the primary branch, under
the MIT licence (`LICENSE`). Launcher plugins live in a separate public repository,
[`mihaelfi/glazelauncher-plugins`](https://github.com/mihaelfi/glazelauncher-plugins) (a folder per plugin; first: VS Code).
The repository is public, so keep personal paths and data out of new commits.

## Gotchas for agents

- **MSIX redirection.** The Claude desktop app is an MSIX package. Processes started from its shell write
  `%LOCALAPPDATA%` into `%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\…`, and reads from that
  shell see the redirected copy. Something you start from the shell is not the instance GlazeWM started.
- **Popups close on blur.** Zebar popups and the launcher close when they lose focus. Desktop-automation tools that
  move focus between steps close them too; that's not a bug.
- **Screenshots can't see everything.** The computer-use tool can't target the launcher popup or the Zebar bar windows.
  Use the launcher's `snapshot` pipe command, a browser preview of the widget HTML, or ask the user.

## Cross-cutting change log

Area changes are logged in each area doc. Only changes that span the project go here. Newest first.

### 2026-12-19
- Added [a topic guide](docs/workstreams.md) for sharing context across Codex and Claude chats.
- Optional Present mode captions span GlazeLauncher, Zebar and its collector. Update all three for
  workspace, window and timer captions. See [the collector endpoints](docs/zebar-collector.md#endpoints).

### 2026-12-08
- **Smoke check** (`installer\diagnostics\Smoke-Check.ps1`, also in full bundles): a read-only live check of the running
  launcher, GlazeIndex, collector, bar windows and GlazeWM, run before the backlog's Check by hand list (installer/README.md).
- **Accessibility and usability pass** across the launcher, the bar and setup: screen reader names and announcements in
  the launcher and its settings (`accessibility.*` settings), F1 for the Keys cheat sheet, focus rings and tooltips in the
  bar, first keys named at the end of setup. Contrast, text size and key-clash decisions are in the backlog.

### 2026-12-07
- **The offline installer carries and removes everything** (installer/README.md). A full bundle now includes the
  launcher's browser extension and its VS Code extension. Setup can change its choices later (`-Reconfigure`) and
  uninstall (`Uninstall.cmd`; user data stays unless asked). GlazeIndex is always installed. `Build-Release.ps1` builds a
  release stamped with its version and commit, which the bundle records and setup checks.
- **The browser extension** (plugins repository `browser/`) gives the launcher every open tab and tab pictures. Its
  native messaging host is `GlazeBrowserHost.exe` (`browser-host/`, see `docs/launcher.md`).

### 2026-12-05
- **Added the air-gapped installer** in `installer/`. One installer handles full and component bundles for the
  Windows 10 1809 x64 baseline and Windows 11. See [installer setup and packaging](installer/README.md).

### 2026-12-04
- **Release polish:** new `README.md` (public overview) and `LICENSE` (MIT); source paths in this file are relative to the
  repository; `docs/backlog.md` compacted, with a "Check by hand" list of everything built but not yet verified.
- **Launcher plugin protocol** (new area doc `docs/plugins.md`): other programs give the launcher results and actions, live
  over the pipe `\\.\pipe\GlazeLauncher.Plugins` or as stdio plugins from `%LOCALAPPDATA%\GlazeLauncher\plugins\`. The
  launcher's host is built (see `docs/launcher.md`); the plugins themselves (first: VS Code) go in a separate repository.

### 2026-12-02
- **GlazeIndex runs only as the user; its Windows service mode is removed** (the user's decision). The launcher starts it;
  a PC that ran the service moves once (`docs/indexer.md`, "Moving from the service"). Snapshots are written at stop and
  log-off only. GlazeSupervisor replaces a launcher that `--ensure` started during a restart wait (launcher exit code 3).

### 2026-11-28
- **Added the file index service GlazeIndex** (`indexer/`, new area doc `docs/indexer.md`): an Everything-style index of the
  internal NTFS drives, kept current from the change journal, running as a Windows service. The launcher shows its file and
  folder results; the Zebar space map will use it next.

### 2026-11-27
- **Added GlazeSupervisor** (`supervisor/`), now started by GlazeWM in place of the launcher. See `docs/launcher.md`.
- **Moved the workspace keys and monitor handling from GlazeWM's config and `workspace.ps1` into GlazeLauncher.** See the
  2026-11-27 entries in `docs/launcher.md` and `docs/glazewm.md`.
- **Split this file into area docs and a backlog.** `PROJECT_STATE.md` now holds only the overview, the rules and
  shared gotchas. Details moved without loss to `docs/glazewm.md`, `docs/zebar.md`, `docs/zebar-collector.md` and
  `docs/launcher.md`, each with its own change log and backups. New `docs/backlog.md` holds feature ideas and bugs with
  a status, including the user's new launcher, GlazeWM, disk and network ideas. `AGENTS.md` says which doc to read and update.
- **Made the GitHub repository public.** Published `main` under `mihaelfi/glazewm-additions` with the GitHub noreply email in the commit history.
- **Published the source repository to GitHub.** Created `mihaelfi/glazewm-additions` (private at first) and set it as `origin` for `main`.
  The repository name distinguishes this launcher and widget pack from GlazeWM itself.
- **Started tracking GlazeLauncher and the Zebar widget pack in Git.** Both sources, dependency lockfiles, and project notes are tracked
  together on `main`. The root `.gitignore` excludes the GlazeWM installer and launcher build outputs. The widget `.gitignore`
  excludes widget build outputs and dependency caches.
- Wrote this file plus `AGENTS.md` / `CLAUDE.md`, so new sessions load this context.

## How to update the docs

- When you finish a change, update the area doc: its current-state section (so it describes the present, not only
  history), its known issues, its backups, and a dated entry at the top of its change log.
- Update `docs/backlog.md`: change the item's status, or add new ideas and bugs.
- Change this file only for things every session needs: a new rule, a new path, a new area doc, a cross-cutting change.
  Keep it short; it's loaded every time.
- Don't paste whole config files into the docs. Point to the path and describe what is special about it.
