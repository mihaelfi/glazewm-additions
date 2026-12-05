# Zebar: the `cpu-activity` widget pack

Read this when you work on the bar or any popup (CPU, RAM, GPU, storage, clock, settings).
If the change also touches the Rust collector (`zebar-cpu/native/`), read
[`zebar-collector.md`](zebar-collector.md) too. Ideas and bugs are in [`backlog.md`](backlog.md).

Source: `zebar-cpu\` in this repository (Solid + TypeScript + Vite). Installed: `%USERPROFILE%\.glzr\zebar\cpu-activity\`.
The home installation runs the office release. The collector has an active profile for the two 2560×1440 displays.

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

**Toggle behaviour** (`usePanelToggle` / `useCloseActivityPanel` in `activity-panel.ts`):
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

## Visual language: Refined Steel (`src/widget.css`, `src/activity-popup.css`, `src/heat.ts`)

The bar and every popup share one steel palette and one graph language (chosen from three mockup directions on
2026-11-29; "A · Refined Steel").

- **Tokens** (`:root` in `widget.css`): surfaces `--bg #0a111b`, `--face #0f1926`, `--face-raised #132134`,
  `--edge #24364a`, `--edge-strong #3a5672`; text `--text #e4edf6`, `--text-dim #9fb1c4`, `--text-faint #6b7f95`;
  focus/selection accent `--accent #69bbe9` (glow `#8fd3ff`); graph face, faint grid, baseline and centre axis.
  The older navy `#151b30` / lavender `#b6acff` palette is gone.
- **Widget hues** stay the bar's accents. `tone-storage`, `tone-ram`, `tone-cpu`, `tone-gpu`, `tone-network` and
  `tone-clock` set `--hue`. Storage and Network also set `--c1` (the hue) and `--c2` (a lighter, desaturated tone of
  it) for their two-series graphs. No pink or orange series colours remain.
- **One heat ramp** (`src/heat.ts`) for every utilisation or fullness value: `#2b6cb0` (0) → `#3fa7e0` (35) →
  `#5fd4d0` (55) → `#e6c75a` (75) → `#f08c4a` (88) → `#ff5c5c` (100). It colours the CPU heatmaps, CPU/RAM/GPU
  graph lines and fills, drive fullness rings and segmented meters, drive busy time, network link use and the GPU
  memory meter. `STRESS_FULL` (90 %) and `STRESS_BUSY` (60 %) decide when a drive is called out.
- **Popup frame** (`activity-popup.css`): chamfered steel frame, stepped header tab whose leading edge takes the
  widget hue, chamfered header buttons, an optional header callout (`PanelStatus` in `panel-header.tsx`), a summary
  row (`.activity-stats`), collapsible cards and chamfered tiles (`.activity-tile`). Every popup derives its colours
  from `--hue`, so the per-popup CSS no longer carries its own palette.
- **Graphs** (canvas, no chart library):
  - `HistoryGraph` (`history-graph.tsx`): a 0–100 % utilisation history. Area fill and 1.5 px line, both coloured by
    the heat ramp by height, a latest-value dot, a faint mid line and baseline only.
  - `MirrorGraph` (`throughput-graph.tsx`): two throughput series mirrored around a centre axis with one shared
    scale: read or download above in `--c1`, write or upload below in `--c2`. Area fill fading toward the axis,
    gaps where a reading is missing, a minimum 1–1.2 px height for any non-zero sample, and an idle series stays on
    the axis. `compact` drops the dots for the bar.
  - `SegmentMeter` and `CapacityRing` (`meters.tsx`): heat-coloured segmented meters and the bar's fullness ring.
- There are no animations besides the existing clock alarm pulse, which `prefers-reduced-motion` turns off.

## Bar layout (`src/bar.tsx`)

Left: a brand mark (four dots), then the workspace buttons. Default order on the right:
paused indicator and binding-mode buttons (shown only when active) → battery →
**storage card** → **RAM** (sparkline + % ) → **CPU** (heatmap + %) → **GPU** (green sparkline + %) → tiling-direction toggle (↔/↕) →
weather (°C) → input language → **network** (connection icon and live rates) → clock (default `yyyy-MM-dd HH:mm`).

- **Settings → Bar layout** lists items in their left-to-right order. Move Storage, RAM, CPU, GPU,
  tiling direction, Weather, Input language, or Network with the arrows. Every item, tiling direction included, has a
  visibility checkbox; a hidden item keeps its place in the order. The clock stays at the far right.
- **Graph or Compact per metric card** (`metricDisplay`): the Storage, RAM, CPU, GPU and Network rows in
  Bar layout each have a Graph / Compact choice. Graph (the default) is the look described below. Compact shows only
  the icon and the value and draws no canvas: RAM, CPU and GPU %, the network download and upload rates, and for Storage each
  shown drive's letter and used % in its heat colour (letter warm when the drive is stressed). Compact Storage ignores the
  per-drive activity modes, which stay saved and are greyed out in Settings → Drives. Tooltips and popups are the same
  in both modes. On the laptop screen (1920 px at 150 %) all five compact take about 540 px instead of 1,210.
- **Weather and Input language** use the bar's chamfered frame. Weather shows a thermometer and the
  temperature in °C. The Input language row in **Settings → Bar layout** offers **Code only**,
  **Code and flag** (the default), or **Flag only**. Flag only uses a slightly larger flag.
  The flag lookup uses the keyboard layout's explicit region or the locale's default region for
  a bare language code. The flags are bundled locally with their MIT license.
  [Flag Icons](https://github.com/lipis/flag-icons/tree/v7.3.2)
- Clicking a workspace runs `focus --workspace <name>`. Clicking the tiling toggle runs `toggle-tiling-direction`.
- **GlazeWM command strings: never quote arguments** (see PROJECT_STATE). The bar used `JSON.stringify` here until 2026-11-27, which broke workspace clicks and the binding-mode button.
- The bar theme lives in `src/bar.css` and `src/bar-icon.tsx`: chamfered frames, consistent outline
  icons, and subtle per-widget tints. RAM is teal, GPU green, CPU blue, Storage ice blue, and Network
  violet (the cards take `--hue` from their `tone-*` class in `widget.css`). Percentages show the number with a small
  `%`. On narrow screens the middle cards scroll horizontally. Workspace controls have their own scroll area and the
  clock stays visible.
- **Files:** `bar.tsx` holds the providers, the layout and the Storage and Network cards; `bar-cards.tsx` has the
  shared `MetricCard` (RAM, CPU, GPU), `metricTitle` and the Battery, Weather and Input language cards.
- **Height:** Settings → Bar height sizes the native window to 34–52 logical pixels
  (38 by default). Each bar keeps its monitor's width and sizes its controls and canvases to fit.
  GlazeWM's top gap controls space reserved for tiling and is set to 54px in this install.
  [Zebar widget window permissions](https://github.com/glzr-io/zebar/blob/v3.3.1/packages/desktop/capabilities/widget.json)

## Workspace app icons

- Each workspace button shows its number and then one icon per distinct app in that workspace, sorted by name.
- `src/workspace-apps.ts` maps process names to Nerd Font glyph classes (`knownApps`, grouped by kind): browsers,
  Microsoft 365 (Teams, Outlook, Word, Excel, PowerPoint, OneNote, OneDrive), AI and chat apps (ChatGPT, Claude, the
  GitHub Copilot app, Discord, Signal, Slack, WhatsApp), development tools (VS Code, Visual Studio, JetBrains IDEs,
  Docker, Git tools, Postman, PuTTY, Wireshark, Notepad++), terminals and shells, Windows tools (Explorer, Task Manager,
  Settings, Calculator, Remote Desktop, …) and media apps. `appFamilies` adds a few prefix matches when there's no exact
  entry (other JetBrains IDEs, PDF readers, archivers, database tools, Python); those keep the process name as label.
- An unknown app gets two-letter initials in a small pill instead: the first letters of its first two words
  (`ms-teams` → `MT`), or its first two letters for a one-word name.
- Live updates: it runs its own `WmClient` and subscribes to window, workspace, monitor
  and pause events, waiting 50 ms to batch bursts, then calls `queryWorkspaces`. If that
  connection drops it falls back to the Zebar glazewm provider's data.
- The icons come from `src/workspace-icons.woff2`, a **subset** of the Nerd Fonts 3.5.1
  webfont (licence in `public/workspace-icons-LICENSE.txt`), with codepoints set in
  `src/workspace-icons.css`. **To add an app you need three things: an entry in
  `knownApps`, a CSS rule with its codepoint, and the glyph in the subset font.** An
  existing glyph can be reused without touching the font. The subset is built from Nerd Fonts 3.5.1's
  `SymbolsNerdFontMono-Regular.ttf` (one 2048-unit square per glyph) with fontTools: collect every `nf-…` class in
  `workspace-apps.ts`, look up its codepoint in that release's `glyphnames.json`, write one CSS rule per class, and
  subset the font to those codepoints as woff2 (`layout_features` empty).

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
  `formatShare`; CSS `.history-process-table` in `widget.css`, sorted-column hue in `activity-popup.css`). CPU, RAM,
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
- This PC: C 3.6 TB, D 1.8 TB, E 3.6 TB, F 16 TB (external), G 7.3 TB (98% used, shows red), H 7.3 TB.

## Network (`src/network.tsx`, `src/network-panel.tsx`)

- The Network card defaults to the last position before the clock. It shows a Wi-Fi, Ethernet, or
  disconnected icon, a mirrored mini graph of total download (above) and upload (below), and the current rates in bits
  per second stacked as `↓` download above `↑` upload, in the same small fixed-width rows as a drive's Live rates
  (`RateRow` in `src/rate-rows.tsx`, shared by both cards; `↓` is green and `↑` orange, `--rate-down` / `--rate-up`
  in `bar.css`, while a drive's R and W take `--c1` / `--c2`). Compact shows the same pair
  without the graph. Both rates and the link name are also in the tooltip. The default physical
  interface sets the icon when known, with Ethernet taking
  precedence when the default route does not match an active physical adapter. The Wi-Fi SSID is in the tooltip.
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
- The default ISO date is centered above the time on the bar. Timer progress sits under the separate countdown.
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
  | `historyMinutes` | 1, 5, 10, 15 | 1 | Window for every graph, heatmap, "N ago" label and the CPU process Avg/Peak |
  | `barHeight` | 34–52 logical pixels | 38 | Height of the Zebar bar on every monitor |
  | `bar.storage/ram/cpu/gpu/network/weather/language/battery/tilingDirection` | booleans | all `true` | Which cards and indicators the bar shows. A missing key (older files and profiles) means shown. At least one of the five activity cards stays enabled for access to its popup |
  | `barOrder` | ordered item IDs | Storage, RAM, CPU, GPU, tiling direction, Weather, Input language, Network | Order of the configurable items on every bar |
  | `languageDisplay` | `code`, `codeAndFlag`, `flag` | `codeAndFlag` | How the Input language card displays the active keyboard layout |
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

- **Live updates:** every `/history` response carries `settingsVersion`. The bar passes it to
  `useSettings().sync`, which refetches when it changes, so changes apply within about 1 s. Popups fetch settings
  once when they open.
- **Start-up:** every widget starts from the last settings seen, cached in the webview's local storage
  (`cpu-activity:settings`), so the bar doesn't flash the default layout while the collector starts. With no cache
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
- `.glzr\zebar\cpu-activity\dist.before-network-arrow-colours-20261202-165501`: installed assets before the network
  arrows were coloured.
- `.glzr\zebar\cpu-activity\dist.before-network-rates-20261202-163205`: installed assets before the Network card
  showed both rates.
- `.glzr\zebar\cpu-activity\dist.before-review-fixes-20261202-145702`,
  `zebar-cpu-collector.exe.before-review-fixes-20261202-145702`, `settings.before-review-fixes-20261202-145702.json`
  and `timer.before-review-fixes-20261202-145702.json`: installed pack, settings and timer before the review fixes.
- `.glzr\zebar\cpu-activity\dist.before-tiling-toggle-20261202-131646`,
  `zebar-cpu-collector.exe.before-tiling-toggle-20261202-131646` and
  `settings.before-tiling-toggle-20261202-131646.json`: installed pack and settings before the tiling direction checkbox.
- `.glzr\zebar\cpu-activity\dist.before-screen-profiles-20261202-130135`,
  `zebar-cpu-collector.exe.before-screen-profiles-20261202-130135` and
  `settings.before-screen-profiles-20261202-130135.json`: installed pack and settings before screen profiles.
  The old collector reads the new `settings.json` fine (it ignores `profiles`).
- `.glzr\zebar\cpu-activity\dist.before-compact-widgets-20261202-123244`,
  `zebar-cpu-collector.exe.before-compact-widgets-20261202-123244` and
  `settings.before-compact-widgets-20261202-123244.json`: installed pack and settings before Graph / Compact.
- `.glzr\zebar\cpu-activity\dist.before-clock-popup-20261128-173118` holds the installed
  web assets before the Clock redesign.
- `.glzr\zebar\cpu-activity\dist.before-network-actions-20261128-172430` and
  `zpack.json.before-network-actions-20261128-172430` hold the installed assets and manifest
  before the adapter actions.
- `.glzr\zebar\cpu-activity\dist.before-network-popup-20261128-171824` holds the installed
  web assets before the Network Activity redesign.
- `.glzr\zebar\cpu-activity\dist.before-storage-popup-20261128-171241` holds the installed
  web assets before the Storage Activity redesign.
- `.glzr\zebar\cpu-activity\dist.before-gpu-popup-20261128-170742` holds the installed
  web assets before the GPU Activity redesign.
- `.glzr\zebar\cpu-activity\dist.before-ram-popup-20261128-165951` holds the installed
  web assets before the RAM Activity redesign.
- `.glzr\zebar\cpu-activity\dist.before-cpu-title-20261128-143103` holds the installed
  web assets before the CPU Activity title change.
- `.glzr\zebar\cpu-activity\dist.before-cpu-sections-20261128-142555` holds the installed
  web assets before the full CPU heatmap, collapsible sections, and updated frames.
- `.glzr\zebar\cpu-activity\dist.before-cpu-popup-20261128-141311` holds the installed web
  assets before adding the CPU history grid.
- `.glzr\zebar\cpu-activity\dist.before-language-display-20261128-134437` and
  `zebar-cpu-collector.exe.before-language-display-20261128-134437` hold the installed pack before
  adding the Input language choices.
- `.glzr\zebar\cpu-activity\dist.before-keyboard-flags-20261128-134048` holds the installed
  web assets before the keyboard locale fix.
- `.glzr\zebar\cpu-activity\dist.before-status-cards-20261128-133424` and
  `zebar-cpu-collector.exe.before-status-cards-20261128-133424` hold the installed pack before the
  Network ordering and framed indicators update.
- `.glzr\zebar\cpu-activity\dist.before-bar-layout-20261128-132542` and
  `zebar-cpu-collector.exe.before-bar-layout-20261128-132542` hold the installed pack before Bar layout.
- `.glzr\zebar\cpu-activity\dist.before-storage-colors-20261128-131217`: installed assets before the Storage palette change.
- `.glzr\zebar\cpu-activity\dist.before-drive-rings-20261128-130631`: installed assets before the circular capacity meters.
- `.glzr\zebar\cpu-activity\dist.before-clock-center-20261128-130008`: installed assets before centering the clock.
- `.glzr\zebar\cpu-activity\dist.before-bar-theme-20261128-123340`,
  `zebar-cpu-collector.exe.before-bar-theme-20261128-123340`, and
  `zpack.json.before-bar-theme-20261128-123340`: installed pack before the bar refresh.
- `settings.json.before-bar-height-test-20261128-123425`: before testing native resizing.
- `.glzr\zebar\cpu-activity\dist.before-network-position-20261127-212520`: installed assets before moving Network beside the clock.
- `.glzr\zebar\cpu-activity\dist.before-network-widget-20261127-212106`,
  `zebar-cpu-collector.exe.before-network-widget-20261127-212106`, and
  `zpack.json.before-network-widget-20261127-212106`: installed assets, collector, and manifest before Network.
- `.glzr\zebar\cpu-activity\dist.before-disk-history-20261127-210028` and
  `zebar-cpu-collector.exe.before-disk-history-20261127-210028`: assets and collector before disk history.
- `.glzr\zebar\cpu-activity\dist.before-drive-meter-contrast-20261127-203606`: installed assets before the bar meter contrast change.
- `.glzr\zebar\cpu-activity\dist.before-disk-activity-20261127-202906` and
  `zebar-cpu-collector.exe.before-disk-activity-20261127-202906`: installed assets and collector before disk activity.
- `.glzr\zebar\settings.before-cpu-activity-20261127-111335.json`: starter-pack Zebar settings
- `.glzr\zebar\cpu-activity\backup-before-gpu-20261127-124849\`: installed `dist\`, `zpack.json` and collector exe from before the GPU widget and toggle
- `.glzr\zebar\cpu-activity\bar.before-workspace-icons-20261127-111836.html`, `bar.before-widget-reorder-20261127-114545.html`, `bar.before-short-language-labels-20261127-120006.html`
- `zpack.before-storage-*.json`, `zpack.before-settings-*.json`, `zebar-cpu-collector.before-cpu-processes.exe`, `zebar-cpu-collector.before-settings.exe` (in the pack folder)
- `.glzr\zebar\cpu-activity\dist.before-clock-20261127-154825\`, `zpack.json.before-clock-20261127-154825`, `zebar-cpu-collector.exe.before-clock-20261127-154825`: installed pack before the clock and timer
- `.glzr\zebar\cpu-activity\dist.before-timer-repeat-20261127-155842\`, `zebar-cpu-collector.exe.before-timer-repeat-20261127-155842`: installed assets and collector before elapsed progress and the repeating chime

## Change log

Newest first. Covers the whole pack, front end and collector.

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

### 2026-12-02 (coloured network arrows)
- **The Network card's arrows have colours** (user request): `↓` download green (`#9bd76f`, the GPU and charging
  green) and `↑` upload orange (`#f08c4a`, the heat ramp's orange), set once as `--rate-down` / `--rate-up` on `.bar`.
  Only the arrow glyphs change; the numbers, the network graph and the storage card's R/W keep their colours.
  `RateRow` takes a `labelClass` for this (`rate-down` / `rate-up`). Deployed; the user restarted Zebar and confirmed.

### 2026-12-02 (network card shows both rates)
- **The bar's Network card shows download and upload** (user request), stacked `↓` above `↑` in Graph and Compact,
  instead of one larger download number. The storage card's R/W row became the shared `RateRow`
  (`src/rate-rows.tsx`); the CSS classes `drive-rate*` / `drive-bar-rates` are now `bar-rate*` / `bar-rates`, and
  `NetworkBarRate` became `NetworkBarRates`. The card is about 4 CSS px wider in both modes (measured in headless Edge:
  Graph 139 → 143 px, Compact 90 → 94 px at a 760 px window; the graph's own width is unchanged). New test: every
  network and drive rate fits the fixed four-character value and unit columns. Deployed; the user restarted Zebar.

### 2026-12-02 (review fixes: tests and file splits)
- **Front-end tests:** `npm test` runs `tests/*.test.ts` with Node's built-in runner; `scripts/test.mjs` bundles them
  with the esbuild Vite already installs and stubs Zebar, Tauri and GlazeWM (no new packages; lockfile unchanged).
  15 tests: drive toggling, settings normalisation, the lists against `settings-schema.json`, heat, throughput, drive
  sizes, stressed drives, link use, timer labels, clock formats, popup heights, workspace-app initials.
- **`bar-cards.tsx`:** one `MetricCard` for RAM, CPU and GPU (they were near copies) plus the Battery, Weather and
  Input language cards; `bar.tsx` went from 470 to 358 lines. Settings' three display selects are one `DisplaySelect`.
  The bar's metric hues come from the `tone-*` classes instead of repeated hex values. No visible change.

### 2026-12-02 (review fixes: front end)
- **Drives:** hiding a drive in Settings no longer forgets drives that are unplugged. `toggledDrives` in
  `settings.ts` saves every letter A–Z except the hidden ones; an older list counts unlisted connected drives as hidden.
- **Network popup:** the graph scale in each adapter tile shows again. `.graph-corner` and `.graph-idle` moved from
  `storage.css` to a new `throughput-graph.css` that `MirrorGraph` imports.
- **Panel toggle:** a panel that went away without saying so reopens with one click (`activity-panel.ts`), and a
  stuck open times out after 5 s.
- **Start-up:** widgets start from the cached last settings, so the bar no longer shows the default layout while the
  collector starts (`useSettings().ready`). Full history fetches get 5 s instead of 900 ms.
- **Performance:** canvases read their CSS colours once per size instead of on every redraw (`graphColor`). Drives
  keep their objects across the minute refresh (`reconcile` by letter), so tiles and bar graphs aren't rebuilt.

### 2026-12-02 (tiling direction can be hidden)
- **Tiling direction gets a visibility checkbox** (user question: it could be moved but not hidden). New
  `bar.tilingDirection` (default `true`, so older settings files and profiles keep showing it) in `settings.ts` and
  `native/settings.rs` (serde name `tilingDirection`; kept as is by the "one activity card stays on" rule; new test).
  `settings-panel.tsx` uses the same checkbox as the other rows (the label-only special case and its CSS are gone);
  `bar.tsx` renders the button only when it's on. Being part of `bar`, it is saved per screen profile.
  Deployed `dist\` and the collector. Live: shown by default after the update, gone from the bar when hidden through
  the save endpoint (the Settings call), back when shown again; the user's settings were then the same as before.

### 2026-12-02 (screen profiles)
- **Screen profiles** (user request: remember widget configuration per screen setup, for example no battery when
  docked). The collector detects the screen setup and keeps the bar layout and height per setup, saved automatically;
  other settings stay shared. Old settings files load unchanged and become the first profile. `settings.ts` exposes the
  active profile and the list, sends the profile key with each save, handles 409 and adds `deleteProfile`;
  `settings-panel.tsx` adds the Screen profile section (active name, other setups with Delete, "Saved for this screen
  setup." under Bar height and Bar layout); `widget.css` styles it. The bar itself is unchanged: it follows
  `settingsVersion` as before. Collector side: [collector change log](zebar-collector.md#change-log).
  Deployed `dist\` and the collector and restarted Zebar. Live on the one-screen laptop: the collector detected
  `1920x1200@150`, `settings.json` gained that one profile with the layout and shared settings unchanged, the bar
  looks as before, and Settings shows "1 screen: 1920×1200 @150%". The live endpoints returned 409 for a stale save
  and for deleting the active profile, 404 for an unknown one.

### 2026-12-02
- **Graph or Compact per metric card** (user request: on the laptop screen the graph cards left room for only two
  workspaces). New setting `metricDisplay` (`settings.ts`, `native/settings.rs`): `graph` (default, unchanged look) or
  `compact` for Storage, RAM, CPU, GPU and Network, chosen in Settings → Bar layout (`settings-panel.tsx`). Compact
  (`bar.tsx`, `drives.tsx` `DriveUsage`, `bar.css`) shows only the icon and value; compact Storage shows each drive's
  letter and heat-coloured used %. Old settings files load as all Graph. Measured live at 1920 px / 150 %: Storage
  199 → 110 px, RAM 262 → 98, CPU 260 → 99, GPU 261 → 99, Network 228 → 134; the workspace area grew from about
  246 px to 880 px. The user's settings were restored afterwards (all Graph). Deployed `dist\` and the collector.
  Next: screen profiles that remember the bar layout per screen setup (backlog).

### 2026-11-29
- **Battery in Bar layout, battery display, arrows back, thinner capacity line** (user request). The battery is a
  movable, hideable bar item (`battery` in `barOrder` and `bar`; layouts saved before keep it at the left) with a
  display choice in Settings → Bar layout: Icon and number (default), Number only, Icon only (`batteryDisplay`, also
  validated in `native/settings.rs`, so the collector must be redeployed with the widgets). At 15 % or less the whole
  card turns red (frame, face and number). The tiling toggle shows drawn ↔ / ↕ arrows again, centred in its card
  (the split-pane icon wasn't clear). The storage popup's capacity line is 3 px with 40 fine segments instead of 6 px
  blocks.
- **More workspace app icons** (user request): `knownApps` grew from 22 to about 50 apps (Teams, OneNote, OneDrive,
  the GitHub Copilot app, Visual Studio, JetBrains IDEs, terminals and shells, Windows tools, Slack, WhatsApp, VLC, …)
  plus `appFamilies` prefix matches; the two-letter initials stay the fallback. `workspace-icons.woff2` was rebuilt
  from the Nerd Fonts 3.5.1 Mono symbols font with all 53 glyphs (9.9 KB); the existing 22 are unchanged within 1 font
  unit. See Workspace app icons for how to rebuild it.
- **Battery and tiling direction as steel cards** (user feedback: they looked out of place, the direction misaligned). The
  tiling toggle was a text arrow in a shorter button; it is now a full-height square card with a split-pane icon
  (`tilingHorizontal` / `tilingVertical` in `bar-icon.tsx`). The battery was plain text; it is now a card with a
  charge-filled outline: steel normally, amber at 30 % or less, red at 15 % or less, green with a bolt while charging
  (`bar.tsx`, `bar.css`).
- **Applied the "Refined Steel" visual direction to the bar and every popup.** One steel token set in
  `src/widget.css` replaces the old navy/lavender palette; `src/activity-popup.css` derives every popup frame,
  header, card and tile from the widget hue (`tone-*` classes). New `src/heat.ts` holds the one heat ramp for all
  utilisation and fullness values (replaces `src/cpu-thermal.ts`); new `src/meters.tsx` has the segmented meter,
  capacity ring and value/unit helpers.
- **New graph language.** `src/history-graph.tsx` draws heat-coloured area and line graphs for CPU, RAM and GPU
  (RAM and GPU were teal and green lines). `src/throughput-graph.tsx` is now `MirrorGraph`: read/write and
  download/upload mirrored around a centre axis on a shared scale, in two tones of the widget hue (no more pink
  write and orange upload), with only a centre axis instead of the 4×2 grid.
- **Storage:** the bar card has heat-coloured fullness rings and, in Activity marks mode, a mirrored mini graph
  per drive. The popup (`src/storage-panel.tsx`, `src/storage.css`) has a stressed-drive header callout, a
  Free/Total/Read/Write summary, and one tile per drive with a segmented capacity bar, mirrored graph, Busy %,
  Read and Write, plus a Low space flag and red frame at ≥ 90 % full. It opens taller for up to six drives.
  The Capacity card became the summary row; the Drives card keeps its saved collapse state.
- **Network:** the bar card shows a mirrored mini graph and the download rate. The popup (`src/network-panel.tsx`,
  `src/network.css`) has a connection callout, a Download/Upload/Peak/Adapters summary and adapter tiles with a
  link-speed chip, mirrored graph, Link use on the heat ramp and Peak; its frame is steel like the others. It
  opens taller for two or three adapters. The Total Traffic card became the summary row.
- **CPU, RAM, GPU, Clock and Settings** moved to the steel frame and tokens. RAM gained a segmented usage meter and
  GPU's memory meter is segmented on the heat ramp. Settings uses the shared header and scrolls inside its frame.
  `src/panel-header.tsx` gained the header callout (`PanelStatus`) and an option to hide the gear.
- **Collector** (see [`zebar-collector.md`](zebar-collector.md)): drive busy % from `LogicalDisk % Idle Time`,
  adapter link speeds, and a `view=bar` history shape. `src/metrics-feed.ts` adds `useBarFeed`; `src/bar.tsx`
  uses it and opens Storage and Network with `storagePanelHeight` / `networkPanelHeight` from `src/activity-panel.ts`.
- Checked with `npm run build`, `cargo test --release`, an isolated collector run (busy %, link speeds and
  `view=bar` returned as expected), and headless Edge screenshots of the real pages with fake data. **Not
  deployed**: the new `dist\` and collector exe still need to be installed together (see Known issues).

### 2026-11-28
- **Redesigned Clock** in `src/clock-panel.tsx`, `src/clock.css`, and `src/bar-icon.tsx`.
  Added the stepped header, centered time and date, icon tabs, a framed calendar with a
  clearer Today marker, and a matching timer progress bar. Browser checks covered calendar
  layout and navigation, keyboard tab switching, timer progress and expiry dismissal, and
  the bar and Settings links. Deployed with the existing collector session.
- **Added Network adapter actions** in `src/network-panel.tsx`, `src/network.css`, and
  `src/bar-icon.tsx`. Copy uses the displayed local IP and the Windows Settings shortcut
  routes by adapter type. Updated the source and installed manifests with the three allowed
  Settings URIs. Browser checks covered IPv4, IPv6, no IP, clipboard denial, and routing.
  Deployed the assets and manifest with the existing collector session.
- **Redesigned Network Activity** in `network.html`, `src/network-panel.tsx`, and `src/network.css`.
  Added a violet stepped title, remembered Total Traffic and Adapters sections, and stacked
  adapter charts with rates to the right. Updated the icon and launch label. Shared the
  scrollable section styling with Storage in `src/activity-popup.css`. Verified the adaptive
  scale, collapse persistence, adapter states, and Storage regression checks. Deployed the web
  assets with the existing collector session.
- **Redesigned Storage Activity** in `storage.html`, `src/storage-panel.tsx`, and
  `src/storage.css`, with an ice-blue stepped title and remembered Capacity and Drive Activity
  sections. Updated the launcher label in `src/bar.tsx`. Kept the existing default size and
  verified one, six, and eight drives, narrow scrolling, capacity colors, the shared graph
  scale, and opening a drive in Explorer. Deployed the web assets with the same collector session.
- **Redesigned GPU Activity** in `gpu.html`, `src/gpu-panel.tsx`, and `src/gpu-panel.css`.
  Reused the shared stepped header and collapse controls, with a green palette and
  individual engine histories. Updated the GPU launch label and removed obsolete overview
  and processor styles from `src/widget.css`. Verified GPU adapter and engine selection,
  collapse persistence, narrow layout, and CPU and RAM regression checks. Deployed the
  web assets with the existing collector session.
- **Redesigned RAM Activity** in `ram.html`, `src/ram-panel.tsx`, and `src/ram-panel.css`.
  Grouped capacity and the teal history graph under Memory Usage, added the window peak,
  and gave the working-set table a separate collapsible frame. Extracted the shared stepped
  header styles and collapse control into `src/activity-popup.css` and `src/panel-section.tsx`.
  Updated the RAM launch label and chart grid color. Verified RAM and CPU in the browser and
  deployed the web assets with the same collector session.
- **Capitalized CPU Activity** in `panel.html`, `src/panel.tsx`, and the launch label in
  `src/bar.tsx`. Verified the title in the browser and deployed the web assets. Recorded
  CPU Activity as the visual reference for the next popup designs.
- **Added a full CPU heatmap and collapsible sections.** Updated `src/heatmap.tsx`,
  `src/panel.tsx`, and `src/cpu-panel.css`. The mesh has one row per logical processor. The
  four headings independently save their collapse states. Overall CPU and Heatmap share a
  frame, and the other cards and stepped title have their own borders. Browser checks
  covered 24 heatmap rows and tiles in the default window, 64-processor scrolling, and
  state restoration across reopen. Deployed the web assets with the existing collector session.
- **Added the CPU popup history grid and thermal traces.** Updated `src/panel.tsx`,
  `src/panel-header.tsx`, `src/cpu-panel.css`, and the shared canvas code in
  `src/history-graph.tsx`, `src/heatmap.tsx`, and `src/cpu-thermal.ts`. The popup has a slim
  total graph, a peak heat strip, individual processor graphs, and the sortable process table.
  Browser checks covered trace colors, 1, 12, and 64 processors, 15-minute history, and a short
  viewport. Deployed the web assets with the existing collector session.
- **Added Input language display choices** to the Bar layout settings in `src/settings-panel.tsx`,
  `src/settings.ts` and `src/widget.css`. Updated the card in `src/bar.tsx` and `src/bar.css`,
  with persistence in `native/settings.rs`. Verified all three selections across two browser
  bars, the fallback for layouts without an available flag, and reopening at the saved mode.
  Deployed the bar and collector.
- **Fixed missing Windows keyboard flags** in `src/bar.tsx` and `src/keyboard-flag.ts`.
  Stripped the null terminator from the Windows keyboard locale and added default-region lookup
  for language-only codes. Browser checks covered explicit and inferred regions. Deployed and
  verified the flag appeared beneath `HE` on the live Zebar bar.
- **Made Network movable and framed Weather and Input language.** Updated `src/bar.tsx`,
  `src/bar.css`, `src/bar-icon.tsx`, the layout settings, and the collector defaults. Added
  `src/keyboard-flag.ts` and bundled region flags. Verified both indicators between Network and
  the clock in two browser bars, Network popup access after moving, and live keyboard flag
  updates with a language-only fallback. Deployed the bar and collector.
- **Added live bar ordering and visibility** in `src/bar.tsx`, `src/settings.ts`,
  `src/settings-panel.tsx`, and `src/widget.css`, with persistence in `native/settings.rs`.
  Verified reordering, hiding and restoring indicators, and opening the reordered GPU card
  in the browser with two bars. Deployed the bar and collector and verified the installed
  collector reads the new settings with the existing layout preferences.
- **Refined the Storage bar palette** in `src/bar.css` with brighter ice-blue arcs, a matching icon
  and frame, a navy gradient, and colored read/write labels at idle. Verified capacity warning colors
  and six simultaneous Live rates readouts in the browser, then deployed the rebuilt assets.
- **Added circular drive meters** in `src/drives.tsx` and `src/bar.css`. Centered each drive letter
  in its ring and placed the per-drive activity display beside it. Verified all three activity
  modes in the browser at bar heights of 34, 38, and 50 px. Deployed the rebuilt assets.
- **Centered the time under the date** in `src/bar.css`. Verified text alignment in the browser
  and deployed the rebuilt assets.
- **Restyled the bar and added a height setting.** Added `src/bar.css`, `bar-icon.tsx` and
  `bar-window.ts`. Updated `bar.tsx`, `drives.tsx`, `heatmap.tsx`, `activity-panel.ts`,
  `clock.css`, `widget.css`, Settings and both manifests. The bar now uses horizontal drive
  meters and thermal CPU cells, with timer progress beneath the countdown. Browser checks covered
  narrow and tall layouts, 64 logical processors, clock and timer, and both drive activity modes.
  Deployed and verified both live bars resize from 38 to 50 logical pixels and back.

### 2026-11-27
- **Moved Network immediately left of the clock** in `src/bar.tsx`. Verified the position and deployed the rebuilt assets.
- **Added the Network widget.** `src/network.tsx` and `src/bar.tsx` show the link icon and compact
  rates. `network.html`, `src/network-panel.tsx`, `src/network.css`, `src/activity-panel.ts`,
  `vite.config.ts` and both widget manifests add the popup. Moved the Storage frame styles and
  throughput graph into shared components, added the Settings toggle, and used the collector's
  new network history view in `src/metrics-feed.ts`. Deployed the widget and verified the live
  history feed. Browser checks covered Wi-Fi, Ethernet, disconnected and unavailable states,
  fixed-width rates, SSID, IP, history graphs, Settings, and the existing Storage layout.
- **Added disk activity history to the Storage popup.** `src/storage-panel.tsx`, `src/storage.css` and
  `src/drive-history-graph.tsx` render the adaptive grid. `src/history-graph.tsx` shares canvas setup,
  and `src/metrics-feed.ts` requests the disk history view of the existing feed. The [collector](zebar-collector.md)
  retains the one-second samples. Browser checks covered one full-width drive, six drives without scrolling,
  eight drives with a fixed header and scrolling, narrow windows, both traces, settings changes, and Explorer.
  Deployed the pack and collector and verified live disk history for all six drives.
- **Brightened the background track on the bar's drive meters** in `src/widget.css` so partially filled
  drives show the same full height as a nearly full drive. Verified equal 20 px tracks and red fill on
  the nearly full meter in the browser. Deployed the rebuilt assets and verified the Zebar restart.
- **Added per-drive read/write indicators.** Settings → Drives selects Live rates, Activity marks, or None.
  The Storage popup shows both speeds. Changed `src/drives.tsx`, `src/bar.tsx`, `src/storage-panel.tsx`,
  `src/settings.ts`, `src/settings-panel.tsx`, `src/metrics-feed.ts` and `src/widget.css`.
  Deployed the pack and [collector](zebar-collector.md). Headless browser checks covered mixed modes, saved settings,
  stable readout width as units change, idle and unavailable values, six-drive and narrow popup layouts, and Explorer launch.
  The installed collector reported all six drive letters after the restart. Disk history graphs remain a separate idea.
- **Changed timer progress to fill left to right and added a repeat-chime setting.** Updated `src/timer.ts`, `src/bar.tsx`, `src/clock-panel.tsx`, and `src/clock.css` for elapsed progress. Added the setting to `src/clock-settings.tsx`, `src/settings-panel.tsx`, `src/settings.ts`, and `native/settings.rs`. `native/timer.rs` and `native/main.rs` use the existing collector tick for repeats and stop on dismissal or when repeat is turned off. Deployed the rebuilt pack and collector.
  - Browser checks covered elapsed fill and the saved setting. An isolated collector verified repeat scheduling, dismissal, one-shot mode, and restoration across restart with sound commands recorded in a log. Audible playback on the desktop remains open.
- **Added and deployed the clock, calendar, and timer.** `clock.html`, `src/clock-panel.tsx`, `src/clock-settings.tsx`, `src/clock.ts`, `src/timer.ts` and `src/clock.css` implement the UI. Integrated it into the bar, shared Settings, `activity-panel.ts`, `metrics-feed.ts`, `vite.config.ts` and both widget manifests. `native/timer.rs` owns timer persistence and the Windows chime. `native/main.rs`, `native/settings.rs` and `native/state_file.rs` wire it into the existing collector and settings file.
  - Verified the UI and collector builds and live settings and metrics after restarting Zebar. Browser-tested the rendered calendar, month navigation, timer presets, countdown and overdue dismissal, popup links, format preview, and syntax tooltip. An isolated collector test covered settings migration, 25-hour timer restore, expiry during downtime, one alarm across restarts, and durable dismissal. Native window placement and audible playback remain open.
- **Added a Settings popup**: history window, bar items, drives, GPU for the bar.
  - New files: `native/settings.rs`, `src/settings.ts`, `src/settings-panel.tsx`, `src/panel-header.tsx`, `settings.html`.
  - Changed: `main.rs` (`/settings`, `/settings/save`, `limit` and `window` parameters, 15 min history), `processes.rs` (`cpu_summary(window)`), `metrics-feed.ts` (history-length accessor, `settingsVersion`), `heatmap.tsx` and `history-graph.tsx` (`length` prop, peak-merged columns), `bar.tsx`, all four popups, `activity-panel.ts` (exported `openActivityPanel`, `settings: 660`), `widget.css`, `vite.config.ts`, and both zpacks (new `settings` widget).
  - Checked on screen: the gear opens Settings; choosing 5 min saved `settings.json` and switched the bar graphs live; unticking GPU hid the GPU card; unticking G: removed it from the storage card. Also checked bad JSON → 400 and a foreign Origin → 403. **Afterwards the settings were set back to the defaults** (1 min, everything shown).
- **CPU popup: top processes with Now / Avg / Peak.** The collector got a new `native/processes.rs` (a single `NtQuerySystemInformation` call per second, which also replaced sysinfo's per-process memory refresh), a `/cpu/processes` endpoint and the `Wdk_System_SystemInformation` feature. `src/panel.tsx` got a sortable table. The popup is now 780 px tall in `activity-panel.ts` and both zpacks.
  - Checked: the memory list matches `Get-Process` exactly, the CPU table renders and re-sorts on screen, and the toggle still works. The collector costs 0.7% of one core.
- **Replaced the loose drive indicators with a storage card and popup**, matching CPU/RAM/GPU. Files: `src/drives.tsx` (now `useDrives`, `DriveBars`, helpers), new `src/storage-panel.tsx` and `storage.html`, `bar.tsx`, `activity-panel.ts` (`panelHeights`), `widget.css`, `vite.config.ts`, and both `zpack.json` files (new widget with the Explorer privilege).
  - First deploy bug: the popup rendered blank because the "Fullest" cell read a drive before the provider had sent any data. Guarded with `<Show>`.
  - Checked on screen: the card renders, the popup opens and closes from the card, and clicking a row opens Explorer. Zebar also restarted cleanly while that Explorer window was open.
- Added **drive free-space indicators** to the bar (`src/drives.tsx`), left of RAM, using Zebar's `disk` provider refreshed every 60 s. (Replaced by the storage card the same day.)
- **Fixed workspace clicks on the bar.** `bar.tsx` sent `focus --workspace "12"` (quoted with `JSON.stringify`). Names are now passed bare, and the binding-mode button got the same fix. Checked: clicking 19 switched to it.
- **Fixed the grey bar after Zebar restarts.** The collector inherited Zebar's port-6124 socket and kept it after Zebar exited. The collector now relaunches itself with `--detached` and no inherited handles (`relaunch_detached` in `native/main.rs`, new `Win32_System_Threading` feature). Checked: killing Zebar while the collector kept running freed the port, and the restarted Zebar served normally.
- Added a **GPU widget**: a bar sparkline and a `gpu-activity` detail panel, plus GPU sampling in the collector (`native/gpu.rs`, new `windows` crate dependency, `/gpu/processes` endpoint, `--probe` flag). New files: `src/gpu-panel.tsx`, `gpu.html`. Changed: `metrics-feed.ts`, `history-graph.tsx` (`gpu` tone, `.sparkline` class), `bar.tsx`, `widget.css`, `vite.config.ts`, and both `zpack.json` files.
- **Bar buttons now toggle their panels**: a second click closes the panel instead of reopening it (`activity-panel.ts`, BroadcastChannel and a check on pointerdown). Checked on screen for GPU, CPU and RAM, including switching between panels.
- Redeployed the full widget build. Before this, the installed `panel.html`/`ram.html` still loaded the 11:37 build and old assets were piling up. The installed `dist\` now matched `zebar-cpu\dist\` exactly. Its `dist.before-full-redeploy-*` backup was deleted later that day, when the GPU widget was deployed.
- Shortened input-language labels (`EN`), reordered the right side of the bar, and added app icons to the workspace buttons (Nerd Font subset).
- Built the `cpu-activity` pack (bar + CPU panel + RAM panel + Rust collector) and made it the startup widget instead of the starter pack.
