# glazewm-additions

A Hyprland-style tiling desktop for Windows 10 (1809 and later) and Windows 11, built around [GlazeWM](https://github.com/glzr-io/glazewm):

- a custom **[Zebar](https://github.com/glzr-io/zebar) bar** with workspaces, live system graphs and popups,
- **GlazeLauncher**, a workspace-aware keyboard launcher on Alt+Space,
- **GlazeIndex**, an Everything-style file index the launcher searches,
- launcher plugins for Edge, Chrome and VS Code (open tabs, tab pictures, recent folders),
- an **offline installer** that sets all of it up on a PC without a network, from one folder,
- the GlazeWM configuration notes that tie them together.

Everything is built for speed: the widgets use Solid with canvas graphs, all sampling happens in one small native
collector shared by every bar, and the launcher stays resident and gets pushed updates instead of polling.

## What's in it

| Folder | Part | Built with |
|---|---|---|
| [`zebar-cpu/`](zebar-cpu/) | The Zebar widget pack `cpu-activity`: the bar and its popups | Solid, TypeScript, Vite |
| [`zebar-cpu/native/`](zebar-cpu/native/) | The collector that samples CPU, RAM, GPU, disks and network for every bar | Rust |
| [`launcher/`](launcher/) | GlazeLauncher | WPF, .NET 10 |
| [`launcher.Tests/`](launcher.Tests/) | The launcher's tests | xUnit |
| [`supervisor/`](supervisor/) | GlazeSupervisor: restarts the launcher after a crash or hang | Rust |
| [`browser-host/`](browser-host/) | GlazeBrowserHost: relays the browser extension to the launcher | Rust |
| [`indexer/`](indexer/) | GlazeIndex: the file index, running as the signed-in user (no admin) | Rust |
| [`installer/`](installer/) | The offline installer: setup, updates, uninstall, and the release builder | Windows PowerShell 5.1 |
| [`docs/`](docs/) | One doc per part, plus the backlog | |

The plugins live in their own repository, [`mihaelfi/glazelauncher-plugins`](https://github.com/mihaelfi/glazelauncher-plugins):
the Edge and Chrome extension (`browser/`) and the VS Code extension (`vscode/`).

### The bar (Zebar)

- Workspaces with the icons of the apps on them, following GlazeWM's monitors.
- Storage, RAM, CPU, GPU and network cards, each as a **graph or a compact** readout; the network card shows download
  and upload rates with coloured arrows.
- Popups for CPU (per-processor heatmap), RAM (top processes), GPU (per-engine history), storage (per-drive rates and
  busy time), network (per-adapter history), and a clock with a calendar and a persistent timer.
- Battery, weather, input language and a tiling-direction toggle, each of which can be moved or hidden.
- **Screen profiles:** the bar's layout and height are remembered per screen setup (monitor count, resolution and
  scaling), so a laptop on its own and the same laptop docked each keep their own bar.
- A settings popup for all of it, stored by the collector.

Details: [`docs/zebar.md`](docs/zebar.md) and [`docs/zebar-collector.md`](docs/zebar-collector.md).

### GlazeLauncher

- Apps, open windows, browser tabs (Edge and Chrome, with site icons), browser favorites, File Explorer tabs, shortcut
  folders, recent files, and files and folders from GlazeIndex, in sections with a top hit.
- Workspace-aware: open an app on a workspace (`@N`), see which workspace a window lives on, move windows.
- **Scopes with prefixes** in a chip row that scrolls when it's full (`.` apps, `<` windows, `^` tabs, `?` files,
  `>` commands, `$` Windows settings, `=` calculator, `!` keyboard shortcuts, `"` clipboard, `;` recent searches).
- **Result actions** on Ctrl+K: open with, open shell here (also as administrator), run as administrator, aliases,
  folder browsing with sizes, and more.
- **Windows actions** (lock, sleep, shut down, restart, sign out, empty the Recycle Bin…) as commands.
- **Windows Settings pages and classic tools** (Display, Wi-Fi, Device Manager, environment variables…), matched by
  other words too ("resolution", "uninstall", "dark"), only those this Windows version has and its policies allow.
- A **calculator** (`=`, or just type math in All): its own safe parser, exact decimals, `%` as percent or remainder,
  functions, hex and binary, byte units (`1.5GB in MB`); Enter copies the result.
- **Clipboard history** in its own scope: text, rich text, images and copied files, kept on this PC across restarts (a local database for this Windows account, up to a size you set).
- **Recent searches** (`;`): what you typed before opening a result; Enter searches it again in the same scope, Ctrl+Enter also opens what it found.
- A **keyboard shortcut cheat sheet** read from the live GlazeWM config.
- **Present mode** for demos: the GlazeWM and launcher keys you press appear in large type with their descriptions
  (and what they did), rolling like film credits. Typing is never shown.
- A **workspace manager** that owns Alt+0…9 and keeps workspaces on the right monitors as screens come and go.
- A **plugin protocol** so other programs can add results and actions: see [`docs/plugins.md`](docs/plugins.md).
  Plugins live in their own repository, [`mihaelfi/glazelauncher-plugins`](https://github.com/mihaelfi/glazelauncher-plugins)
  (a VS Code extension for open tabs and recent folders, and an Edge and Chrome extension for every open tab with its
  address and a picture of it).
- A settings window for all of the above, and a supervisor that brings it back after a crash.

Details: [`docs/launcher.md`](docs/launcher.md).

### GlazeIndex

An index of the internal NTFS drives, kept current from the change journal, served over a named pipe: file and folder
search for the launcher, and folder sizes for browsing. It runs as the signed-in user and needs no admin rights; the
launcher starts it. Details: [`docs/indexer.md`](docs/indexer.md).

## Building and installing

Download the [offline Windows x64 installer from GitHub Releases](https://github.com/mihaelfi/glazewm-additions/releases).
For the [1.0.9 Setup Test 5 prerelease](https://github.com/mihaelfi/glazewm-additions/releases/tag/v1.0.9-setup-test-5), choose
**GlazeDesktop-1.0.9-setup-test-5-final-x64.zip** under **Assets** together with the checksum and source notices.
[Verify and transfer the ZIP](installer/README.md#transfer-the-installer-through-github-releases),
extract it and open **GUI Installer.exe** on a test PC. GitHub's source code archives omit the installer binaries.

The [offline installer](installer/README.md) covers x64 Windows 10 1809 and later, including Windows 11.
It bundles the prerequisites, desktop apps and optional integrations. The same folder supports updates,
reconfiguration and removal. To build from source, use `installer/Build-Release.ps1`.

Manual deployment steps are in each part's doc:

- Bar and popups: [`docs/zebar.md`](docs/zebar.md#build-and-deploy) (`npm ci`, `npm run build`, then the collector
  with `cargo build --release`).
- Launcher and supervisor: [`docs/launcher.md`](docs/launcher.md#build-and-deploy) (`dotnet publish`; tests with
  `dotnet test launcher.Tests`).
- GlazeIndex: [`docs/indexer.md`](docs/indexer.md) (`cargo build --release`).
- GlazeWM keybindings and startup commands: [`docs/glazewm.md`](docs/glazewm.md).

To build: Windows 10 1809 or later, Node.js, the .NET 10 SDK and Rust 1.88 or later. To run: GlazeWM 3.10 and Zebar 3.3 (the installer brings both).

## Working on it

Start with [`PROJECT_STATE.md`](PROJECT_STATE.md) (overview, rules, paths) and [`AGENTS.md`](AGENTS.md); ideas,
bugs and things still to check by hand are in [`docs/backlog.md`](docs/backlog.md).

## Licence

[MIT](LICENSE).
