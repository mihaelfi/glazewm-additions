# GlazeWM configuration

Read this when you touch the GlazeWM config or keybindings.
General rules and paths are in [`PROJECT_STATE.md`](../PROJECT_STATE.md); ideas and bugs are in [`backlog.md`](backlog.md).

Live file (not in Git): `%USERPROFILE%\.glzr\glazewm\config.yaml`. Back up before editing (see PROJECT_STATE). The old
`scripts\workspace.ps1` is no longer used (see below).

## Current state

Starting point: a fresh default config for 3.10.1, created 2026-11-22. The older
May 2026 setup, which used YASB instead of Zebar, was archived to
`%USERPROFILE%\.glzr\glazewm-backup-20261122-193910\` (it has its own `CHANGELOG.md`).
It is not used now.

The gaps are 20px inside and on the outer left, right and bottom. The outer top gap is
54px for the default 38px Zebar bar and a 16px margin. The top gap can be changed separately
from Zebar's height setting. `hide_method: cloak` follows the default. GlazeWM's own borders (`window_effects`, focused
and other windows) are **off**: they use a Windows 11 API and show nothing on Windows 10, so GlazeLauncher draws the
focused-window border itself, the same on both (launcher.md, Focus border). The focused colour `#8dbcff` stays in the
config because the launcher reads it as its border colour. The installer template (`installer/glazewm.yaml`) has the
same `window_effects` section.

### Workspace groups, one per monitor (up to six)

- Each monitor owns ten workspaces: the Windows primary monitor has `11`–`19` and `10` (Alt+0, since 2026-11-30), the
  others follow left to right (then top to bottom) with `21`–`29` and `20`, `31`–`39` and `30`, … up to `61`–`69` and `60`
  (GlazeLauncher's `workspaceOrder: leftToRight` puts the primary in position order too). Every one of them must be
  declared in the config, because GlazeWM refuses to focus a workspace that isn't configured; a config without the `N0`
  workspaces just ignores Alt+0.
- Each group's `bind_to_monitor` uses a YAML anchor (`&group1_monitor` … `&group6_monitor`), and GlazeLauncher's
  workspace manager rewrites the anchor values to GlazeWM's monitor indexes (sorted left to right) and reloads the
  config whenever the monitors change. Groups without a monitor point at the primary. Details and the merge rule for a
  disconnected monitor are in [`launcher.md`](launcher.md#workspace-manager).
- A config without those anchors (hand-made, or older than the workspace manager) works too if each group workspace has
  its own `bind_to_monitor: <number>`: the launcher sets those numbers in place (backup `config.yaml.before-workspace-bindings-<time>`
  the first time). A config with neither gets one ERROR line in `launcher.log` saying what to add.
- `update-workspace-config` only works on active workspaces, which is why the anchors live in the file.
- History: the first version (10:53) used `10`–`19` / `20`–`29` with a `0` key. At
  11:01 it was cut to nine per monitor, `11`–`19` / `21`–`29`, and the `alt+0` bindings were removed. Until 18:55 the
  anchors were `&primary_monitor` / `&secondary_monitor`, kept in step by `workspace.ps1` on Ctrl+Alt+R only.

### Keybindings (changed or added)

| Keys | Action |
|---|---|
| `alt+1`…`alt+9`, `alt+0` | **Not bound in GlazeWM.** GlazeLauncher registers them: focus workspace N of the group of the monitor you're on |
| `alt+shift+1`…`9`, `alt+shift+0` | **Not bound in GlazeWM.** GlazeLauncher: move the foreground window to workspace N of its monitor's group and follow it |
| `ctrl+alt+r` | **Not bound in GlazeWM.** GlazeLauncher: re-sync workspaces to monitors (normally automatic) |
| `alt+s` / `alt+a` | Changed to `focus --next/prev-active-workspace-on-monitor` (cycles only on the current display) |
| `alt+space` | **Either** not bound in GlazeWM (GlazeLauncher registers it itself, its `hotkey` setting; a GlazeWM binding would swallow it) **or**, optionally since 2026-11-30, bound to open the launcher through GlazeWM: turn the `glazelauncher-open` binding mode on and straight off, then `shell-exec <launcher folder>\GlazeSupervisor.exe --ensure`. The running launcher opens on the mode signal; the supervisor's `--ensure` starts the launcher when it isn't running and otherwise exits in a few milliseconds (until 2026-12-15 `GlazeLauncher.exe --ensure`, a whole launcher start on every press; it still works) |
| `alt+c` | `wm-cycle-focus` (tiling → floating → fullscreen), moved here from `alt+space` |
| `alt+enter` | **Not bound** since 2026-12-20 (was `shell-exec cmd`, GlazeWM's default), so apps keep it: Properties in Explorer, fullscreen in players and terminals. The template keeps the binding commented out with a note; setup updates comment out the old two lines (installer/README.md, Updates) |

The default `focus --workspace N` and `move --workspace N` bindings were removed. `ctrl+alt+1`…`9` (direct `2N`) were removed
on 2026-11-27: with the merge rule, `21`–`29` don't exist without a second monitor. The workspace keys only work while
GlazeLauncher runs; the launcher releases them while GlazeWM isn't running.

The home setup uses the GlazeWM `alt+space` binding and has all six `N0` workspaces declared.

The [air-gapped installer](../installer/README.md) can generate the same workspace groups, launcher signal, and
startup commands for a fresh profile. If a config already exists, the explicit `-ReplaceGlazeConfig` option saves
it next to the new file with a `.before-install-<id>-<timestamp>` suffix.

### Tiling behavior

GlazeWM 3.10.1 inserts a new tiled window beside the focused tile, in the direction of its parent container.
`Alt+V` changes the direction for the focused tile. With tiled siblings, it wraps that tile in a new split in the
other direction, so the next window can form a nested split. The installed YAML schema provides no layout selector
or geometry-based window rule. [Window insertion](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/commands/window/manage_window.rs#L289),
[split commands](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/commands/container/toggle_tiling_direction.rs#L35),
[config schema](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm-common/src/parsed_config.rs).

#### Dynamic layout options

- **Dwindle / binary space partitioning** splits a selected tile along its longer side. On a 16:9 screen the second
  window normally goes to the right, and if that window stays focused the third goes below it. Hyprland can also
  recalculate the direction of existing splits after their parent changes shape. [Hyprland Dwindle](https://wiki.hypr.land/configuring/layouts/dwindle-layout/).
- **Master and stack** keeps a main window in a fixed share of the screen and arranges the others in a secondary area.
  **Grid** reflows windows into rows or columns as their count changes. GlazeWM can represent many of those shapes with
  its split tree, but keeping a shape after arbitrary opens, closes and moves means rearranging the tree.
  [Hyprland Master](https://wiki.hypr.land/configuring/layouts/master-layout/), [dwm Grid](https://dwm.suckless.org/patches/gridmode/).
- **Scrolling** puts columns on a horizontal strip and brings the focused column into view. It requires viewport
  and clipping behavior that the installed tiling commands do not expose. [Hyprland Scrolling](https://wiki.hypr.land/configuring/layouts/scrolling-layout/).

The smallest trial is opt-in Dwindle-style automatic splitting on one workspace. GlazeLauncher's existing
[`GlazeClient`](../launcher/GlazeClient.cs) already receives GlazeWM events and sends commands over IPC. On focus or a
layout change, it could read the focused tiled window's rectangle and send `command --id <uuid> set-tiling-direction horizontal`
or `vertical` to prepare the next insertion. Skip commands when the direction already matches. Keep `Alt+V` available
as a manual override and leave floating and fullscreen windows alone. A community helper demonstrates this approach.
[glzr-dots autotile](https://github.com/BrettKinny/glzr-dots/blob/main/glazewm/autotile.py).

For native placement at insertion time, the aspect-ratio decision belongs in GlazeWM's Rust insertion path.
Reliable master-and-stack or grid modes also fit there. IPC can resize tiled windows within the existing tree, while
`position` places floating windows only. [Tiled and floating sizing](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/commands/window/set_window_size.rs),
[floating positioning](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/commands/window/set_window_position.rs).

### What GlazeLauncher needs from `config.yaml`

The launcher reads and rewrites parts of the live config; without these pieces the matching feature quietly does nothing:

- `workspaces`: `11`–`19` and `10` for every group up to `61`–`69` and `60`, each with `bind_to_monitor: *groupN_monitor`.
- The anchors `&group1_monitor` … `&group6_monitor` on those `bind_to_monitor` values; the launcher's workspace manager writes
  the monitor indexes there and reloads the config. Without them, a `bind_to_monitor: <number>` on each group workspace,
  which the launcher sets one by one instead.
- Optional, to open the launcher through GlazeWM: `binding_modes` with one named `glazelauncher-open` (the launcher's
  `glazeSignalMode` setting) whose only binding turns it off, and the `alt+space` keybinding above:
  ```yaml
  binding_modes:
    - name: 'glazelauncher-open'
      keybindings:
        - commands: ['wm-disable-binding-mode --name glazelauncher-open']
          bindings: ['escape']
  ```
  (`wm-enable-binding-mode`, `wm-disable-binding-mode`, `shell-exec …/GlazeSupervisor.exe --ensure` on `alt+space`; the
  full snippet is in `docs/launcher.md`, "Opening it through GlazeWM").
- An `ignore` window rule for the `GlazeLauncher` process (and one for `zebar`, see "Startup and window rules"), and a
  startup command for GlazeSupervisor (or the launcher).
- No GlazeWM bindings on Alt+0…9, Alt+Shift+0…9 or Ctrl+Alt+R (the launcher registers those).

The cheat sheet (`!`) reads `keybindings` and `binding_modes` and never writes the file. Details: `docs/launcher.md`.

### Startup and window rules

`startup_commands` runs `shell-exec zebar`, then `shell-exec %USERPROFILE%/.glzr/launcher/GlazeSupervisor.exe`, which
starts the launcher and restarts it after a crash or hang (see [`launcher.md`](launcher.md)). The launcher syncs the
workspaces when it connects (this replaced `workspace.ps1 -Action Initialize`).

The `ignore` rules cover the GlazeLauncher popup and the exact `MassEffect2` and `Borderlands2`
processes. The game rules let each game manage its own fullscreen window. The live config also keeps GlazeWM's standard
ignore rules, Zebar included. Without the Zebar rule, GlazeWM can manage the bar as a floating window and centre it
(installer/README.md, "Known issue"). The installer template (`installer/glazewm.yaml`) has the same standard rules
since 2026-12-06, and installer updates add any that an existing config lacks.

### `scripts/workspace.ps1` (no longer used)

Still on disk, but nothing calls it since 2026-11-27, and it expects the old `primary_monitor`/`secondary_monitor`
anchors, so it would fail against the current config. It supported only one or two monitors, picked the group from
GlazeWM's focused monitor (wrong after clicking an empty desktop), and started PowerShell on every key press.

## Known issues

- A Dwindle-style IPC trial still needs live checks for rapid opens, ultrawide screens, and manual overrides.
  `window_managed` arrives after insertion, so the next window can arrive before the helper sets the split. Setting
  the existing direction is a no-op. On a 32:9 screen, the right half of the first split is still wide, so a third
  window can make three columns where native Dwindle would split only the right half.
  [Window management event order](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/commands/window/manage_window.rs#L29),
  [setting the split direction](https://github.com/glzr-io/glazewm/blob/v3.10.1/packages/wm/src/commands/container/toggle_tiling_direction.rs#L77).
- The Alt+Space mode signal opens the live launcher in the foreground. The physical workspace keys and docking behavior
  still need hands-on checks.
- Borderlands 2 had trouble under GlazeWM. The process exception is active, and a fresh launch still needs verification.
- The workspace keys depend on GlazeLauncher running (see its doc).
- **Keys that clash with common shortcuts** (accessibility and usability review, 2026-12-08): Alt+←/→/↑ (focus) take
  Back, Forward and Up from browsers and Explorer; Alt+D, Alt+F and Alt+V take the address bar and menus;
  launcher's Ctrl+Alt+R is AltGr+R on European layouts; a fast Alt+Shift+letter can trip the Alt+Shift input-language
  switch; Alt+Shift+Q (close) and Alt+Shift+E (exit GlazeWM) don't confirm. Changing those defaults is the user's
  decision (the arrow focus keys, Alt+Shift+E and Alt+D are the ones recommended), so they stay as they are. Alt+Enter
  (`cmd`), which took Properties in Explorer and fullscreen in terminals and players, is off by default since
  2026-12-20. No duplicates; resize mode exits on Esc or
  Enter. A choice of keyboard profiles is planned for the next release. The launcher's Keys cheat sheet (Alt+Space, then F1 or `!`) lists them all,
  and the installer's template now says so in a header comment.
- **GlazeWM 3.10.1 leaves windows hidden when it dies.** Hidden workspaces are shell-cloaked; its watcher re-shows the
  windows after a crash or kill but doesn't uncloak them, and a new GlazeWM skips cloaked windows. GlazeLauncher now
  uncloaks them (`docs/launcher.md`, "Rescuing windows after GlazeWM dies"). Without the launcher, close and reopen the app.
  When GlazeWM was killed on 2026-11-28, the watcher itself also crashed during its cleanup (access violation in `combase.dll`).
  Seen at 22:51 on 2026-11-27, when the user turned GlazeWM off: windows on hidden workspaces stayed cloaked.

## Backups

- `.glzr\glazewm\config.yaml.before-monitor-fix-20261224-214905` (home): before the launcher's monitor fix gave groups 3–6
  unused monitor numbers.
- `.glzr\glazewm\config.yaml.before-office-20261224-20261224-201907` (home): before Alt+Enter's `shell-exec cmd` binding was
  commented out (only that binding changed).
- `.glzr\glazewm\config.yaml.before-alt-enter-20261220-175256` (work PC): before Alt+Enter's `shell-exec cmd` binding was
  commented out (only that binding changed).
- `.glzr\glazewm\config.yaml.before-office-20261217-20261219-093834` (home): before Alt+Space's `--ensure` moved to
  `GlazeSupervisor.exe` (only that line changed).
- `.glzr\glazewm\config.yaml.before-alt-space-20261215-202819` (work PC): before Alt+Space's `--ensure` moved from
  `GlazeLauncher.exe` to `GlazeSupervisor.exe` (only that line changed).
- `.glzr\glazewm\config.yaml.before-launcher-border-20261205-144956`: before GlazeWM's own borders were turned off.
- `.glzr\glazewm\config.yaml.before-office-release-20261204-232804` captures the home configuration before adding the
  `N0` workspaces and `glazelauncher-open` binding.
- `.glzr\glazewm\config.yaml.before-borderlands-2-20261204-162511`: before adding the Borderlands 2 ignore rule.
- `.glzr\glazewm\config.yaml.before-bar-height-20261128-123443`: before reducing the top gap.
- `.glzr\glazewm\config.yaml.before-mass-effect-2-20261127-213510`: before adding the game ignore rule.
- `.glzr\glazewm\config.before-monitor-workspaces-20261127-105357.yaml`: default config before the workspace groups
- `.glzr\glazewm\backup-before-nine-workspaces-20261127-110114\`: config + script from the 10–19 / 20–29 version
- `.glzr\glazewm\config.before-launcher-20261127-140419.yaml`: config before the launcher (alt+space was `wm-cycle-focus`)
- `.glzr\glazewm\config.before-workspace-manager-20261127-185520.yaml`: config before the launcher took over the workspace keys and groups 3–6 were added
- `.glzr\glazewm\config.before-supervisor-20261127-192822.yaml`: config before startup switched to GlazeSupervisor

## Change log

Newest first.

### 2026-12-24
- **Alt+Enter is no longer bound at home** either, changed with setup's own `Update-GlazeConfig -DisableAltEnterCmd`. The
  config reloaded. Alt+Enter in apps still needs a check by hand.

### 2026-12-20
- **Alt+Enter is no longer bound** (the user's decision): GlazeWM's `shell-exec cmd` on Alt+Enter hid it from apps
  (Properties in Explorer, fullscreen in players and terminals). `installer/glazewm.yaml` keeps the binding commented out
  with a note on how to restore it; setup updates comment out an exact match of the old two lines
  (`Set-GlazeAltEnterCommand`, installer/README.md). The work PC's live binding was commented out by hand (backup above)
  and the config reloaded. The other key clashes in Known issues are unchanged.

### 2026-12-19
- Recorded the next release's keyboard profile choice in `docs/backlog.md`. Current bindings are unchanged.
  Documentation only. No live changes or backup needed.
- **Home's Alt+Space runs `GlazeSupervisor.exe --ensure`** instead of `GlazeLauncher.exe --ensure`, changed with setup's
  own `Update-GlazeConfig`. The config reloaded, and the smoke check found the binding.

### 2026-12-15
- **Alt+Space no longer starts a launcher process per press:** the binding's last command is
  `shell-exec <launcher folder>/GlazeSupervisor.exe --ensure` (about 50 ms, under 30 ms of CPU) instead of
  `GlazeLauncher.exe --ensure` (about 420 ms, 350 ms of CPU) (`installer/glazewm.yaml`; installer updates move an existing
  line, installer/README.md). On the work PC the live line was changed (backup above), `GlazeSupervisor.exe` copied next to
  the launcher (it starts the launcher directly there, not under the supervisor), and `wm-reload-config` checked.

### 2026-12-08
- **A config without the `&groupN_monitor` anchors is kept in step too**: GlazeLauncher sets each group workspace's own
  `bind_to_monitor` number when the anchors are missing (Workspace groups above; `docs/launcher.md`). Before, such a config
  logged an anchor error on every monitor change and its workspaces stayed on fixed monitor numbers.
- **The installer's template starts with a pointer to the keys:** Alt+Space opens the launcher, F1 or `!` lists every
  binding (`installer\glazewm.yaml`, comment only; the live config is unchanged). Key clashes found in the review are under
  Known issues.

### 2026-12-07
- **The installer can turn the bar on and off in an existing config** (`Install.cmd -Reconfigure`,
  `-Uninstall -Component Bar`): it adds or removes only Zebar's `startup_commands` and `shutdown_commands` entries
  (`Set-GlazeZebarCommands` in `installer\Setup.psm1`), with a backup, and keeps everything else byte for byte. Full
  uninstall moves the config aside, so GlazeWM writes its default at its next start. Details: `installer/README.md`.

### 2026-12-06
- **The installer's GlazeWM template now ignores Zebar** (and GlazeWM's other standard ignore rules: browser
  picture-in-picture, and PowerToys, Command Palette, Lively and Office popups). On the air-gapped PC, the bar sometimes slid
  to the middle of the screen. Zebar 3.3.1 shows a widget window before it marks it as a tool window. GlazeWM 3.10.1 can
  manage it in between, treat the non-resizable bar as floating, and centre it (`floating.centered: true`). Installer
  updates add the missing rules to existing configs. Details are in `installer/README.md`. This PC's live config already had
  them, and it wasn't changed.

### 2026-12-05
- **Turned off GlazeWM's own window borders** (`window_effects.focused_window.border` and `other_windows.border`,
  `enabled: false`) in the live `config.yaml` and added the same `window_effects` section to `installer/glazewm.yaml`
  (it had none, so new installs got GlazeWM's borders). GlazeLauncher's focus border replaces them on Windows 10 and 11
  alike, the user's choice. The focused colour stays as the launcher border's colour. GlazeWM accepted the reload.
  An existing install keeps its own GlazeWM config unless the installer runs with `-ReplaceGlazeConfig`.
- **Added an offline setup template** in `installer/glazewm.yaml`. Setup generates the monitor anchors, Alt+Space
  signal, and top gap from the chosen bar height. The generated profile started on the offline Windows 10 1809
  guest in Hyper-V Basic Session.
- **Researched dynamic tiling** in `docs/glazewm.md` and recorded a Dwindle-style trial in `docs/backlog.md`.
  Checked the installed 3.10.1 CLI and tagged source. A live trial and implementation are pending.

### 2026-12-04
- **Updated the live home `config.yaml`** with the six `N0` workspaces and the GlazeWM Alt+Space launcher signal.
  GlazeWM accepted the reload and the launcher opened in the foreground from the mode signal.
- **Ignored the Borderlands 2 game window** in the live `config.yaml` using an exact `Borderlands2`
  process match, like the Mass Effect 2 rule. GlazeWM accepted the reload. A fresh game launch is pending verification.

### 2026-12-02
- **Docs caught up with the launcher** (no config change): ten workspaces per monitor (`N0` on Alt+0), the optional
  `alt+space` binding and `glazelauncher-open` mode that open GlazeLauncher through GlazeWM, and a list of what the
  launcher needs from `config.yaml` (from `docs/launcher.md`, 2026-11-30).

### 2026-11-28
- **Reduced the top gap to 54px** in the live `config.yaml` for the slimmer Zebar bar. GlazeWM
  accepted the reload.
- **Mass Effect 2 confirmed** by the user: a fresh launch shows the game. Noted that GlazeWM 3.10.1 leaves hidden
  windows cloaked when it exits (known issues); no config change.

### 2026-11-27
- **Ignored the Mass Effect 2 game window** in the live `config.yaml`. GlazeWM had classified the running
  window as fullscreen, and Windows reported it as visible and uncloaked. The reload succeeded and
  GlazeWM's window list no longer includes the existing game. Verification through a fresh Legendary Edition launch is pending.
- **Startup now runs GlazeSupervisor instead of GlazeLauncher** (backup `config.before-supervisor-20261127-192822.yaml`).
  The reload succeeded.
- **Handed the workspace keys to GlazeLauncher and declared six workspace groups.** Removed the 18 `workspace.ps1` Alt+N /
  Alt+Shift+N bindings, the nine Ctrl+Alt+N bindings and Ctrl+Alt+R, and the `-Action Initialize` startup command. Renamed the
  anchors to `&group1_monitor` / `&group2_monitor` and added `31`–`69` with `&group3_monitor` … `&group6_monitor`.
  Backup `config.before-workspace-manager-20261127-185520.yaml`. The reload succeeded and the launcher's sync accepted the anchors.
- For GlazeLauncher (backup `config.before-launcher-20261127-140419.yaml`): `wm-cycle-focus` moved from `alt+space` to `alt+c`, an `ignore` rule for `GlazeLauncher`, and a startup command.
- Changed to nine workspaces per monitor (`11`–`19` / `21`–`29`), dropped the `0` key.
- Added the monitor-aware workspace groups, `workspace.ps1`, `ctrl+alt+1..9`, `ctrl+alt+r` sync, Initialize at startup, and per-monitor workspace cycling.

### 2026-11-22
- Installed GlazeWM 3.10.1 with a fresh default config and archived the old YASB-era config.
