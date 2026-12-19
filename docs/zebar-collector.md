# Zebar collector (`zebar-cpu/native/`)

Read this when you change sampling, endpoints, settings storage or the timer back end.
Front-end widgets are described in [`zebar.md`](zebar.md); changes to the collector are logged there too.

A windowless Rust HTTP server, built as `zebar-cpu-collector.exe`, shared by every bar. All sampling
happens here, not in the webviews. Files: `main.rs` (start-up, the event loop and the one-second `tick`),
`server.rs` (requests: checks, routing and responses; `route` is unit tested apart from the socket), `processes.rs`
(per-process CPU, memory and I/O), `window.rs` (the per-process history window), `gpu.rs`, `drive_io.rs`,
`network.rs`, `pdh.rs`, `screens.rs`, `settings.rs`, `timer.rs`, `state_file.rs`, `log.rs`.

Tests: `cargo test` covers settings (loading, repair, profiles, the shared schema with its clock-format examples and
GPU engine order), screen keys, the timer (with a fake clock), the HTTP routing (every endpoint in the table, unknown
paths, Origin and Host checks, methods, body limit, status codes, history views), parsing the process list (damaged
records included), process summaries and name upkeep, and GPU counter names. `cargo clippy --all-targets` reports no
warnings; keep it that way. Live, `installer\diagnostics\Smoke-Check.ps1` asks every endpoint of the running collector
(shapes, 403 for another origin, 404 for an unknown path) and reads `collector.log` for process-list damage
([installer/README.md](../installer/README.md#smoke-check)).

## Server

- Listens on `127.0.0.1:6128`. Uses `sysinfo` for total CPU, per-core CPU and RAM, and the `windows` crate for processes and the GPU.
- Only answers requests with `Origin: http://127.0.0.1:6124` (Zebar) and the matching `Host`; anything else gets 403.
- **One endpoint table** (`ENDPOINTS` in `server.rs`) maps paths to an `Endpoint`, and `route` matches on it with no
  catch-all arm: a new endpoint goes in the table and gets its own arm, and any other path is 404.
- Exits after 20 s with no clients. If the port is already in use it exits quietly, so several bars share one collector.
- A request or socket error is logged and skipped; it never stops the collector.
- **Samplers recover.** If the GPU or disk counters can't be opened at start (they can be missing right after sign-in),
  the collector tries again every 30 s. If the GPU counters stop matching the adapters for 10 s (a driver update or
  reset gives the GPU a new LUID), the GPU sampler is built again. Bars pick up a changed adapter list on the next poll.
- **Relaunches itself on start.** Zebar's `shellSpawn` creates child processes with handle inheritance on, so the collector
  used to inherit Zebar's own server socket (`127.0.0.1:6124`). That socket outlived Zebar, and a restarted Zebar couldn't
  serve its widgets: the bar showed as a grey strip with a scrollbar. Now, when started with no arguments, the collector
  starts a copy of itself with `--detached` (via `CreateProcessW`, inheritance off) and exits. Only the `--detached` copy
  serves. `--detached` and `--probe` are the only accepted arguments.
- **Debugging:** `zebar-cpu-collector.exe --probe > probe.json` prints the GPU adapters, one sample, the GPU process list
  and the top I/O processes over one second (`ioProcesses`) without needing the bar.
- **Log:** `collector.log` beside the exe (`log.rs`), capped at 256 KB with the previous part kept as `collector.log.1`.
  It records settings files that needed repair, failed saves, samplers that had to start again and screen setup switches.
- **Cost:** the whole collector uses about 0.2% of one core and 18 MB without process sampling, about 0.7% of one core with it.

## Endpoints (all POST, because Zebar's service worker caches cross-origin GETs)

- `/present/workspace` and `/present/window` return JSON null and try to signal a fixed, session-local
  Windows event. A successful timer start does the same for Timer. The three event names are
  `Local\GlazeLauncher.Bar.Workspace`, `Local\GlazeLauncher.Bar.Window` and `Local\GlazeLauncher.Bar.Timer`.
  Only an active, opted-in launcher listens. No request field can name an event or supply a caption.
  An absent listener is harmless. Ordinary Origin, Host and method checks apply.
- `/history?session=&after=&limit=<seconds>` → `{ session, settingsVersion, timer, gpus, driveRates, network, internetConnected, battery, samples }`:
  new historical samples since `after` and the latest rate snapshot by drive letter.
  With `view=drives`, each sample contains only `{ sequence, driveRates }`. Other callers receive
  the regular CPU, memory, and GPU sample shape, or `{ sequence, rates }` for `view=network`.
  `view=bar` (the bar) returns the regular sample plus `driveRates` and `networkRates` (per-adapter rates)
  for each second, for the bar's mini graphs.
- `/memory/processes?window=<seconds>` → `{ window, processes: [{ name, pid, started, current, average, peak }] }` in bytes: the
  top 40 by average working set. `current` is exact; average and peak come from the memory history (see Sampling).
  `started` (here and in the CPU and I/O lists) is when the process started, in Unix milliseconds (its `FILETIME` is past
  2^53, which a widget can't hold exactly); with the PID it names one process instance.
- `/io/processes?window=<seconds>` → `{ window, processes: [{ name, pid, started, current, average, peak, currentRead,
  currentWrite, averageRead, averageWrite }] }`: the top 40 by average, like `/cpu/processes`. Values are reads plus
  writes in bytes per second (`peak` is the busiest one-second total); the `…Read` / `…Write` fields split the latest
  second and the average. These are all of a process's reads and writes (files, sockets, pipes, devices), the counters
  behind Task Manager's "I/O read/write bytes", not disk-only or network-only traffic.
- `/cpu/processes?window=<seconds>` → `{ window, processes: [{ name, pid, started, current, average, peak }] }`: the top 40 by average.
  Values are % of **total** CPU (Task Manager style); `window` is the number of seconds covered.
- `/gpu/processes?window=<seconds>` → `{ window, processes: [{ adapter, pid, name, current, average, peak, dedicated }] }`:
  the busiest engine's load in percent over the window, and dedicated memory in bytes (read at most every 3 s); the top
  20 per adapter by average, plus processes holding dedicated memory. `{ window: 0, processes: [] }` without a GPU.
- `/settings` → `{ version, settings, profile, profiles }`; `/settings/save` (JSON body, ≤ 8 KB) → the same.
  `profile` is the active screen profile `{ key, name, lastUsed }` (`null` before the screens are read) and `profiles`
  lists every remembered one, most recently used first. A save body may carry `"profile": "<key>"`, the profile the
  caller was showing: if it isn't the active one (the screens changed meanwhile) the save is refused with **409**.
  Without it the layout goes to the active profile (older Settings windows).
- `/settings/profile/delete` (body `{ "key": "<key>" }`) → the same snapshot; 409 for the active profile, 404 for an unknown one.
- `/timer`, `/timer/start?seconds=`, `/timer/clear?deadline=` (see Timer).
- `/process/windows?pid=&started=` → `{ windows: [<handle>, …] }`: the visible top-level windows of one process
  (`process_windows.rs`; `EnumWindows` + `GetWindowThreadProcessId`), as the handles GlazeWM reports, for the bar's window
  picker. Asked only when someone picks Show windows on a process row; nothing runs on a timer. **400** for a missing or
  malformed PID or start time, **410** when that process isn't running: its PID and start time must match the latest
  process sample and, when the process can be opened (`GetProcessTimes`; not for protected processes), the system too,
  so a PID that a newer process reused never answers.

## Sampling

- Total and per-logical-CPU usage plus RAM (used/available/total) every second. The collector always keeps
  15 min (900 samples, and the same for per-process CPU); widgets ask for just their window.
- **Per-process sampling** (`processes.rs`): once a second, a single
  `NtQuerySystemInformation(SystemProcessInformation)` call (the one Task Manager uses) reads
  CPU time, working set, I/O read and write byte totals (`ReadTransferCount` / `WriteTransferCount`) and image name
  for every process. The struct is read at fixed x64 offsets (see the constants; the I/O offsets were checked against
  WMI's `Win32_Process` counters), with bounds checks: a record that doesn't fit the buffer, or a link outside it,
  ends the walk, the records before it are used, and the damage is logged once. An image name is read only when it
  points inside the buffer. The CPU share is the change in CPU time divided by wall time × logical CPUs.
  Each second stores the processes that used at least 0.05%. Processes are keyed by (PID, creation time), so a
  reused PID isn't merged. Names are kept while a process runs or is still in the window; a count per process of the
  samples that mention it decides that, instead of rescanning the 15-minute window every second.
  I/O rates are the change in the byte totals since the previous second. Each second stores the processes that read
  plus wrote at least 1 KiB, as two `u32` rates (capped at 4 GB/s), in the same 15-minute window as CPU (a shared
  `Window` type that also counts samples per process for name keeping). No extra system call; the window is a few
  hundred KB at most.
- **Memory history:** each second keeps the 40 largest working sets of at least 32 MiB, in KiB (`MEMORY_KEPT`,
  `MIN_MEMORY`). Every process over 32 MiB was about 200 on a busy test PC, about 4 MB for 15 minutes; the 40 largest are about
  0.9 MB, and the RAM popup shows ten.
- **One window type** (`window.rs`): `Window<K, T>` keeps one value per active process per second for 15 minutes,
  counts the samples per process (for keeping names) and `summarize`s Now / Avg / Peak (`summarize_each` does several
  values in one pass: I/O's total, read and write). CPU, memory, I/O and GPU use it.
- **Why I/O and not disk or network per process:** Windows has no cheap per-process disk-only or network-only
  counter. Both would need a real-time ETW session (kernel disk events, `Microsoft-Windows-Kernel-Network`), which
  needs admin rights or the Performance Log Users group, and a stream of events to process. The user chose the I/O
  counters, shown in both Storage and Network with the caveat (2026-12-05).
- **Why not sysinfo for processes:** sysinfo opens every process and calls `GetProcessTimes` /
  `GetProcessMemoryInfo` on each (about 360 processes on the test PC). That took the collector from 0.2% to
  1.3% of one core. The single call costs 0.7% of one core (about 0.03% of a 24-thread CPU), mostly Windows building
  the list.

### GPU (`gpu.rs`)

Uses the same sources as Task Manager, so it works for any vendor:

- **Adapters:** DXGI provides names and dedicated/shared memory totals. Software adapters and Microsoft Basic Render are skipped, and so are DXGI entries that have no performance counters (DXGI can list one card twice, for example behind a virtual display driver). They're sorted by dedicated memory, so on a PC with a discrete card and an integrated GPU, adapter 0 is the discrete card.
- **Load:** the `\GPU Engine(*)\Utilization Percentage` counter is summed over processes for each engine. Adapter load is the busiest engine, as in Task Manager. Engines are grouped into 3D / Copy / Video Decode / Video Encode / Compute (`Compute*` and `Cuda`).
- **Memory:** `\GPU Adapter Memory(*)\Dedicated Usage` and `Shared Usage`.
- **Temperature:** `D3DKMTQueryAdapterInfo(KMTQAITYPE_ADAPTERPERFDATA)`, reported in tenths of a degree.
- **Per process:** the busiest engine for each PID, every second into a history window (loads of at least 0.5 %, in
  hundredths of a percent), plus `\GPU Process Memory(*)\Dedicated Usage`, read at most every 3 s (`MEMORY_REFRESH`) when the popup asks.
  Names come from a Toolhelp snapshot at that refresh, which also names protected processes such as dwm.exe; names of
  processes that exited stay while they're in the window. Rebuilding the GPU sampler (driver reset) starts the
  window again.
- **Gotcha:** counter instance names use **upper-case** hex LUIDs (`luid_0x00000000_0x000160AD`). PowerShell's `Get-Counter` shows them in lower case, which is misleading.
- **dwm.exe** can report many GB of "dedicated" memory (17 GB on one test PC). That is the real counter value (Task Manager shows the same), not a bug.
- **Cost:** about 2 ms per sample.

### Disk throughput (`drive_io.rs`)

- Reads `LogicalDisk(*)` read/write bytes per second from Windows Performance Data Helper on the
  existing one-second tick. The GPU and disk samplers share the PDH query and wildcard-reading code
  in `pdh.rs`.
- Reports only drive-letter instances as `{ read, write, busy }` in `driveRates`. A missing instance or
  `null` value means the counter was unavailable. A zero means the counter measured no traffic.
- `busy` is the percentage of the last second the disk was busy, `100 − LogicalDisk(*)\% Idle Time`, rounded and
  clamped to 0–100 (Task Manager's "active time"). The idle counter is optional: if it can't be added, rates still
  work and `busy` is `null`. It rides the same PDH query and costs one more wildcard read per tick.
- Keeps the last 15 minutes in the existing in-memory sample ring. The Storage popup requests
  the current history window, then receives updates by sequence. The bar still reads the latest
  snapshot from the top-level response. The frontend joins disk data to capacity by drive letter.

### Network throughput (`network.rs`)

- Reads interface octet counters once per collector tick and divides the delta by measured elapsed
  time. The sampler keeps active hardware Wi-Fi and Ethernet interfaces, skipping filters, tunnels,
  and other virtual adapters. A new link or counter reset makes the affected rate unavailable until
  the next good sample. [Windows interface counters](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/ns-netioapi-mib_if_row2)
- Rates are bytes per second, keyed by interface GUID. The `network` snapshot includes per-adapter
  rates and the total used by the bar. History goes in the same in-memory sample ring as disk I/O.
- Each adapter also carries `receiveLinkSpeed` and `transmitLinkSpeed` in bits per second, read from the same
  `MIB_IF_ROW2` rows (`null` when the driver reports 0 or unknown). Wi-Fi speeds change as the link renegotiates.
  Only active adapters are listed; disconnected ones are skipped.
- A failed read of the interface table keeps the previous counters, and the last adapters stay listed with unknown
  rates for up to 3 s, so one bad second doesn't show "Network data unavailable".
- `internetConnected` is Windows' machine-wide internet status from Network List Manager. The collector reads it
  on the existing tick while the Network card and its badge are enabled. It reports `null` when disabled or when
  Windows cannot supply a status. This read is independent of interface counters and makes no external request.
  [Windows connectivity status](https://learn.microsoft.com/en-us/windows-server/networking/ncsi/ncsi-overview)
- `battery` (`battery.rs`) is the battery as Windows reports it, read on every tick from `GetSystemPowerStatus` (the
  percent Windows shows, AC, its time-left estimate) and `CallNtPowerInformation(SystemBatteryState)` (charging and
  discharging flags, capacity, rate): `{ percent, state, acOnline, secondsLeft, secondsToFull, rateMilliwatts }`.
  `state` is `charging`, `discharging`, `full` or `notCharging` (on AC, not charging: a charge limit); `secondsLeft`
  only while discharging, `secondsToFull` (from capacity and rate) only while charging; unknown values and estimates
  over 48 h are `null`. `battery` is `null` with no battery, so an absent field means a collector from before
  2026-12-15. Both calls are cheap and always current, so sleep and resume need no handling. All batteries count as one.
  [GetSystemPowerStatus](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getsystempowerstatus),
  [SYSTEM_BATTERY_STATE](https://learn.microsoft.com/en-us/windows/win32/api/winnt/ns-winnt-system_battery_state)

## Settings storage (`settings.rs`)

- The collector owns `settings.json` next to its exe (the pack folder). Missing = defaults.
- Saves are cleaned up (unknown history value → 1, invalid letters dropped, all bar items off → all on) and written
  atomically (temp file + rename, `state_file.rs`; the rename is retried once and the temp file removed on failure).
  Bad JSON → 400; a wrong Origin → 403, like every endpoint.
- **Loading a damaged file.** Each field is read on its own (`lenient` in `settings.rs`): a field of the wrong type, or
  one entry of an object field such as `bar.gpu`, falls back to its default and the rest is kept. The same applies to
  each profile. Before anything is written the original is copied to `settings.json.bad-<unix ms>`, and the repaired
  file is then written as usual. A file that isn't JSON at all (or can't be read) is left alone: the collector runs on
  the defaults in memory and writes nothing, screen switches included, until the user changes a setting. Both cases
  are logged and reported in the snapshot's `notice`, which Settings shows. A UTF-8 byte order mark is accepted.
- `settingsVersion` starts at the collector's start time in Unix ms and goes up on every change, so a bar that saw an
  earlier collector's version always refetches after a restart.
- **One schema for both sides:** `src/settings-schema.json` holds the defaults, the history choices, the bar height
  limits, the display modes, the clock-format rules (length limit plus valid and invalid examples) and the GPU engine
  order. The widgets import it (`settings.ts`, `clock.ts`, `collector.ts`), and collector tests check it against
  `Settings::default()`, `HISTORY_CHOICES`, the height limits, each enum, the clock-format check and `ENGINE_GROUPS`,
  so the two can't drift apart unnoticed.
  The per-setup fields are one struct, `Layout`, flattened into `Settings` and `Profile` (the file format is unchanged).
- Every `/history` response carries `settingsVersion` so bars refetch after a change.
- `driveActivity` maps drive letters to their bar mode. The default is empty. Saving removes invalid
  letters and capacity-only entries. A hidden drive keeps its saved mode.
- Older settings files get `bar.network`, `bar.weather`, and `bar.language` enabled when missing.
- `showInternetStatus` is shared by every screen setup and defaults to `true` in older files.
- `barHeight` defaults to 38 logical pixels and is clamped to 34–52.
- `barOrder` stores the left-to-right order of Storage, RAM, CPU, GPU, tiling direction, Weather,
  Input language, and Network. Normalization keeps the first occurrence of each valid ID and appends
  missing IDs in default order. This puts Network at the end of layouts saved before it was movable.
  Visibility stays independent of order.
- `languageDisplay` accepts `code`, `codeAndFlag`, and `flag`. Older settings and unknown mode
  names default to `codeAndFlag`. The `bar.language` visibility toggle is independent.
- `metricDisplay` holds `graph` (default) or `compact` for each of `storage`, `ram`, `cpu`, `gpu` and `network`.
  A missing field, key or unknown value becomes `graph`, so older files load as before; unknown keys are dropped.
  Saves always write all five keys. It is a flat map, so screen profiles copy it as is.

### Screen profiles (`screens.rs`, `settings.rs`)

- **What a profile holds:** the bar layout and height for one screen setup: `bar`, `barOrder`, `metricDisplay`,
  `batteryDisplay`, `languageDisplay` and `barHeight`. Every other setting is shared by all setups.
- **Screen setup key:** each monitor as `WxH@scale` (physical pixels, Windows scaling in %), largest first, joined
  with `+`, for example `1920x1200@150` or `2560x1440@100+1920x1080@100+1920x1080@100`. Monitor order, position and
  hardware don't count, so two docks with the same monitors share a profile; a different resolution or scaling, or a
  rotated monitor, is a different setup. The readable name (`1 screen: 1920×1200 @150%`, `3 screens: 2560×1440,
  1920×1080 ×2`) is built from the key.
- **Detection lives in the collector**, so every bar (one per monitor) follows one active profile and no two bars save
  over each other. The process is made per-monitor DPI aware once at start (`use_physical_pixels`; a failure is
  logged), then `EnumDisplayMonitors`, `GetMonitorInfoW` and `GetDpiForMonitor` read the screens: once at start, then
  on the existing 1 s tick (microseconds; no new thread). A change applies after the same new setup has been read 5
  times in a row (`STABLE_TICKS`), so the in-between states while docking, and a monitor that drops out for a moment
  as it wakes, don't become profiles. A reading with no monitors is ignored.
- **Switching:** the profile being left is marked last used now, the new setup's profile is applied (a setup seen for
  the first time starts as a copy of the layout in use), the file is written and `settingsVersion` goes up. Bars refetch
  on the version change and apply the height and layout within about a second.
- **File shape:** `settings.json` keeps the flat fields it always had; their layout fields always mirror the active
  profile. Two fields are added: `activeProfile` (key) and `profiles` (key → the six layout fields plus `lastUsed` in
  Unix ms). An older collector ignores both and reads the last layout in use.
- **Migration:** a file without `profiles` loads unchanged, and when the screens are first read its layout becomes that
  setup's profile. On start, if the detected setup is the file's `activeProfile`, the top-level fields win over the
  profile copy, so hand edits to the top level still apply; to edit another setup, edit its entry under `profiles`.
- **Limits:** at most 16 profiles; the least recently used one (never the active one) is dropped. Profiles with an
  invalid key or unreadable content are dropped one by one; each is cleaned like the main settings (height clamped,
  bar order fixed, one metric card kept on).

## Timer (`timer.rs`)

- Atomically writes the absolute Unix-millisecond deadline and duration to `timer.json` beside its executable. After
  restart it restores the active timer, including overdue alarms. The saved alarm timestamp prevents a single chime
  from playing twice. Repeating alarms resume if still overdue and repeat is enabled. Dismissal persists as `null`.
- Plays the Windows chime from the existing one-second tick (about every four seconds while repeating).
- `/timer/start` rejects a second timer, and `/timer/clear` checks the deadline so stale actions cannot clear a timer with a different deadline.

## Deploying a new exe

Stop `zebar-cpu-collector` (the exe is locked while it runs) and copy in a **retry loop**: the bar restarts it
within a few hundred ms, so a single stop-then-copy can fail with "file in use".

## Known issues and backups

2026-12-19 · The collector, settings and timer backups end in `.before-present-20261219-163150`.
Auto-reset events can merge rapid identical notifications. Test all three captions during a live demo.

- At home, the executable and settings before the 2026-12-17 office release end in
  `.before-office-20261217-20261219-093834` (2026-12-19).
- The battery reading matched Windows live on a one-battery laptop; two batteries, a charge limit (`notCharging`) and
  the time left / to full still need a look (backlog, Check by hand).
- The 2026-12-15 collector (battery) runs since the deploy that day; its executable and settings backups end in
  `.before-battery-20261215-181620`.
- The internet status follows Windows' connectivity assessment. A live link with internet access removed still
  needs a hands-on check.
- The 2026-12-12 collector (W11: `started`, `/process/windows`) runs since the deploy that day; its executable and
  settings backups end in `.before-bar-workflows-20261212-182504`.
- The 2026-12-11 collector ran with the matching widgets until then. Its executable and settings backups end in
  `.before-internet-status-20261211-201813`. The earlier home backups end in `.before-settings-search-20261209-212547`.
- The previous home executable and settings have the suffix `.before-office-release-20261204-232749`. The shared
  backup paths are listed in [Zebar](zebar.md#backups).
- Disk history is in memory and starts filling after each collector restart.
- Volumes with no usable Windows logical disk counter show unavailable rates.
- `/process/windows` trusts the latest one-second sample for protected processes (the system won't give their start
  time); a PID reused within that second could still pass until the next sample. Checked live on 2026-12-12: protected
  processes answered from the sample, a wrong start time gave 410, and the handles matched GlazeWM's.
- Live collector backups are listed in [Zebar](zebar.md#backups).

## Change log

### 2026-12-19
- **Deployed Present mode at home.** Verified the running executable against the Release build. Both
  presentation endpoints returned HTTP 200 and JSON null with capture off. The ordinary collector checks
  passed. Timer was idle before and after the swap.
- **Present mode.** Added two restricted endpoints and one timer notification in `native/server.rs`.
  All 57 tests, Clippy and the offline Release build passed. Unit tests suppress native event delivery.
- **Deployed the 2026-12-17 office collector at home.** All 56 tests passed, and the smoke check verified every endpoint
  it covers. `/process/windows` is not one of them.

### 2026-12-15 (battery)
- **The bar's battery came from Zebar's provider, which froze after sleep** (it showed 80% for hours while Windows said
  38%; see [Zebar](zebar.md#change-log)). The collector now reads the battery from Windows on every tick (new
  `battery.rs`; `battery` in `main.rs` and the history in `server.rs`; `Win32_System_Power` in `Cargo.toml`,
  `Cargo.lock` unchanged). Tests: no battery, unknown values from the other call, discharging with and without an
  estimate, charging with time to full, full, plugged in not charging, a load bigger than the adapter, the JSON shape,
  and `battery` in the bar history (null and a value). All 56 tests and Clippy passed. Deployed on 2026-12-15; the live
  `battery` matched Windows (32%, discharging).

### 2026-12-12 (bar workflows W11)
- `started` (Unix ms) on the CPU, RAM and I/O process rows (`processes.rs`, `unix_millis`, `ProcessSampler::started`), and
  the on-demand `/process/windows` endpoint (`process_windows.rs`, `server.rs`; `Win32_UI_WindowsAndMessaging` in
  `Cargo.toml`, `Cargo.lock` unchanged). No sampling or other endpoint changes.
- New shared settings `keepWorkspaceInView`, `workspaceWindowList`, `workspaceAppCounts`, `processWindowList`
  (`settings.rs`), used by the bar ([Zebar](zebar.md#change-log)). An older collector drops them, so the widgets use
  their defaults.
- Tests: the start-time rule, reading this process's own start and windows, the endpoint's 400 / 410 / answer, and the
  row's `started`. All 50 tests and Clippy (`-D warnings`) passed. Not deployed.

### 2026-12-11
- Added machine-wide internet status from Windows Network List Manager (`Cargo.toml`, `network.rs`, `main.rs`,
  `server.rs`) and the shared `showInternetStatus` setting (`settings.rs`). Extended the HTTP tests for unknown
  and offline status and saving the disabled setting. All 47 collector tests, Clippy and the locked Release build
  passed. Deployed with the widget update and verified `internetConnected: true` on the live bar feed.

### 2026-12-09
- **Deployed the office collector at home.** The locked Release build and all 47 tests passed. The smoke check verified
  bar history, CPU, RAM, GPU and I/O process feeds, settings, the timer and HTTP status codes.

### 2026-12-07 (polish review)
- **Routing:** one `ENDPOINTS` table and an `Endpoint` enum decide which paths exist and how each is answered; unknown
  paths are 404 (a path in the allow-list but missing from the dispatcher used to get the full history).
- **Process list:** `processes.rs` reads the `NtQuerySystemInformation` buffer with bounds checks (`Record::parse`,
  `records`): a damaged record ends the walk and is logged once instead of panicking the shared collector; image names
  are read only inside the buffer. No `unsafe` reads remain in the walk.
- **Structure:** `main.rs` has a `tick` function; `gpu.rs` owns `MEMORY_REFRESH` (was `PROCESS_INTERVAL` in
  `main.rs`) and takes its history length; `Window::summarize_each` summarises the I/O total, read and write in one
  pass. Responses are unchanged.
- **Schema:** clock-format rules and GPU engine order joined `settings-schema.json`, with tests on both sides.
- **Tests and lint:** 47 tests (router table, damaged process lists, GPU counter names, clock formats); clippy clean.
  Checked with `--probe` on a real PC. Deployed on 2026-12-08 with the widgets: every endpoint answered, an unknown
  path returned 404 and the log showed no process-list damage.

### 2026-12-05 (history for every process list)
- **RAM and GPU process lists cover the history window**, like CPU and I/O. New `window.rs` (generic `Window` and
  `summarize`, moved out of `processes.rs`). `processes.rs`: memory history (40 largest of at least 32 MiB per
  second), `memory_summary` replaces `top_memory`, shared `HistoryProcess` / `Processes` response types, I/O
  `peakRead` / `peakWrite`. `gpu.rs`: per-process load history, `processes(window)` with current / average / peak, 20
  per adapter. `server.rs`: `window=` on `/memory/processes` and `/gpu/processes` (both response shapes changed, so
  the widgets and collector must be deployed together); `PROCESS_LIMIT` removed from `main.rs`. 39 tests pass.
  Deployed; all four endpoints answered live.

### 2026-12-05 (I/O history)
- **`/io/processes` covers the history window** like `/cpu/processes`: `processes.rs` keeps an I/O window next to the
  CPU one (new generic `Window`, which replaced `cpu_history` + `in_window`), and `io_summary` returns current, average
  and peak with the read/write split; `top_io` is gone. `server.rs` takes `window=`; `--probe` prints a one-second
  summary. Tests: I/O rates (noise floor, 4 GB/s cap), the summary, and name keeping across both windows; 35 pass.
  Deployed; the live endpoint returned 40 processes over the window since the restart.

### 2026-12-05
- **Per-process I/O rates** in `processes.rs` (`top_io`, two more fixed offsets), served at `/io/processes`
  (`server.rs`) and printed by `--probe` (`main.rs`). Two new tests; 35 pass. Checked the offsets against WMI and the
  live endpoint after deploying. The widgets show the list in Storage and Network ([Zebar](zebar.md#change-log)).
  Seen while testing: the collector itself reads about 0.7 MB/s by this counter (probably the PDH reads); not looked into.

### 2026-12-04
- **Deployed the office collector executable** alongside the widgets. The Release build and all 33 tests passed.
  Verified live CPU, RAM, GPU, disk, and network fields and the detected two-display profile.

### 2026-12-02 (review fixes: tests and structure)
- **`server.rs`** takes the request handling out of `main.rs`: `route` decides everything and `serve` only talks to
  tiny_http, so the Origin and Host checks, methods, body limit, status codes and history views have tests (4).
- **Timer tests** (4) with a fake clock and counted chimes instead of sounds: one timer, stale clears, the first expiry
  saved once, repeats every 4 s, repeat turned off mid-alarm, a restored alarm.
- **`Layout`** struct for the per-setup fields (was listed three times); **`src/settings-schema.json`** shared with the
  widgets and checked by a test. Behaviour and file format unchanged.

### 2026-12-02 (review fixes: samplers recover)
- **GPU and disk samplers start again** when they failed at start (retried every 30 s) or when the GPU's LUID changed
  (`GpuSampler::is_stale` after 10 unmatched samples). The bar's feed now takes the adapter list from every poll.
- **Process names:** a count per process replaces the per-second rebuild of a set from the 900-sample window (1 test).
- **Network:** a failed table read no longer drops the baseline; the adapters stay for 3 s with unknown rates.
- **Screens:** `STABLE_TICKS` 3 → 5; DPI awareness set once in `main`, a failure is logged.
- **Server:** request and socket errors are logged instead of ending the process; the preflight allows `Content-Type`.

### 2026-12-02 (review fixes: damaged settings files)
- **A damaged `settings.json` no longer resets everything or gets overwritten.** Before, one wrong-typed field reset
  every shared setting, and since screen profiles the collector wrote that reset over the file at startup. Now fields
  are read one by one, the original is kept as `settings.json.bad-<ms>`, and a file that isn't JSON is never written
  until the user saves (see Settings storage). `settingsVersion` starts at the start time, so bars refetch after any
  restart. `state_file.rs` tells a missing file from an unreadable one, accepts a BOM, retries the rename and cleans up
  its temp file. New `log.rs` (`collector.log`). Settings shows the `notice`. 4 new tests.

### 2026-12-02 (screen profiles)
- **Screen profiles** (user request: remember the bar layout per screen setup, for example no battery when docked).
  New `screens.rs` (screen setup key and name, Win32 detection, the 3-tick watcher). `settings.rs` adds `Profile`,
  the `profiles` / `activeProfile` file fields, `use_screens`, a profile-aware `save` (409 for a stale profile) and
  `delete_profile`. `main.rs` reads the screens at start and every tick, takes `profile` from the save body and serves
  `/settings/profile/delete`. `Cargo.toml` enables the `Win32_Graphics_Gdi` and `Win32_UI_HiDpi` features of the
  existing `windows` crate; `Cargo.lock` unchanged. 9 new tests (key and name, parsing, watcher, old-file migration,
  per-setup layouts with shared settings, restart and hand edits, stale saves, delete, cap and bad entries).
  Deployed; detection and migration checked live on one screen (see [Zebar](zebar.md#change-log)).

### 2026-12-02
- **`metricDisplay` setting** (graph or compact per bar metric card; see [Zebar](zebar.md#change-log)). `settings.rs`
  adds the `MetricDisplay` enum (`#[serde(other)]` falls back to `graph`) and `MetricDisplays`, plus a test that an old
  file loads as all `graph`, values round-trip and unknown values fall back. No new crates; `Cargo.lock` unchanged.
  Deployed with the web assets.

### 2026-11-29
- **Added drive busy time, adapter link speeds and a bar history view** for the Refined Steel bar and popups.
  `drive_io.rs` adds the optional `% Idle Time` counter and reports `busy` (unit test for the conversion).
  `network.rs` reports `receiveLinkSpeed` / `transmitLinkSpeed` per adapter. `main.rs` serves `view=bar` samples
  with drive and network rates. No new crates; `Cargo.lock` unchanged. An isolated collector returned busy %,
  1 Gb/s link speeds and `view=bar` samples as expected. **Not deployed yet**; deploy together with the new
  web assets (see [Zebar](zebar.md#known-issues-and-unverified)).

### 2026-11-28
- **Persisted Input language display mode** in `native/settings.rs`. Verified all three modes
  round-trip and older settings retain the default display. The installed collector returned
  the new setting after restart.
- **Included Network in persisted bar order** in `native/settings.rs`. Verified previous saved
  orders are preserved with Network appended. The installed collector exposed the new order.
- **Persisted bar layout and indicator visibility** in `native/settings.rs`. Tests cover
  older settings, duplicate and unknown IDs, and preserving indicator visibility when the
  five activity cards are restored. The installed collector read the new fields after restart.
- **Persisted bar height** in the shared settings in `native/settings.rs`. The collector
  migrates older settings files and bounds the new field. The deployed collector saved and
  reapplied the height on both bars during the live test.

### 2026-11-27
- **Added network throughput history.** `network.rs` reads Windows interface counters, `main.rs`
  serves live rates and history, `settings.rs` migrates the bar visibility option, and `Cargo.toml`
  enables the existing Windows bindings for IP Helper. The isolated collector matched the active
  physical Windows adapter and verified its rates, totals, retained history, and older settings.
  The deployed collector returned live network history after Zebar restarted.
- **Retained disk activity history.** `main.rs` stores drive rates in the existing sample ring and
  serves disk-only samples on `/history?view=drives`. `drive_io.rs` returns an owned snapshot each tick.
  The isolated collector verified sample limits, incremental reads, and compatibility with the
  regular metrics feed. The deployed collector returned retained samples for all six local drives.
- **Added logical disk throughput.** `drive_io.rs` samples two counters, `pdh.rs` extracts the existing
  PDH code from `gpu.rs`, and `main.rs` carries current rates in `/history`. `settings.rs` persists
  and validates per-drive modes. The collector retains the latest rates. An isolated collector
  measured a test write and verified older settings and restart persistence. The deployed collector
  returned all six drive letters alongside CPU and GPU data.
