# Zebar: the `cpu-activity` widget pack

Read this when you work on the bar or any popup (CPU, RAM, GPU, storage, clock, settings).
If the change also touches the Rust collector (`zebar-cpu/native/`), read
[`zebar-collector.md`](zebar-collector.md) too. Ideas and bugs are in [`backlog.md`](backlog.md).

Source: `zebar-cpu\` in this repository (Solid + TypeScript + Vite). Installed: `%USERPROFILE%\.glzr\zebar\cpu-activity\`.

`%USERPROFILE%\.glzr\zebar\settings.json` startup changed from `glzr-io.starter` / `with-glazewm` to
pack `cpu-activity`, widget `bar`, preset `default` (backup: `settings.before-cpu-activity-20261127-111335.json`).

## Widgets (`zpack.json`)

| Widget | HTML | Window | Purpose |
|---|---|---|---|
| `bar` | `dist/bar.html` | 100% × 38px by default, top-left, all monitors, `zOrder: normal` | The status bar |
| `cpu-activity` | `dist/panel.html` | 576 × 780, top-right, `top_most`, focused | CPU details pop-up |
| `ram-activity` | `dist/ram.html` | 576 × 620, top-right, `top_most`, focused | RAM details pop-up |
| `gpu-activity` | `dist/gpu.html` | 576 × 700, top-right, `top_most`, focused | GPU details pop-up |
| `settings` | `dist/settings.html` | 576 × 660, top-right, `top_most`, focused | Settings pop-up, opened from the gear in any popup |
| `storage-activity` | `dist/storage.html` | 576 × 470 by default (272 px high for one drive, taller for 4–6), top-right, `top_most`, focused | Storage details pop-up; may launch `explorer.exe` with a drive root |
| `network-activity` | `dist/network.html` | 576 × 470 (taller for 2–3 adapters), top-right, `top_most`, focused | Network rates and adapter history |
| `clock` | `dist/clock.html` | 384 × 492, top-right, `top_most`, focused | Month calendar and persistent timer |
| `windows` | `dist/windows.html` | 440 × 460, under the workspace button (or top-right from a popup), `top_most`, focused | Window picker: a workspace's or a process's windows (W10, W11) |

The bar opens the panels with `startWidget` on the bar's own monitor
(`src/activity-panel.ts`, offset −12px and 6px below the current bar, size clamped to the monitor). The
heights in code come from `panelHeights` in `activity-panel.ts`, not from the zpack
presets, so change both together. Storage and Network open taller than their 470 px default when they have
more tiles to show (`storagePanelHeight`, `networkPanelHeight`): one 80 px tile per drive up to six, one 160 px
tile per active adapter up to three; more scroll. For one visible drive, the bar opens Storage at 272 px high,
or 336 px when the popup is 440 px wide or narrower. Both popups have two tabs; the tile heights above get 46 px for
the tab bar (`PANEL_TABS`). On the Processes tab both open 482 px high (`PROCESS_TAB_HEIGHT`, ten rows; measured in
Edge). The bar opens them for the tab shown last (`savedPanelTab`, from the shared local storage), and switching tabs
resizes the popup's own window (`resizeActivityPanel`, keeping its top edge and stopping 18 px above the monitor's
bottom). The zpack presets use the 470 px default. A panel closes on Esc,
on blur, with its × button, or when its bar button is clicked again.

**Toggle behaviour** (`usePanelToggle` / `useCloseActivityPanel` in `activity-panel.ts`; the rules below live in
`createPanelToggle`, which `tests/panel-toggle.test.ts` covers):
- The bar and its panels share an origin, so they talk over a `BroadcastChannel('cpu-activity-panels')`.
  A panel posts `closed` when it closes; the bar posts `close` to ask one to close.
- Pressing the mouse on the bar takes focus from the panel, which closes it on blur
  *before* the click arrives. So the bar reads the state on `pointerdown`, and a panel
  that closed in the last 600 ms counts as open: the click then does not reopen it.
- Clicking a different metric while a panel is open opens the new one, and the old one closes on blur.
- A panel the bar thinks is open is asked to close and has 250 ms to answer. If it doesn't (it crashed or Zebar
  closed it), the same click opens it again, so it never takes two clicks. Opening gives up after 5 s, so a stuck
  open doesn't block the next one.
- Each bar tracks only the panels it opened itself, so with one bar per monitor, a click on the other monitor's bar still opens a panel there.

The bar's `privileges.shellCommands` allows exactly one program, the collector exe, with no
arguments. **The installed `zpack.json` uses the absolute path**
`C:\Users\<you>\.glzr\zebar\cpu-activity\zebar-cpu-collector.exe`, **while the source
`zebar-cpu/zpack.json` has the bare name `zebar-cpu-collector.exe`.** Keep the absolute
path when you deploy (or check that the relative one works first).

**Lesson from the storage popup:** in popups, guard every value that comes from a provider
(with `<Show>`) until its first output arrives. A render that throws leaves the transparent window blank.

## Code map (`zebar-cpu/src/`)

- **Pages:** one entry per widget (`bar.tsx`, `panel.tsx` for CPU, `ram-panel.tsx`, `gpu-panel.tsx`, `storage-panel.tsx`,
  `network-panel.tsx`, `clock-panel.tsx`, `settings-panel.tsx`, `windows-panel.tsx`), each with its HTML file in the pack root.
- **Data:** `collector.ts` (the collector's address, `postToCollector` / `requestMetrics`, `processWindows`, every response type),
  `metrics-feed.ts` (the one-second history feeds), `process-history.tsx` (process lists and their 2 s polling),
  `settings.ts` (settings, the shared schema, `useSettings`), `local-store.ts` (every local-storage key), Zebar's
  providers in `drives.tsx` (disk) and `network.tsx` (network), `workspace-apps.ts` (GlazeWM workspaces and their apps),
  `workspace-strip.ts` (keeping the shown workspace in view), `window-list.ts` (the window picker's rows and checks).
- **Shared parts:** `bar-cards.tsx` (every bar card), `activity-panel.ts` (opening, sizing and closing popups; the bar's
  toggle), `panel-header.tsx`, `panel-section.tsx`, `panel-tabs.tsx`, `activity-parts.tsx` (summary cells, graph
  legend), `drive-tile.tsx`, `adapter-tile.tsx`, `meters.tsx` (meters, rings, `Quantity`, `formatPercent`, `peakOf`),
  `history-graph.tsx` / `throughput-graph.tsx` / `heatmap.tsx` (canvas graphs), `heat.ts`, `bar-icon.tsx`.
- **CSS:** `widget.css` (tokens, frames, meters, chart parts; every widget), `bar.css`, `activity-popup.css` (every
  popup: frame, header, cards, tiles, tabs, form controls `popup-button` / `popup-field` / `popup-error`),
  `process-table.css`, `settings.css`, and one file per popup for what only it has.
- **Tests** (`tests/`, `npm test`) cover the pure helpers: formats, settings and the schema, the feed's sample merge,
  the bar's panel toggle, process sorting and the I/O views, network helpers, that CSS heat stops match `heat.ts`, the
  workspace strip's scroll offsets, and the window picker's rows, filter, stored target and checks.

## Visual language: Refined Steel (`src/widget.css`, `src/activity-popup.css`, `src/heat.ts`)

The bar and every popup share one steel palette and one graph language (chosen from three mockup directions on
2026-11-29; "A · Refined Steel").

- **Tokens** (`:root` in `widget.css`): surfaces `--bg #0a111b`, `--face #0f1926`, `--face-raised #132134`,
  `--edge #24364a`, `--edge-strong #3a5672`; text `--text #e4edf6`, `--text-dim #9fb1c4`, `--text-faint #6b7f95`;
  focus/selection accent `--accent #69bbe9` (glow `#8fd3ff`); graph face, faint grid, baseline and centre axis;
  controls (`--control-line`, `--control-face`, `--control-hover`, `--input-face`, `--row-hover`, `--selected-face`,
  `--selected-text`, `--scrollbar`); the heat stops CSS needs (`--heat-75`, `--heat-88`, `--heat-100`, kept equal to
  `heat.ts` by a test) and `--green` (the GPU hue, charging and the download arrow). Use a token, not a new hex value.
- **Widget hues** stay the bar's accents. `tone-storage`, `tone-ram`, `tone-cpu`, `tone-gpu`, `tone-network` and
  `tone-clock` set `--hue`. Storage and Network also set `--c1` (the hue) and `--c2` (a lighter, desaturated tone of
  it) for their two-series graphs. No pink or orange series colours remain.
- **One heat ramp** (`src/heat.ts`) for every utilisation or fullness value: `#2b6cb0` (0) → `#3fa7e0` (35) →
  `#5fd4d0` (55) → `#e6c75a` (75) → `#f08c4a` (88) → `#ff5c5c` (100). It colours the CPU heatmaps, CPU/RAM/GPU
  graph lines and fills, drive fullness rings and segmented meters, drive busy time, network link use and the GPU
  memory meter. `STRESS_FULL` (90 %) and `STRESS_BUSY` (60 %) decide when a drive is called out.
- **Popup frame** (`activity-popup.css`): chamfered steel frame, stepped header tab whose leading edge takes the
  widget hue, chamfered header buttons, an optional header callout (`PanelStatus` in `panel-header.tsx`), a summary
  row (`.activity-stats`), collapsible cards and chamfered tiles (`.activity-tile`, in `.tile-list` for Storage and
  Network). Every popup derives its colours from `--hue`, so the per-popup CSS no longer carries its own palette.
  One rule in `widget.css` draws the chamfered octagon for `.popup-frame`, the bar's controls and `.chamfer` chips,
  sized by `--cut`.
- **Graphs** (canvas, no chart library):
  - `HistoryGraph` (`history-graph.tsx`): a 0–100 % utilisation history. Area fill and 1.5 px line, both coloured by
    the heat ramp by height, a latest-value dot, a faint mid line and baseline only.
  - `MirrorGraph` (`throughput-graph.tsx`): two throughput series mirrored around a centre axis with one shared
    scale: read or download above in `--c1`, write or upload below in `--c2`. Area fill fading toward the axis,
    gaps where a reading is missing, a minimum 1–1.2 px height for any non-zero sample, and an idle series stays on
    the axis. `compact` drops the dots for the bar.
  - `SegmentMeter` and `CapacityRing` (`meters.tsx`): heat-coloured segmented meters and the bar's fullness ring.
- There are no animations besides the existing clock alarm pulse, which `prefers-reduced-motion` turns off.
- **Keyboard focus** shows the `--glow` ring (2 px, inset) on buttons, text fields and lists (`widget.css`); tabs, tiles
  and scroll regions use `--activity-accent`; check boxes keep the browser's own. Every popup closes on Esc.
- **Contrast** (WCAG 2.x, 2026-12-08): text, `--text-dim` and the accent pass AA everywhere; `--text-faint` is 4.3:1 on
  `--face` and 3.8–3.9:1 on raised faces (fails AA for small text: graph scales, other-month days, adapter times);
  control borders are 1.8–2.3:1 (under 3:1). A lighter faint (about `#7d91a7`) is in the backlog, since it changes the look.

## Bar layout (`src/bar.tsx`)

**Optional Present mode captions.** After a workspace click or window picker command completes,
`presentAction` in `collector.ts` posts a fixed event to the shared collector. A successful timer start
signals directly from the collector. Enable **Show Zebar actions** in GlazeLauncher › Present mode.
No extra polling, title, process ID or workspace name is involved. An older collector can ignore the calls.

Left: a brand mark (four dots), then the workspace buttons. Default order on the right:
paused indicator and binding-mode buttons (shown only when active) → battery →
**storage card** → **RAM** (sparkline + % ) → **CPU** (heatmap + %) → **GPU** (green sparkline + %) → tiling-direction toggle (↔/↕) →
weather (°C) → input language → **network** (connection icon and live rates) → clock (default `yyyy-MM-dd HH:mm`).

- **Settings → Bar layout** lists items in their left-to-right order. Move Battery, Storage, RAM, CPU,
  GPU, tiling direction, Weather, Input language, or Network with the arrows. Every item, tiling direction included, has a
  visibility checkbox; a hidden item keeps its place in the order. The clock stays at the far right.
- **Graph or Compact per metric card** (`metricDisplay`): the Storage, RAM, CPU, GPU and Network rows in
  Bar layout each have a Graph / Compact choice. Graph (the default) is the look described below. Compact shows only
  the icon and the value and draws no canvas: RAM, CPU and GPU %, the network download and upload rates, and for Storage each
  shown drive's letter and used % in its heat colour (letter warm when the drive is stressed). Compact Storage ignores the
  per-drive activity modes, which stay saved and are greyed out in Settings → Drives. Tooltips and popups are the same
  in both modes. On a 1920 px screen at 150 % all five compact take about 540 px instead of 1,210.
- **Weather and Input language** use the bar's chamfered frame. Weather shows a thermometer and the
  temperature in °C. The Input language row in **Settings → Bar layout** offers **Code only**,
  **Code and flag** (the default), or **Flag only**. Flag only uses a slightly larger flag.
  The flag lookup uses the keyboard layout's explicit region or the locale's default region for
  a bare language code. The flags are bundled locally with their MIT license.
  [Flag Icons](https://github.com/lipis/flag-icons/tree/v7.3.2)
- Clicking a workspace runs `focus --workspace <name>`. Clicking the tiling toggle runs `toggle-tiling-direction`.
  **Right-click a workspace** (or press the Menu key or Shift+F10 on it) to open its windows in the window picker (below;
  Settings → Workspaces, on by default). Left-click is unchanged.
- **GlazeWM command strings: never quote arguments** (see PROJECT_STATE). The bar used `JSON.stringify` here until 2026-11-27, which broke workspace clicks and the binding-mode button.
- The bar theme lives in `src/bar.css` and `src/bar-icon.tsx`: chamfered frames, consistent outline
  icons, and subtle per-widget tints. RAM is teal, GPU green, CPU blue, Storage ice blue, and Network
  violet (the cards take `--hue` from their `tone-*` class in `widget.css`). Percentages show the number with a small
  `%`. On narrow screens the middle cards scroll horizontally, and below 1040 px the bar drops Weather, below 840 px
  the battery (media queries in `bar.css`). Workspace controls have their own scroll area and the
  clock stays visible.
- **Keeping the shown workspace in view** (`keepWorkspaceInView`, on by default; `workspace-strip.ts` and
  `useWorkspaceStrip` in `bar.tsx`): when the workspace strip overflows, the bar scrolls it by the smallest amount that
  shows this monitor's displayed workspace (with 16 px to spare, or all the way to an end when that's within 16 px),
  after a workspace switch (Alt+N included), a workspace being added or removed, or a size change of the strip or a
  button (display resize, icons arriving; a scoped `ResizeObserver`). Metric updates never move it, so a manual scroll
  stays until something on the strip changes. A clipped edge fades faintly (`data-clip-start` / `data-clip-end`), and the
  vertical wheel scrolls the strip sideways while it has room in that direction (a trackpad's sideways scroll is left
  alone). Before this (W9, measured headlessly on 2026-12-12), switching to the last of ten workspaces left it hidden
  at 1280 px @150 %, 1536 px @125 % and even 1920 px @100 %. Off: the strip behaves as before.
- **Files:** `bar.tsx` holds the providers, the layout and the workspaces; `bar-cards.tsx` has every card:
  the shared `MetricCard` (RAM, CPU, GPU) with `metricTitle`, `StorageCard`, `NetworkCard`, and the Battery, Weather and
  Input language cards.
- **Battery** (`battery.ts`, `BatteryCard`): the collector's `battery` while its feed is live (`null` there hides the
  card), else Zebar's battery provider (a collector from before 2026-12-15, or the feed stale or down). Zebar's
    provider keeps the battery's Windows tag from when it started and never finds the battery again once a read fails
    (seen after sleep); its error clears the card instead of leaving the last value up. The tooltip says the state (charging, discharging,
  full, plugged in, not charging) and Windows' time left or the time to full when known.
- **Height:** Settings → Bar height sizes the native window to 34–52 logical pixels
  (38 by default). Each bar keeps its monitor's width and sizes its controls and canvases to fit.
  GlazeWM's top gap controls space reserved for tiling and is set to 54px in this install.
  [Zebar widget window permissions](https://github.com/glzr-io/zebar/blob/v3.3.1/packages/desktop/capabilities/widget.json)

## Workspace app icons

- Each workspace button shows its number and then one icon per distinct app in that workspace, sorted by name.
  Its accessible name and tooltip count repeated apps ("Workspace 12: Microsoft Edge (2 windows), Notepad").
  **Settings → Workspaces → Show how many windows an app has** (`workspaceAppCounts`, off) adds a small count beside
  such an icon.
- `src/workspace-apps.ts` maps process names to Nerd Font glyph classes (`knownApps`, grouped by kind): browsers,
  Microsoft 365 (Teams, Outlook, Word, Excel, PowerPoint, OneNote, OneDrive), AI and chat apps (ChatGPT, Claude, the
  GitHub Copilot app, Discord, Signal, Slack, WhatsApp), development tools (VS Code, Visual Studio, JetBrains IDEs,
  Docker, Git tools, Postman, PuTTY, Wireshark, Notepad++), terminals and shells, Windows tools (Explorer, Task Manager,
  Settings, Calculator, Remote Desktop, …) and media apps. `appFamilies` adds a few prefix matches when there's no exact
  entry (other JetBrains IDEs, PDF readers, archivers, database tools, Python); those keep the process name as label.
- An unknown app gets two-letter initials in a small pill instead: the first letters of its first two words
  (`ms-teams` → `MT`), or its first two letters for a one-word name.
- Live updates: it runs its own `WmClient` and subscribes to window, workspace, monitor
  and pause events, waiting 50 ms to batch bursts, then calls `queryWorkspaces` (`watchWorkspaces`, which the window
  picker reuses). If that connection drops it falls back to the Zebar glazewm provider's data.
- The icons come from `src/workspace-icons.woff2`, a **subset** of the Nerd Fonts 3.5.1
  webfont (licence in `public/workspace-icons-LICENSE.txt`), with codepoints set in
  `src/workspace-icons.css`. **To add an app you need three things: an entry in
  `knownApps`, a CSS rule with its codepoint, and the glyph in the subset font.** An
  existing glyph can be reused without touching the font. The subset is built from Nerd Fonts 3.5.1's
  `SymbolsNerdFontMono-Regular.ttf` (one 2048-unit square per glyph) with fontTools: collect every `nf-…` class in
  `workspace-apps.ts`, look up its codepoint in that release's `glyphnames.json`, write one CSS rule per class, and
  subset the font to those codepoints as woff2 (`layout_features` empty).

## Window picker (`src/windows-panel.tsx`, `src/window-list.ts`; roadmap W10, W11)

A small popup that lists windows to focus one; it never moves, closes or changes a window or a process.

- **From a workspace:** right-click a workspace button (or the Menu key / Shift+F10 on it). The picker opens under the
  button on that bar's monitor, titled "Windows on 12", with that workspace's windows in GlazeWM's order. The same
  workspace again closes it; another workspace reopens it for that one (`show` in `createPanelToggle`).
- **From a process row** (CPU, RAM, GPU, Storage and Network popups): a **Show windows** button at the end of the
  Process cell, seen on row hover or keyboard focus so the tables look as before (`processWindowList`, on). It opens the
  picker top-right ("Windows of chrome.exe"); the popup it came from closes on blur. Exact windows come first: the
  collector's `/process/windows` checks the PID together with the process's start time (sent with each CPU, RAM and
  I/O row), so a PID that another process reused never matches. Then:
  - a process with no windows of its own (a browser worker, a helper) says so and offers **All windows for this app**
    (every window whose process has the same executable name, labelled as such);
  - an ended (or reused) process says so and offers the same;
  - windows GlazeWM doesn't manage are counted ("1 more not managed by GlazeWM"); if they're all it has, it says they
    can't be focused from here;
  - if an exact list is already showing and verification fails on Enter, the picker stays open. Enter retries.
    Only a fresh positive handle match can focus that process's window.
  - GPU rows (no start time) and an older collector (404) list the app's windows by name and say so.
- **The list:** the filter field has focus; typing narrows by title, app, process or workspace (every word must match),
  ↑ ↓ PageUp PageDown move, Enter or a click focuses. Esc clears the filter, then closes. The chip left of the field
  ("Workspace 12 ×", "chrome.exe ×") or Backspace in an empty field shows every window, each with its workspace.
  Rows show the app's glyph (or initials), title, app, and minimized / floating / fullscreen / focused.
- **Enter checks first:** a fresh `queryWorkspaces`; the window must still exist and, from a workspace, still be on it
  ("Microsoft Edge moved to workspace 13."); from a process's own windows the collector is asked again. An unavailable
  reply during this second check currently allows focus. See [A9](audits/8b42967/fixes.md#a9-process-picker). Then
  `focus --container-id <id>` (no quotes) and the picker closes.
- **States:** loading, GlazeWM not answering, a workspace that isn't open any more, an empty workspace (with Show all
  windows), no match for the filter. The count and these messages are in a `role="status"` line for screen readers; the
  field is a combobox over a `listbox` with `aria-activedescendant`.
- **Live and cheap:** the picker runs its own `WmClient` with the same event subscription as the bar's icons
  (`watchWorkspaces`) only while open; no polling. The target is handed over in local storage (`windows-popup:target`,
  `local-store.ts`), checked on read (`parseTarget`); a malformed one shows every window.

## CPU, RAM and GPU (front end)

Data comes from the collector; see [`zebar-collector.md`](zebar-collector.md) for endpoints and sampling.

- **Feed** (`src/metrics-feed.ts`): polls once a second with POST, because Zebar's
  service worker caches cross-origin GETs. If the poll fails, the bar spawns the collector
  through `shellSpawn`, at most once every 6 s. Status is `starting` → `live` → `unavailable`, and the UI shows `—` when not live.
  A poll times out after 900 ms; a full window (the first fetch, a new collector or a longer history setting) gets 5 s,
  since 15 minutes of bar samples can be several hundred KB.
- **Bar**: RAM and GPU have compact heat-coloured sparklines (area and line coloured by load). The CPU
  heatmap uses spaced square cells on the heat ramp. Adjacent logical processors are grouped to fit the height.
  Each cell keeps the highest load in its group and time bucket. The GPU button follows the selected adapter;
  its tooltip shows the GPU name and temperature. It is hidden if the collector reports no GPUs.
- **The bar's feed** asks the collector for `view=bar`: the regular samples plus each second's drive and network
  rates, which draw the Storage and Network mini graphs without a second poll.
- **CPU Activity** (`src/panel.tsx`, `src/cpu-panel.css`): a stepped header and three framed cards.
  Overall CPU and the Heatmap share a frame. The heatmap shows one ungrouped row per logical
  processor, with oldest samples at left. The Logical processors card shows one history tile
  per processor and highlights the busiest. The history traces use the heat ramp
  on a fixed 0–100% scale. Each tile shows current usage and its history peak in the tooltip.
  Overall CPU, Heatmap, Logical processors, and Top Processes collapse independently and
  restore their state from the Zebar webview's local storage when reopened. The **Top Processes**
  table shows Process, PID, **Now**, **Avg**, and **Peak** for the top eight. It defaults to Avg,
  sorts by column, and refreshes every 2 s while open.
- **One process table everywhere** (`src/process-history.tsx`: `ProcessHistoryTable`, `useProcessHistory`,
  `formatShare`, `topProcesses`; CSS `process-table.css`, where each popup sets its column widths with `--pid-width`, `--value-width` and `--extra-width`; sorted-column hue in `activity-popup.css`). CPU, RAM,
  GPU, Storage and Network all show Process, PID, **Now**, **Avg** and **Peak** over the history window (the header
  says `Last 1 min`), default to Avg, sort by any column with a meter in the sorted one, and refresh every 2 s.
  Per popup: the row count (eight; RAM ten; the I/O tab ten), the value format, and an optional extra sortable column
  for what only that popup has (GPU's Dedicated memory). Each endpoint returns `{ window, processes }` with the top 40
  (GPU: 20 per adapter), so any column can be sorted on the client.
  Use this popup as the design reference for the remaining panels, including title case,
  stepped headers, and chamfered frames that group related information.
- **RAM Activity** (`src/ram-panel.tsx`, `src/ram-panel.css`): a teal stepped header and two
  framed cards. **Memory Usage** groups Used, Available, and Total with current and peak usage,
  a 20-segment heat meter of used memory and a 0–100% heat-coloured history graph. **Top Processes** shows the
  working set Now / Avg / Peak for the top ten (shared table). Both sections remember their collapse state.
- **GPU Activity** (`src/gpu-panel.tsx`, `src/gpu-panel.css`): green stepped header, adapter
  selection when there are multiple GPUs, and three framed cards with remembered collapse states.
  **GPU Usage** groups dedicated memory and its segmented heat meter, shared memory, temperature, and a 0–100%
  heat-coloured history chart with the peak. **Engines** shows a mini-graph for each engine. Clicking one
  displays its history in the larger chart, and clicking it again returns to overall load.
  **Top Processes** shows the selected adapter's top eight processes with the busiest engine's Now / Avg / Peak and
  their **Dedicated** memory (current, also sortable; the collector reads it at most every 3 s).
- CPU, RAM, GPU, Storage, Network, Clock and Settings share the steel frame, stepped header and chamfered card
  styles in `src/activity-popup.css`. Each popup only sets its hue (see Visual language). The activity
  popups share collapse controls in `src/panel-section.tsx`.
- **History length:** widgets ask for just their window with `/history?…&limit=<seconds>` and
  `/cpu|memory|gpu|io/processes?window=<seconds>`. When the window grows, the feed refetches it (`session = 0`).
  The bar heatmap and the popup matrix merge time buckets to fit their available width. Each
  bucket keeps its **peak** so short spikes stay visible. The popup preserves each processor row.

## Storage card and popup (`src/drives.tsx`, `src/storage-panel.tsx`)

- **Bar card**: one framed card with, per drive, a small capacity ring around the drive letter, heat-coloured by
  fullness. Beside it, each drive shows one of the Settings → Drives modes:
  **Activity marks** draws a 38 px mirrored mini graph (reads above the axis, writes below, shared scale across the
  card), **Live rates** shows stacked R/W speeds with fixed-width values and units, **None** (the default) shows the
  ring only. A drive that is ≥ 90 % full or ≥ 60 % busy gets a warm letter and a tinted graph.
  The hover tooltip lists free space for each drive. Clicking toggles the popup.
- **Storage Activity** (`storage-activity`): ice-blue stepped header. A red-framed header callout names the most
  stressed drive, as `E: 95% full · busy 71%` (fullest drive ≥ 90 % full, else busiest drive ≥ 60 % busy); it is
  absent when no drive needs attention. A summary row shows Free, Total, Read and Write across the shown drives.
  The **Drives** card (collapse state remembered) has a legend, the shared scale (`±100 MB/s`) and the history window
  in its heading, and one tile per drive:
  - letter chip, label, file system, a 20-segment capacity bar on the heat ramp with the used %, and
    `94 GB free of 443 GB`;
  - a mirrored read/write graph with its scale in the corner, and `idle` when the drive had no traffic in the window;
  - Busy % on the heat ramp with a 10-segment meter, then Read and Write.
  - A drive ≥ 90 % full shows a **Low space** flag and a red frame; a drive ≥ 60 % busy gets a warm frame.
  A single tile is capped at 83 px high in the side-by-side layout, giving it the same graph height as the six-drive
  view. Multiple tiles share the height, and the bar opens the popup taller for up to six drives. More drives scroll.
  At narrow widths the graph moves under the numbers and uses 56 px. **Clicking a tile opens that drive in File
  Explorer** and closes the popup.
- **Tabs** (`src/panel-tabs.tsx`, shared with Clock; styles `.popup-tabs` in `activity-popup.css`): **Drives** and
  **Processes** under the summary row, which stays on both. The popup reopens on the tab shown last
  (`storage-popup:tab` in local storage) and resizes itself when the tab changes (see the sizing note at the top).
- **Processes tab: Top I/O Processes** (`src/io-processes.tsx` and `.css`; shared with Network): the shared process
  table, ten rows, with a **Total / Read / Write** switch in the card heading (remembered, `storage-popup:io-metric`).
  Total is reads plus writes; Read and Write show only that direction's Now / Avg / Peak. Hovering a value shows its
  Read / Write split (for Peak, each direction's busiest second). The data polls only while the tab is shown. These
  are Task Manager's "I/O read/write bytes" counters: every read and write a process makes, so file, socket, pipe and
  device traffic together. The heading says so in short (`All I/O, incl. network · Last 1 min` in Storage,
  `All I/O, incl. disk` in Network; only the ⓘ below 440 px) and its tooltip explains it. Windows has no cheap
  disk-only or network-only list (see the [collector](zebar-collector.md#sampling)). The table scrolls when the screen
  is too short for the whole tab.
- **Busy %** is the collector's disk active time (100 − `% Idle Time`). With an older collector, Busy is hidden and
  the callout shows fullness only.
- **History of this design:** the first version (2026-11-27) put six loose `C | 947 GB` items on the bar.
  It looked out of place next to the framed cards, the thin bar read like a text cursor, and it was
  the widest group on the bar. It was replaced with the card and popup above, restyled on 2026-11-29.
- **Units:** capacity uses binary GB/TB labels to match Explorer. Below 10 GB one decimal, below
  1 TB whole GB, from 1 TB up TB with one decimal (`formatDriveSize`). Throughput uses decimal
  B/s through TB/s, with up to three significant digits, `0 B/s` for idle and `—` for unavailable.
- **Data:** both views get capacity from Zebar's built-in `disk` provider every 60 s. Rates and busy time come
  from the one-second collector feed: the bar from `view=bar`, the popup from `view=drives` for the selected
  history window. Graphs plot gaps when a reading is missing.
- **Opening Explorer:** Storage uses the executable in `dist/shell-paths.json` and sends one drive root to
  `shellSpawn`. Setup writes the path detected on the target to the JSON and to the Storage and Network privileges.
  The Storage privilege allows only that program with `argsRegex` `^[A-Z]:\\$` (JSON: `"^[A-Z]:\\\\$"`) (one drive
  root). Checked: the `explorer.exe` that Zebar starts hands off to Windows' COM Explorer
  factory (`explorer.exe /factory,… -Embedding`, parent svchost) and exits. So unlike the
  collector, it does **not** keep a copy of Zebar's port, and Zebar restarted cleanly with a
  drive window open.
- Example: with six drives where one is 98 % full, that drive's ring and letter turn warm on the bar, its tile shows
  Low space with a red frame, and the header callout names it.

## Network (`src/network.tsx`, `src/network-panel.tsx`)

- The Network card defaults to the last position before the clock. It shows a Wi-Fi, Ethernet, or
  disconnected icon, a mirrored mini graph of total download (above) and upload (below), and the current rates in bits
  per second stacked as `↓` download above `↑` upload, in the same small fixed-width rows as a drive's Live rates
  (`RateRow` in `src/rate-rows.tsx`, shared by both cards; `↓` is green and `↑` orange, `--rate-down` / `--rate-up`
  in `bar.css`, while a drive's R and W take `--c1` / `--c2`). Compact shows the same pair
  without the graph. Both rates and the link name are also in the tooltip. The default physical
  interface sets the icon when known, with Ethernet taking
  precedence when the default route does not match an active physical adapter. The Wi-Fi SSID is in the tooltip.
- A small badge beside the link icon shows Windows' internet status in Graph and Compact mode. A green dot means
  internet available, a red circle with a minus means no internet access, and a gray ring means status unavailable.
  The tooltip and the button's accessible name include the status. Toggle it under **Settings → Network → Show
  internet status on the bar**.
- **Network Activity** (`network-activity`): violet stepped header with a callout for the default connection and
  its link speed (`● Ethernet 2 · 1 Gb/s`). A summary row shows Download, Upload, Peak (the highest total rate in
  the window) and the number of active adapters. The **Adapters** card (collapse state remembered) has a legend,
  the shared scale and window, and one tile per active adapter: name, link-speed chip, local IP and SSID, the Copy
  IP and Settings buttons, a mirrored download/upload graph with a time axis, and Down, Up, **Link use** (the busier
  direction as a share of its link speed, on the heat ramp with a 10-segment meter) and the adapter's Peak.
  Download and upload are two tones of the violet hue. The bar opens the popup taller for two or three adapters.
  **Adapters** and **Processes** tabs, as in Storage: the Processes tab is the same Top I/O Processes list (see
  Storage), with its own remembered tab and Total / Read / Write choice (`network-popup:…`).
- The collector reports only active (up, connected) Wi-Fi and Ethernet adapters, so disconnected adapters are not
  shown. Link speed and link use are hidden when the driver reports no speed or the collector is older.
- Each adapter has a **Copy IP** button for the displayed address and a Windows Settings shortcut.
  Copy is unavailable when Zebar has no address for that adapter. The shortcut opens Wi-Fi or
  Ethernet Settings, or Advanced Network Settings when more than one active adapter shares that
  type. The Network widget's manifest allows Explorer to open only those three Settings URIs.
  [Windows Settings URIs](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings#network-and-internet)
- The collector samples traffic and link speeds and maintains the history. Zebar's existing `network` provider
  supplies the default interface, local IP addresses and the SSID. Network is enabled by default in Settings.

## Clock, calendar and timer (`src/clock-panel.tsx`, `src/clock.css`, `src/clock.ts`, `src/timer.ts`; collector side in `native/timer.rs`)

- The far-right clock button opens the 384 × 492 Clock popup on the bar's monitor with Calendar selected.
  A slate-blue stepped header has the shared Settings and close buttons. Below it, a framed
  card centers the local time with seconds above the full date. Calendar and Timer use
  the shared icon tabs (`panel-tabs.tsx`; Clock always opens on Calendar) and chamfered cards. Calendar shows six weeks with Today highlighted and
  month controls above the grid.
- The default ISO date is centered above the time on the bar. Only a format that starts with `yyyy-MM-dd ` gets the
  date on its own line (`clockParts` in `bar.tsx`); every other format shows on one line. Timer progress sits under
  the separate countdown.
- Timer offers immediate 5, 10 and 15 minute presets and a custom duration in hours/minutes (up to 999 h 59 min). There is one active timer across all bars. The digits count down while the progress line fills from left to right as time elapses. Cancel from the Timer tab.
- At expiry, the clock briefly pulses when motion is enabled and the elapsed line turns amber. The collector plays a Windows chime about every four seconds until dismissal. Turn off **Repeat timer chime until dismissed** in shared Settings under **Clock** for a single chime. Click a clock button or Dismiss timer in the Timer tab to silence and clear it.
- `/history` carries timer state to each bar on its existing feed. The open popup reads `/timer` once and listens for actions over a BroadcastChannel. The display uses Zebar's date provider for ticks and does not send per-second timer requests. Persistence is described in the collector doc.

## Settings (`src/settings.ts`, `src/settings-panel.tsx`; storage in `native/settings.rs`)

- **Why our own popup:** Zebar 3.3.1's pack editor (Settings → Custom packs → pack) can't hold
  custom options. A widget's config is only placement presets, privileges and caching (`WidgetConfig` in
  `node_modules/zebar/dist/index.d.ts`).
- **Opening it:** the gear button in the shared popup header (`src/panel-header.tsx`). The popup you came from closes on blur. Settings closes on Esc, on blur or with ×.
  It uses the same steel frame and stepped header as the other popups; its sections scroll inside the frame.
- **Options** (all detected at runtime, nothing specific to this PC):

  | Setting | Values | Default | Effect |
  |---|---|---|---|
  | `clockFormat` | Luxon format preset or custom string | `yyyy-MM-dd HH:mm` | Date and time on the bar. Settings includes a live preview and a syntax tooltip |
  | `repeatTimerChime` | boolean | `true` | Repeat the expiry chime until dismissal. Off plays it once |
  | `historyMinutes` | 1, 5, 10, 15 | 1 | Window for every graph, heatmap, "N ago" label and every process list's Avg/Peak |
  | `barHeight` | 34–52 logical pixels | 38 | Height of the Zebar bar on every monitor |
  | `bar.storage/ram/cpu/gpu/network/weather/language/battery/tilingDirection` | booleans | all `true` | Which cards and indicators the bar shows. A missing key (older files and profiles) means shown. At least one of the five activity cards stays enabled for access to its popup |
  | `barOrder` | ordered item IDs | Battery, Storage, RAM, CPU, GPU, tiling direction, Weather, Input language, Network | Order of the configurable items on every bar |
  | `metricDisplay` | `storage/ram/cpu/gpu/network` → `graph` or `compact` | all `graph` | Graph or Compact per metric card (see Bar layout) |
  | `showInternetStatus` | boolean | `true` | Show the internet badge and its status text on the Network card |
  | `keepWorkspaceInView` | boolean | `true` | Scroll an overflowing workspace strip to keep the shown workspace in view, fade clipped edges, wheel it sideways (Bar layout) |
  | `workspaceWindowList` | boolean | `true` | Right-click (or the Menu key) on a workspace opens its windows in the window picker |
  | `workspaceAppCounts` | boolean | `false` | A small window count beside a repeated app's icon on the workspace buttons |
  | `processWindowList` | boolean | `true` | A Show windows button on the popups' process rows |
  | `languageDisplay` | `code`, `codeAndFlag`, `flag` | `codeAndFlag` | How the Input language card displays the active keyboard layout |
  | `batteryDisplay` | `both`, `number`, `icon` | `both` | What the battery card shows: icon and number, number only, icon only |
  | `drives` | letters or `null` | `null` = all | Drives in the storage card **and** popup. `null` shows every drive. Once one is hidden the list holds every letter A–Z except the hidden ones (`toggledDrives`), so a hidden drive stays hidden while unplugged and new drives still show. Showing every drive again saves `null` |
  | `driveActivity` | drive letter → `marks` or `rates` | empty | Bar activity display per drive: `marks` is the mirrored read/write mini graph, `rates` the live speeds. Missing letters are **None** (ring only). Hiding a drive keeps its activity preference |
  | `gpuAdapter` | adapter name or `null` | `null` = most video memory | GPU the bar's GPU card follows. The GPU popup also opens on that tab |

  `barHeight`, `bar`, `barOrder`, `metricDisplay`, `batteryDisplay` and `languageDisplay` are kept **per screen setup**
  (below); the rest are shared.

- **Screen profiles:** the collector reads the connected monitors (count, resolution and scaling) and keeps one bar
  layout and height per screen setup, so docking to three screens and undocking each bring back their own layout
  (for example the battery hidden when docked). Every change made in Settings saves to the active setup's profile.
  A setup seen for the first time starts as a copy of the layout in use. The bars switch within about 6 s of the
  screens settling. Details: [collector](zebar-collector.md#screen-profiles-screensrs-settingsrs).
  The **Screen profile** section at the top of Settings shows the active setup by name (`1 screen: 1920×1200 @150%`)
  and lists the other remembered setups with their last-used date and a **Delete** button (the active one can't be
  deleted; a deleted setup starts again as a copy next time). Profiles can't be renamed. If the screens change while
  Settings is open, the next change is refused, Settings reloads the new setup's profile and says so.
  With an older collector the section says the layout applies to every setup.

- **Live updates:** every `/history` response carries `settingsVersion`. Every widget's history feed
  passes it to `useSettings().sync`, which refetches when it changes, so changes apply within about 1 s, to the bar and
  to any popup that is open. Settings itself reloads after each save.
- **Start-up:** every widget starts from the last settings seen, cached in the webview's local storage
  (`cpu-activity:settings`; every local-storage key is listed in `src/local-store.ts`), so the bar doesn't flash the default layout while the collector starts. With no cache
  (the very first start) the configurable cards wait up to 3 s for the collector, then show the defaults.
- **Repaired files:** when the collector had to repair `settings.json` or couldn't read it, Settings shows its notice
  at the top (see [collector](zebar-collector.md#settings-storage-settingsrs)).

## Build and deploy

The repo has no deploy script. These steps were worked out from the files present:

```powershell
cd zebar-cpu        # from the repository root
npm install --cache .npm-cache      # once; earlier runs used this cache flag
npm run build                       # tsc --noEmit && vite build -> dist/
npm test                            # front-end unit tests (tests/*.test.ts; node:test + Vite's esbuild)
cargo test --offline                # collector tests
cargo clippy --all-targets --offline  # must report no warnings
cargo build --release --offline     # -> target\release\zebar-cpu-collector.exe (crates are in the local cache)
```

Then **replace** the installed `dist\` as a whole: move the old one aside as
`dist.before-<change>-<timestamp>` and copy the new `dist\` in, so all widget HTML files and
their assets stay in step. Copy `target\release\zebar-cpu-collector.exe` only if it changed
(see the collector doc: stop it and copy in a retry loop).
Keep the installed `zpack.json` (see the absolute-path note above); when you add a
widget, add it to both the installed and the source `zpack.json`. The panels load fresh each time they open. The bar
and any `zpack.json` change need a Zebar restart:

```powershell
Stop-Process -Name zebar -Force; Start-Sleep -Seconds 3; Start-Process zebar
```

The [air-gapped installer](../installer/README.md) takes Zebar widget updates
as local bundles. A UI-only release carries the full Vite `dist/` and declares its required Zebar and collector
versions. A new widget entry needs the matching `zpack.json`, rendered with the destination paths. A change to the
collector API needs both the UI and the matching collector in one bundle. The installer should back up the release
files together, restart Zebar after swapping them, and preserve the user's settings, profiles and timer.

**If the bar is ever a grey strip after a restart**, Zebar couldn't start its widget server
on `127.0.0.1:6124`. Check which PID owns it with
`netstat -ano | findstr "LISTENING" | findstr "127.0.0.1:6124"`. The known cause (the collector
inheriting the socket) was fixed on 2026-11-27, and a restart with the collector still running was
checked afterwards. If it comes back, look for another child process of Zebar holding the port.

**Testing note:** while driving the desktop with computer-use, popups sometimes close between steps because the tool
changes window focus, and the popups close on blur. A focus log confirmed that a real click inside a popup keeps focus.
Don't mistake this for a widget bug. The native desktop tool does not expose the Zebar bar windows.

## Known issues and unverified

Check the three Present mode captions with matching builds on a real bar. A focus caption means
the GlazeWM command returned successfully. It does not verify the final foreground window.

- **Process verification.** [A9](audits/8b42967/fixes.md#a9-process-picker) has a simulated collector outage test. Check retry in a running picker during a collector outage. A live wrong-window focus has not been observed.
- **Battery (2026-12-15):** deployed on 2026-12-15 (`dist\` and the collector); the live collector's `battery.percent`
  matched `GetSystemPowerStatus` and the root\wmi capacity (32%, discharging). Windows gave no time-left estimate on this
  laptop then, so the tooltip shows none. The card itself after a Zebar restart, a sleep and resume, plugging in and
  unplugging still need a look (backlog, Check by hand).
- **W9–W11 (2026-12-12)** were checked with unit tests and headless Edge (the real bar and popup pages with stubbed
  Zebar, GlazeWM and Tauri and a fake collector; screenshots and measurements of the strip, the picker's states and a
  process row). **Deployed on 2026-12-12** (`dist\`, the collector and the `windows` entry in the installed
  `zpack.json`); the new collector answered every endpoint and the smoke check passed, and `/process/windows` matched
  GlazeWM's own window handles for Edge, the GitHub app and Explorer. The bar still ran the previous `dist\` until
  Zebar restarts. Open after the restart: the Menu key and Shift+F10 reaching a workspace button (the bar window
  must have focus), the picker's placement under the button on a second monitor and at 125 % / 150 %, a real
  `focus --container-id` for a minimized and a floating window, Show windows on a browser worker, an elevated app and a
  service, and the Settings popup's new Workspaces section.
- **Going back:** the picker opened from a process row doesn't return to the popup it came from; Esc just closes it.
- The internet badge still needs a hands-on check in Zebar with a Wi-Fi or Ethernet link whose internet access
  has dropped. Windows decides when its status changes.
- The 2026-12-11 build is deployed. The restarted bar and collector reported an active adapter and internet access.
- The 2026-12-09 build passed screen placement and feed checks at home. Live popup interaction
  and accessibility checks remain in the backlog.
- **The 2026-12-07 polish** (see the change log) was deployed on 2026-12-08 (`dist\` and the collector together); the
  live checks after a Zebar restart are still open (backlog, Check by hand). Before deploying, every widget was compared in
  a headless harness (real pages, stubbed Zebar and a fake collector) before and after: screenshots of 24 cases (bar
  graph, compact and narrow; every popup at 576 px and 420 px; Processes tabs; the Timer tab; a Settings notice) and
  the rendered DOM were identical. Live checks: a popup tab switch resizes the window, CPU / RAM / GPU
  follow a History change made while they are open, and the collector's log stays free of process-list damage.

- **The shared process tables and the Storage / Network tabs** were checked by tests, an Edge mockup of the
  Processes tab at 576 and 420 px (482 px high, nothing cut but long names), `tsc`, and all four live process
  endpoints. Not yet seen in the live popups (the desktop tool can't see Zebar windows): the tabs and the window
  resizing on a tab switch, the RAM and GPU tables, and the Clock tabs after moving onto the shared component.
- Offline installation and widget-only upgrades still need clean Windows 10 and 11 VM tests.
- The single-drive Storage layout passed headless Edge checks. Installing the 1.0.3 widget update on the
  Windows 10 1809 guest and checking the actual popup are pending. Hyper-V denied VM access from this session.
- **Home rollout:** the new pack and collector are running and serving the profile and live metrics. Docking, battery,
  and popup interaction checks remain in the backlog.
- **Review fixes (2026-12-02)** were deployed and checked live on the one-screen laptop. The new collector loaded the
  existing `settings.json` without repair (only the active profile's `lastUsed` changed, as on every start). Live
  endpoints: the bar view, the preflight with `Content-Type`, 403 for a foreign Origin, process lists, the timer. By the
  user, after a full Zebar restart: the bar showed the saved layout at once, every popup opened and closed with one
  click, the Network adapter graphs show their scale, and Settings saved and applied a change. Not checked by hand: a
  damaged `settings.json` (covered by tests), a popup that crashed (the one-click reopen), a GPU driver reset, and
  hiding a drive while another is unplugged.
- During the hand check two bar settings changed without the user meaning to (RAM Compact → Graph, Network hidden,
  later shown again). Only a change in Settings saves, so this was most likely a stray click while testing; the
  backup above has the earlier values. Worth watching for.

- **Screen profiles** were checked by Rust tests, headless Edge mockups of Settings (one, three and no profiles, a
  stale save, 420 px) and live on the one-screen laptop only. Docking to three screens and back, the switch timing and
  Delete in the live popup still need a check by hand. Popups already open when the screens change keep their old
  settings until reopened.

- **Graph / Compact** was checked on the live bar by switching all five cards through the collector's save endpoint
  (the same call the Settings window makes) and back. The Settings window's new selects were checked only in headless
  Edge mockups. Mixed modes and a second monitor weren't checked live.
- **The Refined Steel front end needs the 2026-11-29 collector.** With an older collector the bar's Storage and
  Network mini graphs stay flat (no `view=bar` rates), drive Busy is hidden and adapter link speed and link use are
  hidden. Everything else works. Deploy the new `dist\` and collector together.
- The Refined Steel restyle was checked in headless Edge against fake data (bar at 34, 38 and 48 px; Storage with
  1, 3 and 6 drives; Network with 1 and 2 adapters and at 420 px; CPU, RAM, GPU, Clock, Settings), not yet on the
  live bar or with real disk busy time and Wi-Fi link speeds.

- Changing bar height does not change GlazeWM's top gap. Adjust the gap separately for a different tiling margin.
  [Bar improvements](backlog.md#zebar-theme-and-layout) tracks automatic spacing and visual hints.
- Larger CPU counts scroll within the heatmap and processor grid. On short displays, CPU Activity,
  RAM Activity, and GPU Activity can scroll as a whole to reach the bottom of the process table.
- Storage and Network Activity keep their headers visible when their drive or adapter lists scroll.
- On narrow screens, Network scrolls with the other configurable cards.
- Input language falls back to its code in either flag mode when the locale has no matching bundled flag.
- Zebar provides the SSID for the default Wi-Fi interface. Other active Wi-Fi adapters still show
  traffic history and any local addresses the provider supplies.
- Windows Settings documents network links by connection type. Where several adapters share a
  type, choose the specific adapter in Advanced Network Settings.
- Browser checks confirmed six drive rings and one Live rates readout fit at 1280 × 34 px in the test layout.
  All six Live rates readouts fit at 1920 × 38 px. Check how many simultaneous readouts fit on narrow
  native bars with several workspaces.
- Clock shows the full month grid at its default size and scrolls on shorter viewports in the
  browser check. Native popup placement and dismissal on both monitors and the desktop
  chime still need verification.
- The installer uses the exact Explorer path on the target. The raw Vite build and source manifest default to
  `C:\Windows\explorer.exe` for manual installs. A manual install on another drive needs matching paths in
  `dist/shell-paths.json` and `zpack.json`. Setup's alternate-drive test passed. Opening both actions on a live
  alternate-drive guest still needs verification.
- The panel toggle has only been tested with the bar on the primary monitor. The other monitor's bar should behave the same way (each bar tracks its own panels), but that hasn't been checked.

## Backups

2026-12-19 · Present mode backups in the installed pack are `dist.before-present-20261219-163150`
and copies of the collector executable, settings.json and timer.json ending in `.before-present-20261219-163150`.

- Home deployment on 2026-12-19. The previous widgets are in `dist.before-discovery-20261219-154138` in the installed pack.

- The 8b42967 audit and source fixes made no live changes and needed no backup.
- At home, `dist.before-office-20261217-20261219-093834` holds the widget output before the 2026-12-17 office release. The
  collector, its settings and the installed `zpack.json` have copies with the same suffix.
- `dist.before-battery-20261215-181620` holds the widget output before the battery fix. The collector and settings were
  backed up next to their originals with the same suffix (`settings.before-battery-20261215-181620.json`).
- `dist.before-bar-workflows-20261212-182504` holds the widget output before W9–W11. The collector, settings and the
  installed `zpack.json` were backed up next to their originals with the same suffix
  (`settings.before-bar-workflows-20261212-182504.json`).
- `dist.before-internet-status-20261211-201813` holds the previous widget output. The collector and settings
  were backed up next to their originals with the same suffix.
- At home, `dist.before-settings-search-20261209-212547` holds the previous widget output. The collector, timer,
  installed manifest and settings were backed up next to their originals with the same suffix.
- `.glzr\zebar\cpu-activity\dist.before-a11y-20261208-005228`, `zebar-cpu-collector.exe.before-a11y-20261208-005228`
  and `settings.before-a11y-20261208-005228.json`: installed pack, collector (unchanged) and settings before the
  accessibility fixes.
- `.glzr\zebar\cpu-activity\dist.before-zebar-polish-20261208-002253`,
  `zebar-cpu-collector.exe.before-zebar-polish-20261208-002253` and `settings.before-zebar-polish-20261208-002253.json`:
  installed pack, collector and settings before the 2026-12-07 polish.
- `.glzr\zebar\cpu-activity\dist.before-process-tables-20261205-153932` and
  `zebar-cpu-collector.exe.before-process-tables-20261205-153932`: installed assets and collector before the shared
  process tables and the Storage / Network tabs.
- `.glzr\zebar\cpu-activity\dist.before-io-history-20261205-152613` and
  `zebar-cpu-collector.exe.before-io-history-20261205-152613`: installed assets and collector before the I/O lists
  got Now / Avg / Peak.
- `.glzr\zebar\cpu-activity\dist.before-io-processes-20261205-151853` and
  `zebar-cpu-collector.exe.before-io-processes-20261205-151853`: installed assets and collector before the Top I/O
  Processes card.
- `.glzr\zebar\cpu-activity\dist.before-single-drive-height-20261205-134220` holds the widget assets from before
  the compact Storage popup was deployed.
- `.glzr\zebar\cpu-activity\dist.before-office-release-20261204-232749` holds the previous widget build. Before the
  upgrade, the collector, both Zebar settings files, `timer.json`, and `zpack.json` were copied next to their originals
  with the suffix `.before-office-release-20261204-232749`.
- Older backups (2026-11-27 to 2026-12-02, one per deployed change) follow the same pattern in the pack folder:
  `dist.before-<change>-<yyyyMMdd-HHmmss>`, `zebar-cpu-collector.exe.before-<change>-…`, `settings.before-<change>-….json`
  and `zpack.json.before-<change>-…`, plus the original starter-pack Zebar settings
  `.glzr\zebar\settings.before-cpu-activity-20261127-111335.json`. They can be deleted once the current release is
  checked; the change log below says what each change was.

## Change log

### 2026-12-19
- Prioritized narrow screens, secondary displays and window picker checks in `docs/backlog.md`.
  Collector feedback, discovery, performance, docking, battery and spacing remain follow-ups.
  Documentation only. No live changes or backup needed.
- **Deployed Present mode at home.** Swapped the complete dist folder and collector, then restarted Zebar
  through GlazeWM. All 309 widget files matched the build. Verified both monitor bars, collector responses
  and preservation of the manifest and settings. Only the screen profile's lastUsed timestamp changed.
- **Present mode.** `src/bar.tsx`, `src/windows-panel.tsx` and `src/collector.ts` send optional workspace
  and window signals through `native/server.rs`, which also handles timer starts. All 46 widget tests and
  the production build passed. Check live captions during a demo.
- **Deployed A9 at home.** Verified the production files and swapped the complete `dist` folder. Restarted
  Zebar through GlazeWM. The same collector kept running. Confirmed both local listeners on ports 6124
  and 6128. The installed manifest and settings stayed in place.
- **Process selection.** `windows-panel.tsx` checks the target across awaits and `window-list.ts` requires proof of ownership
  before focusing an exact process selection. Added an outage test in `window-list.test.ts`. All 46 tests and the
  production build passed. Live retry still needs a check.
- [Release audit](audits/8b42967/README.md) recorded the process verification gap here and in the backlog.
  All 45 widget and 56 collector tests passed. Both bars passed placement checks. Live picker testing is pending.
- **Deployed the 2026-12-17 office widgets and collector at home** (W9–W11 and the battery card). All 45 widget tests
  passed and the build succeeded. The installed `zpack.json` gained the `windows` widget, keeping its absolute paths. Zebar
  restarted with a bar on both monitors. The window picker wasn't opened by hand.

### 2026-12-15 (battery card out of sync)
- **Bug:** the battery card said 80%, discharging, for hours while Windows said 38%. Zebar 3.3.1's battery provider
  (`providers/battery/battery_provider.rs`) finds the battery once and refreshes it through the `starship-battery`
  crate, which keeps the battery's Windows tag from that first read (`platform/windows/device.rs`). Most likely Windows
  gave the battery a new tag when it came back after sleep (Zebar ran from 11:12, the PC resumed at 15:11); every
  refresh then fails, and the provider never looks for the battery again. Failures arrive as `onError`, which the bar
  didn't handle, so the last good value stayed.
- **Fix:** the collector reports the battery from Windows every second ([collector](zebar-collector.md#change-log));
  the bar shows that (new `battery.ts`: `liveBattery`, `pickBattery`, `batteryTitle`; `metrics-feed.ts`, `bar.tsx`,
  `BatteryCard` in `bar-cards.tsx`) and falls back to Zebar's provider only without it; a Zebar error now hides the card.
  The card looks the same; the tooltip has the right state words and the time left or to full.
- Tests: `tests/battery.test.ts` (collector first while live, fallback when stale or old, no battery, tooltips, times).
  45 widget tests and `npm run build` passed. Deployed the same day; the bar uses it after a Zebar restart.

### 2026-12-12 (bar workflows W9–W11)
- **W9, keep the shown workspace in view:** reproduced first in headless Edge (ten workspaces; after a switch to the last
  one it stayed hidden at 1280 px @150 %, 1536 px @125 % and 1920 px @100 %). New `workspace-strip.ts` (offsets, clipped
  edges, wheel; tests with fractional bounds, no overflow, a clipped last item and resizes) and `useWorkspaceStrip` in
  `bar.tsx`; fades in `bar.css`. After: visible in every case, a manual scroll survived the metric feed, the wheel
  scrolled sideways, a resize re-revealed it.
- **W10, a workspace's windows:** new `windows` widget (`windows.html`, `windows-panel.tsx` / `.css`, `zpack.json`,
  `vite.config.ts`), `window-list.ts`, right-click / Menu key on workspace buttons (`bar.tsx`), `show` and placement
  under a button in `activity-panel.ts`, `watchWorkspaces` and app counts in `workspace-apps.ts`, the count badge in
  `workspace-icons.css`.
- **W11, a process row's windows:** Show windows in `process-history.tsx` (`process-table.css`) for CPU, RAM, GPU,
  Storage and Network; `processWindows` in `collector.ts`; process mode in the picker. Collector side in
  [zebar-collector.md](zebar-collector.md#change-log).
- New shared settings `keepWorkspaceInView`, `workspaceWindowList`, `workspaceAppCounts`, `processWindowList`
  (`settings.ts`, `settings-schema.json`, `native/settings.rs`) in a new Settings → Workspaces section.
- 41 widget tests, 50 collector tests, Clippy, `npm run build` and `installer\Test-Setup.ps1` passed. Not deployed;
  live checks in the backlog. The launcher's Help (F1) doesn't list these bar features yet (backlog).

### 2026-12-11
- Added the internet status badge to the Network card (`bar.tsx`, `bar-cards.tsx`, `bar.css`, `metrics-feed.ts`)
  and a default-on, shared switch (`settings-panel.tsx`, `settings.ts`, `settings-schema.json`). The widget build
  and 26 tests passed. Deployed the widgets and collector together, restarted Zebar, and checked the online feed.
  The outage and live Settings checks are in the backlog. See the [collector change](zebar-collector.md#change-log).

Newest first. Covers the whole pack, front end and collector.

### 2026-12-09
- **Deployed the office widget pack and collector at home.** `npm ci`, the build, and all 26 frontend tests passed.
  The smoke check found the bar at the top of each display and verified the shared collector's feeds.

### 2026-12-08 (smoke check)
- `installer\diagnostics\Smoke-Check.ps1` checks the live bar without a person: every collector endpoint answers with the
  right shape (403 for another origin, 404 for an unknown path), `collector.log` has no process-list damage since the
  collector started, the active screen profile is among the remembered ones, and every monitor has a bar window at its top
  edge that GlazeWM doesn't manage ([installer/README.md](../installer/README.md#smoke-check)). The popups, the look and
  docking stay in the backlog's Check by hand. No pack code changed.

### 2026-12-08 (accessibility)
- From an accessibility and usability review (the pack already had labels, roles, tab lists with arrow keys and Esc on
  every popup): text fields and lists get the same keyboard focus ring as buttons (`widget.css`), and the bar's Paused and
  binding-mode buttons say what a click does (`bar.tsx`, `title`). `npm run build` and `npm test` pass; `dist\` deployed
  (collector unchanged); the focus ring and tooltips need a look after a Zebar restart. Contrast findings are under
  Visual language and in the backlog.

### 2026-12-07 (polish review)
- **Review and fixes** (user request: "make sure our code is not scrambled and maintainable and presentable"). No
  visible change: screenshots and the rendered DOM of every widget are identical before and after (see Known issues).
- **Behaviour:** CPU, RAM and GPU Activity follow settings changes while open, like Storage and Network.
- **Structure:** `collector.ts` (collector access and response types, out of `metrics-feed.ts`), `local-store.ts`
  (local-storage keys and helpers), `activity-parts.tsx` (`StatCell`, `GraphLegend`), `drive-tile.tsx` and
  `adapter-tile.tsx` (the Storage and Network tiles; both panels are about 110 lines now), `StorageCard` and
  `NetworkCard` in `bar-cards.tsx` (`bar.tsx` 349 → 304 lines), `usePanelTab` resizes through `onChange`,
  `useSettings().historySeconds`, `formatPercent` / `peakOf` (`meters.tsx`), `networkTotals` / `networkScale` /
  `networkPeak` (`network.tsx`), `GearIcon`, `createPanelToggle` (the toggle's logic, testable). Dead code removed
  (`useMetricsFeed`'s `startCollector`, `DEFAULT_HISTORY_SECONDS`, `.bar-stat`, overridden `.panel` and
  `.close-panel` rules).
- **CSS:** `settings.css` and `process-table.css` split out of `widget.css`; control-colour and heat tokens; generic
  `popup-button` / `popup-field` / `popup-error` classes replace the `clock-*` ones Settings borrowed (Settings no longer
  loads `clock.css`); shared `.tile-list`, `.tile-graph`, `.tile-meter`; process-table columns as variables; one
  chamfer rule.
- **Schema:** clock-format rules (length and shared examples), GPU engine order and drive-activity modes are in
  `settings-schema.json` and checked on both sides. Clock tab ids are lower case.
- **Tests:** 26 front-end tests (new: the panel toggle, sample merge, collector path, process sorting, I/O views,
  network helpers, heat tokens) and 47 collector tests. Collector side: [zebar-collector.md](zebar-collector.md#change-log).
  Deployed on 2026-12-08: the bar restarted the new collector at once, every endpoint answered and an unknown path
  returned 404; `settings.json` was kept as it was. Live popup checks after a Zebar restart are pending.

### 2026-12-05 (one process table, Storage and Network tabs)
- **Every process list is the same table** (user request: add the I/O list's features to all process lists unless
  specific to a popup). RAM (`ram-panel.tsx`) and GPU (`gpu-panel.tsx`) now use `ProcessHistoryTable`: Now / Avg /
  Peak over the history window, sortable, with GPU's Dedicated memory as an extra sortable column. RAM's section is
  "Top Processes" (was "Top 10 Processes"). The table got `rows`, `empty` and `extra`; `formatShare` and
  `memory-format.ts` are shared; the sorted-column hue is one rule in `activity-popup.css`.
- **Storage and Network have tabs** (user request: read and write separately, with a tab like the Clock's for room):
  new `panel-tabs.tsx` (also used by Clock now; its tab CSS moved from `clock.css` to `activity-popup.css`), a `list`
  icon in `bar-icon.tsx`. The I/O list moved to a Processes tab with a Total / Read / Write switch and ten rows
  (`io-processes.tsx` and `.css` rewritten; the card no longer collapses). `activity-panel.ts` sizes the popups per
  tab (`PANEL_TABS`, `PROCESS_TAB_HEIGHT`, replacing the I/O card constants) and adds `resizeActivityPanel`;
  `bar.tsx` passes the saved tab. Collector side: [zebar-collector.md](zebar-collector.md#change-log). 16 front-end
  and 39 collector tests pass. Deployed `dist\` and the collector, restarted Zebar; live popup check pending.

### 2026-12-05 (I/O lists with history)
- **The I/O lists work like CPU's** (user request: "as though it all from the same whole"): Now, Avg and Peak over the
  history window, sortable, PID, top eight, with the Read / Write split in the value tooltips. New
  `src/process-history.tsx` holds the table and polling for CPU, Storage and Network; `panel.tsx` uses it (its section
  is now "Top Processes", title case like the others) and `io-processes.tsx` was rewritten on it. `.cpu-process-table`
  rules in `widget.css` became `.history-process-table`; `io-processes.css` sets the wider rate columns. The card's
  height is unchanged (246 px measured). Collector side: I/O history window
  ([zebar-collector.md](zebar-collector.md#change-log)). 16 front-end and 35 collector tests pass. Deployed `dist\` and
  the collector, restarted Zebar; live popup check pending.

### 2026-12-05 (top I/O processes)
- **Added Top I/O Processes to Storage and Network** (user request, from the backlog's "Top 10 disk processes"):
  new `src/io-processes.tsx` and `src/io-processes.css`, used by `storage-panel.tsx` and `network-panel.tsx`;
  `activity-panel.ts` and `bar.tsx` open both popups taller for it; collector side in
  [zebar-collector.md](zebar-collector.md#change-log). The user chose Task Manager's all-I/O counters over a
  disk-only or network-only list, shown in both popups with a tooltip on the caveat. Updated the popup height test;
  16 front-end and 35 collector tests pass. Deployed `dist\` and the collector, restarted Zebar. Live popup check pending.

### 2026-12-05
- **Fixed the single-drive Storage graph height** in `src/storage.css`, `src/activity-panel.ts`, and `src/bar.tsx`.
  Updated the popup sizing test in `tests/formats.test.ts`. The build, 16 tests, and headless layouts passed.
  Edge measured a 67 px single-drive graph and the same two- and six-drive layouts as 1.0.2. Deployed the assets
  and restarted the local bar. Verified the offline update from `installer/out/vm-media/GlazeDesktop-Widgets-1.0.3-Transfer.iso`
  with the installer plan. The guest install and live popup check are pending.
- **Resolved Explorer during offline setup** in `installer/Setup.psm1` and shared the local path reader in
  `zebar-cpu/src/explorer.ts` between Storage and Network. Setup replaces the path config and manifest together,
  using the existing bundle backup and rollback. Alternate-drive staging passed. Live actions are pending.
- **Added Zebar widget-only bundles** in `installer/`, with a full `dist` swap and version checks. Setup seeds the
  height, metric style and weather setting. The bar creates the weather provider only while the saved setting
  enables it. The widget build, tests and bundle plan passed. Windows 10 and 11 offline upgrade checks are pending.

### 2026-12-04
- **Deployed the office Zebar pack at home** from `zebar-cpu/dist/` with the matching collector. The frontend build and
  all 16 tests passed. Verified that Zebar and the collector were listening, the active profile and bar metrics were
  available, and the installed `zpack.json` matched its backup.

### Earlier history (summary)

Details of these changes are in the Git history (`git log -- zebar-cpu docs/zebar.md`).

- **2026-12-02:** the Network card shows both rates with coloured arrows (`RateRow`); Graph or Compact per metric
  card (`metricDisplay`); screen profiles (bar layout and height per screen setup, kept by the collector); tiling
  direction can be hidden; review fixes: front-end tests (`npm test`), `bar-cards.tsx` and the shared settings schema,
  hidden drives stay hidden while unplugged, a crashed popup reopens with one click, cached settings at start-up,
  canvas colours read once per size.
- **2026-11-29:** the Refined Steel look for the bar and every popup (tokens, one heat ramp in `heat.ts`, heat-coloured
  graphs, `MirrorGraph` for two-series rates, segmented meters, summary rows and tiles in Storage and Network); drive
  busy time, link speeds and `view=bar` in the collector; the battery became a movable card with display choices;
  about 50 workspace app icons from a Nerd Fonts subset.
- **2026-11-28:** redesigned CPU (full heatmap, collapsible sections), RAM, GPU, Storage, Network and Clock popups;
  network adapter actions (copy IP, Windows Settings); bar order and visibility; Input language display and flags;
  drive capacity rings; the bar restyle and the Bar height setting.
- **2026-11-27:** the first pack: CPU, RAM and GPU cards and popups with the shared Rust collector (per-process CPU
  through one `NtQuerySystemInformation` call), the storage card and popup with per-drive activity and disk history,
  the Network widget, the Settings popup, the clock with calendar and timer; fixes for quoted workspace names and for
  the collector holding Zebar's port (it relaunches itself detached).
